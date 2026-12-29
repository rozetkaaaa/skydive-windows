using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DeskDiveTray
{
    internal sealed class RecordedUtteranceMeta
    {
        public int VoicedMs;
        public double PeakBandRms;
        public double MeanBandRms;
        public double NoiseFloor;
        public ulong StartTickMs;
        public ulong EndTickMs;
    }

    // Deadlock-free Native Windows 11 16kHz Mono 16-bit PCM Recorder (v8).
    // Uses Win32 CALLBACK_EVENT (0x00050000) exclusively on a dedicated background thread.
    // Stop() is 100% lock-free (< 0.1ms) and safe to call directly from the WPF UI thread.
    internal sealed class WaveInRecorder : IDisposable
    {
        private const int SampleRate = 16000;
        private const int BytesPerSample = 2;
        private const int BytesPerSecond = SampleRate * BytesPerSample; // 32000
        private const int BytesPerMs = BytesPerSecond / 1000;           // 32

        private const int ChunkMs = 50;
        private const int ChunkBytes = BytesPerMs * ChunkMs;            // 1600 bytes @ 16kHz mono 16-bit
        private const int NumBuffers = 8;                               // 400ms ring buffer
        private const int WaitTimeoutMs = 250;                          // 5x ChunkMs — eliminates 40Hz double-wake spam
        private const int MaxConsecutiveEmptyWaits = 20;                // 5.0s stalled driver detection
        private const int MaxConsecutiveAddErrors = 3;
        private const int DeviceReleaseWaitMs = 800;                    // Off-UI wait for hWaveIn release on Stop->Start
        private const ulong ReconnectDebounceMs = 200UL;                // Coalesce Core Audio multi-role switch bursts
        private const uint MmsysErrAllocated = 4u;
        private const uint WavErrStillPlaying = 33u;
        private const uint WaveMapperUInt = 0xFFFFFFFFu;

        // Cached native WAVEHDR field offsets (eliminates per-chunk PtrToStructure/StructureToPtr boxing)
        private static readonly int WaveHdrBytesRecordedOffset =
            Marshal.OffsetOf(typeof(NativeMethods.WAVEHDR), "dwBytesRecorded").ToInt32();
        private static readonly int WaveHdrFlagsOffset =
            Marshal.OffsetOf(typeof(NativeMethods.WAVEHDR), "dwFlags").ToInt32();

        // 2nd-order Butterworth Biquad cascade (HPF 160 Hz + LPF 3600 Hz @ 16kHz, Q = 1/sqrt(2))
        private const double HpfCutoffHz = 160.0;
        private const double LpfCutoffHz = 3600.0;
        private const double ButterworthQ = 0.7071067811865475244;
        private const int FilterWarmupSamples = 32;

        private static readonly double HpfB0;
        private static readonly double HpfB1;
        private static readonly double HpfB2;
        private static readonly double HpfA1;
        private static readonly double HpfA2;

        private static readonly double LpfB0;
        private static readonly double LpfB1;
        private static readonly double LpfB2;
        private static readonly double LpfA1;
        private static readonly double LpfA2;

        // ASR Lavalier Conditioning DSP (v9): 80 Hz 2nd-order Butterworth HPF + soft floor gate + capped AGC + soft limiter
        private const double AsrHpfCutoffHz = 80.0;
        private const int AsrFrameSamples = 320;                        // 20ms @ 16kHz
        private const int AsrHpfEdgePadSamples = 64;                    // 4ms symmetric mirror warmup for edge continuity
        private const double AsrSilenceSkipRms = 40.0;                  // Pure silence stays unboosted
        private const double AsrTargetSpeechRms = 4500.0;               // ~-17.2 dBFS target speech RMS
        private const double AsrAgcMaxGain = 10.0;                      // +20 dB max boost cap for quiet USB lavalier
        private const double AsrAgcMinGain = 0.25;                      // Gentle trim when already very loud
        private const double AsrStationaryMaxSpeechToFloorRatio = 1.55; // Stationary noise guard: speechRms / p20
        private const double AsrStationaryMaxP95ToFloorRatio = 1.65;    // Stationary noise guard: p95 / p20 modulation
        private const double AsrNoiseGateMinSnrRatio = 2.0;             // Engage soft gate only when speech >= 2x noise floor
        private const double AsrNoiseGateMaxFloorRms = 1200.0;          // Above 1200 RMS p20 is speech, never room noise floor
        private const double AsrNoiseGateFloorGain = 0.28;              // Gentle -11 dB attenuation on pure sub-floor noise
        private const double AsrGateAttackMs = 5.0;                     // Fast 5ms open (never clips leading consonants)
        private const double AsrGateReleaseMs = 55.0;                   // Smooth 55ms release (never chops consonant tails)
        private const double AsrLimiterKneeStart = 21000.0;             // Linear up to -3.9 dBFS
        private const double AsrLimiterCeiling = 29500.0;               // Smooth tanh asymptote ceiling (~-0.9 dBFS)

        private static readonly double AsrHpfB0;
        private static readonly double AsrHpfB1;
        private static readonly double AsrHpfB2;
        private static readonly double AsrHpfA1;
        private static readonly double AsrHpfA2;
        private static readonly double AsrGateAttackAlpha;
        private static readonly double AsrGateReleaseAlpha;

        // Spectral speech VAD, ZCR hysteresis & speaker/headphones ducking
        private const double VadZcrHysteresis = 8.0;                    // Deadband prevents micro-noise zero crossings
        private const double VadZcrMin = 0.015;                         // Rejects <120Hz desk thumps / hum
        private const double VadZcrMax = 0.48;                          // Rejects high-frequency mouse / keyboard clicks
        private const double VadZcrMaxEnergyOverride = 1.4;             // Strong sibilants bypass ZCR max gate
        private const double VadHighEnergyOverride = 1.8;               // Strong band energy overrides ZCR min gate
        private const double SpeakerThresholdMultiplier = 2.15;         // Strong boost while speakers play audio
        private const double HeadphonesThresholdMultiplier = 1.30;      // Moderate boost in headphones mode

        // Adaptive noise-floor VAD & utterance tail tuning (v8 dual-profile: soft Silero pre-filter vs hard DSP fallback)
        private const int CalibrationChunks = 3;                        // 150ms initial noise floor
        private const double VadMinThresholdPtt = 120.0;
        private const double VadFloorMultiplierPtt = 2.8;
        private const int SpeechMinChunksPtt = 3;                       // >= 150ms in PTT
        private const double VadMinThresholdSoft = 180.0;               // When LocalAsrSidecar Silero VAD is active
        private const double VadFloorMultiplierSoft = 3.2;
        private const int SpeechMinChunksSoft = 4;                      // >= 200ms in soft pre-filter mode
        private const int ContinuousMinVoicedMsSoft = 240;
        private const double VadMinThresholdSoftDialog = 120.0;         // Active-dialog quiet lavalier threshold
        private const double VadFloorMultiplierSoftDialog = 1.45;       // Passes ~5-6 dB SNR noisy lavalier speech to Silero VAD v6
        private const int SpeechMinChunksSoftDialog = 2;                // >= 100ms trigger during active dialog
        private const int ContinuousMinVoicedMsSoftDialog = 180;        // Relaxed min voiced gate during active dialog
        private const double VadMinThresholdHard = 320.0;               // Fallback without Silero VAD
        private const double VadFloorMultiplierHard = 4.2;
        private const int SpeechMinChunksHard = 5;                      // >= 250ms in hard fallback mode
        private const int ContinuousMinVoicedMsHard = 320;
        private const double HardFallbackMinMeanBandRms = 240.0;
        private const double HardFallbackMeanFloorMultiplier = 3.2;
        private const double HardFallbackMinPeakBandRms = 350.0;
        private const double HardFallbackPeakFloorMultiplier = 4.5;
        private const double VadMinThresholdBargeInHard = 240.0;
        private const int SpeechMinChunksBargeIn = 4;                   // >= 200ms crisp mid-task trigger ("стоп","пауза","ниже") without 100ms click shards
        private const int ContinuousMinVoicedMsBargeIn = 220;           // >= 220ms voiced gate in barge-in mode (prevents 100-150ms sentence shattering)
        private const double VadMaxThreshold = 2400.0;
        private const double FloorAlphaDown = 0.14;                     // Fast recovery when ambient noise drops
        private const double FloorAlphaUp = 0.06;                       // Responsive climb against room noise
        private const double FloorAlphaUpSoftDialog = 0.015;            // Gentle floor rise in active noisy dialog so speech never starves Silero VAD
        private const double FloorAlphaWeakNonSpeech = 0.015;           // Gentle climb on weak non-speech bursts
        internal const int FastBargeInSilenceChunks = 13;               // Legacy v11 ABI constant (650ms) preserved for v11_g07
        private const int FastBargeInShortSilenceChunksV14 = 9;         // 450ms crisp short barge-in silence tail (v14)
        private const int FastBargeInShortMaxMs = 900;                  // Only short <= 900ms barge-in uses 450ms tail
        internal const int ShortSpeechSilenceChunks = 11;               // 550ms wakeword short-command release (v14)
        internal const int StreamingShortSpeechSilenceChunks = 16;      // Legacy v11 ABI constant (800ms) preserved for v11_g07
        internal const int MediumSpeechSilenceChunks = 17;              // 850ms medium-command release (v14)
        internal const int DialogShortSpeechSilenceChunks = 12;         // 600ms active-dialog short-command release (v14)
        internal const int StreamingDialogShortSpeechSilenceChunks = 20; // Legacy v11 ABI constant (1000ms) preserved for v11_g07
        internal const int DialogLongSpeechSilenceChunks = 25;          // 1250ms long-dictation tail (voicedMs >= 4200 || speechDurationMs >= 5000)
        internal const int DialogVeryLongSpeechSilenceChunks = 30;      // 1500ms very-long-dictation tail (voicedMs >= 5000)
        internal const int DictationPauseToleranceBaseSilenceChunks = 44;     // 2200ms thinking-pause grace when DictationPauseToleranceActive (v16)
        internal const int DictationPauseToleranceLongSilenceChunks = 48;     // 2400ms extended thinking-pause grace for medium/long dictation (v16)
        internal const int DictationPauseToleranceVeryLongSilenceChunks = 52; // 2600ms max thinking-pause grace for very long uncut dictation (v16)
        private const int ShortCommandMaxVoicedMs = 2000;
        private const int ShortCommandMaxDurationMs = 2600;
        private const int MediumCommandMaxVoicedMs = 4200;
        private const int LongDictationMinDurationMs = 5000;
        private const int VeryLongSpeechVoicedMs = 5000;
        private const int NoSpeechTimeoutChunks = 190;                  // 9.5s no-speech auto-cancel (single-shot mode only)
        internal const int MaxUtteranceChunksV12 = 2400;                // 120s continuous uncut dictation (v16, raised from 1200)
        private const int MaxChunks = MaxUtteranceChunksV12;            // 120s soft safety cap per utterance (utteranceChunks only)
        internal const int SoftCapGraceChunks = 24;                     // +1200ms soft-boundary grace when actively voiced at MaxChunks
        private const int SoftCapSilenceBoundaryChunks = 3;             // 150ms natural breath/silence boundary during soft-cap grace (>100ms plosive closure)
        private const int MaxPcmBytes = BytesPerSecond * 126;           // Accommodates full 120s utterance + 1.2s soft-cap grace + pre-roll
        private const int ContinuousPreSpeechKeepBytes = BytesPerMs * 400; // Keep 400ms rolling pre-roll in continuous mode
        private const int ContinuousPreSpeechCompactAt = BytesPerSecond * 2;
        private const double LevelChangeDeadband = 0.025;               // 0 LevelChanged events/sec in silence

        // Dead mic detection (first 10 seconds = 200 chunks)
        private const int DeadMicCheckChunks = 200;
        private const double DeadMicPeakRmsThreshold = 3.0;

        // Silence trimming, closure gap bridging, anti-click impulse filter & WAV bounds
        private const int MinManualSendBytes = BytesPerMs * 300;        // 300ms minimum for manual quiet send
        private const int TrimPadPreBytes = BytesPerMs * 160;           // 160ms safety pad before speech (even)
        private const int TrimPadPostBytes = BytesPerMs * 220;          // 220ms safety pad after speech (even)
        private const int TrimScanFrameBytes = BytesPerMs * 25;         // 25ms (800-byte) trim scan resolution
        private const int MaxClosureGapFrames = 4;                      // Bridge up to 100ms consonant closures (т/к/п/с)
        private const int TrimBackLookBytes = BytesPerMs * 250;         // 250ms lookback for soft leading consonants
        private const int TrimFwdLookBytes = BytesPerMs * 320;          // 320ms lookahead for soft trailing endings
        private const int MinTrimmedBytes = BytesPerMs * 150;
        private const int ImpulseShortClipMaxBytes = BytesPerMs * 450;  // Transient impulse check applies to short (< 450ms) clips
        private const int ImpulseSubFrameBytes = BytesPerMs * 10;       // 10ms (320-byte) sub-frame resolution
        private const double ImpulsePeakToMeanMax = 4.2;                // Crest factor threshold for click rejection
        private const double ImpulsePeakWidthFraction = 0.35;           // Peak width measured above 35% of max RMS
        private const int ImpulseMaxPeakFrames = 3;                     // Click peak duration <= 30ms (3 x 10ms)

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        private struct WAVEINCAPSW
        {
            public ushort wMid;
            public ushort wPid;
            public uint vDriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szPname;
            public uint dwFormats;
            public ushort wChannels;
            public ushort wReserved1;
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        private static extern uint waveInGetDevCapsW(UIntPtr uDeviceID, out WAVEINCAPSW pwic, uint cbwic);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("winmm.dll")]
        private static extern uint waveInGetID(IntPtr hwi, out uint puDeviceID);

        static WaveInRecorder()
        {
            double hpW0 = (2.0 * Math.PI * HpfCutoffHz) / SampleRate;
            double hpCos = Math.Cos(hpW0);
            double hpSin = Math.Sin(hpW0);
            double hpAlpha = hpSin / (2.0 * ButterworthQ);
            double hpA0 = 1.0 + hpAlpha;
            HpfB0 = ((1.0 + hpCos) * 0.5) / hpA0;
            HpfB1 = -(1.0 + hpCos) / hpA0;
            HpfB2 = ((1.0 + hpCos) * 0.5) / hpA0;
            HpfA1 = (-2.0 * hpCos) / hpA0;
            HpfA2 = (1.0 - hpAlpha) / hpA0;

            double lpW0 = (2.0 * Math.PI * LpfCutoffHz) / SampleRate;
            double lpCos = Math.Cos(lpW0);
            double lpSin = Math.Sin(lpW0);
            double lpAlpha = lpSin / (2.0 * ButterworthQ);
            double lpA0 = 1.0 + lpAlpha;
            LpfB0 = ((1.0 - lpCos) * 0.5) / lpA0;
            LpfB1 = (1.0 - lpCos) / lpA0;
            LpfB2 = ((1.0 - lpCos) * 0.5) / lpA0;
            LpfA1 = (-2.0 * lpCos) / lpA0;
            LpfA2 = (1.0 - lpAlpha) / lpA0;

            double asrW0 = (2.0 * Math.PI * AsrHpfCutoffHz) / SampleRate;
            double asrCos = Math.Cos(asrW0);
            double asrSin = Math.Sin(asrW0);
            double asrAlpha = asrSin / (2.0 * ButterworthQ);
            double asrA0 = 1.0 + asrAlpha;
            AsrHpfB0 = ((1.0 + asrCos) * 0.5) / asrA0;
            AsrHpfB1 = -(1.0 + asrCos) / asrA0;
            AsrHpfB2 = ((1.0 + asrCos) * 0.5) / asrA0;
            AsrHpfA1 = (-2.0 * asrCos) / asrA0;
            AsrHpfA2 = (1.0 - asrAlpha) / asrA0;

            AsrGateAttackAlpha = 1.0 - Math.Exp(-1.0 / ((AsrGateAttackMs / 1000.0) * SampleRate));
            AsrGateReleaseAlpha = 1.0 - Math.Exp(-1.0 / ((AsrGateReleaseMs / 1000.0) * SampleRate));
        }

        private struct BiquadState
        {
            public double HpZ1;
            public double HpZ2;
            public double LpZ1;
            public double LpZ2;
            public int LastSign;
        }

        private sealed class RecordingSession
        {
            public volatile bool StopRequested;
            public volatile bool SendEvenIfQuiet;
            public volatile bool SpeechActive;
            public readonly AutoResetEvent SignalEvent = new AutoResetEvent(false);
            public readonly ManualResetEventSlim ClosedEvent = new ManualResetEventSlim(false);

            // Atomic 2-sided DisposeGate for ClosedEvent:
            // Starts at 1 (owned by this session's RecordLoop worker).
            // A superseding Start()/RequestReconnect() atomically acquires +1 ref before waiting.
            // Whichever side drops the count to 0 deterministically disposes ClosedEvent.
            private int _closedEventRefs = 1;

            public void SignalSafe()
            {
                try { SignalEvent.Set(); } catch { }
            }

            public bool TryAddClosedRef()
            {
                while (true)
                {
                    int cur = Interlocked.CompareExchange(ref _closedEventRefs, 0, 0);
                    if (cur <= 0) return false;
                    if (Interlocked.CompareExchange(ref _closedEventRefs, cur + 1, cur) == cur)
                    {
                        return true;
                    }
                }
            }

            public void ReleaseClosedRef()
            {
                if (Interlocked.Decrement(ref _closedEventRefs) == 0)
                {
                    try { ClosedEvent.Dispose(); } catch { }
                }
            }
        }

        private readonly object _stateLock = new object();
        private readonly List<Thread> _liveWorkers = new List<Thread>();
        private volatile bool _isActive = false;
        private volatile bool _disposed = false;
        private volatile bool _continuousMode = false;
        private volatile RecordingSession _session = null;

        private volatile bool _speakerActive = false;
        private volatile bool _headphonesMode = false;
        private volatile bool _useSoftVadPreFilter = false;
        private volatile bool _dialogActiveMode = false;
        private volatile bool _streamingAsrActive = false;
        private ulong _lastReconnectTickMs = 0UL;
        private long _stopEpoch = 0;

        public volatile bool FastBargeInMode = false;
        public volatile bool DictationPauseToleranceActive = false;

        public event Action SpeechStarted;
        public event Action SpeechEnded;
        public event Action<double> LevelChanged;
        public event Action<byte[], int, bool, bool> RawPcmChunkCaptured;
        public event Action<byte[], bool> RecordingFinished;
        public event Action<byte[], bool, RecordedUtteranceMeta> RecordingFinishedEx;
        public event Action<string> DeviceOpened;
        public event Action<string> ErrorOccurred;
        public event Action<string> DeadMicDetected;

        public bool UseSoftVadPreFilter
        {
            get { return _useSoftVadPreFilter; }
            set { _useSoftVadPreFilter = value; }
        }

        public bool ContinuousMode
        {
            get { return _continuousMode; }
            set { _continuousMode = value; }
        }

        public bool DialogActiveMode
        {
            get { return _dialogActiveMode; }
            set { _dialogActiveMode = value; }
        }

        public bool StreamingAsrActive
        {
            get { return _streamingAsrActive; }
            set { _streamingAsrActive = value; }
        }

        public bool IsSpeechActive
        {
            get
            {
                RecordingSession s = _session;
                return _isActive && s != null && !s.StopRequested && s.SpeechActive;
            }
        }

        public bool IsRecording
        {
            get
            {
                RecordingSession s = _session;
                return _isActive && s != null && !s.StopRequested;
            }
        }

        // Hold timer lives strictly in AudioDuckingMonitor (no duplicate 400ms hold here).
        public void SetSpeakerActive(bool active)
        {
            _speakerActive = active;
        }

        public void SetHeadphonesMode(bool isHeadphones)
        {
            _headphonesMode = isHeadphones;
        }

        public bool Start()
        {
            return StartInternal(false, false, 0L);
        }

        // Cleanly restarts capture on the current default input device (e.g., on DefaultCaptureDeviceChanged).
        // Single _stateLock + atomic _stopEpoch eliminates TOCTOU mic-resurrection against lock-free Stop().
        public void RequestReconnect()
        {
            if (_disposed) return;
            long expectedStopEpoch = Interlocked.Read(ref _stopEpoch);
            if (StartInternal(true, true, expectedStopEpoch))
            {
                TrayLogger.Log("MIC_RECONNECT_REQUESTED");
            }
        }

        private bool StartInternal(bool forceRestart, bool isReconnect, long expectedStopEpoch)
        {
            RecordingSession prevSessionToWait = null;
            RecordingSession newSession = null;
            Thread worker = null;

            lock (_stateLock)
            {
                if (_disposed) return false;
                RecordingSession cur = _session;

                if (isReconnect)
                {
                    if (!_isActive || cur == null || cur.StopRequested)
                    {
                        return false;
                    }
                    if (Interlocked.Read(ref _stopEpoch) != expectedStopEpoch)
                    {
                        return false;
                    }
                    ulong now = NativeMethods.GetTickCount64();
                    if (_lastReconnectTickMs > 0UL && now >= _lastReconnectTickMs && (now - _lastReconnectTickMs) < ReconnectDebounceMs)
                    {
                        return false;
                    }
                    _lastReconnectTickMs = now;
                }
                else if (!forceRestart && _isActive && cur != null && !cur.StopRequested)
                {
                    return true;
                }

                if (cur != null)
                {
                    if (!cur.StopRequested)
                    {
                        cur.SendEvenIfQuiet = false;
                        cur.StopRequested = true;
                        cur.SignalSafe();
                    }
                    if (cur.TryAddClosedRef())
                    {
                        prevSessionToWait = cur;
                    }
                }

                newSession = new RecordingSession();
                _session = newSession;
                _isActive = true;

                // Dekker ordering check: Stop() increments _stopEpoch BEFORE reading _session.
                // Checking _stopEpoch AFTER publishing _session guarantees a concurrent Stop() cannot be lost.
                if (isReconnect && Interlocked.Read(ref _stopEpoch) != expectedStopEpoch)
                {
                    newSession.StopRequested = true;
                    _session = null;
                    _isActive = false;
                    if (prevSessionToWait != null)
                    {
                        prevSessionToWait.ReleaseClosedRef();
                    }
                    newSession.ReleaseClosedRef();
                    try { newSession.SignalEvent.Dispose(); } catch { }
                    return false;
                }

                RecordingSession capturedNew = newSession;
                RecordingSession capturedPrev = prevSessionToWait;
                worker = new Thread(delegate() { RecordLoop(capturedNew, capturedPrev); });
                worker.IsBackground = true;
                worker.Name = "SkydiveWaveIn";
                _liveWorkers.Add(worker);
            }

            try
            {
                worker.Start();
                return true;
            }
            catch
            {
                lock (_stateLock)
                {
                    _liveWorkers.Remove(worker);
                    if (_session == newSession)
                    {
                        _session = null;
                        _isActive = false;
                    }
                }
                if (prevSessionToWait != null)
                {
                    prevSessionToWait.ReleaseClosedRef();
                }
                newSession.ReleaseClosedRef();
                try { newSession.SignalEvent.Dispose(); } catch { }
                return false;
            }
        }

        // 100% lock-free (< 0.1ms) — safe to invoke directly from WPF UI thread at any time.
        public void Stop(bool sendEvenIfQuiet)
        {
            Interlocked.Increment(ref _stopEpoch);
            RecordingSession s = _session;
            if (s == null) return;
            s.SendEvenIfQuiet = sendEvenIfQuiet;
            s.SpeechActive = false;
            s.StopRequested = true;
            s.SignalSafe();
        }

        private void GetActiveVadProfile(
            out double minThreshold,
            out double floorMultiplier,
            out int minSpeechChunks,
            out int minVoicedMs)
        {
            if (!_continuousMode)
            {
                minThreshold = VadMinThresholdPtt;
                floorMultiplier = VadFloorMultiplierPtt;
                minSpeechChunks = SpeechMinChunksPtt;
                minVoicedMs = 150;
                return;
            }

            if (FastBargeInMode)
            {
                minThreshold = _useSoftVadPreFilter ? VadMinThresholdSoft : VadMinThresholdBargeInHard;
                floorMultiplier = VadFloorMultiplierSoft;
                minSpeechChunks = SpeechMinChunksBargeIn;
                minVoicedMs = ContinuousMinVoicedMsBargeIn;
                return;
            }

            if (_useSoftVadPreFilter)
            {
                if (_dialogActiveMode)
                {
                    minThreshold = VadMinThresholdSoftDialog;
                    floorMultiplier = VadFloorMultiplierSoftDialog;
                    minSpeechChunks = SpeechMinChunksSoftDialog;
                    minVoicedMs = ContinuousMinVoicedMsSoftDialog;
                    return;
                }
                minThreshold = VadMinThresholdSoft;
                floorMultiplier = VadFloorMultiplierSoft;
                minSpeechChunks = SpeechMinChunksSoft;
                minVoicedMs = ContinuousMinVoicedMsSoft;
                return;
            }

            minThreshold = VadMinThresholdHard;
            floorMultiplier = VadFloorMultiplierHard;
            minSpeechChunks = SpeechMinChunksHard;
            minVoicedMs = ContinuousMinVoicedMsHard;
        }

        internal int GetAdaptiveSilenceTailChunks(int speechDurationMs, int voicedMs)
        {
            // v16: Dynamically extend thinking-pause silence tolerance (~2200-2600ms) while
            // live ASR partial indicates dictation or an incomplete thought pause, keeping normal
            // short commands fast (450-650ms) when false.
            if (DictationPauseToleranceActive)
            {
                if (voicedMs >= VeryLongSpeechVoicedMs)
                {
                    return DictationPauseToleranceVeryLongSilenceChunks;
                }
                if (voicedMs >= ShortCommandMaxVoicedMs || speechDurationMs >= ShortCommandMaxDurationMs)
                {
                    return DictationPauseToleranceLongSilenceChunks;
                }
                return DictationPauseToleranceBaseSilenceChunks;
            }

            if (FastBargeInMode)
            {
                if (speechDurationMs <= FastBargeInShortMaxMs)
                {
                    return FastBargeInShortSilenceChunksV14;
                }
                if (voicedMs >= MediumCommandMaxVoicedMs || speechDurationMs >= LongDictationMinDurationMs)
                {
                    return DialogLongSpeechSilenceChunks;
                }
                return MediumSpeechSilenceChunks;
            }

            // v14 sub-second short-command tail (550ms wakeword / 600ms dialog)
            if (voicedMs < ShortCommandMaxVoicedMs && speechDurationMs < ShortCommandMaxDurationMs)
            {
                return _dialogActiveMode
                    ? DialogShortSpeechSilenceChunks
                    : ShortSpeechSilenceChunks;
            }

            // Preserve 1250-1500ms tail for long dictations so 120s speech never chops mid-breath
            if (voicedMs >= VeryLongSpeechVoicedMs)
            {
                return DialogVeryLongSpeechSilenceChunks;
            }
            if (voicedMs >= MediumCommandMaxVoicedMs || speechDurationMs >= LongDictationMinDurationMs)
            {
                return DialogLongSpeechSilenceChunks;
            }

            // Medium commands (850ms)
            return MediumSpeechSilenceChunks;
        }

        internal static bool ShouldFinalizeAtUtteranceCap(int utteranceChunks, int silentAfterSpeechChunks)
        {
            if (utteranceChunks < MaxChunks)
            {
                return false;
            }
            if (utteranceChunks >= (MaxChunks + SoftCapGraceChunks))
            {
                return true;
            }
            return silentAfterSpeechChunks >= SoftCapSilenceBoundaryChunks;
        }

        private static string QueryWaveInDeviceName(IntPtr hWaveIn)
        {
            try
            {
                uint devId = WaveMapperUInt;
                uint idRc = waveInGetID(hWaveIn, out devId);
                uint capsSize = (uint)Marshal.SizeOf(typeof(WAVEINCAPSW));
                WAVEINCAPSW caps;

                if (idRc == 0u && devId != WaveMapperUInt)
                {
                    if (waveInGetDevCapsW(new UIntPtr(devId), out caps, capsSize) == 0u && !string.IsNullOrEmpty(caps.szPname))
                    {
                        return SanitizeDeviceName(caps.szPname);
                    }
                }

                // On Windows Vista+/11, WinMM device 0 maps to the current default capture endpoint
                if (waveInGetDevCapsW(UIntPtr.Zero, out caps, capsSize) == 0u && !string.IsNullOrEmpty(caps.szPname))
                {
                    return SanitizeDeviceName(caps.szPname);
                }

                if (waveInGetDevCapsW(new UIntPtr(WaveMapperUInt), out caps, capsSize) == 0u && !string.IsNullOrEmpty(caps.szPname))
                {
                    return SanitizeDeviceName(caps.szPname);
                }
            }
            catch { }
            return "default";
        }

        private static string SanitizeDeviceName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "default";
            string s = raw.Replace('\r', ' ').Replace('\n', ' ').Replace('"', '\'').Trim();
            return string.IsNullOrEmpty(s) ? "default" : s;
        }

        private void RecordLoop(RecordingSession session, RecordingSession prevSession)
        {
            IntPtr hWaveIn = IntPtr.Zero;
            IntPtr[] hdrPtrs = new IntPtr[NumBuffers];
            bool[] hdrPrepared = new bool[NumBuffers];
            bool[] hdrSafeToFree = new bool[NumBuffers];
            bool[] inQueue = new bool[NumBuffers];
            GCHandle[] bufHandles = new GCHandle[NumBuffers];
            byte[][] buffers = new byte[NumBuffers][];
            uint hdrSize = (uint)Marshal.SizeOf(typeof(NativeMethods.WAVEHDR));

            for (int i = 0; i < NumBuffers; i++)
            {
                hdrSafeToFree[i] = true;
            }

            bool eventRefAdded = false;
            bool waveClosedOk = true;
            byte[] finalWav = null;
            RecordedUtteranceMeta finalMeta = null;
            bool hadSpeech = false;
            bool speechActiveLocal = false;
            string errMsg = null;
            double lastEmittedLevel = 0.0;
            string openedDevName = "default";

            try
            {
                if (prevSession != null)
                {
                    try { prevSession.ClosedEvent.Wait(DeviceReleaseWaitMs); } catch { }
                    finally { prevSession.ReleaseClosedRef(); }
                    prevSession = null;
                }

                if (session.StopRequested || _disposed) return;

                NativeMethods.WAVEFORMATEX fmt = new NativeMethods.WAVEFORMATEX();
                fmt.wFormatTag = 1; // WAVE_FORMAT_PCM
                fmt.nChannels = 1;
                fmt.nSamplesPerSec = SampleRate;
                fmt.nAvgBytesPerSec = BytesPerSecond;
                fmt.nBlockAlign = BytesPerSample;
                fmt.wBitsPerSample = 16;
                fmt.cbSize = 0;

                // Pin SafeWaitHandle refcount BEFORE handing raw OS event handle to WinMM
                session.SignalEvent.SafeWaitHandle.DangerousAddRef(ref eventRefAdded);
                IntPtr hEvent = session.SignalEvent.SafeWaitHandle.DangerousGetHandle();

                uint rc = 0u;
                for (int openAttempt = 0; openAttempt < 3; openAttempt++)
                {
                    rc = NativeMethods.waveInOpen(
                        out hWaveIn,
                        NativeMethods.WAVE_MAPPER,
                        ref fmt,
                        hEvent,
                        IntPtr.Zero,
                        NativeMethods.CALLBACK_EVENT);
                    if (rc == 0u) break;
                    hWaveIn = IntPtr.Zero;
                    if (rc != MmsysErrAllocated || session.StopRequested || _disposed || openAttempt == 2)
                    {
                        break;
                    }
                    session.SignalEvent.WaitOne(60);
                    if (session.StopRequested || _disposed) return;
                }
                if (rc != 0u || hWaveIn == IntPtr.Zero)
                {
                    hWaveIn = IntPtr.Zero;
                    TrayLogger.Log("MIC_OPEN_ERR rc=" + rc);
                    errMsg = ErrorHumanizer.HumanizeMicError((int)rc, "open");
                    return;
                }
                waveClosedOk = false;

                int queuedCount = 0;
                for (int i = 0; i < NumBuffers; i++)
                {
                    buffers[i] = new byte[ChunkBytes];
                    bufHandles[i] = GCHandle.Alloc(buffers[i], GCHandleType.Pinned);

                    NativeMethods.WAVEHDR hdr = new NativeMethods.WAVEHDR();
                    hdr.lpData = bufHandles[i].AddrOfPinnedObject();
                    hdr.dwBufferLength = (uint)ChunkBytes;
                    hdr.dwBytesRecorded = 0;
                    hdr.dwUser = new IntPtr(i);
                    hdr.dwFlags = 0;
                    hdr.dwLoops = 0;
                    hdr.lpNext = IntPtr.Zero;
                    hdr.reserved = IntPtr.Zero;

                    hdrPtrs[i] = Marshal.AllocHGlobal((int)hdrSize);
                    Marshal.StructureToPtr(hdr, hdrPtrs[i], false);

                    uint prepRc = NativeMethods.waveInPrepareHeader(hWaveIn, hdrPtrs[i], hdrSize);
                    if (prepRc != 0u)
                    {
                        TrayLogger.Log("MIC_PREP_ERR buf=" + i + " rc=" + prepRc);
                        errMsg = ErrorHumanizer.HumanizeMicError((int)prepRc, "prepare");
                        return;
                    }
                    hdrPrepared[i] = true;
                    hdrSafeToFree[i] = false;

                    uint addRc = NativeMethods.waveInAddBuffer(hWaveIn, hdrPtrs[i], hdrSize);
                    if (addRc != 0u)
                    {
                        TrayLogger.Log(string.Format(
                            CultureInfo.InvariantCulture,
                            "MIC_ADDBUF_ERR phase=init buf={0} rc={1} queued={2}",
                            i, addRc, queuedCount));
                        errMsg = ErrorHumanizer.HumanizeMicError((int)addRc, "addbuf");
                        return;
                    }
                    inQueue[i] = true;
                    queuedCount++;
                }

                if (session.StopRequested || _disposed) return;

                rc = NativeMethods.waveInStart(hWaveIn);
                if (rc != 0u)
                {
                    TrayLogger.Log("MIC_START_ERR rc=" + rc);
                    errMsg = ErrorHumanizer.HumanizeMicError((int)rc, "start");
                    return;
                }

                openedDevName = QueryWaveInDeviceName(hWaveIn);
                TrayLogger.Log("MIC_OPENED dev=\"" + openedDevName + "\"");
                RaiseDeviceOpened(openedDevName);

                using (MemoryStream pcm = new MemoryStream(BytesPerSecond * 6))
                {
                    BiquadState biquad = new BiquadState();
                    int nextBuf = 0;
                    int chunkCount = 0;
                    int totalSessionChunks = 0;
                    int utteranceChunks = 0;
                    int speechChunks = 0;
                    int activeSpeechChunks = 0;
                    int silentAfterSpeech = 0;
                    int consecutiveAddErrors = 0;
                    int consecutiveEmptyWaits = 0;
                    bool fatalLoopErr = false;
                    bool deadMicRaised = false;
                    double noiseSum = 0.0;
                    int noiseSamples = 0;
                    double noiseFloor = 60.0;
                    double peakRms = 0.0;
                    double peakBandRms = 0.0;
                    double speechBandRmsSum = 0.0;
                    double sessionPeakRms = 0.0;
                    double sessionPeakBandRms = 0.0;
                    double speechZcrSum = 0.0;
                    int speechZcrCount = 0;
                    double lastZcr = 0.0;
                    double smoothedLevel = 0.0;
                    bool speechEventFired = false;
                    int candidateSpeechStartByte = -1;
                    int speechStartByte = -1;
                    int speechEndByte = -1;
                    int lastTailMs = 0;
                    ulong utteranceStartTickMs = 0UL;

                    while (!session.StopRequested && !_disposed && !fatalLoopErr)
                    {
                        session.SignalEvent.WaitOne(WaitTimeoutMs);
                        if (session.StopRequested || _disposed) break;

                        int drainedThisWake = 0;
                        int scanned = 0;
                        while (scanned < NumBuffers && !session.StopRequested && !_disposed && !fatalLoopErr)
                        {
                            int idx = nextBuf;
                            if (!inQueue[idx] || hdrPtrs[idx] == IntPtr.Zero)
                            {
                                if (queuedCount <= 0)
                                {
                                    errMsg = "Очередь буферов микрофона опустела";
                                    fatalLoopErr = true;
                                    break;
                                }
                                nextBuf = (idx + 1) % NumBuffers;
                                scanned++;
                                continue;
                            }

                            uint hdrFlags = unchecked((uint)Marshal.ReadInt32(hdrPtrs[idx], WaveHdrFlagsOffset));
                            if ((hdrFlags & NativeMethods.WHDR_DONE) == 0u) break;

                            inQueue[idx] = false;
                            if (queuedCount > 0) queuedCount--;

                            int recorded = Marshal.ReadInt32(hdrPtrs[idx], WaveHdrBytesRecordedOffset);
                            if (recorded < 0) recorded = 0;
                            if (recorded > ChunkBytes) recorded = ChunkBytes;
                            recorded &= ~1;

                            if (recorded > 0)
                            {
                                // Never let MaxPcmBytes block VAD/utterance tracking
                                if (pcm.Length + recorded > MaxPcmBytes)
                                {
                                    if (_continuousMode)
                                    {
                                        if (hadSpeech)
                                        {
                                            if (speechActiveLocal)
                                            {
                                                speechActiveLocal = false;
                                                session.SpeechActive = false;
                                                RaiseSpeechEnded();
                                            }
                                            double ovfZcr = speechZcrCount > 0 ? (speechZcrSum / speechZcrCount) : lastZcr;
                                            double ovfMeanBand = activeSpeechChunks > 0 ? (speechBandRmsSum / activeSpeechChunks) : peakBandRms;
                                            EmitContinuousUtterance(
                                                pcm,
                                                chunkCount,
                                                utteranceChunks,
                                                activeSpeechChunks,
                                                peakRms,
                                                peakBandRms,
                                                ovfMeanBand,
                                                ovfZcr,
                                                noiseFloor,
                                                silentAfterSpeech * ChunkMs,
                                                speechStartByte,
                                                speechEndByte,
                                                utteranceStartTickMs);
                                            PreserveContinuousPreRoll(pcm);
                                            DictationPauseToleranceActive = false;
                                            hadSpeech = false;
                                            utteranceChunks = 0;
                                            speechChunks = 0;
                                            activeSpeechChunks = 0;
                                            silentAfterSpeech = 0;
                                            speechEventFired = false;
                                            candidateSpeechStartByte = -1;
                                            speechStartByte = -1;
                                            speechEndByte = -1;
                                            peakRms = 0.0;
                                            peakBandRms = 0.0;
                                            speechBandRmsSum = 0.0;
                                            speechZcrSum = 0.0;
                                            speechZcrCount = 0;
                                            lastTailMs = 0;
                                            utteranceStartTickMs = 0UL;
                                            chunkCount = CalibrationChunks + 1;
                                        }
                                        else
                                        {
                                            int prevLen = (int)pcm.Length;
                                            PreserveContinuousPreRoll(pcm);
                                            int dropped = prevLen - (int)pcm.Length;
                                            if (candidateSpeechStartByte >= 0)
                                            {
                                                candidateSpeechStartByte = Math.Max(0, candidateSpeechStartByte - dropped);
                                            }
                                        }
                                    }
                                    else
                                    {
                                        session.StopRequested = true;
                                    }
                                }

                                int chunkStartByte = (int)pcm.Length;
                                if (pcm.Length + recorded <= MaxPcmBytes)
                                {
                                    pcm.Write(buffers[idx], 0, recorded);
                                }
                                int chunkEndByte = (int)pcm.Length;
                                if (chunkCount < int.MaxValue) chunkCount++;
                                if (totalSessionChunks < int.MaxValue) totalSessionChunks++;

                                double rawRms;
                                double bandRms;
                                double zcr;
                                ComputeSpeechFeaturesStateful(buffers[idx], 0, recorded, ref biquad, out rawRms, out bandRms, out zcr);
                                lastZcr = zcr;
                                if (rawRms > sessionPeakRms) sessionPeakRms = rawRms;
                                if (bandRms > sessionPeakBandRms) sessionPeakBandRms = bandRms;

                                if (!deadMicRaised && totalSessionChunks == DeadMicCheckChunks && sessionPeakRms <= DeadMicPeakRmsThreshold)
                                {
                                    deadMicRaised = true;
                                    TrayLogger.Log(string.Format(
                                        CultureInfo.InvariantCulture,
                                        "MIC_DEAD_DETECTED dev=\"{0}\" chunks={1} peak_rms={2:0.0}",
                                        openedDevName,
                                        totalSessionChunks,
                                        sessionPeakRms));
                                    RaiseDeadMicDetected(openedDevName);
                                }

                                if (chunkCount <= CalibrationChunks)
                                {
                                    // Guard calibration against initial mic-open click or instant shout
                                    double sampleFloor = (chunkCount == 1 && bandRms > 800.0)
                                        ? 60.0
                                        : Math.Min(bandRms, 800.0);
                                    noiseSum += sampleFloor;
                                    noiseSamples++;
                                    noiseFloor = Math.Max(20.0, noiseSum / noiseSamples);

                                    RaiseRawPcmChunkCaptured(buffers[idx], recorded, false, _dialogActiveMode || FastBargeInMode);
                                }
                                else
                                {
                                    double activeVadMin;
                                    double activeFloorMult;
                                    int activeSpeechMinChunks;
                                    int unusedMinVoicedMs;
                                    GetActiveVadProfile(
                                        out activeVadMin,
                                        out activeFloorMult,
                                        out activeSpeechMinChunks,
                                        out unusedMinVoicedMs);

                                    bool speakerActive = _speakerActive;
                                    double threshold = Math.Max(activeVadMin, noiseFloor * activeFloorMult);
                                    if (speakerActive)
                                    {
                                        threshold *= _headphonesMode ? HeadphonesThresholdMultiplier : SpeakerThresholdMultiplier;
                                    }
                                    if (threshold > VadMaxThreshold) threshold = VadMaxThreshold;

                                    bool passZcrMin = (zcr >= VadZcrMin) || (bandRms >= (threshold * VadHighEnergyOverride));
                                    bool passZcrMax = (zcr <= VadZcrMax) || (bandRms >= (threshold * VadZcrMaxEnergyOverride));
                                    bool isVoiceSpectral = passZcrMin && passZcrMax;
                                    bool isSpeechChunk = (bandRms >= threshold) && isVoiceSpectral;
                                    bool wasHadSpeech = hadSpeech;

                                    RaiseRawPcmChunkCaptured(buffers[idx], recorded, isSpeechChunk, _dialogActiveMode || FastBargeInMode);

                                    if (isSpeechChunk)
                                    {
                                        if (speechChunks == 0 && !hadSpeech)
                                        {
                                            candidateSpeechStartByte = chunkStartByte;
                                            peakRms = rawRms;
                                            peakBandRms = bandRms;
                                            speechBandRmsSum = bandRms;
                                            activeSpeechChunks = 1;
                                            speechZcrSum = zcr;
                                            speechZcrCount = 1;
                                        }
                                        else
                                        {
                                            if (rawRms > peakRms) peakRms = rawRms;
                                            if (bandRms > peakBandRms) peakBandRms = bandRms;
                                            speechBandRmsSum += bandRms;
                                            activeSpeechChunks++;
                                            speechZcrSum += zcr;
                                            speechZcrCount++;
                                        }

                                        speechChunks++;
                                        silentAfterSpeech = 0;
                                        speechEndByte = chunkEndByte;

                                        if (speechChunks >= activeSpeechMinChunks)
                                        {
                                            if (!hadSpeech)
                                            {
                                                hadSpeech = true;
                                                utteranceChunks = speechChunks;
                                                speechStartByte = candidateSpeechStartByte >= 0
                                                    ? candidateSpeechStartByte
                                                    : chunkStartByte;
                                                ulong nowTick = NativeMethods.GetTickCount64();
                                                ulong backMs = (ulong)(speechChunks * ChunkMs);
                                                utteranceStartTickMs = (nowTick > backMs) ? (nowTick - backMs) : nowTick;
                                            }
                                            if (!speechEventFired)
                                            {
                                                speechEventFired = true;
                                                speechActiveLocal = true;
                                                session.SpeechActive = true;
                                                RaiseSpeechStarted();
                                            }
                                        }

                                        if (wasHadSpeech)
                                        {
                                            utteranceChunks++;
                                        }
                                    }
                                    else if (hadSpeech)
                                    {
                                        if (rawRms > peakRms) peakRms = rawRms;
                                        if (bandRms > peakBandRms) peakBandRms = bandRms;

                                        utteranceChunks++;
                                        silentAfterSpeech++;

                                        int speechDurationMs = (speechStartByte >= 0 && speechEndByte > speechStartByte)
                                            ? ((speechEndByte - speechStartByte) / BytesPerMs)
                                            : (utteranceChunks * ChunkMs);
                                        int voicedMs = activeSpeechChunks * ChunkMs;
                                        int requiredSilenceChunks = GetAdaptiveSilenceTailChunks(speechDurationMs, voicedMs);
                                        lastTailMs = requiredSilenceChunks * ChunkMs;

                                        if (silentAfterSpeech >= requiredSilenceChunks)
                                        {
                                            if (_continuousMode)
                                            {
                                                // C4: ALWAYS fire SpeechEnded (triggering LiveStreamingAsr.NotifySpeechEnded)
                                                // BEFORE dispatching WAV RecordingFinishedEx/RecordingFinished.
                                                if (speechActiveLocal)
                                                {
                                                    speechActiveLocal = false;
                                                    session.SpeechActive = false;
                                                    RaiseSpeechEnded();
                                                }
                                                double uttZcr = speechZcrCount > 0 ? (speechZcrSum / speechZcrCount) : lastZcr;
                                                double uttMeanBand = activeSpeechChunks > 0 ? (speechBandRmsSum / activeSpeechChunks) : peakBandRms;
                                                EmitContinuousUtterance(
                                                    pcm,
                                                    chunkCount,
                                                    utteranceChunks,
                                                    activeSpeechChunks,
                                                    peakRms,
                                                    peakBandRms,
                                                    uttMeanBand,
                                                    uttZcr,
                                                    noiseFloor,
                                                    lastTailMs,
                                                    speechStartByte,
                                                    speechEndByte,
                                                    utteranceStartTickMs);
                                                PreserveContinuousPreRoll(pcm);
                                                DictationPauseToleranceActive = false;
                                                hadSpeech = false;
                                                utteranceChunks = 0;
                                                speechChunks = 0;
                                                activeSpeechChunks = 0;
                                                silentAfterSpeech = 0;
                                                speechEventFired = false;
                                                candidateSpeechStartByte = -1;
                                                speechStartByte = -1;
                                                speechEndByte = -1;
                                                peakRms = 0.0;
                                                peakBandRms = 0.0;
                                                speechBandRmsSum = 0.0;
                                                speechZcrSum = 0.0;
                                                speechZcrCount = 0;
                                                lastTailMs = 0;
                                                utteranceStartTickMs = 0UL;
                                                chunkCount = CalibrationChunks + 1;
                                            }
                                            else
                                            {
                                                session.StopRequested = true;
                                            }
                                        }
                                    }
                                    else
                                    {
                                        // Adaptive noise-floor tracking: fast drop (0.14), responsive rise (0.06, or 0.015 in active dialog soft-VAD),
                                        // plus slow climb (0.015) on weak non-speech chunks below threshold * 1.25.
                                        if (bandRms < threshold)
                                        {
                                            double upAlpha = (_dialogActiveMode && _useSoftVadPreFilter && !FastBargeInMode)
                                                ? FloorAlphaUpSoftDialog
                                                : FloorAlphaUp;
                                            double floorAlpha = (bandRms < noiseFloor) ? FloorAlphaDown : upAlpha;
                                            noiseFloor = (noiseFloor * (1.0 - floorAlpha)) + (bandRms * floorAlpha);
                                        }
                                        else if (bandRms < (threshold * 1.25))
                                        {
                                            double floorSample = Math.Min(bandRms, (noiseFloor * 1.35) + 25.0);
                                            noiseFloor = (noiseFloor * (1.0 - FloorAlphaWeakNonSpeech)) + (floorSample * FloorAlphaWeakNonSpeech);
                                        }

                                        if (noiseFloor < 20.0) noiseFloor = 20.0;
                                        else if (noiseFloor > 1200.0) noiseFloor = 1200.0;

                                        // Require consecutive active chunks to confirm speech — rejects spaced keyboard typing
                                        if (speechChunks > 0)
                                        {
                                            speechChunks = 0;
                                            activeSpeechChunks = 0;
                                            utteranceChunks = 0;
                                            candidateSpeechStartByte = -1;
                                            peakRms = 0.0;
                                            peakBandRms = 0.0;
                                            speechBandRmsSum = 0.0;
                                            speechZcrSum = 0.0;
                                            speechZcrCount = 0;
                                        }

                                        if (_continuousMode)
                                        {
                                            if (pcm.Length >= ContinuousPreSpeechCompactAt)
                                            {
                                                PreserveContinuousPreRoll(pcm);
                                            }
                                        }
                                        else if (chunkCount >= NoSpeechTimeoutChunks)
                                        {
                                            session.StopRequested = true;
                                        }
                                    }
                                }

                                // Emit live 0..1 perceptual audio level ONLY when |delta| >= 0.025 or transitioning to 0.0
                                double rawLevel = ComputeNormalizedLevel(bandRms, noiseFloor);
                                smoothedLevel = (rawLevel > smoothedLevel)
                                    ? rawLevel
                                    : (smoothedLevel * 0.60) + (rawLevel * 0.40);
                                if (smoothedLevel < 0.01) smoothedLevel = 0.0;
                                else if (smoothedLevel > 1.0) smoothedLevel = 1.0;
                                EmitLevelIfChanged(smoothedLevel, ref lastEmittedLevel);

                                if (hadSpeech && ShouldFinalizeAtUtteranceCap(utteranceChunks, silentAfterSpeech))
                                {
                                    bool softBoundary = silentAfterSpeech >= SoftCapSilenceBoundaryChunks;
                                    lastTailMs = silentAfterSpeech * ChunkMs;
                                    TrayLogger.Log(string.Format(
                                        CultureInfo.InvariantCulture,
                                        "MIC_CAP_FINALIZE reason={0} utt_chunks={1} max_chunks={2} grace_used={3} tail_ms={4}",
                                        softBoundary ? "soft_boundary" : "hard_cap",
                                        utteranceChunks,
                                        MaxChunks,
                                        utteranceChunks - MaxChunks,
                                        lastTailMs));
                                    if (_continuousMode)
                                    {
                                        if (speechActiveLocal)
                                        {
                                            speechActiveLocal = false;
                                            session.SpeechActive = false;
                                            RaiseSpeechEnded();
                                        }
                                        double uttZcr = speechZcrCount > 0 ? (speechZcrSum / speechZcrCount) : lastZcr;
                                        double uttMeanBand = activeSpeechChunks > 0 ? (speechBandRmsSum / activeSpeechChunks) : peakBandRms;
                                        EmitContinuousUtterance(
                                            pcm,
                                            chunkCount,
                                            utteranceChunks,
                                            activeSpeechChunks,
                                            peakRms,
                                            peakBandRms,
                                            uttMeanBand,
                                            uttZcr,
                                            noiseFloor,
                                            lastTailMs,
                                            speechStartByte,
                                            speechEndByte,
                                            utteranceStartTickMs);
                                        PreserveContinuousPreRoll(pcm);
                                        DictationPauseToleranceActive = false;
                                        hadSpeech = false;
                                        utteranceChunks = 0;
                                        speechChunks = 0;
                                        activeSpeechChunks = 0;
                                        silentAfterSpeech = 0;
                                        speechEventFired = false;
                                        candidateSpeechStartByte = -1;
                                        speechStartByte = -1;
                                        speechEndByte = -1;
                                        peakRms = 0.0;
                                        peakBandRms = 0.0;
                                        speechBandRmsSum = 0.0;
                                        speechZcrSum = 0.0;
                                        speechZcrCount = 0;
                                        lastTailMs = 0;
                                        utteranceStartTickMs = 0UL;
                                        chunkCount = CalibrationChunks + 1;
                                    }
                                    else
                                    {
                                        session.StopRequested = true;
                                    }
                                }
                            }

                            nextBuf = (idx + 1) % NumBuffers;
                            drainedThisWake++;
                            scanned++;

                            if (!session.StopRequested && !_disposed && !fatalLoopErr)
                            {
                                uint clearedFlags = hdrFlags & ~NativeMethods.WHDR_DONE;
                                Marshal.WriteInt32(hdrPtrs[idx], WaveHdrFlagsOffset, unchecked((int)clearedFlags));
                                Marshal.WriteInt32(hdrPtrs[idx], WaveHdrBytesRecordedOffset, 0);
                                uint reAddRc = NativeMethods.waveInAddBuffer(hWaveIn, hdrPtrs[idx], hdrSize);
                                if (reAddRc == 0u)
                                {
                                    inQueue[idx] = true;
                                    queuedCount++;
                                    consecutiveAddErrors = 0;
                                }
                                else
                                {
                                    consecutiveAddErrors++;
                                    TrayLogger.Log(string.Format(
                                        CultureInfo.InvariantCulture,
                                        "MIC_ADDBUF_ERR rc={0} queued={1} consec={2}",
                                        reAddRc, queuedCount, consecutiveAddErrors));
                                    if (queuedCount <= 0 || consecutiveAddErrors >= MaxConsecutiveAddErrors)
                                    {
                                        errMsg = ErrorHumanizer.HumanizeMicError((int)reAddRc, "addbuf_loop");
                                        fatalLoopErr = true;
                                        break;
                                    }
                                }
                            }
                        }

                        if (drainedThisWake > 0)
                        {
                            consecutiveEmptyWaits = 0;
                        }
                        else if (!session.StopRequested && !_disposed && !fatalLoopErr)
                        {
                            consecutiveEmptyWaits++;
                            if (consecutiveEmptyWaits >= MaxConsecutiveEmptyWaits)
                            {
                                TrayLogger.Log("MIC_STALL_TIMEOUT waits=" + consecutiveEmptyWaits + " queued=" + queuedCount);
                                errMsg = ErrorHumanizer.HumanizeMicError(-1, "stall_timeout");
                                fatalLoopErr = true;
                                break;
                            }
                        }
                    }

                    if (!fatalLoopErr && string.IsNullOrEmpty(errMsg))
                    {
                        // Stop capture and drain any partially filled buffers in strict FIFO order
                        try { NativeMethods.waveInStop(hWaveIn); } catch { }
                        try { NativeMethods.waveInReset(hWaveIn); } catch { }

                        for (int k = 0; k < NumBuffers; k++)
                        {
                            int idx = (nextBuf + k) % NumBuffers;
                            if (!inQueue[idx] || hdrPtrs[idx] == IntPtr.Zero) continue;
                            inQueue[idx] = false;

                            uint hdrFlags = unchecked((uint)Marshal.ReadInt32(hdrPtrs[idx], WaveHdrFlagsOffset));
                            if ((hdrFlags & NativeMethods.WHDR_DONE) == 0u) continue;

                            int recorded = Marshal.ReadInt32(hdrPtrs[idx], WaveHdrBytesRecordedOffset);
                            if (recorded < 0) recorded = 0;
                            if (recorded > ChunkBytes) recorded = ChunkBytes;
                            recorded &= ~1;
                            if (recorded > 0 && pcm.Length + recorded <= MaxPcmBytes)
                            {
                                pcm.Write(buffers[idx], 0, recorded);
                            }
                        }

                        int rawLen = ((int)pcm.Length) & ~1;
                        bool forcedManualSend = false;
                        if (!hadSpeech && session.SendEvenIfQuiet && rawLen >= MinManualSendBytes)
                        {
                            hadSpeech = true;
                            forcedManualSend = true;
                        }

                        int trimOffset = 0;
                        int trimLength = rawLen;
                        int voicedOffset = 0;
                        int voicedLength = rawLen;
                        double logPeakRms = peakRms > 0.0 ? peakRms : sessionPeakRms;
                        double logBandRms = peakBandRms > 0.0 ? peakBandRms : sessionPeakBandRms;
                        double logMeanBandRms = activeSpeechChunks > 0 ? (speechBandRmsSum / activeSpeechChunks) : logBandRms;
                        double logZcr = speechZcrCount > 0 ? (speechZcrSum / speechZcrCount) : lastZcr;

                        if (rawLen > 0)
                        {
                            byte[] pcmBuf = pcm.GetBuffer();
                            if (hadSpeech && !forcedManualSend && speechStartByte >= 0 && speechEndByte > speechStartByte)
                            {
                                if (!session.SendEvenIfQuiet)
                                {
                                    int rawVoicedStart = Math.Max(0, Math.Min(speechStartByte, rawLen)) & ~1;
                                    int rawVoicedEnd = Math.Max(rawVoicedStart, Math.Min(speechEndByte, rawLen)) & ~1;
                                    int rawVoicedLen = rawVoicedEnd - rawVoicedStart;
                                    double peakSubRms;
                                    double meanSubRms;
                                    if (IsTransientImpulseSpike(pcmBuf, rawVoicedStart, rawVoicedLen, out peakSubRms, out meanSubRms))
                                    {
                                        hadSpeech = false;
                                        TrayLogger.Log(string.Format(
                                            CultureInfo.InvariantCulture,
                                            "MIC_SKIP reason=impulse_spike mode=single chunks={0} utt_chunks={1} peak_rms={2:0} band_rms={3:0} zcr={4:0.000} floor={5:0} tail_ms={6} voiced_ms={7} ratio={8:0.00}",
                                            chunkCount,
                                            utteranceChunks,
                                            logPeakRms,
                                            logBandRms,
                                            logZcr,
                                            noiseFloor,
                                            lastTailMs,
                                            rawVoicedLen / BytesPerMs,
                                            meanSubRms > 0.0 ? (peakSubRms / meanSubRms) : 99.0));
                                    }
                                }

                                if (hadSpeech)
                                {
                                    double trimVadMin;
                                    double trimFloorMult;
                                    int unusedMinC;
                                    int unusedMinV;
                                    GetActiveVadProfile(out trimVadMin, out trimFloorMult, out unusedMinC, out unusedMinV);
                                    ComputeTrimBounds(
                                        pcmBuf,
                                        rawLen,
                                        speechStartByte,
                                        speechEndByte,
                                        noiseFloor,
                                        trimVadMin,
                                        trimFloorMult,
                                        out trimOffset,
                                        out trimLength,
                                        out voicedOffset,
                                        out voicedLength);
                                }
                            }
                            double manualDspGain = 1.0;
                            if (hadSpeech && trimLength >= 2)
                            {
                                byte[] conditionedPcm = ConditionSpeechPcmForAsrInternal(pcmBuf, trimOffset, trimLength, out manualDspGain);
                                finalWav = BuildWav(conditionedPcm, 0, conditionedPcm.Length);
                            }
                            else
                            {
                                finalWav = BuildWav(pcmBuf, trimOffset, trimLength);
                            }

                            ulong nowFinTick = NativeMethods.GetTickCount64();
                            ulong finEndTick = (nowFinTick > (ulong)lastTailMs) ? (nowFinTick - (ulong)lastTailMs) : nowFinTick;
                            int finVoicedMs = activeSpeechChunks > 0 ? (activeSpeechChunks * ChunkMs) : (voicedLength / BytesPerMs);
                            ulong finStartTick = utteranceStartTickMs > 0UL
                                ? utteranceStartTickMs
                                : ((finEndTick > (ulong)finVoicedMs) ? (finEndTick - (ulong)finVoicedMs) : 0UL);
                            finalMeta = new RecordedUtteranceMeta();
                            finalMeta.VoicedMs = finVoicedMs;
                            finalMeta.PeakBandRms = logBandRms;
                            finalMeta.MeanBandRms = logMeanBandRms;
                            finalMeta.NoiseFloor = noiseFloor;
                            finalMeta.StartTickMs = finStartTick;
                            finalMeta.EndTickMs = finEndTick;

                            int savedPct = rawLen > 0
                                ? (int)Math.Round(100.0 * (1.0 - ((double)trimLength / (double)rawLen)))
                                : 0;
                            TrayLogger.Log(string.Format(
                                CultureInfo.InvariantCulture,
                                "MIC_DONE chunks={0} utt_chunks={1} peak_rms={2:0} band_rms={3:0} mean_band={4:0} zcr={5:0.000} floor={6:0} tail_ms={7} speech={8} raw_bytes={9} trimmed_bytes={10} saved={11}% wav_bytes={12} dsp_gain={13:0.0}x",
                                chunkCount,
                                utteranceChunks,
                                logPeakRms,
                                logBandRms,
                                logMeanBandRms,
                                logZcr,
                                noiseFloor,
                                lastTailMs,
                                hadSpeech,
                                rawLen,
                                trimLength,
                                savedPct,
                                finalWav != null ? finalWav.Length : 0,
                                manualDspGain));
                        }
                        else
                        {
                            ulong nowFinTick = NativeMethods.GetTickCount64();
                            ulong finEndTick = (nowFinTick > (ulong)lastTailMs) ? (nowFinTick - (ulong)lastTailMs) : nowFinTick;
                            int finVoicedMs = activeSpeechChunks > 0 ? (activeSpeechChunks * ChunkMs) : (voicedLength / BytesPerMs);
                            ulong finStartTick = utteranceStartTickMs > 0UL
                                ? utteranceStartTickMs
                                : ((finEndTick > (ulong)finVoicedMs) ? (finEndTick - (ulong)finVoicedMs) : 0UL);
                            finalMeta = new RecordedUtteranceMeta();
                            finalMeta.VoicedMs = finVoicedMs;
                            finalMeta.PeakBandRms = logBandRms;
                            finalMeta.MeanBandRms = logMeanBandRms;
                            finalMeta.NoiseFloor = noiseFloor;
                            finalMeta.StartTickMs = finStartTick;
                            finalMeta.EndTickMs = finEndTick;

                            TrayLogger.Log(string.Format(
                                CultureInfo.InvariantCulture,
                                "MIC_DONE chunks={0} utt_chunks={1} peak_rms={2:0} band_rms={3:0} mean_band={4:0} zcr={5:0.000} floor={6:0} tail_ms={7} speech={8} raw_bytes=0 trimmed_bytes=0 saved=0% wav_bytes=0 dsp_gain=1.0x",
                                chunkCount,
                                utteranceChunks,
                                logPeakRms,
                                logBandRms,
                                logMeanBandRms,
                                logZcr,
                                noiseFloor,
                                lastTailMs,
                                hadSpeech));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                TrayLogger.Log("MIC_LOOP_EX: " + ex.Message);
                errMsg = ErrorHumanizer.HumanizeMicError(-1, "exception");
            }
            finally
            {
                if (prevSession != null)
                {
                    prevSession.ReleaseClosedRef();
                    prevSession = null;
                }

                if (hWaveIn != IntPtr.Zero)
                {
                    try { NativeMethods.waveInStop(hWaveIn); } catch { }

                    uint resetRc = uint.MaxValue;
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        try { resetRc = NativeMethods.waveInReset(hWaveIn); }
                        catch { resetRc = uint.MaxValue; }
                        if (resetRc == 0u) break;
                        if (resetRc == WavErrStillPlaying && attempt < 2)
                        {
                            Thread.Sleep(20);
                        }
                        else
                        {
                            break;
                        }
                    }
                    if (resetRc != 0u)
                    {
                        TrayLogger.Log("MIC_TEARDOWN_WARN op=waveInReset rc=" + resetRc);
                    }

                    for (int i = 0; i < NumBuffers; i++)
                    {
                        if (hdrPrepared[i] && hdrPtrs[i] != IntPtr.Zero)
                        {
                            uint unprepRc = uint.MaxValue;
                            for (int attempt = 0; attempt < 3; attempt++)
                            {
                                try { unprepRc = NativeMethods.waveInUnprepareHeader(hWaveIn, hdrPtrs[i], hdrSize); }
                                catch { unprepRc = uint.MaxValue; }
                                if (unprepRc == 0u) break;
                                if (unprepRc == WavErrStillPlaying && attempt < 2)
                                {
                                    try { NativeMethods.waveInReset(hWaveIn); } catch { }
                                    Thread.Sleep(20);
                                }
                                else
                                {
                                    break;
                                }
                            }

                            if (unprepRc == 0u)
                            {
                                hdrPrepared[i] = false;
                                hdrSafeToFree[i] = true;
                            }
                            else
                            {
                                hdrSafeToFree[i] = false;
                                TrayLogger.Log(string.Format(
                                    CultureInfo.InvariantCulture,
                                    "MIC_TEARDOWN_LEAK_GUARD op=waveInUnprepareHeader buf={0} rc={1}",
                                    i, unprepRc));
                            }
                        }
                    }

                    uint closeRc = uint.MaxValue;
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        try { closeRc = NativeMethods.waveInClose(hWaveIn); }
                        catch { closeRc = uint.MaxValue; }
                        if (closeRc == 0u) break;
                        if (closeRc == WavErrStillPlaying && attempt < 2)
                        {
                            try { NativeMethods.waveInReset(hWaveIn); } catch { }
                            Thread.Sleep(20);
                        }
                        else
                        {
                            break;
                        }
                    }

                    if (closeRc == 0u)
                    {
                        waveClosedOk = true;
                    }
                    else
                    {
                        waveClosedOk = false;
                        TrayLogger.Log("MIC_TEARDOWN_LEAK_GUARD op=waveInClose rc=" + closeRc);
                    }
                }

                // Free native headers & pinned managed buffers ONLY for safely detached buffers.
                // On WAVERR_STILLPLAYING teardown failure, safely leak pinned memory rather than crashing with native UAF.
                for (int i = 0; i < NumBuffers; i++)
                {
                    bool canFree = hdrSafeToFree[i] && (waveClosedOk || !hdrPrepared[i]);
                    if (!canFree) continue;

                    if (hdrPtrs[i] != IntPtr.Zero)
                    {
                        try { Marshal.FreeHGlobal(hdrPtrs[i]); } catch { }
                        hdrPtrs[i] = IntPtr.Zero;
                    }
                    if (bufHandles[i].IsAllocated)
                    {
                        try { bufHandles[i].Free(); } catch { }
                    }
                }

                bool superseded = false;
                lock (_stateLock)
                {
                    if (_session == session)
                    {
                        _session = null;
                        _isActive = false;
                    }
                    else
                    {
                        superseded = true;
                    }
                    _liveWorkers.Remove(Thread.CurrentThread);
                }

                // Release SafeWaitHandle ref & dispose SignalEvent strictly after waveInClose succeeds (or never opened)
                if (waveClosedOk)
                {
                    if (eventRefAdded)
                    {
                        try { session.SignalEvent.SafeWaitHandle.DangerousRelease(); } catch { }
                        eventRefAdded = false;
                    }
                    GC.KeepAlive(session.SignalEvent);
                    try { session.SignalEvent.Dispose(); } catch { }
                }
                else
                {
                    GC.KeepAlive(session.SignalEvent);
                }

                // Notify any pending Stop->Start / RequestReconnect successor, then release this worker's ClosedEvent gate ref
                try { session.ClosedEvent.Set(); } catch { }
                session.ReleaseClosedRef();

                if (speechActiveLocal)
                {
                    speechActiveLocal = false;
                    session.SpeechActive = false;
                    RaiseSpeechEnded();
                }

                if (!_disposed && !superseded)
                {
                    DictationPauseToleranceActive = false;
                    EmitLevelIfChanged(0.0, ref lastEmittedLevel);

                    if (!string.IsNullOrEmpty(errMsg))
                    {
                        Action<string> errHandler = ErrorOccurred;
                        if (errHandler != null)
                        {
                            try { errHandler(errMsg); } catch { }
                        }
                    }
                    else
                    {
                        Action<byte[], bool, RecordedUtteranceMeta> finExHandler = RecordingFinishedEx;
                        if (finExHandler != null)
                        {
                            try { finExHandler(finalWav, hadSpeech, finalMeta); } catch { }
                        }

                        Action<byte[], bool> finHandler = RecordingFinished;
                        if (finHandler != null)
                        {
                            try { finHandler(finalWav, hadSpeech); } catch { }
                        }
                    }
                }
            }
        }

        private static void PreserveContinuousPreRoll(MemoryStream pcm)
        {
            int len = ((int)pcm.Length) & ~1;
            int keep = ContinuousPreSpeechKeepBytes & ~1;
            if (len <= keep)
            {
                pcm.SetLength(len);
                return;
            }
            byte[] bufRef = pcm.GetBuffer();
            int srcOff = (len - keep) & ~1;
            Buffer.BlockCopy(bufRef, srcOff, bufRef, 0, keep);
            pcm.SetLength(keep);
        }

        private void EmitContinuousUtterance(
            MemoryStream pcm,
            int chunkCount,
            int utteranceChunks,
            int activeSpeechChunks,
            double peakRms,
            double bandRms,
            double meanBandRms,
            double zcr,
            double noiseFloor,
            int tailMs,
            int speechStartByte,
            int speechEndByte,
            ulong utteranceStartTickMs)
        {
            double activeVadMin;
            double activeFloorMult;
            int unusedMinSpeechChunks;
            int minVoicedMs;
            GetActiveVadProfile(out activeVadMin, out activeFloorMult, out unusedMinSpeechChunks, out minVoicedMs);
            int minVoicedBytes = BytesPerMs * minVoicedMs;

            int rawLen = ((int)pcm.Length) & ~1;
            if (rawLen < minVoicedBytes)
            {
                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "MIC_SKIP reason=short_raw chunks={0} utt_chunks={1} peak_rms={2:0} band_rms={3:0} mean_band={4:0} zcr={5:0.000} floor={6:0} tail_ms={7} raw_bytes={8}",
                    chunkCount,
                    utteranceChunks,
                    peakRms,
                    bandRms,
                    meanBandRms,
                    zcr,
                    noiseFloor,
                    tailMs,
                    rawLen));
                return;
            }

            // Revived MIC_SKIP #1: actual active speech duration BEFORE ComputeTrimBounds widens boundaries.
            int actualVoicedMs = activeSpeechChunks * ChunkMs;
            if (actualVoicedMs < minVoicedMs)
            {
                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "MIC_SKIP reason=short_voiced chunks={0} utt_chunks={1} active_chunks={2} voiced_ms={3} min_ms={4} peak_rms={5:0} band_rms={6:0} mean_band={7:0} zcr={8:0.000} floor={9:0} tail_ms={10}",
                    chunkCount,
                    utteranceChunks,
                    activeSpeechChunks,
                    actualVoicedMs,
                    minVoicedMs,
                    peakRms,
                    bandRms,
                    meanBandRms,
                    zcr,
                    noiseFloor,
                    tailMs));
                return;
            }

            byte[] pcmBuf = pcm.GetBuffer();

            // Revived MIC_SKIP #2: impulse spike rejection BEFORE ComputeTrimBounds widens boundaries.
            if (speechStartByte >= 0 && speechEndByte > speechStartByte)
            {
                int rawVoicedStart = Math.Max(0, Math.Min(speechStartByte, rawLen)) & ~1;
                int rawVoicedEnd = Math.Max(rawVoicedStart, Math.Min(speechEndByte, rawLen)) & ~1;
                int rawVoicedLen = rawVoicedEnd - rawVoicedStart;
                double peakSubRms;
                double meanSubRms;
                if (IsTransientImpulseSpike(pcmBuf, rawVoicedStart, rawVoicedLen, out peakSubRms, out meanSubRms))
                {
                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "MIC_SKIP reason=impulse_spike chunks={0} utt_chunks={1} peak_rms={2:0} band_rms={3:0} mean_band={4:0} zcr={5:0.000} floor={6:0} tail_ms={7} voiced_ms={8} peak_sub={9:0} mean_sub={10:0} ratio={11:0.00}",
                        chunkCount,
                        utteranceChunks,
                        peakRms,
                        bandRms,
                        meanBandRms,
                        zcr,
                        noiseFloor,
                        tailMs,
                        actualVoicedMs,
                        peakSubRms,
                        meanSubRms,
                        meanSubRms > 0.0 ? (peakSubRms / meanSubRms) : 99.0));
                    return;
                }
            }

            // Revived MIC_SKIP #3: mean/peak energy gate when hard DSP fallback is active (no Silero VAD).
            if (!FastBargeInMode && !_useSoftVadPreFilter)
            {
                double minMean = Math.Max(HardFallbackMinMeanBandRms, noiseFloor * HardFallbackMeanFloorMultiplier);
                double minPeak = Math.Max(HardFallbackMinPeakBandRms, noiseFloor * HardFallbackPeakFloorMultiplier);
                if (meanBandRms < minMean || bandRms < minPeak)
                {
                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "MIC_SKIP reason=low_energy chunks={0} utt_chunks={1} voiced_ms={2} peak_rms={3:0} band_rms={4:0} mean_band={5:0} min_mean={6:0} min_peak={7:0} floor={8:0}",
                        chunkCount,
                        utteranceChunks,
                        actualVoicedMs,
                        peakRms,
                        bandRms,
                        meanBandRms,
                        minMean,
                        minPeak,
                        noiseFloor));
                    return;
                }
            }

            int trimOffset = 0;
            int trimLength = rawLen;
            int voicedOffset = 0;
            int voicedLength = 0;
            if (speechStartByte >= 0 && speechEndByte > speechStartByte)
            {
                ComputeTrimBounds(
                    pcmBuf,
                    rawLen,
                    speechStartByte,
                    speechEndByte,
                    noiseFloor,
                    activeVadMin,
                    activeFloorMult,
                    out trimOffset,
                    out trimLength,
                    out voicedOffset,
                    out voicedLength);
            }

            if (trimLength < MinTrimmedBytes)
            {
                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "MIC_SKIP reason=short_trimmed chunks={0} utt_chunks={1} voiced_ms={2} trimmed_bytes={3}",
                    chunkCount,
                    utteranceChunks,
                    actualVoicedMs,
                    trimLength));
                return;
            }

            double dspGain;
            byte[] conditionedPcm = ConditionSpeechPcmForAsrInternal(pcmBuf, trimOffset, trimLength, out dspGain);
            byte[] wav = BuildWav(conditionedPcm, 0, conditionedPcm.Length);
            int savedPct = rawLen > 0
                ? (int)Math.Round(100.0 * (1.0 - ((double)trimLength / (double)rawLen)))
                : 0;

            ulong nowTick = NativeMethods.GetTickCount64();
            ulong endTick = (nowTick > (ulong)tailMs) ? (nowTick - (ulong)tailMs) : nowTick;
            ulong startTick = utteranceStartTickMs > 0UL
                ? utteranceStartTickMs
                : ((endTick > (ulong)actualVoicedMs) ? (endTick - (ulong)actualVoicedMs) : 0UL);

            RecordedUtteranceMeta meta = new RecordedUtteranceMeta();
            meta.VoicedMs = actualVoicedMs;
            meta.PeakBandRms = bandRms;
            meta.MeanBandRms = meanBandRms;
            meta.NoiseFloor = noiseFloor;
            meta.StartTickMs = startTick;
            meta.EndTickMs = endTick;

            TrayLogger.Log(string.Format(
                CultureInfo.InvariantCulture,
                "MIC_UTTERANCE chunks={0} utt_chunks={1} peak_rms={2:0} band_rms={3:0} mean_band={4:0} zcr={5:0.000} floor={6:0} tail_ms={7} voiced_ms={8} raw_bytes={9} trimmed_bytes={10} saved={11}% wav_bytes={12} dialog={13} dsp_gain={14:0.0}x",
                chunkCount,
                utteranceChunks,
                peakRms,
                bandRms,
                meanBandRms,
                zcr,
                noiseFloor,
                tailMs,
                actualVoicedMs,
                rawLen,
                trimLength,
                savedPct,
                wav != null ? wav.Length : 0,
                _dialogActiveMode,
                dspGain));

            Action<byte[], bool, RecordedUtteranceMeta> exHandler = RecordingFinishedEx;
            Action<byte[], bool> legacyHandler = RecordingFinished;
            if ((exHandler != null || legacyHandler != null) && wav != null && !_disposed)
            {
                ThreadPool.QueueUserWorkItem(delegate
                {
                    if (exHandler != null)
                    {
                        try { exHandler(wav, true, meta); } catch { }
                    }
                    if (legacyHandler != null)
                    {
                        try { legacyHandler(wav, true); } catch { }
                    }
                });
            }
        }

        private void RaiseDeviceOpened(string deviceName)
        {
            Action<string> handler = DeviceOpened;
            if (handler != null)
            {
                try { handler(deviceName); } catch { }
            }
        }

        private void RaiseSpeechStarted()
        {
            Action handler = SpeechStarted;
            if (handler != null)
            {
                try { handler(); } catch { }
            }
        }

        private void RaiseSpeechEnded()
        {
            if (_disposed) return;
            Action handler = SpeechEnded;
            if (handler != null)
            {
                try { handler(); } catch { }
            }
        }

        private void RaiseDeadMicDetected(string message)
        {
            Action<string> handler = DeadMicDetected;
            if (handler != null)
            {
                try { handler(message); } catch { }
            }
        }

        private void EmitLevelIfChanged(double level01, ref double lastEmittedLevel)
        {
            if (level01 < 0.0) level01 = 0.0;
            else if (level01 > 1.0) level01 = 1.0;

            bool transitioningToZero = (level01 == 0.0 && lastEmittedLevel > 0.0);
            if (!transitioningToZero && Math.Abs(level01 - lastEmittedLevel) < LevelChangeDeadband)
            {
                return;
            }

            lastEmittedLevel = level01;
            RaiseLevelChanged(level01);
        }

        private void RaiseLevelChanged(double level01)
        {
            Action<double> handler = LevelChanged;
            if (handler != null)
            {
                try { handler(level01); } catch { }
            }
        }

        private void RaiseRawPcmChunkCaptured(byte[] buffer, int lengthBytes, bool isSpeechChunk, bool isDialogOrTaskActive)
        {
            if (_disposed || buffer == null || lengthBytes <= 0) return;
            Action<byte[], int, bool, bool> handler = RawPcmChunkCaptured;
            if (handler == null) return;

            int copyLen = Math.Min(lengthBytes, buffer.Length);
            if (copyLen <= 0) return;

            byte[] copy = new byte[copyLen];
            Buffer.BlockCopy(buffer, 0, copy, 0, copyLen);
            try { handler(copy, copyLen, isSpeechChunk, isDialogOrTaskActive); } catch { }
        }

        private static void ComputeTrimBounds(
            byte[] pcm,
            int rawLen,
            int speechStartByte,
            int speechEndByte,
            double noiseFloor,
            double baseVadMinThreshold,
            double baseVadFloorMultiplier,
            out int trimOffset,
            out int trimLength,
            out int voicedOffset,
            out int voicedLength)
        {
            trimOffset = 0;
            trimLength = rawLen;
            voicedOffset = 0;
            voicedLength = 0;

            if (rawLen <= 0) return;

            // Always compute trim threshold from unboosted base noiseFloor (never contaminated by speaker multiplier)
            double baseVadThreshold = Math.Max(baseVadMinThreshold, noiseFloor * baseVadFloorMultiplier);
            if (baseVadThreshold > VadMaxThreshold) baseVadThreshold = VadMaxThreshold;
            double trimThreshold = Math.Max(65.0, Math.Min(baseVadThreshold * 0.70, 1400.0));

            int startPos = speechStartByte;
            if (startPos < 0) startPos = 0;
            if (startPos > rawLen) startPos = rawLen;
            startPos &= ~1;

            int backLimit = startPos - TrimBackLookBytes;
            if (backLimit < 0) backLimit = 0;
            int pos = startPos - TrimScanFrameBytes;
            int silentGapFrames = 0;
            while (pos >= backLimit)
            {
                if (ComputeBandRms(pcm, pos, TrimScanFrameBytes) >= trimThreshold)
                {
                    startPos = pos;
                    silentGapFrames = 0;
                }
                else
                {
                    silentGapFrames++;
                    if (silentGapFrames > MaxClosureGapFrames)
                    {
                        break;
                    }
                }
                pos -= TrimScanFrameBytes;
            }

            int endPos = speechEndByte;
            if (endPos < startPos) endPos = startPos;
            if (endPos > rawLen) endPos = rawLen;
            endPos &= ~1;

            int fwdLimit = endPos + TrimFwdLookBytes;
            if (fwdLimit > rawLen) fwdLimit = rawLen;
            pos = endPos;
            silentGapFrames = 0;
            while (pos + TrimScanFrameBytes <= fwdLimit)
            {
                if (ComputeBandRms(pcm, pos, TrimScanFrameBytes) >= trimThreshold)
                {
                    endPos = pos + TrimScanFrameBytes;
                    silentGapFrames = 0;
                }
                else
                {
                    silentGapFrames++;
                    if (silentGapFrames > MaxClosureGapFrames)
                    {
                        break;
                    }
                }
                pos += TrimScanFrameBytes;
            }

            voicedOffset = startPos;
            voicedLength = endPos - startPos;

            if (rawLen <= (TrimPadPreBytes + TrimPadPostBytes)) return;

            int paddedStart = startPos - TrimPadPreBytes;
            if (paddedStart < 0) paddedStart = 0;
            paddedStart &= ~1;

            int paddedEnd = endPos + TrimPadPostBytes;
            if (paddedEnd > rawLen) paddedEnd = rawLen;
            paddedEnd &= ~1;

            int candidateLen = paddedEnd - paddedStart;
            if (candidateLen >= MinTrimmedBytes && candidateLen < rawLen)
            {
                trimOffset = paddedStart;
                trimLength = candidateLen;
            }
        }

        private static bool IsTransientImpulseSpike(
            byte[] pcm,
            int offset,
            int length,
            out double peakSubRms,
            out double meanSubRms)
        {
            peakSubRms = 0.0;
            meanSubRms = 0.0;

            if (length <= 0 || length >= ImpulseShortClipMaxBytes)
            {
                return false;
            }

            int end = offset + (length & ~1);
            if (offset < 0 || end > pcm.Length)
            {
                return false;
            }

            // Max sub-frames in < 450ms clip is 45 (+ 1 possible remainder)
            double[] frameRms = new double[64];
            double sumRms = 0.0;
            int frames = 0;
            int pos = offset;
            while (pos + ImpulseSubFrameBytes <= end && frames < frameRms.Length)
            {
                double subRms = ComputeBandRms(pcm, pos, ImpulseSubFrameBytes);
                frameRms[frames] = subRms;
                if (subRms > peakSubRms) peakSubRms = subRms;
                sumRms += subRms;
                frames++;
                pos += ImpulseSubFrameBytes;
            }

            int rem = end - pos;
            if (rem >= (ImpulseSubFrameBytes / 2) && frames < frameRms.Length)
            {
                double subRms = ComputeBandRms(pcm, pos, rem);
                frameRms[frames] = subRms;
                if (subRms > peakSubRms) peakSubRms = subRms;
                sumRms += subRms;
                frames++;
            }

            if (frames <= 0)
            {
                return false;
            }

            meanSubRms = sumRms / frames;
            if (meanSubRms <= 1.0)
            {
                return true;
            }

            if ((peakSubRms / meanSubRms) <= ImpulsePeakToMeanMax)
            {
                return false;
            }

            double widthThreshold = peakSubRms * ImpulsePeakWidthFraction;
            int activePeakFrames = 0;
            for (int i = 0; i < frames; i++)
            {
                if (frameRms[i] > widthThreshold)
                {
                    activePeakFrames++;
                }
            }

            return activePeakFrames <= ImpulseMaxPeakFrames;
        }

        internal static void ComputeSpeechFeatures(
            byte[] pcm,
            int offset,
            int len,
            out double rawRms,
            out double bandRms,
            out double zcr)
        {
            BiquadState state = new BiquadState();
            if (pcm != null && offset >= 2)
            {
                int warmupSamples = Math.Min(FilterWarmupSamples, offset / 2);
                int warmupStart = offset - (warmupSamples * 2);
                if (warmupStart >= 0 && offset <= pcm.Length)
                {
                    WarmupBiquad(pcm, warmupStart, warmupSamples, ref state);
                }
            }
            ComputeSpeechFeaturesStateful(pcm, offset, len, ref state, out rawRms, out bandRms, out zcr);
        }

        private static void WarmupBiquad(byte[] pcm, int startByte, int sampleCount, ref BiquadState state)
        {
            double hpZ1 = state.HpZ1;
            double hpZ2 = state.HpZ2;
            double lpZ1 = state.LpZ1;
            double lpZ2 = state.LpZ2;
            int lastSign = state.LastSign;

            int end = startByte + (sampleCount * 2);
            for (int i = startByte; i < end; i += 2)
            {
                double x = (double)(short)(pcm[i] | (pcm[i + 1] << 8));
                double hp = (HpfB0 * x) + hpZ1;
                hpZ1 = (HpfB1 * x) - (HpfA1 * hp) + hpZ2;
                hpZ2 = (HpfB2 * x) - (HpfA2 * hp);

                double lp = (LpfB0 * hp) + lpZ1;
                lpZ1 = (LpfB1 * hp) - (LpfA1 * lp) + lpZ2;
                lpZ2 = (LpfB2 * hp) - (LpfA2 * lp);

                if (lp > VadZcrHysteresis) lastSign = 1;
                else if (lp < -VadZcrHysteresis) lastSign = -1;
            }

            state.HpZ1 = hpZ1;
            state.HpZ2 = hpZ2;
            state.LpZ1 = lpZ1;
            state.LpZ2 = lpZ2;
            state.LastSign = lastSign;
        }

        private static void ComputeSpeechFeaturesStateful(
            byte[] pcm,
            int offset,
            int len,
            ref BiquadState state,
            out double rawRms,
            out double bandRms,
            out double zcr)
        {
            rawRms = 0.0;
            bandRms = 0.0;
            zcr = 0.0;

            int count = len / 2;
            if (pcm == null || count <= 0 || offset < 0 || offset + (count * 2) > pcm.Length)
            {
                return;
            }

            double hpZ1 = state.HpZ1;
            double hpZ2 = state.HpZ2;
            double lpZ1 = state.LpZ1;
            double lpZ2 = state.LpZ2;
            int lastSign = state.LastSign;

            double rawSumSq = 0.0;
            double bandSumSq = 0.0;
            int crossings = 0;

            int end = offset + (count * 2);
            for (int i = offset; i < end; i += 2)
            {
                double x = (double)(short)(pcm[i] | (pcm[i + 1] << 8));
                rawSumSq += x * x;

                double hp = (HpfB0 * x) + hpZ1;
                hpZ1 = (HpfB1 * x) - (HpfA1 * hp) + hpZ2;
                hpZ2 = (HpfB2 * x) - (HpfA2 * hp);

                double lp = (LpfB0 * hp) + lpZ1;
                lpZ1 = (LpfB1 * hp) - (LpfA1 * lp) + lpZ2;
                lpZ2 = (LpfB2 * hp) - (LpfA2 * lp);

                bandSumSq += lp * lp;

                if (lp > VadZcrHysteresis)
                {
                    if (lastSign < 0) crossings++;
                    lastSign = 1;
                }
                else if (lp < -VadZcrHysteresis)
                {
                    if (lastSign > 0) crossings++;
                    lastSign = -1;
                }
            }

            state.HpZ1 = hpZ1;
            state.HpZ2 = hpZ2;
            state.LpZ1 = lpZ1;
            state.LpZ2 = lpZ2;
            state.LastSign = lastSign;

            rawRms = Math.Sqrt(rawSumSq / count);
            bandRms = Math.Sqrt(bandSumSq / count);
            if (count > 1)
            {
                zcr = (double)crossings / (double)(count - 1);
            }
        }

        private static double ComputeBandRms(byte[] pcm, int offset, int len)
        {
            int count = len / 2;
            if (pcm == null || count <= 0 || offset < 0 || offset + (count * 2) > pcm.Length)
            {
                return 0.0;
            }

            double hpZ1 = 0.0;
            double hpZ2 = 0.0;
            double lpZ1 = 0.0;
            double lpZ2 = 0.0;

            int warmupSamples = Math.Min(FilterWarmupSamples, offset / 2);
            int warmupStart = offset - (warmupSamples * 2);
            for (int i = warmupStart; i < offset; i += 2)
            {
                double wx = (double)(short)(pcm[i] | (pcm[i + 1] << 8));
                double whp = (HpfB0 * wx) + hpZ1;
                hpZ1 = (HpfB1 * wx) - (HpfA1 * whp) + hpZ2;
                hpZ2 = (HpfB2 * wx) - (HpfA2 * whp);

                double wlp = (LpfB0 * whp) + lpZ1;
                lpZ1 = (LpfB1 * whp) - (LpfA1 * wlp) + lpZ2;
                lpZ2 = (LpfB2 * whp) - (LpfA2 * wlp);
            }

            double bandSumSq = 0.0;
            int end = offset + (count * 2);
            for (int i = offset; i < end; i += 2)
            {
                double x = (double)(short)(pcm[i] | (pcm[i + 1] << 8));
                double hp = (HpfB0 * x) + hpZ1;
                hpZ1 = (HpfB1 * x) - (HpfA1 * hp) + hpZ2;
                hpZ2 = (HpfB2 * x) - (HpfA2 * hp);

                double lp = (LpfB0 * hp) + lpZ1;
                lpZ1 = (LpfB1 * hp) - (LpfA1 * lp) + lpZ2;
                lpZ2 = (LpfB2 * hp) - (LpfA2 * lp);

                bandSumSq += lp * lp;
            }

            return Math.Sqrt(bandSumSq / count);
        }

        private static double ComputeNormalizedLevel(double bandRms, double noiseFloor)
        {
            double gate = Math.Max(45.0, noiseFloor * 1.25);
            double excess = bandRms - gate;
            if (excess <= 0.0) return 0.0;

            // Perceptual log curve: whisper ~0.14, normal speech ~0.55, loud ~0.95..1.0
            double level = Math.Log10(1.0 + (excess / 300.0)) / 1.2587;
            if (level < 0.0) return 0.0;
            if (level > 1.0) return 1.0;
            return level;
        }

        // Near-field lavalier ASR conditioning pipeline (16kHz 16-bit mono PCM -> conditioned PCM):
        // 1) DC offset removal + zero-phase 2nd-order Butterworth 80 Hz HPF (kills rumble/HVAC/pops)
        // 2) 20ms-frame noise-floor (p20) & speech-RMS (p75..p95 active) + gentle lookahead/hangover soft gate
        // 3) Capped AGC toward ~4500 RMS (-17.2 dBFS, max 10x, skipped on pure silence < 40 RMS)
        // 4) Smooth C2 soft-knee tanh peak limiter ceiling at 29500 (~-0.9 dBFS, zero hard clipping)
        public static byte[] ConditionSpeechPcmForAsr(byte[] pcmBytes)
        {
            if (pcmBytes == null || pcmBytes.Length < 2)
            {
                return new byte[0];
            }
            double unusedGain;
            return ConditionSpeechPcmForAsrInternal(pcmBytes, 0, pcmBytes.Length, out unusedGain);
        }

        private static byte[] ConditionSpeechPcmForAsrInternal(
            byte[] pcmBytes,
            int offset,
            int length,
            out double appliedGain)
        {
            appliedGain = 1.0;
            if (pcmBytes == null || length < 2 || offset < 0 || offset >= pcmBytes.Length)
            {
                return new byte[0];
            }

            int avail = Math.Min(length, pcmBytes.Length - offset);
            int sampleCount = avail / 2;
            if (sampleCount <= 0)
            {
                return new byte[0];
            }

            double[] samples = new double[sampleCount];
            double dcSum = 0.0;
            for (int i = 0; i < sampleCount; i++)
            {
                int bi = offset + (i * 2);
                double s = (double)(short)(pcmBytes[bi] | (pcmBytes[bi + 1] << 8));
                samples[i] = s;
                dcSum += s;
            }

            // Stage 1a: Exact DC offset removal
            double dcMean = dcSum / (double)sampleCount;
            for (int i = 0; i < sampleCount; i++)
            {
                samples[i] -= dcMean;
            }

            // Stage 1b: Zero-phase (forward + backward) 2nd-order Butterworth 80 Hz HPF with symmetric edge warmup
            if (sampleCount >= 4)
            {
                int pad = Math.Min(AsrHpfEdgePadSamples, sampleCount - 1);
                double z1 = 0.0;
                double z2 = 0.0;
                for (int k = pad; k >= 1; k--)
                {
                    double wx = samples[k];
                    double wy = (AsrHpfB0 * wx) + z1;
                    z1 = (AsrHpfB1 * wx) - (AsrHpfA1 * wy) + z2;
                    z2 = (AsrHpfB2 * wx) - (AsrHpfA2 * wy);
                }
                for (int i = 0; i < sampleCount; i++)
                {
                    double x = samples[i];
                    double y = (AsrHpfB0 * x) + z1;
                    z1 = (AsrHpfB1 * x) - (AsrHpfA1 * y) + z2;
                    z2 = (AsrHpfB2 * x) - (AsrHpfA2 * y);
                    samples[i] = y;
                }

                z1 = 0.0;
                z2 = 0.0;
                for (int k = pad; k >= 1; k--)
                {
                    double wx = samples[sampleCount - 1 - k];
                    double wy = (AsrHpfB0 * wx) + z1;
                    z1 = (AsrHpfB1 * wx) - (AsrHpfA1 * wy) + z2;
                    z2 = (AsrHpfB2 * wx) - (AsrHpfA2 * wy);
                }
                for (int i = sampleCount - 1; i >= 0; i--)
                {
                    double x = samples[i];
                    double y = (AsrHpfB0 * x) + z1;
                    z1 = (AsrHpfB1 * x) - (AsrHpfA1 * y) + z2;
                    z2 = (AsrHpfB2 * x) - (AsrHpfA2 * y);
                    samples[i] = y;
                }
            }

            // Stage 2: 20ms frame RMS statistics (p20 noise floor + p75..p95 active speech RMS)
            int frameCount = (sampleCount + AsrFrameSamples - 1) / AsrFrameSamples;
            double[] frameRms = new double[frameCount];
            int statCount = 0;
            for (int f = 0; f < frameCount; f++)
            {
                int start = f * AsrFrameSamples;
                int end = Math.Min(sampleCount, start + AsrFrameSamples);
                int n = end - start;
                double sumSq = 0.0;
                for (int i = start; i < end; i++)
                {
                    double v = samples[i];
                    sumSq += v * v;
                }
                double rms = (n > 0) ? Math.Sqrt(sumSq / (double)n) : 0.0;
                frameRms[f] = rms;
                if (n >= (AsrFrameSamples / 2) || frameCount == 1)
                {
                    statCount++;
                }
            }

            if (statCount <= 0) statCount = frameCount;
            double[] sorted = new double[statCount];
            int si = 0;
            for (int f = 0; f < frameCount && si < statCount; f++)
            {
                int start = f * AsrFrameSamples;
                int n = Math.Min(sampleCount, start + AsrFrameSamples) - start;
                if (n >= (AsrFrameSamples / 2) || frameCount == 1)
                {
                    sorted[si++] = frameRms[f];
                }
            }
            if (si > 1)
            {
                Array.Sort(sorted, 0, si);
            }

            int p20Idx = (si > 1) ? (int)Math.Floor((si - 1) * 0.20) : 0;
            double noiseFloorRms = (si > 0) ? sorted[p20Idx] : 0.0;
            int p95Idx = (si > 1) ? (int)Math.Floor((si - 1) * 0.95) : 0;
            double p95Rms = (si > 0) ? sorted[p95Idx] : 0.0;

            double activeGate = Math.Max(AsrSilenceSkipRms, noiseFloorRms * 1.8);
            int activeStart = si;
            for (int i = 0; i < si; i++)
            {
                if (sorted[i] >= activeGate)
                {
                    activeStart = i;
                    break;
                }
            }

            int activeCount = si - activeStart;
            int minActiveFrames = Math.Max(4, (int)Math.Ceiling(si * 0.12));
            bool hasDistinctSpeechBand = (activeCount >= minActiveFrames);
            double speechRms;
            if (hasDistinctSpeechBand)
            {
                speechRms = ComputePercentileRangeMean(sorted, activeStart, activeCount, 0.75, 0.95);
            }
            else
            {
                // Either pure silence or continuous speech (no silence pad; transient spikes excluded by p75..p95)
                speechRms = ComputePercentileRangeMean(sorted, 0, si, 0.75, 0.95);
            }

            // Gentle soft noise gate with 20ms pre-lookahead & 40ms hangover (never chops consonants)
            double[] gateTargets = null;
            bool enableSoftGate = hasDistinctSpeechBand &&
                                  (speechRms >= AsrSilenceSkipRms) &&
                                  (noiseFloorRms > 0.0) &&
                                  (noiseFloorRms <= AsrNoiseGateMaxFloorRms) &&
                                  (speechRms >= (noiseFloorRms * AsrNoiseGateMinSnrRatio));
            if (enableSoftGate)
            {
                double gateClose = noiseFloorRms * 1.10;
                double gateOpen = Math.Min(noiseFloorRms * 1.85, speechRms * 0.42);
                if (gateOpen <= (gateClose * 1.15))
                {
                    gateClose = gateOpen / 1.25;
                }
                double gateSpan = Math.Max(1.0, gateOpen - gateClose);

                double[] rawTargets = new double[frameCount];
                for (int f = 0; f < frameCount; f++)
                {
                    double r = frameRms[f];
                    if (r >= gateOpen)
                    {
                        rawTargets[f] = 1.0;
                    }
                    else if (r <= gateClose)
                    {
                        rawTargets[f] = AsrNoiseGateFloorGain;
                    }
                    else
                    {
                        double t = (r - gateClose) / gateSpan;
                        double smooth = 0.5 - (0.5 * Math.Cos(Math.PI * t));
                        rawTargets[f] = AsrNoiseGateFloorGain + ((1.0 - AsrNoiseGateFloorGain) * smooth);
                    }
                }

                gateTargets = new double[frameCount];
                for (int f = 0; f < frameCount; f++)
                {
                    double g = rawTargets[f];
                    if (f + 1 < frameCount && rawTargets[f + 1] > g) g = rawTargets[f + 1];
                    if (f - 1 >= 0 && rawTargets[f - 1] > g) g = rawTargets[f - 1];
                    if (f - 2 >= 0 && rawTargets[f - 2] > g) g = rawTargets[f - 2];
                    gateTargets[f] = g;
                }
            }

            // Stage 3: Capped speech AGC (skip boost on pure silence < 40 RMS or unmodulated stationary room/fan noise)
            bool isStationaryNoise = !hasDistinctSpeechBand &&
                                     (noiseFloorRms > 0.0) &&
                                     (speechRms < AsrTargetSpeechRms) &&
                                     (speechRms < (noiseFloorRms * AsrStationaryMaxSpeechToFloorRatio)) &&
                                     (p95Rms < (noiseFloorRms * AsrStationaryMaxP95ToFloorRatio));
            double agcGain = 1.0;
            if (!isStationaryNoise && speechRms >= AsrSilenceSkipRms)
            {
                agcGain = AsrTargetSpeechRms / speechRms;
                if (agcGain > AsrAgcMaxGain) agcGain = AsrAgcMaxGain;
                else if (agcGain < AsrAgcMinGain) agcGain = AsrAgcMinGain;
            }
            appliedGain = agcGain;

            // Stage 4: Smooth envelope gate + AGC + smooth C2 tanh soft-knee peak limiter (ceiling 29500)
            byte[] output = new byte[sampleCount * 2];
            double envGain = (gateTargets != null && gateTargets.Length > 0) ? gateTargets[0] : 1.0;
            double limiterHeadroom = AsrLimiterCeiling - AsrLimiterKneeStart;

            for (int i = 0; i < sampleCount; i++)
            {
                if (gateTargets != null)
                {
                    int fi = i / AsrFrameSamples;
                    double target = gateTargets[fi];
                    double alpha = (target > envGain) ? AsrGateAttackAlpha : AsrGateReleaseAlpha;
                    envGain += (target - envGain) * alpha;
                }

                double val = samples[i] * envGain * agcGain;
                double absVal = Math.Abs(val);
                if (absVal > AsrLimiterKneeStart)
                {
                    double excess = (absVal - AsrLimiterKneeStart) / limiterHeadroom;
                    double limited = AsrLimiterKneeStart + (limiterHeadroom * Math.Tanh(excess));
                    val = (val >= 0.0) ? limited : -limited;
                }

                int rounded = (int)Math.Round(val);
                if (rounded > 29500) rounded = 29500;
                else if (rounded < -29500) rounded = -29500;

                short s16 = (short)rounded;
                int bi = i * 2;
                output[bi] = (byte)(s16 & 0xFF);
                output[bi + 1] = (byte)((s16 >> 8) & 0xFF);
            }

            return output;
        }

        private static double ComputePercentileRangeMean(
            double[] sorted,
            int start,
            int count,
            double pLow,
            double pHigh)
        {
            if (sorted == null || count <= 0) return 0.0;
            if (count == 1) return sorted[start];

            int lo = start + (int)Math.Floor((count - 1) * pLow);
            int hi = start + (int)Math.Floor((count - 1) * pHigh);
            if (lo < start) lo = start;
            if (hi < lo) hi = lo;
            if (hi >= start + count) hi = start + count - 1;

            double sum = 0.0;
            int n = 0;
            for (int i = lo; i <= hi; i++)
            {
                sum += sorted[i];
                n++;
            }
            return n > 0 ? (sum / (double)n) : 0.0;
        }

        private static byte[] BuildWav(byte[] pcm, int offset, int count)
        {
            using (MemoryStream ms = new MemoryStream(44 + count))
            using (BinaryWriter bw = new BinaryWriter(ms))
            {
                bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                bw.Write((uint)(36 + count));
                bw.Write(Encoding.ASCII.GetBytes("WAVE"));
                bw.Write(Encoding.ASCII.GetBytes("fmt "));
                bw.Write((uint)16);
                bw.Write((ushort)1);
                bw.Write((ushort)1);
                bw.Write((uint)SampleRate);
                bw.Write((uint)BytesPerSecond);
                bw.Write((ushort)BytesPerSample);
                bw.Write((ushort)16);
                bw.Write(Encoding.ASCII.GetBytes("data"));
                bw.Write((uint)count);
                bw.Write(pcm, offset, count);
                return ms.ToArray();
            }
        }

        public void Dispose()
        {
            Thread[] workersToJoin;
            lock (_stateLock)
            {
                if (_disposed) return;
                _disposed = true;
                RecordingSession s = _session;
                if (s != null)
                {
                    s.SendEvenIfQuiet = false;
                    s.StopRequested = true;
                    s.SignalSafe();
                }
                workersToJoin = _liveWorkers.ToArray();
            }

            if (workersToJoin.Length > 0)
            {
                Stopwatch sw = Stopwatch.StartNew();
                for (int i = 0; i < workersToJoin.Length; i++)
                {
                    Thread t = workersToJoin[i];
                    if (t == null || !t.IsAlive || t == Thread.CurrentThread) continue;
                    int remaining = 2000 - (int)sw.ElapsedMilliseconds;
                    int timeout = remaining > 300 ? Math.Min(1200, remaining) : 300;
                    try { t.Join(timeout); } catch { }
                }
            }
        }
    }
}
