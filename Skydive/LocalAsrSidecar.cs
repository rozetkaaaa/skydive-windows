using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace DeskDiveTray
{
    internal sealed class LocalAsrResult
    {
        public bool SidecarHandled;       // false => fall back to Cloud ASR
        public bool SpeechDetected;       // false => VAD silence/noise => immediate Ignore (0 Cloud calls)
        public bool NeedsCloudEscalation; // true when vad_only, low confidence, or dialog_noisy_escalate
        public string Transcript;
        public double AvgLogProb;
        public double NoSpeechProb;
        public double MaxVadProb;
        public int VoicedMs;
        public long VadMs;
        public long AsrMs;
        public string Reason;             // "vad_silence" | "local_ok" | "vad_only" | "low_conf_escalate" | "dialog_noisy_escalate" | "unavailable" | "timeout"
    }

    internal sealed class LocalAsrSidecar : IDisposable
    {
        public const string ExpectedSidecarSha256Hex = "8c2315625a2b07702edf64a0fada5220ffa3ab348cb576c7b2c7cd0bf608bfac"; // pinned to skydive_asr_sidecar.py (66s / 2112000B PCM cap)

        private const int StartupHealthTimeoutMs = 18000;
        private const int TranscribeHardTimeoutMs = 4000;
        private const int ControlOpTimeoutMs = 1500;
        private const int MaxResponseLineBytes = 8192;
        internal const int MaxPcmBytes = 2112000; // 66s @ 16kHz mono s16le (matches WaveInRecorder 60s + 1.2s soft-cap grace + pre-roll)
        private const int DialogMaxWhisperPcmBytes = 76800; // 2.4s @ 16kHz mono s16le; longer dialog clips always escalate to gemini-transcribe-1
        private const int DialogMaxWhisperWavBytes = 76844; // 44-byte canonical WAV header + 2.4s PCM
        private const ulong RamThresholdForWhisperMb = 1400UL;
        private const double WatchdogMaxRssMb = 650.0;
        private const double StandbyVadThreshold = 0.50;
        private const int StandbyMinVoicedMs = 180;
        private const double DialogVadThreshold = 0.36;
        private const int DialogMinVoicedMs = 120;
        private const double MinLocalAvgLogProb = -0.38;
        private const double MaxLocalNoSpeechProb = 0.50;
        private const double DialogMinLocalAvgLogProb = -0.35;
        private const double DialogMaxLocalNoSpeechProb = 0.15;
        private const int DialogMaxLocalWords = 3;
        private const int CircuitFailureLimit = 3;
        private const ulong CircuitFailureWindowMs = 300000UL; // 5 min
        private const ulong CircuitOpenDurationMs = 600000UL;  // 10 min
        private const string DefaultRussianPrompt = "Скайдайв, Телеграм, Опера, браузер, проводник.";

        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        private sealed class PendingResponse
        {
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
            public string RawJson;
            public bool PipeClosed;
            private int _refs = 1;

            public bool TryAddRef()
            {
                while (true)
                {
                    int cur = Interlocked.CompareExchange(ref _refs, 0, 0);
                    if (cur <= 0) return false;
                    if (Interlocked.CompareExchange(ref _refs, cur + 1, cur) == cur) return true;
                }
            }

            public void ReleaseRef()
            {
                if (Interlocked.Decrement(ref _refs) == 0)
                {
                    try { Done.Dispose(); } catch { }
                }
            }
        }

        private readonly object _procLock = new object();
        private readonly object _pendingLock = new object();
        private readonly object _breakerLock = new object();
        private readonly SemaphoreSlim _rpcGate = new SemaphoreSlim(1, 1);
        private readonly List<ulong> _recentFailureTicks = new List<ulong>(4);
        private readonly Dictionary<int, PendingResponse> _pending = new Dictionary<int, PendingResponse>(4);

        private readonly string _configuredMode;
        private readonly string _explicitPythonPath;

        private Process _process;
        private IntPtr _jobHandle = IntPtr.Zero;
        private Stream _stdinStream;

        private int _nextReqId = 0;
        private int _warmupStarted = 0;
        private int _unloadQueued = 0;
        private long _circuitOpenUntilTick = 0;

        private volatile bool _disposed = false;
        private volatile bool _isReady = false;
        private volatile bool _isVadReady = false;
        private volatile bool _modelLoaded = false;
        private volatile bool _modelLoading = false;
        private volatile string _activeMode = "fallback";

        public LocalAsrSidecar(string mode, string explicitPythonPath)
        {
            _configuredMode = NormalizeConfiguredMode(mode);
            _explicitPythonPath = (explicitPythonPath ?? string.Empty).Trim();
            if (string.Equals(_configuredMode, UserSettings.LocalAsrCloudOnly, StringComparison.OrdinalIgnoreCase))
            {
                _activeMode = "disabled";
            }
            else
            {
                _activeMode = "fallback";
            }
        }

        public bool IsReady
        {
            get { return _isReady && !_disposed; }
        }

        public bool IsVadReady
        {
            get { return _isVadReady && !_disposed; }
        }

        public string ActiveMode
        {
            get { return _activeMode; }
        }

        public void StartBackgroundWarmup()
        {
            if (_disposed) return;
            if (string.Equals(_configuredMode, UserSettings.LocalAsrCloudOnly, StringComparison.OrdinalIgnoreCase))
            {
                _activeMode = "disabled";
                return;
            }
            if (IsCircuitOpen()) return;

            if (Interlocked.CompareExchange(ref _warmupStarted, 1, 0) != 0)
            {
                return;
            }

            try
            {
                ThreadPool.QueueUserWorkItem(delegate { WarmupWorker(); });
            }
            catch
            {
                Interlocked.Exchange(ref _warmupStarted, 0);
            }
        }

        public LocalAsrResult ProcessAudioWav(byte[] wavBytes, bool allowWhisper, CancellationToken cancel)
        {
            return ProcessAudioWav(wavBytes, allowWhisper, false, cancel);
        }

        public LocalAsrResult ProcessAudioWav(byte[] wavBytes, bool allowWhisper, bool dialogActive, CancellationToken cancel)
        {
            if (_disposed)
            {
                return MakeFallback("unavailable");
            }
            if (string.Equals(_configuredMode, UserSettings.LocalAsrCloudOnly, StringComparison.OrdinalIgnoreCase))
            {
                return MakeFallback("unavailable");
            }
            if (IsCircuitOpen())
            {
                _activeMode = "fallback";
                return MakeFallback("unavailable");
            }
            if (!_isVadReady)
            {
                // Sidecar is still starting or needs recovery; never stall live voice capture.
                StartBackgroundWarmup();
                return MakeFallback("unavailable");
            }

            int pcmOffset;
            int pcmLength;
            if (!TryExtractPcm16kMono(wavBytes, out pcmOffset, out pcmLength))
            {
                return MakeFallback("unavailable");
            }

            bool enteredGate = false;
            try
            {
                enteredGate = _rpcGate.Wait(TranscribeHardTimeoutMs, cancel);
            }
            catch (OperationCanceledException)
            {
                return MakeFallback("timeout");
            }
            catch (ObjectDisposedException)
            {
                return MakeFallback("unavailable");
            }

            if (!enteredGate)
            {
                return MakeFallback("timeout");
            }

            try
            {
                if (_disposed || !_isVadReady || IsCircuitOpen())
                {
                    return MakeFallback("unavailable");
                }

                ulong availMb = 0UL;
                try { availMb = NativeMethods.GetAvailablePhysicalMemoryMb(); } catch { availMb = 0UL; }

                // Multi-second active-dialog utterances (>2.4s) always escalate to gemini-transcribe-1;
                // force vad_only (~5-25ms) so local Whisper never wastes 2.4-7.6s or hits timeout.
                bool bypassWhisperForLongDialog = dialogActive &&
                                                  (wavBytes.Length > DialogMaxWhisperWavBytes || pcmLength > DialogMaxWhisperPcmBytes);

                bool wantsWhisper = allowWhisper &&
                                    !bypassWhisperForLongDialog &&
                                    !string.Equals(_configuredMode, UserSettings.LocalAsrVadOnly, StringComparison.OrdinalIgnoreCase) &&
                                    availMb >= RamThresholdForWhisperMb;

                bool requestVadOnly = !wantsWhisper;

                // If RAM permits Whisper in "auto" mode but weights are not loaded yet, trigger async warmup
                // and run this single clip in vad_only (~4ms) so it never hits the hard timeout.
                if (wantsWhisper && !_modelLoaded)
                {
                    requestVadOnly = true;
                    if (!_modelLoading)
                    {
                        TrySendWarmupLocked();
                    }
                    else
                    {
                        TryRefreshHealthQuickLocked();
                        if (_modelLoaded)
                        {
                            requestVadOnly = false;
                        }
                    }
                }

                _activeMode = (!requestVadOnly && _modelLoaded) ? "full" : "vad_only";

                int reqId = Interlocked.Increment(ref _nextReqId);
                string pcmB64 = Convert.ToBase64String(wavBytes, pcmOffset, pcmLength);
                string payload = BuildTranscribeRequestJson(reqId, pcmB64, requestVadOnly, dialogActive);

                string respJson;
                bool timedOut;
                bool okSend = SendRpcLocked(reqId, payload, TranscribeHardTimeoutMs, cancel, out respJson, out timedOut);
                if (!okSend)
                {
                    if (!cancel.IsCancellationRequested)
                    {
                        RecordFailureAndTeardownLocked(timedOut ? "transcribe_timeout" : "transcribe_pipe_err");
                    }
                    return MakeFallback(timedOut ? "timeout" : "unavailable");
                }

                Dictionary<string, object> dict = SidecarJsonParser.ParseObject(respJson);
                if (dict == null || !ReadBool(dict, "ok", false))
                {
                    string err = dict != null ? ReadString(dict, "error", "sidecar_error") : "invalid_json";
                    TrayLogger.Log("LOCAL_ASR_ERR reason=" + err);
                    RecordFailureAndTeardownLocked(err);
                    return MakeFallback("unavailable");
                }

                bool speech = ReadBool(dict, "speech", false);
                string reason = ReadString(dict, "reason", speech ? "ok" : "vad_silence");
                long vadMs = (long)Math.Round(ReadDouble(dict, "vad_ms", 0.0));
                long asrMs = (long)Math.Round(ReadDouble(dict, "asr_ms", 0.0));
                int voicedMs = ReadInt(dict, "voiced_ms", 0);
                double maxProb = ReadDouble(dict, "max_prob", 0.0);
                string text = ReadString(dict, "text", string.Empty);
                double avgLogProb = ReadDouble(dict, "avg_logprob", 0.0);
                double noSpeechProb = ReadDouble(dict, "no_speech_prob", speech ? 0.0 : 1.0);
                double rssMb = ReadDouble(dict, "rss_mb", 0.0);

                if (rssMb > WatchdogMaxRssMb && _modelLoaded)
                {
                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "LOCAL_ASR_RSS_WATCHDOG rss_mb={0:0.0} limit={1:0.0} -> unload",
                        rssMb,
                        WatchdogMaxRssMb));
                    QueueAsyncIdleUnload();
                }

                LocalAsrResult res = new LocalAsrResult();
                res.SidecarHandled = true;
                res.SpeechDetected = speech;
                res.MaxVadProb = maxProb;
                res.VoicedMs = voicedMs;
                res.VadMs = vadMs;
                res.AsrMs = asrMs;

                if (!speech)
                {
                    res.NeedsCloudEscalation = false;
                    res.Transcript = string.Empty;
                    res.AvgLogProb = 0.0;
                    res.NoSpeechProb = 1.0;
                    res.Reason = "vad_silence";
                    return res;
                }

                if (string.Equals(reason, "vad_only", StringComparison.OrdinalIgnoreCase))
                {
                    res.NeedsCloudEscalation = true;
                    res.Transcript = string.Empty;
                    res.AvgLogProb = 0.0;
                    res.NoSpeechProb = 0.0;
                    res.Reason = "vad_only";
                    return res;
                }

                bool hasExplicitEscalation = dict.ContainsKey("needs_cloud_escalation");
                bool sidecarNeedsEscalation = ReadBool(dict, "needs_cloud_escalation", false);
                int wordCount = CountSpeechWords(text);

                res.Transcript = text;
                res.AvgLogProb = avgLogProb;
                res.NoSpeechProb = noSpeechProb;

                if (dialogActive)
                {
                    bool ultraConfidentShort = wordCount >= 1 &&
                                               wordCount <= DialogMaxLocalWords &&
                                               avgLogProb >= DialogMinLocalAvgLogProb &&
                                               noSpeechProb <= DialogMaxLocalNoSpeechProb;
                    bool escalate = (hasExplicitEscalation && sidecarNeedsEscalation) || !ultraConfidentShort;
                    res.NeedsCloudEscalation = escalate;
                    if (escalate)
                    {
                        bool hasSpecificReason = !string.IsNullOrEmpty(reason) &&
                                                 !string.Equals(reason, "ok", StringComparison.OrdinalIgnoreCase);
                        res.Reason = hasSpecificReason ? reason : "dialog_noisy_escalate";
                    }
                    else
                    {
                        res.Reason = "local_ok";
                    }
                    return res;
                }

                bool lowConfidence = (hasExplicitEscalation && sidecarNeedsEscalation) ||
                                     string.IsNullOrWhiteSpace(text) ||
                                     wordCount == 0 ||
                                     avgLogProb < MinLocalAvgLogProb ||
                                     noSpeechProb >= MaxLocalNoSpeechProb;

                res.NeedsCloudEscalation = lowConfidence;
                res.Reason = lowConfidence ? "low_conf_escalate" : "local_ok";
                return res;
            }
            catch (Exception ex)
            {
                TrayLogger.Log("LOCAL_ASR_EX: " + ex.Message);
                RecordFailureAndTeardownLocked("exception");
                return MakeFallback("unavailable");
            }
            finally
            {
                try { _rpcGate.Release(); } catch { }
            }
        }

        public void RequestIdleUnload()
        {
            if (_disposed || !_isVadReady || !_modelLoaded) return;

            bool entered = false;
            try { entered = _rpcGate.Wait(200); } catch { return; }
            if (!entered) return;

            try
            {
                if (_disposed || !_isVadReady || !_modelLoaded) return;
                int reqId = Interlocked.Increment(ref _nextReqId);
                string payload = "{\"id\":" + reqId.ToString(CultureInfo.InvariantCulture) + ",\"op\":\"unload\"}";
                string respJson;
                bool timedOut;
                if (SendRpcLocked(reqId, payload, ControlOpTimeoutMs, CancellationToken.None, out respJson, out timedOut))
                {
                    _modelLoaded = false;
                    _modelLoading = false;
                    if (_isVadReady) _activeMode = "vad_only";
                    Dictionary<string, object> dict = SidecarJsonParser.ParseObject(respJson);
                    double rssMb = dict != null ? ReadDouble(dict, "rss_mb", 0.0) : 0.0;
                    double privMb = dict != null ? ReadDouble(dict, "priv_mb", 0.0) : 0.0;
                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "LOCAL_ASR_IDLE_UNLOAD rss_mb={0:0.0} priv_mb={1:0.0}",
                        rssMb,
                        privMb));
                }
            }
            catch { }
            finally
            {
                try { _rpcGate.Release(); } catch { }
            }
        }

        private void QueueAsyncIdleUnload()
        {
            if (Interlocked.CompareExchange(ref _unloadQueued, 1, 0) != 0) return;
            try
            {
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { RequestIdleUnload(); }
                    finally { Interlocked.Exchange(ref _unloadQueued, 0); }
                });
            }
            catch
            {
                Interlocked.Exchange(ref _unloadQueued, 0);
            }
        }

        private void WarmupWorker()
        {
            bool entered = false;
            try
            {
                entered = _rpcGate.Wait(StartupHealthTimeoutMs);
                if (!entered || _disposed || IsCircuitOpen()) return;
                if (_isVadReady) return;

                Stopwatch sw = Stopwatch.StartNew();
                string scriptPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "skydive_asr_sidecar.py");
                string canonicalPython;
                string canonicalScript;
                string denyReason;
                if (!TryResolveAndValidateSidecar(scriptPath, out canonicalPython, out canonicalScript, out denyReason))
                {
                    TrayLogger.Log("LOCAL_ASR_UNAVAILABLE reason=" + denyReason);
                    _activeMode = "fallback";
                    return;
                }

                if (!StartProcessLocked(canonicalPython, canonicalScript))
                {
                    RecordFailureAndTeardownLocked("start_failed");
                    return;
                }

                int reqId = Interlocked.Increment(ref _nextReqId);
                string healthJson = "{\"id\":" + reqId.ToString(CultureInfo.InvariantCulture) + ",\"op\":\"health\"}";
                string respJson;
                bool timedOut;
                bool ok = SendRpcLocked(reqId, healthJson, StartupHealthTimeoutMs, CancellationToken.None, out respJson, out timedOut);
                if (!ok)
                {
                    RecordFailureAndTeardownLocked(timedOut ? "health_timeout" : "health_pipe_err");
                    return;
                }

                Dictionary<string, object> dict = SidecarJsonParser.ParseObject(respJson);
                bool vadLoaded = dict != null && ReadBool(dict, "ok", false) && ReadBool(dict, "vad_loaded", false);
                if (!vadLoaded)
                {
                    string err = dict != null ? ReadString(dict, "error", "vad_not_loaded") : "invalid_health_json";
                    TrayLogger.Log("LOCAL_ASR_HEALTH_FAIL reason=" + err);
                    RecordFailureAndTeardownLocked(err);
                    return;
                }

                _isVadReady = true;
                _isReady = true;
                _modelLoaded = ReadBool(dict, "model_loaded", false);
                _modelLoading = ReadBool(dict, "model_loading", false);

                ulong availMb = 0UL;
                try { availMb = NativeMethods.GetAvailablePhysicalMemoryMb(); } catch { availMb = 0UL; }

                bool canUseWhisper = !string.Equals(_configuredMode, UserSettings.LocalAsrVadOnly, StringComparison.OrdinalIgnoreCase) &&
                                     availMb >= RamThresholdForWhisperMb;

                _activeMode = (_modelLoaded && canUseWhisper) ? "full" : "vad_only";

                double rssMb = ReadDouble(dict, "rss_mb", 0.0);
                double privMb = ReadDouble(dict, "priv_mb", 0.0);
                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "LOCAL_ASR_READY mode={0} vad_loaded=True model_loaded={1} avail_mb={2} rss_mb={3:0.0} priv_mb={4:0.0} startup_ms={5}",
                    _activeMode,
                    _modelLoaded,
                    availMb,
                    rssMb,
                    privMb,
                    sw.ElapsedMilliseconds));

                if (canUseWhisper && !_modelLoaded && !_modelLoading)
                {
                    TrySendWarmupLocked();
                }
            }
            catch (Exception ex)
            {
                TrayLogger.Log("LOCAL_ASR_WARMUP_EX: " + ex.Message);
                RecordFailureAndTeardownLocked("warmup_exception");
            }
            finally
            {
                if (entered)
                {
                    try { _rpcGate.Release(); } catch { }
                }
                Interlocked.Exchange(ref _warmupStarted, 0);
            }
        }

        private void TrySendWarmupLocked()
        {
            try
            {
                int reqId = Interlocked.Increment(ref _nextReqId);
                string payload = "{\"id\":" + reqId.ToString(CultureInfo.InvariantCulture) + ",\"op\":\"warmup\"}";
                string respJson;
                bool timedOut;
                if (SendRpcLocked(reqId, payload, ControlOpTimeoutMs, CancellationToken.None, out respJson, out timedOut))
                {
                    Dictionary<string, object> dict = SidecarJsonParser.ParseObject(respJson);
                    if (dict != null && ReadBool(dict, "ok", false))
                    {
                        _modelLoaded = ReadBool(dict, "model_loaded", false);
                        _modelLoading = ReadBool(dict, "loading", false) && !_modelLoaded;
                        if (_modelLoaded) _activeMode = "full";
                    }
                }
            }
            catch { }
        }

        private void TryRefreshHealthQuickLocked()
        {
            try
            {
                int reqId = Interlocked.Increment(ref _nextReqId);
                string payload = "{\"id\":" + reqId.ToString(CultureInfo.InvariantCulture) + ",\"op\":\"health\"}";
                string respJson;
                bool timedOut;
                if (SendRpcLocked(reqId, payload, 350, CancellationToken.None, out respJson, out timedOut))
                {
                    Dictionary<string, object> dict = SidecarJsonParser.ParseObject(respJson);
                    if (dict != null && ReadBool(dict, "ok", false))
                    {
                        _modelLoaded = ReadBool(dict, "model_loaded", false);
                        _modelLoading = ReadBool(dict, "model_loading", false) && !_modelLoaded;
                        if (_modelLoaded) _activeMode = "full";
                    }
                }
            }
            catch { }
        }

        private bool TryResolveAndValidateSidecar(
            string scriptPath,
            out string canonicalPython,
            out string canonicalScript,
            out string denyReason)
        {
            canonicalPython = null;
            canonicalScript = null;
            denyReason = "script_missing";

            if (string.IsNullOrEmpty(scriptPath) || !File.Exists(scriptPath))
            {
                denyReason = "script_missing";
                return false;
            }

            List<string> candidates = DiscoverPythonCandidates(_explicitPythonPath);
            if (candidates.Count == 0)
            {
                denyReason = "python_not_found";
                return false;
            }

            string lastDeny = "python_validation_failed";
            for (int i = 0; i < candidates.Count; i++)
            {
                string cPy;
                string cScript;
                string reason;
                if (SecurityPolicy.ValidateSidecarExecutableAndScript(
                    candidates[i],
                    scriptPath,
                    ExpectedSidecarSha256Hex,
                    out cPy,
                    out cScript,
                    out reason))
                {
                    canonicalPython = cPy;
                    canonicalScript = cScript;
                    denyReason = null;
                    return true;
                }
                if (!string.IsNullOrEmpty(reason))
                {
                    lastDeny = reason;
                }
            }

            denyReason = lastDeny;
            return false;
        }

        private static List<string> DiscoverPythonCandidates(string explicitPath)
        {
            var results = new List<string>(8);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(explicitPath))
            {
                AddCandidateIfExists(results, seen, explicitPath);
            }

            string localAppData = string.Empty;
            try { localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } catch { }

            if (!string.IsNullOrEmpty(localAppData))
            {
                AddGlobCandidatesDescending(results, seen, Path.Combine(localAppData, "Python"), "pythoncore-*");
                AddGlobCandidatesDescending(results, seen, Path.Combine(Path.Combine(localAppData, "Programs"), "Python"), "Python3*");
            }

            string progFiles = string.Empty;
            try { progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles); } catch { }
            if (!string.IsNullOrEmpty(progFiles))
            {
                AddGlobCandidatesDescending(results, seen, progFiles, "Python3*");
            }

            AddGlobCandidatesDescending(results, seen, "C:\\", "Python3*");
            return results;
        }

        private static void AddGlobCandidatesDescending(List<string> results, HashSet<string> seen, string parentDir, string pattern)
        {
            if (string.IsNullOrEmpty(parentDir) || !Directory.Exists(parentDir)) return;
            try
            {
                string[] dirs = Directory.GetDirectories(parentDir, pattern);
                if (dirs == null || dirs.Length == 0) return;
                Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                for (int i = dirs.Length - 1; i >= 0; i--)
                {
                    string exe = Path.Combine(dirs[i], "python.exe");
                    AddCandidateIfExists(results, seen, exe);
                }
            }
            catch { }
        }

        private static void AddCandidateIfExists(List<string> results, HashSet<string> seen, string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                if (path.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0) return;
                if (!Path.IsPathRooted(path)) return;
                if (!File.Exists(path)) return;
                if (seen.Add(path))
                {
                    results.Add(path);
                }
            }
            catch { }
        }

        private bool StartProcessLocked(string canonicalPython, string canonicalScript)
        {
            TeardownProcessLocked(false);

            Process proc = null;
            IntPtr jobHandle = IntPtr.Zero;
            try
            {
                var psi = new ProcessStartInfo();
                psi.FileName = canonicalPython;
                psi.Arguments = "-I -B -u \"" + canonicalScript + "\"";
                string workDir = Path.GetDirectoryName(canonicalScript);
                if (!string.IsNullOrEmpty(workDir) && Directory.Exists(workDir))
                {
                    psi.WorkingDirectory = workDir;
                }
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardInput = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Utf8NoBom;
                psi.StandardErrorEncoding = Utf8NoBom;

                DesktopOps.StripSensitiveEnvVars(psi);

                psi.EnvironmentVariables["OPENBLAS_NUM_THREADS"] = "1";
                psi.EnvironmentVariables["OMP_NUM_THREADS"] = "4";
                psi.EnvironmentVariables["MKL_NUM_THREADS"] = "4";
                psi.EnvironmentVariables["KMP_BLOCKTIME"] = "0";
                psi.EnvironmentVariables["OMP_WAIT_POLICY"] = "PASSIVE";
                psi.EnvironmentVariables["HF_HUB_OFFLINE"] = "1";
                psi.EnvironmentVariables["TRANSFORMERS_OFFLINE"] = "1";
                psi.EnvironmentVariables["HF_HUB_DISABLE_TELEMETRY"] = "1";
                psi.EnvironmentVariables["DO_NOT_TRACK"] = "1";
                psi.EnvironmentVariables["PYTHONNOUSERSITE"] = "1";
                psi.EnvironmentVariables["PYTHONUTF8"] = "1";
                psi.EnvironmentVariables["PYTHONUNBUFFERED"] = "1";

                proc = new Process();
                proc.StartInfo = psi;
                if (!proc.Start())
                {
                    try { proc.Dispose(); } catch { }
                    return false;
                }

                if (!NativeMethods.TryAttachProcessToKillOnCloseJob(proc, out jobHandle))
                {
                    TrayLogger.Log("LOCAL_ASR_JOB_WARN attach_failed pid=" + proc.Id);
                }

                // Write raw UTF-8 NO BOM bytes via BaseStream (Utf8NoBom = new UTF8Encoding(false)) rather than
                // StreamWriter proc.StandardInput, which under chcp 65001 / UTF-8 ACP in .NET 4.x emits a UTF-8 BOM.
                Process ownerProc = proc;
                Stream stdinBase = proc.StandardInput.BaseStream;
                Stream stdoutBase = proc.StandardOutput.BaseStream;
                StreamReader stderrReader = proc.StandardError;

                lock (_procLock)
                {
                    _process = proc;
                    _jobHandle = jobHandle;
                    _stdinStream = stdinBase;
                }

                Thread outThread = new Thread(delegate() { StdoutReaderLoop(ownerProc, stdoutBase); });
                outThread.IsBackground = true;
                outThread.Name = "SkydiveLocalAsrOut";

                Thread errThread = new Thread(delegate() { StderrReaderLoop(stderrReader); });
                errThread.IsBackground = true;
                errThread.Name = "SkydiveLocalAsrErr";

                outThread.Start();
                errThread.Start();

                TrayLogger.Log("LOCAL_ASR_SPAWNED pid=" + proc.Id);
                return true;
            }
            catch (Exception ex)
            {
                TrayLogger.Log("LOCAL_ASR_SPAWN_ERR: " + ex.Message);
                if (jobHandle != IntPtr.Zero)
                {
                    try { NativeMethods.CloseJobHandleSafe(jobHandle); } catch { }
                }
                if (proc != null)
                {
                    try { if (!proc.HasExited) proc.Kill(); } catch { }
                    try { proc.Dispose(); } catch { }
                }
                return false;
            }
        }

        private bool SendRpcLocked(
            int reqId,
            string jsonLine,
            int timeoutMs,
            CancellationToken cancel,
            out string responseJson,
            out bool timedOut)
        {
            responseJson = null;
            timedOut = false;

            Stream stdin;
            Process proc;
            lock (_procLock)
            {
                stdin = _stdinStream;
                proc = _process;
            }
            if (stdin == null || proc == null)
            {
                return false;
            }

            try
            {
                if (proc.HasExited) return false;
            }
            catch
            {
                return false;
            }

            PendingResponse waiter = new PendingResponse();
            lock (_pendingLock)
            {
                _pending[reqId] = waiter;
            }

            try
            {
                byte[] bytes = Utf8NoBom.GetBytes(jsonLine + "\n");
                stdin.Write(bytes, 0, bytes.Length);
                stdin.Flush();

                bool signaled;
                try
                {
                    signaled = waiter.Done.Wait(timeoutMs, cancel);
                }
                catch (OperationCanceledException)
                {
                    timedOut = true;
                    return false;
                }

                if (!signaled)
                {
                    timedOut = true;
                    return false;
                }

                if (waiter.PipeClosed || string.IsNullOrEmpty(waiter.RawJson))
                {
                    return false;
                }

                responseJson = waiter.RawJson;
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                lock (_pendingLock)
                {
                    _pending.Remove(reqId);
                }
                waiter.ReleaseRef();
            }
        }

        private void StdoutReaderLoop(Process ownerProc, Stream stdoutStream)
        {
            byte[] lineBuf = new byte[MaxResponseLineBytes];
            int lineLen = 0;
            bool oversized = false;
            byte[] readChunk = new byte[4096];

            try
            {
                while (!_disposed)
                {
                    int n = stdoutStream.Read(readChunk, 0, readChunk.Length);
                    if (n <= 0) break;

                    for (int i = 0; i < n; i++)
                    {
                        byte b = readChunk[i];
                        if (b == (byte)'\n')
                        {
                            if (!oversized && lineLen > 0)
                            {
                                int effectiveLen = lineLen;
                                if (effectiveLen > 0 && lineBuf[effectiveLen - 1] == (byte)'\r')
                                {
                                    effectiveLen--;
                                }
                                if (effectiveLen > 0)
                                {
                                    string json = Utf8NoBom.GetString(lineBuf, 0, effectiveLen).TrimStart('\uFEFF');
                                    bool isOwner;
                                    lock (_procLock)
                                    {
                                        isOwner = object.ReferenceEquals(_process, ownerProc);
                                    }
                                    if (isOwner)
                                    {
                                        DispatchStdoutLine(json);
                                    }
                                }
                            }
                            else if (oversized)
                            {
                                TrayLogger.Log("LOCAL_ASR_STDOUT_OVERSIZE_DROPPED");
                            }
                            lineLen = 0;
                            oversized = false;
                        }
                        else if (!oversized)
                        {
                            if (lineLen < MaxResponseLineBytes)
                            {
                                lineBuf[lineLen++] = b;
                            }
                            else
                            {
                                oversized = true;
                            }
                        }
                    }
                }
            }
            catch { }
            finally
            {
                bool isCurrentOwner = false;
                lock (_procLock)
                {
                    if (object.ReferenceEquals(_process, ownerProc))
                    {
                        isCurrentOwner = true;
                        _isVadReady = false;
                        _isReady = false;
                        _modelLoaded = false;
                        _modelLoading = false;
                    }
                }
                if (isCurrentOwner)
                {
                    FailAllPendingWaiters();
                }
            }
        }

        private void DispatchStdoutLine(string json)
        {
            Dictionary<string, object> dict = SidecarJsonParser.ParseObject(json);
            if (dict == null)
            {
                TrayLogger.Log("LOCAL_ASR_PROTOCOL_ERR err=invalid_stdout_json");
                return;
            }
            int id = ReadInt(dict, "id", 0);
            if (id <= 0)
            {
                if (!ReadBool(dict, "ok", true))
                {
                    TrayLogger.Log("LOCAL_ASR_PROTOCOL_ERR err=" + ReadString(dict, "error", "unknown"));
                }
                else
                {
                    TrayLogger.Log("LOCAL_ASR_PROTOCOL_ERR err=invalid_id");
                }
                return;
            }

            PendingResponse waiter = null;
            lock (_pendingLock)
            {
                PendingResponse found;
                if (_pending.TryGetValue(id, out found) && found != null && found.TryAddRef())
                {
                    waiter = found;
                }
            }

            if (waiter != null)
            {
                try
                {
                    waiter.RawJson = json;
                    waiter.Done.Set();
                }
                catch { }
                finally
                {
                    waiter.ReleaseRef();
                }
            }
        }

        private void FailAllPendingWaiters()
        {
            List<PendingResponse> snapshot = null;
            lock (_pendingLock)
            {
                if (_pending.Count > 0)
                {
                    snapshot = new List<PendingResponse>(_pending.Count);
                    foreach (KeyValuePair<int, PendingResponse> kv in _pending)
                    {
                        if (kv.Value != null && kv.Value.TryAddRef())
                        {
                            snapshot.Add(kv.Value);
                        }
                    }
                    _pending.Clear();
                }
            }

            if (snapshot != null)
            {
                for (int i = 0; i < snapshot.Count; i++)
                {
                    PendingResponse w = snapshot[i];
                    try
                    {
                        w.PipeClosed = true;
                        w.Done.Set();
                    }
                    catch { }
                    finally
                    {
                        w.ReleaseRef();
                    }
                }
            }
        }

        private void StderrReaderLoop(StreamReader reader)
        {
            try
            {
                while (!_disposed)
                {
                    string line = reader.ReadLine();
                    if (line == null) break;
                    string clean = line.Trim();
                    if (clean.Length == 0) continue;
                    if (clean.Length > 280) clean = clean.Substring(0, 280);
                    TrayLogger.Log("LOCAL_ASR_STDERR: " + clean);
                }
            }
            catch { }
        }

        private void RecordFailureAndTeardownLocked(string reason)
        {
            ulong now = NativeMethods.GetTickCount64();
            bool tripped = false;
            int recentCount = 0;

            lock (_breakerLock)
            {
                for (int i = _recentFailureTicks.Count - 1; i >= 0; i--)
                {
                    if (now < _recentFailureTicks[i] || (now - _recentFailureTicks[i]) > CircuitFailureWindowMs)
                    {
                        _recentFailureTicks.RemoveAt(i);
                    }
                }
                _recentFailureTicks.Add(now);
                recentCount = _recentFailureTicks.Count;
                if (recentCount >= CircuitFailureLimit)
                {
                    Interlocked.Exchange(ref _circuitOpenUntilTick, (long)(now + CircuitOpenDurationMs));
                    _recentFailureTicks.Clear();
                    tripped = true;
                }
            }

            TeardownProcessLocked(false);
            _activeMode = "fallback";

            if (tripped)
            {
                TrayLogger.Log("LOCAL_ASR_CIRCUIT_OPEN reason=" + reason + " cooldown_s=600");
            }
            else
            {
                TrayLogger.Log("LOCAL_ASR_FAILURE reason=" + reason + " count=" + recentCount + "/" + CircuitFailureLimit);
            }
        }

        private bool IsCircuitOpen()
        {
            long until = Interlocked.Read(ref _circuitOpenUntilTick);
            if (until <= 0) return false;
            ulong now = NativeMethods.GetTickCount64();
            if (now < (ulong)until) return true;
            Interlocked.Exchange(ref _circuitOpenUntilTick, 0);
            return false;
        }

        private void TeardownProcessLocked(bool tryGracefulShutdown)
        {
            Process proc;
            IntPtr job;
            Stream stdin;
            lock (_procLock)
            {
                proc = _process;
                job = _jobHandle;
                stdin = _stdinStream;
                _process = null;
                _jobHandle = IntPtr.Zero;
                _stdinStream = null;
            }

            _isVadReady = false;
            _isReady = false;
            _modelLoaded = false;
            _modelLoading = false;

            if (tryGracefulShutdown && stdin != null && proc != null)
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        int reqId = Interlocked.Increment(ref _nextReqId);
                        byte[] cmd = Utf8NoBom.GetBytes("{\"id\":" + reqId.ToString(CultureInfo.InvariantCulture) + ",\"op\":\"shutdown\"}\n");
                        stdin.Write(cmd, 0, cmd.Length);
                        stdin.Flush();
                        proc.WaitForExit(350);
                    }
                }
                catch { }
            }

            if (proc != null)
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        proc.Kill();
                        proc.WaitForExit(300);
                    }
                }
                catch { }
                try { proc.Dispose(); } catch { }
            }

            if (job != IntPtr.Zero)
            {
                try { NativeMethods.CloseJobHandleSafe(job); } catch { }
            }

            FailAllPendingWaiters();
        }

        private static string NormalizeConfiguredMode(string mode)
        {
            if (string.Equals(mode, UserSettings.LocalAsrVadOnly, StringComparison.OrdinalIgnoreCase))
            {
                return UserSettings.LocalAsrVadOnly;
            }
            if (string.Equals(mode, UserSettings.LocalAsrCloudOnly, StringComparison.OrdinalIgnoreCase))
            {
                return UserSettings.LocalAsrCloudOnly;
            }
            return UserSettings.LocalAsrAuto;
        }

        private static LocalAsrResult MakeFallback(string reason)
        {
            LocalAsrResult res = new LocalAsrResult();
            res.SidecarHandled = false;
            res.SpeechDetected = true;
            res.NeedsCloudEscalation = true;
            res.Transcript = string.Empty;
            res.Reason = reason ?? "unavailable";
            return res;
        }

        private static bool TryExtractPcm16kMono(byte[] wavBytes, out int pcmOffset, out int pcmLength)
        {
            pcmOffset = 0;
            pcmLength = 0;
            if (wavBytes == null || wavBytes.Length <= 44) return false;

            if (wavBytes[0] == (byte)'R' && wavBytes[1] == (byte)'I' && wavBytes[2] == (byte)'F' && wavBytes[3] == (byte)'F' &&
                wavBytes[8] == (byte)'W' && wavBytes[9] == (byte)'A' && wavBytes[10] == (byte)'V' && wavBytes[11] == (byte)'E')
            {
                int pos = 12;
                while (pos + 8 <= wavBytes.Length)
                {
                    bool isData = wavBytes[pos] == (byte)'d' &&
                                  wavBytes[pos + 1] == (byte)'a' &&
                                  wavBytes[pos + 2] == (byte)'t' &&
                                  wavBytes[pos + 3] == (byte)'a';
                    uint chunkSize = (uint)(wavBytes[pos + 4] |
                                            (wavBytes[pos + 5] << 8) |
                                            (wavBytes[pos + 6] << 16) |
                                            (wavBytes[pos + 7] << 24));
                    int dataStart = pos + 8;
                    if (isData)
                    {
                        int avail = wavBytes.Length - dataStart;
                        int len = (chunkSize > 0u && chunkSize <= (uint)avail) ? (int)chunkSize : avail;
                        len &= ~1;
                        if (len <= 0 || len > MaxPcmBytes) return false;
                        pcmOffset = dataStart;
                        pcmLength = len;
                        return true;
                    }
                    long nextPos = (long)dataStart + (long)chunkSize + ((chunkSize & 1u) != 0u ? 1L : 0L);
                    if (nextPos <= pos || nextPos > wavBytes.Length) break;
                    pos = (int)nextPos;
                }

                // Fallback to standard 44-byte canonical WAV header
                int fallbackLen = (wavBytes.Length - 44) & ~1;
                if (fallbackLen > 0 && fallbackLen <= MaxPcmBytes)
                {
                    pcmOffset = 44;
                    pcmLength = fallbackLen;
                    return true;
                }
                return false;
            }

            return false;
        }

        private static int CountSpeechWords(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return 0;
            int count = 0;
            bool inWord = false;
            bool tokenHasAlnum = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c))
                {
                    if (inWord && tokenHasAlnum)
                    {
                        count++;
                    }
                    inWord = false;
                    tokenHasAlnum = false;
                }
                else
                {
                    inWord = true;
                    if (char.IsLetterOrDigit(c))
                    {
                        tokenHasAlnum = true;
                    }
                }
            }
            if (inWord && tokenHasAlnum)
            {
                count++;
            }
            return count;
        }

        private static string BuildTranscribeRequestJson(int reqId, string pcmB64, bool vadOnly, bool dialogActive)
        {
            double vadTh = dialogActive ? DialogVadThreshold : StandbyVadThreshold;
            int minVoicedMs = dialogActive ? DialogMinVoicedMs : StandbyMinVoicedMs;

            var sb = new StringBuilder(pcmB64.Length + 288);
            sb.Append("{\"id\":");
            sb.Append(reqId.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"op\":\"transcribe\",\"pcm_b64\":\"");
            sb.Append(pcmB64);
            sb.Append("\",\"sr\":16000,\"vad_only\":");
            sb.Append(vadOnly ? "true" : "false");
            sb.Append(",\"dialog_active\":");
            sb.Append(dialogActive ? "true" : "false");
            sb.Append(",\"vad_th\":");
            sb.Append(vadTh.ToString("0.00", CultureInfo.InvariantCulture));
            sb.Append(",\"min_voiced_ms\":");
            sb.Append(minVoicedMs.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"lang\":\"ru\",\"prompt\":\"");
            AppendJsonEscaped(sb, DefaultRussianPrompt);
            sb.Append("\"}");
            return sb.ToString();
        }

        private static void AppendJsonEscaped(StringBuilder sb, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '"') sb.Append("\\\"");
                else if (c == '\\') sb.Append("\\\\");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\t') sb.Append("\\t");
                else if (c < 0x20)
                {
                    sb.Append("\\u");
                    sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                }
                else
                {
                    sb.Append(c);
                }
            }
        }

        private static string ReadString(Dictionary<string, object> dict, string key, string fallback)
        {
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return fallback;
            string s = val as string;
            return s != null ? s : fallback;
        }

        private static bool ReadBool(Dictionary<string, object> dict, string key, bool fallback)
        {
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return fallback;
            if (val is bool) return (bool)val;
            bool parsed;
            if (bool.TryParse(val.ToString(), out parsed)) return parsed;
            return fallback;
        }

        private static int ReadInt(Dictionary<string, object> dict, string key, int fallback)
        {
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return fallback;
            try { return Convert.ToInt32(val, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        private static double ReadDouble(Dictionary<string, object> dict, string key, double fallback)
        {
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return fallback;
            try
            {
                double d = Convert.ToDouble(val, CultureInfo.InvariantCulture);
                return (double.IsNaN(d) || double.IsInfinity(d)) ? fallback : d;
            }
            catch
            {
                return fallback;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            TeardownProcessLocked(true);
            try { _rpcGate.Dispose(); } catch { }
        }

        private static class SidecarJsonParser
        {
            public static Dictionary<string, object> ParseObject(string json)
            {
                if (string.IsNullOrEmpty(json)) return null;
                int pos = 0;
                SkipWs(json, ref pos);
                if (pos >= json.Length || json[pos] != '{') return null;
                pos++;

                var dict = new Dictionary<string, object>(16, StringComparer.Ordinal);
                SkipWs(json, ref pos);
                if (pos < json.Length && json[pos] == '}') return dict;

                while (pos < json.Length)
                {
                    SkipWs(json, ref pos);
                    if (pos >= json.Length || json[pos] != '"') return null;
                    string key = ReadJsonString(json, ref pos);
                    if (key == null) return null;

                    SkipWs(json, ref pos);
                    if (pos >= json.Length || json[pos] != ':') return null;
                    pos++;

                    SkipWs(json, ref pos);
                    object val;
                    if (!ReadJsonValue(json, ref pos, 0, out val)) return null;
                    dict[key] = val;

                    SkipWs(json, ref pos);
                    if (pos >= json.Length) return null;
                    if (json[pos] == ',')
                    {
                        pos++;
                        continue;
                    }
                    if (json[pos] == '}') return dict;
                    return null;
                }
                return null;
            }

            private static bool ReadJsonValue(string s, ref int pos, int depth, out object val)
            {
                val = null;
                if (depth > 8 || pos >= s.Length) return false;
                char c = s[pos];
                if (c == '"')
                {
                    string str = ReadJsonString(s, ref pos);
                    if (str == null) return false;
                    val = str;
                    return true;
                }
                if (c == 't' && MatchesLiteral(s, pos, "true"))
                {
                    pos += 4;
                    val = true;
                    return true;
                }
                if (c == 'f' && MatchesLiteral(s, pos, "false"))
                {
                    pos += 5;
                    val = false;
                    return true;
                }
                if (c == 'n' && MatchesLiteral(s, pos, "null"))
                {
                    pos += 4;
                    val = null;
                    return true;
                }
                if (c == '-' || (c >= '0' && c <= '9'))
                {
                    int start = pos;
                    bool isFloat = false;
                    if (s[pos] == '-') pos++;
                    while (pos < s.Length)
                    {
                        char d = s[pos];
                        if (d >= '0' && d <= '9') { pos++; continue; }
                        if (d == '.' || d == 'e' || d == 'E' || d == '+' || d == '-')
                        {
                            isFloat = true;
                            pos++;
                            continue;
                        }
                        break;
                    }
                    string token = s.Substring(start, pos - start);
                    if (!isFloat)
                    {
                        long lv;
                        if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out lv))
                        {
                            val = lv;
                            return true;
                        }
                    }
                    double dv;
                    if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out dv))
                    {
                        val = dv;
                        return true;
                    }
                    return false;
                }
                if (c == '{' || c == '[')
                {
                    return SkipComposite(s, ref pos, depth + 1);
                }
                return false;
            }

            private static bool SkipComposite(string s, ref int pos, int depth)
            {
                if (depth > 8 || pos >= s.Length) return false;
                char open = s[pos];
                char close = (open == '{') ? '}' : ']';
                pos++;
                while (pos < s.Length)
                {
                    SkipWs(s, ref pos);
                    if (pos >= s.Length) return false;
                    if (s[pos] == close) { pos++; return true; }
                    if (s[pos] == '"')
                    {
                        if (ReadJsonString(s, ref pos) == null) return false;
                    }
                    else if (s[pos] == '{' || s[pos] == '[')
                    {
                        if (!SkipComposite(s, ref pos, depth + 1)) return false;
                    }
                    else
                    {
                        pos++;
                    }
                }
                return false;
            }

            private static string ReadJsonString(string s, ref int pos)
            {
                if (pos >= s.Length || s[pos] != '"') return null;
                pos++;
                var sb = new StringBuilder(32);
                while (pos < s.Length)
                {
                    char c = s[pos++];
                    if (c == '"') return sb.ToString();
                    if (c == '\\')
                    {
                        if (pos >= s.Length) return null;
                        char esc = s[pos++];
                        if (esc == '"' || esc == '\\' || esc == '/') sb.Append(esc);
                        else if (esc == 'b') sb.Append('\b');
                        else if (esc == 'f') sb.Append('\f');
                        else if (esc == 'n') sb.Append('\n');
                        else if (esc == 'r') sb.Append('\r');
                        else if (esc == 't') sb.Append('\t');
                        else if (esc == 'u' && pos + 4 <= s.Length)
                        {
                            int code;
                            if (!int.TryParse(s.Substring(pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                            {
                                return null;
                            }
                            sb.Append((char)code);
                            pos += 4;
                        }
                        else
                        {
                            return null;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                return null;
            }

            private static bool MatchesLiteral(string s, int pos, string lit)
            {
                if (pos + lit.Length > s.Length) return false;
                for (int i = 0; i < lit.Length; i++)
                {
                    if (s[pos + i] != lit[i]) return false;
                }
                int end = pos + lit.Length;
                if (end < s.Length && char.IsLetterOrDigit(s[end])) return false;
                return true;
            }

            private static void SkipWs(string s, ref int pos)
            {
                while (pos < s.Length)
                {
                    char c = s[pos];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') pos++;
                    else break;
                }
            }
        }
    }
}
