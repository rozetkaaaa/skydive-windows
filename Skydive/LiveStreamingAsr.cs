using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace DeskDiveTray
{
    // Real-time persistent ClientWebSocket streaming ASR client for Gemini BidiGenerateContent (Skydive v10).
    // Streams 16kHz 16-bit mono PCM in 100ms (3200B) frames with a 200ms (6400B) pre-roll ring buffer
    // while the user speaks, emits live interim/final transcripts + server VAD transitions,
    // and reconnects lazily with exponential backoff without ever blocking audio or UI threads.
    internal sealed class LiveStreamingAsr : IDisposable
    {
        public static readonly string[] DefaultModels = new string[]
        {
            "gemini-transcribe-live-1",
            "gemini-3.5-transcribe-live"
        };

        private const string BidiWsBaseUrl =
            "wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent";

        private const int SampleRate = 16000;
        private const int BytesPerSample = 2;
        private const int BytesPerMs = (SampleRate * BytesPerSample) / 1000;  // 32 B/ms
        private const int PreRollMs = 200;
        private const int PreRollBytes = BytesPerMs * PreRollMs;             // 6400 B (200ms)
        private const int FrameMs = 100;
        private const int FrameBytes = BytesPerMs * FrameMs;                 // 3200 B (100ms)
        internal const int AutoEndSilenceMs = 1750;                          // Safety fallback > WaveInRecorder 1600ms long-dictation dialog tail (never preempts SpeechEnded)
        private const int AutoEndSilenceBytes = BytesPerMs * AutoEndSilenceMs;
        internal const int DictationAutoEndSilenceMs = 2800;                 // Thinking-pause tolerance > WaveInRecorder 2200-2600ms dictation tail
        internal const int DictationAutoEndSilenceBytes = BytesPerMs * DictationAutoEndSilenceMs;
        private const ulong ActivePartialSpeechWindowMs = 1400UL;
        private const ulong ActiveServerActivityWindowMs = 8000UL;
        private const int UnackedConfirmedTurnsStallThreshold = 3;
        private const ulong GoAwayMaxDrainMs = 8000UL;
        internal const long StaleTurnLatencyThresholdMs = 6000L;
        internal const int StaleTurnConsecutiveThreshold = 2;
        internal const ulong StalePostSpeechStallMs = 8000UL;
        private const int KeyCooldownQuotaSec = 1800;
        private const int KeyCooldownAuthSec = 1800;

        private const int MaxQueuedFrames = 80;                              // 8.0s max queued audio
        private const ulong MaxQueuedFrameAgeMs = 4500UL;                    // Drop stale audio after reconnect
        private const int ConnectTimeoutMs = 7000;
        private const int SetupTimeoutMs = 6000;
        private const int SendTimeoutMs = 4000;
        private const int CloseGraceTimeoutMs = 350;
        private const int ReceiveBufferBytes = 16384;
        private const int MaxWsMessageBytes = 512 * 1024;
        private const int MaxJsonPayloadBytes = 4 * 1024 * 1024;

        private const int InitialBackoffMs = 1000;
        private const int MaxBackoffMs = 30000;
        private const long CleanIdleCloseThresholdMs = 25000L;

        private static readonly Regex HttpStatusRegex = new Regex(
            @"(?:\b(?:status(?:\s+code)?|http(?:/\d(?:\.\d)?)?|error|code)\s*[:=#']?\s*|\()([45]\d{2})(?:\)|'|\b)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex UrlKeyQueryRegex = new Regex(
            @"([?&]key=)[^&\s""']+",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private sealed class OutboundFrame
        {
            public readonly byte[] PcmBytes;
            public readonly int Length;
            public readonly bool IsAudioStreamEnd;
            public readonly ulong EnqueuedTickMs;

            public OutboundFrame(byte[] pcmBytes, int length, bool isAudioStreamEnd, ulong enqueuedTickMs)
            {
                PcmBytes = pcmBytes;
                Length = length;
                IsAudioStreamEnd = isAudioStreamEnd;
                EnqueuedTickMs = enqueuedTickMs;
            }
        }

        private sealed class ReceiveOutcome
        {
            public volatile bool ServerGoAway;
            public volatile bool CleanServerClose;
            public volatile bool ProactiveReconnect;
            public volatile bool AuthRejected;
            public volatile bool QuotaRejected;
            public volatile int RejectedHttpStatus;
        }

        private sealed class SessionHandle
        {
            public readonly int Generation;
            public readonly string InitialApiKey;
            public volatile string ApiKey;
            public readonly CancellationTokenSource Cts = new CancellationTokenSource();
            public Thread WorkerThread;
            public ClientWebSocket ActiveSocket;

            public SessionHandle(int generation, string apiKey)
            {
                Generation = generation;
                InitialApiKey = apiKey;
                ApiKey = apiKey;
            }
        }

        static LiveStreamingAsr()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch { }
        }

        private readonly object _lifecycleLock = new object();
        private readonly object _audioLock = new object();
        private readonly object _turnLock = new object();

        // Circular 200ms pre-roll ring buffer (zero per-chunk allocations during silence)
        private readonly byte[] _preRollRing = new byte[PreRollBytes];
        private int _preRollHead = 0;
        private int _preRollCount = 0;

        // 100ms frame batch accumulator
        private readonly byte[] _batchBuf = new byte[FrameBytes * 4];
        private int _batchLen = 0;

        // Bounded outbound queue signaled to dedicated WS session thread
        private readonly Queue<OutboundFrame> _sendQueue = new Queue<OutboundFrame>(32);
        private readonly AutoResetEvent _sendSignal = new AutoResetEvent(false);

        // Turn transcription accumulation state (guarded by _turnLock)
        private readonly StringBuilder _turnModelText = new StringBuilder(256);
        private string _lastInterimText = string.Empty;
        private string _lastEmittedInterim = string.Empty;
        private string _turnLangCode = string.Empty;
        private bool _turnFinalEmitted = false;
        private bool _serverVadActive = false;
        private bool _sawServerActivityInCurrentUtterance = false;
        private ulong _lastServerActivityStartTickMs = 0UL;
        private int _consecutiveUnackedConfirmedTurns = 0;
        private ulong _speechStartTickMs = 0UL;
        private ulong _speechEndTickMs = 0UL;
        private ulong _lastInterimTickMs = 0UL;
        private ulong _lastActivityTickMs = 0UL;

        private bool _speechActive = false;
        private int _trailingSilentBytes = 0;

        private SessionHandle _session = null;
        private int _sessionGen = 0;
        private int _modelIndex = 0;
        private volatile bool _isConnected = false;
        private volatile string _activeModel = string.Empty;
        private volatile bool _isEnabled = true;
        public volatile bool DictationPauseToleranceActive;
        private volatile bool _disposed = false;
        private volatile bool _waitForSpeechBeforeReconnect = false;
        private volatile bool _reconnectAfterTurn = false;
        private long _goAwayReceivedTickMs = 0L;
        private volatile bool _authFailed = false;
        private string _authFailedKey = string.Empty;
        private readonly HashSet<string> _authFailedKeys = new HashSet<string>(StringComparer.Ordinal);

        public event Action<string> InterimTranscriptUpdated;
        public event Action<string, string, long> FinalTranscriptReady;
        public event Action<bool> ServerVoiceActivityChanged;

        public bool IsConnected
        {
            get { return _isConnected && !_disposed; }
        }

        public string ActiveModel
        {
            get { return _activeModel ?? string.Empty; }
        }

        public bool HasActivePartialSpeech
        {
            get
            {
                if (_disposed || !_isEnabled) return false;
                lock (_turnLock)
                {
                    if (_lastInterimTickMs == 0UL)
                    {
                        return false;
                    }
                    ulong now = NativeMethods.GetTickCount64();
                    return now >= _lastInterimTickMs && (now - _lastInterimTickMs) <= ActivePartialSpeechWindowMs;
                }
            }
        }

        // RC-7: True when the live ASR server acknowledged speech in the current utterance
        // (via ACTIVITY_START or interim transcript) and the utterance has not ended/reset yet.
        public bool HasServerActivityStartForCurrentUtterance
        {
            get
            {
                if (_disposed || !_isEnabled) return false;
                lock (_turnLock)
                {
                    if (!_sawServerActivityInCurrentUtterance)
                    {
                        return false;
                    }
                    if (_serverVadActive)
                    {
                        return true;
                    }
                    if (_lastServerActivityStartTickMs == 0UL)
                    {
                        return false;
                    }
                    ulong now = NativeMethods.GetTickCount64();
                    return now >= _lastServerActivityStartTickMs &&
                           (now - _lastServerActivityStartTickMs) <= ActiveServerActivityWindowMs;
                }
            }
        }

        internal bool AuthFailed
        {
            get { return _authFailed; }
        }

        internal bool IsWaitingForSpeechBeforeReconnect
        {
            get { return _waitForSpeechBeforeReconnect; }
        }

        internal bool IsReconnectAfterTurnPending
        {
            get { return _reconnectAfterTurn; }
        }

        public bool IsEnabled
        {
            get { return _isEnabled; }
            set
            {
                bool prev = _isEnabled;
                _isEnabled = value;
                if (!value)
                {
                    ResetTurn();
                }
                else if (!prev)
                {
                    SignalSendSafe();
                }
            }
        }

        public LiveStreamingAsr()
        {
        }

        public void StartSessionAsync(string apiKey)
        {
            if (_disposed) return;

            string trimmedKey = (apiKey ?? string.Empty).Trim();
            if (trimmedKey.Length == 0)
            {
                TrayLogger.Log("LIVE_ASR_START_SKIP reason=no_api_key");
                return;
            }

            // R3: Register runtime secret immediately so logs/scrubbers redact it everywhere
            SecurityPolicy.RegisterRuntimeSecret(trimmedKey);

            // If this key is already known to be on cooldown in ProviderVault, prefer a healthy vault Gemini key
            string effectiveKey = trimmedKey;
            try
            {
                int curModelIdx = _modelIndex;
                if (curModelIdx < 0 || curModelIdx >= DefaultModels.Length) curModelIdx = 0;
                string curModel = DefaultModels[curModelIdx];
                string startEntryId = ResolveVaultEntryIdForKey(trimmedKey);
                if (!string.IsNullOrEmpty(startEntryId) && ProviderVault.IsKeyModelOnCooldown(startEntryId, curModel))
                {
                    string altKey = FindFirstHealthyGeminiKeyForModel(curModel, null);
                    if (!string.IsNullOrEmpty(altKey))
                    {
                        effectiveKey = altKey;
                        SecurityPolicy.RegisterRuntimeSecret(effectiveKey);
                    }
                }
            }
            catch { }

            SessionHandle oldSession = null;
            SessionHandle newSession = null;

            lock (_lifecycleLock)
            {
                if (_disposed) return;

                // R4: Do not spin reconnects on an identical rejected key (401/403); reset only on a fresh/different key
                if (_authFailed &&
                    (string.Equals(_authFailedKey, effectiveKey, StringComparison.Ordinal) ||
                     _authFailedKeys.Contains(effectiveKey)))
                {
                    return;
                }

                // Idempotent: if a live session worker with the same API key (or already rotated from it) is running,
                // clear idle-wait and wake it cleanly without aborting an in-flight handshake or clearing queued speech.
                if (_session != null &&
                    !_session.Cts.IsCancellationRequested &&
                    _session.WorkerThread != null &&
                    _session.WorkerThread.IsAlive &&
                    (string.Equals(_session.ApiKey, effectiveKey, StringComparison.Ordinal) ||
                     (string.Equals(_session.InitialApiKey, trimmedKey, StringComparison.Ordinal) && _isConnected)))
                {
                    _waitForSpeechBeforeReconnect = false;
                    SignalSendSafe();
                    return;
                }

                _authFailed = false;
                _authFailedKey = string.Empty;
                _authFailedKeys.Clear();
                _waitForSpeechBeforeReconnect = false;
                _reconnectAfterTurn = false;
                Interlocked.Exchange(ref _goAwayReceivedTickMs, 0L);

                oldSession = _session;
                _sessionGen++;
                int gen = _sessionGen;

                _isConnected = false;
                _activeModel = string.Empty;

                newSession = new SessionHandle(gen, effectiveKey);
                _session = newSession;

                SessionHandle captured = newSession;
                Thread worker = new Thread(delegate() { SessionWorkerLoop(captured); });
                worker.IsBackground = true;
                worker.Name = "SkydiveLiveAsr";
                newSession.WorkerThread = worker;

                if (oldSession != null)
                {
                    CancelAndAbortSessionQuietly(oldSession);
                }
            }

            ResetTurn();
            SignalSendSafe();

            try
            {
                newSession.WorkerThread.Start();
            }
            catch (Exception ex)
            {
                TrayLogger.Log("LIVE_ASR_THREAD_ERR " + SanitizeError(ex));
                lock (_lifecycleLock)
                {
                    if (_session == newSession)
                    {
                        _session = null;
                        _isConnected = false;
                        _activeModel = string.Empty;
                    }
                }
                try { newSession.Cts.Dispose(); } catch { }
            }
        }

        // Ultra-fast non-blocking audio intake safe to call directly from WaveInRecorder callback thread.
        public void PushPcmChunk(byte[] pcm16kMono, int lengthBytes, bool isSpeechChunk)
        {
            if (_disposed || !_isEnabled || pcm16kMono == null || lengthBytes <= 0)
            {
                return;
            }

            int copyLen = Math.Min(lengthBytes, pcm16kMono.Length);
            copyLen &= ~1; // 16-bit sample alignment
            if (copyLen <= 0)
            {
                return;
            }

            bool shouldSignal = false;
            bool speechJustStarted = false;
            bool speechAutoEnded = false;
            ulong nowTick = NativeMethods.GetTickCount64();

            lock (_audioLock)
            {
                if (_disposed || !_isEnabled) return;

                if (!_speechActive)
                {
                    if (!isSpeechChunk)
                    {
                        WritePreRollLocked(pcm16kMono, 0, copyLen);
                        return;
                    }

                    // Speech onset: flush 200ms pre-roll first so leading syllables are never clipped.
                    // C2: Always wake any idle-closed worker immediately (even if !IsConnected or pre-roll was empty).
                    _speechActive = true;
                    _trailingSilentBytes = 0;
                    _waitForSpeechBeforeReconnect = false;
                    speechJustStarted = true;
                    shouldSignal = true;

                    FlushPreRollToBatchLocked(nowTick, ref shouldSignal);
                    AppendToBatchLocked(pcm16kMono, 0, copyLen, nowTick, ref shouldSignal);
                }
                else
                {
                    if (_waitForSpeechBeforeReconnect && isSpeechChunk)
                    {
                        _waitForSpeechBeforeReconnect = false;
                        shouldSignal = true;
                    }

                    AppendToBatchLocked(pcm16kMono, 0, copyLen, nowTick, ref shouldSignal);

                    if (isSpeechChunk)
                    {
                        _trailingSilentBytes = 0;
                    }
                    else
                    {
                        _trailingSilentBytes += copyLen;
                        int autoEndLimitBytes = DictationPauseToleranceActive
                            ? DictationAutoEndSilenceBytes
                            : AutoEndSilenceBytes;
                        if (_trailingSilentBytes >= autoEndLimitBytes)
                        {
                            EndSpeechLocked(nowTick, ref shouldSignal);
                            speechAutoEnded = true;
                        }
                    }
                }
            }

            if (speechJustStarted)
            {
                lock (_turnLock)
                {
                    _turnModelText.Length = 0;
                    _lastInterimText = string.Empty;
                    _lastEmittedInterim = string.Empty;
                    _turnLangCode = string.Empty;
                    _turnFinalEmitted = false;
                    _sawServerActivityInCurrentUtterance = false;
                    _lastServerActivityStartTickMs = 0UL;
                    _speechStartTickMs = nowTick;
                    _speechEndTickMs = 0UL;
                    _lastInterimTickMs = 0UL;
                    _lastActivityTickMs = nowTick;
                }
            }
            else if (speechAutoEnded)
            {
                lock (_turnLock)
                {
                    _speechEndTickMs = nowTick;
                    _lastActivityTickMs = nowTick;
                }
            }

            if (shouldSignal)
            {
                SignalSendSafe();
            }
        }

        // Sends any partial trailing PCM followed by realtimeInput.audioStreamEnd=true cleanly.
        public void NotifySpeechEnded()
        {
            if (_disposed || !_isEnabled)
            {
                return;
            }

            ulong nowTick = NativeMethods.GetTickCount64();
            bool shouldSignal = false;

            lock (_audioLock)
            {
                if (_disposed) return;
                if (!_speechActive && _batchLen <= 0)
                {
                    return;
                }
                EndSpeechLocked(nowTick, ref shouldSignal);
            }

            lock (_turnLock)
            {
                _speechEndTickMs = nowTick;
                _lastActivityTickMs = nowTick;
            }

            if (shouldSignal)
            {
                SignalSendSafe();
            }
        }

        // RC-7: Clear pending post-speech timers when local WaveInRecorder (MIC_SILENT_CANCEL)
        // or Silero VAD (LOCAL_VAD_DROP) drops a noise burst, preventing spurious 8s WS teardown.
        internal void NotifyLocalUtteranceDroppedAsNoise()
        {
            if (_disposed) return;
            bool isStreamingNow = false;
            lock (_audioLock)
            {
                isStreamingNow = _speechActive;
            }
            if (isStreamingNow) return;

            lock (_turnLock)
            {
                if (!_sawServerActivityInCurrentUtterance && !_serverVadActive)
                {
                    _speechStartTickMs = 0UL;
                    _speechEndTickMs = 0UL;
                }
            }
        }

        // RC-7: Track consecutive Silero/ASR-confirmed real human utterances that fell back to WAV
        // with zero live server acknowledgement so a truly hung WS still recovers cleanly.
        internal void NotifyConfirmedHumanUtteranceFallback()
        {
            if (_disposed || !_isEnabled || !_isConnected) return;
            lock (_turnLock)
            {
                if (!_sawServerActivityInCurrentUtterance)
                {
                    _consecutiveUnackedConfirmedTurns++;
                }
            }
        }

        public void ResetTurn()
        {
            lock (_audioLock)
            {
                _speechActive = false;
                _trailingSilentBytes = 0;
                _batchLen = 0;
                _preRollHead = 0;
                _preRollCount = 0;
                _sendQueue.Clear();
            }

            lock (_turnLock)
            {
                _turnModelText.Length = 0;
                _lastInterimText = string.Empty;
                _lastEmittedInterim = string.Empty;
                _turnLangCode = string.Empty;
                _turnFinalEmitted = false;
                _serverVadActive = false;
                _sawServerActivityInCurrentUtterance = false;
                _lastServerActivityStartTickMs = 0UL;
                _consecutiveUnackedConfirmedTurns = 0;
                _speechStartTickMs = 0UL;
                _speechEndTickMs = 0UL;
                _lastInterimTickMs = 0UL;
            }

            if (_reconnectAfterTurn)
            {
                SignalSendSafe();
            }
        }

        public void StopSession()
        {
            SessionHandle toStop = null;
            lock (_lifecycleLock)
            {
                _sessionGen++;
                toStop = _session;
                _session = null;
                _isConnected = false;
                _activeModel = string.Empty;
                _reconnectAfterTurn = false;
                Interlocked.Exchange(ref _goAwayReceivedTickMs, 0L);

                if (toStop != null)
                {
                    CancelAndAbortSessionQuietly(toStop);
                }
            }

            ResetTurn();
            SignalSendSafe();
        }

        public void Dispose()
        {
            SessionHandle toStop = null;
            Thread workerToJoin = null;

            lock (_lifecycleLock)
            {
                if (_disposed) return;
                _disposed = true;
                _isEnabled = false;
                _sessionGen++;
                toStop = _session;
                _session = null;
                _isConnected = false;
                _activeModel = string.Empty;
                _reconnectAfterTurn = false;
                Interlocked.Exchange(ref _goAwayReceivedTickMs, 0L);

                if (toStop != null)
                {
                    workerToJoin = toStop.WorkerThread;
                    CancelAndAbortSessionQuietly(toStop);
                }
            }

            ResetTurn();
            SignalSendSafe();

            if (workerToJoin != null && workerToJoin.IsAlive && workerToJoin != Thread.CurrentThread)
            {
                try { workerToJoin.Join(1500); } catch { }
            }

            try { _sendSignal.Dispose(); } catch { }
        }

        // Deterministic protocol helper for setup payload (validated in --test-v10-gates)
        public static string BuildSetupJson(string model)
        {
            string cleanModel = (model ?? string.Empty).Trim();
            if (cleanModel.Length == 0)
            {
                cleanModel = DefaultModels[0];
            }
            if (cleanModel.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
            {
                cleanModel = cleanModel.Substring(7).Trim();
                if (cleanModel.Length == 0)
                {
                    cleanModel = DefaultModels[0];
                }
            }

            return "{\"setup\":{\"model\":\"models/" + EscapeJsonString(cleanModel) +
                "\",\"generationConfig\":{\"responseModalities\":[\"TEXT\"]}}}";
        }

        // Deterministic protocol helper for 16kHz mono PCM audio chunk frame (validated in --test-v10-gates)
        public static string BuildAudioChunkJson(byte[] pcmBytes, int length)
        {
            if (pcmBytes == null || pcmBytes.Length == 0 || length <= 0)
            {
                return string.Empty;
            }

            int effectiveLen = Math.Min(length, pcmBytes.Length);
            if (effectiveLen <= 0)
            {
                return string.Empty;
            }

            string b64 = Convert.ToBase64String(pcmBytes, 0, effectiveLen);
            return "{\"realtimeInput\":{\"audio\":{\"mimeType\":\"audio/pcm;rate=16000\",\"data\":\"" + b64 + "\"}}}";
        }

        // Deterministic server JSON parser (validated in --test-v10-gates)
        public static bool TryParseServerMessage(
            string json,
            out string interimText,
            out string finalText,
            out string langCode,
            out bool activityStart,
            out bool activityEnd,
            out bool setupComplete)
        {
            bool unusedTurnComplete;
            bool unusedGoAway;
            string unusedRawModelDelta;
            return TryParseServerMessageInternal(
                json,
                out interimText,
                out finalText,
                out langCode,
                out activityStart,
                out activityEnd,
                out setupComplete,
                out unusedTurnComplete,
                out unusedGoAway,
                out unusedRawModelDelta);
        }

        private static bool TryParseServerMessageInternal(
            string json,
            out string interimText,
            out string finalText,
            out string langCode,
            out bool activityStart,
            out bool activityEnd,
            out bool setupComplete,
            out bool turnComplete,
            out bool goAway,
            out string rawModelDelta)
        {
            interimText = string.Empty;
            finalText = string.Empty;
            langCode = string.Empty;
            activityStart = false;
            activityEnd = false;
            setupComplete = false;
            turnComplete = false;
            goAway = false;
            rawModelDelta = string.Empty;

            if (string.IsNullOrWhiteSpace(json))
            {
                return false;
            }

            Dictionary<string, object> root = null;
            try
            {
                JavaScriptSerializer js = CreateSerializer();
                root = js.DeserializeObject(json) as Dictionary<string, object>;
            }
            catch
            {
                return false;
            }

            if (root == null)
            {
                return false;
            }

            if (root.ContainsKey("setupComplete"))
            {
                setupComplete = true;
            }

            if (root.ContainsKey("goAway"))
            {
                goAway = true;
            }

            ParseVoiceActivityFields(root, ref activityStart, ref activityEnd);

            string topLang = ExtractLangCode(root);
            if (topLang.Length > 0)
            {
                langCode = topLang;
            }

            Dictionary<string, object> sc = GetDict(root, "serverContent");
            if (sc != null)
            {
                if (GetBool(sc, "turnComplete") || GetBool(sc, "generationComplete"))
                {
                    turnComplete = true;
                }

                ParseVoiceActivityFields(sc, ref activityStart, ref activityEnd);

                string scLang = ExtractLangCode(sc);
                if (scLang.Length > 0)
                {
                    langCode = scLang;
                }

                ExtractTranscriptionField(sc, "interimInputTranscription", true, ref interimText, ref finalText, ref langCode);
                ExtractTranscriptionField(sc, "inputTranscription", false, ref interimText, ref finalText, ref langCode);

                // Dedicated gemini-transcribe-live-* models with responseModalities=["TEXT"] may also emit modelTurn text
                if (interimText.Length == 0 && finalText.Length == 0)
                {
                    Dictionary<string, object> mt = GetDict(sc, "modelTurn");
                    if (mt != null)
                    {
                        string modelText = ExtractModelTurnText(mt);
                        if (modelText.Length > 0)
                        {
                            string unwrappedText;
                            string unwrappedLang;
                            UnwrapOptionalJsonTranscript(modelText, out unwrappedText, out unwrappedLang);
                            if (unwrappedLang.Length > 0 && langCode.Length == 0)
                            {
                                langCode = unwrappedLang;
                            }

                            string trimmedModel = unwrappedText.Trim();
                            if (trimmedModel.Length > 0)
                            {
                                rawModelDelta = unwrappedText;
                                if (turnComplete)
                                {
                                    finalText = trimmedModel;
                                }
                                else
                                {
                                    interimText = trimmedModel;
                                }
                            }
                        }
                    }
                }
            }

            // Fallback for unwrapped transcription frames
            if (interimText.Length == 0)
            {
                ExtractTranscriptionField(root, "interimInputTranscription", true, ref interimText, ref finalText, ref langCode);
            }
            if (finalText.Length == 0)
            {
                ExtractTranscriptionField(root, "inputTranscription", false, ref interimText, ref finalText, ref langCode);
            }

            return setupComplete ||
                   activityStart ||
                   activityEnd ||
                   interimText.Length > 0 ||
                   finalText.Length > 0 ||
                   turnComplete ||
                   goAway;
        }

        private void WritePreRollLocked(byte[] src, int offset, int count)
        {
            if (count >= PreRollBytes)
            {
                int startOff = offset + (count - PreRollBytes);
                Buffer.BlockCopy(src, startOff, _preRollRing, 0, PreRollBytes);
                _preRollHead = 0;
                _preRollCount = PreRollBytes;
                return;
            }

            int writePos = (_preRollHead + _preRollCount) % PreRollBytes;
            int firstPart = Math.Min(count, PreRollBytes - writePos);
            Buffer.BlockCopy(src, offset, _preRollRing, writePos, firstPart);

            int remaining = count - firstPart;
            if (remaining > 0)
            {
                Buffer.BlockCopy(src, offset + firstPart, _preRollRing, 0, remaining);
            }

            int total = _preRollCount + count;
            if (total > PreRollBytes)
            {
                int overflow = total - PreRollBytes;
                _preRollHead = (_preRollHead + overflow) % PreRollBytes;
                _preRollCount = PreRollBytes;
            }
            else
            {
                _preRollCount = total;
            }
        }

        private void FlushPreRollToBatchLocked(ulong nowTick, ref bool shouldSignal)
        {
            if (_preRollCount <= 0) return;

            int firstLen = Math.Min(_preRollCount, PreRollBytes - _preRollHead);
            AppendToBatchLocked(_preRollRing, _preRollHead, firstLen, nowTick, ref shouldSignal);

            int secondLen = _preRollCount - firstLen;
            if (secondLen > 0)
            {
                AppendToBatchLocked(_preRollRing, 0, secondLen, nowTick, ref shouldSignal);
            }

            _preRollHead = 0;
            _preRollCount = 0;
        }

        private void AppendToBatchLocked(byte[] src, int offset, int count, ulong nowTick, ref bool shouldSignal)
        {
            int pos = offset;
            int rem = count;

            while (rem > 0)
            {
                int space = _batchBuf.Length - _batchLen;
                int take = Math.Min(rem, space);
                Buffer.BlockCopy(src, pos, _batchBuf, _batchLen, take);
                _batchLen += take;
                pos += take;
                rem -= take;

                while (_batchLen >= FrameBytes)
                {
                    byte[] frameBytes = new byte[FrameBytes];
                    Buffer.BlockCopy(_batchBuf, 0, frameBytes, 0, FrameBytes);

                    int leftover = _batchLen - FrameBytes;
                    if (leftover > 0)
                    {
                        Buffer.BlockCopy(_batchBuf, FrameBytes, _batchBuf, 0, leftover);
                    }
                    _batchLen = leftover;

                    EnqueueOutboundLocked(new OutboundFrame(frameBytes, FrameBytes, false, nowTick));
                    shouldSignal = true;
                }
            }
        }

        private void EndSpeechLocked(ulong nowTick, ref bool shouldSignal)
        {
            int rem = _batchLen & ~1;
            if (rem > 0)
            {
                byte[] tail = new byte[rem];
                Buffer.BlockCopy(_batchBuf, 0, tail, 0, rem);
                _batchLen = 0;
                EnqueueOutboundLocked(new OutboundFrame(tail, rem, false, nowTick));
                shouldSignal = true;
            }
            else
            {
                _batchLen = 0;
            }

            EnqueueOutboundLocked(new OutboundFrame(null, 0, true, nowTick));
            shouldSignal = true;

            _speechActive = false;
            _trailingSilentBytes = 0;
            _preRollHead = 0;
            _preRollCount = 0;
        }

        private void EnqueueOutboundLocked(OutboundFrame frame)
        {
            while (_sendQueue.Count >= MaxQueuedFrames)
            {
                _sendQueue.Dequeue();
            }
            _sendQueue.Enqueue(frame);
        }

        private void SessionWorkerLoop(SessionHandle handle)
        {
            int backoffMs = InitialBackoffMs;
            int consecutiveFailures = 0;
            Random jitterRng = new Random(Environment.TickCount ^ Thread.CurrentThread.ManagedThreadId);
            HashSet<string> triedKeysForModel = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> authRejectedKeys = new HashSet<string>(StringComparer.Ordinal);
            int lastAttemptedModelIdx = -1;

            try
            {
                while (!handle.Cts.IsCancellationRequested && !_disposed)
                {
                    if (!IsCurrentSession(handle))
                    {
                        break;
                    }

                    if (!_isEnabled)
                    {
                        WaitCancelOrSignal(handle.Cts.Token, 2500);
                        continue;
                    }

                    if (_waitForSpeechBeforeReconnect)
                    {
                        if (!HasPendingAudioWork())
                        {
                            WaitCancelOrSignal(handle.Cts.Token, 30000);
                            continue;
                        }
                        _waitForSpeechBeforeReconnect = false;
                    }

                    int modelIdx = _modelIndex;
                    if (modelIdx < 0 || modelIdx >= DefaultModels.Length) modelIdx = 0;
                    string model = DefaultModels[modelIdx];

                    if (modelIdx != lastAttemptedModelIdx)
                    {
                        triedKeysForModel.Clear();
                        lastAttemptedModelIdx = modelIdx;
                    }

                    string activeKey = handle.ApiKey;
                    bool cleanIdleDisconnect;
                    bool proactiveReconnect;
                    bool modelRejected;
                    bool authRejected;
                    bool quotaRejected;
                    int rejectedHttpStatus;
                    bool everConnected = RunSingleWsConnection(
                        handle,
                        model,
                        out cleanIdleDisconnect,
                        out proactiveReconnect,
                        out modelRejected,
                        out authRejected,
                        out quotaRejected,
                        out rejectedHttpStatus);

                    if (handle.Cts.IsCancellationRequested || _disposed || !IsCurrentSession(handle))
                    {
                        break;
                    }

                    if (authRejected || quotaRejected)
                    {
                        if (authRejected && !string.IsNullOrEmpty(activeKey))
                        {
                            authRejectedKeys.Add(activeKey);
                            lock (_lifecycleLock)
                            {
                                _authFailedKeys.Add(activeKey);
                            }
                        }

                        string nextKey = TryRotateToNextHealthyGeminiKey(
                            activeKey,
                            model,
                            rejectedHttpStatus,
                            authRejected,
                            triedKeysForModel,
                            authRejectedKeys);

                        if (!string.IsNullOrEmpty(nextKey))
                        {
                            handle.ApiKey = nextKey;
                            backoffMs = InitialBackoffMs;
                            consecutiveFailures = 0;
                            TrayLogger.Log(string.Format(
                                CultureInfo.InvariantCulture,
                                "LIVE_ASR_KEY_ROTATED model={0} reason={1}",
                                model,
                                authRejected
                                    ? ("http_" + (rejectedHttpStatus > 0 ? rejectedHttpStatus.ToString(CultureInfo.InvariantCulture) : "403"))
                                    : "http_429"));
                            continue;
                        }

                        if (authRejected)
                        {
                            lock (_lifecycleLock)
                            {
                                _authFailed = true;
                                _authFailedKey = activeKey;
                            }
                            _isConnected = false;
                            _activeModel = string.Empty;
                            TrayLogger.Log("LIVE_ASR_AUTH_HALT model=" + model + " reason=http_401_403");
                            break;
                        }

                        consecutiveFailures++;
                        if (DefaultModels.Length > 1 && consecutiveFailures < DefaultModels.Length)
                        {
                            int nextModelIdx = (modelIdx + 1) % DefaultModels.Length;
                            string nextModel = DefaultModels[nextModelIdx];
                            string freshKeyForNextModel = FindFirstHealthyGeminiKeyForModel(nextModel, authRejectedKeys);
                            if (!string.IsNullOrEmpty(freshKeyForNextModel))
                            {
                                handle.ApiKey = freshKeyForNextModel;
                                SecurityPolicy.RegisterRuntimeSecret(freshKeyForNextModel);
                            }
                            _modelIndex = nextModelIdx;
                            TrayLogger.Log(string.Format(
                                CultureInfo.InvariantCulture,
                                "LIVE_ASR_QUOTA_MODEL_ROTATE from={0} to={1}",
                                model,
                                nextModel));
                            continue;
                        }

                        _isConnected = false;
                        _activeModel = string.Empty;
                        TrayLogger.Log(string.Format(
                            CultureInfo.InvariantCulture,
                            "LIVE_ASR_QUOTA_BACKOFF model={0} backoff_ms={1}",
                            model,
                            MaxBackoffMs));
                        if (!WaitBackoff(handle.Cts.Token, MaxBackoffMs))
                        {
                            break;
                        }
                        triedKeysForModel.Clear();
                        backoffMs = MaxBackoffMs;
                        continue;
                    }

                    if (everConnected)
                    {
                        backoffMs = InitialBackoffMs;
                        consecutiveFailures = 0;
                        triedKeysForModel.Clear();
                    }
                    else
                    {
                        consecutiveFailures++;
                        if (modelRejected || consecutiveFailures >= 2)
                        {
                            _modelIndex = (modelIdx + 1) % DefaultModels.Length;
                        }
                    }

                    if (proactiveReconnect)
                    {
                        TrayLogger.Log("LIVE_ASR_PROACTIVE_RECONNECT model=" + model);
                        continue;
                    }

                    if (cleanIdleDisconnect)
                    {
                        // Server closed an idle session cleanly — sleep at 0% CPU/network until next speech or StartSessionAsync
                        _waitForSpeechBeforeReconnect = true;
                        if (HasPendingAudioWork())
                        {
                            _waitForSpeechBeforeReconnect = false;
                        }
                        else
                        {
                            continue;
                        }
                    }

                    // On HTTP 404/model rejection with another fallback model untried, rotate immediately
                    if (modelRejected && consecutiveFailures < DefaultModels.Length && DefaultModels.Length > 1)
                    {
                        TrayLogger.Log(string.Format(
                            CultureInfo.InvariantCulture,
                            "LIVE_ASR_MODEL_ROTATE from={0} to={1}",
                            model,
                            DefaultModels[_modelIndex]));
                        continue;
                    }

                    int jitter = jitterRng.Next(0, 250);
                    int sleepMs = backoffMs + jitter;
                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "LIVE_ASR_RECONNECT_WAIT model={0} backoff_ms={1} fails={2}",
                        model,
                        sleepMs,
                        consecutiveFailures));

                    // R4: Backoff sleep waits STRICTLY on cancellation (NEVER on _sendSignal!)
                    if (!WaitBackoff(handle.Cts.Token, sleepMs))
                    {
                        break;
                    }

                    backoffMs = Math.Min(MaxBackoffMs, backoffMs * 2);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                TrayLogger.Log("LIVE_ASR_WORKER_EX " + SanitizeError(ex));
            }
            finally
            {
                if (IsCurrentSession(handle))
                {
                    _isConnected = false;
                    _activeModel = string.Empty;
                }
                try { handle.Cts.Dispose(); } catch { }
            }
        }

        private bool RunSingleWsConnection(
            SessionHandle handle,
            string model,
            out bool cleanIdleDisconnect,
            out bool proactiveReconnect,
            out bool modelRejected,
            out bool authRejected,
            out bool quotaRejected,
            out int rejectedHttpStatus)
        {
            cleanIdleDisconnect = false;
            proactiveReconnect = false;
            modelRejected = false;
            authRejected = false;
            quotaRejected = false;
            rejectedHttpStatus = 0;

            _reconnectAfterTurn = false;
            Interlocked.Exchange(ref _goAwayReceivedTickMs, 0L);
            ResetTurnStateForDisconnect();

            Uri wsUri;
            try
            {
                string fullUrl = BidiWsBaseUrl + "?key=" + Uri.EscapeDataString(handle.ApiKey);
                wsUri = new Uri(fullUrl);
            }
            catch
            {
                TrayLogger.Log("LIVE_ASR_URI_ERR");
                return false;
            }

            if (!SecurityPolicy.IsAllowedGeminiWsHost(wsUri))
            {
                TrayLogger.Log("LIVE_ASR_HOST_BLOCKED");
                return false;
            }

            ClientWebSocket ws = null;
            CancellationTokenSource connCts = null;
            Task receiveTask = null;
            Stopwatch sessionSw = Stopwatch.StartNew();
            ReceiveOutcome recvOutcome = new ReceiveOutcome();
            bool connectedAndSetup = false;

            try
            {
                ws = new ClientWebSocket();
                try { ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(25); } catch { }

                lock (_lifecycleLock)
                {
                    if (_disposed || handle.Cts.IsCancellationRequested || !IsCurrentSession(handle))
                    {
                        return false;
                    }
                    handle.ActiveSocket = ws;
                }

                connCts = CancellationTokenSource.CreateLinkedTokenSource(handle.Cts.Token);

                // Step 1: Connect WebSocket
                using (CancellationTokenSource connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(connCts.Token))
                {
                    connectTimeout.CancelAfter(ConnectTimeoutMs);
                    ws.ConnectAsync(wsUri, connectTimeout.Token).GetAwaiter().GetResult();
                }

                // Step 2: Send setup handshake
                string setupJson = BuildSetupJson(model);
                SendTextFrameSync(ws, setupJson, connCts.Token, SetupTimeoutMs);

                // Step 3: Wait for setupComplete
                bool gotSetup = false;
                using (CancellationTokenSource setupTimeout = CancellationTokenSource.CreateLinkedTokenSource(connCts.Token))
                {
                    setupTimeout.CancelAfter(SetupTimeoutMs);
                    while (!gotSetup && ws.State == WebSocketState.Open && !setupTimeout.IsCancellationRequested)
                    {
                        WebSocketMessageType msgType;
                        WebSocketCloseStatus? closeStatus;
                        string closeDesc;
                        string rawMsg = ReceiveCompleteTextMessage(ws, setupTimeout.Token, out msgType, out closeStatus, out closeDesc);

                        if (msgType == WebSocketMessageType.Close)
                        {
                            string safeDesc = SecurityPolicy.ScrubSecretsForLog(closeDesc ?? string.Empty);
                            if (IsAuthCloseDescription(safeDesc))
                            {
                                authRejected = true;
                                rejectedHttpStatus = safeDesc.IndexOf("401", StringComparison.Ordinal) >= 0 ? 401 : 403;
                            }
                            else if (IsQuotaCloseDescription(safeDesc))
                            {
                                quotaRejected = true;
                                rejectedHttpStatus = 429;
                            }
                            else if ((closeStatus.HasValue && closeStatus.Value == WebSocketCloseStatus.PolicyViolation) ||
                                     IsModelNotFoundCloseDescription(safeDesc))
                            {
                                modelRejected = true;
                            }
                            TrayLogger.Log(string.Format(
                                CultureInfo.InvariantCulture,
                                "LIVE_ASR_SETUP_CLOSED model={0} status={1} desc={2}",
                                model,
                                closeStatus.HasValue ? closeStatus.Value.ToString() : "none",
                                safeDesc));
                            return false;
                        }

                        if (!string.IsNullOrEmpty(rawMsg))
                        {
                            string it;
                            string ft;
                            string lc;
                            bool actStart;
                            bool actEnd;
                            bool setupOk;
                            bool turnDone;
                            bool goAway;
                            string rawDelta;
                            if (TryParseServerMessageInternal(
                                rawMsg,
                                out it,
                                out ft,
                                out lc,
                                out actStart,
                                out actEnd,
                                out setupOk,
                                out turnDone,
                                out goAway,
                                out rawDelta))
                            {
                                if (setupOk)
                                {
                                    gotSetup = true;
                                }
                            }
                        }
                    }
                }

                if (!gotSetup || ws.State != WebSocketState.Open)
                {
                    TrayLogger.Log("LIVE_ASR_SETUP_TIMEOUT model=" + model);
                    return false;
                }

                if (!HasPendingAudioWork())
                {
                    ResetTurnStateForDisconnect();
                }

                connectedAndSetup = true;
                _activeModel = model;
                _isConnected = true;

                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "LIVE_ASR_CONNECTED model={0} setup_ms={1}",
                    model,
                    sessionSw.ElapsedMilliseconds));

                // Step 4: Start single dedicated receive loop for this WebSocket
                ClientWebSocket recvWs = ws;
                CancellationTokenSource recvConnCts = connCts;
                Stopwatch recvSessionSw = sessionSw;
                receiveTask = Task.Factory.StartNew(delegate()
                {
                    ReceiveLoop(recvWs, recvConnCts, model, recvSessionSw, recvOutcome);
                }, TaskCreationOptions.LongRunning);

                // Step 5: Outbound streaming send loop
                WaitHandle[] waitHandles = new WaitHandle[] { connCts.Token.WaitHandle, _sendSignal };
                while (!connCts.IsCancellationRequested && ws.State == WebSocketState.Open && !_disposed)
                {
                    ulong nowLoopTick = NativeMethods.GetTickCount64();
                    if (_reconnectAfterTurn)
                    {
                        long goAwayStartRaw = Interlocked.Read(ref _goAwayReceivedTickMs);
                        ulong goAwayStart = unchecked((ulong)goAwayStartRaw);
                        bool drainedTimeout = (goAwayStart > 0UL && nowLoopTick >= goAwayStart && (nowLoopTick - goAwayStart) >= GoAwayMaxDrainMs);
                        if (!IsUtteranceInFlight() || drainedTimeout)
                        {
                            TrayLogger.Log(string.Format(
                                CultureInfo.InvariantCulture,
                                "LIVE_ASR_GOAWAY_RECONNECT model={0} reason={1}",
                                model,
                                drainedTimeout ? "drain_timeout" : "turn_drained"));
                            _reconnectAfterTurn = false;
                            recvOutcome.ProactiveReconnect = true;
                            break;
                        }
                    }

                    ulong postSpeechStallMs;
                    bool awaitingPostSpeechFinal = TryGetPostSpeechStallMs(nowLoopTick, out postSpeechStallMs);
                    if (awaitingPostSpeechFinal && ShouldTriggerStaleRefresh(0, 0L, postSpeechStallMs))
                    {
                        ResetTurnStateForDisconnect();
                        TrayLogger.Log(string.Format(
                            CultureInfo.InvariantCulture,
                            "LIVE_ASR_STALE_REFRESH model={0} reason=post_speech_stall stall_ms={1}",
                            model,
                            postSpeechStallMs));
                        _reconnectAfterTurn = false;
                        recvOutcome.ProactiveReconnect = true;
                        break;
                    }

                    if (!_isEnabled)
                    {
                        WaitHandle.WaitAny(waitHandles, 1000);
                        continue;
                    }

                    OutboundFrame frame = TryDequeueFreshFrame();
                    if (frame == null)
                    {
                        int waitMs = _reconnectAfterTurn ? 250 : (awaitingPostSpeechFinal ? 500 : 1500);
                        WaitHandle.WaitAny(waitHandles, waitMs);
                        continue;
                    }

                    string payload = frame.IsAudioStreamEnd
                        ? "{\"realtimeInput\":{\"audioStreamEnd\":true}}"
                        : BuildAudioChunkJson(frame.PcmBytes, frame.Length);

                    if (payload.Length == 0)
                    {
                        continue;
                    }

                    SendTextFrameSync(ws, payload, connCts.Token, SendTimeoutMs);
                }

                try { connCts.Cancel(); } catch { }
                if (receiveTask != null)
                {
                    try { receiveTask.Wait(700); } catch { }
                }

                if (recvOutcome.AuthRejected)
                {
                    authRejected = true;
                    rejectedHttpStatus = recvOutcome.RejectedHttpStatus;
                }
                if (recvOutcome.QuotaRejected)
                {
                    quotaRejected = true;
                    rejectedHttpStatus = recvOutcome.RejectedHttpStatus > 0 ? recvOutcome.RejectedHttpStatus : 429;
                }

                if (recvOutcome.ProactiveReconnect)
                {
                    proactiveReconnect = true;
                }
                else if ((recvOutcome.ServerGoAway || recvOutcome.CleanServerClose) &&
                         sessionSw.ElapsedMilliseconds >= CleanIdleCloseThresholdMs)
                {
                    cleanIdleDisconnect = true;
                }
            }
            catch (OperationCanceledException)
            {
                if (recvOutcome.ProactiveReconnect)
                {
                    proactiveReconnect = true;
                }
                else if (connectedAndSetup && !handle.Cts.IsCancellationRequested && sessionSw.ElapsedMilliseconds >= CleanIdleCloseThresholdMs)
                {
                    cleanIdleDisconnect = true;
                }
            }
            catch (WebSocketException wex)
            {
                int httpStatus = ExtractHttpStatusCode(wex);
                string safeErr = SanitizeError(wex);
                if (httpStatus == 401 || httpStatus == 403)
                {
                    authRejected = true;
                    rejectedHttpStatus = httpStatus;
                }
                else if (httpStatus == 429)
                {
                    quotaRejected = true;
                    rejectedHttpStatus = 429;
                }
                else if (httpStatus == 404 || httpStatus == 400)
                {
                    modelRejected = true;
                }
                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "LIVE_ASR_WS_ERR model={0} http={1} err={2}",
                    model,
                    httpStatus,
                    safeErr));
            }
            catch (Exception ex)
            {
                int httpStatus = ExtractHttpStatusCode(ex);
                string safeErr = SanitizeError(ex);
                if (httpStatus == 401 || httpStatus == 403)
                {
                    authRejected = true;
                    rejectedHttpStatus = httpStatus;
                }
                else if (httpStatus == 429)
                {
                    quotaRejected = true;
                    rejectedHttpStatus = 429;
                }
                else if (httpStatus == 404 || httpStatus == 400)
                {
                    modelRejected = true;
                }
                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "LIVE_ASR_CONN_ERR model={0} http={1} err={2}",
                    model,
                    httpStatus,
                    safeErr));
            }
            finally
            {
                _isConnected = false;
                _reconnectAfterTurn = false;
                Interlocked.Exchange(ref _goAwayReceivedTickMs, 0L);

                ResetTurnStateForDisconnect();

                if (connCts != null)
                {
                    try { connCts.Cancel(); } catch { }
                }

                if (ws != null)
                {
                    CloseOrAbortSocketQuietly(ws);
                }

                if (receiveTask != null)
                {
                    try { receiveTask.Wait(500); } catch { }
                }

                lock (_lifecycleLock)
                {
                    if (handle.ActiveSocket == ws)
                    {
                        handle.ActiveSocket = null;
                    }
                }

                if (ws != null)
                {
                    try { ws.Dispose(); } catch { }
                }
                if (connCts != null)
                {
                    try { connCts.Dispose(); } catch { }
                }
            }

            return connectedAndSetup;
        }

        private void ReceiveLoop(
            ClientWebSocket ws,
            CancellationTokenSource connCts,
            string model,
            Stopwatch sessionSw,
            ReceiveOutcome outcome)
        {
            int consecutiveSlowTurns = 0;
            try
            {
                while (!connCts.IsCancellationRequested && ws.State == WebSocketState.Open && !_disposed)
                {
                    WebSocketMessageType msgType;
                    WebSocketCloseStatus? closeStatus;
                    string closeDesc;
                    string rawMsg = ReceiveCompleteTextMessage(ws, connCts.Token, out msgType, out closeStatus, out closeDesc);

                    if (msgType == WebSocketMessageType.Close)
                    {
                        string safeDesc = SecurityPolicy.ScrubSecretsForLog(closeDesc ?? string.Empty);
                        bool authClose = IsAuthCloseDescription(safeDesc);
                        bool quotaClose = !authClose && IsQuotaCloseDescription(safeDesc);
                        if (authClose)
                        {
                            outcome.AuthRejected = true;
                            outcome.RejectedHttpStatus = safeDesc.IndexOf("401", StringComparison.Ordinal) >= 0 ? 401 : 403;
                        }
                        else if (quotaClose)
                        {
                            outcome.QuotaRejected = true;
                            outcome.RejectedHttpStatus = 429;
                        }
                        else
                        {
                            outcome.CleanServerClose = !closeStatus.HasValue ||
                                                       closeStatus.Value == WebSocketCloseStatus.NormalClosure ||
                                                       closeStatus.Value == WebSocketCloseStatus.EndpointUnavailable;
                        }

                        // If GOAWAY was received mid-utterance and server closed before final, flush accumulated partial text
                        if ((_reconnectAfterTurn || outcome.ServerGoAway) && !authClose && !quotaClose)
                        {
                            string flushFinal = null;
                            string flushLang = string.Empty;
                            long flushLatencyMs = 0L;
                            lock (_turnLock)
                            {
                                if (!_turnFinalEmitted)
                                {
                                    string partial = _turnModelText.Length > 0
                                        ? _turnModelText.ToString().Trim()
                                        : _lastInterimText.Trim();
                                    if (partial.Length > 0)
                                    {
                                        flushFinal = partial;
                                        flushLang = _turnLangCode;
                                        flushLatencyMs = ComputeLatencyMsLocked();
                                    }
                                }
                                _turnModelText.Length = 0;
                                _lastInterimText = string.Empty;
                                _lastEmittedInterim = string.Empty;
                                _lastInterimTickMs = 0UL;
                                _serverVadActive = false;
                                _sawServerActivityInCurrentUtterance = false;
                                _lastServerActivityStartTickMs = 0UL;
                                _turnLangCode = string.Empty;
                                _turnFinalEmitted = false;
                                _speechStartTickMs = 0UL;
                                _speechEndTickMs = 0UL;
                            }
                            if (!string.IsNullOrEmpty(flushFinal))
                            {
                                RaiseFinalTranscriptReady(flushFinal, flushLang, flushLatencyMs);
                            }
                            _reconnectAfterTurn = false;
                            outcome.ProactiveReconnect = true;
                        }

                        TrayLogger.Log(string.Format(
                            CultureInfo.InvariantCulture,
                            "LIVE_ASR_CLOSED model={0} status={1} desc={2}",
                            model,
                            closeStatus.HasValue ? closeStatus.Value.ToString() : "none",
                            safeDesc));
                        break;
                    }

                    if (string.IsNullOrEmpty(rawMsg))
                    {
                        continue;
                    }

                    string interimText;
                    string finalText;
                    string langCode;
                    bool actStart;
                    bool actEnd;
                    bool setupOk;
                    bool turnDone;
                    bool goAway;
                    string rawModelDelta;

                    if (!TryParseServerMessageInternal(
                        rawMsg,
                        out interimText,
                        out finalText,
                        out langCode,
                        out actStart,
                        out actEnd,
                        out setupOk,
                        out turnDone,
                        out goAway,
                        out rawModelDelta))
                    {
                        continue;
                    }

                    ulong nowTick = NativeMethods.GetTickCount64();

                    if (goAway)
                    {
                        outcome.ServerGoAway = true;
                        _reconnectAfterTurn = true;
                        Interlocked.CompareExchange(ref _goAwayReceivedTickMs, unchecked((long)nowTick), 0L);
                    }

                    if (actStart)
                    {
                        lock (_turnLock)
                        {
                            _serverVadActive = true;
                            _sawServerActivityInCurrentUtterance = true;
                            _lastServerActivityStartTickMs = nowTick;
                            _consecutiveUnackedConfirmedTurns = 0;
                            _lastActivityTickMs = nowTick;
                        }
                        RaiseServerVoiceActivityChanged(true);
                    }
                    if (actEnd)
                    {
                        lock (_turnLock)
                        {
                            _serverVadActive = false;
                            if (_sawServerActivityInCurrentUtterance)
                            {
                                _lastServerActivityStartTickMs = nowTick;
                            }
                            _lastActivityTickMs = nowTick;
                        }
                        RaiseServerVoiceActivityChanged(false);
                    }

                    string emitInterim = null;
                    string emitFinal = null;
                    string emitLang = string.Empty;
                    long emitLatencyMs = 0L;
                    long emitPostSpeechLatencyMs = 0L;
                    bool turnCompletedNow = false;

                    lock (_turnLock)
                    {
                        if (langCode.Length > 0)
                        {
                            _turnLangCode = langCode;
                        }

                        if (rawModelDelta.Length > 0 && finalText.Length == 0)
                        {
                            _turnModelText.Append(rawModelDelta);
                            string combinedInterim = _turnModelText.ToString().Trim();
                            if (combinedInterim.Length > 0)
                            {
                                _lastInterimText = combinedInterim;
                                _lastInterimTickMs = nowTick;
                                _sawServerActivityInCurrentUtterance = true;
                                _lastServerActivityStartTickMs = nowTick;
                                _consecutiveUnackedConfirmedTurns = 0;
                                _lastActivityTickMs = nowTick;
                                if (!string.Equals(combinedInterim, _lastEmittedInterim, StringComparison.Ordinal))
                                {
                                    _lastEmittedInterim = combinedInterim;
                                    emitInterim = combinedInterim;
                                }
                            }
                        }
                        else if (interimText.Length > 0)
                        {
                            _lastInterimText = interimText;
                            _lastInterimTickMs = nowTick;
                            _sawServerActivityInCurrentUtterance = true;
                            _lastServerActivityStartTickMs = nowTick;
                            _consecutiveUnackedConfirmedTurns = 0;
                            _lastActivityTickMs = nowTick;
                            if (!string.Equals(interimText, _lastEmittedInterim, StringComparison.Ordinal))
                            {
                                _lastEmittedInterim = interimText;
                                emitInterim = interimText;
                            }
                        }

                        if (finalText.Length > 0)
                        {
                            string resolvedFinal = finalText;
                            if (rawModelDelta.Length > 0 && _turnModelText.Length > 0)
                            {
                                string prefix = _turnModelText.ToString();
                                if (!finalText.StartsWith(prefix.Trim(), StringComparison.OrdinalIgnoreCase))
                                {
                                    _turnModelText.Append(rawModelDelta);
                                    resolvedFinal = _turnModelText.ToString().Trim();
                                }
                            }

                            emitFinal = resolvedFinal;
                            emitLang = langCode.Length > 0 ? langCode : _turnLangCode;
                            emitLatencyMs = ComputeLatencyMsLocked();
                            emitPostSpeechLatencyMs = (_speechEndTickMs > 0UL && nowTick >= _speechEndTickMs)
                                ? (long)(nowTick - _speechEndTickMs)
                                : 0L;
                            turnCompletedNow = true;

                            _turnModelText.Length = 0;
                            _lastInterimText = string.Empty;
                            _lastEmittedInterim = string.Empty;
                            _lastInterimTickMs = 0UL;
                            _lastActivityTickMs = nowTick;
                            _serverVadActive = false;
                            _sawServerActivityInCurrentUtterance = false;
                            _lastServerActivityStartTickMs = 0UL;
                            _consecutiveUnackedConfirmedTurns = 0;
                            if (turnDone)
                            {
                                _turnLangCode = string.Empty;
                                _turnFinalEmitted = false;
                            }
                            else
                            {
                                _turnFinalEmitted = true;
                            }
                            _speechStartTickMs = 0UL;
                            _speechEndTickMs = 0UL;
                        }
                        else if (turnDone)
                        {
                            turnCompletedNow = true;
                            if (!_turnFinalEmitted)
                            {
                                string fallbackFinal = _turnModelText.Length > 0
                                    ? _turnModelText.ToString().Trim()
                                    : _lastInterimText.Trim();
                                if (fallbackFinal.Length > 0)
                                {
                                    emitFinal = fallbackFinal;
                                    emitLang = langCode.Length > 0 ? langCode : _turnLangCode;
                                    emitLatencyMs = ComputeLatencyMsLocked();
                                    emitPostSpeechLatencyMs = (_speechEndTickMs > 0UL && nowTick >= _speechEndTickMs)
                                        ? (long)(nowTick - _speechEndTickMs)
                                        : 0L;
                                }
                            }

                            _turnModelText.Length = 0;
                            _lastInterimText = string.Empty;
                            _lastEmittedInterim = string.Empty;
                            _lastInterimTickMs = 0UL;
                            _lastActivityTickMs = nowTick;
                            _serverVadActive = false;
                            _sawServerActivityInCurrentUtterance = false;
                            _lastServerActivityStartTickMs = 0UL;
                            _consecutiveUnackedConfirmedTurns = 0;
                            _turnLangCode = string.Empty;
                            _turnFinalEmitted = false;
                            _speechStartTickMs = 0UL;
                            _speechEndTickMs = 0UL;
                        }
                    }

                    if (!string.IsNullOrEmpty(emitInterim))
                    {
                        RaiseInterimTranscriptUpdated(emitInterim);
                    }

                    bool staleLatencyRefresh = false;
                    if (!string.IsNullOrEmpty(emitFinal))
                    {
                        RaiseFinalTranscriptReady(emitFinal, emitLang, emitLatencyMs);
                        if (emitPostSpeechLatencyMs > StaleTurnLatencyThresholdMs)
                        {
                            consecutiveSlowTurns++;
                            if (ShouldTriggerStaleRefresh(consecutiveSlowTurns, emitPostSpeechLatencyMs, 0UL))
                            {
                                staleLatencyRefresh = true;
                            }
                        }
                        else
                        {
                            consecutiveSlowTurns = 0;
                        }
                    }

                    if (goAway)
                    {
                        bool inFlight = IsUtteranceInFlight();
                        TrayLogger.Log(string.Format(
                            CultureInfo.InvariantCulture,
                            "LIVE_ASR_GOAWAY model={0} inflight={1} action={2}",
                            model,
                            inFlight,
                            inFlight ? "defer_until_final" : "reconnect_now"));
                        if (!inFlight)
                        {
                            _reconnectAfterTurn = false;
                            outcome.ProactiveReconnect = turnCompletedNow || !ShouldSleepIdleAfterGoAway(sessionSw);
                            break;
                        }
                    }
                    else if (_reconnectAfterTurn && (turnCompletedNow || !IsUtteranceInFlight()))
                    {
                        TrayLogger.Log(string.Format(
                            CultureInfo.InvariantCulture,
                            "LIVE_ASR_GOAWAY_RECONNECT model={0} reason={1}",
                            model,
                            turnCompletedNow ? "turn_completed" : "idle"));
                        _reconnectAfterTurn = false;
                        outcome.ProactiveReconnect = true;
                        break;
                    }
                    else if (staleLatencyRefresh)
                    {
                        bool inFlight = IsUtteranceInFlight();
                        TrayLogger.Log(string.Format(
                            CultureInfo.InvariantCulture,
                            "LIVE_ASR_STALE_REFRESH model={0} reason=consecutive_high_latency slow_turns={1} latency_ms={2} inflight={3} action={4}",
                            model,
                            consecutiveSlowTurns,
                            emitPostSpeechLatencyMs,
                            inFlight,
                            inFlight ? "defer_until_final" : "reconnect_now"));
                        if (!inFlight)
                        {
                            _reconnectAfterTurn = false;
                            outcome.ProactiveReconnect = true;
                            break;
                        }
                        _reconnectAfterTurn = true;
                        Interlocked.CompareExchange(ref _goAwayReceivedTickMs, unchecked((long)nowTick), 0L);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!connCts.IsCancellationRequested && !_disposed)
                {
                    TrayLogger.Log("LIVE_ASR_RECV_ERR model=" + model + " err=" + SanitizeError(ex));
                }
            }
            finally
            {
                try { connCts.Cancel(); } catch { }
                SignalSendSafe();
            }
        }

        internal void ResetTurnStateForDisconnect()
        {
            lock (_turnLock)
            {
                _turnModelText.Length = 0;
                _lastInterimText = string.Empty;
                _lastEmittedInterim = string.Empty;
                _lastInterimTickMs = 0UL;
                _serverVadActive = false;
                _sawServerActivityInCurrentUtterance = false;
                _lastServerActivityStartTickMs = 0UL;
                _consecutiveUnackedConfirmedTurns = 0;
                _turnLangCode = string.Empty;
                _turnFinalEmitted = false;
                _speechStartTickMs = 0UL;
                _speechEndTickMs = 0UL;
            }
        }

        internal static bool ShouldTriggerStaleRefresh(
            int consecutiveSlowTurns,
            long lastTurnPostSpeechLatencyMs,
            ulong postSpeechStallMs)
        {
            if (postSpeechStallMs > StalePostSpeechStallMs)
            {
                return true;
            }
            if (consecutiveSlowTurns >= StaleTurnConsecutiveThreshold &&
                lastTurnPostSpeechLatencyMs > StaleTurnLatencyThresholdMs)
            {
                return true;
            }
            return false;
        }

        // RC-7: Suppress LIVE_ASR_STALE_REFRESH teardown on 0-frame noise bursts after audioStreamEnd
        // when the server never emitted ACTIVITY_START or interim text (unless >=3 confirmed human
        // utterances also received zero live server output).
        internal static bool ShouldTriggerPostSpeechStallRefresh(
            bool sawServerActivityOrInterim,
            ulong postSpeechStallMs,
            int consecutiveUnackedConfirmedTurns)
        {
            if (postSpeechStallMs <= StalePostSpeechStallMs)
            {
                return false;
            }
            if (sawServerActivityOrInterim)
            {
                return true;
            }
            return consecutiveUnackedConfirmedTurns >= UnackedConfirmedTurnsStallThreshold;
        }

        private bool TryGetPostSpeechStallMs(ulong nowTickMs, out ulong stallMs)
        {
            stallMs = 0UL;
            lock (_audioLock)
            {
                if (_speechActive || _batchLen > 0 || _sendQueue.Count > 0)
                {
                    return false;
                }
            }
            lock (_turnLock)
            {
                if (_speechEndTickMs == 0UL || _turnFinalEmitted)
                {
                    return false;
                }
                if (nowTickMs >= _speechEndTickMs)
                {
                    ulong elapsed = nowTickMs - _speechEndTickMs;
                    if (!_sawServerActivityInCurrentUtterance &&
                        _consecutiveUnackedConfirmedTurns < UnackedConfirmedTurnsStallThreshold)
                    {
                        if (elapsed > StalePostSpeechStallMs)
                        {
                            // Cleanly expire silent 0-frame noise turn without tearing down healthy WS
                            _speechStartTickMs = 0UL;
                            _speechEndTickMs = 0UL;
                        }
                        return false;
                    }
                    stallMs = elapsed;
                    return true;
                }
            }
            return false;
        }

        private bool IsUtteranceInFlight()
        {
            lock (_audioLock)
            {
                if (_speechActive || _batchLen > 0 || _sendQueue.Count > 0)
                {
                    return true;
                }
            }
            ulong nowTick = NativeMethods.GetTickCount64();
            lock (_turnLock)
            {
                if (_turnModelText.Length > 0 ||
                    _lastInterimText.Length > 0 ||
                    _serverVadActive)
                {
                    return true;
                }
                if (_sawServerActivityInCurrentUtterance && (_speechStartTickMs > 0UL || _speechEndTickMs > 0UL))
                {
                    return true;
                }
                if (_speechEndTickMs > 0UL && nowTick >= _speechEndTickMs && (nowTick - _speechEndTickMs) < 1500UL)
                {
                    return true;
                }
            }
            return false;
        }

        private bool ShouldSleepIdleAfterGoAway(Stopwatch sessionSw)
        {
            if (HasPendingAudioWork())
            {
                return false;
            }
            if (sessionSw == null || sessionSw.ElapsedMilliseconds < CleanIdleCloseThresholdMs)
            {
                return false;
            }
            ulong lastAct;
            lock (_turnLock)
            {
                lastAct = _lastActivityTickMs;
            }
            if (lastAct == 0UL)
            {
                return true;
            }
            ulong now = NativeMethods.GetTickCount64();
            return now >= lastAct && (long)(now - lastAct) >= CleanIdleCloseThresholdMs;
        }

        private static string ResolveVaultEntryIdForKey(string rawApiKey)
        {
            if (string.IsNullOrEmpty(rawApiKey)) return string.Empty;
            try
            {
                List<ProviderKeyEntry> entries = ProviderVault.LoadEntries();
                if (entries != null)
                {
                    for (int i = 0; i < entries.Count; i++)
                    {
                        ProviderKeyEntry e = entries[i];
                        if (e != null &&
                            !string.IsNullOrEmpty(e.ApiKey) &&
                            string.Equals(e.ApiKey.Trim(), rawApiKey, StringComparison.Ordinal))
                        {
                            return e.Id ?? string.Empty;
                        }
                    }
                }
            }
            catch { }
            return string.Empty;
        }

        private static string FindFirstHealthyGeminiKeyForModel(string model, HashSet<string> authRejectedKeys)
        {
            try
            {
                string primaryKey = (ProviderVault.GetPrimaryGeminiKey() ?? string.Empty).Trim();
                if (primaryKey.Length > 0 && (authRejectedKeys == null || !authRejectedKeys.Contains(primaryKey)))
                {
                    string primaryId = ResolveVaultEntryIdForKey(primaryKey);
                    if (string.IsNullOrEmpty(primaryId) || !ProviderVault.IsKeyModelOnCooldown(primaryId, model))
                    {
                        return primaryKey;
                    }
                }

                List<ProviderKeyEntry> healthy = ProviderVault.GetActiveHealthyKeys(ProviderVault.ProviderGemini, model);
                if (healthy != null)
                {
                    for (int i = 0; i < healthy.Count; i++)
                    {
                        ProviderKeyEntry e = healthy[i];
                        if (e == null || string.IsNullOrEmpty(e.ApiKey)) continue;
                        string candidate = e.ApiKey.Trim();
                        if (candidate.Length > 0 && (authRejectedKeys == null || !authRejectedKeys.Contains(candidate)))
                        {
                            return candidate;
                        }
                    }
                }
            }
            catch { }
            return string.Empty;
        }

        private static string TryRotateToNextHealthyGeminiKey(
            string failedApiKey,
            string model,
            int httpStatus,
            bool isAuthFailure,
            HashSet<string> triedKeysForModel,
            HashSet<string> authRejectedKeys)
        {
            if (!string.IsNullOrEmpty(failedApiKey) && triedKeysForModel != null)
            {
                triedKeysForModel.Add(failedApiKey);
            }

            try
            {
                string entryId = ResolveVaultEntryIdForKey(failedApiKey);
                if (!string.IsNullOrEmpty(entryId))
                {
                    int cooldownSec = isAuthFailure ? KeyCooldownAuthSec : KeyCooldownQuotaSec;
                    string reason = isAuthFailure
                        ? ("live_asr_http_" + (httpStatus > 0 ? httpStatus.ToString(CultureInfo.InvariantCulture) : "403"))
                        : "live_asr_http_429";
                    ProviderVault.MarkKeyModelCooldown(entryId, model, cooldownSec, reason);
                    if (isAuthFailure)
                    {
                        ProviderVault.MarkKeyModelCooldown(entryId, "*", cooldownSec, reason);
                    }
                }

                string primaryKey = (ProviderVault.GetPrimaryGeminiKey() ?? string.Empty).Trim();
                if (primaryKey.Length > 0 &&
                    !string.Equals(primaryKey, failedApiKey, StringComparison.Ordinal) &&
                    (triedKeysForModel == null || !triedKeysForModel.Contains(primaryKey)) &&
                    (authRejectedKeys == null || !authRejectedKeys.Contains(primaryKey)))
                {
                    string primaryId = ResolveVaultEntryIdForKey(primaryKey);
                    if (string.IsNullOrEmpty(primaryId) || !ProviderVault.IsKeyModelOnCooldown(primaryId, model))
                    {
                        SecurityPolicy.RegisterRuntimeSecret(primaryKey);
                        return primaryKey;
                    }
                }

                List<ProviderKeyEntry> healthy = ProviderVault.GetActiveHealthyKeys(ProviderVault.ProviderGemini, model);
                if (healthy != null)
                {
                    for (int i = 0; i < healthy.Count; i++)
                    {
                        ProviderKeyEntry e = healthy[i];
                        if (e == null || string.IsNullOrEmpty(e.ApiKey)) continue;
                        string candidate = e.ApiKey.Trim();
                        if (candidate.Length == 0) continue;
                        if (string.Equals(candidate, failedApiKey, StringComparison.Ordinal)) continue;
                        if (triedKeysForModel != null && triedKeysForModel.Contains(candidate)) continue;
                        if (authRejectedKeys != null && authRejectedKeys.Contains(candidate)) continue;
                        SecurityPolicy.RegisterRuntimeSecret(candidate);
                        return candidate;
                    }
                }
            }
            catch { }

            return string.Empty;
        }

        private long ComputeLatencyMsLocked()
        {
            ulong now = NativeMethods.GetTickCount64();
            if (_speechEndTickMs > 0UL && now >= _speechEndTickMs)
            {
                return (long)(now - _speechEndTickMs);
            }
            if (_speechStartTickMs > 0UL && now >= _speechStartTickMs)
            {
                return (long)(now - _speechStartTickMs);
            }
            return 0L;
        }

        private OutboundFrame TryDequeueFreshFrame()
        {
            ulong now = NativeMethods.GetTickCount64();
            lock (_audioLock)
            {
                while (_sendQueue.Count > 0)
                {
                    OutboundFrame f = _sendQueue.Dequeue();
                    if (f == null) continue;
                    if (now >= f.EnqueuedTickMs && (now - f.EnqueuedTickMs) > MaxQueuedFrameAgeMs)
                    {
                        continue;
                    }
                    return f;
                }
            }
            return null;
        }

        private bool HasPendingAudioWork()
        {
            lock (_audioLock)
            {
                return _speechActive || _batchLen > 0 || _sendQueue.Count > 0;
            }
        }

        private bool IsCurrentSession(SessionHandle handle)
        {
            lock (_lifecycleLock)
            {
                return _session == handle && _sessionGen == handle.Generation;
            }
        }

        private void WaitCancelOrSignal(CancellationToken cancel, int timeoutMs)
        {
            try
            {
                WaitHandle.WaitAny(new WaitHandle[] { cancel.WaitHandle, _sendSignal }, timeoutMs);
            }
            catch { }
        }

        // R4: Dedicated backoff sleep waiting STRICTLY on cancellation (NEVER on _sendSignal).
        internal static bool WaitBackoff(CancellationToken cancel, int delayMs)
        {
            if (delayMs <= 0) return !cancel.IsCancellationRequested;
            try
            {
                bool cancelled = cancel.WaitHandle.WaitOne(delayMs);
                return !cancelled && !cancel.IsCancellationRequested;
            }
            catch
            {
                return false;
            }
        }

        private void SignalSendSafe()
        {
            if (_disposed) return;
            try { _sendSignal.Set(); } catch { }
        }

        private void RaiseInterimTranscriptUpdated(string text)
        {
            if (_disposed) return;
            Action<string> handler = InterimTranscriptUpdated;
            if (handler != null)
            {
                try { handler(text); } catch { }
            }
        }

        private void RaiseFinalTranscriptReady(string finalText, string langCode, long latencyMs)
        {
            if (_disposed) return;
            Action<string, string, long> handler = FinalTranscriptReady;
            if (handler != null)
            {
                try { handler(finalText, langCode ?? string.Empty, latencyMs); } catch { }
            }
        }

        private void RaiseServerVoiceActivityChanged(bool active)
        {
            if (_disposed) return;
            Action<bool> handler = ServerVoiceActivityChanged;
            if (handler != null)
            {
                try { handler(active); } catch { }
            }
        }

        private static void SendTextFrameSync(ClientWebSocket ws, string text, CancellationToken outerCancel, int timeoutMs)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(text);
            using (CancellationTokenSource sendTimeout = CancellationTokenSource.CreateLinkedTokenSource(outerCancel))
            {
                sendTimeout.CancelAfter(timeoutMs);
                ws.SendAsync(new ArraySegment<byte>(utf8), WebSocketMessageType.Text, true, sendTimeout.Token)
                    .GetAwaiter()
                    .GetResult();
            }
        }

        private static string ReceiveCompleteTextMessage(
            ClientWebSocket ws,
            CancellationToken cancel,
            out WebSocketMessageType messageType,
            out WebSocketCloseStatus? closeStatus,
            out string closeDescription)
        {
            messageType = WebSocketMessageType.Text;
            closeStatus = null;
            closeDescription = string.Empty;

            byte[] chunkBuf = new byte[ReceiveBufferBytes];
            using (MemoryStream ms = new MemoryStream(4096))
            {
                while (true)
                {
                    WebSocketReceiveResult res = ws.ReceiveAsync(new ArraySegment<byte>(chunkBuf), cancel)
                        .GetAwaiter()
                        .GetResult();

                    messageType = res.MessageType;
                    if (res.MessageType == WebSocketMessageType.Close)
                    {
                        closeStatus = res.CloseStatus;
                        closeDescription = res.CloseStatusDescription ?? string.Empty;
                        return string.Empty;
                    }

                    if (res.Count > 0)
                    {
                        if (ms.Length + res.Count <= MaxWsMessageBytes)
                        {
                            ms.Write(chunkBuf, 0, res.Count);
                        }
                    }

                    if (res.EndOfMessage)
                    {
                        break;
                    }
                }

                if (ms.Length <= 0)
                {
                    return string.Empty;
                }

                return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            }
        }

        private static void CancelAndAbortSessionQuietly(SessionHandle session)
        {
            if (session == null) return;
            try { session.Cts.Cancel(); } catch { }
            ClientWebSocket active = session.ActiveSocket;
            if (active != null)
            {
                try { active.Abort(); } catch { }
            }
        }

        private static void CloseOrAbortSocketQuietly(ClientWebSocket ws)
        {
            if (ws == null) return;
            try
            {
                if (ws.State == WebSocketState.Open || ws.State == WebSocketState.CloseReceived)
                {
                    using (CancellationTokenSource closeCts = new CancellationTokenSource(CloseGraceTimeoutMs))
                    {
                        ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, string.Empty, closeCts.Token)
                            .GetAwaiter()
                            .GetResult();
                    }
                }
            }
            catch
            {
                try { ws.Abort(); } catch { }
            }
        }

        // R4: Walk full exception chain (ex, InnerException, AggregateException, WebException.Response HttpWebResponse,
        // and regex status scan across ToString()) so .NET 4.8 WS handshake 401/403/404/400 errors are reliably detected.
        internal static int ExtractHttpStatusCode(Exception ex)
        {
            if (ex == null) return 0;

            Queue<Exception> pending = new Queue<Exception>();
            pending.Enqueue(ex);
            int visited = 0;

            while (pending.Count > 0 && visited < 16)
            {
                Exception cur = pending.Dequeue();
                if (cur == null) continue;
                visited++;

                WebException wex = cur as WebException;
                if (wex != null)
                {
                    HttpWebResponse hr = wex.Response as HttpWebResponse;
                    if (hr != null)
                    {
                        int code = (int)hr.StatusCode;
                        if (code >= 400 && code <= 599) return code;
                    }
                }

                string msg = cur.Message ?? string.Empty;
                int fromMsg = ParseHttpStatusFromText(msg);
                if (fromMsg > 0) return fromMsg;

                AggregateException aex = cur as AggregateException;
                if (aex != null && aex.InnerExceptions != null)
                {
                    for (int i = 0; i < aex.InnerExceptions.Count; i++)
                    {
                        if (aex.InnerExceptions[i] != null)
                        {
                            pending.Enqueue(aex.InnerExceptions[i]);
                        }
                    }
                }
                else if (cur.InnerException != null)
                {
                    pending.Enqueue(cur.InnerException);
                }
            }

            try
            {
                int fromFull = ParseHttpStatusFromText(ex.ToString());
                if (fromFull > 0) return fromFull;
            }
            catch { }

            return 0;
        }

        private static int ParseHttpStatusFromText(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;

            Match m = HttpStatusRegex.Match(text);
            if (m.Success && m.Groups.Count > 1)
            {
                int parsed;
                if (int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) &&
                    parsed >= 400 && parsed <= 599)
                {
                    return parsed;
                }
            }

            if (text.IndexOf("429", StringComparison.Ordinal) >= 0 &&
                (text.IndexOf("Too Many Requests", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 text.IndexOf("RESOURCE_EXHAUSTED", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 text.IndexOf("quota", StringComparison.OrdinalIgnoreCase) >= 0)) return 429;
            if (text.IndexOf("401", StringComparison.Ordinal) >= 0 &&
                text.IndexOf("Unauthorized", StringComparison.OrdinalIgnoreCase) >= 0) return 401;
            if (text.IndexOf("403", StringComparison.Ordinal) >= 0 &&
                text.IndexOf("Forbidden", StringComparison.OrdinalIgnoreCase) >= 0) return 403;
            if (text.IndexOf("404", StringComparison.Ordinal) >= 0 &&
                text.IndexOf("Not Found", StringComparison.OrdinalIgnoreCase) >= 0) return 404;
            if (text.IndexOf("400", StringComparison.Ordinal) >= 0 &&
                text.IndexOf("Bad Request", StringComparison.OrdinalIgnoreCase) >= 0) return 400;

            return 0;
        }

        private static bool IsAuthCloseDescription(string desc)
        {
            if (string.IsNullOrEmpty(desc)) return false;
            return desc.IndexOf("API key", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   desc.IndexOf("unauthenticated", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   desc.IndexOf("unauthorized", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   desc.IndexOf("permission denied", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   desc.IndexOf("401", StringComparison.Ordinal) >= 0 ||
                   desc.IndexOf("403", StringComparison.Ordinal) >= 0;
        }

        private static bool IsQuotaCloseDescription(string desc)
        {
            if (string.IsNullOrEmpty(desc)) return false;
            return desc.IndexOf("429", StringComparison.Ordinal) >= 0 ||
                   desc.IndexOf("RESOURCE_EXHAUSTED", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   desc.IndexOf("quota", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   desc.IndexOf("rate limit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   desc.IndexOf("too many requests", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsModelNotFoundCloseDescription(string desc)
        {
            if (string.IsNullOrEmpty(desc)) return false;
            return desc.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   desc.IndexOf("not supported", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   desc.IndexOf("404", StringComparison.Ordinal) >= 0 ||
                   desc.IndexOf("invalid model", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string SanitizeError(Exception ex)
        {
            if (ex == null) return "unknown";
            StringBuilder sb = new StringBuilder();
            Exception cur = ex;
            int depth = 0;
            while (cur != null && depth < 4)
            {
                string part = cur.Message ?? cur.GetType().Name;
                if (part.Length > 0)
                {
                    if (sb.Length > 0) sb.Append(" -> ");
                    sb.Append(part);
                }
                cur = cur.InnerException;
                depth++;
            }

            string raw = sb.Length > 0 ? sb.ToString() : ex.GetType().Name;
            raw = UrlKeyQueryRegex.Replace(raw, "$1[REDACTED]");
            return SecurityPolicy.ScrubSecretsForLog(raw);
        }

        private static JavaScriptSerializer CreateSerializer()
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = MaxJsonPayloadBytes;
            return js;
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> parent, string key)
        {
            if (parent == null || string.IsNullOrEmpty(key)) return null;
            object val;
            if (!parent.TryGetValue(key, out val)) return null;
            return val as Dictionary<string, object>;
        }

        private static string GetString(Dictionary<string, object> parent, string key)
        {
            if (parent == null || string.IsNullOrEmpty(key)) return string.Empty;
            object val;
            if (!parent.TryGetValue(key, out val) || val == null) return string.Empty;
            return val as string ?? val.ToString();
        }

        private static bool GetBool(Dictionary<string, object> parent, string key)
        {
            if (parent == null || string.IsNullOrEmpty(key)) return false;
            object val;
            if (!parent.TryGetValue(key, out val) || val == null) return false;
            if (val is bool) return (bool)val;
            string s = val.ToString();
            return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryGetExplicitBool(Dictionary<string, object> parent, string key, out bool result)
        {
            result = false;
            if (parent == null || string.IsNullOrEmpty(key)) return false;
            object val;
            if (!parent.TryGetValue(key, out val) || val == null) return false;
            if (val is bool)
            {
                result = (bool)val;
                return true;
            }
            string s = val.ToString();
            if (string.Equals(s, "true", StringComparison.OrdinalIgnoreCase))
            {
                result = true;
                return true;
            }
            if (string.Equals(s, "false", StringComparison.OrdinalIgnoreCase))
            {
                result = false;
                return true;
            }
            return false;
        }

        private static string ExtractLangCode(Dictionary<string, object> dict)
        {
            if (dict == null) return string.Empty;
            string lc = GetString(dict, "languageCode").Trim();
            if (lc.Length > 0) return lc;
            lc = GetString(dict, "language").Trim();
            if (lc.Length > 0) return lc;
            lc = GetString(dict, "lang").Trim();
            return lc;
        }

        private static void ParseVoiceActivityFields(
            Dictionary<string, object> container,
            ref bool activityStart,
            ref bool activityEnd)
        {
            if (container == null) return;

            // C5: Primary Gemini Live wire schema uses voiceActivity.type ("ACTIVITY_START" | "ACTIVITY_END"),
            // with voiceActivityType retained as backward-compatible fallback.
            Dictionary<string, object> va = GetDict(container, "voiceActivity");
            if (va != null)
            {
                string vaType = GetString(va, "type").Trim();
                if (vaType.Length == 0)
                {
                    vaType = GetString(va, "voiceActivityType").Trim();
                }
                ApplyVoiceActivityToken(vaType, ref activityStart, ref activityEnd);
            }

            Dictionary<string, object> vad = GetDict(container, "voiceActivityDetectionSignal");
            if (vad != null)
            {
                string sigType = GetString(vad, "vadSignalType").Trim();
                if (sigType.Length == 0)
                {
                    sigType = GetString(vad, "type").Trim();
                }
                ApplyVoiceActivityToken(sigType, ref activityStart, ref activityEnd);
            }
        }

        private static void ApplyVoiceActivityToken(string token, ref bool activityStart, ref bool activityEnd)
        {
            if (string.IsNullOrEmpty(token)) return;
            if (string.Equals(token, "ACTIVITY_START", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(token, "START_OF_SPEECH", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(token, "VAD_SIGNAL_TYPE_SOS", StringComparison.OrdinalIgnoreCase))
            {
                activityStart = true;
            }
            else if (string.Equals(token, "ACTIVITY_END", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(token, "END_OF_SPEECH", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(token, "VAD_SIGNAL_TYPE_EOS", StringComparison.OrdinalIgnoreCase))
            {
                activityEnd = true;
            }
        }

        private static void ExtractTranscriptionField(
            Dictionary<string, object> parent,
            string fieldName,
            bool alwaysInterim,
            ref string interimText,
            ref string finalText,
            ref string langCode)
        {
            if (parent == null || string.IsNullOrEmpty(fieldName)) return;
            object rawVal;
            if (!parent.TryGetValue(fieldName, out rawVal) || rawVal == null) return;

            string text = string.Empty;
            bool isInterim = alwaysInterim;

            Dictionary<string, object> dict = rawVal as Dictionary<string, object>;
            if (dict != null)
            {
                text = GetString(dict, "text").Trim();
                if (text.Length == 0)
                {
                    text = GetString(dict, "transcript").Trim();
                }

                string fieldLang = ExtractLangCode(dict);
                if (fieldLang.Length > 0)
                {
                    langCode = fieldLang;
                }

                if (!alwaysInterim)
                {
                    bool finishedVal;
                    if (TryGetExplicitBool(dict, "finished", out finishedVal) && !finishedVal)
                    {
                        isInterim = true;
                    }
                    else if (TryGetExplicitBool(dict, "isFinal", out finishedVal) && !finishedVal)
                    {
                        isInterim = true;
                    }
                }
            }
            else
            {
                string strVal = rawVal as string;
                if (strVal != null)
                {
                    text = strVal.Trim();
                }
            }

            if (text.Length == 0) return;

            if (isInterim)
            {
                interimText = text;
            }
            else
            {
                finalText = text;
            }
        }

        private static string ExtractModelTurnText(Dictionary<string, object> modelTurn)
        {
            if (modelTurn == null) return string.Empty;
            object partsObj;
            if (!modelTurn.TryGetValue("parts", out partsObj) || partsObj == null) return string.Empty;

            IList partsList = partsObj as IList;
            if (partsList == null || partsList.Count == 0) return string.Empty;

            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < partsList.Count; i++)
            {
                Dictionary<string, object> part = partsList[i] as Dictionary<string, object>;
                if (part == null) continue;
                string txt = GetString(part, "text");
                if (txt.Length > 0)
                {
                    sb.Append(txt);
                }
            }
            return sb.ToString();
        }

        private static void UnwrapOptionalJsonTranscript(string rawText, out string text, out string langCode)
        {
            text = rawText ?? string.Empty;
            langCode = string.Empty;

            string trimmed = text.Trim();
            if (trimmed.Length < 2 || trimmed[0] != '{' || trimmed[trimmed.Length - 1] != '}')
            {
                return;
            }

            try
            {
                Dictionary<string, object> d = CreateSerializer().DeserializeObject(trimmed) as Dictionary<string, object>;
                if (d == null) return;
                string extracted = GetString(d, "text");
                if (extracted.Length == 0) extracted = GetString(d, "transcript");
                if (extracted.Length > 0)
                {
                    text = extracted;
                    langCode = ExtractLangCode(d);
                }
            }
            catch { }
        }

        private static string EscapeJsonString(string input)
        {
            if (string.IsNullOrEmpty(input)) return string.Empty;
            StringBuilder sb = new StringBuilder(input.Length + 8);
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u");
                            sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            return sb.ToString();
        }
    }
}
