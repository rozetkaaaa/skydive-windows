using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

namespace DeskDiveTray
{
    internal sealed class DarkTrayMenuColorTable : WinForms.ProfessionalColorTable
    {
        private static readonly System.Drawing.Color Bg = System.Drawing.Color.FromArgb(21, 23, 27);
        private static readonly System.Drawing.Color Hover = System.Drawing.Color.FromArgb(42, 46, 53);
        private static readonly System.Drawing.Color BorderClr = System.Drawing.Color.FromArgb(48, 52, 60);
        private static readonly System.Drawing.Color CheckBg = System.Drawing.Color.FromArgb(26, 46, 40);

        public override System.Drawing.Color MenuItemSelected { get { return Hover; } }
        public override System.Drawing.Color MenuItemSelectedGradientBegin { get { return Hover; } }
        public override System.Drawing.Color MenuItemSelectedGradientEnd { get { return Hover; } }
        public override System.Drawing.Color MenuItemBorder { get { return Hover; } }
        public override System.Drawing.Color MenuBorder { get { return BorderClr; } }
        public override System.Drawing.Color ToolStripDropDownBackground { get { return Bg; } }
        public override System.Drawing.Color ImageMarginGradientBegin { get { return Bg; } }
        public override System.Drawing.Color ImageMarginGradientMiddle { get { return Bg; } }
        public override System.Drawing.Color ImageMarginGradientEnd { get { return Bg; } }
        public override System.Drawing.Color SeparatorDark { get { return BorderClr; } }
        public override System.Drawing.Color SeparatorLight { get { return Bg; } }
        public override System.Drawing.Color CheckBackground { get { return CheckBg; } }
        public override System.Drawing.Color CheckSelectedBackground { get { return CheckBg; } }
        public override System.Drawing.Color CheckPressedBackground { get { return CheckBg; } }
    }

    internal sealed class DarkTrayMenuRenderer : WinForms.ToolStripProfessionalRenderer
    {
        private static readonly System.Drawing.Color CheckAccent = System.Drawing.Color.FromArgb(45, 212, 154);
        private static readonly System.Drawing.Color CheckBoxBg = System.Drawing.Color.FromArgb(24, 46, 39);
        private static readonly System.Drawing.Color HoverBg = System.Drawing.Color.FromArgb(42, 46, 53);
        private static readonly System.Drawing.Color ArrowInk = System.Drawing.Color.FromArgb(178, 184, 196);
        private static readonly System.Drawing.Color EnabledInk = System.Drawing.Color.FromArgb(237, 238, 241);
        private static readonly System.Drawing.Color DisabledInk = System.Drawing.Color.FromArgb(178, 184, 196); // #B2B8C4 (9.01:1 WCAG AAA on #15171B)

        public DarkTrayMenuRenderer()
            : base(new DarkTrayMenuColorTable())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderMenuItemBackground(WinForms.ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Enabled) return;
            if (e.Item.Selected)
            {
                var rc = new System.Drawing.Rectangle(3, 1, e.Item.Width - 6, e.Item.Height - 2);
                using (var brush = new System.Drawing.SolidBrush(HoverBg))
                {
                    e.Graphics.FillRectangle(brush, rc);
                }
            }
        }

        protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? EnabledInk : DisabledInk;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(WinForms.ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = ArrowInk;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(WinForms.ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rc = e.ImageRectangle;

            float dpiScale = g.DpiX > 0f ? (g.DpiX / 96.0f) : 1.0f;
            if (dpiScale < 1.0f) dpiScale = 1.0f;

            int pad = Math.Max(1, (int)Math.Round(1.0f * dpiScale));
            int side = Math.Max(10, Math.Min(rc.Width, rc.Height) - pad * 2);
            int bx = rc.X + (rc.Width - side) / 2;
            int by = rc.Y + (rc.Height - side) / 2;
            var box = new System.Drawing.Rectangle(bx, by, side, side);

            using (var bg = new System.Drawing.SolidBrush(CheckBoxBg))
            {
                g.FillEllipse(bg, box);
            }

            float penWidth = Math.Max(1.6f, 1.65f * dpiScale);
            using (var pen = new System.Drawing.Pen(CheckAccent, penWidth))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                float cx = box.X + box.Width * 0.5f;
                float cy = box.Y + box.Height * 0.5f;
                float r = side * 0.25f;
                var pts = new System.Drawing.PointF[]
                {
                    new System.Drawing.PointF(cx - r * 1.00f, cy + r * 0.06f),
                    new System.Drawing.PointF(cx - r * 0.24f, cy + r * 0.78f),
                    new System.Drawing.PointF(cx + r * 1.05f, cy - r * 0.72f)
                };
                g.DrawLines(pen, pts);
            }
        }
    }

    internal sealed class SkydiveController : IDisposable
    {
        private const uint MB_OK = 0x00000000;
        private const uint MB_ICONHAND = 0x00000010;
        private const uint MB_ICONASTERISK = 0x00000040;

        private const ulong DialogActiveFreezeFloorMs = 5000UL;
        private const int DialogUnheardGraceSeconds = 15;
        private const int DialogUnheardMinVoicedMs = 180;
        private const ulong IdleWorkingSetTrimDelayMs = 90000UL;
        private const ulong IdleLohCompactDelayMs = 30000UL;
        private const ulong IdleOcrTrimDelayMs = 60000UL;
        private const ulong IdleSidecarUnloadDelayMs = 180000UL;
        private const long WorkingSetTrimThresholdBytes = 45L * 1024L * 1024L;
        private const long LohCompactMemoryThresholdBytes = 12L * 1024L * 1024L;

        private const int MaxPendingAsrQueue = 2;
        private const ulong PendingAsrMaxAgeMs = 6000UL;
        private const ulong AsrCoalesceGapMs = 700UL;
        private const int AsrCoalesceSilenceMs = 150;
        internal const int AsrCoalesceMaxPcmBytes = 2112000;
        private const ulong BgApiErrorWindowMs = 60000UL;
        private const int BgApiErrorStreakThreshold = 3;
        private const ulong BgNetPauseBannerMs = 10000UL;

        private const int MinStopBargeInBytes = 7600;
        private const int MinCommandBargeInBytes = 14000;
        private const ulong BargeInDuplicateWindowMs = 5000UL;
        private const double BargeInDuplicateThreshold = 0.70;
        private const double BargeInEchoThreshold = 0.85;
        internal const ulong TtsEchoWindowMs = 2500UL;
        private const int MaxMicReconnectAttempts = 3;
        private const int HighRiskConfirmTimeoutMs = 20000;
        private const ulong LiveAsrReconnectThrottleMs = 8000UL;
        private const ulong LiveAsrSpecPreWarmThrottleMs = 2500UL;
        private const ulong LiveSpecCaptureTtlMs = 1500UL;
        private const ulong LiveAsrDedupWindowMs = 4500UL;
        private const ulong LiveAsrLateFinalDedupMs = 2200UL;
        internal const ulong LiveAsrTextDedupWindowMs = 25000UL;
        private const int LiveAsrMinContinuationTailChars = 12;
        private const double LiveAsrTextDedupJaccardThreshold = 0.72;
        private const double LiveAsrTextPrefixTokenMatchThreshold = 0.75;
        internal const int IncompleteClauseHoldMs = 1600;
        private const ulong IncompleteClauseMaxWaitMs = 8000UL;
        private const int MaxIncompleteHoldMerges = 3;
        private const ulong LiveInterimScrollDedupMs = 700UL;
        internal const int LiveAsrWavGraceMs = 900;
        internal const int LiveAsrWavGraceActivityStartMs = 420;
        internal const int LiveAsrWavGraceNoPartialMs = 220;
        internal const int LiveInterimStopDebounceMs = 250;
        private const ulong LiveAsrPartialRecencyWindowMs = 2500UL;
        private const int LiveAsrActivePartialDeferStepMs = 350;
        private const int LiveAsrActivePartialMaxDeferMs = 2600;
        private const int UpdateInitialCheckDelayMs = 15000;
        private const int UpdateCheckIntervalMs = 6 * 60 * 60 * 1000;

        private sealed class PendingAsrItem
        {
            public byte[] WavBytes;
            public RecordedUtteranceMeta Meta;
            public IntPtr TargetHwnd;
        }

        private sealed class HeldWavFallback
        {
            public byte[] WavBytes;
            public RecordedUtteranceMeta Meta;
            public bool IsExplicitPtt;
            public IntPtr TargetHwnd;
            public System.Threading.Timer Timer;
            public int Completed;
            public int DeferredMs;
            public int InitialGraceMs;
        }

        private sealed class PendingInterimStop
        {
            public string Text;
            public int TaskGen;
            public System.Threading.Timer Timer;
            public int Completed;
        }

        private sealed class RecentDispatchedCommand
        {
            public string Text;
            public ulong TickMs;
            public bool FromWav;
        }

        private struct RecentDispatchedSnapshot
        {
            public readonly string Text;
            public readonly ulong TickMs;
            public readonly bool FromWav;

            public RecentDispatchedSnapshot(string text, ulong tickMs, bool fromWav)
            {
                Text = text;
                TickMs = tickMs;
                FromWav = fromWav;
            }
        }

        private sealed class HeldIncompleteClause
        {
            public string Text;
            public bool IsExplicitPtt;
            public IntPtr TargetHwnd;
            public ulong FirstHoldTickMs;
            public int MergeCount;
            public int InFlightWavWorkers;
            public System.Threading.Timer Timer;
            public int Completed;
        }

        private struct NormalizedTokenSpan
        {
            public string Token;
            public int StartIndex;
        }

        private readonly CapsuleWindow _capsule;
        private readonly Dispatcher _dispatcher;
        private readonly GeminiClient _client;
        private readonly SkydiveEngine _engine;
        private LocalAsrSidecar _localAsr;
        private readonly object _localAsrSwapLock = new object();
        private volatile bool _localAsrInVadOnlyForLive = false;
        private readonly LiveStreamingAsr _liveAsr;
        private readonly WaveInRecorder _recorder;
        private readonly AudioDuckingMonitor _duckingMonitor;
        private readonly UserSettings _settings;
        private readonly DispatcherTimer _dialogWindowTimer;
        private readonly System.Threading.Timer _idleTrimTimer;
        private readonly System.Threading.Timer _updateCheckTimer;
        private readonly CancellationTokenSource _updateCts = new CancellationTokenSource();
        private readonly object _updateLock = new object();
        private UpdateManifestInfo _pendingUpdateInfo;
        private bool _deferredUpdatePillPending = false;
        private int _updateCheckInFlight = 0;
        private int _updateInstallInFlight = 0;
        private SettingsModalWindow _settingsWindow;
        private readonly ManualResetEvent _disposeEvent = new ManualResetEvent(false);
        private ScreenOverlayWindow _overlay;
        private bool _rawPcmHooked = false;
        private long _lastTtsEndTickMs = 0;

        // Deferred Tray & Lazy ContextMenuStrip (initialized at ApplicationIdle / first Opening)
        private bool _trayInitialized = false;
        private bool _menuPopulated = false;
        private System.Drawing.Font _menuFont;
        private WinForms.ContextMenuStrip _menu;
        private WinForms.NotifyIcon _tray;
        private System.Drawing.Icon _iconReady;
        private System.Drawing.Icon _iconListening;
        private System.Drawing.Icon _iconWorking;
        private System.Drawing.Icon _iconError;

        private WinForms.ToolStripMenuItem _statusItem;
        private WinForms.ToolStripMenuItem _apiCallsItem;
        private WinForms.ToolStripMenuItem _installUpdateItem;
        private WinForms.ToolStripMenuItem _listenItem;
        private WinForms.ToolStripMenuItem _modeSmartHandsFreeItem;
        private WinForms.ToolStripMenuItem _modeWakeWordItem;
        private WinForms.ToolStripMenuItem _modePushToTalkItem;
        private WinForms.ToolStripMenuItem _compactModeItem;
        private WinForms.ToolStripMenuItem _anchorBottomCenterItem;
        private WinForms.ToolStripMenuItem _anchorBottomRightItem;
        private WinForms.ToolStripMenuItem _anchorBottomLeftItem;
        private WinForms.ToolStripMenuItem _anchorTopRightItem;
        private WinForms.ToolStripMenuItem _anchorTopCenterItem;
        private WinForms.ToolStripMenuItem _resetPositionItem;
        private WinForms.ToolStripMenuItem _clickThroughItem;
        private WinForms.ToolStripMenuItem _excludeCaptureItem;
        private WinForms.ToolStripMenuItem _screenOverlayItem;
        private WinForms.ToolStripMenuItem _hkCtrlAltSpaceItem;
        private WinForms.ToolStripMenuItem _hkCtrlShiftSpaceItem;
        private WinForms.ToolStripMenuItem _hkAltSpaceItem;
        private WinForms.ToolStripMenuItem _hkCtrlAltMItem;
        private WinForms.ToolStripMenuItem _hkCtrlShiftDItem;
        private WinForms.ToolStripMenuItem _typeHotkeyInfoItem;
        private WinForms.ToolStripMenuItem _typeHkCtrlAltKItem;
        private WinForms.ToolStripMenuItem _typeHkCtrlShiftKItem;
        private WinForms.ToolStripMenuItem _autoHide8Item;
        private WinForms.ToolStripMenuItem _autoHide16Item;
        private WinForms.ToolStripMenuItem _autoHide30Item;
        private WinForms.ToolStripMenuItem _autoHide60Item;
        private WinForms.ToolStripMenuItem _autoHideNeverItem;
        private WinForms.ToolStripMenuItem _dialogTimeout15Item;
        private WinForms.ToolStripMenuItem _dialogTimeout30Item;
        private WinForms.ToolStripMenuItem _dialogTimeout45Item;
        private WinForms.ToolStripMenuItem _dialogTimeout60Item;
        private WinForms.ToolStripMenuItem _modelSmartFastItem;
        private WinForms.ToolStripMenuItem _modelTurboItem;
        private WinForms.ToolStripMenuItem _modelDeepItem;
        private WinForms.ToolStripMenuItem _soundCuesItem;

        // Concurrency locks: _dispatchLock strictly serializes task launch & barge-in checks.
        // Lock ordering: ALWAYS _dispatchLock -> _asrQueueLock (never reverse).
        private readonly object _dispatchLock = new object();
        private readonly object _asrQueueLock = new object();
        private readonly List<PendingAsrItem> _pendingAsrQueue = new List<PendingAsrItem>(MaxPendingAsrQueue);
        private readonly object _ctsLock = new object();
        private CancellationTokenSource _cts;

        private readonly object _bargeInLock = new object();
        private CancellationTokenSource _bargeInCts;

        private readonly object _lastCmdLock = new object();
        private string _lastCompletedCommand = "";
        private ulong _lastCompletedTickMs = 0UL;
        private string _lastUserCommand = "";
        private readonly List<RecentDispatchedCommand> _recentDispatchedCommands = new List<RecentDispatchedCommand>(6);

        // UI-thread cached rich context snapshot for unified HITL awaiting_user Amber Pause card (SOTA-01)
        private string _lastRichTranscript = "";
        private List<string> _lastRichStepLines = null;
        private string _lastRichSteering = "";

        // Leaf lock for semantic incomplete-clause coalescing hold (NEVER acquire other locks inside _incompleteHoldLock)
        private readonly object _incompleteHoldLock = new object();
        private HeldIncompleteClause _heldIncompleteClause;

        private readonly object _bgApiErrLock = new object();
        private readonly Queue<ulong> _bgApiErrTicks = new Queue<ulong>(8);
        private ulong _bgNetPauseUntilTickMs = 0UL;

        private readonly object _settingsSaveLock = new object();

        // Leaf lock for active dialog lifecycle (NEVER acquire other locks or Dispatcher inside _dialogLock)
        private readonly object _dialogLock = new object();
        private ulong _dialogRemainingMs = 0UL;
        private ulong _dialogLastRefTickMs = 0UL;
        private bool _dialogFrozen = false;
        private bool _dialogOpen = false;

        // Leaf lock for live streaming ASR deduplication and throttling (NEVER acquire other locks inside _liveAsrLock)
        private readonly object _liveAsrLock = new object();
        private ulong _lastLiveAsrStartAttemptTickMs = 0UL;
        private ulong _lastSpecPreWarmTickMs = 0UL;
        private ulong _lastSpeechStartTickMs = 0UL;
        private ulong _lastLivePartialTickMs = 0UL;
        private ulong _lastLiveServerVadActivityTickMs = 0UL;
        private ulong _lastLiveFinalTickMs = 0UL;
        private bool _lastLiveFinalConsumedByWav = true;
        private ulong _lastLiveControlTickMs = 0UL;
        private bool _lastLiveControlConsumedByWav = true;
        private string _lastInterimScrollAct = "";
        private ulong _lastInterimScrollTickMs = 0UL;
        private ulong _lastWavDispatchTickMs = 0UL;
        private bool _lastWavConsumedByLive = true;
        private HeldWavFallback _heldWavFallback;
        private PendingInterimStop _pendingInterimStop;

        // Leaf lock for parallel Live ASR / Local ASR speculative desktop capture (NEVER acquire other locks inside _liveSpecCaptureLock)
        private readonly object _liveSpecCaptureLock = new object();
        private Task<ScreenContext> _liveSpecCaptureTask;
        private CancellationTokenSource _liveSpecCaptureCts;
        private ulong _liveSpecCaptureTickMs = 0UL;
        private IntPtr _liveSpecCaptureHwnd = IntPtr.Zero;
        private long _liveSpecUtteranceSeq = 0;
        private long _liveSpecCapturedUtteranceSeq = -1;

        // Settings Hub Tab 3 voice dictation mic pause/resume tracking
        private volatile bool _micPausedForSettingsDictation = false;
        private bool _micWasRecordingBeforeSettingsPause = false;
        private bool _micWasContinuousBeforeSettingsPause = false;

        // Leaf lock for cross-turn voice memory deduplication (NEVER call _engine inside _voiceTurnRecLock)
        private readonly object _voiceTurnRecLock = new object();
        private string _lastRecordedVoiceRole = "";
        private string _lastRecordedVoiceText = "";
        private ulong _lastRecordedVoiceTickMs = 0UL;

        // Leaf lock for truthful active brain badge & one-shot failover toast state
        private readonly object _brainUiLock = new object();
        private string _lastEffectiveBrainBadge = "";
        private string _lastShownFailoverNoticeRu = "";
        private bool _failoverNoticePendingIdleDisplay = false;

        private volatile int _stateInt = (int)CapsuleState.Standby;
        private volatile string _activeCommandText = "";
        private volatile string _listeningMode = UserSettings.ModeWakeWord;
        private volatile string _lastStatusText = "";
        private volatile bool _soundCuesEnabled = false;
        private volatile bool _handsFreeEnabled = true;
        private volatile bool _userMuted = false;
        private volatile bool _exiting = false;
        private volatile bool _disposed = false;
        private volatile bool _isAsrPreGateRunning = false;
        private volatile bool _isTaskExecuting = false;
        private volatile bool _trimmedDuringCurrentIdle = false;
        private volatile bool _lohCompactedDuringCurrentIdle = false;
        private volatile bool _ocrTrimmedDuringCurrentIdle = false;
        private volatile bool _sidecarUnloadedDuringCurrentIdle = false;

        private int _taskGen = 0;
        private int _cancelGen = 0;
        private int _runningGen = 0;
        private int _bargeInGen = 0;
        private int _wakeAckSeq = 0;
        private int _bgPauseBannerSeq = 0;
        private int _audioNotifyInitialized = 0;
        private int _levelDispatchPending = 0;
        private int _micReconnectAttempt = 0;
        private long _latestAudioLevelBits = 0;
        private long _lastActivityTickMs = 0;
        private long _lastHeadphoneCheckTickMs = 0;
        private long _cachedCapsuleHwndRaw = 0;

        public SkydiveController(CapsuleWindow capsule)
        {
            var initSw = Stopwatch.StartNew();

            _capsule = capsule;
            _dispatcher = capsule.Dispatcher;
            _settings = UserSettings.Load();
            if (_settings.NeedsMigrationSave)
            {
                SaveSettingsAsync();
            }

            try { ProviderVault.RegisterAllSecretsForScrubbing(); } catch { }
            try { PersonalKnowledgeBase.RegisterAllVaultSecretsForScrubbing(); } catch { }

            _soundCuesEnabled = _settings.SoundCuesEnabled;
            _listeningMode = _settings.ListeningMode;
            _handsFreeEnabled = !string.Equals(_listeningMode, UserSettings.ModePushToTalk, StringComparison.OrdinalIgnoreCase);

            _client = new GeminiClient();
            _client.ActiveTier = _settings.GetModelTierEnum();
            _client.EnableLiveBrainWs = _settings.EnableLiveBrainWs;
            _client.ActiveSettings = CloneSettingsSnapshot();
            _engine = new SkydiveEngine(_client);
            _engine.OnMissionProgressChanged += OnEngineMissionProgressChanged;
            _engine.OnRichActivityChanged += OnEngineRichActivityChanged;

            bool hasGeminiKey = HasGeminiApiKeyAvailable();
            bool hasAnyAiBrain = HasAnyAiBrainConfigured();

            // v11 S20(4): When LiveStreamingAsr is enabled with a Gemini key, keep LocalAsrSidecar in
            // lightweight 59MB Silero VAD v6 (vad_only) mode to skip the lazy 42.8s / 375MB Whisper load
            // unless cloud ASR becomes unavailable.
            string effectiveLocalAsrMode = ResolveEffectiveLocalAsrMode(_settings.LocalAsrMode, _settings.EnableLiveStreaming, hasGeminiKey);
            _localAsrInVadOnlyForLive =
                string.Equals(_settings.LocalAsrMode, UserSettings.LocalAsrAuto, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(effectiveLocalAsrMode, UserSettings.LocalAsrVadOnly, StringComparison.OrdinalIgnoreCase);
            _localAsr = new LocalAsrSidecar(effectiveLocalAsrMode, _settings.LocalPythonPath);
            _engine.AttachLocalAsrSidecar(_localAsr);
            _localAsr.StartBackgroundWarmup();
            SettingsModalWindow.IsLocalOfflineAsrReady = CheckLocalOfflineAsrReady;

            _liveAsr = new LiveStreamingAsr();
            _liveAsr.IsEnabled = (_settings.EnableLiveStreaming && hasGeminiKey);
            _liveAsr.DictationPauseToleranceActive = false;
            _liveAsr.InterimTranscriptUpdated += OnLiveAsrInterimTranscript;
            _liveAsr.FinalTranscriptReady += OnLiveAsrFinalTranscript;
            _liveAsr.ServerVoiceActivityChanged += OnLiveAsrServerVadChanged;

            _recorder = new WaveInRecorder();
            _recorder.ContinuousMode = _handsFreeEnabled;
            _recorder.FastBargeInMode = false;
            _recorder.DialogActiveMode = false;
            _recorder.StreamingAsrActive = false;
            _recorder.DictationPauseToleranceActive = false;
            _recorder.UseSoftVadPreFilter = (_localAsr != null && _localAsr.IsVadReady);
            _recorder.SpeechStarted += OnSpeechStarted;
            _recorder.SpeechEnded += OnSpeechEnded;
            _recorder.LevelChanged += OnAudioLevelChanged;
            _recorder.RecordingFinishedEx += OnRecordingFinishedEx;
            _recorder.DeviceOpened += OnRecorderDeviceOpened;
            _recorder.ErrorOccurred += OnRecorderError;
            _recorder.DeadMicDetected += OnDeadMicDetected;
            if (_liveAsr.IsEnabled)
            {
                _recorder.RawPcmChunkCaptured += OnRawPcmChunkCaptured;
                _rawPcmHooked = true;
            }

            DesktopOps.ConfirmHighRiskAction = OnConfirmHighRiskAction;

            TrayLogger.Reset("DeskDive Skydive Engine v17.0.0 (Studio Forge v5.2 + 60fps Hardware Chrome + Dictation-to-Vault Account Graph)");
            TrayLogger.Log(string.Format(
                "INIT HasApiKey={0} HasAnyAiBrain={1} Strategy={2} Tier={3} Model={4} Mode={5} Anchor={6} Compact={7} ExcludeCapture={8} SettingsVer={9} LocalAsr={10} EffectiveLocalAsr={11} DialogTimeoutSec={12} LiveAsr={13} Overlay={14} LiveBrainWs={15} AutoUpdate={16} SpecCap={17} Kb={18}",
                _client.HasApiKey,
                hasAnyAiBrain,
                _settings.ActiveProviderStrategy ?? "auto",
                _client.ActiveTier,
                _client.ActiveModelLabel,
                _listeningMode,
                _settings.AnchorPreset,
                _settings.CompactMode,
                _settings.ExcludeFromCapture,
                _settings.SettingsVersion,
                _localAsr != null ? (_localAsr.ActiveMode ?? _settings.LocalAsrMode ?? UserSettings.LocalAsrAuto) : "disabled",
                effectiveLocalAsrMode,
                _settings.DialogTimeoutSec,
                _settings.EnableLiveStreaming,
                _settings.EnableScreenOverlay,
                _settings.EnableLiveBrainWs,
                _settings.EnableAutoUpdateCheck,
                _settings.EnableSpeculativeLiveCapture,
                _settings.EnablePersonalKnowledgeBase));
            LogStartupProcessIndependence();

            if (_settings.NeedsMigrationSave)
            {
                TrayLogger.Log(string.Format(
                    "SETTINGS_MIGRATION_QUEUED SettingsVer={0} ExcludeCapture={1} Mode={2} Anchor={3}",
                    _settings.SettingsVersion,
                    _settings.ExcludeFromCapture,
                    _settings.ListeningMode,
                    _settings.AnchorPreset));
            }

            // P0 STARTUP INVERSION (<200ms to MIC_START):
            // Open microphone FIRST before any WPF Show(), GDI+ BuildTrayIcon(), WinForms ContextMenuStrip, or Shell_NotifyIconW IPC!
            // NOTE (G12): Do NOT call eager _client.PreWarmConnectionAsync(1) at startup —
            // avoids loading winhttp/schannel + WinHTTP proxy ThreadPool burst while local sidecar & WakeWord are idle.
            ScreenAndUia.RememberExternalForeground(IntPtr.Zero);
            bool startedMicEarly = false;
            if (hasAnyAiBrain && _handsFreeEnabled)
            {
                if (_recorder.Start())
                {
                    startedMicEarly = true;
                    MarkActivity();
                    TrayLogger.Log(string.Format(
                        "MIC_START continuous=True mode={0} reason=startup init_ms={1}",
                        _listeningMode,
                        initSw.ElapsedMilliseconds));
                }
            }

            _capsule.CommandSubmitted += OnCommandSubmitted;
            _capsule.MicToggled += OnCapsuleMicToggled;
            _capsule.GlobalHotkeyPressed += OnGlobalHotkeyPressed;
            _capsule.TypeHotkeyPressed += OnTypeHotkeyPressed;
            _capsule.HideRequested += OnHideRequested;
            _capsule.RetryRequested += OnRetryRequested;
            _capsule.EditTranscriptRequested += OnEditTranscriptRequested;
            _capsule.PositionChanged += OnCapsulePositionChanged;
            _capsule.SettingsMenuRequested += OnSettingsMenuRequested;
            _capsule.SettingsHubRequested += OnSettingsHubRequested;
            _capsule.ListeningModeSelected += OnCapsuleListeningModeSelected;
            _capsule.ResetPositionRequested += OnCapsuleResetPositionRequested;
            _capsule.OnboardingDismissed += OnCapsuleOnboardingDismissed;
            _capsule.OnMissionDismissRequested += OnCapsuleMissionDismissRequested;

            _dialogWindowTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher);
            _dialogWindowTimer.Interval = TimeSpan.FromSeconds(1.0);
            _dialogWindowTimer.Tick += OnDialogWindowTimerTick;

            ApplySettingsToCapsule();
            _capsule.ShowAtPreferredAnchor(false);
            SetCachedCapsuleHwnd(_capsule.WindowHandle);

            MarkActivity();

            if (!hasAnyAiBrain)
            {
                UpdateUi(CapsuleState.Error, "Ключ ИИ не задан");
                _capsule.ShowAnswer(ErrorHumanizer.HumanizeApiError("missing_api_key", false), "", AnswerCardSeverity.Error);
            }
            else if (startedMicEarly)
            {
                PlayCue(MB_OK);
                UpdateUi(CapsuleState.Listening, GetListeningDetailText());
            }
            else if (_handsFreeEnabled)
            {
                StartListening(true, "startup_fallback");
            }
            else
            {
                UpdateUi(CapsuleState.Standby, "По кнопке · " + _capsule.HotkeyLabel);
            }

            RefreshTruthfulBrainBadgeAndFailoverOnUi(true, true);

            if (_settings.EnableScreenOverlay)
            {
                SafeBeginInvoke(DispatcherPriority.Loaded, InitializeOverlayDeferred);
            }

            if (!_settings.OnboardingSeen && hasAnyAiBrain)
            {
                SafeBeginInvoke(DispatcherPriority.Loaded, delegate
                {
                    if (_exiting || _disposed) return;
                    _capsule.ShowQuickGuide(true);
                });
            }

            _duckingMonitor = new AudioDuckingMonitor();
            _duckingMonitor.SpeakerActivityChanged += OnSpeakerActivityChanged;
            bool shouldRunDucking = _handsFreeEnabled || _recorder.IsRecording;
            _duckingMonitor.SetPaused(!shouldRunDucking);
            if (shouldRunDucking)
            {
                _duckingMonitor.Start();
            }

            // First tick at +2s performs lightweight 1-shot Core Audio notifications + sidecar VAD sync (0 extra startup ThreadPool burst!)
            _idleTrimTimer = new System.Threading.Timer(OnIdleTrimTimerTick, null, 2000, 15000);

            // Non-blocking AutoUpdater background check (+15s startup delay, then every 6h)
            _updateCheckTimer = new System.Threading.Timer(OnUpdateCheckTimerTick, null, UpdateInitialCheckDelayMs, UpdateCheckIntervalMs);

            TrayLogger.Log("INIT_TIMING ui_ready_ms=" + initSw.ElapsedMilliseconds);

            // Defer Tray Icon + GDI+ bitmaps + NotifyIcon IPC + Live ASR + Warm CLI standbys to ApplicationIdle (zero startup stall)
            SafeBeginInvoke(DispatcherPriority.ApplicationIdle, delegate
            {
                InitializeTrayDeferred();
                if (_liveAsr != null && _liveAsr.IsEnabled && _handsFreeEnabled && !_userMuted && !_micPausedForSettingsDictation)
                {
                    TryEnsureLiveAsrStartedThrottled();
                }
                TryPrewarmClaudeCliStandbyIfConfigured();
                TryPrewarmCodexCliStandbyIfConfigured();
            });
        }

        private void TryPrewarmClaudeCliStandbyIfConfigured()
        {
            if (_exiting || _disposed || _settings == null) return;
            if (!_settings.EnableClaudeCliBridge) return;
            string strategy = (_settings.ActiveProviderStrategy ?? "auto").Trim().ToLowerInvariant();
            bool isHybrid =
                strategy == ProviderRouter.StrategyHybridFastDeep ||
                strategy == "hybrid" ||
                strategy == "fast_deep";
            if (strategy != CliBridgeProvider.BridgeClaude &&
                strategy != "auto" &&
                !(isHybrid && !_settings.EnableCodexCliBridge))
            {
                return;
            }

            string cbReason;
            string cbNotice;
            int cbRem;
            if (CliBridgeProvider.IsBridgeOnCircuitCooldown(CliBridgeProvider.BridgeClaude, out cbReason, out cbNotice, out cbRem))
            {
                TrayLogger.Log(string.Format(
                    "PREWARM_CLAUDE_CIRCUIT_SKIP reason={0} remaining_sec={1}",
                    cbReason ?? "tripped",
                    cbRem));
                SafeBeginInvoke(delegate
                {
                    if (_exiting || _disposed) return;
                    RefreshTruthfulBrainBadgeAndFailoverOnUi(true, true);
                });
                return;
            }

            string preferredModel = !string.IsNullOrWhiteSpace(_settings.PreferredClaudeCliModel)
                ? _settings.PreferredClaudeCliModel
                : (_settings.PreferredSmartModel ?? string.Empty);
            bool explicitClaude = (strategy == CliBridgeProvider.BridgeClaude);
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (_exiting || _disposed) return;
                    string bgReason;
                    string bgNotice;
                    int bgRem;
                    if (CliBridgeProvider.IsBridgeOnCircuitCooldown(CliBridgeProvider.BridgeClaude, out bgReason, out bgNotice, out bgRem))
                    {
                        TrayLogger.Log(string.Format(
                            "PREWARM_CLAUDE_CIRCUIT_SKIP reason={0} remaining_sec={1}",
                            bgReason ?? "tripped",
                            bgRem));
                        return;
                    }
                    if (explicitClaude)
                    {
                        // Explicit claude_cli mode: spawn standby worker IMMEDIATELY (0ms exe check, 0 API tokens idle),
                        // then warm auth status cache in background so Settings Hub Tab 2 opens instantly green.
                        if (!string.IsNullOrEmpty(CliBridgeProvider.ResolveClaudeExecutable()))
                        {
                            CliBridgeProvider.PrewarmClaudeStandbyAsync(
                                SkydiveEngine.GetCachedSystemPromptForPrewarm(),
                                SkydiveEngine.GetCachedToolsSchemaForPrewarm(),
                                preferredModel);
                            CliBridgeProvider.GetCachedOrProbeStatus(CliBridgeProvider.BridgeClaude, true);
                        }
                        return;
                    }

                    CliBridgeStatus st = CliBridgeProvider.GetCachedOrProbeStatus(CliBridgeProvider.BridgeClaude, true);
                    if (st != null && st.Installed && st.LoggedIn)
                    {
                        CliBridgeProvider.PrewarmClaudeStandbyAsync(
                            SkydiveEngine.GetCachedSystemPromptForPrewarm(),
                            SkydiveEngine.GetCachedToolsSchemaForPrewarm(),
                            preferredModel);
                    }
                }
                catch { }
            });
        }

        private void TryPrewarmCodexCliStandbyIfConfigured()
        {
            if (_exiting || _disposed || _settings == null) return;
            if (!_settings.EnableCodexCliBridge) return;
            string strategy = (_settings.ActiveProviderStrategy ?? "auto").Trim().ToLowerInvariant();
            bool isHybrid =
                strategy == ProviderRouter.StrategyHybridFastDeep ||
                strategy == "hybrid" ||
                strategy == "fast_deep";
            if (strategy != CliBridgeProvider.BridgeCodex && !isHybrid && strategy != "auto")
            {
                return;
            }

            string cbReason;
            string cbNotice;
            int cbRem;
            if (CliBridgeProvider.IsBridgeOnCircuitCooldown(CliBridgeProvider.BridgeCodex, out cbReason, out cbNotice, out cbRem))
            {
                TrayLogger.Log(string.Format(
                    "PREWARM_CODEX_CIRCUIT_SKIP reason={0} remaining_sec={1}",
                    cbReason ?? "tripped",
                    cbRem));
                SafeBeginInvoke(delegate
                {
                    if (_exiting || _disposed) return;
                    RefreshTruthfulBrainBadgeAndFailoverOnUi(true, true);
                });
                return;
            }

            UserSettings settingsSnap = CloneSettingsSnapshot();
            bool explicitCodexOrHybrid = (strategy == CliBridgeProvider.BridgeCodex) || isHybrid;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (_exiting || _disposed) return;
                    string bgReason;
                    string bgNotice;
                    int bgRem;
                    if (CliBridgeProvider.IsBridgeOnCircuitCooldown(CliBridgeProvider.BridgeCodex, out bgReason, out bgNotice, out bgRem))
                    {
                        TrayLogger.Log(string.Format(
                            "PREWARM_CODEX_CIRCUIT_SKIP reason={0} remaining_sec={1}",
                            bgReason ?? "tripped",
                            bgRem));
                        return;
                    }

                    if (explicitCodexOrHybrid)
                    {
                        CliBridgeProvider.TryPrewarmCodexStandbyIfConfigured(settingsSnap);
                        CliBridgeProvider.GetCachedOrProbeStatus(CliBridgeProvider.BridgeCodex, true);
                        return;
                    }

                    CliBridgeStatus st = CliBridgeProvider.GetCachedOrProbeStatus(CliBridgeProvider.BridgeCodex, true);
                    if (st != null && st.Installed && st.LoggedIn)
                    {
                        CliBridgeProvider.TryPrewarmCodexStandbyIfConfigured(settingsSnap);
                    }
                }
                catch { }
            });
        }

        private CapsuleState CurrentState
        {
            get { return (CapsuleState)_stateInt; }
            set { _stateInt = (int)value; }
        }

        private IntPtr GetCachedCapsuleHwnd()
        {
            long raw = Interlocked.Read(ref _cachedCapsuleHwndRaw);
            return new IntPtr(raw);
        }

        private void SetCachedCapsuleHwnd(IntPtr hwnd)
        {
            if (hwnd != IntPtr.Zero)
            {
                Interlocked.Exchange(ref _cachedCapsuleHwndRaw, hwnd.ToInt64());
            }
        }

        private void InitializeOverlayDeferred()
        {
            if (_exiting || _disposed || !_settings.EnableScreenOverlay || _overlay != null) return;
            try
            {
                _overlay = new ScreenOverlayWindow();
                _overlay.EnsureHandleInitialized();
                ScreenOverlayHost.AttachWindow(_overlay);
                TrayLogger.Log(string.Format(
                    "OVERLAY_ATTACHED click_through={0} capture_excluded={1}",
                    _overlay.IsClickThroughVerified,
                    _overlay.IsCaptureExcluded));
            }
            catch (Exception ex)
            {
                TrayLogger.Log("OVERLAY_INIT_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
            }
        }

        private void CloseOverlaySafe()
        {
            try { ScreenOverlayHost.ClearAll(); } catch { }
            try { ScreenOverlayHost.AttachWindow(null); } catch { }
            ScreenOverlayWindow ov = _overlay;
            _overlay = null;
            if (ov == null) return;
            try
            {
                if (_dispatcher != null && _dispatcher.CheckAccess())
                {
                    ov.Close();
                }
                else if (_dispatcher != null && !_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
                {
                    _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(delegate
                    {
                        try { ov.Close(); } catch { }
                    }));
                }
            }
            catch { }
        }

        public void ShowCapsuleFromSignal()
        {
            if (_exiting || _disposed) return;
            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
                _capsule.ShowAtPreferredAnchor(false);
                SetCachedCapsuleHwnd(_capsule.WindowHandle);
            });
        }

        private void EnsureAudioNotificationsInitializedOnce()
        {
            if (_exiting || _disposed) return;
            if (Interlocked.CompareExchange(ref _audioNotifyInitialized, 1, 0) != 0) return;

            try
            {
                NativeMethods.DefaultCaptureDeviceChanged += OnDefaultCaptureDeviceChanged;
                NativeMethods.DefaultRenderDeviceChanged += OnDefaultRenderDeviceChanged;
                NativeMethods.EnsureAudioDeviceNotificationRegistered();
            }
            catch { }

            try
            {
                bool isHeadphones = NativeMethods.IsHeadphonesRenderEndpoint();
                Interlocked.Exchange(ref _lastHeadphoneCheckTickMs, (long)NativeMethods.GetTickCount64());
                _recorder.SetHeadphonesMode(isHeadphones);
            }
            catch { }
        }

        private void SyncSoftVadPreFilter()
        {
            try
            {
                bool vadReady = (_localAsr != null && _localAsr.IsVadReady);
                if (_recorder.UseSoftVadPreFilter != vadReady)
                {
                    _recorder.UseSoftVadPreFilter = vadReady;
                    TrayLogger.Log(string.Format(
                        "LOCAL_ASR_VAD_SYNC use_soft_vad={0} mode={1}",
                        vadReady,
                        _localAsr != null ? (_localAsr.ActiveMode ?? "") : "none"));
                }
            }
            catch { }
        }

        private void OnRecorderDeviceOpened(string deviceName)
        {
            if (_exiting || _disposed) return;
            string cleanName = (deviceName ?? "").Trim();
            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                _capsule.SetActiveMicDeviceName(cleanName);
            });
        }

        private void OnCapsuleListeningModeSelected(string mode)
        {
            if (_exiting || _disposed) return;
            SetListeningMode(mode);
        }

        private void OnCapsuleResetPositionRequested()
        {
            if (_exiting || _disposed) return;
            SetAnchorPreset(UserSettings.AnchorBottomCenter);
        }

        private void OnCapsuleOnboardingDismissed()
        {
            if (_exiting || _disposed) return;
            if (!_settings.OnboardingSeen)
            {
                _settings.OnboardingSeen = true;
                SaveSettingsAsync();
                TrayLogger.Log("ONBOARDING_DISMISSED");
            }
        }

        private bool OnConfirmHighRiskAction(string title, string detail)
        {
            if (_exiting || _disposed) return false;
            try
            {
                return _capsule.PromptHighRiskConfirmationSync(
                    title ?? "Подтверждение действия",
                    detail ?? "",
                    HighRiskConfirmTimeoutMs);
            }
            catch (Exception ex)
            {
                TrayLogger.Log("HIGH_RISK_CONFIRM_ERR: " + ex.Message);
                return false;
            }
        }

        private void InitializeTrayDeferred()
        {
            if (_trayInitialized || _exiting || _disposed) return;
            _trayInitialized = true;

            try
            {
                _menuFont = new System.Drawing.Font("Segoe UI", 9.2f);

                _menu = new WinForms.ContextMenuStrip
                {
                    Renderer = new DarkTrayMenuRenderer(),
                    ShowImageMargin = false,
                    ShowCheckMargin = true,
                    Font = _menuFont,
                    BackColor = System.Drawing.Color.FromArgb(21, 23, 27),
                    ForeColor = System.Drawing.Color.FromArgb(237, 238, 241)
                };
                _menu.Opening += OnTrayMenuOpening;

                _tray = new WinForms.NotifyIcon
                {
                    Icon = GetTrayIconForState(CurrentState),
                    Text = Truncate("Skydive (" + _capsule.HotkeyLabel + ")", 63),
                    ContextMenuStrip = _menu,
                    Visible = true
                };
                _tray.MouseClick += OnTrayMouseClick;

                SyncTrayVisualsForState(CurrentState);
            }
            catch (Exception ex)
            {
                TrayLogger.Log("TRAY_INIT_ERR: " + ex.Message);
            }
        }

        private void OnTrayMouseClick(object sender, WinForms.MouseEventArgs e)
        {
            if (e != null && e.Button == WinForms.MouseButtons.Left)
            {
                SafeBeginInvoke(ToggleVisibility);
            }
        }

        private void OnTrayMenuOpening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_exiting || _disposed) return;
            EnsureTrayMenuPopulated();
            RefreshTruthfulBrainBadgeAndFailoverOnUi(false, false);
            if (_statusItem != null && !string.IsNullOrEmpty(_lastStatusText))
            {
                _statusItem.Text = _lastStatusText;
            }
            if (_apiCallsItem != null)
            {
                _apiCallsItem.Text = "Запросов к ИИ: " + TrayLogger.SessionApiCalls;
            }
            if (_listenItem != null)
            {
                _listenItem.Text = "Микрофон (" + _capsule.HotkeyLabel + ")";
            }
            if (_typeHotkeyInfoItem != null)
            {
                _typeHotkeyInfoItem.Text = "Ввод текста: " + FormatHotkeyCombo(_settings.TypeHotkeyMods, _settings.TypeHotkeyVk);
            }
            SyncInstallUpdateMenuItem();
            UpdateAllMenuChecks();
        }

        private void EnsureTrayMenuPopulated()
        {
            if (_menuPopulated || _menu == null || _exiting || _disposed) return;
            _menuPopulated = true;

            string initialStatus = !string.IsNullOrEmpty(_lastStatusText)
                ? _lastStatusText
                : ("Статус: готов · " + GetEffectiveActiveBrainBadgeSafe());

            _statusItem = new WinForms.ToolStripMenuItem(initialStatus) { Enabled = false };
            _apiCallsItem = new WinForms.ToolStripMenuItem("Запросов к ИИ: " + TrayLogger.SessionApiCalls) { Enabled = false };

            var settingsHubItem = new WinForms.ToolStripMenuItem("Настройки Skydive…", null, delegate
            {
                SafeBeginInvoke(delegate { OpenSettingsModal(0); });
            });
            var myPcAccountsItem = new WinForms.ToolStripMenuItem("Мой ПК и аккаунты…", null, delegate
            {
                SafeBeginInvoke(delegate { OpenSettingsModal(3); });
            });
            _installUpdateItem = new WinForms.ToolStripMenuItem("Установить обновление", null, delegate
            {
                OnUpdateInstallClicked();
            }) { Visible = false };
            var checkUpdatesItem = new WinForms.ToolStripMenuItem("Проверить обновления", null, delegate
            {
                TriggerUpdateCheckAsync(true);
            });

            var quickGuideItem = new WinForms.ToolStripMenuItem("Как пользоваться (?)", null, delegate
            {
                SafeBeginInvoke(delegate
                {
                    if (_exiting || _disposed) return;
                    if (!_capsule.IsVisible)
                    {
                        ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
                        _capsule.ShowAtPreferredAnchor(false);
                        SetCachedCapsuleHwnd(_capsule.WindowHandle);
                    }
                    _capsule.ShowQuickGuide(false);
                });
            });
            var togglePanelItem = new WinForms.ToolStripMenuItem("Показать / скрыть панель", null, delegate { SafeBeginInvoke(ToggleVisibility); });
            _listenItem = new WinForms.ToolStripMenuItem("Микрофон (" + _capsule.HotkeyLabel + ")", null, delegate
            {
                SafeBeginInvoke(delegate { HandleMicToggle("tray"); });
            });
            var hideAnswerItem = new WinForms.ToolStripMenuItem("Скрыть карточку ответа", null, delegate
            {
                SafeBeginInvoke(delegate
                {
                    if (!_exiting) _capsule.HideAnswer();
                });
            });
            var clearHistoryItem = new WinForms.ToolStripMenuItem("Очистить память диалога", null, delegate
            {
                _engine.ClearHistory();
                ClearActiveMissionAndHud();
                try { _client.ResetLiveBrainSession(); } catch { }
                try { ScreenOverlayHost.ClearAll(); } catch { }
                CloseConversationWindow();
                TrayLogger.Log("HISTORY_CLEARED");
                SafeBeginInvoke(delegate
                {
                    if (_exiting) return;
                    _lastStatusText = "Статус: память диалога очищена";
                    if (_statusItem != null) _statusItem.Text = _lastStatusText;
                    if (CurrentState == CapsuleState.Listening)
                    {
                        _capsule.ApplyState(CapsuleState.Listening, GetListeningDetailText());
                    }
                });
            });

            var listeningMenu = new WinForms.ToolStripMenuItem("Режим прослушивания");
            _modeSmartHandsFreeItem = new WinForms.ToolStripMenuItem("Свободные руки", null, delegate { SetListeningMode(UserSettings.ModeSmartHandsFree); });
            _modeWakeWordItem = new WinForms.ToolStripMenuItem("По слову «Скайдайв»", null, delegate { SetListeningMode(UserSettings.ModeWakeWord); });
            _modePushToTalkItem = new WinForms.ToolStripMenuItem("По кнопке", null, delegate { SetListeningMode(UserSettings.ModePushToTalk); });
            AddSubMenuItems(listeningMenu, new WinForms.ToolStripItem[]
            {
                _modeSmartHandsFreeItem,
                _modeWakeWordItem,
                _modePushToTalkItem
            });

            var layoutMenu = new WinForms.ToolStripMenuItem("Расположение и вид");
            _compactModeItem = new WinForms.ToolStripMenuItem("Компактная пилюля в покое", null, delegate { ToggleCompactMode(); });
            _anchorBottomCenterItem = new WinForms.ToolStripMenuItem("Снизу по центру", null, delegate { SetAnchorPreset(UserSettings.AnchorBottomCenter); });
            _anchorBottomRightItem = new WinForms.ToolStripMenuItem("Снизу справа", null, delegate { SetAnchorPreset(UserSettings.AnchorBottomRight); });
            _anchorBottomLeftItem = new WinForms.ToolStripMenuItem("Снизу слева", null, delegate { SetAnchorPreset(UserSettings.AnchorBottomLeft); });
            _anchorTopRightItem = new WinForms.ToolStripMenuItem("Сверху справа", null, delegate { SetAnchorPreset(UserSettings.AnchorTopRight); });
            _anchorTopCenterItem = new WinForms.ToolStripMenuItem("Сверху по центру", null, delegate { SetAnchorPreset(UserSettings.AnchorTopCenter); });
            _resetPositionItem = new WinForms.ToolStripMenuItem("Сбросить позицию", null, delegate { SetAnchorPreset(UserSettings.AnchorBottomCenter); });
            _clickThroughItem = new WinForms.ToolStripMenuItem("Пропускать клики в покое", null, delegate { ToggleClickThroughIdle(); });
            _excludeCaptureItem = new WinForms.ToolStripMenuItem("Скрыть с записи экрана", null, delegate { ToggleExcludeFromCapture(); });
            _screenOverlayItem = new WinForms.ToolStripMenuItem("Экранные подсказки", null, delegate { ToggleScreenOverlay(); });
            AddSubMenuItems(layoutMenu, new WinForms.ToolStripItem[]
            {
                _compactModeItem,
                new WinForms.ToolStripSeparator(),
                _anchorBottomCenterItem,
                _anchorBottomRightItem,
                _anchorBottomLeftItem,
                _anchorTopRightItem,
                _anchorTopCenterItem,
                _resetPositionItem,
                new WinForms.ToolStripSeparator(),
                _clickThroughItem,
                _excludeCaptureItem,
                _screenOverlayItem
            });

            var hotkeyMenu = new WinForms.ToolStripMenuItem("Горячая клавиша");
            _hkCtrlAltSpaceItem = new WinForms.ToolStripMenuItem("Микрофон: Ctrl + Alt + Space", null, delegate { SetMicHotkey(0x0003u, 0x20u); });
            _hkCtrlShiftSpaceItem = new WinForms.ToolStripMenuItem("Микрофон: Ctrl + Shift + Space", null, delegate { SetMicHotkey(0x0006u, 0x20u); });
            _hkAltSpaceItem = new WinForms.ToolStripMenuItem("Микрофон: Alt + Space", null, delegate { SetMicHotkey(0x0001u, 0x20u); });
            _hkCtrlAltMItem = new WinForms.ToolStripMenuItem("Микрофон: Ctrl + Alt + M", null, delegate { SetMicHotkey(0x0003u, 0x4Du); });
            _hkCtrlShiftDItem = new WinForms.ToolStripMenuItem("Микрофон: Ctrl + Shift + D", null, delegate { SetMicHotkey(0x0006u, 0x44u); });
            _typeHotkeyInfoItem = new WinForms.ToolStripMenuItem("Ввод текста: " + FormatHotkeyCombo(_settings.TypeHotkeyMods, _settings.TypeHotkeyVk)) { Enabled = false };
            _typeHkCtrlAltKItem = new WinForms.ToolStripMenuItem("Ввод текста: Ctrl + Alt + K", null, delegate { SetTypeHotkey(0x0003u, 0x4Bu); });
            _typeHkCtrlShiftKItem = new WinForms.ToolStripMenuItem("Ввод текста: Ctrl + Shift + K", null, delegate { SetTypeHotkey(0x0006u, 0x4Bu); });
            AddSubMenuItems(hotkeyMenu, new WinForms.ToolStripItem[]
            {
                _hkCtrlAltSpaceItem,
                _hkCtrlShiftSpaceItem,
                _hkAltSpaceItem,
                _hkCtrlAltMItem,
                _hkCtrlShiftDItem,
                new WinForms.ToolStripSeparator(),
                _typeHotkeyInfoItem,
                _typeHkCtrlAltKItem,
                _typeHkCtrlShiftKItem
            });

            var autoHideMenu = new WinForms.ToolStripMenuItem("Автоскрытие ответа");
            _autoHide8Item = new WinForms.ToolStripMenuItem("8 секунд", null, delegate { SetAnswerAutoHideSec(8); });
            _autoHide16Item = new WinForms.ToolStripMenuItem("16 секунд", null, delegate { SetAnswerAutoHideSec(16); });
            _autoHide30Item = new WinForms.ToolStripMenuItem("30 секунд", null, delegate { SetAnswerAutoHideSec(30); });
            _autoHide60Item = new WinForms.ToolStripMenuItem("60 секунд", null, delegate { SetAnswerAutoHideSec(60); });
            _autoHideNeverItem = new WinForms.ToolStripMenuItem("Не скрывать", null, delegate { SetAnswerAutoHideSec(0); });
            AddSubMenuItems(autoHideMenu, new WinForms.ToolStripItem[]
            {
                _autoHide8Item,
                _autoHide16Item,
                _autoHide30Item,
                _autoHide60Item,
                _autoHideNeverItem
            });

            var dialogTimeoutMenu = new WinForms.ToolStripMenuItem("Окно диалога");
            _dialogTimeout15Item = new WinForms.ToolStripMenuItem("15 секунд", null, delegate { SetDialogTimeoutSec(15); });
            _dialogTimeout30Item = new WinForms.ToolStripMenuItem("30 секунд", null, delegate { SetDialogTimeoutSec(30); });
            _dialogTimeout45Item = new WinForms.ToolStripMenuItem("45 секунд", null, delegate { SetDialogTimeoutSec(45); });
            _dialogTimeout60Item = new WinForms.ToolStripMenuItem("60 секунд", null, delegate { SetDialogTimeoutSec(60); });
            AddSubMenuItems(dialogTimeoutMenu, new WinForms.ToolStripItem[]
            {
                _dialogTimeout15Item,
                _dialogTimeout30Item,
                _dialogTimeout45Item,
                _dialogTimeout60Item
            });

            var modelMenu = new WinForms.ToolStripMenuItem("Модель ИИ");
            _modelSmartFastItem = new WinForms.ToolStripMenuItem("Умная и быстрая", null, delegate { SetModelTier(ModelTier.SmartFast); });
            _modelTurboItem = new WinForms.ToolStripMenuItem("Максимальная скорость", null, delegate { SetModelTier(ModelTier.TurboLite); });
            _modelDeepItem = new WinForms.ToolStripMenuItem("Глубокий анализ", null, delegate { SetModelTier(ModelTier.DeepSmart); });
            AddSubMenuItems(modelMenu, new WinForms.ToolStripItem[]
            {
                _modelSmartFastItem,
                _modelTurboItem,
                _modelDeepItem
            });

            _soundCuesItem = new WinForms.ToolStripMenuItem("Звуковые сигналы", null, delegate { ToggleSoundCues(); });

            var openLogItem = new WinForms.ToolStripMenuItem("Открыть журнал", null, delegate { OpenLog(); });
            var restartItem = new WinForms.ToolStripMenuItem("Перезапустить Skydive", null, delegate { SafeBeginInvoke(RestartApp); });
            var exitItem = new WinForms.ToolStripMenuItem("Выход", null, delegate { SafeBeginInvoke(ExitApp); });

            WinForms.ToolStripItem[] items = new WinForms.ToolStripItem[]
            {
                _statusItem,
                _apiCallsItem,
                new WinForms.ToolStripSeparator(),
                settingsHubItem,
                myPcAccountsItem,
                _installUpdateItem,
                checkUpdatesItem,
                new WinForms.ToolStripSeparator(),
                quickGuideItem,
                togglePanelItem,
                _listenItem,
                hideAnswerItem,
                clearHistoryItem,
                new WinForms.ToolStripSeparator(),
                listeningMenu,
                layoutMenu,
                hotkeyMenu,
                autoHideMenu,
                dialogTimeoutMenu,
                modelMenu,
                new WinForms.ToolStripSeparator(),
                _soundCuesItem,
                new WinForms.ToolStripSeparator(),
                openLogItem,
                restartItem,
                exitItem
            };

            for (int i = 0; i < items.Length; i++)
            {
                bool isReadout = (items[i] == _statusItem || items[i] == _apiCallsItem);
                items[i].ForeColor = isReadout
                    ? System.Drawing.Color.FromArgb(178, 184, 196)
                    : System.Drawing.Color.FromArgb(237, 238, 241);
                _menu.Items.Add(items[i]);
            }

            SyncInstallUpdateMenuItem();
            UpdateAllMenuChecks();
        }

        private void AddSubMenuItems(WinForms.ToolStripMenuItem parent, WinForms.ToolStripItem[] children)
        {
            var dropDown = parent.DropDown as WinForms.ToolStripDropDownMenu;
            if (dropDown != null)
            {
                dropDown.Renderer = new DarkTrayMenuRenderer();
                dropDown.ShowImageMargin = false;
                dropDown.ShowCheckMargin = true;
                dropDown.Font = _menuFont;
                dropDown.BackColor = System.Drawing.Color.FromArgb(21, 23, 27);
                dropDown.ForeColor = System.Drawing.Color.FromArgb(237, 238, 241);
            }
            for (int i = 0; i < children.Length; i++)
            {
                children[i].ForeColor = children[i].Enabled
                    ? System.Drawing.Color.FromArgb(237, 238, 241)
                    : System.Drawing.Color.FromArgb(178, 184, 196);
                parent.DropDownItems.Add(children[i]);
            }
        }

        private void ApplySettingsToCapsule()
        {
            _capsule.ApplySettings(
                _settings.CompactMode,
                _settings.AnchorPreset,
                _settings.CustomLeft,
                _settings.CustomTop,
                _settings.ClickThroughIdle,
                _settings.ExcludeFromCapture,
                _settings.HotkeyMods,
                _settings.HotkeyVk,
                _settings.TypeHotkeyMods,
                _settings.TypeHotkeyVk,
                _settings.AnswerAutoHideSec,
                _listeningMode);
            _capsule.SetAnchorPresetHint(_settings.AnchorPreset);
            _capsule.SetDialogTimeoutSeconds(_settings.DialogTimeoutSec);
        }

        private void UpdateAllMenuChecks()
        {
            if (!_menuPopulated) return;

            ModelTier active = _client.ActiveTier;
            _modelSmartFastItem.Checked = (active == ModelTier.SmartFast);
            _modelTurboItem.Checked = (active == ModelTier.TurboLite);
            _modelDeepItem.Checked = (active == ModelTier.DeepSmart);

            string mode = _listeningMode ?? UserSettings.ModeSmartHandsFree;
            _modeSmartHandsFreeItem.Checked = string.Equals(mode, UserSettings.ModeSmartHandsFree, StringComparison.OrdinalIgnoreCase);
            _modeWakeWordItem.Checked = string.Equals(mode, UserSettings.ModeWakeWord, StringComparison.OrdinalIgnoreCase);
            _modePushToTalkItem.Checked = string.Equals(mode, UserSettings.ModePushToTalk, StringComparison.OrdinalIgnoreCase);

            _compactModeItem.Checked = _settings.CompactMode;
            _anchorBottomCenterItem.Checked = string.Equals(_settings.AnchorPreset, UserSettings.AnchorBottomCenter, StringComparison.Ordinal);
            _anchorBottomRightItem.Checked = string.Equals(_settings.AnchorPreset, UserSettings.AnchorBottomRight, StringComparison.Ordinal);
            _anchorBottomLeftItem.Checked = string.Equals(_settings.AnchorPreset, UserSettings.AnchorBottomLeft, StringComparison.Ordinal);
            _anchorTopRightItem.Checked = string.Equals(_settings.AnchorPreset, UserSettings.AnchorTopRight, StringComparison.Ordinal);
            _anchorTopCenterItem.Checked = string.Equals(_settings.AnchorPreset, UserSettings.AnchorTopCenter, StringComparison.Ordinal);
            _resetPositionItem.Enabled = string.Equals(_settings.AnchorPreset, UserSettings.AnchorCustom, StringComparison.Ordinal);
            _clickThroughItem.Checked = _settings.ClickThroughIdle;
            _excludeCaptureItem.Checked = _settings.ExcludeFromCapture;
            _screenOverlayItem.Checked = _settings.EnableScreenOverlay;

            uint hkMods = _settings.HotkeyMods & 0x000Fu;
            uint hkVk = _settings.HotkeyVk;
            _hkCtrlAltSpaceItem.Checked = (hkMods == 0x0003u && hkVk == 0x20u);
            _hkCtrlShiftSpaceItem.Checked = (hkMods == 0x0006u && hkVk == 0x20u);
            _hkAltSpaceItem.Checked = (hkMods == 0x0001u && hkVk == 0x20u);
            _hkCtrlAltMItem.Checked = (hkMods == 0x0003u && hkVk == 0x4Du);
            _hkCtrlShiftDItem.Checked = (hkMods == 0x0006u && hkVk == 0x44u);

            uint thkMods = _settings.TypeHotkeyMods & 0x000Fu;
            uint thkVk = _settings.TypeHotkeyVk;
            _typeHkCtrlAltKItem.Checked = (thkMods == 0x0003u && thkVk == 0x4Bu);
            _typeHkCtrlShiftKItem.Checked = (thkMods == 0x0006u && thkVk == 0x4Bu);

            int autoHide = _settings.AnswerAutoHideSec;
            _autoHide8Item.Checked = (autoHide == 8);
            _autoHide16Item.Checked = (autoHide == 16);
            _autoHide30Item.Checked = (autoHide == 30);
            _autoHide60Item.Checked = (autoHide == 60);
            _autoHideNeverItem.Checked = (autoHide == 0);

            int dialogSec = _settings.DialogTimeoutSec;
            _dialogTimeout15Item.Checked = (dialogSec == 15);
            _dialogTimeout30Item.Checked = (dialogSec == 30);
            _dialogTimeout45Item.Checked = (dialogSec == 45);
            _dialogTimeout60Item.Checked = (dialogSec == 60);

            _soundCuesItem.Checked = _soundCuesEnabled;
        }

        private void SaveSettingsAsync()
        {
            UserSettings snapshot = CloneSettingsSnapshot();
            if (_client != null)
            {
                _client.ActiveSettings = snapshot;
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                lock (_settingsSaveLock)
                {
                    try { snapshot.Save(); } catch { }
                }
            });
        }

        private UserSettings CloneSettingsSnapshot()
        {
            var copy = new UserSettings();
            copy.SettingsVersion = _settings.SettingsVersion;
            copy.AnchorPreset = _settings.AnchorPreset;
            copy.CustomLeft = _settings.CustomLeft;
            copy.CustomTop = _settings.CustomTop;
            copy.CompactMode = _settings.CompactMode;
            copy.ListeningMode = _settings.ListeningMode;
            copy.ModelTier = _settings.ModelTier;
            copy.SoundCuesEnabled = _settings.SoundCuesEnabled;
            copy.ClickThroughIdle = _settings.ClickThroughIdle;
            copy.ExcludeFromCapture = _settings.ExcludeFromCapture;
            copy.HotkeyMods = _settings.HotkeyMods;
            copy.HotkeyVk = _settings.HotkeyVk;
            copy.TypeHotkeyMods = _settings.TypeHotkeyMods;
            copy.TypeHotkeyVk = _settings.TypeHotkeyVk;
            copy.AnswerAutoHideSec = _settings.AnswerAutoHideSec;
            copy.DialogTimeoutSec = _settings.DialogTimeoutSec;
            copy.OnboardingSeen = _settings.OnboardingSeen;
            copy.LocalAsrMode = _settings.LocalAsrMode;
            copy.LocalPythonPath = _settings.LocalPythonPath;
            copy.EnableLiveStreaming = _settings.EnableLiveStreaming;
            copy.EnableScreenOverlay = _settings.EnableScreenOverlay;
            copy.EnableLiveBrainWs = _settings.EnableLiveBrainWs;
            copy.ActiveProviderStrategy = _settings.ActiveProviderStrategy;
            copy.EnableClaudeCliBridge = _settings.EnableClaudeCliBridge;
            copy.EnableCodexCliBridge = _settings.EnableCodexCliBridge;
            copy.EnableAutoUpdateCheck = _settings.EnableAutoUpdateCheck;
            copy.UpdateManifestUrl = _settings.UpdateManifestUrl;
            copy.GitHubRepoSlug = _settings.GitHubRepoSlug;
            copy.PreferredSmartModel = _settings.PreferredSmartModel;
            copy.PreferredFastModel = _settings.PreferredFastModel;
            copy.PreferredClaudeCliModel = _settings.PreferredClaudeCliModel;
            copy.PreferredCodexCliModel = _settings.PreferredCodexCliModel;
            copy.EnablePersonalKnowledgeBase = _settings.EnablePersonalKnowledgeBase;
            copy.EnableSpeculativeLiveCapture = _settings.EnableSpeculativeLiveCapture;
            copy.EnableFastPathWindowFocus = _settings.EnableFastPathWindowFocus;
            return copy;
        }

        private void OnSpeechStarted()
        {
            if (_exiting || _disposed || _micPausedForSettingsDictation) return;

            Interlocked.Increment(ref _liveSpecUtteranceSeq);
            ulong now = NativeMethods.GetTickCount64();
            lock (_liveAsrLock)
            {
                _lastSpeechStartTickMs = now;
            }
            ExtendHeldIncompleteClauseOnSpeechActivity(now);

            SyncSoftVadPreFilter();
            SyncLiveStreamingRecorderFlag();
            if (_liveAsr != null && _liveAsr.IsEnabled && !_liveAsr.IsConnected && !_userMuted)
            {
                TryEnsureLiveAsrStartedThrottled();
            }

            // Freeze active dialog clock immediately on speech onset & keep recorder DialogActiveMode synced
            bool convOpen = SyncDialogStateAndRecorderMode();

            bool localAsrReady = (_localAsr != null && _localAsr.IsReady);
            bool isExplicitPtt = string.Equals(_listeningMode, UserSettings.ModePushToTalk, StringComparison.OrdinalIgnoreCase);
            if (!localAsrReady || isExplicitPtt || convOpen)
            {
                try { _client.PreWarmConnectionAsync(1); } catch { }
            }

            long prev = Interlocked.Read(ref _lastHeadphoneCheckTickMs);
            if (prev <= 0 || now < (ulong)prev || (now - (ulong)prev) >= 10000UL)
            {
                Interlocked.Exchange(ref _lastHeadphoneCheckTickMs, (long)now);
                ThreadPool.QueueUserWorkItem(delegate
                {
                    if (_exiting || _disposed) return;
                    try
                    {
                        bool hp = NativeMethods.IsHeadphonesRenderEndpoint();
                        _recorder.SetHeadphonesMode(hp);
                    }
                    catch { }
                });
            }
        }

        private void OnSpeechEnded()
        {
            if (_exiting || _disposed) return;
            ResetDictationPauseToleranceSafe();
            SyncDialogStateAndRecorderMode();
            SyncLiveStreamingRecorderFlag();

            bool liveConnected = (_liveAsr != null && _liveAsr.IsEnabled && _liveAsr.IsConnected && !_userMuted && !_micPausedForSettingsDictation);
            if (liveConnected)
            {
                try { _liveAsr.NotifySpeechEnded(); } catch { }
            }

            if (!_userMuted && !_micPausedForSettingsDictation && !_isTaskExecuting && !IsTaskRunning())
            {
                bool convOpen = IsConversationWindowOpen();
                bool isPtt = string.Equals(_listeningMode, UserSettings.ModePushToTalk, StringComparison.OrdinalIgnoreCase);
                bool isSmartHandsFree = string.Equals(_listeningMode, UserSettings.ModeSmartHandsFree, StringComparison.OrdinalIgnoreCase);
                bool activeSession = convOpen || isPtt || isSmartHandsFree || HasActiveIncompleteHold();

                if (liveConnected && (activeSession || _liveAsr.HasActivePartialSpeech))
                {
                    StartLiveSpeculativeCapture("speech_end");
                }
                else if (!liveConnected && activeSession)
                {
                    LocalAsrSidecar localSnap;
                    lock (_localAsrSwapLock)
                    {
                        localSnap = _localAsr;
                    }
                    if (localSnap != null && localSnap.IsVadReady)
                    {
                        StartLiveSpeculativeCapture("speech_end_local_asr");
                    }
                }
            }
        }

        private void SyncLiveStreamingRecorderFlag()
        {
            try
            {
                bool active = (_liveAsr != null && _liveAsr.IsEnabled && _liveAsr.IsConnected && !_userMuted);
                if (_recorder != null && _recorder.StreamingAsrActive != active)
                {
                    _recorder.StreamingAsrActive = active;
                }
            }
            catch { }
        }

        private void ResetDictationPauseToleranceSafe()
        {
            try
            {
                if (_recorder != null)
                {
                    _recorder.DictationPauseToleranceActive = false;
                }
            }
            catch { }
            try
            {
                if (_liveAsr != null)
                {
                    _liveAsr.DictationPauseToleranceActive = false;
                }
            }
            catch { }
        }

        private void StopLiveAsrSessionSafe()
        {
            CancelHeldWavFallback("stop_live_asr");
            ResetDictationPauseToleranceSafe();
            try
            {
                if (_recorder != null) _recorder.StreamingAsrActive = false;
            }
            catch { }
            try
            {
                if (_liveAsr != null) _liveAsr.StopSession();
            }
            catch { }
        }

        private void TryEnsureLiveAsrStartedThrottled()
        {
            if (_exiting || _disposed || _userMuted || _liveAsr == null || !_liveAsr.IsEnabled || _liveAsr.IsConnected)
            {
                return;
            }

            ulong now = NativeMethods.GetTickCount64();
            lock (_liveAsrLock)
            {
                if (_lastLiveAsrStartAttemptTickMs > 0UL &&
                    now >= _lastLiveAsrStartAttemptTickMs &&
                    (now - _lastLiveAsrStartAttemptTickMs) < LiveAsrReconnectThrottleMs)
                {
                    return;
                }
                _lastLiveAsrStartAttemptTickMs = now;
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                if (_exiting || _disposed || _userMuted || _liveAsr == null || !_liveAsr.IsEnabled || _liveAsr.IsConnected)
                {
                    return;
                }
                try
                {
                    string apiKey = ProviderVault.GetPrimaryGeminiKey();
                    if (string.IsNullOrEmpty(apiKey))
                    {
                        apiKey = GeminiClient.LoadApiKey();
                    }
                    if (!string.IsNullOrEmpty(apiKey))
                    {
                        _liveAsr.StartSessionAsync(apiKey);
                    }
                    else
                    {
                        PromoteLocalAsrToAutoWhisperIfNeeded("no_gemini_key_for_live_asr");
                    }
                }
                catch (Exception ex)
                {
                    TrayLogger.Log("LIVE_ASR_START_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                }
            });
        }

        private void OnRawPcmChunkCaptured(byte[] pcm16kMono, int lengthBytes, bool isSpeechChunk, bool isDialogOrTaskActive)
        {
            if (_exiting || _disposed || _userMuted || _micPausedForSettingsDictation || _liveAsr == null || !_liveAsr.IsEnabled)
            {
                return;
            }
            if (pcm16kMono == null || lengthBytes <= 0)
            {
                return;
            }

            bool connected = _liveAsr.IsConnected;
            if (_recorder.StreamingAsrActive != connected)
            {
                _recorder.StreamingAsrActive = connected;
            }

            if (!connected && (isSpeechChunk || isDialogOrTaskActive))
            {
                TryEnsureLiveAsrStartedThrottled();
            }

            // C2 FIX: ALWAYS forward PushPcmChunk even when !IsConnected so LiveStreamingAsr buffers
            // pre-roll speech and wakes immediately from idle close (_waitForSpeechBeforeReconnect).
            try
            {
                _liveAsr.PushPcmChunk(pcm16kMono, lengthBytes, isSpeechChunk);
            }
            catch (Exception ex)
            {
                TrayLogger.Log("LIVE_ASR_PUSH_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
            }
        }

        private void OnLiveAsrServerVadChanged(bool speechActive)
        {
            if (_exiting || _disposed) return;
            SyncLiveStreamingRecorderFlag();
            ulong now = NativeMethods.GetTickCount64();
            if (speechActive)
            {
                bool startedNewUtterance = false;
                lock (_liveAsrLock)
                {
                    _lastLiveServerVadActivityTickMs = now;
                    if (_lastSpeechStartTickMs == 0UL || now > _lastSpeechStartTickMs + 300UL)
                    {
                        _lastSpeechStartTickMs = now;
                        startedNewUtterance = true;
                    }
                }
                if (startedNewUtterance)
                {
                    Interlocked.Increment(ref _liveSpecUtteranceSeq);
                }
            }
            else
            {
                lock (_liveAsrLock)
                {
                    if (_lastLiveServerVadActivityTickMs > 0UL)
                    {
                        _lastLiveServerVadActivityTickMs = now;
                    }
                }
                if (!_userMuted && !_micPausedForSettingsDictation && !_isTaskExecuting && !IsTaskRunning())
                {
                    bool convOpen = IsConversationWindowOpen();
                    bool isPtt = string.Equals(_listeningMode, UserSettings.ModePushToTalk, StringComparison.OrdinalIgnoreCase);
                    bool isSmartHandsFree = string.Equals(_listeningMode, UserSettings.ModeSmartHandsFree, StringComparison.OrdinalIgnoreCase);
                    if (convOpen || isPtt || isSmartHandsFree || HasActiveIncompleteHold())
                    {
                        StartLiveSpeculativeCapture("server_vad_end");
                    }
                }
            }
        }

        private void StartLiveSpeculativeCapture(string triggerReason)
        {
            if (_exiting || _disposed || _userMuted || _micPausedForSettingsDictation || _isTaskExecuting || IsTaskRunning())
            {
                return;
            }
            if (_settings == null || !_settings.EnableSpeculativeLiveCapture)
            {
                return;
            }

            bool hasLiveAsr = (_liveAsr != null && _liveAsr.IsEnabled);
            bool hasLocalAsr = false;
            if (!hasLiveAsr)
            {
                LocalAsrSidecar localSnap;
                lock (_localAsrSwapLock)
                {
                    localSnap = _localAsr;
                }
                hasLocalAsr = (localSnap != null && localSnap.IsVadReady);
            }
            if (!hasLiveAsr && !hasLocalAsr)
            {
                return;
            }

            ulong now = NativeMethods.GetTickCount64();
            long currentUttSeq = Interlocked.Read(ref _liveSpecUtteranceSeq);
            ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
            IntPtr targetHwnd = ScreenAndUia.LastExternalHwnd;

            bool startedNew = false;

            lock (_liveSpecCaptureLock)
            {
                if (_exiting || _disposed || _isTaskExecuting)
                {
                    return;
                }

                // R1 S8: Trigger at most ONCE per utterance for the same targetHwnd within TTL
                // (never re-trigger repeatedly while speaking, nor duplicate between speech_end & server_vad_end).
                if (_liveSpecCaptureTask != null && _liveSpecCaptureTickMs > 0UL && now >= _liveSpecCaptureTickMs)
                {
                    ulong age = now - _liveSpecCaptureTickMs;
                    if (_liveSpecCapturedUtteranceSeq == currentUttSeq &&
                        _liveSpecCaptureHwnd == targetHwnd &&
                        !_liveSpecCaptureTask.IsFaulted &&
                        !_liveSpecCaptureTask.IsCanceled &&
                        age <= LiveSpecCaptureTtlMs)
                    {
                        return;
                    }
                    if (!_liveSpecCaptureTask.IsCompleted && age < LiveSpecCaptureTtlMs && _liveSpecCaptureHwnd == targetHwnd)
                    {
                        return;
                    }
                }

                if (_liveSpecCaptureCts != null)
                {
                    try { _liveSpecCaptureCts.Cancel(); } catch { }
                    _liveSpecCaptureCts = null;
                }

                CancellationTokenSource newCts = new CancellationTokenSource();
                CancellationToken specToken = newCts.Token;
                CancellationTokenSource ownedCts = newCts;
                IntPtr capturedHwnd = targetHwnd;

                _liveSpecCaptureCts = newCts;
                _liveSpecCaptureTickMs = now;
                _liveSpecCaptureHwnd = capturedHwnd;
                _liveSpecCapturedUtteranceSeq = currentUttSeq;
                _liveSpecCaptureTask = Task.Factory.StartNew<ScreenContext>(delegate
                {
                    try
                    {
                        if (specToken.IsCancellationRequested || _exiting || _disposed)
                        {
                            return null;
                        }
                        return SkydiveEngine.CaptureScreenContextForSpec(capturedHwnd, specToken);
                    }
                    catch (OperationCanceledException)
                    {
                        return null;
                    }
                    catch (Exception ex)
                    {
                        TrayLogger.Log("LIVE_SPEC_CAPTURE_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                        return null;
                    }
                    finally
                    {
                        lock (_liveSpecCaptureLock)
                        {
                            if (object.ReferenceEquals(_liveSpecCaptureCts, ownedCts))
                            {
                                _liveSpecCaptureCts = null;
                            }
                        }
                        try { ownedCts.Dispose(); } catch { }
                    }
                }, CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default);
                startedNew = true;
            }

            if (startedNew)
            {
                TrayLogger.Log(string.Format(
                    "LIVE_SPEC_CAPTURE_STARTED reason={0} hwnd={1} utt={2}",
                    triggerReason ?? "unknown",
                    targetHwnd.ToInt64(),
                    currentUttSeq));
            }
        }

        private bool TryTakeFreshLiveSpeculativeCapture(
            IntPtr expectedHwnd,
            out Task<ScreenContext> captureTask,
            out ulong startedTickMs)
        {
            captureTask = null;
            startedTickMs = 0UL;
            ulong now = NativeMethods.GetTickCount64();

            lock (_liveSpecCaptureLock)
            {
                if (_liveSpecCaptureTask == null || _liveSpecCaptureTickMs == 0UL)
                {
                    return false;
                }

                bool fresh = (now >= _liveSpecCaptureTickMs) && ((now - _liveSpecCaptureTickMs) <= LiveSpecCaptureTtlMs);
                bool validState = !_liveSpecCaptureTask.IsCanceled && !_liveSpecCaptureTask.IsFaulted;
                bool hwndCompatible = (expectedHwnd == IntPtr.Zero) || (_liveSpecCaptureHwnd == IntPtr.Zero) || (expectedHwnd == _liveSpecCaptureHwnd);

                if (fresh && validState && hwndCompatible)
                {
                    captureTask = _liveSpecCaptureTask;
                    startedTickMs = _liveSpecCaptureTickMs;
                    _liveSpecCaptureTask = null;
                    _liveSpecCaptureCts = null;
                    _liveSpecCaptureTickMs = 0UL;
                    _liveSpecCaptureHwnd = IntPtr.Zero;
                    return true;
                }

                if (_liveSpecCaptureCts != null)
                {
                    try { _liveSpecCaptureCts.Cancel(); } catch { }
                    _liveSpecCaptureCts = null;
                }
                _liveSpecCaptureTask = null;
                _liveSpecCaptureTickMs = 0UL;
                _liveSpecCaptureHwnd = IntPtr.Zero;
            }

            return false;
        }

        private void CancelLiveSpeculativeCapture(string reason)
        {
            bool cancelledAny = false;
            lock (_liveSpecCaptureLock)
            {
                if (_liveSpecCaptureCts != null)
                {
                    try { _liveSpecCaptureCts.Cancel(); } catch { }
                    _liveSpecCaptureCts = null;
                    cancelledAny = true;
                }
                _liveSpecCaptureTask = null;
                _liveSpecCaptureTickMs = 0UL;
                _liveSpecCaptureHwnd = IntPtr.Zero;
            }
            if (cancelledAny)
            {
                TrayLogger.Log("LIVE_SPEC_CAPTURE_CANCELLED reason=" + (reason ?? "unknown"));
            }
        }

        private void TriggerSpeculativePreWarmCapture()
        {
            if (_exiting || _disposed || _isTaskExecuting) return;

            ulong now = NativeMethods.GetTickCount64();
            lock (_liveAsrLock)
            {
                if (_lastSpecPreWarmTickMs > 0UL &&
                    now >= _lastSpecPreWarmTickMs &&
                    (now - _lastSpecPreWarmTickMs) < LiveAsrSpecPreWarmThrottleMs)
                {
                    return;
                }
                _lastSpecPreWarmTickMs = now;
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                if (_exiting || _disposed || _isTaskExecuting) return;
                try
                {
                    ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
                    ScreenAndUia.WarmUpOcrAsync();
                    ScreenAndUia.GetForegroundProcessAndTitle();
                    ScreenAndUia.GetTaskbarAppsSummary(180);
                    _client.PreWarmConnectionAsync(1);
                }
                catch { }
            });
        }

        private void MarkLiveControlActed(ulong nowTickMs)
        {
            HeldWavFallback toCancel;
            PendingInterimStop stopToCancel;
            lock (_liveAsrLock)
            {
                _lastLiveControlTickMs = nowTickMs;
                _lastLiveControlConsumedByWav = false;
                _lastLivePartialTickMs = 0UL;
                _lastLiveServerVadActivityTickMs = 0UL;
                toCancel = _heldWavFallback;
                _heldWavFallback = null;
                stopToCancel = _pendingInterimStop;
                _pendingInterimStop = null;
            }
            DisposeCancelledHeldWav(toCancel, "live_control");
            DisposeCancelledInterimStop(stopToCancel);
        }

        private void MarkLiveUtteranceDispatched(ulong nowTickMs)
        {
            HeldWavFallback toCancel;
            PendingInterimStop stopToCancel;
            lock (_liveAsrLock)
            {
                _lastLiveFinalTickMs = nowTickMs;
                _lastLiveFinalConsumedByWav = false;
                _lastLivePartialTickMs = 0UL;
                _lastLiveServerVadActivityTickMs = 0UL;
                toCancel = _heldWavFallback;
                _heldWavFallback = null;
                stopToCancel = _pendingInterimStop;
                _pendingInterimStop = null;
            }
            DisposeCancelledHeldWav(toCancel, "live_final");
            DisposeCancelledInterimStop(stopToCancel);
        }

        private void CancelPendingInterimStop(string reason)
        {
            PendingInterimStop toCancel;
            lock (_liveAsrLock)
            {
                toCancel = _pendingInterimStop;
                _pendingInterimStop = null;
            }
            if (DisposeCancelledInterimStop(toCancel))
            {
                TrayLogger.Log("LIVE_INTERIM_STOP_DEBOUNCE_CANCELLED reason=" + (reason ?? "unknown"));
            }
        }

        private static bool DisposeCancelledInterimStop(PendingInterimStop stop)
        {
            if (stop == null) return false;
            if (Interlocked.Exchange(ref stop.Completed, 1) == 0)
            {
                try { if (stop.Timer != null) stop.Timer.Dispose(); } catch { }
                return true;
            }
            return false;
        }

        private bool HasRecentLivePartial(ulong nowTickMs, ulong wavStartTickMs)
        {
            bool liveActive = (_liveAsr != null && _liveAsr.IsEnabled && _liveAsr.IsConnected && _liveAsr.HasActivePartialSpeech);
            if (liveActive) return true;
            lock (_liveAsrLock)
            {
                if (_lastLivePartialTickMs == 0UL || nowTickMs < _lastLivePartialTickMs) return false;
                if ((nowTickMs - _lastLivePartialTickMs) > LiveAsrPartialRecencyWindowMs) return false;
                if (wavStartTickMs > 300UL && _lastLivePartialTickMs < (wavStartTickMs - 300UL)) return false;
                return true;
            }
        }

        private bool HasRecentServerActivityStart(ulong nowTickMs, ulong wavStartTickMs)
        {
            if (_liveAsr != null && _liveAsr.IsEnabled && _liveAsr.IsConnected && _liveAsr.HasServerActivityStartForCurrentUtterance)
            {
                return true;
            }
            lock (_liveAsrLock)
            {
                if (_lastLiveServerVadActivityTickMs == 0UL || nowTickMs < _lastLiveServerVadActivityTickMs) return false;
                if ((nowTickMs - _lastLiveServerVadActivityTickMs) > LiveAsrPartialRecencyWindowMs) return false;
                if (wavStartTickMs > 300UL && _lastLiveServerVadActivityTickMs < (wavStartTickMs - 300UL)) return false;
                return true;
            }
        }

        private void CancelHeldWavFallback(string reason)
        {
            HeldWavFallback toCancel;
            lock (_liveAsrLock)
            {
                toCancel = _heldWavFallback;
                _heldWavFallback = null;
            }
            DisposeCancelledHeldWav(toCancel, reason);
        }

        private static void DisposeCancelledHeldWav(HeldWavFallback held, string reason)
        {
            if (held == null) return;
            if (Interlocked.Exchange(ref held.Completed, 1) == 0)
            {
                try { if (held.Timer != null) held.Timer.Dispose(); } catch { }
                TrayLogger.Log(string.Format(
                    "WAV_GRACE_CANCELLED reason={0} wav_bytes={1}",
                    reason ?? "unknown",
                    held.WavBytes != null ? held.WavBytes.Length : 0));
            }
        }

        private void HoldWavForLiveAsrGrace(byte[] wavBytes, RecordedUtteranceMeta safeMeta, bool isExplicitPtt)
        {
            ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
            IntPtr capturedHwnd = ScreenAndUia.LastExternalHwnd;

            var item = new HeldWavFallback
            {
                WavBytes = wavBytes,
                Meta = safeMeta,
                IsExplicitPtt = isExplicitPtt,
                TargetHwnd = capturedHwnd,
                Completed = 0
            };

            var timer = new System.Threading.Timer(OnHeldWavGraceTimerFired, item, Timeout.Infinite, Timeout.Infinite);
            item.Timer = timer;

            HeldWavFallback prev = null;
            bool alreadyHandledByLive = false;
            ulong now = NativeMethods.GetTickCount64();
            ulong wavStart = (safeMeta != null) ? safeMeta.StartTickMs : 0UL;
            ulong wavEnd = (safeMeta != null) ? safeMeta.EndTickMs : now;

            lock (_liveAsrLock)
            {
                if (ShouldDeduplicateLiveVsWav(_lastLiveFinalTickMs, wavStart, wavEnd, now, _lastLiveFinalConsumedByWav))
                {
                    _lastLiveFinalConsumedByWav = true;
                    alreadyHandledByLive = true;
                }
                else if (ShouldDeduplicateLiveVsWav(_lastLiveControlTickMs, wavStart, wavEnd, now, _lastLiveControlConsumedByWav))
                {
                    _lastLiveControlConsumedByWav = true;
                    alreadyHandledByLive = true;
                }
                else
                {
                    prev = _heldWavFallback;
                    _heldWavFallback = item;
                }
            }

            if (alreadyHandledByLive)
            {
                Interlocked.Exchange(ref item.Completed, 1);
                try { timer.Dispose(); } catch { }
                TrayLogger.Log("WAV_DEDUP_LIVE_ASR wav_bytes=" + wavBytes.Length + " voiced_ms=" + safeMeta.VoicedMs);
                return;
            }

            // If an older WAV was still pending when a new utterance arrived:
            // while LiveStreamingAsr is connected & actively streaming partial speech, coalesce into the new held item
            // instead of firing a premature REST ASR call on a sentence shard!
            if (prev != null && Interlocked.Exchange(ref prev.Completed, 1) == 0)
            {
                try { if (prev.Timer != null) prev.Timer.Dispose(); } catch { }
                bool liveActivePartial = (_liveAsr != null && _liveAsr.IsEnabled && _liveAsr.IsConnected && _liveAsr.HasActivePartialSpeech);
                if (liveActivePartial && !TryConsumeWavDuplicateOfLiveAsr(prev.Meta))
                {
                    byte[] mergedHeld = CoalesceWavClips(prev.WavBytes, item.WavBytes, AsrCoalesceSilenceMs, AsrCoalesceMaxPcmBytes);
                    if (mergedHeld != null)
                    {
                        item.WavBytes = mergedHeld;
                        if (prev.Meta != null && item.Meta != null)
                        {
                            item.Meta.VoicedMs += prev.Meta.VoicedMs;
                            if (prev.Meta.StartTickMs > 0UL && (item.Meta.StartTickMs == 0UL || prev.Meta.StartTickMs < item.Meta.StartTickMs))
                            {
                                item.Meta.StartTickMs = prev.Meta.StartTickMs;
                            }
                            if (prev.Meta.PeakBandRms > item.Meta.PeakBandRms)
                            {
                                item.Meta.PeakBandRms = prev.Meta.PeakBandRms;
                            }
                        }
                        TrayLogger.Log("WAV_GRACE_COALESCED_ACTIVE_PARTIAL wav_bytes=" + item.WavBytes.Length);
                    }
                }
                else
                {
                    HeldWavFallback flushPrev = prev;
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        if (_exiting || _disposed || _userMuted) return;
                        if (TryConsumeWavDuplicateOfLiveAsr(flushPrev.Meta)) return;
                        DispatchWavUtteranceNow(flushPrev.WavBytes, flushPrev.Meta, flushPrev.IsExplicitPtt, flushPrev.TargetHwnd);
                    });
                }
            }

            if (Interlocked.CompareExchange(ref item.Completed, 0, 0) == 0)
            {
                if (HasActiveIncompleteHold())
                {
                    ExtendHeldIncompleteClauseOnSpeechActivity(now);
                }
                bool hasActiveLivePartial = HasRecentLivePartial(now, wavStart);
                bool hasServerActivityStart = hasActiveLivePartial || HasRecentServerActivityStart(now, wavStart);
                int graceMs = ComputeAdaptiveWavGraceMs(hasActiveLivePartial, hasServerActivityStart);
                item.InitialGraceMs = graceMs;
                try
                {
                    timer.Change(graceMs, Timeout.Infinite);
                    TrayLogger.Log(string.Format(
                        "WAV_GRACE_HOLD ms={0} active_partial={1} server_vad={2} wav_bytes={3}",
                        graceMs,
                        hasActiveLivePartial,
                        hasServerActivityStart,
                        item.WavBytes.Length));
                }
                catch
                {
                    if (Interlocked.Exchange(ref item.Completed, 1) == 0)
                    {
                        try { timer.Dispose(); } catch { }
                        DispatchWavUtteranceNow(item.WavBytes, item.Meta, isExplicitPtt, capturedHwnd);
                    }
                }
            }
        }

        private void OnHeldWavGraceTimerFired(object state)
        {
            var item = state as HeldWavFallback;
            if (item == null) return;
            if (Interlocked.CompareExchange(ref item.Completed, 0, 0) != 0) return;

            // v11 S20(1): While LiveStreamingAsr is connected and actively receiving partial speech,
            // hold/defer WAV fallback cleanly so Live final finishes without wasted REST ASR calls!
            bool liveConnected = (_liveAsr != null && _liveAsr.IsEnabled && _liveAsr.IsConnected);
            bool hasActivePartial = (liveConnected && _liveAsr.HasActivePartialSpeech);

            lock (_liveAsrLock)
            {
                if (!object.ReferenceEquals(_heldWavFallback, item)) return;
                if (Interlocked.CompareExchange(ref item.Completed, 0, 0) != 0) return;

                if (!_exiting && !_disposed &&
                    ShouldDeferWavFallbackForLivePartial(liveConnected, hasActivePartial, item.DeferredMs))
                {
                    item.DeferredMs += LiveAsrActivePartialDeferStepMs;
                    try
                    {
                        if (item.Timer != null)
                        {
                            item.Timer.Change(LiveAsrActivePartialDeferStepMs, Timeout.Infinite);
                            TrayLogger.Log(string.Format(
                                "WAV_GRACE_DEFERRED_ACTIVE_PARTIAL deferred_ms={0} wav_bytes={1}",
                                item.DeferredMs,
                                item.WavBytes != null ? item.WavBytes.Length : 0));
                            return;
                        }
                    }
                    catch { }
                }

                if (Interlocked.Exchange(ref item.Completed, 1) != 0) return;
                _heldWavFallback = null;
            }

            try { if (item.Timer != null) item.Timer.Dispose(); } catch { }

            if (_exiting || _disposed) return;
            if (_userMuted && !item.IsExplicitPtt) return;

            if (TryConsumeWavDuplicateOfLiveAsr(item.Meta))
            {
                TrayLogger.Log("WAV_DEDUP_LIVE_ASR_AFTER_GRACE wav_bytes=" + (item.WavBytes != null ? item.WavBytes.Length : 0));
                return;
            }

            TrayLogger.Log(string.Format(
                "WAV_GRACE_FALLBACK_DISPATCH grace_ms={0} deferred_ms={1} wav_bytes={2}",
                item.InitialGraceMs > 0 ? item.InitialGraceMs : LiveAsrWavGraceMs,
                item.DeferredMs,
                item.WavBytes != null ? item.WavBytes.Length : 0));
            DispatchWavUtteranceNow(item.WavBytes, item.Meta, item.IsExplicitPtt, item.TargetHwnd);
        }

        private bool TryConsumeWavDuplicateOfLiveAsr(RecordedUtteranceMeta safeMeta)
        {
            ulong now = NativeMethods.GetTickCount64();
            ulong wavStart = (safeMeta != null) ? safeMeta.StartTickMs : 0UL;
            ulong wavEnd = (safeMeta != null) ? safeMeta.EndTickMs : now;

            lock (_liveAsrLock)
            {
                if (ShouldDeduplicateLiveVsWav(_lastLiveFinalTickMs, wavStart, wavEnd, now, _lastLiveFinalConsumedByWav))
                {
                    _lastLiveFinalConsumedByWav = true;
                    return true;
                }
                if (ShouldDeduplicateLiveVsWav(_lastLiveControlTickMs, wavStart, wavEnd, now, _lastLiveControlConsumedByWav))
                {
                    _lastLiveControlConsumedByWav = true;
                    return true;
                }
            }
            return false;
        }

        private void RecordWavUtteranceDispatched()
        {
            ulong now = NativeMethods.GetTickCount64();
            lock (_liveAsrLock)
            {
                _lastWavDispatchTickMs = now;
                _lastWavConsumedByLive = false;
            }
        }

        private bool TryConsumeLateLiveFinalDuplicate(ulong nowTickMs)
        {
            lock (_liveAsrLock)
            {
                if (_lastLiveControlTickMs > 0UL &&
                    nowTickMs >= _lastLiveControlTickMs &&
                    (nowTickMs - _lastLiveControlTickMs) <= 1800UL &&
                    _lastSpeechStartTickMs <= _lastLiveControlTickMs)
                {
                    return true;
                }

                if (ShouldSuppressLateLiveFinalAfterWav(_lastWavDispatchTickMs, _lastSpeechStartTickMs, nowTickMs, _lastWavConsumedByLive))
                {
                    _lastWavConsumedByLive = true;
                    return true;
                }
            }
            return false;
        }

        private void OnLiveAsrInterimTranscript(string partial)
        {
            if (_exiting || _disposed || _userMuted || _micPausedForSettingsDictation) return;

            SyncLiveStreamingRecorderFlag();
            string text = (partial ?? "").Trim();
            if (string.IsNullOrEmpty(text))
            {
                ResetDictationPauseToleranceSafe();
                SafeBeginInvoke(delegate
                {
                    if (!_exiting && !_disposed) _capsule.SetLivePartialTranscript("");
                });
                return;
            }

            if (VoicePolicy.IsPromptEchoOrTimestampHallucination(text))
            {
                return;
            }

            bool dictationPauseTol = VoicePolicy.LooksLikeDictationOrIncompleteThoughtPause(text);
            try
            {
                if (_recorder != null)
                {
                    _recorder.DictationPauseToleranceActive = dictationPauseTol;
                }
            }
            catch { }
            try
            {
                if (_liveAsr != null)
                {
                    _liveAsr.DictationPauseToleranceActive = dictationPauseTol;
                }
            }
            catch { }

            ulong now = NativeMethods.GetTickCount64();
            lock (_liveAsrLock)
            {
                _lastLivePartialTickMs = now;
            }
            bool readingActive = DesktopOps.IsReadingScrollActive;
            bool taskActive = _isTaskExecuting || IsTaskRunning();

            // (a) Active reading-scroll or active task -> instant (<150ms) scroll control or 250ms-debounced Stop!
            if (readingActive)
            {
                string scrollText = text;
                string strippedScroll;
                if (VoicePolicy.TryStripWakeWord(scrollText, out strippedScroll) && !string.IsNullOrWhiteSpace(strippedScroll))
                {
                    scrollText = strippedScroll.Trim();
                }
                string trailingCheck;
                bool hasTrailing = VoicePolicy.TrySplitStopAndCommand(scrollText, out trailingCheck) && !string.IsNullOrWhiteSpace(trailingCheck);
                string scrollAct;
                if (!hasTrailing && VoicePolicy.TryParseLiveScrollControl(scrollText, out scrollAct))
                {
                    // S2-3: Bare interim "Стоп" during reading scroll must go through the 250ms compound-stop
                    // debounce (instead of firing ControlReadingScroll("stop") + MarkLiveControlActed immediately)
                    // so compound "Стоп, <команда>" never drops its trailing command!
                    if (string.Equals(scrollAct, "stop", StringComparison.OrdinalIgnoreCase) || VoicePolicy.IsStopCommand(scrollText))
                    {
                        int stopTaskGen = CurrentTaskGen();
                        bool speechOngoing = (_recorder != null && _recorder.IsSpeechActive) ||
                                             (_liveAsr != null && _liveAsr.IsEnabled && _liveAsr.IsConnected && _liveAsr.HasServerActivityStartForCurrentUtterance);
                        if (ShouldDeferInterimStopForCompoundSpeech(scrollText, speechOngoing, 0UL))
                        {
                            ScheduleDebouncedInterimStop(scrollText, stopTaskGen);
                            return;
                        }
                        ExecuteLiveInterimInstantStop(scrollText, stopTaskGen, now);
                        return;
                    }

                    CancelPendingInterimStop("interim_scroll_ctrl");
                    bool duplicateScroll = false;
                    lock (_liveAsrLock)
                    {
                        if (string.Equals(_lastInterimScrollAct, scrollAct, StringComparison.OrdinalIgnoreCase) &&
                            _lastInterimScrollTickMs > 0UL &&
                            now >= _lastInterimScrollTickMs &&
                            (now - _lastInterimScrollTickMs) < LiveInterimScrollDedupMs)
                        {
                            duplicateScroll = true;
                        }
                        else
                        {
                            _lastInterimScrollAct = scrollAct;
                            _lastInterimScrollTickMs = now;
                        }
                    }

                    if (!duplicateScroll)
                    {
                        string ctrlRes = DesktopOps.ControlReadingScroll(scrollAct);
                        MarkLiveControlActed(now);
                        string pulseLabel = FormatScrollControlPulseLabel(scrollAct, text);
                        TrayLogger.Log(string.Format(
                            "LIVE_INTERIM_SCROLL_CTRL action={0} res={1} text={2}",
                            scrollAct,
                            ctrlRes ?? "",
                            SecurityPolicy.ScrubSpokenCredentialsForLog(text)));
                        SafeBeginInvoke(delegate
                        {
                            if (_exiting || _disposed) return;
                            _capsule.SetLivePartialTranscript("");
                            _capsule.ShowSteeringPulse(pulseLabel);
                        });
                    }
                    return;
                }
                if (hasTrailing || !VoicePolicy.IsStopCommand(scrollText))
                {
                    CancelPendingInterimStop("interim_continued");
                }
            }

            if (taskActive)
            {
                string trailingCheck;
                bool hasTrailing = VoicePolicy.TrySplitStopAndCommand(text, out trailingCheck) && !string.IsNullOrWhiteSpace(trailingCheck);
                if (!hasTrailing && VoicePolicy.IsStopCommand(text))
                {
                    int stopTaskGen = CurrentTaskGen();
                    bool speechOngoing = (_recorder != null && _recorder.IsSpeechActive) ||
                                         (_liveAsr != null && _liveAsr.IsEnabled && _liveAsr.IsConnected && _liveAsr.HasServerActivityStartForCurrentUtterance);
                    if (ShouldDeferInterimStopForCompoundSpeech(text, speechOngoing, 0UL))
                    {
                        ScheduleDebouncedInterimStop(text, stopTaskGen);
                        return;
                    }
                    ExecuteLiveInterimInstantStop(text, stopTaskGen, now);
                    return;
                }
                // S9: Speech continued beyond bare "стоп" (e.g. compound "Стоп, не в этот чат...") -> cancel debounce!
                CancelPendingInterimStop("interim_continued");
            }

            // (b) Idle / dialog open (or wake word / PTT / SmartHandsFree): show calm live partial + speculatively pre-warm capture!
            if (!taskActive)
            {
                ExtendHeldIncompleteClauseOnSpeechActivity(now);
                bool convOpen = IsConversationWindowOpen();
                bool isPtt = string.Equals(_listeningMode, UserSettings.ModePushToTalk, StringComparison.OrdinalIgnoreCase);
                bool isSmartHandsFree = string.Equals(_listeningMode, UserSettings.ModeSmartHandsFree, StringComparison.OrdinalIgnoreCase);
                string wakeStripped;
                bool hasWake = VoicePolicy.TryStripWakeWord(text, out wakeStripped);

                if (isPtt || isSmartHandsFree || convOpen || hasWake || HasActiveIncompleteHold())
                {
                    string displayPartial = (hasWake && !string.IsNullOrWhiteSpace(wakeStripped)) ? wakeStripped.Trim() : text;
                    SafeBeginInvoke(delegate
                    {
                        if (_exiting || _disposed || _isTaskExecuting) return;
                        _capsule.SetLivePartialTranscript(displayPartial);
                    });

                    if (displayPartial.Length >= 4)
                    {
                        TriggerSpeculativePreWarmCapture();
                    }
                }
            }
        }

        private void ScheduleDebouncedInterimStop(string stopText, int taskGen)
        {
            PendingInterimStop alreadyArmed = null;
            lock (_liveAsrLock)
            {
                if (_pendingInterimStop != null &&
                    _pendingInterimStop.TaskGen == taskGen &&
                    Interlocked.CompareExchange(ref _pendingInterimStop.Completed, 0, 0) == 0)
                {
                    alreadyArmed = _pendingInterimStop;
                }
            }
            if (alreadyArmed != null)
            {
                return;
            }

            var item = new PendingInterimStop
            {
                Text = stopText,
                TaskGen = taskGen,
                Completed = 0
            };
            var timer = new System.Threading.Timer(OnPendingInterimStopTimerFired, item, Timeout.Infinite, Timeout.Infinite);
            item.Timer = timer;

            PendingInterimStop oldItem = null;
            bool aborted = false;
            lock (_liveAsrLock)
            {
                if (_exiting || _disposed)
                {
                    aborted = true;
                }
                else
                {
                    oldItem = _pendingInterimStop;
                    _pendingInterimStop = item;
                }
            }

            if (aborted)
            {
                Interlocked.Exchange(ref item.Completed, 1);
                try { timer.Dispose(); } catch { }
                return;
            }

            DisposeCancelledInterimStop(oldItem);

            if (Interlocked.CompareExchange(ref item.Completed, 0, 0) == 0)
            {
                try
                {
                    timer.Change(LiveInterimStopDebounceMs, Timeout.Infinite);
                    TrayLogger.Log(string.Format(
                        "LIVE_INTERIM_STOP_DEBOUNCED ms={0} text={1}",
                        LiveInterimStopDebounceMs,
                        SecurityPolicy.ScrubSpokenCredentialsForLog(stopText)));
                }
                catch
                {
                    if (Interlocked.Exchange(ref item.Completed, 1) == 0)
                    {
                        try { timer.Dispose(); } catch { }
                        ExecuteLiveInterimInstantStop(item.Text, item.TaskGen, NativeMethods.GetTickCount64());
                    }
                }
            }
        }

        private void OnPendingInterimStopTimerFired(object state)
        {
            var item = state as PendingInterimStop;
            if (item == null) return;
            lock (_liveAsrLock)
            {
                if (!object.ReferenceEquals(_pendingInterimStop, item)) return;
                if (Interlocked.Exchange(ref item.Completed, 1) != 0) return;
                _pendingInterimStop = null;
            }
            try { if (item.Timer != null) item.Timer.Dispose(); } catch { }

            if (_exiting || _disposed || _userMuted) return;
            ExecuteLiveInterimInstantStop(item.Text, item.TaskGen, NativeMethods.GetTickCount64());
        }

        private void ExecuteLiveInterimInstantStop(string text, int expectedTaskGen, ulong now)
        {
            if (_exiting || _disposed || _userMuted) return;

            bool readingActive = DesktopOps.IsReadingScrollActive;
            bool taskActive = _isTaskExecuting || IsTaskRunning();
            if (!readingActive && !taskActive) return;

            bool canCancelTask = taskActive && (expectedTaskGen == CurrentTaskGen());
            if (!readingActive && !canCancelTask) return;

            if (canCancelTask)
            {
                string interruptedActive = _activeCommandText ?? "";
                if (!string.IsNullOrWhiteSpace(interruptedActive))
                {
                    RecordEngineVoiceTurnSafe("interrupted_task", interruptedActive, "live_interim_stop");
                }
            }
            if (readingActive)
            {
                try { DesktopOps.ControlReadingScroll("stop"); } catch { }
            }
            if (canCancelTask)
            {
                try { _engine.ClearActiveMission(); } catch { }
                CancelWorkTokenOnly();
            }
            try { ScreenOverlayHost.HideReadingHud(); } catch { }
            _recorder.FastBargeInMode = false;
            ResetDictationPauseToleranceSafe();

            // S2-3: Skip MarkLiveControlActed while speech is still ongoing so a compound
            // "Стоп, <команда>" final arriving after the 250ms debounce is never dropped by dedup.
            bool speechStillOngoing = (_recorder != null && _recorder.IsSpeechActive) ||
                                      (_liveAsr != null && _liveAsr.IsEnabled && _liveAsr.IsConnected && _liveAsr.HasServerActivityStartForCurrentUtterance);
            if (!speechStillOngoing)
            {
                MarkLiveControlActed(now);
            }

            TrayLogger.Log(string.Format(
                "LIVE_INTERIM_INSTANT_STOP reading={0} task={1} speech_ongoing={2} text={3}",
                readingActive,
                canCancelTask,
                speechStillOngoing,
                SecurityPolicy.ScrubSpokenCredentialsForLog(text)));
            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                if (canCancelTask)
                {
                    _activeCommandText = "";
                    _capsule.SetMissionProgress("", false);
                    _capsule.ClearLiveActivityIfNotAwaiting(false);
                }
                _capsule.SetLivePartialTranscript("");
                _capsule.SetRecognizingPulse(false);
                if (readingActive && !canCancelTask)
                {
                    _capsule.ShowSteeringPulse(FormatScrollControlPulseLabel("stop", text));
                    return;
                }
                if (_handsFreeEnabled && !_userMuted && _recorder.IsRecording)
                {
                    UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                }
                else
                {
                    UpdateUi(CapsuleState.Standby, "Остановлено · " + _capsule.HotkeyLabel);
                }
            });
        }

        private void OnLiveAsrFinalTranscript(string finalText, string langCode, long latencyMs)
        {
            if (_exiting || _disposed || _userMuted || _micPausedForSettingsDictation) return;

            CancelPendingInterimStop("live_final");
            ResetDictationPauseToleranceSafe();
            SyncLiveStreamingRecorderFlag();
            SafeBeginInvoke(delegate
            {
                if (!_exiting && !_disposed)
                {
                    _capsule.SetLivePartialTranscript("");
                }
            });

            string raw = (finalText ?? "").Trim();
            if (string.IsNullOrEmpty(raw)) return;

            string norm = VoicePolicy.NormalizeNoisyRussianTranscript(raw);
            if (string.IsNullOrWhiteSpace(norm)) return;
            if (VoicePolicy.IsPromptEchoOrTimestampHallucination(norm)) return;

            ulong now = NativeMethods.GetTickCount64();
            if (TryConsumeLateLiveFinalDuplicate(now))
            {
                TrayLogger.Log("LIVE_ASR_FINAL_DEDUP_SKIPPED latency_ms=" + latencyMs + " text=" + SecurityPolicy.RedactIgnoredTranscriptForLog(norm));
                return;
            }

            bool readingActive = DesktopOps.IsReadingScrollActive;
            bool isTaskActive = _isTaskExecuting || IsTaskRunning();

            // Branch A: Active reading scroll or active task -> live scroll control, instant stop, or mid-task steering!
            if (readingActive || isTaskActive)
            {
                string taskNorm = norm;
                string wakeStrippedTop;
                bool hadWakeTop = VoicePolicy.TryStripWakeWord(taskNorm, out wakeStrippedTop);
                if (hadWakeTop && !string.IsNullOrWhiteSpace(wakeStrippedTop))
                {
                    taskNorm = wakeStrippedTop.Trim();
                }

                string trailingCmd;
                bool hasCompoundStopAndCmd = VoicePolicy.TrySplitStopAndCommand(taskNorm, out trailingCmd) && !string.IsNullOrWhiteSpace(trailingCmd);

                string scrollAct;
                if (!hasCompoundStopAndCmd && readingActive && VoicePolicy.TryParseLiveScrollControl(taskNorm, out scrollAct))
                {
                    MarkLiveUtteranceDispatched(now);
                    string ctrlRes = DesktopOps.ControlReadingScroll(scrollAct);
                    string pulseLabel = FormatScrollControlPulseLabel(scrollAct, taskNorm);
                    TrayLogger.Log(string.Format(
                        "LIVE_STEERING_SCROLL_CTRL src=live_ws action={0} res={1} latency_ms={2} text={3}",
                        scrollAct,
                        ctrlRes ?? "",
                        latencyMs,
                        SecurityPolicy.ScrubSpokenCredentialsForLog(taskNorm)));
                    SafeBeginInvoke(delegate
                    {
                        if (_exiting || _disposed) return;
                        _capsule.ShowSteeringPulse(pulseLabel);
                    });
                    return;
                }

                if (!hasCompoundStopAndCmd && VoicePolicy.IsStopCommand(taskNorm))
                {
                    string interruptedActive = _activeCommandText ?? "";
                    if (isTaskActive && !string.IsNullOrWhiteSpace(interruptedActive))
                    {
                        RecordEngineVoiceTurnSafe("interrupted_task", interruptedActive, "live_asr_stop");
                    }
                    MarkLiveUtteranceDispatched(now);
                    CancelHeldIncompleteClause("live_stop");
                    if (readingActive)
                    {
                        try { DesktopOps.ControlReadingScroll("stop"); } catch { }
                    }
                    if (isTaskActive)
                    {
                        try { _engine.ClearActiveMission(); } catch { }
                    }
                    CancelWorkTokenOnly();
                    try { ScreenOverlayHost.HideReadingHud(); } catch { }
                    _recorder.FastBargeInMode = false;
                    TrayLogger.Log("LIVE_ASR_STOP latency_ms=" + latencyMs + " text=" + SecurityPolicy.ScrubSpokenCredentialsForLog(taskNorm));
                    SafeBeginInvoke(delegate
                    {
                        if (_exiting || _disposed) return;
                        _activeCommandText = "";
                        if (isTaskActive)
                        {
                            _capsule.SetMissionProgress("", false);
                            _capsule.ClearLiveActivityIfNotAwaiting(false);
                        }
                        _capsule.SetRecognizingPulse(false);
                        if (_handsFreeEnabled && !_userMuted && _recorder.IsRecording)
                        {
                            UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                        }
                        else
                        {
                            UpdateUi(CapsuleState.Standby, "Остановлено · " + _capsule.HotkeyLabel);
                        }
                    });
                    return;
                }

                string cleanHeard = hasCompoundStopAndCmd ? trailingCmd.Trim() : taskNorm;
                bool hadWakeInTask = hadWakeTop;
                if (string.IsNullOrEmpty(cleanHeard)) return;

                // v12 S3: Prevent late/stale Live ASR final of a WAV-dispatched command from falsely steering or duplicating!
                string dedupedHeard;
                bool skippedHeardDup;
                bool extractedHeardTail;
                TryCheckRecentCommandTextDedup(cleanHeard, now, latencyMs, true, out dedupedHeard, out skippedHeardDup, out extractedHeardTail);
                if (skippedHeardDup)
                {
                    MarkLiveUtteranceDispatched(now);
                    return;
                }
                if (extractedHeardTail && !string.IsNullOrWhiteSpace(dedupedHeard))
                {
                    cleanHeard = dedupedHeard.Trim();
                }

                string activeCmd = _activeCommandText ?? "";
                bool stillSameActiveTask = _isTaskExecuting && IsTaskRunning();

                // v14 S6: Check VoicePolicy.IsAbortAndReplaceTask BEFORE IsDictationOrContinuationSteering
                // so abandon-and-pivot utterances ("Ладно, забей, хрен на эту задачу. Открой Chrome.")
                // immediately cancel the stuck task and dispatch the replacement command cleanly!
                string pivotCmd;
                if (!hasCompoundStopAndCmd &&
                    VoicePolicy.IsAbortAndReplaceTask(cleanHeard, out pivotCmd) &&
                    !string.IsNullOrWhiteSpace(pivotCmd))
                {
                    string cleanPivot = pivotCmd.Trim();
                    MarkLiveUtteranceDispatched(now);
                    CancelHeldIncompleteClause("live_abort_and_replace");
                    RecordDispatchedCommandText(cleanPivot, now, false);
                    if (stillSameActiveTask && !string.IsNullOrWhiteSpace(activeCmd))
                    {
                        RecordEngineVoiceTurnSafe("interrupted_task", activeCmd, "live_asr_abort_and_replace");
                    }
                    RecordEngineVoiceTurnSafe("user", cleanPivot, "live_asr_abort_and_replace");
                    if (readingActive)
                    {
                        try { DesktopOps.ControlReadingScroll("stop"); } catch { }
                    }
                    try { _engine.ClearActiveMission(); } catch { }
                    CancelWorkTokenOnly();
                    try { ScreenOverlayHost.HideReadingHud(); } catch { }
                    _recorder.FastBargeInMode = false;
                    TrayLogger.Log(string.Format(
                        "LIVE_ASR_ABORT_AND_REPLACE latency_ms={0} lang={1} raw={2} pivot={3}",
                        latencyMs,
                        langCode ?? "",
                        SecurityPolicy.ScrubSpokenCredentialsForLog(cleanHeard),
                        SecurityPolicy.ScrubSpokenCredentialsForLog(cleanPivot)));
                    SafeBeginInvoke(delegate
                    {
                        if (_exiting || _disposed) return;
                        _activeCommandText = "";
                        _capsule.SetMissionProgress("", false);
                        _capsule.ClearLiveActivityIfNotAwaiting(false);
                        _capsule.SetLivePartialTranscript("");
                        _capsule.SetRecognizingPulse(false);
                        ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
                        ClearPendingAsrQueue();
                        RunAgentAsync(cleanPivot, null, false, null);
                    });
                    return;
                }

                bool isSteeringPhrase = !hasCompoundStopAndCmd && VoicePolicy.LooksLikeMidTaskSteering(cleanHeard);
                bool isConditionalHint = !hasCompoundStopAndCmd && VoicePolicy.IsConditionalOrStatusSteeringHint(cleanHeard);
                bool isDictationOrContinuation = stillSameActiveTask &&
                                                 !hasCompoundStopAndCmd &&
                                                 VoicePolicy.IsDictationOrContinuationSteering(cleanHeard, activeCmd);

                if (!isSteeringPhrase && !isConditionalHint && !isDictationOrContinuation && !hasCompoundStopAndCmd && VoicePolicy.IsLikelyAmbientNoiseTranscript(cleanHeard, true))
                {
                    return;
                }
                if (!isSteeringPhrase && !isConditionalHint && VoicePolicy.IsProfanityWithoutAction(cleanHeard, stillSameActiveTask))
                {
                    return;
                }

                // v11 S20(2): ONLY drop repeated phrases as acoustic echo within <2500ms of actual TTS output!
                // When TTS is off (or >=2500ms after TTS), repeating a command during a failed task is urgent user steering.
                ulong lastTtsTick = (ulong)Interlocked.Read(ref _lastTtsEndTickMs);
                if (ShouldDropRepeatedPhraseAsEcho(cleanHeard, activeCmd, stillSameActiveTask, lastTtsTick, now))
                {
                    TrayLogger.Log("LIVE_ASR_BARGE_ECHO_DROPPED text=" + SecurityPolicy.RedactIgnoredTranscriptForLog(cleanHeard));
                    return;
                }
                bool isUrgentRepeatSteering = stillSameActiveTask &&
                                              !hasCompoundStopAndCmd &&
                                              !string.IsNullOrEmpty(activeCmd) &&
                                              ComputeTextSimilarity(cleanHeard, activeCmd) >= BargeInEchoThreshold;

                if (stillSameActiveTask && !hasCompoundStopAndCmd && VoicePolicy.IsPureCancellationNotSteering(cleanHeard))
                {
                    if (!string.IsNullOrWhiteSpace(activeCmd))
                    {
                        RecordEngineVoiceTurnSafe("interrupted_task", activeCmd, "live_asr_pure_cancel");
                    }
                    MarkLiveUtteranceDispatched(now);
                    CancelHeldIncompleteClause("live_pure_cancel");
                    if (readingActive)
                    {
                        try { DesktopOps.ControlReadingScroll("stop"); } catch { }
                    }
                    try { _engine.ClearActiveMission(); } catch { }
                    CancelWorkTokenOnly();
                    try { ScreenOverlayHost.HideReadingHud(); } catch { }
                    _recorder.FastBargeInMode = false;
                    TrayLogger.Log("LIVE_ASR_PURE_CANCEL latency_ms=" + latencyMs + " text=" + SecurityPolicy.ScrubSpokenCredentialsForLog(cleanHeard));
                    SafeBeginInvoke(delegate
                    {
                        if (_exiting || _disposed) return;
                        _activeCommandText = "";
                        _capsule.SetMissionProgress("", false);
                        _capsule.ClearLiveActivityIfNotAwaiting(false);
                        _capsule.SetRecognizingPulse(false);
                        if (_handsFreeEnabled && !_userMuted && _recorder.IsRecording)
                        {
                            UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                        }
                        else
                        {
                            UpdateUi(CapsuleState.Standby, "Остановлено · " + _capsule.HotkeyLabel);
                        }
                    });
                    return;
                }

                // True live mid-task voice steering (v13 S7 + v15 S2: includes conditional/status hints & dictation/continuation steering without destructive barge-in!):
                if (stillSameActiveTask &&
                    !hasCompoundStopAndCmd &&
                    !VoicePolicy.IsPureCancellationNotSteering(cleanHeard) &&
                    (isSteeringPhrase ||
                     isConditionalHint ||
                     isUrgentRepeatSteering ||
                     isDictationOrContinuation ||
                     ShouldWrapBargeInRefinement(cleanHeard, activeCmd, stillSameActiveTask, _engine)))
                {
                    MarkLiveUtteranceDispatched(now);
                    RecordDispatchedCommandText(cleanHeard, now, false);
                    string liveSteeringTag = isConditionalHint
                        ? "live_ws_conditional_hint"
                        : (isDictationOrContinuation ? "live_ws_dictation" : "live_ws");
                    RecordEngineVoiceTurnSafe("steering", cleanHeard, liveSteeringTag);
                    MarkConversationCommand();
                    _engine.InjectLiveSteering(cleanHeard);
                    TrayLogger.Log(string.Format(
                        "LIVE_STEERING_INJECTED src=live_ws dictation={0} conditional_hint={1} latency_ms={2} lang={3} text={4}",
                        isDictationOrContinuation,
                        isConditionalHint,
                        latencyMs,
                        langCode ?? "",
                        SecurityPolicy.ScrubSpokenCredentialsForLog(cleanHeard)));
                    SafeBeginInvoke(delegate
                    {
                        if (_exiting || _disposed) return;
                        _capsule.ShowSteeringPulse(cleanHeard);
                    });
                    return;
                }

                // Unrelated new command or compound "Стоп, <cmd>" during active task
                bool isPttModeInTask = string.Equals(_listeningMode, UserSettings.ModePushToTalk, StringComparison.OrdinalIgnoreCase);
                if (!hasCompoundStopAndCmd &&
                    !hadWakeInTask &&
                    !isPttModeInTask &&
                    IsWakeWordRequired(IsConversationWindowOpen()))
                {
                    TrayLogger.Log("LIVE_ASR_TASK_WAKE_REQUIRED_DROPPED text=" + SecurityPolicy.RedactIgnoredTranscriptForLog(cleanHeard));
                    return;
                }
                if (!hasCompoundStopAndCmd &&
                    !hadWakeInTask &&
                    !VoicePolicy.IsActionableCommand(cleanHeard) &&
                    !VoicePolicy.LooksLikeDirectAssistantUtterance(cleanHeard))
                {
                    return;
                }

                MarkLiveUtteranceDispatched(now);
                CancelHeldIncompleteClause("live_new_task_bargein");
                RecordDispatchedCommandText(cleanHeard, now, false);
                if (stillSameActiveTask && !string.IsNullOrWhiteSpace(activeCmd))
                {
                    RecordEngineVoiceTurnSafe("interrupted_task", activeCmd, "live_new_task_bargein");
                }
                RecordEngineVoiceTurnSafe("user", cleanHeard, "live_new_task_bargein");
                if (readingActive)
                {
                    try { DesktopOps.ControlReadingScroll("stop"); } catch { }
                }
                if (stillSameActiveTask)
                {
                    CancelWorkTokenOnly();
                }
                TrayLogger.Log(string.Format(
                    "LIVE_ASR_NEW_TASK_BARGEIN latency_ms={0} lang={1} text={2}",
                    latencyMs,
                    langCode ?? "",
                    SecurityPolicy.ScrubSpokenCredentialsForLog(cleanHeard)));
                SafeBeginInvoke(delegate
                {
                    if (_exiting || _disposed) return;
                    _capsule.SetRecognizingPulse(false);
                    ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
                    ClearPendingAsrQueue();
                    RunAgentAsync(cleanHeard, null, false, null);
                });
                return;
            }

            // Branch B: Idle / dialog open -> WakeWord & Directness gate -> 25s text dedup -> 1600ms incomplete-clause hold -> RunAgentAsync!
            bool hasHeldClause = HasActiveIncompleteHold();
            bool convOpen = IsConversationWindowOpen();
            bool wakeReq = IsWakeWordRequired(convOpen);
            bool isPtt = string.Equals(_listeningMode, UserSettings.ModePushToTalk, StringComparison.OrdinalIgnoreCase);

            string strippedCmd;
            bool hadWake = VoicePolicy.TryStripWakeWord(norm, out strippedCmd);
            if (wakeReq && !isPtt && !hasHeldClause)
            {
                if (!hadWake)
                {
                    return;
                }
            }

            if (hadWake && string.IsNullOrWhiteSpace(strippedCmd))
            {
                MarkLiveUtteranceDispatched(now);
                ClearBgApiErrorStreak();
                MarkConversationCommand();
                TrayLogger.Log("LIVE_ASR_WAKE_ONLY latency_ms=" + latencyMs);
                bool isSmartHandsFree = string.Equals(_listeningMode, UserSettings.ModeSmartHandsFree, StringComparison.OrdinalIgnoreCase);
                SafeBeginInvoke(delegate
                {
                    if (_exiting || _disposed) return;
                    _capsule.SetRecognizingPulse(false);
                    PlayCue(MB_OK);
                    if (_handsFreeEnabled && !_userMuted && _recorder.IsRecording)
                    {
                        UpdateUi(CapsuleState.Listening, isSmartHandsFree ? "Слушаю вас" : GetListeningDetailText());
                    }
                    else
                    {
                        UpdateUi(CapsuleState.Standby, "Готов · " + _capsule.HotkeyLabel);
                    }
                });
                return;
            }

            string cleanCmd = (hadWake && !string.IsNullOrWhiteSpace(strippedCmd)) ? strippedCmd.Trim() : norm;
            if (string.IsNullOrEmpty(cleanCmd)) return;

            // S2-3: If interim stop already ended the active task/reading scroll while user was still finishing
            // a compound "Стоп, <команда>", peel the leading stop word and execute the trailing command cleanly!
            string trailingIdleCmd;
            string pivotIdleCmd;
            bool hadCompoundStopInIdle = VoicePolicy.TrySplitStopAndCommand(cleanCmd, out trailingIdleCmd) &&
                                         !string.IsNullOrWhiteSpace(trailingIdleCmd);
            if (hadCompoundStopInIdle)
            {
                cleanCmd = trailingIdleCmd.Trim();
            }
            else if (VoicePolicy.IsAbortAndReplaceTask(cleanCmd, out pivotIdleCmd) &&
                     !string.IsNullOrWhiteSpace(pivotIdleCmd))
            {
                ClearActiveMissionAndHud();
                cleanCmd = pivotIdleCmd.Trim();
            }
            else if (VoicePolicy.IsStopCommand(cleanCmd))
            {
                MarkLiveUtteranceDispatched(now);
                if (_engine != null && _engine.HasActiveOrPausedMission)
                {
                    ClearActiveMissionAndHud();
                }
                if (hasHeldClause)
                {
                    CancelHeldIncompleteClause("stop_cmd");
                    SafeBeginInvoke(delegate
                    {
                        if (!_exiting && !_disposed)
                        {
                            _capsule.SetLivePartialTranscript("");
                        }
                    });
                }
                return;
            }
            else if (_engine != null && _engine.HasActiveOrPausedMission && VoicePolicy.IsPureCancellationNotSteering(cleanCmd))
            {
                MarkLiveUtteranceDispatched(now);
                ClearActiveMissionAndHud();
                if (hasHeldClause)
                {
                    CancelHeldIncompleteClause("pure_cancel_paused_mission");
                    SafeBeginInvoke(delegate
                    {
                        if (!_exiting && !_disposed)
                        {
                            _capsule.SetLivePartialTranscript("");
                        }
                    });
                }
                TrayLogger.Log("MISSION_PAUSED_CANCELLED text=" + SecurityPolicy.ScrubSpokenCredentialsForLog(cleanCmd));
                return;
            }
            if (!isPtt && VoicePolicy.IsLikelyAmbientNoiseTranscript(cleanCmd, convOpen || hasHeldClause))
            {
                return;
            }
            if (VoicePolicy.IsProfanityWithoutAction(cleanCmd))
            {
                return;
            }
            if (!isPtt && !hadWake && !convOpen && !hasHeldClause && !VoicePolicy.LooksLikeDirectAssistantUtterance(cleanCmd))
            {
                return;
            }

            // v12 S3: 25s normalized token/prefix dedup & continuation tail extraction against recent WAV/Live commands
            string dedupedCmd;
            bool skippedTextDup;
            bool extractedTextTail;
            TryCheckRecentCommandTextDedup(cleanCmd, now, latencyMs, false, out dedupedCmd, out skippedTextDup, out extractedTextTail);
            if (skippedTextDup)
            {
                MarkLiveUtteranceDispatched(now);
                return;
            }
            if (extractedTextTail && !string.IsNullOrWhiteSpace(dedupedCmd))
            {
                cleanCmd = dedupedCmd.Trim();
            }

            // v12 S3: Semantic incomplete-clause coalescing hold (1600ms) + clean continuation fragment merge
            ulong heldElapsedMs;
            HeldIncompleteClause prevHeld = TakeActiveIncompleteHold(out heldElapsedMs);
            int nextMergeCount = 0;
            ulong firstHoldTick = now;
            IntPtr capturedHwnd = IntPtr.Zero;
            if (prevHeld != null)
            {
                cleanCmd = MergeIncompleteClauseFragments(prevHeld.Text, cleanCmd);
                nextMergeCount = prevHeld.MergeCount + 1;
                firstHoldTick = prevHeld.FirstHoldTickMs;
                isPtt = isPtt || prevHeld.IsExplicitPtt;
                capturedHwnd = prevHeld.TargetHwnd;
                TrayLogger.Log(string.Format(
                    "VOICE_INCOMPLETE_MERGED hold_ms={0} merges={1} text={2}",
                    heldElapsedMs,
                    nextMergeCount,
                    SecurityPolicy.ScrubSpokenCredentialsForLog(cleanCmd)));
            }

            if (nextMergeCount < MaxIncompleteHoldMerges && ShouldHoldIncompleteClause(cleanCmd))
            {
                MarkLiveUtteranceDispatched(now);
                if (capturedHwnd == IntPtr.Zero)
                {
                    ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
                    capturedHwnd = ScreenAndUia.LastExternalHwnd;
                }
                StartOrContinueIncompleteClauseHold(cleanCmd, isPtt, capturedHwnd, firstHoldTick, nextMergeCount);
                return;
            }

            MarkLiveUtteranceDispatched(now);
            DispatchLiveFinalCommandNow(cleanCmd, isPtt, capturedHwnd, latencyMs, langCode, hadWake, convOpen);
        }

        private void DispatchLiveFinalCommandNow(
            string cleanCmd,
            bool isPtt,
            IntPtr targetHwnd,
            long latencyMs,
            string langCode,
            bool hadWake,
            bool convOpen)
        {
            if (_exiting || _disposed || string.IsNullOrWhiteSpace(cleanCmd)) return;

            ulong now = NativeMethods.GetTickCount64();
            RecordDispatchedCommandText(cleanCmd, now, false);
            RecordEngineVoiceTurnSafe("user", cleanCmd, "live_asr");
            TrayLogger.Log(string.Format(
                "LIVE_ASR_FINAL_DISPATCH latency_ms={0} lang={1} wake={2} conv={3} text={4}",
                latencyMs,
                langCode ?? "",
                hadWake,
                convOpen,
                SecurityPolicy.ScrubSpokenCredentialsForLog(cleanCmd)));
            Task<ScreenContext> specTask;
            ulong specTickMs;
            bool hasSpecCapture = TryTakeFreshLiveSpeculativeCapture(targetHwnd, out specTask, out specTickMs);
            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                _capsule.SetLivePartialTranscript("");
                _capsule.SetRecognizingPulse(false);
                if (targetHwnd == IntPtr.Zero)
                {
                    ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
                }
                ClearPendingAsrQueue();
                if (hasSpecCapture && specTask != null)
                {
                    try { _engine.AttachExternalSpecCapture(specTask, specTickMs); } catch { }
                }
                RunAgentAsync(cleanCmd, null, isPtt, null, targetHwnd);
            });
        }

        private bool HasActiveIncompleteHold()
        {
            lock (_incompleteHoldLock)
            {
                return _heldIncompleteClause != null &&
                       Interlocked.CompareExchange(ref _heldIncompleteClause.Completed, 0, 0) == 0;
            }
        }

        private HeldIncompleteClause TakeActiveIncompleteHold(out ulong heldDurationMs)
        {
            heldDurationMs = 0UL;
            HeldIncompleteClause prev = null;
            lock (_incompleteHoldLock)
            {
                prev = _heldIncompleteClause;
                _heldIncompleteClause = null;
            }
            if (prev == null) return null;
            if (Interlocked.Exchange(ref prev.Completed, 1) != 0) return null;
            try { if (prev.Timer != null) prev.Timer.Dispose(); } catch { }
            ulong now = NativeMethods.GetTickCount64();
            if (prev.FirstHoldTickMs > 0UL && now >= prev.FirstHoldTickMs)
            {
                heldDurationMs = now - prev.FirstHoldTickMs;
            }
            return prev;
        }

        private void CancelHeldIncompleteClause(string reason)
        {
            ulong heldMs;
            HeldIncompleteClause cancelled = TakeActiveIncompleteHold(out heldMs);
            if (cancelled != null)
            {
                TrayLogger.Log(string.Format(
                    "VOICE_INCOMPLETE_HOLD_CANCELLED reason={0} hold_ms={1}",
                    reason ?? "unknown",
                    heldMs));
            }
        }

        private void ExtendHeldIncompleteClauseOnSpeechActivity(ulong nowTickMs)
        {
            lock (_incompleteHoldLock)
            {
                HeldIncompleteClause held = _heldIncompleteClause;
                if (held == null || Interlocked.CompareExchange(ref held.Completed, 0, 0) != 0)
                {
                    return;
                }
                if (held.FirstHoldTickMs > 0UL &&
                    nowTickMs >= held.FirstHoldTickMs &&
                    (nowTickMs - held.FirstHoldTickMs) >= IncompleteClauseMaxWaitMs)
                {
                    return;
                }
                try
                {
                    if (held.Timer != null)
                    {
                        held.Timer.Change(IncompleteClauseHoldMs, Timeout.Infinite);
                    }
                }
                catch { }
            }
        }

        private void StartOrContinueIncompleteClauseHold(
            string text,
            bool isExplicitPtt,
            IntPtr targetHwnd,
            ulong firstHoldTickMs,
            int mergeCount)
        {
            ulong now = NativeMethods.GetTickCount64();
            var item = new HeldIncompleteClause
            {
                Text = text,
                IsExplicitPtt = isExplicitPtt,
                TargetHwnd = targetHwnd,
                FirstHoldTickMs = firstHoldTickMs > 0UL ? firstHoldTickMs : now,
                MergeCount = mergeCount,
                Completed = 0
            };

            var timer = new System.Threading.Timer(OnHeldIncompleteClauseTimerFired, item, Timeout.Infinite, Timeout.Infinite);
            item.Timer = timer;

            bool disposedDuringInstall = false;
            HeldIncompleteClause oldHeld = null;
            lock (_incompleteHoldLock)
            {
                if (_exiting || _disposed)
                {
                    disposedDuringInstall = true;
                }
                else
                {
                    oldHeld = _heldIncompleteClause;
                    _heldIncompleteClause = item;
                }
            }

            if (disposedDuringInstall)
            {
                Interlocked.Exchange(ref item.Completed, 1);
                try { timer.Dispose(); } catch { }
                return;
            }

            if (oldHeld != null && Interlocked.Exchange(ref oldHeld.Completed, 1) == 0)
            {
                try { if (oldHeld.Timer != null) oldHeld.Timer.Dispose(); } catch { }
            }

            MarkConversationCommand();
            TriggerSpeculativePreWarmCapture();
            TrayLogger.Log(string.Format(
                "VOICE_INCOMPLETE_HOLD ms={0} merges={1} text={2}",
                IncompleteClauseHoldMs,
                mergeCount,
                SecurityPolicy.ScrubSpokenCredentialsForLog(text)));

            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed || _isTaskExecuting) return;
                _capsule.SetLivePartialTranscript(text + "…");
            });

            if (Interlocked.CompareExchange(ref item.Completed, 0, 0) == 0)
            {
                try
                {
                    timer.Change(IncompleteClauseHoldMs, Timeout.Infinite);
                }
                catch
                {
                    if (Interlocked.Exchange(ref item.Completed, 1) == 0)
                    {
                        try { timer.Dispose(); } catch { }
                        DispatchLiveFinalCommandNow(item.Text, item.IsExplicitPtt, item.TargetHwnd, 0L, "", false, true);
                    }
                }
            }
        }

        private HeldIncompleteClause TryPinActiveIncompleteHoldForWav()
        {
            lock (_incompleteHoldLock)
            {
                if (_exiting || _disposed) return null;
                HeldIncompleteClause cur = _heldIncompleteClause;
                if (cur == null || Interlocked.CompareExchange(ref cur.Completed, 0, 0) != 0)
                {
                    return null;
                }
                cur.InFlightWavWorkers++;
                try
                {
                    if (cur.Timer != null)
                    {
                        cur.Timer.Change(13000, Timeout.Infinite);
                    }
                }
                catch { }
                return cur;
            }
        }

        private void ReleasePinnedIncompleteHoldAfterWav(HeldIncompleteClause pinned)
        {
            if (pinned == null) return;
            lock (_incompleteHoldLock)
            {
                if (pinned.InFlightWavWorkers > 0)
                {
                    pinned.InFlightWavWorkers--;
                }
                if (!_exiting && !_disposed &&
                    pinned.InFlightWavWorkers == 0 &&
                    object.ReferenceEquals(_heldIncompleteClause, pinned) &&
                    Interlocked.CompareExchange(ref pinned.Completed, 0, 0) == 0)
                {
                    try
                    {
                        if (pinned.Timer != null)
                        {
                            pinned.Timer.Change(350, Timeout.Infinite);
                        }
                    }
                    catch { }
                }
            }
        }

        internal static bool ShouldDeferIncompleteHoldTimer(bool liveActivePartial, int inFlightWavWorkers, ulong elapsedSinceFirstHoldMs)
        {
            if (inFlightWavWorkers > 0 && elapsedSinceFirstHoldMs < (IncompleteClauseMaxWaitMs + 13000UL))
            {
                return true;
            }
            if (liveActivePartial && elapsedSinceFirstHoldMs < IncompleteClauseMaxWaitMs)
            {
                return true;
            }
            return false;
        }

        private void OnHeldIncompleteClauseTimerFired(object state)
        {
            var item = state as HeldIncompleteClause;
            if (item == null) return;
            if (Interlocked.CompareExchange(ref item.Completed, 0, 0) != 0) return;

            ulong now = NativeMethods.GetTickCount64();
            bool liveActivePartial = (_liveAsr != null && _liveAsr.IsEnabled && _liveAsr.IsConnected && _liveAsr.HasActivePartialSpeech);

            lock (_incompleteHoldLock)
            {
                if (!object.ReferenceEquals(_heldIncompleteClause, item)) return;
                if (Interlocked.CompareExchange(ref item.Completed, 0, 0) != 0) return;

                ulong elapsed = (item.FirstHoldTickMs > 0UL && now >= item.FirstHoldTickMs)
                    ? (now - item.FirstHoldTickMs)
                    : 0UL;
                if (!_exiting && !_disposed &&
                    ShouldDeferIncompleteHoldTimer(liveActivePartial, item.InFlightWavWorkers, elapsed))
                {
                    try
                    {
                        if (item.Timer != null)
                        {
                            item.Timer.Change(500, Timeout.Infinite);
                            return;
                        }
                    }
                    catch { }
                }

                if (Interlocked.Exchange(ref item.Completed, 1) != 0) return;
                _heldIncompleteClause = null;
            }

            try { if (item.Timer != null) item.Timer.Dispose(); } catch { }

            if (_exiting || _disposed) return;
            if (_userMuted && !item.IsExplicitPtt) return;
            if (_isTaskExecuting || IsTaskRunning()) return;

            DispatchLiveFinalCommandNow(item.Text, item.IsExplicitPtt, item.TargetHwnd, 0L, "", false, true);
        }

        private void RecordDispatchedCommandText(string text, ulong tickMs, bool fromWav)
        {
            string trimmed = (text ?? "").Trim();
            if (string.IsNullOrEmpty(trimmed)) return;
            string normNew = NormalizeForCompare(trimmed);
            if (string.IsNullOrEmpty(normNew)) return;

            lock (_lastCmdLock)
            {
                for (int i = _recentDispatchedCommands.Count - 1; i >= 0; i--)
                {
                    RecentDispatchedCommand r = _recentDispatchedCommands[i];
                    if (r == null || (tickMs >= r.TickMs && (tickMs - r.TickMs) > LiveAsrTextDedupWindowMs))
                    {
                        _recentDispatchedCommands.RemoveAt(i);
                    }
                }

                if (_recentDispatchedCommands.Count > 0)
                {
                    RecentDispatchedCommand newest = _recentDispatchedCommands[_recentDispatchedCommands.Count - 1];
                    if (string.Equals(NormalizeForCompare(newest.Text), normNew, StringComparison.Ordinal))
                    {
                        newest.TickMs = tickMs;
                        newest.FromWav = newest.FromWav || fromWav;
                        return;
                    }
                }

                _recentDispatchedCommands.Add(new RecentDispatchedCommand
                {
                    Text = trimmed,
                    TickMs = tickMs,
                    FromWav = fromWav
                });
                while (_recentDispatchedCommands.Count > 6)
                {
                    _recentDispatchedCommands.RemoveAt(0);
                }
            }
        }

        private bool TryCheckRecentCommandTextDedup(
            string candidateText,
            ulong nowTickMs,
            long latencyMs,
            bool requireWavOrSlow,
            out string adjustedText,
            out bool skippedDuplicate,
            out bool extractedTail)
        {
            adjustedText = candidateText;
            skippedDuplicate = false;
            extractedTail = false;

            if (string.IsNullOrWhiteSpace(candidateText)) return false;

            List<RecentDispatchedSnapshot> snapshot = null;
            string lastCompletedSnap = "";
            ulong lastCompletedTickSnap = 0UL;
            lock (_lastCmdLock)
            {
                if (_recentDispatchedCommands.Count > 0)
                {
                    snapshot = new List<RecentDispatchedSnapshot>(_recentDispatchedCommands.Count);
                    for (int i = _recentDispatchedCommands.Count - 1; i >= 0; i--)
                    {
                        RecentDispatchedCommand r = _recentDispatchedCommands[i];
                        if (r != null && !string.IsNullOrWhiteSpace(r.Text))
                        {
                            snapshot.Add(new RecentDispatchedSnapshot(r.Text, r.TickMs, r.FromWav));
                        }
                    }
                }
                lastCompletedSnap = _lastCompletedCommand;
                lastCompletedTickSnap = _lastCompletedTickMs;
            }

            if (snapshot != null)
            {
                for (int i = 0; i < snapshot.Count; i++)
                {
                    RecentDispatchedSnapshot entry = snapshot[i];
                    if (string.IsNullOrWhiteSpace(entry.Text)) continue;
                    if (requireWavOrSlow && !entry.FromWav && latencyMs < 2000L) continue;

                    ulong elapsedMs = (nowTickMs >= entry.TickMs) ? (nowTickMs - entry.TickMs) : 0UL;
                    string remainingTail;
                    if (IsDuplicateOrOverlapOfRecentCommand(candidateText, entry.Text, elapsedMs, LiveAsrTextDedupWindowMs, out remainingTail))
                    {
                        if (string.IsNullOrEmpty(remainingTail))
                        {
                            if (!entry.FromWav && latencyMs < 2000L && elapsedMs >= 3000UL && IsRepeatableShortStepCommand(candidateText))
                            {
                                continue;
                            }
                            skippedDuplicate = true;
                            adjustedText = "";
                            TrayLogger.Log(string.Format(
                                "LIVE_ASR_TEXT_DEDUP_SKIPPED elapsed_ms={0} latency_ms={1} from_wav={2} text={3}",
                                elapsedMs,
                                latencyMs,
                                entry.FromWav,
                                SecurityPolicy.RedactIgnoredTranscriptForLog(candidateText)));
                            return true;
                        }

                        extractedTail = true;
                        adjustedText = remainingTail;
                        TrayLogger.Log(string.Format(
                            "LIVE_ASR_TAIL_EXTRACTED elapsed_ms={0} latency_ms={1} from_wav={2} orig_len={3} tail_len={4} tail={5}",
                            elapsedMs,
                            latencyMs,
                            entry.FromWav,
                            candidateText.Length,
                            remainingTail.Length,
                            SecurityPolicy.ScrubSpokenCredentialsForLog(remainingTail)));
                        return true;
                    }
                }
            }

            if (!requireWavOrSlow && !string.IsNullOrWhiteSpace(lastCompletedSnap) && lastCompletedTickSnap > 0UL)
            {
                ulong elapsedCompleted = (nowTickMs >= lastCompletedTickSnap) ? (nowTickMs - lastCompletedTickSnap) : 0UL;
                string remainingTail;
                if (IsDuplicateOrOverlapOfRecentCommand(candidateText, lastCompletedSnap, elapsedCompleted, LiveAsrTextDedupWindowMs, out remainingTail))
                {
                    if (string.IsNullOrEmpty(remainingTail))
                    {
                        if (latencyMs < 2000L && elapsedCompleted >= 3000UL && IsRepeatableShortStepCommand(candidateText))
                        {
                            return false;
                        }
                        skippedDuplicate = true;
                        adjustedText = "";
                        TrayLogger.Log(string.Format(
                            "LIVE_ASR_TEXT_DEDUP_SKIPPED elapsed_ms={0} latency_ms={1} from_wav=False text={2}",
                            elapsedCompleted,
                            latencyMs,
                            SecurityPolicy.RedactIgnoredTranscriptForLog(candidateText)));
                        return true;
                    }

                    extractedTail = true;
                    adjustedText = remainingTail;
                    TrayLogger.Log(string.Format(
                        "LIVE_ASR_TAIL_EXTRACTED elapsed_ms={0} latency_ms={1} from_wav=False orig_len={2} tail_len={3} tail={4}",
                        elapsedCompleted,
                        latencyMs,
                        candidateText.Length,
                        remainingTail.Length,
                        SecurityPolicy.ScrubSpokenCredentialsForLog(remainingTail)));
                    return true;
                }
            }

            return false;
        }

        internal static bool IsRepeatableShortStepCommand(string text)
        {
            string norm = NormalizeForCompare(text);
            if (string.IsNullOrEmpty(norm)) return false;
            return string.Equals(norm, "погромче", StringComparison.Ordinal) ||
                   string.Equals(norm, "громче", StringComparison.Ordinal) ||
                   string.Equals(norm, "потише", StringComparison.Ordinal) ||
                   string.Equals(norm, "тише", StringComparison.Ordinal) ||
                   string.Equals(norm, "дальше", StringComparison.Ordinal) ||
                   string.Equals(norm, "назад", StringComparison.Ordinal) ||
                   string.Equals(norm, "вперед", StringComparison.Ordinal) ||
                   string.Equals(norm, "вверх", StringComparison.Ordinal) ||
                   string.Equals(norm, "вниз", StringComparison.Ordinal) ||
                   string.Equals(norm, "ниже", StringComparison.Ordinal) ||
                   string.Equals(norm, "выше", StringComparison.Ordinal) ||
                   string.Equals(norm, "пауза", StringComparison.Ordinal) ||
                   string.Equals(norm, "следующий трек", StringComparison.Ordinal) ||
                   string.Equals(norm, "предыдущий трек", StringComparison.Ordinal) ||
                   string.Equals(norm, "закрой вкладку", StringComparison.Ordinal) ||
                   string.Equals(norm, "новая вкладка", StringComparison.Ordinal) ||
                   string.Equals(norm, "обнови", StringComparison.Ordinal) ||
                   string.Equals(norm, "удали", StringComparison.Ordinal) ||
                   string.Equals(norm, "отмени", StringComparison.Ordinal) ||
                   string.Equals(norm, "следующая вкладка", StringComparison.Ordinal) ||
                   string.Equals(norm, "предыдущая вкладка", StringComparison.Ordinal) ||
                   string.Equals(norm, "переключи вкладку", StringComparison.Ordinal) ||
                   string.Equals(norm, "еще раз", StringComparison.Ordinal);
        }

        private static string FormatScrollControlPulseLabel(string scrollAction, string fallbackText)
        {
            if (string.Equals(scrollAction, "slower", StringComparison.OrdinalIgnoreCase)) return "медленнее";
            if (string.Equals(scrollAction, "faster", StringComparison.OrdinalIgnoreCase)) return "быстрее";
            if (string.Equals(scrollAction, "pause", StringComparison.OrdinalIgnoreCase)) return "пауза";
            if (string.Equals(scrollAction, "resume", StringComparison.OrdinalIgnoreCase)) return "продолжаю";
            if (string.Equals(scrollAction, "reverse_up", StringComparison.OrdinalIgnoreCase)) return "вверх";
            if (string.Equals(scrollAction, "reverse_down", StringComparison.OrdinalIgnoreCase)) return "вниз";
            if (string.Equals(scrollAction, "stop", StringComparison.OrdinalIgnoreCase)) return "стоп прокрутки";
            return (fallbackText ?? "").Trim();
        }

        private void OnDefaultCaptureDeviceChanged()
        {
            if (_exiting || _disposed) return;
            if (_userMuted || !_handsFreeEnabled || !_recorder.IsRecording)
            {
                TrayLogger.Log(string.Format(
                    "AUDIO_CAPTURE_DEVICE_CHANGED ignored user_muted={0} hands_free={1} recording={2}",
                    _userMuted,
                    _handsFreeEnabled,
                    _recorder.IsRecording));
                return;
            }

            TrayLogger.Log("AUDIO_CAPTURE_DEVICE_CHANGED -> requesting reconnect");
            try { _recorder.RequestReconnect(); } catch { }
        }

        private void OnDefaultRenderDeviceChanged()
        {
            if (_exiting || _disposed) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                if (_exiting || _disposed) return;
                try
                {
                    bool hp = NativeMethods.IsHeadphonesRenderEndpoint();
                    Interlocked.Exchange(ref _lastHeadphoneCheckTickMs, (long)NativeMethods.GetTickCount64());
                    _recorder.SetHeadphonesMode(hp);
                }
                catch { }
            });
        }

        private void OnDeadMicDetected(string info)
        {
            if (_exiting || _disposed) return;
            string safeInfo = (info ?? "").Trim();
            TrayLogger.Log("MIC_DEAD_DETECTED: " + SecurityPolicy.ScrubSecretsForLog(safeInfo));
            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                string msg = ErrorHumanizer.HumanizeDeadMic(safeInfo);
                _capsule.ShowAnswer(msg, "", AnswerCardSeverity.Warning);
            });
        }

        private void OnSpeakerActivityChanged(bool active)
        {
            if (_exiting || _disposed) return;
            try
            {
                _recorder.SetSpeakerActive(active);
            }
            catch { }
        }

        private void OnRecorderError(string err)
        {
            TrayLogger.Log("MIC_ERR: " + SecurityPolicy.ScrubSecretsForLog(err ?? ""));
            if (_exiting || _disposed) return;

            if (_handsFreeEnabled && !_userMuted)
            {
                int attempt = Interlocked.Increment(ref _micReconnectAttempt);
                if (attempt <= MaxMicReconnectAttempts)
                {
                    int delayMs = (attempt == 1) ? 1500 : ((attempt == 2) ? 3000 : 5000);
                    TrayLogger.Log(string.Format("MIC_AUTO_RECONNECT attempt={0}/{1} delay_ms={2}", attempt, MaxMicReconnectAttempts, delayMs));
                    SafeBeginInvoke(delegate
                    {
                        if (_exiting || _disposed || _userMuted) return;
                        _capsule.UpdateAudioLevel(0.0);
                        UpdateUi(CapsuleState.Retrying, "Переподключение микрофона (" + attempt + "/" + MaxMicReconnectAttempts + ")…");
                    });

                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        if (_disposeEvent.WaitOne(delayMs)) return;
                        if (_exiting || _disposed || _userMuted || !_handsFreeEnabled) return;
                        SafeBeginInvoke(delegate
                        {
                            if (_exiting || _disposed || _userMuted || !_handsFreeEnabled) return;
                            if (_recorder.IsRecording)
                            {
                                _recorder.RequestReconnect();
                                UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                            }
                            else
                            {
                                StartListening(true, "auto_reconnect");
                            }
                        });
                    });
                    return;
                }
            }

            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                _capsule.UpdateAudioLevel(0.0);
                PlayCue(MB_ICONHAND);
                string humanErr = FormatHumanMicError(err);
                _capsule.ShowAnswer(humanErr, "", AnswerCardSeverity.Error);
                if (_handsFreeEnabled && !_userMuted && _recorder.IsRecording)
                {
                    UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                }
                else
                {
                    if (!_handsFreeEnabled || _userMuted) _duckingMonitor.SetPaused(true);
                    UpdateUi(CapsuleState.Error, Truncate(humanErr, 58));
                }
            });
        }

        private static string FormatHumanMicError(string err)
        {
            string trimmed = (err ?? "").Trim();
            if (string.IsNullOrEmpty(trimmed) ||
                trimmed.IndexOf("(код ", StringComparison.OrdinalIgnoreCase) >= 0 ||
                trimmed.IndexOf("waveIn", StringComparison.OrdinalIgnoreCase) >= 0 ||
                trimmed.IndexOf("MMSYSERR", StringComparison.OrdinalIgnoreCase) >= 0 ||
                trimmed.IndexOf("error:", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return ErrorHumanizer.HumanizeMicError(0, trimmed);
            }
            return trimmed;
        }

        private void OnDialogWindowTimerTick(object sender, EventArgs e)
        {
            if (_exiting || _disposed)
            {
                _dialogWindowTimer.Stop();
                try { _recorder.DialogActiveMode = false; } catch { }
                return;
            }

            bool isWakeWordMode = string.Equals(_listeningMode, UserSettings.ModeWakeWord, StringComparison.OrdinalIgnoreCase);
            bool isPttMode = string.Equals(_listeningMode, UserSettings.ModePushToTalk, StringComparison.OrdinalIgnoreCase);

            // GetConversationWindowRemainingSeconds enforces the Dialog Freeze/Hold Invariant:
            // while _recorder.IsSpeechActive || _isAsrPreGateRunning || _isTaskExecuting,
            // remaining seconds stay frozen (>= 5s floor) and NEVER decrement or expire mid-turn.
            int remSec = GetConversationWindowRemainingSeconds();
            bool convOpen = (remSec > 0);

            if (!isWakeWordMode)
            {
                _capsule.SetWakeDialogCountdown(0);
                _capsule.SetWakeDialogHint(false);
                if (!convOpen || isPttMode)
                {
                    _dialogWindowTimer.Stop();
                    try { _recorder.DialogActiveMode = false; } catch { }
                }
                else
                {
                    try { _recorder.DialogActiveMode = true; } catch { }
                }
                return;
            }

            if (!convOpen)
            {
                _dialogWindowTimer.Stop();
                try { _recorder.DialogActiveMode = false; } catch { }
                _capsule.SetWakeDialogCountdown(0);
                _capsule.SetWakeDialogHint(false);
                if (CurrentState == CapsuleState.Listening)
                {
                    UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                }
            }
            else
            {
                try { _recorder.DialogActiveMode = true; } catch { }
                _capsule.SetWakeDialogHint(true);
                _capsule.SetWakeDialogCountdown(remSec);
            }
        }

        private void OnHideRequested()
        {
            if (_exiting || _disposed) return;
            // Non-canceling minimize/hide: NEVER call CancelWork() here (use Stop button for cancellation)
            if (CurrentState == CapsuleState.Working || CurrentState == CapsuleState.Retrying || _isTaskExecuting)
            {
                if (_settings.CompactMode)
                {
                    _capsule.SetCompactExpanded(false, false);
                }
                else
                {
                    _capsule.Hide();
                }
            }
            else
            {
                _capsule.Hide();
            }
        }

        private void OnRetryRequested(string command)
        {
            if (_exiting || _disposed) return;
            string cmd = (command ?? "").Trim();
            if (string.IsNullOrEmpty(cmd)) return;

            ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
            TrayLogger.Log("RETRY_CMD: " + SecurityPolicy.ScrubSpokenCredentialsForLog(cmd));
            RecordEngineVoiceTurnSafe("user", cmd, "retry");
            ClearPendingAsrQueue();
            RunAgentAsync(cmd, null, false, null);
        }

        private void OnEditTranscriptRequested(string transcript)
        {
            if (_exiting || _disposed) return;
            string text = (transcript ?? "").Trim();
            if (string.IsNullOrEmpty(text))
            {
                lock (_lastCmdLock)
                {
                    text = _lastUserCommand;
                }
            }
            _capsule.FocusInputWithText(text, true);
        }

        private void OnCapsulePositionChanged(double left, double top)
        {
            if (_exiting || double.IsNaN(left) || double.IsNaN(top) || double.IsInfinity(left) || double.IsInfinity(top)) return;
            _settings.AnchorPreset = UserSettings.AnchorCustom;
            _settings.CustomLeft = left;
            _settings.CustomTop = top;
            _capsule.SetAnchorPresetHint(UserSettings.AnchorCustom);
            SaveSettingsAsync();
            UpdateAllMenuChecks();
        }

        private void OnSettingsMenuRequested()
        {
            if (_exiting || _disposed) return;
            try
            {
                if (!_trayInitialized)
                {
                    InitializeTrayDeferred();
                }
                if (_menu == null) return;
                EnsureTrayMenuPopulated();

                IntPtr fgTarget = _menu.Handle;
                if (fgTarget == IntPtr.Zero) fgTarget = GetCachedCapsuleHwnd();
                if (fgTarget != IntPtr.Zero)
                {
                    try { NativeMethods.SetForegroundWindow(fgTarget); } catch { }
                }

                NativeMethods.POINT pt;
                if (NativeMethods.GetCursorPos(out pt))
                {
                    _menu.Show(pt.X, pt.Y);
                }
                else
                {
                    _menu.Show(WinForms.Cursor.Position);
                }
            }
            catch { }
        }

        private void OnAudioLevelChanged(double level01)
        {
            if (_exiting || _disposed) return;
            double clamped = level01;
            if (clamped < 0.0) clamped = 0.0;
            else if (clamped > 1.0) clamped = 1.0;

            Interlocked.Exchange(ref _latestAudioLevelBits, BitConverter.DoubleToInt64Bits(clamped));
            if (Interlocked.CompareExchange(ref _levelDispatchPending, 1, 0) == 0)
            {
                SafeBeginInvoke(DispatcherPriority.Render, delegate
                {
                    Interlocked.Exchange(ref _levelDispatchPending, 0);
                    if (_exiting || _disposed || CurrentState != CapsuleState.Listening) return;
                    double lvl = BitConverter.Int64BitsToDouble(Interlocked.Read(ref _latestAudioLevelBits));
                    _capsule.UpdateAudioLevel(lvl);
                });
            }
        }

        private void SetListeningMode(string mode)
        {
            if (string.IsNullOrEmpty(mode)) mode = UserSettings.ModeWakeWord;
            _listeningMode = mode;
            _settings.ListeningMode = mode;
            SaveSettingsAsync();

            bool wantContinuous = !string.Equals(mode, UserSettings.ModePushToTalk, StringComparison.OrdinalIgnoreCase);
            _handsFreeEnabled = wantContinuous && !_userMuted;
            _recorder.ContinuousMode = wantContinuous && !_userMuted;

            TrayLogger.Log("LISTENING_MODE=" + mode + " user_muted=" + _userMuted);
            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                ApplySettingsToCapsule();
                UpdateAllMenuChecks();

                int remSec = GetConversationWindowRemainingSeconds();
                if (!string.Equals(mode, UserSettings.ModeWakeWord, StringComparison.OrdinalIgnoreCase))
                {
                    _capsule.SetWakeDialogCountdown(0);
                    _capsule.SetWakeDialogHint(false);
                    if (!wantContinuous || remSec <= 0)
                    {
                        _dialogWindowTimer.Stop();
                        try { _recorder.DialogActiveMode = false; } catch { }
                    }
                    else
                    {
                        try { _recorder.DialogActiveMode = true; } catch { }
                        _dialogWindowTimer.Stop();
                        _dialogWindowTimer.Interval = TimeSpan.FromSeconds(1.0);
                        _dialogWindowTimer.Start();
                    }
                }
                else
                {
                    try { _recorder.DialogActiveMode = (remSec > 0); } catch { }
                    _capsule.SetWakeDialogHint(remSec > 0);
                    _capsule.SetWakeDialogCountdown(remSec);
                    if (remSec > 0)
                    {
                        _dialogWindowTimer.Stop();
                        _dialogWindowTimer.Interval = TimeSpan.FromSeconds(1.0);
                        _dialogWindowTimer.Start();
                    }
                    else
                    {
                        _dialogWindowTimer.Stop();
                    }
                }

                if (wantContinuous)
                {
                    if (_userMuted)
                    {
                        _duckingMonitor.SetPaused(true);
                        TrayLogger.Log("LISTENING_MODE_KEPT_MUTED mode=" + mode);
                        if (CurrentState == CapsuleState.Listening || CurrentState == CapsuleState.Standby)
                        {
                            UpdateUi(CapsuleState.Standby, "Микрофон выкл · " + _capsule.HotkeyLabel);
                        }
                    }
                    else
                    {
                        _duckingMonitor.SetPaused(false);
                        if (!_recorder.IsRecording && HasAnyAiBrainConfigured())
                        {
                            StartListening(true, "mode_switch");
                        }
                        else
                        {
                            if (_liveAsr != null && _settings.EnableLiveStreaming && HasGeminiApiKeyAvailable())
                            {
                                _liveAsr.IsEnabled = true;
                                TryEnsureLiveAsrStartedThrottled();
                            }
                            if (CurrentState == CapsuleState.Listening)
                            {
                                UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                            }
                        }
                    }
                }
                else
                {
                    if (_recorder.IsRecording)
                    {
                        _recorder.Stop(false);
                    }
                    StopLiveAsrSessionSafe();
                    _duckingMonitor.SetPaused(true);
                    if (CurrentState == CapsuleState.Listening || CurrentState == CapsuleState.Standby)
                    {
                        UpdateUi(CapsuleState.Standby, "По кнопке · " + _capsule.HotkeyLabel);
                    }
                }
            });
        }

        private void ToggleCompactMode()
        {
            _settings.CompactMode = !_settings.CompactMode;
            SaveSettingsAsync();
            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                ApplySettingsToCapsule();
                UpdateAllMenuChecks();
            });
        }

        private void SetAnchorPreset(string preset)
        {
            _settings.AnchorPreset = preset;
            _settings.CustomLeft = double.NaN;
            _settings.CustomTop = double.NaN;
            SaveSettingsAsync();
            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                ApplySettingsToCapsule();
                _capsule.ShowAtPreferredAnchor(false);
                SetCachedCapsuleHwnd(_capsule.WindowHandle);
                UpdateAllMenuChecks();
            });
        }

        private void ToggleClickThroughIdle()
        {
            _settings.ClickThroughIdle = !_settings.ClickThroughIdle;
            SaveSettingsAsync();
            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                ApplySettingsToCapsule();
                UpdateAllMenuChecks();
            });
        }

        private void ToggleExcludeFromCapture()
        {
            _settings.ExcludeFromCapture = !_settings.ExcludeFromCapture;
            SaveSettingsAsync();
            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                ApplySettingsToCapsule();
                UpdateAllMenuChecks();
            });
        }

        private void ToggleScreenOverlay()
        {
            _settings.EnableScreenOverlay = !_settings.EnableScreenOverlay;
            SaveSettingsAsync();
            TrayLogger.Log("SCREEN_OVERLAY_ENABLED=" + _settings.EnableScreenOverlay);
            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                if (_settings.EnableScreenOverlay)
                {
                    InitializeOverlayDeferred();
                }
                else
                {
                    CloseOverlaySafe();
                }
                UpdateAllMenuChecks();
            });
        }

        private void SetMicHotkey(uint mods, uint vk)
        {
            _settings.HotkeyMods = mods;
            _settings.HotkeyVk = vk;
            _settings.Normalize();
            SaveSettingsAsync();
            TrayLogger.Log("HOTKEY_MIC=" + FormatHotkeyCombo(_settings.HotkeyMods, _settings.HotkeyVk));
            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                ApplySettingsToCapsule();
                if (_listenItem != null) _listenItem.Text = "Микрофон (" + _capsule.HotkeyLabel + ")";
                UpdateAllMenuChecks();
                if (CurrentState == CapsuleState.Standby)
                {
                    string prefix = string.Equals(_listeningMode, UserSettings.ModePushToTalk, StringComparison.OrdinalIgnoreCase)
                        ? "По кнопке · "
                        : "Готов · ";
                    UpdateUi(CapsuleState.Standby, prefix + _capsule.HotkeyLabel);
                }
            });
        }

        private void SetTypeHotkey(uint mods, uint vk)
        {
            _settings.TypeHotkeyMods = mods;
            _settings.TypeHotkeyVk = vk;
            _settings.Normalize();
            SaveSettingsAsync();
            TrayLogger.Log("HOTKEY_TYPE=" + FormatHotkeyCombo(_settings.TypeHotkeyMods, _settings.TypeHotkeyVk));
            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                ApplySettingsToCapsule();
                if (_typeHotkeyInfoItem != null)
                {
                    _typeHotkeyInfoItem.Text = "Ввод текста: " + FormatHotkeyCombo(_settings.TypeHotkeyMods, _settings.TypeHotkeyVk);
                }
                UpdateAllMenuChecks();
            });
        }

        private void SetAnswerAutoHideSec(int seconds)
        {
            _settings.AnswerAutoHideSec = seconds;
            _settings.Normalize();
            SaveSettingsAsync();
            TrayLogger.Log("ANSWER_AUTOHIDE_SEC=" + _settings.AnswerAutoHideSec);
            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                ApplySettingsToCapsule();
                UpdateAllMenuChecks();
            });
        }

        private void SetDialogTimeoutSec(int seconds)
        {
            _settings.DialogTimeoutSec = seconds;
            _settings.Normalize();
            SaveSettingsAsync();
            TrayLogger.Log("DIALOG_TIMEOUT_SEC=" + _settings.DialogTimeoutSec);
            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                _capsule.SetDialogTimeoutSeconds(_settings.DialogTimeoutSec);
                UpdateAllMenuChecks();
                if (string.Equals(_listeningMode, UserSettings.ModeWakeWord, StringComparison.OrdinalIgnoreCase))
                {
                    int remSec = GetConversationWindowRemainingSeconds();
                    _capsule.SetWakeDialogHint(remSec > 0);
                    _capsule.SetWakeDialogCountdown(remSec);
                }
            });
        }

        private void SetModelTier(ModelTier tier)
        {
            _client.ActiveTier = tier;
            _settings.SetModelTierEnum(tier);
            SaveSettingsAsync();
            string friendly = GetFriendlyModelTierName(tier);
            TrayLogger.Log("MODEL_SWITCH: Tier=" + tier + " (" + _client.ActiveModelLabel + ")");
            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                UpdateAllMenuChecks();
                if (CurrentState == CapsuleState.Standby)
                {
                    UpdateUi(CapsuleState.Standby, "Модель: " + friendly);
                }
                RefreshTruthfulBrainBadgeAndFailoverOnUi(true, true);
            });
        }

        private void ToggleSoundCues()
        {
            _soundCuesEnabled = !_soundCuesEnabled;
            _settings.SoundCuesEnabled = _soundCuesEnabled;
            SaveSettingsAsync();
            if (_soundCuesItem != null) _soundCuesItem.Checked = _soundCuesEnabled;
            TrayLogger.Log("SOUND_CUES=" + _soundCuesEnabled);
            if (_soundCuesEnabled) PlayCue(MB_OK);
        }

        private void PlayCue(uint beepType)
        {
            if (!_soundCuesEnabled) return;
            try { NativeMethods.MessageBeep(beepType); } catch { }
        }

        private void ToggleVisibility()
        {
            if (_exiting || _disposed) return;
            if (_capsule.IsVisible)
            {
                _capsule.Hide();
            }
            else
            {
                ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
                _capsule.ShowAtPreferredAnchor(false);
                SetCachedCapsuleHwnd(_capsule.WindowHandle);
            }
        }

        private void OnGlobalHotkeyPressed()
        {
            if (_exiting || _disposed) return;
            ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
            if (!_capsule.IsVisible)
            {
                _capsule.ShowAtPreferredAnchor(false);
                SetCachedCapsuleHwnd(_capsule.WindowHandle);
                if (_userMuted)
                {
                    TrayLogger.Log("HOTKEY_SHOW_KEPT_MUTED user_muted=True");
                    return;
                }
                if (!_recorder.IsRecording)
                {
                    bool continuous = !string.Equals(_listeningMode, UserSettings.ModePushToTalk, StringComparison.OrdinalIgnoreCase);
                    StartListening(continuous, "hotkey_show");
                }
                return;
            }
            HandleMicToggle("hotkey");
        }

        private void OnTypeHotkeyPressed()
        {
            if (_exiting || _disposed) return;
            ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
            if (!_capsule.IsVisible)
            {
                _capsule.ShowAtPreferredAnchor(false);
                SetCachedCapsuleHwnd(_capsule.WindowHandle);
            }
            _capsule.SetCompactExpanded(true, true);
        }

        private void OnCapsuleMicToggled()
        {
            HandleMicToggle("button");
        }

        private void HandleMicToggle(string reason)
        {
            if (_exiting || _disposed) return;
            string safeReason = string.IsNullOrEmpty(reason) ? "unknown" : reason;
            bool isPtt = string.Equals(_listeningMode, UserSettings.ModePushToTalk, StringComparison.OrdinalIgnoreCase);

            if (CurrentState == CapsuleState.Working || CurrentState == CapsuleState.Retrying || _isTaskExecuting)
            {
                TrayLogger.Log("MIC_STOP_WORK reason=" + safeReason);
                ClearActiveMissionAndHud();
                CancelWork(false);
                if (_handsFreeEnabled && !_userMuted && _recorder.IsRecording)
                {
                    UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                }
                else
                {
                    UpdateUi(CapsuleState.Standby, "Остановлено · " + _capsule.HotkeyLabel);
                }
            }
            else if (CurrentState == CapsuleState.Listening || _recorder.IsRecording)
            {
                if (isPtt)
                {
                    TrayLogger.Log("MIC_PTT_SUBMIT reason=" + safeReason);
                    if (_liveAsr != null && _liveAsr.IsEnabled && _liveAsr.IsConnected)
                    {
                        try { _liveAsr.NotifySpeechEnded(); } catch { }
                    }
                    _recorder.Stop(true);
                }
                else
                {
                    _userMuted = true;
                    TrayLogger.Log("MIC_STOP_USER reason=" + safeReason + " mode=" + _listeningMode + " user_muted=True");
                    CancelWork(false);
                    StopLiveAsrSessionSafe();
                    _handsFreeEnabled = false;
                    _recorder.ContinuousMode = false;
                    _recorder.Stop(false);
                    _duckingMonitor.SetPaused(true);
                    CloseConversationWindow();
                    UpdateUi(CapsuleState.Standby, "Микрофон выкл · " + _capsule.HotkeyLabel);
                }
            }
            else
            {
                Interlocked.Exchange(ref _micReconnectAttempt, 0);
                if (string.Equals(safeReason, "button", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(safeReason, "hotkey", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(safeReason, "tray", StringComparison.OrdinalIgnoreCase))
                {
                    _userMuted = false;
                }
                if (isPtt)
                {
                    _handsFreeEnabled = false;
                    StartListening(false, safeReason);
                }
                else
                {
                    _handsFreeEnabled = true;
                    StartListening(true, safeReason);
                }
            }
        }

        private void StartListening(bool continuous, string reason)
        {
            if (_exiting || _disposed) return;
            string safeReason = string.IsNullOrEmpty(reason) ? "unknown" : reason;
            bool isExplicitUserReason =
                string.Equals(safeReason, "button", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(safeReason, "hotkey", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(safeReason, "tray", StringComparison.OrdinalIgnoreCase);

            if (isExplicitUserReason)
            {
                _userMuted = false;
            }
            else if (_userMuted)
            {
                TrayLogger.Log("MIC_START_BLOCKED_USER_MUTED reason=" + safeReason);
                return;
            }

            if (_micPausedForSettingsDictation &&
                !string.Equals(safeReason, "settings_dictation_resume", StringComparison.OrdinalIgnoreCase))
            {
                _micWasRecordingBeforeSettingsPause = true;
                _micWasContinuousBeforeSettingsPause = continuous;
                TrayLogger.Log("MIC_START_DEFERRED_SETTINGS_DICTATION reason=" + safeReason);
                return;
            }

            ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
            if (!_capsule.IsVisible)
            {
                _capsule.ShowAtPreferredAnchor(false);
                SetCachedCapsuleHwnd(_capsule.WindowHandle);
            }

            _handsFreeEnabled = continuous;
            _recorder.ContinuousMode = continuous;
            _recorder.FastBargeInMode = false;
            _recorder.DictationPauseToleranceActive = false;
            try
            {
                if (_liveAsr != null)
                {
                    _liveAsr.DictationPauseToleranceActive = false;
                }
            }
            catch { }
            _duckingMonitor.Start();
            _duckingMonitor.SetPaused(false);

            if (_recorder.Start())
            {
                MarkActivity();
                if (_liveAsr != null && _settings.EnableLiveStreaming && HasGeminiApiKeyAvailable() && !_userMuted)
                {
                    _liveAsr.IsEnabled = true;
                    TryEnsureLiveAsrStartedThrottled();
                }
                TrayLogger.Log(string.Format(
                    "MIC_START continuous={0} mode={1} reason={2}",
                    continuous,
                    _listeningMode,
                    safeReason));
                PlayCue(MB_OK);
                UpdateUi(CapsuleState.Listening, GetListeningDetailText());
            }
        }

        private string GetListeningDetailText()
        {
            if (string.Equals(_listeningMode, UserSettings.ModeWakeWord, StringComparison.OrdinalIgnoreCase))
            {
                int remSec = GetConversationWindowRemainingSeconds();
                return remSec > 0 ? ("Диалог · " + remSec + "с") : "Скажи «Скайдайв»";
            }
            if (string.Equals(_listeningMode, UserSettings.ModePushToTalk, StringComparison.OrdinalIgnoreCase))
            {
                return "Говорите…";
            }
            return "Слушаю всё";
        }

        private int GetConversationWindowMaxSeconds()
        {
            int sec = (_settings != null) ? _settings.DialogTimeoutSec : UserSettings.DefaultDialogTimeoutSec;
            if (sec < UserSettings.MinDialogTimeoutSec) sec = UserSettings.MinDialogTimeoutSec;
            else if (sec > UserSettings.MaxDialogTimeoutSec) sec = UserSettings.MaxDialogTimeoutSec;
            return sec;
        }

        private ulong GetConversationWindowMs()
        {
            return (ulong)GetConversationWindowMaxSeconds() * 1000UL;
        }

        private bool IsDialogActivityHeld()
        {
            bool speechActive = false;
            try { speechActive = (_recorder != null && _recorder.IsSpeechActive); } catch { }
            return speechActive || _isAsrPreGateRunning || _isTaskExecuting;
        }

        private int ComputeRemainingSecondsFromMs(ulong remMs)
        {
            if (remMs == 0UL) return 0;
            int maxSec = GetConversationWindowMaxSeconds();
            int remSec = (int)((remMs + 999UL) / 1000UL);
            if (remSec < 1) remSec = 1;
            if (remSec > maxSec) remSec = maxSec;
            return remSec;
        }

        internal static ulong ComputeNextDialogRemainingMs(
            bool dialogOpen,
            ulong currentRemainingMs,
            ulong lastRefTickMs,
            bool wasFrozen,
            ulong nowTickMs,
            bool isHeld,
            ulong maxWindowMs,
            out bool nextOpen,
            out bool nextFrozen)
        {
            if (!dialogOpen || maxWindowMs == 0UL)
            {
                nextOpen = false;
                nextFrozen = false;
                return 0UL;
            }

            ulong rem = currentRemainingMs;
            if (rem > maxWindowMs) rem = maxWindowMs;

            if (isHeld)
            {
                if (!wasFrozen && lastRefTickMs > 0UL && nowTickMs >= lastRefTickMs)
                {
                    ulong elapsed = nowTickMs - lastRefTickMs;
                    if (elapsed >= rem)
                    {
                        nextOpen = false;
                        nextFrozen = false;
                        return 0UL;
                    }
                    rem -= elapsed;
                }

                ulong floorMs = DialogActiveFreezeFloorMs < maxWindowMs ? DialogActiveFreezeFloorMs : maxWindowMs;
                if (rem < floorMs) rem = floorMs;
                nextOpen = true;
                nextFrozen = true;
                return rem;
            }

            if (wasFrozen)
            {
                // Resuming countdown after speech/ASR/task completes: preserve full remaining ms from nowTickMs
                nextOpen = (rem > 0UL);
                nextFrozen = false;
                return nextOpen ? rem : 0UL;
            }

            if (lastRefTickMs > 0UL && nowTickMs >= lastRefTickMs)
            {
                ulong elapsed = nowTickMs - lastRefTickMs;
                if (elapsed >= rem)
                {
                    nextOpen = false;
                    nextFrozen = false;
                    return 0UL;
                }
                rem -= elapsed;
            }

            nextOpen = (rem > 0UL);
            nextFrozen = false;
            return nextOpen ? rem : 0UL;
        }

        private int GetConversationWindowRemainingSeconds()
        {
            ulong maxMs = GetConversationWindowMs();
            ulong remMs;
            lock (_dialogLock)
            {
                ulong now = NativeMethods.GetTickCount64();
                bool isHeld = IsDialogActivityHeld();
                bool nextOpen;
                bool nextFrozen;
                remMs = ComputeNextDialogRemainingMs(
                    _dialogOpen,
                    _dialogRemainingMs,
                    _dialogLastRefTickMs,
                    _dialogFrozen,
                    now,
                    isHeld,
                    maxMs,
                    out nextOpen,
                    out nextFrozen);
                _dialogOpen = nextOpen;
                _dialogRemainingMs = remMs;
                _dialogFrozen = nextFrozen;
                _dialogLastRefTickMs = now;
            }

            int remSec = ComputeRemainingSecondsFromMs(remMs);
            try { _recorder.DialogActiveMode = (remSec > 0); } catch { }
            return remSec;
        }

        private bool SyncDialogStateAndRecorderMode()
        {
            return GetConversationWindowRemainingSeconds() > 0;
        }

        private bool IsConversationWindowOpen()
        {
            return GetConversationWindowRemainingSeconds() > 0;
        }

        private bool IsWakeWordRequired(bool conversationWindowOpen)
        {
            return string.Equals(_listeningMode, UserSettings.ModeWakeWord, StringComparison.OrdinalIgnoreCase) &&
                   !conversationWindowOpen;
        }

        private void CloseConversationWindow()
        {
            lock (_dialogLock)
            {
                _dialogOpen = false;
                _dialogRemainingMs = 0UL;
                _dialogLastRefTickMs = 0UL;
                _dialogFrozen = false;
            }
            try { _recorder.DialogActiveMode = false; } catch { }
            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                _dialogWindowTimer.Stop();
                _capsule.SetWakeDialogCountdown(0);
                _capsule.SetWakeDialogHint(false);
            });
        }

        private int EnsureMinConversationRemainingSeconds(int minSeconds)
        {
            int maxSec = GetConversationWindowMaxSeconds();
            int targetSec = minSeconds < maxSec ? minSeconds : maxSec;
            if (targetSec < 1) targetSec = 1;
            ulong targetMs = (ulong)targetSec * 1000UL;
            ulong maxMs = (ulong)maxSec * 1000UL;

            ulong now;
            ulong remMs;
            lock (_dialogLock)
            {
                now = NativeMethods.GetTickCount64();
                bool isHeld = IsDialogActivityHeld();
                bool nextOpen;
                bool nextFrozen;
                remMs = ComputeNextDialogRemainingMs(
                    _dialogOpen,
                    _dialogRemainingMs,
                    _dialogLastRefTickMs,
                    _dialogFrozen,
                    now,
                    isHeld,
                    maxMs,
                    out nextOpen,
                    out nextFrozen);
                if (!nextOpen || remMs < targetMs)
                {
                    remMs = targetMs;
                }
                _dialogOpen = true;
                _dialogRemainingMs = remMs;
                _dialogLastRefTickMs = now;
                _dialogFrozen = isHeld || nextFrozen;
            }

            Interlocked.Exchange(ref _lastActivityTickMs, (long)now);
            _trimmedDuringCurrentIdle = false;
            _lohCompactedDuringCurrentIdle = false;
            _ocrTrimmedDuringCurrentIdle = false;
            _sidecarUnloadedDuringCurrentIdle = false;

            int remSec = ComputeRemainingSecondsFromMs(remMs);
            try { _recorder.DialogActiveMode = (remSec > 0); } catch { }

            if (!string.Equals(_listeningMode, UserSettings.ModePushToTalk, StringComparison.OrdinalIgnoreCase))
            {
                SafeBeginInvoke(delegate
                {
                    if (_exiting || _disposed) return;
                    if (string.Equals(_listeningMode, UserSettings.ModeWakeWord, StringComparison.OrdinalIgnoreCase))
                    {
                        _capsule.SetWakeDialogHint(true);
                        _capsule.SetWakeDialogCountdown(remSec);
                    }
                    _dialogWindowTimer.Stop();
                    _dialogWindowTimer.Interval = TimeSpan.FromSeconds(1.0);
                    _dialogWindowTimer.Start();
                });
            }

            return remSec;
        }

        private void MarkActivity()
        {
            Interlocked.Exchange(ref _lastActivityTickMs, (long)NativeMethods.GetTickCount64());
            _trimmedDuringCurrentIdle = false;
            _lohCompactedDuringCurrentIdle = false;
            _ocrTrimmedDuringCurrentIdle = false;
            _sidecarUnloadedDuringCurrentIdle = false;
        }

        private void MarkConversationCommand()
        {
            ulong fullMs = GetConversationWindowMs();
            ulong now;

            lock (_dialogLock)
            {
                now = NativeMethods.GetTickCount64();
                bool isHeld = IsDialogActivityHeld();
                _dialogOpen = true;
                _dialogRemainingMs = fullMs;
                _dialogLastRefTickMs = now;
                _dialogFrozen = isHeld;
            }

            Interlocked.Exchange(ref _lastActivityTickMs, (long)now);
            _trimmedDuringCurrentIdle = false;
            _lohCompactedDuringCurrentIdle = false;
            _ocrTrimmedDuringCurrentIdle = false;
            _sidecarUnloadedDuringCurrentIdle = false;

            int remSec = ComputeRemainingSecondsFromMs(fullMs);
            try { _recorder.DialogActiveMode = (remSec > 0); } catch { }

            if (!string.Equals(_listeningMode, UserSettings.ModePushToTalk, StringComparison.OrdinalIgnoreCase))
            {
                SafeBeginInvoke(delegate
                {
                    if (_exiting || _disposed) return;
                    int curRem = GetConversationWindowRemainingSeconds();
                    if (string.Equals(_listeningMode, UserSettings.ModeWakeWord, StringComparison.OrdinalIgnoreCase))
                    {
                        _capsule.SetWakeDialogHint(curRem > 0);
                        _capsule.SetWakeDialogCountdown(curRem);
                        if (CurrentState == CapsuleState.Listening)
                        {
                            _capsule.ApplyState(CapsuleState.Listening, GetListeningDetailText());
                        }
                    }
                    _dialogWindowTimer.Stop();
                    _dialogWindowTimer.Interval = TimeSpan.FromSeconds(1.0);
                    _dialogWindowTimer.Start();
                });
            }
        }

        private void OnRecordingFinishedEx(byte[] wavBytes, bool hadSpeech, RecordedUtteranceMeta meta)
        {
            if (_exiting || _disposed) return;

            ResetDictationPauseToleranceSafe();
            SyncSoftVadPreFilter();
            SyncDialogStateAndRecorderMode();

            if (!hadSpeech || wavBytes == null || wavBytes.Length < 4000)
            {
                if (_liveAsr != null)
                {
                    try { _liveAsr.NotifyLocalUtteranceDroppedAsNoise(); } catch { }
                }
                if (!_handsFreeEnabled)
                {
                    _duckingMonitor.SetPaused(true);
                    TrayLogger.Log("MIC_SILENT_CANCEL bytes=" + (wavBytes != null ? wavBytes.Length : 0));
                    SafeBeginInvoke(delegate
                    {
                        if (!_exiting && !_disposed && CurrentState == CapsuleState.Listening)
                        {
                            _capsule.UpdateAudioLevel(0.0);
                            UpdateUi(CapsuleState.Standby, "Готов · " + _capsule.HotkeyLabel);
                        }
                    });
                }
                return;
            }

            if (_micPausedForSettingsDictation)
            {
                return;
            }

            if (_userMuted && !string.Equals(_listeningMode, UserSettings.ModePushToTalk, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Interlocked.Exchange(ref _micReconnectAttempt, 0);

            RecordedUtteranceMeta safeMeta = EnsureMeta(meta, wavBytes.Length);
            bool isExplicitPtt = string.Equals(_listeningMode, UserSettings.ModePushToTalk, StringComparison.OrdinalIgnoreCase);

            // v10 Streaming ASR deduplication: NEVER double-execute an utterance already handled by LiveStreamingAsr!
            if (TryConsumeWavDuplicateOfLiveAsr(safeMeta))
            {
                TrayLogger.Log("WAV_DEDUP_LIVE_ASR wav_bytes=" + wavBytes.Length + " voiced_ms=" + safeMeta.VoicedMs);
                return;
            }

            // C4 FIX: When LiveStreamingAsr is active & connected, hold WAV fallback for a 450ms cancellable grace
            // window so LiveStreamingAsr.FinalTranscriptReady (~150-360ms) wins cleanly with zero double execution!
            if (_liveAsr != null && _liveAsr.IsEnabled && _liveAsr.IsConnected)
            {
                HoldWavForLiveAsrGrace(wavBytes, safeMeta, isExplicitPtt);
                return;
            }

            DispatchWavUtteranceNow(wavBytes, safeMeta, isExplicitPtt, IntPtr.Zero);
        }

        private void DispatchWavUtteranceNow(byte[] wavBytes, RecordedUtteranceMeta safeMeta, bool isExplicitPtt, IntPtr targetHwndOverride)
        {
            if (_exiting || _disposed || wavBytes == null || wavBytes.Length < 4000) return;

            bool shouldBargeIn = false;
            bool queuedPending = false;
            int originGen = 0;
            int myBargeGen = 0;
            string prevCmd = "";
            CancellationTokenSource bargeCts = null;
            CancellationTokenSource oldBargeCts = null;

            lock (_dispatchLock)
            {
                if (_exiting || _disposed) return;

                // Strictly distinguish confirmed task execution from in-flight ASR pre-gate
                bool isConfirmedExecuting = _isTaskExecuting ||
                                            (!_isAsrPreGateRunning &&
                                             (CurrentState == CapsuleState.Working || CurrentState == CapsuleState.Retrying));

                if (isConfirmedExecuting && IsTaskRunning())
                {
                    if (wavBytes.Length < MinStopBargeInBytes)
                    {
                        TrayLogger.Log("BARGE_IN_TOO_SHORT wav_bytes=" + wavBytes.Length);
                        return;
                    }

                    shouldBargeIn = true;
                    originGen = CurrentTaskGen();
                    myBargeGen = Interlocked.Increment(ref _bargeInGen);
                    prevCmd = _activeCommandText ?? "";
                    bargeCts = new CancellationTokenSource();
                    lock (_bargeInLock)
                    {
                        oldBargeCts = _bargeInCts;
                        _bargeInCts = bargeCts;
                    }
                }
                else if (_isAsrPreGateRunning && !isConfirmedExecuting && !isExplicitPtt)
                {
                    // P0 FIX (66/147 self-cancel): NEVER cancel in-flight ASR for non-PTT clips!
                    // Queue into bounded _pendingAsrQueue (cap=2) with <=700ms PCM coalescing & weak-drop.
                    IntPtr queueHwnd = targetHwndOverride;
                    if (queueHwnd == IntPtr.Zero)
                    {
                        ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
                        queueHwnd = ScreenAndUia.LastExternalHwnd;
                    }
                    EnqueuePendingAsrLocked(wavBytes, safeMeta, queueHwnd);
                    queuedPending = true;
                }
            }

            if (queuedPending)
            {
                MarkActivity();
                return;
            }

            if (shouldBargeIn)
            {
                if (oldBargeCts != null)
                {
                    try { oldBargeCts.Cancel(); } catch { }
                }

                RecordWavUtteranceDispatched();
                TrayLogger.Log("MIC_BARGE_IN wav_bytes=" + wavBytes.Length + " origin_gen=" + originGen);
                bool queued = false;
                try
                {
                    queued = ThreadPool.QueueUserWorkItem(delegate
                    {
                        RunBargeInWorker(wavBytes, safeMeta, originGen, myBargeGen, prevCmd, bargeCts);
                    });
                }
                catch (Exception ex)
                {
                    TrayLogger.Log("BARGE_IN_QUEUE_ERR: " + ex.Message);
                }
                if (!queued)
                {
                    lock (_bargeInLock)
                    {
                        if (object.ReferenceEquals(_bargeInCts, bargeCts)) _bargeInCts = null;
                    }
                    try { bargeCts.Dispose(); } catch { }
                }
                return;
            }

            if (isExplicitPtt)
            {
                ClearPendingAsrQueue();
                if (!_recorder.IsRecording)
                {
                    _duckingMonitor.SetPaused(true);
                }
            }

            RecordWavUtteranceDispatched();
            TrayLogger.Log(string.Format(
                "MIC_CAPTURED wav_bytes={0} ptt={1} voiced_ms={2} peak={3:0.0}",
                wavBytes.Length,
                isExplicitPtt,
                safeMeta.VoicedMs,
                safeMeta.PeakBandRms));
            MarkActivity();
            if (targetHwndOverride == IntPtr.Zero)
            {
                ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
            }

            HeldIncompleteClause pinnedHold = TryPinActiveIncompleteHoldForWav();
            if (pinnedHold != null)
            {
                IntPtr capturedHwnd = (targetHwndOverride != IntPtr.Zero) ? targetHwndOverride : ScreenAndUia.LastExternalHwnd;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    RunWavContinuationMergeWorker(wavBytes, safeMeta, isExplicitPtt, capturedHwnd, pinnedHold);
                });
                return;
            }

            Task<ScreenContext> wavSpecTask;
            ulong wavSpecTickMs;
            if (TryTakeFreshLiveSpeculativeCapture(targetHwndOverride, out wavSpecTask, out wavSpecTickMs) && wavSpecTask != null)
            {
                try { _engine.AttachExternalSpecCapture(wavSpecTask, wavSpecTickMs); } catch { }
            }

            RunAgentAsync(null, wavBytes, isExplicitPtt, safeMeta, targetHwndOverride);
        }

        private void RunWavContinuationMergeWorker(
            byte[] wavBytes,
            RecordedUtteranceMeta safeMeta,
            bool isExplicitPtt,
            IntPtr capturedHwnd,
            HeldIncompleteClause pinnedHold)
        {
            try
            {
            if (_exiting || _disposed || wavBytes == null || wavBytes.Length < 4000) return;
            if (_userMuted && !isExplicitPtt) return;

            int voicedMs = safeMeta != null ? safeMeta.VoicedMs : 0;
            double peakBandRms = safeMeta != null ? safeMeta.PeakBandRms : 0.0;

            using (var cts = new CancellationTokenSource(12000))
            {
                try
                {
                    LocalAsrSidecar sidecarSnapshot = _localAsr;
                    if (sidecarSnapshot != null && sidecarSnapshot.IsVadReady)
                    {
                        LocalAsrResult vadOnlyRes = sidecarSnapshot.ProcessAudioWav(wavBytes, false, true, cts.Token);
                        if (_exiting || _disposed) return;
                        if (vadOnlyRes != null && vadOnlyRes.SidecarHandled && !vadOnlyRes.SpeechDetected)
                        {
                            return;
                        }
                    }

                    long asrMs;
                    string heard;
                    string asrError;
                    VoiceIntent intent = _client.TranscribeAndClassifyIntent(
                        wavBytes,
                        false,
                        true,
                        false,
                        isExplicitPtt,
                        voicedMs,
                        peakBandRms,
                        cts.Token,
                        out heard,
                        out asrMs,
                        out asrError);

                    if (_exiting || _disposed) return;
                    if (_userMuted && !isExplicitPtt) return;

                    if (intent == VoiceIntent.ApiError)
                    {
                        TrayLogger.Log("WAV_CONTINUATION_ASR_ERR: " + SecurityPolicy.ScrubSecretsForLog(asrError ?? "unknown"));
                        ulong errHeldMs;
                        HeldIncompleteClause fallbackHeld = TakeActiveIncompleteHold(out errHeldMs);
                        if (fallbackHeld != null && !_isTaskExecuting && !IsTaskRunning())
                        {
                            DispatchLiveFinalCommandNow(fallbackHeld.Text, fallbackHeld.IsExplicitPtt, fallbackHeld.TargetHwnd, 0L, "", false, true);
                        }
                        return;
                    }

                    if (intent == VoiceIntent.Ignore || string.IsNullOrWhiteSpace(heard))
                    {
                        return;
                    }

                    string normWav = VoicePolicy.NormalizeNoisyRussianTranscript(heard);
                    if (string.IsNullOrWhiteSpace(normWav) || VoicePolicy.IsPromptEchoOrTimestampHallucination(normWav))
                    {
                        return;
                    }

                    string strippedWav;
                    string cleanWav = (VoicePolicy.TryStripWakeWord(normWav, out strippedWav) && !string.IsNullOrWhiteSpace(strippedWav))
                        ? strippedWav.Trim()
                        : normWav;
                    if (string.IsNullOrEmpty(cleanWav)) return;

                    if (VoicePolicy.IsStopCommand(cleanWav))
                    {
                        CancelHeldIncompleteClause("wav_stop");
                        SafeBeginInvoke(delegate
                        {
                            if (!_exiting && !_disposed) _capsule.SetLivePartialTranscript("");
                        });
                        return;
                    }

                    ulong heldElapsedMs;
                    HeldIncompleteClause prevHeld = TakeActiveIncompleteHold(out heldElapsedMs);
                    ulong now = NativeMethods.GetTickCount64();

                    if (prevHeld != null)
                    {
                        string merged = MergeIncompleteClauseFragments(prevHeld.Text, cleanWav);
                        int nextMerges = prevHeld.MergeCount + 1;
                        IntPtr effectiveHwnd = (prevHeld.TargetHwnd != IntPtr.Zero) ? prevHeld.TargetHwnd : capturedHwnd;
                        bool effectivePtt = isExplicitPtt || prevHeld.IsExplicitPtt;
                        TrayLogger.Log(string.Format(
                            "VOICE_INCOMPLETE_MERGED src=wav_fallback hold_ms={0} merges={1} asr_ms={2} text={3}",
                            heldElapsedMs,
                            nextMerges,
                            asrMs,
                            SecurityPolicy.ScrubSpokenCredentialsForLog(merged)));

                        if (nextMerges < MaxIncompleteHoldMerges && ShouldHoldIncompleteClause(merged))
                        {
                            StartOrContinueIncompleteClauseHold(merged, effectivePtt, effectiveHwnd, prevHeld.FirstHoldTickMs, nextMerges);
                            return;
                        }

                        if (_isTaskExecuting || IsTaskRunning()) return;
                        RecordDispatchedCommandText(merged, now, true);
                        RecordEngineVoiceTurnSafe("user", merged, "wav_continuation");
                        SafeBeginInvoke(delegate
                        {
                            if (_exiting || _disposed) return;
                            _capsule.SetLivePartialTranscript("");
                            _capsule.SetRecognizingPulse(false);
                            if (effectiveHwnd == IntPtr.Zero)
                            {
                                ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
                            }
                            ClearPendingAsrQueue();
                            RunAgentAsync(merged, null, effectivePtt, null, effectiveHwnd);
                        });
                        return;
                    }

                    // Held clause was already claimed/dispatched by Live ASR while WAV was transcribing
                    string dedupedWav;
                    bool skippedWavDup;
                    bool extractedWavTail;
                    TryCheckRecentCommandTextDedup(cleanWav, now, asrMs, false, out dedupedWav, out skippedWavDup, out extractedWavTail);
                    if (skippedWavDup) return;
                    if (extractedWavTail && !string.IsNullOrWhiteSpace(dedupedWav))
                    {
                        cleanWav = dedupedWav.Trim();
                    }
                    if (_isTaskExecuting || IsTaskRunning()) return;

                    RecordDispatchedCommandText(cleanWav, now, true);
                    RecordEngineVoiceTurnSafe("user", cleanWav, "wav_continuation");
                    SafeBeginInvoke(delegate
                    {
                        if (_exiting || _disposed) return;
                        _capsule.SetLivePartialTranscript("");
                        _capsule.SetRecognizingPulse(false);
                        if (capturedHwnd == IntPtr.Zero)
                        {
                            ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
                        }
                        ClearPendingAsrQueue();
                        RunAgentAsync(cleanWav, null, isExplicitPtt, null, capturedHwnd);
                    });
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    TrayLogger.Log("WAV_CONTINUATION_MERGE_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                }
            }
            }
            finally
            {
                ReleasePinnedIncompleteHoldAfterWav(pinnedHold);
            }
        }

        private static RecordedUtteranceMeta EnsureMeta(RecordedUtteranceMeta meta, int wavBytesLen)
        {
            if (meta != null) return meta;
            ulong now = NativeMethods.GetTickCount64();
            int pcmBytes = wavBytesLen > 44 ? (wavBytesLen - 44) : 0;
            int estMs = pcmBytes / 32;
            var fallback = new RecordedUtteranceMeta();
            fallback.VoicedMs = estMs;
            fallback.PeakBandRms = 400.0;
            fallback.MeanBandRms = 250.0;
            fallback.NoiseFloor = 50.0;
            fallback.EndTickMs = now;
            fallback.StartTickMs = (now >= (ulong)estMs) ? (now - (ulong)estMs) : 0UL;
            return fallback;
        }

        private void EnqueuePendingAsrLocked(byte[] wavBytes, RecordedUtteranceMeta newMeta, IntPtr targetHwnd)
        {
            lock (_asrQueueLock)
            {
                // 1. Check PCM coalescing with the most recent queued clip (gap <= 700ms)
                if (_pendingAsrQueue.Count > 0)
                {
                    PendingAsrItem tail = _pendingAsrQueue[_pendingAsrQueue.Count - 1];
                    ulong gapMs = (newMeta.StartTickMs >= tail.Meta.EndTickMs)
                        ? (newMeta.StartTickMs - tail.Meta.EndTickMs)
                        : 0UL;
                    int tailPcmLen = (tail.WavBytes != null && tail.WavBytes.Length > 44) ? (tail.WavBytes.Length - 44) : 0;

                    if (gapMs <= AsrCoalesceGapMs && tailPcmLen < AsrCoalesceMaxPcmBytes)
                    {
                        byte[] merged = CoalesceWavClips(tail.WavBytes, wavBytes, AsrCoalesceSilenceMs, AsrCoalesceMaxPcmBytes);
                        if (merged != null)
                        {
                            tail.WavBytes = merged;
                            int combinedVoiced = tail.Meta.VoicedMs + newMeta.VoicedMs;
                            if (combinedVoiced > 0)
                            {
                                tail.Meta.MeanBandRms =
                                    ((tail.Meta.MeanBandRms * Math.Max(1, tail.Meta.VoicedMs)) +
                                     (newMeta.MeanBandRms * Math.Max(1, newMeta.VoicedMs))) /
                                    (double)(Math.Max(1, tail.Meta.VoicedMs) + Math.Max(1, newMeta.VoicedMs));
                            }
                            tail.Meta.VoicedMs = combinedVoiced;
                            if (newMeta.PeakBandRms > tail.Meta.PeakBandRms) tail.Meta.PeakBandRms = newMeta.PeakBandRms;
                            if (newMeta.EndTickMs > tail.Meta.EndTickMs) tail.Meta.EndTickMs = newMeta.EndTickMs;
                            tail.TargetHwnd = targetHwnd;
                            TrayLogger.Log(string.Format(
                                "ASR_COALESCE_MERGED gap_ms={0} wav_bytes={1} voiced_ms={2} peak={3:0.0} q_len={4}",
                                gapMs,
                                merged.Length,
                                tail.Meta.VoicedMs,
                                tail.Meta.PeakBandRms,
                                _pendingAsrQueue.Count));
                            return;
                        }
                    }
                }

                var incoming = new PendingAsrItem
                {
                    WavBytes = wavBytes,
                    Meta = newMeta,
                    TargetHwnd = targetHwnd
                };

                // 2. Bounded queue (cap=2): drop weakest by PeakBandRms * VoicedMs, NEVER kill in-flight ASR
                if (_pendingAsrQueue.Count >= MaxPendingAsrQueue)
                {
                    double incomingScore = ComputeClipStrengthScore(newMeta);
                    int weakestIdx = 0;
                    double weakestScore = ComputeClipStrengthScore(_pendingAsrQueue[0].Meta);
                    for (int i = 1; i < _pendingAsrQueue.Count; i++)
                    {
                        double sc = ComputeClipStrengthScore(_pendingAsrQueue[i].Meta);
                        if (sc < weakestScore)
                        {
                            weakestScore = sc;
                            weakestIdx = i;
                        }
                    }

                    if (incomingScore <= weakestScore)
                    {
                        TrayLogger.Log(string.Format(
                            "ASR_QUEUE_DROP_WEAK dropped=incoming score={0:0} keep_min={1:0} wav_bytes={2}",
                            incomingScore,
                            weakestScore,
                            wavBytes.Length));
                        return;
                    }

                    PendingAsrItem removed = _pendingAsrQueue[weakestIdx];
                    _pendingAsrQueue.RemoveAt(weakestIdx);
                    _pendingAsrQueue.Add(incoming);
                    TrayLogger.Log(string.Format(
                        "ASR_QUEUE_DROP_WEAK dropped=queued score={0:0} kept_new={1:0} dropped_bytes={2} new_bytes={3}",
                        weakestScore,
                        incomingScore,
                        removed.WavBytes != null ? removed.WavBytes.Length : 0,
                        wavBytes.Length));
                    return;
                }

                _pendingAsrQueue.Add(incoming);
                TrayLogger.Log(string.Format(
                    "ASR_QUEUE_ENQUEUED q_len={0} wav_bytes={1} voiced_ms={2} peak={3:0.0}",
                    _pendingAsrQueue.Count,
                    wavBytes.Length,
                    newMeta.VoicedMs,
                    newMeta.PeakBandRms));
            }
        }

        private static double ComputeClipStrengthScore(RecordedUtteranceMeta meta)
        {
            if (meta == null) return 0.0;
            double peak = meta.PeakBandRms > 0.0 ? meta.PeakBandRms : 1.0;
            double voiced = meta.VoicedMs > 0 ? (double)meta.VoicedMs : 1.0;
            return peak * voiced;
        }

        private int ClearPendingAsrQueueCount()
        {
            lock (_asrQueueLock)
            {
                int n = _pendingAsrQueue.Count;
                if (n > 0) _pendingAsrQueue.Clear();
                return n;
            }
        }

        private void ClearPendingAsrQueue()
        {
            ClearPendingAsrQueueCount();
        }

        private void QueuePendingAsrDispatchFromUi()
        {
            if (_exiting || _disposed || _userMuted)
            {
                ClearPendingAsrQueue();
                return;
            }
            try
            {
                ThreadPool.QueueUserWorkItem(delegate
                {
                    TryDispatchNextPendingAsr();
                });
            }
            catch { }
        }

        private void TryDispatchNextPendingAsr()
        {
            if (_exiting || _disposed || _userMuted)
            {
                ClearPendingAsrQueue();
                return;
            }

            ulong now = NativeMethods.GetTickCount64();
            PendingAsrItem nextItem = null;
            int droppedStale = 0;
            lock (_dispatchLock)
            {
                if (_exiting || _disposed || _userMuted || IsTaskRunning() || _isAsrPreGateRunning || _isTaskExecuting)
                {
                    return;
                }
                lock (_asrQueueLock)
                {
                    while (_pendingAsrQueue.Count > 0)
                    {
                        PendingAsrItem candidate = _pendingAsrQueue[0];
                        _pendingAsrQueue.RemoveAt(0);
                        if (candidate == null || candidate.WavBytes == null || candidate.WavBytes.Length < 4000)
                        {
                            continue;
                        }
                        if (candidate.Meta != null &&
                            candidate.Meta.EndTickMs > 0UL &&
                            now >= candidate.Meta.EndTickMs &&
                            (now - candidate.Meta.EndTickMs) > PendingAsrMaxAgeMs)
                        {
                            droppedStale++;
                            continue;
                        }
                        nextItem = candidate;
                        break;
                    }
                }
            }

            if (droppedStale > 0)
            {
                TrayLogger.Log("ASR_QUEUE_DROP_STALE count=" + droppedStale);
            }

            if (nextItem != null)
            {
                TrayLogger.Log(string.Format(
                    "ASR_QUEUE_DEQUEUED wav_bytes={0} voiced_ms={1} peak={2:0.0}",
                    nextItem.WavBytes.Length,
                    nextItem.Meta != null ? nextItem.Meta.VoicedMs : 0,
                    nextItem.Meta != null ? nextItem.Meta.PeakBandRms : 0.0));
                RunAgentAsync(null, nextItem.WavBytes, false, nextItem.Meta, nextItem.TargetHwnd);
            }
        }

        internal static byte[] CoalesceWavClips(byte[] firstWav, byte[] secondWav, int silenceMs, int maxPcmBytes)
        {
            if (firstWav == null || secondWav == null || firstWav.Length <= 44 || secondWav.Length <= 44)
            {
                return null;
            }
            int cap = maxPcmBytes > 0 ? (maxPcmBytes & ~1) : AsrCoalesceMaxPcmBytes;
            int pcm1Len = Math.Min(firstWav.Length - 44, cap) & ~1;
            int silBytes = Math.Max(0, silenceMs) * 32; // 16kHz * 16-bit mono = 32 bytes/ms
            silBytes = silBytes & ~1;
            if (pcm1Len + silBytes > cap)
            {
                silBytes = Math.Max(0, cap - pcm1Len) & ~1;
            }
            int remaining = Math.Max(0, cap - pcm1Len - silBytes) & ~1;
            int pcm2Len = Math.Min(secondWav.Length - 44, remaining) & ~1;
            int totalPcm = pcm1Len + silBytes + pcm2Len;

            byte[] merged = new byte[44 + totalPcm];
            // Write canonical 16kHz 16-bit mono PCM WAV header
            merged[0] = (byte)'R'; merged[1] = (byte)'I'; merged[2] = (byte)'F'; merged[3] = (byte)'F';
            WriteInt32Le(merged, 4, 36 + totalPcm);
            merged[8] = (byte)'W'; merged[9] = (byte)'A'; merged[10] = (byte)'V'; merged[11] = (byte)'E';
            merged[12] = (byte)'f'; merged[13] = (byte)'m'; merged[14] = (byte)'t'; merged[15] = (byte)' ';
            WriteInt32Le(merged, 16, 16);        // Subchunk1Size (PCM)
            WriteInt16Le(merged, 20, 1);         // AudioFormat = 1 (PCM)
            WriteInt16Le(merged, 22, 1);         // NumChannels = 1
            WriteInt32Le(merged, 24, 16000);     // SampleRate = 16000
            WriteInt32Le(merged, 28, 32000);     // ByteRate = 16000 * 1 * 2
            WriteInt16Le(merged, 32, 2);         // BlockAlign = 2
            WriteInt16Le(merged, 34, 16);        // BitsPerSample = 16
            merged[36] = (byte)'d'; merged[37] = (byte)'a'; merged[38] = (byte)'t'; merged[39] = (byte)'a';
            WriteInt32Le(merged, 40, totalPcm);

            Buffer.BlockCopy(firstWav, 44, merged, 44, pcm1Len);
            // Silence gap [44 + pcm1Len .. 44 + pcm1Len + silBytes) is already zero-initialized
            if (pcm2Len > 0)
            {
                Buffer.BlockCopy(secondWav, 44, merged, 44 + pcm1Len + silBytes, pcm2Len);
            }
            return merged;
        }

        private static void WriteInt32Le(byte[] buf, int offset, int value)
        {
            buf[offset] = (byte)(value & 0xFF);
            buf[offset + 1] = (byte)((value >> 8) & 0xFF);
            buf[offset + 2] = (byte)((value >> 16) & 0xFF);
            buf[offset + 3] = (byte)((value >> 24) & 0xFF);
        }

        private static void WriteInt16Le(byte[] buf, int offset, short value)
        {
            buf[offset] = (byte)(value & 0xFF);
            buf[offset + 1] = (byte)((value >> 8) & 0xFF);
        }

        private void RunBargeInWorker(byte[] wavBytes, RecordedUtteranceMeta audioMeta, int originGen, int myBargeGen, string prevCmd, CancellationTokenSource bargeCts)
        {
            try
            {
                if (_exiting || _disposed || bargeCts.IsCancellationRequested) return;

                bool convOpen = IsConversationWindowOpen();
                bool wakeReq = IsWakeWordRequired(convOpen);
                int voicedMs = audioMeta != null ? audioMeta.VoicedMs : 0;
                double peakBandRms = audioMeta != null ? audioMeta.PeakBandRms : 0.0;

                // Lightweight Silero VAD v6 pre-gate on barge-in clips (allowWhisper=false, ~4-15ms)
                // stops 100-150ms clicks/breaths from ever burning cloud REST ASR quota.
                LocalAsrSidecar sidecarSnapshot = _localAsr;
                if (sidecarSnapshot != null && sidecarSnapshot.IsVadReady)
                {
                    LocalAsrResult vadOnlyRes = sidecarSnapshot.ProcessAudioWav(wavBytes, false, convOpen, bargeCts.Token);
                    if (bargeCts.IsCancellationRequested || _exiting || _disposed) return;
                    if (vadOnlyRes != null && vadOnlyRes.SidecarHandled && !vadOnlyRes.SpeechDetected)
                    {
                        if (_liveAsr != null)
                        {
                            try { _liveAsr.NotifyLocalUtteranceDroppedAsNoise(); } catch { }
                        }
                        TrayLogger.Log(string.Format(
                            "BARGE_IN_VAD_SILENCE_DROPPED bytes={0} vad_ms={1} max_prob={2:0.00}",
                            wavBytes.Length,
                            vadOnlyRes.VadMs,
                            vadOnlyRes.MaxVadProb));
                        return;
                    }
                }

                long asrMs;
                string heard;
                string asrError;
                VoiceIntent intent = _client.TranscribeAndClassifyIntent(
                    wavBytes,
                    true,
                    convOpen,
                    wakeReq,
                    false,
                    voicedMs,
                    peakBandRms,
                    bargeCts.Token,
                    out heard,
                    out asrMs,
                    out asrError);

                if (_exiting || _disposed || bargeCts.IsCancellationRequested) return;

                if (intent != VoiceIntent.Ignore &&
                    !string.IsNullOrEmpty(heard) &&
                    VoicePolicy.IsPromptEchoOrTimestampHallucination(heard))
                {
                    intent = VoiceIntent.Ignore;
                }

                string logText = (intent == VoiceIntent.Ignore)
                    ? SecurityPolicy.RedactIgnoredTranscriptForLog(heard)
                    : SecurityPolicy.ScrubSpokenCredentialsForLog(heard ?? "");
                TrayLogger.Log(string.Format(
                    "BARGE_IN_INTENT intent={0} ms={1} bytes={2} text={3}",
                    intent, asrMs, wavBytes.Length, logText));

                if (intent == VoiceIntent.Ignore)
                {
                    return;
                }

                if (intent == VoiceIntent.ApiError)
                {
                    TrayLogger.Log("BARGE_IN_API_ERR: " + SecurityPolicy.ScrubSecretsForLog(asrError ?? "unknown"));
                    return;
                }

                if (intent == VoiceIntent.WakeOnly)
                {
                    MarkConversationCommand();
                    return;
                }

                // Handle compound "Стоп, открой Оперу" BEFORE pure Stop / reading scroll control!
                string trailingCmd = "";
                bool hasCompoundStopAndCmd = !string.IsNullOrEmpty(heard) &&
                                             VoicePolicy.TrySplitStopAndCommand(heard, out trailingCmd) &&
                                             !string.IsNullOrWhiteSpace(trailingCmd);

                string cleanHeard = hasCompoundStopAndCmd ? trailingCmd.Trim() : (heard ?? "").Trim();
                if (!hasCompoundStopAndCmd && !string.IsNullOrEmpty(cleanHeard))
                {
                    string strippedBarge;
                    if (VoicePolicy.TryStripWakeWord(cleanHeard, out strippedBarge) && !string.IsNullOrWhiteSpace(strippedBarge))
                    {
                        cleanHeard = strippedBarge.Trim();
                    }
                }

                // S12(a) + C3 FIX: Live 0ms voice control of active reading scroll BEFORE IsStopCommand!
                if (!hasCompoundStopAndCmd && !string.IsNullOrEmpty(cleanHeard) && DesktopOps.IsReadingScrollActive)
                {
                    string scrollAct;
                    if (VoicePolicy.TryParseLiveScrollControl(cleanHeard, out scrollAct))
                    {
                        string ctrlRes = DesktopOps.ControlReadingScroll(scrollAct);
                        string pulseLabel = FormatScrollControlPulseLabel(scrollAct, cleanHeard);
                        TrayLogger.Log(string.Format(
                            "LIVE_STEERING_SCROLL_CTRL src=bargein action={0} res={1} bytes={2} text={3}",
                            scrollAct,
                            ctrlRes ?? "",
                            wavBytes.Length,
                            SecurityPolicy.ScrubSpokenCredentialsForLog(cleanHeard)));
                        SafeBeginInvoke(delegate
                        {
                            if (_exiting || _disposed) return;
                            _capsule.ShowSteeringPulse(pulseLabel);
                        });
                        return;
                    }
                }

                if (!hasCompoundStopAndCmd &&
                    (intent == VoiceIntent.Stop || (!string.IsNullOrEmpty(heard) && VoicePolicy.IsStopCommand(heard))))
                {
                    if (originGen == CurrentTaskGen() && IsTaskRunning())
                    {
                        string interruptedStopCmd = !string.IsNullOrWhiteSpace(prevCmd) ? prevCmd : (_activeCommandText ?? "");
                        if (!string.IsNullOrWhiteSpace(interruptedStopCmd))
                        {
                            RecordEngineVoiceTurnSafe("interrupted_task", interruptedStopCmd, "bargein_stop");
                        }
                        if (DesktopOps.IsReadingScrollActive)
                        {
                            try { DesktopOps.ControlReadingScroll("stop"); } catch { }
                        }
                        try { _engine.ClearActiveMission(); } catch { }
                        CancelWorkTokenOnly();
                        try { ScreenOverlayHost.HideReadingHud(); } catch { }
                        _recorder.FastBargeInMode = false;
                        SafeBeginInvoke(delegate
                        {
                            if (_exiting || _disposed) return;
                            _activeCommandText = "";
                            _capsule.SetMissionProgress("", false);
                            _capsule.ClearLiveActivityIfNotAwaiting(false);
                            _capsule.SetLivePartialTranscript("");
                            _capsule.SetRecognizingPulse(false);
                            if (_handsFreeEnabled && !_userMuted && _recorder.IsRecording)
                            {
                                UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                            }
                            else
                            {
                                UpdateUi(CapsuleState.Standby, "Остановлено · " + _capsule.HotkeyLabel);
                            }
                        });
                    }
                    return;
                }

                if (string.IsNullOrEmpty(cleanHeard)) return;

                bool stillSameActiveTask = (originGen == CurrentTaskGen() && IsTaskRunning());

                // v14 S6: Abort-and-Replace Barge-In on WAV fallback path too (BEFORE IsPureCancellationNotSteering & IsDictationOrContinuationSteering)
                string pivotBargeCmd;
                if (!hasCompoundStopAndCmd &&
                    VoicePolicy.IsAbortAndReplaceTask(cleanHeard, out pivotBargeCmd) &&
                    !string.IsNullOrWhiteSpace(pivotBargeCmd))
                {
                    string cleanPivotBarge = pivotBargeCmd.Trim();
                    ulong pivotNowTick = NativeMethods.GetTickCount64();
                    if (DesktopOps.IsReadingScrollActive)
                    {
                        try { DesktopOps.ControlReadingScroll("stop"); } catch { }
                    }
                    try { _engine.ClearActiveMission(); } catch { }
                    if (stillSameActiveTask)
                    {
                        string interruptedPivotCmd = !string.IsNullOrWhiteSpace(prevCmd) ? prevCmd : (_activeCommandText ?? "");
                        if (!string.IsNullOrWhiteSpace(interruptedPivotCmd))
                        {
                            RecordEngineVoiceTurnSafe("interrupted_task", interruptedPivotCmd, "bargein_abort_and_replace");
                        }
                        CancelWorkTokenOnly();
                        try { ScreenOverlayHost.HideReadingHud(); } catch { }
                    }
                    _recorder.FastBargeInMode = false;
                    RecordDispatchedCommandText(cleanPivotBarge, pivotNowTick, true);
                    RecordEngineVoiceTurnSafe("user", cleanPivotBarge, "bargein_abort_and_replace");
                    TrayLogger.Log(string.Format(
                        "BARGE_IN_ABORT_AND_REPLACE bytes={0} raw={1} pivot={2}",
                        wavBytes.Length,
                        SecurityPolicy.ScrubSpokenCredentialsForLog(cleanHeard),
                        SecurityPolicy.ScrubSpokenCredentialsForLog(cleanPivotBarge)));
                    SafeBeginInvoke(delegate
                    {
                        if (_exiting || _disposed || myBargeGen != CurrentBargeInGen()) return;
                        _activeCommandText = "";
                        _capsule.SetMissionProgress("", false);
                        _capsule.ClearLiveActivityIfNotAwaiting(false);
                        _capsule.SetLivePartialTranscript("");
                        _capsule.SetRecognizingPulse(false);
                        ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
                        ClearPendingAsrQueue();
                        RunAgentAsync(cleanPivotBarge, null, false, null);
                    });
                    return;
                }

                // Pure cancellation phrase (not steering) -> cancel cleanly without starting a new task
                if (stillSameActiveTask && !hasCompoundStopAndCmd && VoicePolicy.IsPureCancellationNotSteering(cleanHeard))
                {
                    string interruptedCancelCmd = !string.IsNullOrWhiteSpace(prevCmd) ? prevCmd : (_activeCommandText ?? "");
                    if (!string.IsNullOrWhiteSpace(interruptedCancelCmd))
                    {
                        RecordEngineVoiceTurnSafe("interrupted_task", interruptedCancelCmd, "bargein_pure_cancel");
                    }
                    if (DesktopOps.IsReadingScrollActive)
                    {
                        try { DesktopOps.ControlReadingScroll("stop"); } catch { }
                    }
                    try { _engine.ClearActiveMission(); } catch { }
                    CancelWorkTokenOnly();
                    try { ScreenOverlayHost.HideReadingHud(); } catch { }
                    _recorder.FastBargeInMode = false;
                    TrayLogger.Log("BARGE_IN_PURE_CANCEL bytes=" + wavBytes.Length + " text=" + SecurityPolicy.ScrubSpokenCredentialsForLog(cleanHeard));
                    SafeBeginInvoke(delegate
                    {
                        if (_exiting || _disposed) return;
                        _activeCommandText = "";
                        _capsule.SetMissionProgress("", false);
                        _capsule.ClearLiveActivityIfNotAwaiting(false);
                        _capsule.SetLivePartialTranscript("");
                        _capsule.SetRecognizingPulse(false);
                        if (_handsFreeEnabled && !_userMuted && _recorder.IsRecording)
                        {
                            UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                        }
                        else
                        {
                            UpdateUi(CapsuleState.Standby, "Остановлено · " + _capsule.HotkeyLabel);
                        }
                    });
                    return;
                }

                ulong bargeNowTick = NativeMethods.GetTickCount64();
                ulong lastTtsTick = (ulong)Interlocked.Read(ref _lastTtsEndTickMs);
                bool withinTtsEchoWindow = IsWithinTtsEchoWindow(lastTtsTick, bargeNowTick);
                bool isTtsEcho = ShouldDropRepeatedPhraseAsEcho(cleanHeard, prevCmd, stillSameActiveTask, lastTtsTick, bargeNowTick);
                bool isUrgentRepeatSteering = stillSameActiveTask &&
                                              !hasCompoundStopAndCmd &&
                                              !isTtsEcho &&
                                              !string.IsNullOrEmpty(prevCmd) &&
                                              ComputeTextSimilarity(cleanHeard, prevCmd) >= BargeInEchoThreshold;

                // S12(b) + v13 S7 + v15 S2: TRUE live mid-task voice steering, conditional/status hints & dictation/continuation steering ->
                // inject directly into running task WITHOUT CancelWorkTokenOnly()!
                string activeGoalForSteering = !string.IsNullOrWhiteSpace(prevCmd) ? prevCmd : (_activeCommandText ?? "");
                bool looksLikeSteering = !hasCompoundStopAndCmd && VoicePolicy.LooksLikeMidTaskSteering(cleanHeard);
                bool isConditionalHint = !hasCompoundStopAndCmd && VoicePolicy.IsConditionalOrStatusSteeringHint(cleanHeard);
                bool isDictationOrContinuation = stillSameActiveTask &&
                                                 !hasCompoundStopAndCmd &&
                                                 VoicePolicy.IsDictationOrContinuationSteering(cleanHeard, activeGoalForSteering);
                bool isShortRefinement = !hasCompoundStopAndCmd && ShouldWrapBargeInRefinement(cleanHeard, prevCmd, stillSameActiveTask, _engine);
                if (stillSameActiveTask &&
                    !hasCompoundStopAndCmd &&
                    !VoicePolicy.IsPureCancellationNotSteering(cleanHeard) &&
                    (looksLikeSteering || isConditionalHint || isUrgentRepeatSteering || isDictationOrContinuation || isShortRefinement))
                {
                    bool steeringValid =
                        !GeminiClient.IsHallucinatedSpeechRate(wavBytes.Length, voicedMs, cleanHeard) &&
                        !VoicePolicy.IsPromptEchoOrTimestampHallucination(cleanHeard) &&
                        !isTtsEcho;
                    if (steeringValid && !looksLikeSteering && !isConditionalHint && !isUrgentRepeatSteering)
                    {
                        if (isDictationOrContinuation)
                        {
                            steeringValid = !VoicePolicy.IsProfanityWithoutAction(cleanHeard, true);
                        }
                        else
                        {
                            steeringValid = (wavBytes.Length >= MinCommandBargeInBytes) &&
                                            !VoicePolicy.IsProfanityWithoutAction(cleanHeard, true);
                        }
                    }

                    if (!steeringValid)
                    {
                        TrayLogger.Log("LIVE_STEERING_DROPPED bytes=" + wavBytes.Length + " text=" + SecurityPolicy.RedactIgnoredTranscriptForLog(cleanHeard));
                        return;
                    }

                    MarkConversationCommand();
                    RecordDispatchedCommandText(cleanHeard, bargeNowTick, true);
                    string bargeSteeringTag = isConditionalHint
                        ? "bargein_conditional_hint"
                        : (isDictationOrContinuation ? "bargein_dictation" : "bargein");
                    RecordEngineVoiceTurnSafe("steering", cleanHeard, bargeSteeringTag);
                    _engine.InjectLiveSteering(cleanHeard);
                    TrayLogger.Log(string.Format(
                        "LIVE_STEERING_INJECTED src=bargein dictation={0} conditional_hint={1} origin_gen={2} bytes={3} text={4}",
                        isDictationOrContinuation,
                        isConditionalHint,
                        originGen,
                        wavBytes.Length,
                        SecurityPolicy.ScrubSpokenCredentialsForLog(cleanHeard)));
                    SafeBeginInvoke(delegate
                    {
                        if (_exiting || _disposed) return;
                        _capsule.ShowSteeringPulse(cleanHeard);
                    });
                    return;
                }

                string lastCompleted;
                ulong lastCompletedTick;
                lock (_lastCmdLock)
                {
                    lastCompleted = _lastCompletedCommand;
                    lastCompletedTick = _lastCompletedTickMs;
                }

                ulong nowTick = bargeNowTick;
                ulong msSinceCompleted = (lastCompletedTick > 0UL && nowTick >= lastCompletedTick)
                    ? (nowTick - lastCompletedTick)
                    : ulong.MaxValue;

                string dropReason = "";
                if (!hasCompoundStopAndCmd &&
                    !EvaluateBargeInCommand(
                        wavBytes.Length,
                        voicedMs,
                        cleanHeard,
                        stillSameActiveTask ? prevCmd : lastCompleted,
                        !stillSameActiveTask,
                        stillSameActiveTask,
                        msSinceCompleted,
                        withinTtsEchoWindow,
                        out dropReason))
                {
                    TrayLogger.Log(dropReason + " bytes=" + wavBytes.Length + " text=" + SecurityPolicy.RedactIgnoredTranscriptForLog(cleanHeard));
                    return;
                }

                if (hasCompoundStopAndCmd)
                {
                    if (GeminiClient.IsHallucinatedSpeechRate(wavBytes.Length, voicedMs, heard) ||
                        VoicePolicy.IsProfanityWithoutAction(cleanHeard, stillSameActiveTask))
                    {
                        TrayLogger.Log("BARGE_IN_SPLIT_DROPPED bytes=" + wavBytes.Length + " text=" + SecurityPolicy.RedactIgnoredTranscriptForLog(cleanHeard));
                        return;
                    }
                }

                if (DesktopOps.IsReadingScrollActive)
                {
                    try { DesktopOps.ControlReadingScroll("stop"); } catch { }
                }
                if (stillSameActiveTask)
                {
                    string interruptedBargeCmd = !string.IsNullOrWhiteSpace(prevCmd) ? prevCmd : (_activeCommandText ?? "");
                    if (!string.IsNullOrWhiteSpace(interruptedBargeCmd))
                    {
                        RecordEngineVoiceTurnSafe("interrupted_task", interruptedBargeCmd, "bargein_new_task_replaced");
                    }
                    CancelWorkTokenOnly();
                    try { ScreenOverlayHost.HideReadingHud(); } catch { }
                }

                string finalCommand = cleanHeard;
                RecordDispatchedCommandText(finalCommand, bargeNowTick, true);
                RecordEngineVoiceTurnSafe("user", finalCommand, "bargein_new_task");

                SafeBeginInvoke(delegate
                {
                    if (_exiting || _disposed || myBargeGen != CurrentBargeInGen()) return;
                    _capsule.SetLivePartialTranscript("");
                    _capsule.SetRecognizingPulse(false);
                    ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
                    ClearPendingAsrQueue();
                    RunAgentAsync(finalCommand, null, false, null);
                });
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                TrayLogger.Log("BARGE_IN_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
            }
            finally
            {
                lock (_bargeInLock)
                {
                    if (object.ReferenceEquals(_bargeInCts, bargeCts))
                    {
                        _bargeInCts = null;
                    }
                }
                try { bargeCts.Dispose(); } catch { }
            }
        }

        private void OnCommandSubmitted(string cmd)
        {
            if (_exiting || _disposed) return;
            CancelHeldIncompleteClause("text_cmd");
            RecordDispatchedCommandText(cmd, NativeMethods.GetTickCount64(), false);
            RecordEngineVoiceTurnSafe("user", cmd, "text_input");
            ScreenAndUia.RememberExternalForeground(GetCachedCapsuleHwnd());
            TrayLogger.Log("TEXT_CMD: " + SecurityPolicy.ScrubSpokenCredentialsForLog(cmd ?? ""));
            ClearPendingAsrQueue();
            RunAgentAsync(cmd, null, false, null);
        }

        private void RunAgentAsync(string textCmd, byte[] audioWav, bool isExplicitPtt, RecordedUtteranceMeta audioMeta)
        {
            RunAgentAsync(textCmd, audioWav, isExplicitPtt, audioMeta, IntPtr.Zero);
        }

        private void RunAgentAsync(string textCmd, byte[] audioWav, bool isExplicitPtt, RecordedUtteranceMeta audioMeta, IntPtr targetHwndOverride)
        {
            // Cancel any unconsumed speculative Live ASR desktop capture (already-attached captures were taken beforehand)
            CancelLiveSpeculativeCapture("run_agent_dispatch");
            string trimmedText = (textCmd ?? "").Trim();
            bool isTextTask = !string.IsNullOrEmpty(trimmedText);

            CancellationTokenSource oldCts = null;
            CancellationTokenSource oldBargeCts = null;
            string prevInterruptedCmd = "";
            var newCts = new CancellationTokenSource();
            int myGen;

            // P0 Split-Brain Fix: serialize CancelWork -> _taskGen++ -> _runningGen -> swap _cts under _dispatchLock
            lock (_dispatchLock)
            {
                if (_exiting || _disposed)
                {
                    try { newCts.Dispose(); } catch { }
                    return;
                }

                if (_isTaskExecuting && !string.IsNullOrWhiteSpace(_activeCommandText))
                {
                    prevInterruptedCmd = _activeCommandText;
                }

                Interlocked.Increment(ref _bargeInGen);
                lock (_bargeInLock)
                {
                    oldBargeCts = _bargeInCts;
                    _bargeInCts = null;
                }

                lock (_ctsLock)
                {
                    oldCts = _cts;
                    _cts = newCts;
                }

                myGen = Interlocked.Increment(ref _taskGen);
                Interlocked.Exchange(ref _runningGen, myGen);
                _isAsrPreGateRunning = !isTextTask;
                _isTaskExecuting = isTextTask;
                _activeCommandText = trimmedText;
                _recorder.FastBargeInMode = isTextTask;
                if (isTextTask)
                {
                    ClearPendingAsrQueueCount();
                }
            }

            if (!string.IsNullOrWhiteSpace(prevInterruptedCmd) &&
                !string.Equals(prevInterruptedCmd, trimmedText, StringComparison.Ordinal))
            {
                RecordEngineVoiceTurnSafe("interrupted_task", prevInterruptedCmd, "replaced_by_new_task");
            }

            if (oldCts != null)
            {
                try { oldCts.Cancel(); } catch { }
            }
            if (oldBargeCts != null)
            {
                try { oldBargeCts.Cancel(); } catch { }
            }

            if (isTextTask)
            {
                lock (_lastCmdLock)
                {
                    _lastUserCommand = trimmedText;
                }
                RecordEngineVoiceTurnSafe("user", trimmedText, "dispatch");
                // C3 FIX: Open the 30s dialog window immediately at task launch even on the first task in WakeWord mode!
                MarkConversationCommand();
            }
            else
            {
                MarkActivity();
            }

            IntPtr targetHwnd = (targetHwndOverride != IntPtr.Zero) ? targetHwndOverride : ScreenAndUia.LastExternalHwnd;
            bool convOpen = IsConversationWindowOpen();
            bool wakeReq = IsWakeWordRequired(convOpen);

            if (isTextTask)
            {
                SafeBeginInvoke(delegate
                {
                    if (_exiting || _disposed || myGen != CurrentTaskGen()) return;
                    _capsule.UpdateAudioLevel(0.0);
                    _capsule.SetLivePartialTranscript("");
                    _capsule.SetRecognizingPulse(false);
                    UpdateUi(CapsuleState.Working, "Выполняю: " + Truncate(trimmedText, 44));
                });
            }
            else
            {
                bool isOpenWakeDialog =
                    string.Equals(_listeningMode, UserSettings.ModeWakeWord, StringComparison.OrdinalIgnoreCase) &&
                    convOpen && !wakeReq;
                if (isExplicitPtt || isOpenWakeDialog)
                {
                    SafeBeginInvoke(delegate
                    {
                        if (_exiting || _disposed || myGen != CurrentTaskGen()) return;
                        _capsule.UpdateAudioLevel(0.0);
                        _capsule.SetRecognizingPulse(true);
                    });
                }
            }

            bool queued = false;
            try
            {
                queued = ThreadPool.QueueUserWorkItem(delegate
                {
                    RunAgentWorker(myGen, trimmedText, audioWav, audioMeta, targetHwnd, convOpen, wakeReq, isExplicitPtt, newCts);
                });
            }
            catch (Exception ex)
            {
                TrayLogger.Log("TASK_QUEUE_ERR: " + ex.Message);
            }

            if (!queued)
            {
                lock (_dispatchLock)
                {
                    if (Interlocked.CompareExchange(ref _runningGen, 0, myGen) == myGen)
                    {
                        _isAsrPreGateRunning = false;
                        _isTaskExecuting = false;
                        _recorder.FastBargeInMode = false;
                    }
                    lock (_ctsLock)
                    {
                        if (object.ReferenceEquals(_cts, newCts)) _cts = null;
                    }
                }
                try { newCts.Dispose(); } catch { }
                SafeBeginInvoke(delegate
                {
                    if (_exiting || _disposed) return;
                    if (myGen != CurrentTaskGen() && (_isTaskExecuting || IsTaskRunning())) return;
                    _capsule.ClearLiveActivityIfNotAwaiting(_engine != null && _engine.IsAwaitingUserCheckpoint);
                });
            }
        }

        private void RunAgentWorker(
            int myGen,
            string trimmedText,
            byte[] audioWav,
            RecordedUtteranceMeta audioMeta,
            IntPtr targetHwnd,
            bool convOpen,
            bool wakeReq,
            bool isExplicitPtt,
            CancellationTokenSource cts)
        {
            string result = "";
            string resolvedTranscript = trimmedText;
            bool wasError = false;
            VoiceIntent detectedIntent = !string.IsNullOrEmpty(trimmedText) ? VoiceIntent.Command : VoiceIntent.Ignore;
            bool cancelled = false;
            bool tokenCancelledBeforeDispose = false;
            int myCancelGen = CurrentCancelGen();

            try
            {
                result = _engine.ExecuteTask(
                    trimmedText,
                    audioWav,
                    targetHwnd,
                    convOpen,
                    wakeReq,
                    isExplicitPtt,
                    audioMeta,
                    delegate(string progress)
                    {
                        if (_exiting || _disposed || cts.IsCancellationRequested || myGen != CurrentTaskGen()) return;

                        int droppedPending = 0;
                        bool justBecameExecuting = false;
                        lock (_dispatchLock)
                        {
                            if (myGen == CurrentTaskGen())
                            {
                                bool becameExecuting = !_isTaskExecuting;
                                // Set _isTaskExecuting BEFORE clearing _isAsrPreGateRunning so lock-free
                                // IsDialogActivityHeld() never observes a transient false gap!
                                _isTaskExecuting = true;
                                _isAsrPreGateRunning = false;
                                _recorder.FastBargeInMode = true;
                                if (becameExecuting)
                                {
                                    justBecameExecuting = true;
                                    // Clear stale pre-task clips captured during ASR pre-gate so they never replay after task completion
                                    droppedPending = ClearPendingAsrQueueCount();
                                }
                            }
                        }
                        if (justBecameExecuting)
                        {
                            // C3 FIX: Open 30s dialog window immediately when confirmed voice task launches!
                            MarkConversationCommand();
                        }
                        if (droppedPending > 0)
                        {
                            TrayLogger.Log("ASR_QUEUE_CLEARED_ON_TASK_START dropped=" + droppedPending);
                        }

                        if (!string.IsNullOrEmpty(progress) && progress.StartsWith("«", StringComparison.Ordinal))
                        {
                            string heardCmd = progress.Trim('«', '»', ' ');
                            _activeCommandText = heardCmd;
                            lock (_lastCmdLock)
                            {
                                _lastUserCommand = heardCmd;
                            }
                            RecordDispatchedCommandText(heardCmd, NativeMethods.GetTickCount64(), audioWav != null);
                            RecordEngineVoiceTurnSafe("user", heardCmd, audioWav != null ? "wav_asr" : "dispatch");
                            MarkActivity();
                        }

                        bool isRetrying = !string.IsNullOrEmpty(progress) &&
                            (progress.IndexOf("Повтор", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             progress.IndexOf("Retry", StringComparison.OrdinalIgnoreCase) >= 0);
                        bool isLegacyRecognizing = !string.IsNullOrEmpty(progress) &&
                            CapsuleWindow.ContainsLegacyRecognizingLabel(progress);
                        CapsuleState nextState = isRetrying ? CapsuleState.Retrying : CapsuleState.Working;

                        SafeBeginInvoke(delegate
                        {
                            if (_exiting || _disposed || myGen != CurrentTaskGen()) return;
                            if (isLegacyRecognizing)
                            {
                                _capsule.SetRecognizingPulse(true);
                                return;
                            }
                            _capsule.SetRecognizingPulse(false);
                            _capsule.SetLivePartialTranscript("");
                            string shown = Truncate(progress, 56);
                            if (CurrentState != nextState)
                            {
                                UpdateUi(nextState, shown);
                            }
                            else
                            {
                                _capsule.ApplyState(nextState, shown);
                            }
                            RefreshTruthfulBrainBadgeAndFailoverOnUi(true, false);
                        });
                    },
                    cts.Token,
                    out resolvedTranscript,
                    out wasError,
                    out detectedIntent);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            catch (Exception ex)
            {
                TrayLogger.Log("TASK_EXCEPTION: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                result = ErrorHumanizer.HumanizeException(ex);
                wasError = true;
            }
            finally
            {
                tokenCancelledBeforeDispose = cts.IsCancellationRequested;
                lock (_dispatchLock)
                {
                    if (Interlocked.CompareExchange(ref _runningGen, 0, myGen) == myGen)
                    {
                        _isAsrPreGateRunning = false;
                        _isTaskExecuting = false;
                    }
                    if (myGen == CurrentTaskGen())
                    {
                        _recorder.FastBargeInMode = false;
                        // IMPORTANT P0 FIX: DO NOT call CancelBargeInTokenOnly() here!
                        // An in-flight RunBargeInWorker may be processing the user's new interruption right now.
                    }
                    lock (_ctsLock)
                    {
                        if (object.ReferenceEquals(_cts, cts))
                        {
                            _cts = null;
                        }
                    }
                }
                // Strictly dispose cts ONLY here inside the owning worker's finally block!
                try { cts.Dispose(); } catch { }
                // Release dialog freeze cleanly (preserving remaining ms without loss) and sync recorder mode
                SyncDialogStateAndRecorderMode();
                if (!_exiting && !_disposed)
                {
                    SafeBeginInvoke(delegate
                    {
                        if (_exiting || _disposed) return;
                        if (myGen != CurrentTaskGen() && (_isTaskExecuting || IsTaskRunning())) return;
                        _capsule.ClearLiveActivityIfNotAwaiting(_engine != null && _engine.IsAwaitingUserCheckpoint);
                    });
                }
            }

            if (_exiting || _disposed || cancelled || tokenCancelledBeforeDispose || myGen != CurrentTaskGen() || myCancelGen != CurrentCancelGen()) return;

            // Handle VoiceIntent.WakeOnly: bare "Скайдайв!" opens full dialog window calmly
            if (detectedIntent == VoiceIntent.WakeOnly)
            {
                ClearBgApiErrorStreak();
                MarkConversationCommand();
                bool isSmartHandsFree = string.Equals(_listeningMode, UserSettings.ModeSmartHandsFree, StringComparison.OrdinalIgnoreCase);
                SafeBeginInvoke(delegate
                {
                    if (_exiting || _disposed || myGen != CurrentTaskGen()) return;
                    _activeCommandText = "";
                    _recorder.FastBargeInMode = false;
                    _capsule.SetRecognizingPulse(false);
                    _capsule.SetLivePartialTranscript("");
                    PlayCue(MB_OK);
                    if (_handsFreeEnabled && !_userMuted && _recorder.IsRecording)
                    {
                        if (isSmartHandsFree)
                        {
                            UpdateUi(CapsuleState.Listening, "Слушаю вас");
                            int myWakeAck = Interlocked.Increment(ref _wakeAckSeq);
                            ThreadPool.QueueUserWorkItem(delegate
                            {
                                if (_disposeEvent.WaitOne(3000)) return;
                                SafeBeginInvoke(delegate
                                {
                                    if (_exiting || _disposed) return;
                                    if (Interlocked.CompareExchange(ref _wakeAckSeq, 0, 0) == myWakeAck &&
                                        CurrentState == CapsuleState.Listening &&
                                        !_isTaskExecuting && !_isAsrPreGateRunning)
                                    {
                                        UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                                    }
                                });
                            });
                        }
                        else
                        {
                            UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                        }
                    }
                    else
                    {
                        UpdateUi(CapsuleState.Standby, "Готов · " + _capsule.HotkeyLabel);
                    }
                    QueuePendingAsrDispatchFromUi();
                });
                return;
            }

            // Handle VoiceIntent.ApiError (P0 FIX: ZERO red error popups on background noise!)
            if (detectedIntent == VoiceIntent.ApiError)
            {
                bool hasAnyBrain = HasAnyAiBrainConfigured();
                string errCode = (!hasAnyBrain ||
                    (!string.IsNullOrEmpty(result) && result.IndexOf("missing_api_key", StringComparison.OrdinalIgnoreCase) >= 0))
                    ? "missing_api_key"
                    : "";
                bool isMissingKey = string.Equals(errCode, "missing_api_key", StringComparison.Ordinal);
                bool shouldNotifyUser = isExplicitPtt || (convOpen && !wakeReq) || isMissingKey;

                if (!shouldNotifyUser)
                {
                    int streak = RecordBgApiErrorAndCheckStreak();
                    TrayLogger.Log(string.Format(
                        "ASR_BG_API_ERR_SUPPRESSED streak={0} conv={1} wake_req={2}",
                        streak, convOpen, wakeReq));

                    if (streak >= BgApiErrorStreakThreshold && (_liveAsr == null || !_liveAsr.IsConnected))
                    {
                        PromoteLocalAsrToAutoWhisperIfNeeded("cloud_asr_api_error_streak");
                    }

                    bool showQuietPause = (streak >= BgApiErrorStreakThreshold);
                    SafeBeginInvoke(delegate
                    {
                        if (_exiting || _disposed || myGen != CurrentTaskGen()) return;
                        _activeCommandText = "";
                        _recorder.FastBargeInMode = false;
                        _capsule.SetRecognizingPulse(false);
                        _capsule.SetLivePartialTranscript("");
                        if (_handsFreeEnabled && !_userMuted && _recorder.IsRecording && HasAnyAiBrainConfigured())
                        {
                            if (showQuietPause)
                            {
                                ShowQuietNetworkPauseBanner();
                            }
                            else if (CurrentState == CapsuleState.Working || CurrentState == CapsuleState.Retrying)
                            {
                                UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                            }
                        }
                        else if (!_handsFreeEnabled && CurrentState != CapsuleState.Standby)
                        {
                            UpdateUi(CapsuleState.Standby, "Готов · " + _capsule.HotkeyLabel);
                        }
                        ShowDeferredUpdatePillIfIdle();
                        QueuePendingAsrDispatchFromUi();
                    });
                    return;
                }

                string apiErrMsg = FormatSafeApiErrorMessage(result, errCode);
                AnswerCardSeverity errSev = isMissingKey ? AnswerCardSeverity.Error : AnswerCardSeverity.Warning;
                int remAfterApiErrGrace = 0;
                if (convOpen && !wakeReq && !isMissingKey)
                {
                    remAfterApiErrGrace = EnsureMinConversationRemainingSeconds(DialogUnheardGraceSeconds);
                    TrayLogger.Log("DIALOG_API_ERR_GRACE rem_s=" + remAfterApiErrGrace);
                }

                SafeBeginInvoke(delegate
                {
                    if (_exiting || _disposed || myCancelGen != CurrentCancelGen()) return;
                    bool isCurrentGen = (myGen == CurrentTaskGen());
                    if (isCurrentGen)
                    {
                        _activeCommandText = "";
                        _recorder.FastBargeInMode = false;
                        _capsule.SetRecognizingPulse(false);
                        _capsule.SetLivePartialTranscript("");
                    }
                    if (isMissingKey)
                    {
                        PlayCue(MB_ICONHAND);
                    }
                    _capsule.ShowAnswer(apiErrMsg, "", errSev);
                    if (isCurrentGen)
                    {
                        if (_handsFreeEnabled && !_userMuted && _recorder.IsRecording && HasAnyAiBrainConfigured())
                        {
                            if (remAfterApiErrGrace > 0 &&
                                string.Equals(_listeningMode, UserSettings.ModeWakeWord, StringComparison.OrdinalIgnoreCase))
                            {
                                _capsule.SetWakeDialogHint(true);
                                _capsule.SetWakeDialogCountdown(remAfterApiErrGrace);
                            }
                            UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                        }
                        else if (isMissingKey)
                        {
                            UpdateUi(CapsuleState.Error, "Ключ ИИ не задан");
                        }
                        else
                        {
                            UpdateUi(CapsuleState.Standby, "Готов · " + _capsule.HotkeyLabel);
                        }
                        RefreshTruthfulBrainBadgeAndFailoverOnUi(true, true);
                        ShowDeferredUpdatePillIfIdle();
                        if (!isMissingKey)
                        {
                            QueuePendingAsrDispatchFromUi();
                        }
                    }
                });
                if (isMissingKey)
                {
                    ClearPendingAsrQueue();
                }
                return;
            }

            // Empty string means VoiceIntent.Ignore / noise -> stay calmly in Listening with ZERO UI flicker,
            // OR apply graceful unheard recovery when voiced speech occurred inside an active dialog window
            if (string.IsNullOrEmpty(result))
            {
                bool isTextTask = !string.IsNullOrEmpty(trimmedText);
                bool wasSilentOrDedup = _engine.LastIgnoreWasSilentOrDedup;
                if (!isTextTask && wasSilentOrDedup && _liveAsr != null)
                {
                    try { _liveAsr.NotifyLocalUtteranceDroppedAsNoise(); } catch { }
                }
                bool isActiveDialogUnheard =
                    (detectedIntent == VoiceIntent.Ignore) &&
                    convOpen &&
                    !wakeReq &&
                    !isTextTask &&
                    !wasSilentOrDedup &&
                    audioMeta != null &&
                    audioMeta.VoicedMs >= DialogUnheardMinVoicedMs;

                if (isActiveDialogUnheard)
                {
                    int remAfterGrace = EnsureMinConversationRemainingSeconds(DialogUnheardGraceSeconds);
                    TrayLogger.Log(string.Format(
                        "DIALOG_UNHEARD_GRACE rem_s={0} voiced_ms={1}",
                        remAfterGrace,
                        audioMeta.VoicedMs));

                    SafeBeginInvoke(delegate
                    {
                        if (_exiting || _disposed || myGen != CurrentTaskGen()) return;
                        _activeCommandText = "";
                        _recorder.FastBargeInMode = false;
                        _capsule.SetRecognizingPulse(false);
                        _capsule.SetLivePartialTranscript("");
                        if (_handsFreeEnabled && !_userMuted && _recorder.IsRecording)
                        {
                            if (string.Equals(_listeningMode, UserSettings.ModeWakeWord, StringComparison.OrdinalIgnoreCase))
                            {
                                _capsule.SetWakeDialogHint(true);
                                _capsule.SetWakeDialogCountdown(remAfterGrace);
                            }
                            UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                            _capsule.ShowCalmUnheardHint("Не расслышал\u00A0— повторите");
                        }
                        else if (CurrentState == CapsuleState.Working || CurrentState == CapsuleState.Retrying || !_handsFreeEnabled)
                        {
                            UpdateUi(CapsuleState.Standby, "Готов · " + _capsule.HotkeyLabel);
                            _capsule.ShowCalmUnheardHint("Не расслышал\u00A0— повторите");
                        }
                        QueuePendingAsrDispatchFromUi();
                    });
                    return;
                }

                SafeBeginInvoke(delegate
                {
                    if (_exiting || _disposed || myGen != CurrentTaskGen()) return;
                    _activeCommandText = "";
                    _recorder.FastBargeInMode = false;
                    _capsule.SetRecognizingPulse(false);
                    _capsule.SetLivePartialTranscript("");
                    if (CurrentState == CapsuleState.Working || CurrentState == CapsuleState.Retrying)
                    {
                        if (_handsFreeEnabled && !_userMuted && _recorder.IsRecording)
                        {
                            UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                        }
                        else
                        {
                            UpdateUi(CapsuleState.Standby, "Готов · " + _capsule.HotkeyLabel);
                        }
                    }
                    else if (!_handsFreeEnabled && CurrentState == CapsuleState.Listening)
                    {
                        UpdateUi(CapsuleState.Standby, "Готов · " + _capsule.HotkeyLabel);
                    }
                    QueuePendingAsrDispatchFromUi();
                });
                return;
            }

            string finalMsg = result.Trim();
            string transcript = !string.IsNullOrEmpty(resolvedTranscript)
                ? resolvedTranscript.Trim()
                : (!string.IsNullOrEmpty(_engine.LastResolvedCommand) ? _engine.LastResolvedCommand.Trim() : trimmedText);

            bool engineErrored = wasError || _engine.LastOutcomeWasError;
            bool isErr = engineErrored ||
                         finalMsg.StartsWith("Ошибка", StringComparison.OrdinalIgnoreCase) ||
                         finalMsg.StartsWith("Не найден", StringComparison.OrdinalIgnoreCase) ||
                         finalMsg.StartsWith("Не удалось", StringComparison.OrdinalIgnoreCase);
            bool isStopped = detectedIntent == VoiceIntent.Stop ||
                             string.Equals(finalMsg, "Остановлено.", StringComparison.OrdinalIgnoreCase);

            // NEVER extend conversation window on Stop or Error!
            if (!isErr && !isStopped)
            {
                ClearBgApiErrorStreak();
                ulong completedTick = NativeMethods.GetTickCount64();
                lock (_lastCmdLock)
                {
                    if (!string.IsNullOrEmpty(transcript))
                    {
                        _lastCompletedCommand = transcript;
                        _lastUserCommand = transcript;
                    }
                    _lastCompletedTickMs = completedTick;
                }
                if (!string.IsNullOrEmpty(transcript))
                {
                    RecordDispatchedCommandText(transcript, completedTick, audioWav != null);
                    if (audioWav != null)
                    {
                        RecordEngineVoiceTurnSafe("user", transcript, "wav_asr");
                        if (_liveAsr != null && _liveAsr.IsEnabled && _liveAsr.IsConnected)
                        {
                            try { _liveAsr.NotifyConfirmedHumanUtteranceFallback(); } catch { }
                        }
                    }
                }
                RecordEngineVoiceTurnSafe(
                    "completed_task",
                    !string.IsNullOrEmpty(transcript) ? transcript : finalMsg,
                    Truncate(finalMsg, 140));
                MarkConversationCommand();
            }
            else if (!string.IsNullOrEmpty(transcript))
            {
                lock (_lastCmdLock)
                {
                    _lastUserCommand = transcript;
                }
                RecordDispatchedCommandText(transcript, NativeMethods.GetTickCount64(), audioWav != null);
                if (audioWav != null)
                {
                    RecordEngineVoiceTurnSafe("user", transcript, "wav_asr");
                }
                if (isErr)
                {
                    RecordEngineVoiceTurnSafe("failed_task", transcript, Truncate(finalMsg, 140));
                }
                MarkActivity();
            }

            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed || myCancelGen != CurrentCancelGen()) return;
                bool isCurrentGen = (myGen == CurrentTaskGen());
                if (isCurrentGen)
                {
                    _activeCommandText = "";
                    _recorder.FastBargeInMode = false;
                    _capsule.SetRecognizingPulse(false);
                    _capsule.SetLivePartialTranscript("");
                }

                bool isAwaitingCheckpoint = !isErr && !isStopped &&
                                            (_engine != null && _engine.IsAwaitingUserCheckpoint);
                bool isWarning = !isErr && !isStopped &&
                                 (isAwaitingCheckpoint ||
                                  finalMsg.StartsWith("Предупреждение", StringComparison.OrdinalIgnoreCase) ||
                                  finalMsg.IndexOf("Администратора", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  finalMsg.IndexOf("UIPI", StringComparison.OrdinalIgnoreCase) >= 0);

                if (isCurrentGen || !isStopped)
                {
                    PlayCue(isErr ? MB_ICONHAND : MB_ICONASTERISK);
                }

                if (isErr)
                {
                    _capsule.ShowAnswer(finalMsg, transcript, AnswerCardSeverity.Error);
                    if (isCurrentGen)
                    {
                        if (_handsFreeEnabled && !_userMuted && _recorder.IsRecording && HasAnyAiBrainConfigured())
                        {
                            UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                        }
                        else if (!HasAnyAiBrainConfigured())
                        {
                            UpdateUi(CapsuleState.Error, Truncate(finalMsg, 58));
                        }
                        else
                        {
                            UpdateUi(CapsuleState.Standby, "Готов · " + _capsule.HotkeyLabel);
                        }
                    }
                }
                else if (isStopped)
                {
                    if (isCurrentGen)
                    {
                        if (_handsFreeEnabled && !_userMuted && _recorder.IsRecording)
                        {
                            UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                        }
                        else
                        {
                            UpdateUi(CapsuleState.Standby, "Остановлено · " + _capsule.HotkeyLabel);
                        }
                    }
                }
                else if (isAwaitingCheckpoint)
                {
                    // SOTA-01: Consolidate HITL awaiting_user pause into a SINGLE focal Amber Pause Context Card
                    // (never stack a duplicate Warning AnswerCard on top of the Amber Pause card).
                    _capsule.HideAnswerCardSafe();
                    string pauseTranscript = !string.IsNullOrEmpty(_lastRichTranscript)
                        ? _lastRichTranscript
                        : (transcript ?? "");
                    string pauseAction = !string.IsNullOrEmpty(finalMsg)
                        ? finalMsg
                        : "Ожидаю подтверждение пользователя.";
                    List<string> pauseSteps = (_lastRichStepLines != null && _lastRichStepLines.Count > 0)
                        ? new List<string>(_lastRichStepLines)
                        : null;
                    string pauseSteering = _lastRichSteering ?? "";
                    _capsule.SetRichActivityState(pauseTranscript, pauseAction, pauseSteps, true, pauseSteering);
                    if (isCurrentGen)
                    {
                        if (_handsFreeEnabled && !_userMuted && _recorder.IsRecording)
                        {
                            UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                        }
                        else
                        {
                            UpdateUi(CapsuleState.Standby, "Готов · " + _capsule.HotkeyLabel);
                        }
                    }
                }
                else
                {
                    AnswerCardSeverity sev = isWarning ? AnswerCardSeverity.Warning : AnswerCardSeverity.Normal;
                    _capsule.ShowAnswer(finalMsg, transcript, sev);
                    if (isCurrentGen)
                    {
                        if (_handsFreeEnabled && !_userMuted && _recorder.IsRecording)
                        {
                            UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                        }
                        else
                        {
                            UpdateUi(CapsuleState.Standby, "Готов · " + _capsule.HotkeyLabel);
                        }
                    }
                }

                if (isCurrentGen)
                {
                    _capsule.ClearLiveActivityIfNotAwaiting(_engine != null && _engine.IsAwaitingUserCheckpoint);
                    RefreshTruthfulBrainBadgeAndFailoverOnUi(true, true);
                    ShowDeferredUpdatePillIfIdle();
                    QueuePendingAsrDispatchFromUi();
                }
            });
        }

        private void ClearBgApiErrorStreak()
        {
            lock (_bgApiErrLock)
            {
                _bgApiErrTicks.Clear();
                _bgNetPauseUntilTickMs = 0UL;
            }
        }

        private int RecordBgApiErrorAndCheckStreak()
        {
            ulong now = NativeMethods.GetTickCount64();
            lock (_bgApiErrLock)
            {
                while (_bgApiErrTicks.Count > 0)
                {
                    ulong oldest = _bgApiErrTicks.Peek();
                    if (now >= oldest && (now - oldest) > BgApiErrorWindowMs)
                    {
                        _bgApiErrTicks.Dequeue();
                    }
                    else
                    {
                        break;
                    }
                }
                _bgApiErrTicks.Enqueue(now);
                return _bgApiErrTicks.Count;
            }
        }

        private void ShowQuietNetworkPauseBanner()
        {
            ulong now = NativeMethods.GetTickCount64();
            lock (_bgApiErrLock)
            {
                _bgNetPauseUntilTickMs = now + BgNetPauseBannerMs;
            }
            UpdateUi(CapsuleState.Listening, "Пауза связи");
            int mySeq = Interlocked.Increment(ref _bgPauseBannerSeq);
            ThreadPool.QueueUserWorkItem(delegate
            {
                if (_disposeEvent.WaitOne((int)BgNetPauseBannerMs)) return;
                SafeBeginInvoke(delegate
                {
                    if (_exiting || _disposed) return;
                    ulong cur = NativeMethods.GetTickCount64();
                    ulong until;
                    lock (_bgApiErrLock)
                    {
                        until = _bgNetPauseUntilTickMs;
                    }
                    if (Interlocked.CompareExchange(ref _bgPauseBannerSeq, 0, 0) == mySeq &&
                        cur >= until &&
                        CurrentState == CapsuleState.Listening &&
                        !_isTaskExecuting && !_isAsrPreGateRunning)
                    {
                        UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                    }
                });
            });
        }

        private static string FormatSafeApiErrorMessage(string rawResult, string errCode)
        {
            string trimmed = (rawResult ?? "").Trim();
            if (string.IsNullOrEmpty(trimmed) ||
                trimmed.IndexOf("http_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                trimmed.IndexOf("GEMINI_API_KEY", StringComparison.OrdinalIgnoreCase) >= 0 ||
                trimmed.IndexOf("Запрос был прерван:", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return ErrorHumanizer.HumanizeApiError(errCode, true);
            }
            return trimmed;
        }

        private void OnIdleTrimTimerTick(object state)
        {
            if (_exiting || _disposed) return;

            EnsureAudioNotificationsInitializedOnce();
            SyncSoftVadPreFilter();
            SyncLiveStreamingRecorderFlag();

            // v11 S20(4): If LiveStreamingAsr is connected while sidecar has Whisper weights loaded,
            // unload Whisper immediately to stay in lightweight 59MB Silero VAD v6 mode;
            // if LiveStreamingAsr auth failed, promote to auto Whisper fallback.
            if (_liveAsr != null && _liveAsr.IsConnected)
            {
                LocalAsrSidecar sc = _localAsr;
                if (sc != null && string.Equals(sc.ActiveMode, "full", StringComparison.OrdinalIgnoreCase))
                {
                    try { sc.RequestIdleUnload(); } catch { }
                }
            }
            else if (_liveAsr != null && _liveAsr.AuthFailed)
            {
                PromoteLocalAsrToAutoWhisperIfNeeded("live_asr_auth_failed");
            }

            if (IsTaskRunning() || IsDialogActivityHeld()) return;
            ResetDictationPauseToleranceSafe();
            CheckPassiveBrainBadgeChangeFromIdle();
            ShowDeferredUpdatePillIfIdle();
            SyncDialogStateAndRecorderMode();
            long lastAct = Interlocked.Read(ref _lastActivityTickMs);
            if (lastAct <= 0) return;

            ulong now = NativeMethods.GetTickCount64();
            if (now < (ulong)lastAct) return;
            ulong idleMs = now - (ulong)lastAct;

            // 1. Working Set trim (>45 MB, >=90s idle — avoids page-fault storms)
            if (!_trimmedDuringCurrentIdle && idleMs >= IdleWorkingSetTrimDelayMs)
            {
                try
                {
                    using (var cur = Process.GetCurrentProcess())
                    {
                        if (cur.WorkingSet64 > WorkingSetTrimThresholdBytes)
                        {
                            if (NativeMethods.SetProcessWorkingSetSize(cur.Handle, new IntPtr(-1), new IntPtr(-1)))
                            {
                                _trimmedDuringCurrentIdle = true;
                            }
                        }
                    }
                }
                catch { }
            }

            // 2. Idle-only LOH compaction (>=30s idle, >12 MB managed heap, never on hot task thread!)
            if (!_lohCompactedDuringCurrentIdle && idleMs >= IdleLohCompactDelayMs && !IsTaskRunning())
            {
                try
                {
                    if (GC.GetTotalMemory(false) > LohCompactMemoryThresholdBytes)
                    {
                        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                        GC.Collect(2, GCCollectionMode.Forced, true, true);
                        _lohCompactedDuringCurrentIdle = true;
                    }
                }
                catch { }
            }

            // 3. Release idle WinRT OcrEngine instances after 60s idle
            if (!_ocrTrimmedDuringCurrentIdle && idleMs >= IdleOcrTrimDelayMs && !IsTaskRunning())
            {
                try
                {
                    ScreenAndUia.TrimIdleOcrEngines();
                    _ocrTrimmedDuringCurrentIdle = true;
                }
                catch { }
            }

            // 4. Request LocalAsrSidecar idle Whisper model unload after 180s idle
            if (!_sidecarUnloadedDuringCurrentIdle && idleMs >= IdleSidecarUnloadDelayMs && !IsTaskRunning())
            {
                try
                {
                    if (_localAsr != null)
                    {
                        _localAsr.RequestIdleUnload();
                    }
                    _sidecarUnloadedDuringCurrentIdle = true;
                }
                catch { }
            }
        }

        private int CurrentTaskGen()
        {
            return Interlocked.CompareExchange(ref _taskGen, 0, 0);
        }

        private int CurrentCancelGen()
        {
            return Interlocked.CompareExchange(ref _cancelGen, 0, 0);
        }

        private int CurrentBargeInGen()
        {
            return Interlocked.CompareExchange(ref _bargeInGen, 0, 0);
        }

        private bool IsTaskRunning()
        {
            return Interlocked.CompareExchange(ref _runningGen, 0, 0) != 0;
        }

        private void CancelWorkTokenOnly()
        {
            CancellationTokenSource c = null;
            lock (_dispatchLock)
            {
                Interlocked.Increment(ref _taskGen);
                Interlocked.Increment(ref _cancelGen);
                Interlocked.Exchange(ref _runningGen, 0);
                _isAsrPreGateRunning = false;
                _isTaskExecuting = false;
                lock (_ctsLock)
                {
                    c = _cts;
                    _cts = null;
                }
            }
            if (c != null)
            {
                try { c.Cancel(); } catch { }
            }
            // NEVER call c.Dispose() here — RunAgentWorker's finally strictly owns Dispose()!
            SyncDialogStateAndRecorderMode();
        }

        private void CancelBargeInTokenOnly()
        {
            CancellationTokenSource b = null;
            lock (_dispatchLock)
            {
                Interlocked.Increment(ref _bargeInGen);
                lock (_bargeInLock)
                {
                    b = _bargeInCts;
                    _bargeInCts = null;
                }
            }
            if (b != null)
            {
                try { b.Cancel(); } catch { }
            }
            // NEVER call b.Dispose() here — RunBargeInWorker's finally strictly owns Dispose()!
        }

        private void CancelWork(bool showStoppedMessage)
        {
            string interruptedActive = _isTaskExecuting ? (_activeCommandText ?? "") : "";
            if (!string.IsNullOrWhiteSpace(interruptedActive))
            {
                RecordEngineVoiceTurnSafe("interrupted_task", interruptedActive, "cancel_work");
            }
            CancelHeldWavFallback("cancel_work");
            CancelPendingInterimStop("cancel_work");
            CancelHeldIncompleteClause("cancel_work");
            CancelLiveSpeculativeCapture("cancel_work");
            if (DesktopOps.IsReadingScrollActive)
            {
                try { DesktopOps.ControlReadingScroll("stop"); } catch { }
            }
            ClearPendingAsrQueue();
            CancelWorkTokenOnly();
            CancelBargeInTokenOnly();
            try { ScreenOverlayHost.HideReadingHud(); } catch { }
            try { _client.ResetLiveBrainSession(); } catch { }
            _recorder.FastBargeInMode = false;
            ResetDictationPauseToleranceSafe();
            _activeCommandText = "";
            if (!_exiting && !_disposed)
            {
                SafeBeginInvoke(delegate
                {
                    if (_exiting || _disposed) return;
                    _capsule.SetRecognizingPulse(false);
                    _capsule.SetLivePartialTranscript("");
                    _capsule.ClearLiveActivityIfNotAwaiting(_engine != null && _engine.IsAwaitingUserCheckpoint);
                });
            }
            if (showStoppedMessage && (CurrentState == CapsuleState.Working || CurrentState == CapsuleState.Retrying))
            {
                UpdateUi(CapsuleState.Standby, "Остановлено · готов к новой команде");
            }
        }

        private void SafeBeginInvoke(Action action)
        {
            SafeBeginInvoke(DispatcherPriority.Normal, action);
        }

        private void SafeBeginInvoke(DispatcherPriority priority, Action action)
        {
            if (action == null || _exiting || _disposed || _dispatcher == null) return;
            try
            {
                if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return;
                _dispatcher.BeginInvoke(priority, action);
            }
            catch { }
        }

        private System.Drawing.Icon GetTrayIconForState(CapsuleState state)
        {
            if (state == CapsuleState.Listening)
            {
                if (_iconListening == null) _iconListening = BuildTrayIcon(System.Drawing.Color.FromArgb(45, 212, 154));
                return _iconListening;
            }
            if (state == CapsuleState.Working || state == CapsuleState.Retrying)
            {
                if (_iconWorking == null) _iconWorking = BuildTrayIcon(System.Drawing.Color.FromArgb(125, 211, 252));
                return _iconWorking;
            }
            if (state == CapsuleState.Error)
            {
                if (_iconError == null) _iconError = BuildTrayIcon(System.Drawing.Color.FromArgb(255, 152, 149));
                return _iconError;
            }
            if (_iconReady == null) _iconReady = BuildTrayIcon(System.Drawing.Color.FromArgb(178, 184, 196));
            return _iconReady;
        }

        private void RecordEngineVoiceTurnSafe(string role, string text, string note)
        {
            if (_engine == null) return;
            string cleanText = (text ?? "").Trim();
            string cleanNote = (note ?? "").Trim();
            if (cleanText.Length == 0 && cleanNote.Length == 0) return;
            string cleanRole = string.IsNullOrWhiteSpace(role) ? "user" : role.Trim();

            ulong now = NativeMethods.GetTickCount64();
            lock (_voiceTurnRecLock)
            {
                if (string.Equals(_lastRecordedVoiceRole, cleanRole, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(_lastRecordedVoiceText, cleanText, StringComparison.Ordinal) &&
                    now >= _lastRecordedVoiceTickMs &&
                    (now - _lastRecordedVoiceTickMs) < 2000UL)
                {
                    return;
                }
                _lastRecordedVoiceRole = cleanRole;
                _lastRecordedVoiceText = cleanText;
                _lastRecordedVoiceTickMs = now;
            }

            try
            {
                _engine.RecordRecentVoiceTurn(cleanRole, cleanText, cleanNote);
            }
            catch { }
        }

        private static void LogStartupProcessIndependence()
        {
            try
            {
                int pid = 0;
                using (Process cur = Process.GetCurrentProcess())
                {
                    pid = cur.Id;
                }

                bool detached = false;
                string[] cmdArgs = Environment.GetCommandLineArgs();
                if (cmdArgs != null)
                {
                    for (int i = 0; i < cmdArgs.Length; i++)
                    {
                        if (string.Equals(cmdArgs[i], ProcessDetacher.DetachedArgFlag, StringComparison.OrdinalIgnoreCase))
                        {
                            detached = true;
                            break;
                        }
                    }
                }

                bool inJob = ProcessDetacher.IsCurrentProcessInJobObject();
                string ancestorChain;
                bool underHost = ProcessDetacher.IsLaunchedUnderHostIdeOrTerminal(out ancestorChain);
                string safeAncestor = string.IsNullOrWhiteSpace(ancestorChain)
                    ? "none"
                    : SecurityPolicy.ScrubSecretsForLog(ancestorChain);

                TrayLogger.Log(string.Format(
                    "STARTUP_PROCESS_INDEPENDENCE pid={0} detached={1} in_job={2} ancestor={3} host_ide={4}",
                    pid,
                    detached,
                    inJob,
                    safeAncestor,
                    underHost));
            }
            catch (Exception ex)
            {
                TrayLogger.Log("STARTUP_PROCESS_INDEPENDENCE_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
            }
        }

        private void OnEngineMissionProgressChanged(string badge, bool awaitingUser)
        {
            if (_exiting || _disposed) return;
            string safeBadge = badge ?? "";
            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                _capsule.SetMissionProgress(safeBadge, awaitingUser);
            });
        }

        private void OnEngineRichActivityChanged(
            string fullUserTranscript,
            string currentActionRu,
            List<string> stepLines,
            bool awaitingUser,
            string latestSteeringText)
        {
            if (_exiting || _disposed) return;
            string safeTranscript = fullUserTranscript ?? "";
            string safeAction = currentActionRu ?? "";
            List<string> safeSteps = (stepLines != null) ? new List<string>(stepLines) : null;
            string safeSteering = latestSteeringText ?? "";
            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                bool isClear = string.IsNullOrEmpty(safeTranscript) &&
                               string.IsNullOrEmpty(safeAction) &&
                               (safeSteps == null || safeSteps.Count == 0) &&
                               string.IsNullOrEmpty(safeSteering);
                if (isClear)
                {
                    _lastRichTranscript = "";
                    _lastRichStepLines = null;
                    _lastRichSteering = "";
                }
                else
                {
                    _lastRichTranscript = safeTranscript;
                    _lastRichStepLines = (safeSteps != null && safeSteps.Count > 0) ? new List<string>(safeSteps) : null;
                    _lastRichSteering = safeSteering;
                }
                _capsule.SetRichActivityState(safeTranscript, safeAction, safeSteps, awaitingUser, safeSteering);
            });
        }

        private void OnCapsuleMissionDismissRequested()
        {
            if (_exiting || _disposed) return;
            TrayLogger.Log("HUD_MISSION_DISMISS_REQUESTED");
            try
            {
                if (_engine != null)
                {
                    _engine.ClearActiveMission();
                }
            }
            catch { }

            Action clearUi = delegate
            {
                if (_exiting || _disposed) return;
                _lastRichTranscript = "";
                _lastRichStepLines = null;
                _lastRichSteering = "";
                _capsule.SetMissionProgress("", false);
                _capsule.ClearLiveActivityIfNotAwaiting(false);
                _capsule.HideAnswerCardSafe();
            };
            if (_dispatcher != null && _dispatcher.CheckAccess())
            {
                clearUi();
            }
            else
            {
                SafeBeginInvoke(clearUi);
            }
        }

        private void ClearActiveMissionAndHud()
        {
            try
            {
                if (_engine != null)
                {
                    _engine.ClearActiveMission();
                }
            }
            catch { }
            if (!_exiting && !_disposed)
            {
                SafeBeginInvoke(delegate
                {
                    if (_exiting || _disposed) return;
                    _lastRichTranscript = "";
                    _lastRichStepLines = null;
                    _lastRichSteering = "";
                    _capsule.SetMissionProgress("", false);
                    _capsule.ClearLiveActivityIfNotAwaiting(false);
                    _capsule.HideAnswerCardSafe();
                });
            }
        }

        private string GetEffectiveActiveBrainBadgeSafe()
        {
            try
            {
                string lastServed = (_client != null) ? (_client.LastServedModel ?? string.Empty) : string.Empty;
                string badge = ProviderRouter.GetEffectiveActiveBrainBadgeText(_settings, lastServed);
                if (!string.IsNullOrWhiteSpace(badge))
                {
                    return badge.Trim();
                }
            }
            catch { }
            return GetFriendlyModelTierName(_client != null ? _client.ActiveTier : ModelTier.SmartFast);
        }

        private string RefreshTruthfulBrainBadgeAndFailoverOnUi(bool allowCapsuleNotice, bool isIdleTransition)
        {
            if (_exiting || _disposed) return "";

            string lastServed = (_client != null) ? (_client.LastServedModel ?? string.Empty) : string.Empty;
            string badge = "";
            string failoverNotice = "";
            try
            {
                badge = ProviderRouter.GetEffectiveActiveBrainBadgeText(_settings, lastServed) ?? "";
            }
            catch { }
            try
            {
                failoverNotice = ProviderRouter.GetActiveFailoverNoticeRu(_settings, lastServed) ?? "";
            }
            catch { }

            badge = badge.Trim();
            failoverNotice = failoverNotice.Trim();
            if (string.IsNullOrEmpty(badge))
            {
                badge = GetFriendlyModelTierName(_client != null ? _client.ActiveTier : ModelTier.SmartFast);
            }

            bool badgeChanged = false;
            bool shouldShowCapsuleNotice = false;

            lock (_brainUiLock)
            {
                if (!string.Equals(_lastEffectiveBrainBadge, badge, StringComparison.Ordinal))
                {
                    _lastEffectiveBrainBadge = badge;
                    badgeChanged = true;
                }

                if (string.IsNullOrEmpty(failoverNotice))
                {
                    _lastShownFailoverNoticeRu = "";
                    _failoverNoticePendingIdleDisplay = false;
                }
                else if (allowCapsuleNotice)
                {
                    bool isNewNotice = !string.Equals(_lastShownFailoverNoticeRu, failoverNotice, StringComparison.Ordinal);
                    if (isNewNotice)
                    {
                        _lastShownFailoverNoticeRu = failoverNotice;
                        _failoverNoticePendingIdleDisplay = !isIdleTransition;
                        shouldShowCapsuleNotice = true;
                    }
                    else if (isIdleTransition && _failoverNoticePendingIdleDisplay)
                    {
                        _failoverNoticePendingIdleDisplay = false;
                        shouldShowCapsuleNotice = true;
                    }
                }
            }

            if (badgeChanged)
            {
                TrayLogger.Log(string.Format(
                    "BRAIN_BADGE_REFRESH badge={0} served={1}",
                    badge,
                    string.IsNullOrEmpty(lastServed) ? "none" : lastServed));
            }

            SyncTrayVisualsForState(CurrentState);

            if (shouldShowCapsuleNotice)
            {
                TrayLogger.Log("BRAIN_FAILOVER_NOTICE text=" + failoverNotice);
                try
                {
                    _capsule.ShowCalmUnheardHint(Truncate(failoverNotice, 58));
                }
                catch { }
            }

            return badge;
        }

        private void CheckPassiveBrainBadgeChangeFromIdle()
        {
            if (_exiting || _disposed) return;
            string lastServed = (_client != null) ? (_client.LastServedModel ?? string.Empty) : string.Empty;
            string badge = "";
            string failoverNotice = "";
            try { badge = (ProviderRouter.GetEffectiveActiveBrainBadgeText(_settings, lastServed) ?? "").Trim(); } catch { }
            try { failoverNotice = (ProviderRouter.GetActiveFailoverNoticeRu(_settings, lastServed) ?? "").Trim(); } catch { }

            bool changed = false;
            lock (_brainUiLock)
            {
                if (!string.IsNullOrEmpty(badge) &&
                    !string.Equals(_lastEffectiveBrainBadge, badge, StringComparison.Ordinal))
                {
                    changed = true;
                }
                else if (!string.Equals(_lastShownFailoverNoticeRu, failoverNotice, StringComparison.Ordinal))
                {
                    changed = true;
                }
            }

            if (changed)
            {
                SafeBeginInvoke(delegate
                {
                    if (_exiting || _disposed) return;
                    RefreshTruthfulBrainBadgeAndFailoverOnUi(true, true);
                });
            }
        }

        private void SyncTrayVisualsForState(CapsuleState state)
        {
            string brainBadge = GetEffectiveActiveBrainBadgeSafe();
            lock (_brainUiLock)
            {
                if (!string.IsNullOrEmpty(brainBadge))
                {
                    _lastEffectiveBrainBadge = brainBadge;
                }
            }

            if (state == CapsuleState.Listening)
            {
                _lastStatusText = "Статус: слушаю · " + brainBadge;
                if (_tray != null) _tray.Icon = GetTrayIconForState(CapsuleState.Listening);
                SetTrayText("Skydive · " + brainBadge);
            }
            else if (state == CapsuleState.Working)
            {
                _lastStatusText = "Статус: выполняю · " + brainBadge;
                if (_tray != null) _tray.Icon = GetTrayIconForState(CapsuleState.Working);
                SetTrayText("Skydive: работаю · " + brainBadge);
            }
            else if (state == CapsuleState.Retrying)
            {
                _lastStatusText = "Статус: повтор · " + brainBadge;
                if (_tray != null) _tray.Icon = GetTrayIconForState(CapsuleState.Retrying);
                SetTrayText("Skydive: повтор · " + brainBadge);
            }
            else if (state == CapsuleState.Error)
            {
                _lastStatusText = "Статус: ошибка (см. журнал)";
                if (_tray != null) _tray.Icon = GetTrayIconForState(CapsuleState.Error);
                SetTrayText("Skydive: ошибка (см. журнал)");
            }
            else
            {
                _lastStatusText = "Статус: готов · " + brainBadge;
                if (_tray != null) _tray.Icon = GetTrayIconForState(CapsuleState.Standby);
                SetTrayText("Skydive (" + brainBadge + ") · " + _capsule.HotkeyLabel);
            }

            if (_statusItem != null)
            {
                _statusItem.Text = _lastStatusText;
            }
        }

        private void UpdateUi(CapsuleState state, string detail)
        {
            CurrentState = state;
            if (state != CapsuleState.Listening)
            {
                _capsule.UpdateAudioLevel(0.0);
            }
            _capsule.ApplyState(state, detail);
            SyncTrayVisualsForState(state);
        }

        private void SetTrayText(string text)
        {
            if (_tray == null) return;
            try
            {
                _tray.Text = Truncate(text, 63);
            }
            catch { }
        }

        private void OpenLog()
        {
            try
            {
                if (!File.Exists(TrayLogger.LogFile)) TrayLogger.Reset("Skydive Log");
                string notepadPath = Path.Combine(Environment.SystemDirectory, "notepad.exe");
                var psi = new ProcessStartInfo(notepadPath, "\"" + TrayLogger.LogFile + "\"");
                psi.UseShellExecute = false;
                using (Process proc = Process.Start(psi))
                {
                }
            }
            catch { }
        }

        private void RestartApp()
        {
            if (_exiting) return;
            TrayLogger.Log("RESTART_REQUESTED");
            try
            {
                string exePath = typeof(Program).Assembly.Location;
                if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
                {
                    using (Process cur = Process.GetCurrentProcess())
                    {
                        exePath = cur.MainModule.FileName;
                    }
                }
                if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                {
                    var psi = new ProcessStartInfo(exePath, "--restart-wait");
                    psi.UseShellExecute = false;
                    psi.WorkingDirectory = Path.GetDirectoryName(exePath);
                    using (Process started = Process.Start(psi))
                    {
                    }
                }
            }
            catch (Exception ex)
            {
                TrayLogger.Log("RESTART_ERR: " + ex.Message);
            }
            ExitApp();
        }

        private void ExitApp()
        {
            if (_exiting) return;
            _exiting = true;
            CancelWork(false);
            CloseOverlaySafe();
            try { _capsule.UnregisterGlobalHotkey(); } catch { }
            _capsule.AllowRealClose = true;
            Dispose();
            System.Windows.Application app = System.Windows.Application.Current;
            if (app != null)
            {
                app.Shutdown();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _exiting = true;

            try { _disposeEvent.Set(); } catch { }
            try { CliBridgeProvider.ShutdownAllWarmWorkers(); } catch { }

            // Unhook static & instance events cleanly
            DesktopOps.ConfirmHighRiskAction = null;
            SettingsModalWindow.IsLocalOfflineAsrReady = null;
            try { NativeMethods.DefaultCaptureDeviceChanged -= OnDefaultCaptureDeviceChanged; } catch { }
            try { NativeMethods.DefaultRenderDeviceChanged -= OnDefaultRenderDeviceChanged; } catch { }

            try { _duckingMonitor.SpeakerActivityChanged -= OnSpeakerActivityChanged; } catch { }
            try { _recorder.SpeechStarted -= OnSpeechStarted; } catch { }
            try { _recorder.SpeechEnded -= OnSpeechEnded; } catch { }
            try { _recorder.DialogActiveMode = false; } catch { }
            try { _recorder.StreamingAsrActive = false; } catch { }
            try { _recorder.DictationPauseToleranceActive = false; } catch { }
            try { if (_rawPcmHooked) _recorder.RawPcmChunkCaptured -= OnRawPcmChunkCaptured; } catch { }
            try { _recorder.LevelChanged -= OnAudioLevelChanged; } catch { }
            try { _recorder.RecordingFinishedEx -= OnRecordingFinishedEx; } catch { }
            try { _recorder.DeviceOpened -= OnRecorderDeviceOpened; } catch { }
            try { _recorder.ErrorOccurred -= OnRecorderError; } catch { }
            try { _recorder.DeadMicDetected -= OnDeadMicDetected; } catch { }

            try
            {
                if (_liveAsr != null)
                {
                    _liveAsr.DictationPauseToleranceActive = false;
                    _liveAsr.InterimTranscriptUpdated -= OnLiveAsrInterimTranscript;
                    _liveAsr.FinalTranscriptReady -= OnLiveAsrFinalTranscript;
                    _liveAsr.ServerVoiceActivityChanged -= OnLiveAsrServerVadChanged;
                    _liveAsr.Dispose();
                }
            }
            catch { }

            try { _capsule.CommandSubmitted -= OnCommandSubmitted; } catch { }
            try { _capsule.MicToggled -= OnCapsuleMicToggled; } catch { }
            try { _capsule.GlobalHotkeyPressed -= OnGlobalHotkeyPressed; } catch { }
            try { _capsule.TypeHotkeyPressed -= OnTypeHotkeyPressed; } catch { }
            try { _capsule.HideRequested -= OnHideRequested; } catch { }
            try { _capsule.RetryRequested -= OnRetryRequested; } catch { }
            try { _capsule.EditTranscriptRequested -= OnEditTranscriptRequested; } catch { }
            try { _capsule.PositionChanged -= OnCapsulePositionChanged; } catch { }
            try { _capsule.SettingsMenuRequested -= OnSettingsMenuRequested; } catch { }
            try { _capsule.SettingsHubRequested -= OnSettingsHubRequested; } catch { }
            try { _capsule.ListeningModeSelected -= OnCapsuleListeningModeSelected; } catch { }
            try { _capsule.ResetPositionRequested -= OnCapsuleResetPositionRequested; } catch { }
            try { _capsule.OnboardingDismissed -= OnCapsuleOnboardingDismissed; } catch { }
            try { _capsule.OnMissionDismissRequested -= OnCapsuleMissionDismissRequested; } catch { }

            try
            {
                SettingsModalWindow sw = _settingsWindow;
                _settingsWindow = null;
                if (sw != null)
                {
                    sw.SettingsApplied -= OnSettingsAppliedFromModal;
                    sw.MicPauseRequested -= OnSettingsModalMicPauseRequested;
                    try { sw.LocalOfflineTranscriber = null; } catch { }
                    if (_dispatcher != null && _dispatcher.CheckAccess())
                    {
                        sw.Close();
                    }
                    else if (_dispatcher != null && !_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
                    {
                        _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(delegate
                        {
                            try { sw.Close(); } catch { }
                        }));
                    }
                }
            }
            catch { }

            try
            {
                if (_dialogWindowTimer != null)
                {
                    _dialogWindowTimer.Tick -= OnDialogWindowTimerTick;
                    if (_dispatcher != null && _dispatcher.CheckAccess())
                    {
                        _dialogWindowTimer.Stop();
                    }
                }
            }
            catch { }

            try { _updateCts.Cancel(); } catch { }

            CancelHeldWavFallback("dispose");
            CancelPendingInterimStop("dispose");
            CancelHeldIncompleteClause("dispose");
            CancelLiveSpeculativeCapture("dispose");
            ClearPendingAsrQueue();
            CancelWorkTokenOnly();
            CancelBargeInTokenOnly();
            CloseOverlaySafe();

            // Wait for any in-flight timer callbacks to finish before tearing down
            try
            {
                if (_updateCheckTimer != null)
                {
                    using (var updTimerDone = new ManualResetEvent(false))
                    {
                        if (_updateCheckTimer.Dispose(updTimerDone))
                        {
                            updTimerDone.WaitOne(350);
                        }
                    }
                }
            }
            catch { }

            try
            {
                if (_idleTrimTimer != null)
                {
                    using (var timerDone = new ManualResetEvent(false))
                    {
                        if (_idleTrimTimer.Dispose(timerDone))
                        {
                            timerDone.WaitOne(500);
                        }
                    }
                }
            }
            catch { }

            try { _updateCts.Dispose(); } catch { }
            try { _engine.OnMissionProgressChanged -= OnEngineMissionProgressChanged; } catch { }
            try { _engine.OnRichActivityChanged -= OnEngineRichActivityChanged; } catch { }
            try { _engine.AttachLocalAsrSidecar(null); } catch { }
            lock (_localAsrSwapLock)
            {
                try { if (_localAsr != null) _localAsr.Dispose(); } catch { }
                _localAsr = null;
            }
            try { _duckingMonitor.Dispose(); } catch { }
            try { _recorder.Dispose(); } catch { }
            try { if (_client != null) _client.Dispose(); } catch { }

            try
            {
                if (_tray != null)
                {
                    _tray.MouseClick -= OnTrayMouseClick;
                    _tray.Visible = false;
                    _tray.Dispose();
                }
            }
            catch { }
            try
            {
                if (_menu != null)
                {
                    _menu.Opening -= OnTrayMenuOpening;
                    _menu.Dispose();
                }
            }
            catch { }
            try { if (_menuFont != null) _menuFont.Dispose(); } catch { }
            try { if (_iconReady != null) _iconReady.Dispose(); } catch { }
            try { if (_iconListening != null) _iconListening.Dispose(); } catch { }
            try { if (_iconWorking != null) _iconWorking.Dispose(); } catch { }
            try { if (_iconError != null) _iconError.Dispose(); } catch { }
            try { _disposeEvent.Dispose(); } catch { }
        }

        // === v11 Multi-Provider, Settings Hub, AutoUpdater & Local ASR Mode Wiring ===

        private bool HasAnyAiBrainConfigured()
        {
            try
            {
                if (ProviderVault.HasAnyConfiguredKeyOrCli(_settings))
                {
                    return true;
                }
            }
            catch { }
            return _client != null && _client.HasApiKey;
        }

        private bool HasGeminiApiKeyAvailable()
        {
            try
            {
                if (!string.IsNullOrEmpty(ProviderVault.GetPrimaryGeminiKey()))
                {
                    return true;
                }
            }
            catch { }
            return _client != null && _client.HasApiKey;
        }

        internal static string ResolveEffectiveLocalAsrMode(string configuredLocalAsrMode, bool enableLiveStreaming, bool hasCloudAsrKey)
        {
            string mode = string.IsNullOrEmpty(configuredLocalAsrMode) ? UserSettings.LocalAsrAuto : configuredLocalAsrMode;
            if (string.Equals(mode, UserSettings.LocalAsrAuto, StringComparison.OrdinalIgnoreCase) &&
                enableLiveStreaming &&
                hasCloudAsrKey)
            {
                return UserSettings.LocalAsrVadOnly;
            }
            return mode;
        }

        private void PromoteLocalAsrToAutoWhisperIfNeeded(string reason)
        {
            if (_exiting || _disposed || !_localAsrInVadOnlyForLive) return;
            if (!string.Equals(_settings.LocalAsrMode, UserSettings.LocalAsrAuto, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            LocalAsrSidecar oldSidecar = null;
            LocalAsrSidecar nextSidecar = null;
            lock (_localAsrSwapLock)
            {
                if (_exiting || _disposed || !_localAsrInVadOnlyForLive) return;
                _localAsrInVadOnlyForLive = false;
                oldSidecar = _localAsr;
                nextSidecar = new LocalAsrSidecar(UserSettings.LocalAsrAuto, _settings.LocalPythonPath);
                _localAsr = nextSidecar;
            }

            try { _engine.AttachLocalAsrSidecar(nextSidecar); } catch { }
            try { nextSidecar.StartBackgroundWarmup(); } catch { }
            if (oldSidecar != null)
            {
                try { oldSidecar.Dispose(); } catch { }
            }
            TrayLogger.Log("LOCAL_ASR_PROMOTED_FULL_WHISPER reason=" + (reason ?? "cloud_unavailable"));
        }

        internal void NotifyTtsPlaybackEnded()
        {
            Interlocked.Exchange(ref _lastTtsEndTickMs, (long)NativeMethods.GetTickCount64());
        }

        private void OnSettingsHubRequested()
        {
            if (_exiting || _disposed) return;
            SafeBeginInvoke(delegate { OpenSettingsModal(0); });
        }

        private void OpenSettingsHub()
        {
            OpenSettingsModal(0);
        }

        internal void OpenSettingsModal(int initialTab = 0)
        {
            if (_exiting || _disposed) return;
            try
            {
                SettingsModalWindow.IsLocalOfflineAsrReady = CheckLocalOfflineAsrReady;

                if (_settingsWindow != null)
                {
                    if (_settingsWindow.WindowState == System.Windows.WindowState.Minimized)
                    {
                        _settingsWindow.WindowState = System.Windows.WindowState.Normal;
                    }
                    if (initialTab >= 0)
                    {
                        _settingsWindow.SelectTabForStartup(initialTab);
                    }
                    _settingsWindow.Show();
                    _settingsWindow.Activate();
                    TrayLogger.Log("SETTINGS_MODAL_ACTIVATED tab=" + initialTab);
                    return;
                }

                // SettingsModalWindow Tab 5 runs AutoUpdater.CheckForUpdateSync directly and
                // renders status in-modal; pass null callback so manual modal check never spawns a
                // duplicate background HTTP fetch or Capsule toast behind the modal.
                SettingsModalWindow win = new SettingsModalWindow(CloneSettingsSnapshot(), null);
                win.SettingsApplied += OnSettingsAppliedFromModal;
                win.MicPauseRequested += OnSettingsModalMicPauseRequested;
                win.LocalOfflineTranscriber = TryTranscribeWithLocalSidecarForSettings;
                win.SelectTabForStartup(initialTab);
                win.Closed += delegate
                {
                    try { win.SettingsApplied -= OnSettingsAppliedFromModal; } catch { }
                    try { win.MicPauseRequested -= OnSettingsModalMicPauseRequested; } catch { }
                    try { win.LocalOfflineTranscriber = null; } catch { }
                    if (_micPausedForSettingsDictation)
                    {
                        OnSettingsModalMicPauseRequested(false);
                    }
                    if (object.ReferenceEquals(_settingsWindow, win))
                    {
                        _settingsWindow = null;
                    }
                };
                _settingsWindow = win;
                win.Show();
                win.Activate();
                TrayLogger.Log("SETTINGS_HUB_OPENED tab=" + initialTab);
            }
            catch (Exception ex)
            {
                TrayLogger.Log("SETTINGS_HUB_OPEN_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
            }
        }

        private bool CheckLocalOfflineAsrReady()
        {
            if (_exiting || _disposed) return false;
            try
            {
                LocalAsrSidecar sidecar;
                lock (_localAsrSwapLock)
                {
                    sidecar = _localAsr;
                }
                if (sidecar == null || !sidecar.IsReady || !sidecar.IsVadReady)
                {
                    return false;
                }
                return string.Equals(sidecar.ActiveMode, "full", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private string TryTranscribeWithLocalSidecarForSettings(byte[] wavBytes, CancellationToken cancel)
        {
            if (_exiting || _disposed || wavBytes == null || wavBytes.Length < 4000)
            {
                return null;
            }
            if (cancel.IsCancellationRequested)
            {
                return null;
            }

            LocalAsrSidecar sidecar;
            lock (_localAsrSwapLock)
            {
                sidecar = _localAsr;
            }
            if (sidecar == null || !sidecar.IsVadReady)
            {
                return null;
            }

            try
            {
                // Pass dialogActive=false so local Whisper handles full multi-second Settings Hub
                // dictation segments (up to 66s) instead of escalating clips > 2.4s to cloud ASR.
                LocalAsrResult res = sidecar.ProcessAudioWav(wavBytes, true, false, cancel);
                if (res == null || !res.SidecarHandled || !res.SpeechDetected || res.NeedsCloudEscalation)
                {
                    return null;
                }

                string text = (res.Transcript ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(text))
                {
                    return null;
                }

                string norm = VoicePolicy.NormalizeLocalAsrPhonetics(text);
                norm = VoicePolicy.NormalizeNoisyRussianTranscript(norm);
                norm = (norm ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(norm) || VoicePolicy.IsPromptEchoOrTimestampHallucination(norm))
                {
                    return null;
                }

                TrayLogger.Log(string.Format(
                    "SETTINGS_KB_DICTATION_LOCAL_OK vad_ms={0} asr_ms={1} chars={2}",
                    res.VadMs,
                    res.AsrMs,
                    norm.Length));
                return norm;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception ex)
            {
                TrayLogger.Log("SETTINGS_KB_DICTATION_LOCAL_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                return null;
            }
        }

        private void OnSettingsModalMicPauseRequested(bool pauseRequested)
        {
            if (_exiting || _disposed) return;

            if (pauseRequested)
            {
                bool alreadyPaused = _micPausedForSettingsDictation;
                bool wasRec = _recorder != null && _recorder.IsRecording;
                bool wasCont = _handsFreeEnabled;
                _micPausedForSettingsDictation = true;
                if (!alreadyPaused)
                {
                    _micWasRecordingBeforeSettingsPause = wasRec;
                    _micWasContinuousBeforeSettingsPause = wasCont;
                }

                // Immediately halt tray mic & live ASR synchronously so SettingsModalWindow can open WaveIn cleanly
                CancelLiveSpeculativeCapture("settings_dictation_pause");
                CancelHeldWavFallback("settings_dictation_pause");
                CancelHeldIncompleteClause("settings_dictation_pause");
                StopLiveAsrSessionSafe();
                try { if (_recorder != null) _recorder.Stop(false); } catch { }
                try { if (_duckingMonitor != null) _duckingMonitor.SetPaused(true); } catch { }

                TrayLogger.Log(string.Format(
                    "MIC_PAUSED_FOR_SETTINGS_DICTATION was_recording={0} continuous={1}",
                    _micWasRecordingBeforeSettingsPause,
                    _micWasContinuousBeforeSettingsPause));

                Action updateUiAction = delegate
                {
                    if (_exiting || _disposed || !_micPausedForSettingsDictation) return;
                    if (!_isTaskExecuting && !IsTaskRunning())
                    {
                        _capsule.UpdateAudioLevel(0.0);
                        _capsule.SetLivePartialTranscript("");
                        UpdateUi(CapsuleState.Standby, "Диктовка в настройках…");
                    }
                };
                if (_dispatcher != null && _dispatcher.CheckAccess())
                {
                    updateUiAction();
                }
                else
                {
                    SafeBeginInvoke(updateUiAction);
                }
            }
            else
            {
                if (!_micPausedForSettingsDictation) return;
                _micPausedForSettingsDictation = false;
                bool shouldResume = _micWasRecordingBeforeSettingsPause && !_userMuted && !_exiting && !_disposed;
                bool resumeContinuous = _micWasContinuousBeforeSettingsPause || _handsFreeEnabled;
                _micWasRecordingBeforeSettingsPause = false;
                _micWasContinuousBeforeSettingsPause = false;

                TrayLogger.Log(string.Format(
                    "MIC_RESUMED_AFTER_SETTINGS_DICTATION resume={0} continuous={1}",
                    shouldResume,
                    resumeContinuous));

                Action resumeAction = delegate
                {
                    if (_exiting || _disposed || _micPausedForSettingsDictation) return;
                    if (shouldResume && HasAnyAiBrainConfigured())
                    {
                        StartListening(resumeContinuous, "settings_dictation_resume");
                    }
                    else if (!_isTaskExecuting && !IsTaskRunning())
                    {
                        if (_userMuted)
                        {
                            UpdateUi(CapsuleState.Standby, "Микрофон выкл · " + _capsule.HotkeyLabel);
                        }
                        else if (!_handsFreeEnabled)
                        {
                            UpdateUi(CapsuleState.Standby, "По кнопке · " + _capsule.HotkeyLabel);
                        }
                    }
                };
                if (_dispatcher != null && _dispatcher.CheckAccess())
                {
                    resumeAction();
                }
                else
                {
                    SafeBeginInvoke(resumeAction);
                }
            }
        }

        private void OnSettingsAppliedFromModal(UserSettings applied)
        {
            if (_exiting || _disposed || applied == null) return;
            // R1 [C3]: Clear process-wide model quota/RPD cooldowns immediately so newly added
            // Gemini/provider keys work right away without restarting Skydive.
            try { if (_client != null) _client.ClearRuntimeQuotaCooldowns(); } catch { }
            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                ApplySettingsFromHubOnUi(applied);
            });
        }

        private void ApplySettingsFromHubOnUi(UserSettings applied)
        {
            string prevMode = _listeningMode;
            bool prevOverlay = _settings.EnableScreenOverlay;

            _settings.ActiveProviderStrategy = applied.ActiveProviderStrategy;
            _settings.EnableClaudeCliBridge = applied.EnableClaudeCliBridge;
            _settings.EnableCodexCliBridge = applied.EnableCodexCliBridge;
            _settings.EnableAutoUpdateCheck = applied.EnableAutoUpdateCheck;
            _settings.UpdateManifestUrl = applied.UpdateManifestUrl;
            _settings.GitHubRepoSlug = applied.GitHubRepoSlug;
            _settings.PreferredSmartModel = applied.PreferredSmartModel;
            _settings.PreferredFastModel = applied.PreferredFastModel;
            _settings.PreferredClaudeCliModel = applied.PreferredClaudeCliModel;
            _settings.PreferredCodexCliModel = applied.PreferredCodexCliModel;

            _settings.ListeningMode = applied.ListeningMode;
            _settings.DialogTimeoutSec = applied.DialogTimeoutSec;
            _settings.EnableScreenOverlay = applied.EnableScreenOverlay;
            _settings.EnableLiveStreaming = applied.EnableLiveStreaming;
            _settings.EnableLiveBrainWs = applied.EnableLiveBrainWs;
            _settings.ModelTier = applied.ModelTier;
            _settings.SoundCuesEnabled = applied.SoundCuesEnabled;
            _settings.CompactMode = applied.CompactMode;
            _settings.ClickThroughIdle = applied.ClickThroughIdle;
            _settings.ExcludeFromCapture = applied.ExcludeFromCapture;
            _settings.AnswerAutoHideSec = applied.AnswerAutoHideSec;
            _settings.LocalAsrMode = applied.LocalAsrMode;
            _settings.LocalPythonPath = applied.LocalPythonPath;
            _settings.EnablePersonalKnowledgeBase = applied.EnablePersonalKnowledgeBase;
            _settings.EnableSpeculativeLiveCapture = applied.EnableSpeculativeLiveCapture;
            _settings.EnableFastPathWindowFocus = applied.EnableFastPathWindowFocus;
            _settings.Normalize();

            try { ProviderVault.RegisterAllSecretsForScrubbing(); } catch { }
            try { PersonalKnowledgeBase.RegisterAllVaultSecretsForScrubbing(); } catch { }

            _soundCuesEnabled = _settings.SoundCuesEnabled;
            _client.ActiveTier = _settings.GetModelTierEnum();
            _client.EnableLiveBrainWs = _settings.EnableLiveBrainWs;
            _client.ActiveSettings = CloneSettingsSnapshot();
            try { _client.ClearRuntimeQuotaCooldowns(); } catch { }
            try { CliBridgeProvider.ResetWarmClaudeSession(false); } catch { }
            TryPrewarmClaudeCliStandbyIfConfigured();
            TryPrewarmCodexCliStandbyIfConfigured();
            SaveSettingsAsync();

            if (prevOverlay != _settings.EnableScreenOverlay)
            {
                if (_settings.EnableScreenOverlay)
                {
                    InitializeOverlayDeferred();
                }
                else
                {
                    CloseOverlaySafe();
                }
            }

            bool hasGeminiKey = HasGeminiApiKeyAvailable();
            bool wantLiveAsr = _settings.EnableLiveStreaming && hasGeminiKey;
            if (_liveAsr != null)
            {
                if (wantLiveAsr)
                {
                    if (!_rawPcmHooked)
                    {
                        _recorder.RawPcmChunkCaptured += OnRawPcmChunkCaptured;
                        _rawPcmHooked = true;
                    }
                    _liveAsr.IsEnabled = true;
                    if (_handsFreeEnabled && !_userMuted && !_micPausedForSettingsDictation && _recorder.IsRecording)
                    {
                        TryEnsureLiveAsrStartedThrottled();
                    }
                }
                else
                {
                    _liveAsr.IsEnabled = false;
                    StopLiveAsrSessionSafe();
                    if (!_settings.EnableLiveStreaming)
                    {
                        PromoteLocalAsrToAutoWhisperIfNeeded("live_streaming_disabled");
                    }
                }
            }

            if (!string.Equals(prevMode, _settings.ListeningMode, StringComparison.OrdinalIgnoreCase))
            {
                SetListeningMode(_settings.ListeningMode);
            }
            else
            {
                ApplySettingsToCapsule();
                _capsule.SetDialogTimeoutSeconds(_settings.DialogTimeoutSec);
            }

            bool hasAnyBrain = HasAnyAiBrainConfigured();
            if (CurrentState == CapsuleState.Error && hasAnyBrain)
            {
                if (_handsFreeEnabled && !_userMuted)
                {
                    if (!_recorder.IsRecording)
                    {
                        StartListening(true, "settings_applied");
                    }
                    else
                    {
                        UpdateUi(CapsuleState.Listening, GetListeningDetailText());
                    }
                }
                else
                {
                    UpdateUi(CapsuleState.Standby, "Готов · " + _capsule.HotkeyLabel);
                }
            }
            else
            {
                SyncTrayVisualsForState(CurrentState);
            }

            lock (_brainUiLock)
            {
                _lastShownFailoverNoticeRu = "";
                _failoverNoticePendingIdleDisplay = false;
            }
            RefreshTruthfulBrainBadgeAndFailoverOnUi(true, true);

            UpdateAllMenuChecks();
            TrayLogger.Log(string.Format(
                "SETTINGS_HUB_APPLIED strategy={0} mode={1} dialog_sec={2} overlay={3} live_asr={4} live_brain={5} auto_update={6} has_brain={7}",
                _settings.ActiveProviderStrategy ?? "auto",
                _settings.ListeningMode ?? "",
                _settings.DialogTimeoutSec,
                _settings.EnableScreenOverlay,
                _settings.EnableLiveStreaming,
                _settings.EnableLiveBrainWs,
                _settings.EnableAutoUpdateCheck,
                hasAnyBrain));
        }

        private void OnUpdateCheckTimerTick(object state)
        {
            if (_exiting || _disposed || !_settings.EnableAutoUpdateCheck) return;
            TriggerUpdateCheckAsync(false);
        }

        private void TriggerUpdateCheckAsync(bool userInitiated)
        {
            if (_exiting || _disposed) return;
            if (Interlocked.CompareExchange(ref _updateCheckInFlight, 1, 0) != 0)
            {
                return;
            }

            UserSettings settingsSnap = CloneSettingsSnapshot();
            CancellationToken cancel = _updateCts.Token;

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (_exiting || _disposed || cancel.IsCancellationRequested) return;

                    string statusMsgRu;
                    UpdateManifestInfo info = AutoUpdater.CheckForUpdateSync(settingsSnap, cancel, out statusMsgRu);
                    if (_exiting || _disposed || cancel.IsCancellationRequested) return;

                    if (info != null && !string.IsNullOrEmpty(info.Version))
                    {
                        bool busyNow = _isTaskExecuting || IsTaskRunning();
                        lock (_updateLock)
                        {
                            _pendingUpdateInfo = info;
                            _deferredUpdatePillPending = busyNow;
                        }

                        TrayLogger.Log("AUTO_UPDATE_AVAILABLE version=" + SecurityPolicy.ScrubSecretsForLog(info.Version));
                        SafeBeginInvoke(delegate
                        {
                            if (_exiting || _disposed) return;
                            SyncInstallUpdateMenuItem();
                            if (!_isTaskExecuting && !IsTaskRunning())
                            {
                                lock (_updateLock) { _deferredUpdatePillPending = false; }
                                _capsule.ShowUpdateAvailable(info.Version, info.ReleaseNotesRu ?? "", OnUpdateInstallClicked);
                            }
                            if (userInitiated && _settingsWindow == null)
                            {
                                _capsule.ShowAnswer(
                                    ErrorHumanizer.HumanizeUpdateStatus("available", info.Version),
                                    "",
                                    AnswerCardSeverity.Normal);
                            }
                        });
                    }
                    else if (userInitiated)
                    {
                        string displayMsg = !string.IsNullOrWhiteSpace(statusMsgRu)
                            ? statusMsgRu
                            : ErrorHumanizer.HumanizeUpdateStatus("up_to_date", AutoUpdater.CurrentVersion);
                        SafeBeginInvoke(delegate
                        {
                            if (_exiting || _disposed || _settingsWindow != null) return;
                            _capsule.ShowAnswer(displayMsg, "", AnswerCardSeverity.Normal);
                        });
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    TrayLogger.Log("AUTO_UPDATE_CHECK_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                    if (userInitiated)
                    {
                        SafeBeginInvoke(delegate
                        {
                            if (_exiting || _disposed || _settingsWindow != null) return;
                            _capsule.ShowAnswer(
                                ErrorHumanizer.HumanizeUpdateStatus("check_failed", AutoUpdater.CurrentVersion),
                                "",
                                AnswerCardSeverity.Warning);
                        });
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref _updateCheckInFlight, 0);
                }
            });
        }

        private void SyncInstallUpdateMenuItem()
        {
            if (_installUpdateItem == null) return;
            UpdateManifestInfo info;
            lock (_updateLock)
            {
                info = _pendingUpdateInfo;
            }
            if (info != null && !string.IsNullOrEmpty(info.Version))
            {
                string ver = info.Version.Trim();
                if (ver.StartsWith("v", StringComparison.OrdinalIgnoreCase)) ver = ver.Substring(1);
                _installUpdateItem.Text = "Установить обновление v" + ver;
                _installUpdateItem.Visible = true;
            }
            else
            {
                _installUpdateItem.Visible = false;
            }
        }

        private void ShowDeferredUpdatePillIfIdle()
        {
            if (_exiting || _disposed || _isTaskExecuting || IsTaskRunning()) return;
            UpdateManifestInfo info = null;
            lock (_updateLock)
            {
                if (_deferredUpdatePillPending && _pendingUpdateInfo != null && !string.IsNullOrEmpty(_pendingUpdateInfo.Version))
                {
                    info = _pendingUpdateInfo;
                    _deferredUpdatePillPending = false;
                }
            }
            if (info == null) return;

            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed || _isTaskExecuting || IsTaskRunning()) return;
                _capsule.ShowUpdateAvailable(info.Version, info.ReleaseNotesRu ?? "", OnUpdateInstallClicked);
            });
        }

        private void OnUpdateInstallClicked()
        {
            if (_exiting || _disposed) return;
            UpdateManifestInfo info;
            lock (_updateLock)
            {
                info = _pendingUpdateInfo;
            }
            if (info == null || string.IsNullOrEmpty(info.Version)) return;

            if (_isTaskExecuting || IsTaskRunning())
            {
                SafeBeginInvoke(delegate
                {
                    if (_exiting || _disposed) return;
                    _capsule.ShowAnswer(
                        ErrorHumanizer.HumanizeUpdateStatus("deferred_busy", info.Version),
                        "",
                        AnswerCardSeverity.Normal);
                });
                return;
            }

            if (Interlocked.CompareExchange(ref _updateInstallInFlight, 1, 0) != 0)
            {
                return;
            }

            CancellationToken cancel = _updateCts.Token;
            string cleanVer = info.Version.Trim();
            if (cleanVer.StartsWith("v", StringComparison.OrdinalIgnoreCase)) cleanVer = cleanVer.Substring(1);

            SafeBeginInvoke(delegate
            {
                if (_exiting || _disposed) return;
                _capsule.HideUpdateAvailable();
                UpdateUi(CapsuleState.Working, "Загружаю обновление v" + cleanVer + "…");
            });

            ThreadPool.QueueUserWorkItem(delegate
            {
                bool restarting = false;
                try
                {
                    string stagedExe;
                    string stagedCfg;
                    string errRu;
                    bool downloaded = AutoUpdater.DownloadAndStageUpdate(
                        info,
                        delegate(int pct)
                        {
                            int clamped = pct < 0 ? 0 : (pct > 100 ? 100 : pct);
                            SafeBeginInvoke(delegate
                            {
                                if (_exiting || _disposed) return;
                                _capsule.ApplyState(CapsuleState.Working, "Обновление v" + cleanVer + " · " + clamped + "%");
                            });
                        },
                        cancel,
                        out stagedExe,
                        out stagedCfg,
                        out errRu);

                    if (!downloaded)
                    {
                        string failMsg = !string.IsNullOrWhiteSpace(errRu)
                            ? errRu
                            : ErrorHumanizer.HumanizeUpdateStatus("download_failed", cleanVer);
                        TrayLogger.Log("AUTO_UPDATE_STAGE_FAIL version=" + cleanVer);
                        SafeBeginInvoke(delegate
                        {
                            if (_exiting || _disposed) return;
                            RestoreIdleUiAfterUpdateAttempt();
                            _capsule.ShowAnswer(failMsg, "", AnswerCardSeverity.Warning);
                            _capsule.ShowUpdateAvailable(info.Version, info.ReleaseNotesRu ?? "", OnUpdateInstallClicked);
                        });
                        return;
                    }

                    string swapErrRu;
                    bool launched = AutoUpdater.LaunchAtomicSwapAndRestart(stagedExe, stagedCfg, out swapErrRu);
                    if (launched)
                    {
                        restarting = true;
                        TrayLogger.Log("AUTO_UPDATE_SWAP_LAUNCHED version=" + cleanVer);
                        SafeBeginInvoke(ExitApp);
                        return;
                    }

                    string swapFailMsg = !string.IsNullOrWhiteSpace(swapErrRu)
                        ? swapErrRu
                        : ErrorHumanizer.HumanizeUpdateStatus("swap_failed", cleanVer);
                    TrayLogger.Log("AUTO_UPDATE_SWAP_FAIL version=" + cleanVer);
                    SafeBeginInvoke(delegate
                    {
                        if (_exiting || _disposed) return;
                        RestoreIdleUiAfterUpdateAttempt();
                        _capsule.ShowAnswer(swapFailMsg, "", AnswerCardSeverity.Warning);
                        _capsule.ShowUpdateAvailable(info.Version, info.ReleaseNotesRu ?? "", OnUpdateInstallClicked);
                    });
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    TrayLogger.Log("AUTO_UPDATE_INSTALL_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                    SafeBeginInvoke(delegate
                    {
                        if (_exiting || _disposed) return;
                        RestoreIdleUiAfterUpdateAttempt();
                        _capsule.ShowAnswer(
                            ErrorHumanizer.HumanizeUpdateStatus("download_failed", cleanVer),
                            "",
                            AnswerCardSeverity.Warning);
                        _capsule.ShowUpdateAvailable(info.Version, info.ReleaseNotesRu ?? "", OnUpdateInstallClicked);
                    });
                }
                finally
                {
                    if (!restarting)
                    {
                        Interlocked.Exchange(ref _updateInstallInFlight, 0);
                    }
                }
            });
        }

        private void RestoreIdleUiAfterUpdateAttempt()
        {
            if (_handsFreeEnabled && !_userMuted && _recorder.IsRecording && HasAnyAiBrainConfigured())
            {
                UpdateUi(CapsuleState.Listening, GetListeningDetailText());
            }
            else
            {
                UpdateUi(CapsuleState.Standby, "Готов · " + _capsule.HotkeyLabel);
            }
        }

        // === Deterministic v10/v11/v13 Live ASR Deduplication, Adaptive Grace & Echo Helpers ===

        internal static int ComputeAdaptiveWavGraceMs(bool hasActiveLivePartial)
        {
            return ComputeAdaptiveWavGraceMs(hasActiveLivePartial, false);
        }

        internal static int ComputeAdaptiveWavGraceMs(bool hasActiveLivePartial, bool hasServerActivityStart)
        {
            if (hasActiveLivePartial) return LiveAsrWavGraceMs;
            if (hasServerActivityStart) return LiveAsrWavGraceActivityStartMs;
            return LiveAsrWavGraceNoPartialMs;
        }

        internal static bool ShouldDeferInterimStopForCompoundSpeech(
            string interimText,
            bool speechOngoing,
            ulong elapsedSinceStopInterimMs)
        {
            if (string.IsNullOrWhiteSpace(interimText)) return false;
            string trailing;
            if (VoicePolicy.TrySplitStopAndCommand(interimText, out trailing) &&
                !string.IsNullOrWhiteSpace(trailing))
            {
                return true;
            }
            if (!VoicePolicy.IsStopCommand(interimText)) return false;
            return speechOngoing && elapsedSinceStopInterimMs < (ulong)LiveInterimStopDebounceMs;
        }

        internal static bool ShouldDeferWavFallbackForLivePartial(
            bool liveAsrConnected,
            bool hasActivePartialSpeech,
            int alreadyDeferredMs)
        {
            return liveAsrConnected &&
                   hasActivePartialSpeech &&
                   alreadyDeferredMs < LiveAsrActivePartialMaxDeferMs;
        }

        internal static bool IsWithinTtsEchoWindow(ulong lastTtsEndTickMs, ulong nowTickMs)
        {
            if (lastTtsEndTickMs == 0UL) return false;
            if (nowTickMs < lastTtsEndTickMs) return false;
            return (nowTickMs - lastTtsEndTickMs) < TtsEchoWindowMs;
        }

        internal static bool ShouldDropRepeatedPhraseAsEcho(
            string heard,
            string activeCmd,
            bool stillSameActiveTask,
            ulong lastTtsEndTickMs,
            ulong nowTickMs)
        {
            if (!stillSameActiveTask) return false;
            if (!IsWithinTtsEchoWindow(lastTtsEndTickMs, nowTickMs)) return false;
            if (string.IsNullOrEmpty(heard) || string.IsNullOrEmpty(activeCmd)) return false;
            return ComputeTextSimilarity(heard, activeCmd) >= BargeInEchoThreshold;
        }

        internal static bool ShouldDeduplicateLiveVsWav(
            ulong liveTickMs,
            ulong wavStartTickMs,
            ulong wavEndTickMs,
            ulong nowTickMs,
            bool alreadyConsumed)
        {
            if (alreadyConsumed || liveTickMs == 0UL) return false;
            if (nowTickMs < liveTickMs || (nowTickMs - liveTickMs) > LiveAsrDedupWindowMs) return false;
            if (wavStartTickMs > 0UL && wavStartTickMs > liveTickMs + 400UL) return false;
            if (wavEndTickMs > 0UL && liveTickMs > wavEndTickMs + 3500UL) return false;
            return true;
        }

        internal static bool ShouldSuppressLateLiveFinalAfterWav(
            ulong wavDispatchTickMs,
            ulong speechStartTickMs,
            ulong nowTickMs,
            bool alreadyConsumed)
        {
            if (alreadyConsumed || wavDispatchTickMs == 0UL) return false;
            if (nowTickMs < wavDispatchTickMs || (nowTickMs - wavDispatchTickMs) > LiveAsrLateFinalDedupMs) return false;
            if (speechStartTickMs > wavDispatchTickMs) return false;
            return true;
        }

        // === Deterministic v12 Live ASR 25s Text Dedup, Tail Extraction & Incomplete-Clause Helpers ===

        internal static bool IsDuplicateOrOverlapOfRecentCommand(
            string candidateText,
            string recentDispatchedText,
            ulong elapsedMs,
            ulong maxWindowMs,
            out string remainingTail)
        {
            remainingTail = "";
            if (string.IsNullOrWhiteSpace(candidateText) || string.IsNullOrWhiteSpace(recentDispatchedText))
            {
                return false;
            }

            ulong effectiveWindow = maxWindowMs > 0UL ? maxWindowMs : LiveAsrTextDedupWindowMs;
            if (elapsedMs > effectiveWindow)
            {
                return false;
            }

            List<NormalizedTokenSpan> candSpans = TokenizeNormalizedWithSpans(candidateText);
            List<NormalizedTokenSpan> recentSpans = TokenizeNormalizedWithSpans(recentDispatchedText);
            if (candSpans.Count == 0 || recentSpans.Count == 0)
            {
                return false;
            }

            string normCand = JoinNormalizedTokens(candSpans);
            string normRecent = JoinNormalizedTokens(recentSpans);
            if (normCand.Length == 0 || normRecent.Length == 0)
            {
                return false;
            }

            // 1. Exact duplicate or candidate is a prefix / word-bounded substring of recent command
            if (string.Equals(normCand, normRecent, StringComparison.Ordinal))
            {
                if (elapsedMs >= 3000UL && IsRepeatableShortStepCommand(normCand))
                {
                    return false;
                }
                return true;
            }
            if (IsWordBoundedSubstring(normRecent, normCand))
            {
                if (elapsedMs >= 3000UL && IsRepeatableShortStepCommand(normCand))
                {
                    return false;
                }
                return true;
            }
            if (normCand.Length >= 5 && normRecent.StartsWith(normCand, StringComparison.Ordinal))
            {
                if (elapsedMs >= 3000UL && IsRepeatableShortStepCommand(normCand))
                {
                    return false;
                }
                return true;
            }

            // 2. Candidate extends recent command (exact leading prefix OR >=75% recent tokens in leading prefix)
            //    Extract ONLY the new undelivered continuation tail (>=12 chars OR short actionable imperative like
            //    "отправляй"/"и отправь"/"стоп"/"да"/"закрой") BEFORE Jaccard check so meaningful continuations
            //    are never silently swallowed as full duplicates!
            int m = recentSpans.Count;
            int k = candSpans.Count;
            if (k > m && (m >= 2 || normRecent.Length >= 12))
            {
                bool prefixMatched = false;
                int prefixEndExclusive = 0;

                bool exactTokenPrefix = true;
                for (int i = 0; i < m; i++)
                {
                    if (!string.Equals(candSpans[i].Token, recentSpans[i].Token, StringComparison.Ordinal))
                    {
                        exactTokenPrefix = false;
                        break;
                    }
                }

                if (exactTokenPrefix)
                {
                    prefixMatched = true;
                    prefixEndExclusive = m;
                }
                else if (normCand.StartsWith(normRecent, StringComparison.Ordinal))
                {
                    prefixMatched = true;
                    prefixEndExclusive = m;
                }
                else
                {
                    int fuzzyEnd;
                    if (TryMatchFuzzyLeadingPrefix(candSpans, recentSpans, out fuzzyEnd))
                    {
                        prefixMatched = true;
                        prefixEndExclusive = fuzzyEnd;
                    }
                }

                if (prefixMatched && prefixEndExclusive > 0 && prefixEndExclusive < k)
                {
                    int tailStartIdx = candSpans[prefixEndExclusive].StartIndex;
                    if (tailStartIdx >= 0 && tailStartIdx < candidateText.Length)
                    {
                        string rawTail = candidateText.Substring(tailStartIdx).Trim();
                        string normTail = NormalizeForCompare(rawTail);
                        bool isLongTail = (rawTail.Length >= LiveAsrMinContinuationTailChars && normTail.Length >= 10);
                        bool isShortImperativeTail = !isLongTail && IsShortActionableImperativeTail(rawTail, normTail);
                        if (isLongTail || isShortImperativeTail)
                        {
                            bool isStutterRepeat = isShortImperativeTail
                                ? (string.Equals(normRecent, normTail, StringComparison.Ordinal) ||
                                   normRecent.EndsWith(" " + normTail, StringComparison.Ordinal))
                                : (string.Equals(normRecent, normTail, StringComparison.Ordinal) ||
                                   IsWordBoundedSubstring(normRecent, normTail));
                            if (isStutterRepeat)
                            {
                                remainingTail = "";
                                return true;
                            }
                            remainingTail = rawTail;
                            return true;
                        }
                    }
                }
            }

            // 3. High token Jaccard overlap (>= 0.72) -> full duplicate
            double jaccard = ComputeTokenJaccard(candSpans, recentSpans);
            if (jaccard >= LiveAsrTextDedupJaccardThreshold)
            {
                if (elapsedMs >= 3000UL && IsRepeatableShortStepCommand(normCand))
                {
                    return false;
                }
                remainingTail = "";
                return true;
            }

            return false;
        }

        private static bool IsShortActionableImperativeTail(string rawTail, string normTail)
        {
            if (string.IsNullOrEmpty(normTail)) return false;
            if (VoicePolicy.IsStopCommand(rawTail)) return true;

            string core = normTail;
            string[] leadConnectors = new string[] { "и ", "а ", "но ", "ну ", "тогда ", "потом ", "теперь ", "давай " };
            for (int i = 0; i < leadConnectors.Length; i++)
            {
                if (core.StartsWith(leadConnectors[i], StringComparison.Ordinal))
                {
                    core = core.Substring(leadConnectors[i].Length).Trim();
                    break;
                }
            }
            if (string.IsNullOrEmpty(core)) return false;

            if (string.Equals(core, "отправляй", StringComparison.Ordinal) ||
                string.Equals(core, "отправь", StringComparison.Ordinal) ||
                string.Equals(core, "стоп", StringComparison.Ordinal) ||
                string.Equals(core, "стой", StringComparison.Ordinal) ||
                string.Equals(core, "отмена", StringComparison.Ordinal) ||
                string.Equals(core, "отмени", StringComparison.Ordinal) ||
                string.Equals(core, "хватит", StringComparison.Ordinal) ||
                string.Equals(core, "да", StringComparison.Ordinal) ||
                string.Equals(core, "нет", StringComparison.Ordinal) ||
                string.Equals(core, "ок", StringComparison.Ordinal) ||
                string.Equals(core, "окей", StringComparison.Ordinal) ||
                string.Equals(core, "жми", StringComparison.Ordinal) ||
                string.Equals(core, "нажми", StringComparison.Ordinal) ||
                string.Equals(core, "кликни", StringComparison.Ordinal) ||
                string.Equals(core, "дальше", StringComparison.Ordinal) ||
                string.Equals(core, "назад", StringComparison.Ordinal) ||
                string.Equals(core, "вперед", StringComparison.Ordinal) ||
                string.Equals(core, "закрой", StringComparison.Ordinal) ||
                string.Equals(core, "открой", StringComparison.Ordinal) ||
                string.Equals(core, "удали", StringComparison.Ordinal) ||
                string.Equals(core, "сохрани", StringComparison.Ordinal) ||
                string.Equals(core, "обнови", StringComparison.Ordinal) ||
                string.Equals(core, "пауза", StringComparison.Ordinal) ||
                string.Equals(core, "продолжи", StringComparison.Ordinal) ||
                string.Equals(core, "продолжай", StringComparison.Ordinal) ||
                string.Equals(core, "погромче", StringComparison.Ordinal) ||
                string.Equals(core, "потише", StringComparison.Ordinal) ||
                string.Equals(core, "ниже", StringComparison.Ordinal) ||
                string.Equals(core, "выше", StringComparison.Ordinal) ||
                string.Equals(core, "send", StringComparison.Ordinal) ||
                string.Equals(core, "stop", StringComparison.Ordinal) ||
                string.Equals(core, "cancel", StringComparison.Ordinal) ||
                string.Equals(core, "enter", StringComparison.Ordinal) ||
                string.Equals(core, "yes", StringComparison.Ordinal) ||
                string.Equals(core, "no", StringComparison.Ordinal) ||
                string.Equals(core, "ok", StringComparison.Ordinal))
            {
                return true;
            }

            return VoicePolicy.IsActionableCommand(core);
        }

        internal static bool ShouldHoldIncompleteClause(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string trimmed = text.Trim();
            if (!VoicePolicy.IsIncompleteRussianClause(trimmed)) return false;
            if (EndsWithImmediateStopOrSendImperative(trimmed)) return false;
            return true;
        }

        internal static string MergeIncompleteClauseFragments(string heldText, string nextFragment)
        {
            string h = (heldText ?? "").Trim();
            string n = (nextFragment ?? "").Trim();
            if (string.IsNullOrEmpty(h)) return n;
            if (string.IsNullOrEmpty(n)) return h;

            string cleanHeld = h.TrimEnd('…', '.').Trim();
            if (string.IsNullOrEmpty(cleanHeld)) return n;

            string overlapTail;
            if (IsDuplicateOrOverlapOfRecentCommand(n, cleanHeld, 0UL, LiveAsrTextDedupWindowMs, out overlapTail))
            {
                if (!string.IsNullOrEmpty(overlapTail))
                {
                    return cleanHeld + " " + overlapTail;
                }
                return n.Length > cleanHeld.Length ? n : cleanHeld;
            }

            // Collapse exact 1-word ASR boundary stutter (e.g. "...сделал ли он" + "он этот дизайн..." -> "...сделал ли он этот дизайн...")
            List<NormalizedTokenSpan> heldSpans = TokenizeNormalizedWithSpans(cleanHeld);
            List<NormalizedTokenSpan> nextSpans = TokenizeNormalizedWithSpans(n);
            if (heldSpans.Count >= 2 && nextSpans.Count >= 2 &&
                string.Equals(heldSpans[heldSpans.Count - 1].Token, nextSpans[0].Token, StringComparison.Ordinal))
            {
                int tailStart = nextSpans[1].StartIndex;
                if (tailStart > 0 && tailStart < n.Length)
                {
                    string trimmedNext = n.Substring(tailStart).TrimStart(' ', ',', ';', ':', '-', '—', '–');
                    if (trimmedNext.Length > 0)
                    {
                        return cleanHeld + " " + trimmedNext;
                    }
                }
            }

            return cleanHeld + " " + n;
        }

        private static bool EndsWithImmediateStopOrSendImperative(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            if (VoicePolicy.IsStopCommand(text)) return true;

            List<NormalizedTokenSpan> spans = TokenizeNormalizedWithSpans(text);
            int count = spans.Count;
            if (count == 0) return false;

            string last = spans[count - 1].Token;
            string prev1 = (count >= 2) ? spans[count - 2].Token : "";
            string prev2 = (count >= 3) ? spans[count - 3].Token : "";
            string prev3 = (count >= 4) ? spans[count - 4].Token : "";

            // Trailing stop imperative (1-2 words, e.g. "... стоп", "... хватит", "... отмена", "... стоп пожалуйста")
            if (IsStopImperativeToken(last))
            {
                return true;
            }
            if (string.Equals(last, "пожалуйста", StringComparison.Ordinal) && IsStopImperativeToken(prev1))
            {
                return true;
            }

            // Trailing send imperative (1-3 words, NEVER mid-sentence like "как только скажу отправляй, тогда отправишь. Напиши промпт и")
            if (IsSendImperativeToken(last) && !string.Equals(prev1, "не", StringComparison.Ordinal))
            {
                return true;
            }
            if (IsSendImperativeToken(prev1) &&
                !string.Equals(prev2, "не", StringComparison.Ordinal) &&
                IsSendTargetModifierToken(last))
            {
                return true;
            }
            if (IsSendImperativeToken(prev2) &&
                !string.Equals(prev3, "не", StringComparison.Ordinal) &&
                (string.Equals(prev1, "этот", StringComparison.Ordinal) ||
                 string.Equals(prev1, "это", StringComparison.Ordinal) ||
                 string.Equals(prev1, "прямо", StringComparison.Ordinal) ||
                 string.Equals(prev1, "свой", StringComparison.Ordinal)) &&
                IsSendTargetModifierToken(last))
            {
                return true;
            }

            return false;
        }

        private static bool IsStopImperativeToken(string tok)
        {
            return string.Equals(tok, "стоп", StringComparison.Ordinal) ||
                   string.Equals(tok, "стой", StringComparison.Ordinal) ||
                   string.Equals(tok, "отмена", StringComparison.Ordinal) ||
                   string.Equals(tok, "отмени", StringComparison.Ordinal) ||
                   string.Equals(tok, "отбой", StringComparison.Ordinal) ||
                   string.Equals(tok, "хватит", StringComparison.Ordinal) ||
                   string.Equals(tok, "stop", StringComparison.Ordinal) ||
                   string.Equals(tok, "cancel", StringComparison.Ordinal) ||
                   string.Equals(tok, "abort", StringComparison.Ordinal);
        }

        private static bool IsSendImperativeToken(string tok)
        {
            return string.Equals(tok, "отправляй", StringComparison.Ordinal) ||
                   string.Equals(tok, "отправь", StringComparison.Ordinal) ||
                   string.Equals(tok, "send", StringComparison.Ordinal);
        }

        private static bool IsSendTargetModifierToken(string tok)
        {
            return string.Equals(tok, "промпт", StringComparison.Ordinal) ||
                   string.Equals(tok, "сообщение", StringComparison.Ordinal) ||
                   string.Equals(tok, "текст", StringComparison.Ordinal) ||
                   string.Equals(tok, "это", StringComparison.Ordinal) ||
                   string.Equals(tok, "сейчас", StringComparison.Ordinal) ||
                   string.Equals(tok, "уже", StringComparison.Ordinal) ||
                   string.Equals(tok, "сразу", StringComparison.Ordinal) ||
                   string.Equals(tok, "пожалуйста", StringComparison.Ordinal) ||
                   string.Equals(tok, "его", StringComparison.Ordinal) ||
                   string.Equals(tok, "ее", StringComparison.Ordinal) ||
                   string.Equals(tok, "now", StringComparison.Ordinal);
        }

        private static List<NormalizedTokenSpan> TokenizeNormalizedWithSpans(string s)
        {
            var result = new List<NormalizedTokenSpan>(16);
            if (string.IsNullOrEmpty(s)) return result;

            int len = s.Length;
            int i = 0;
            var sb = new StringBuilder(32);
            while (i < len)
            {
                while (i < len && !char.IsLetterOrDigit(s[i]))
                {
                    i++;
                }
                if (i >= len) break;

                int start = i;
                sb.Length = 0;
                while (i < len && char.IsLetterOrDigit(s[i]))
                {
                    char ch = char.ToLowerInvariant(s[i]);
                    if (ch == 'ё') ch = 'е';
                    sb.Append(ch);
                    i++;
                }

                if (sb.Length > 0)
                {
                    NormalizedTokenSpan span;
                    span.Token = sb.ToString();
                    span.StartIndex = start;
                    result.Add(span);
                }
            }
            return result;
        }

        private static string JoinNormalizedTokens(List<NormalizedTokenSpan> spans)
        {
            if (spans == null || spans.Count == 0) return "";
            var sb = new StringBuilder(spans.Count * 8);
            for (int i = 0; i < spans.Count; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(spans[i].Token);
            }
            return sb.ToString();
        }

        private static bool IsWordBoundedSubstring(string haystackNorm, string needleNorm)
        {
            if (string.IsNullOrEmpty(haystackNorm) || string.IsNullOrEmpty(needleNorm)) return false;
            if (needleNorm.Length > haystackNorm.Length) return false;
            string paddedHaystack = " " + haystackNorm + " ";
            string paddedNeedle = " " + needleNorm + " ";
            return paddedHaystack.IndexOf(paddedNeedle, StringComparison.Ordinal) >= 0;
        }

        private static bool TryMatchFuzzyLeadingPrefix(
            List<NormalizedTokenSpan> candSpans,
            List<NormalizedTokenSpan> recentSpans,
            out int prefixEndExclusive)
        {
            prefixEndExclusive = 0;
            int m = recentSpans.Count;
            int k = candSpans.Count;
            if (m <= 0 || k <= m) return false;

            int searchLimit = Math.Min(k, m + Math.Max(2, (m + 3) / 4));
            if (m > 220 || searchLimit > 280)
            {
                // Bounded O(m) fallback for unusually long transcripts
                var leadSet = new HashSet<string>(StringComparer.Ordinal);
                for (int j = 0; j < Math.Min(k, m + 4); j++)
                {
                    leadSet.Add(candSpans[j].Token);
                }
                int hits = 0;
                for (int i = 0; i < m; i++)
                {
                    if (leadSet.Contains(recentSpans[i].Token)) hits++;
                }
                if (((double)hits / (double)m) >= LiveAsrTextPrefixTokenMatchThreshold)
                {
                    prefixEndExclusive = m;
                    return true;
                }
                return false;
            }

            int[,] dp = new int[m + 1, searchLimit + 1];
            for (int i = 1; i <= m; i++)
            {
                string rTok = recentSpans[i - 1].Token;
                for (int j = 1; j <= searchLimit; j++)
                {
                    if (string.Equals(rTok, candSpans[j - 1].Token, StringComparison.Ordinal))
                    {
                        dp[i, j] = dp[i - 1, j - 1] + 1;
                    }
                    else
                    {
                        int up = dp[i - 1, j];
                        int left = dp[i, j - 1];
                        dp[i, j] = up >= left ? up : left;
                    }
                }
            }

            int bestLen = dp[m, searchLimit];
            if (bestLen <= 0 || ((double)bestLen / (double)m) < LiveAsrTextPrefixTokenMatchThreshold)
            {
                return false;
            }

            int minJ = searchLimit;
            for (int j = 1; j <= searchLimit; j++)
            {
                if (dp[m, j] == bestLen)
                {
                    minJ = j;
                    break;
                }
            }

            int minI = m;
            for (int i = 1; i <= m; i++)
            {
                if (dp[i, minJ] == bestLen)
                {
                    minI = i;
                    break;
                }
            }

            prefixEndExclusive = Math.Min(k, minJ + (m - minI));
            return prefixEndExclusive > 0 && prefixEndExclusive < k;
        }

        private static double ComputeTokenJaccard(
            List<NormalizedTokenSpan> a,
            List<NormalizedTokenSpan> b)
        {
            if (a == null || b == null || a.Count == 0 || b.Count == 0) return 0.0;
            var setA = new HashSet<string>(StringComparer.Ordinal);
            var setB = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < a.Count; i++) setA.Add(a[i].Token);
            for (int i = 0; i < b.Count; i++) setB.Add(b[i].Token);
            int inter = 0;
            foreach (string w in setA)
            {
                if (setB.Contains(w)) inter++;
            }
            int union = setA.Count + setB.Count - inter;
            if (union <= 0) return 0.0;
            return (double)inter / (double)union;
        }

        // === Deterministic v7/v11 Barge-In / Policy Helpers ===

        internal static bool EvaluateBargeInCommand(
            int wavBytesLen,
            string heard,
            string referenceCmd,
            bool taskAlreadyFinished,
            bool stillSameActiveTask,
            ulong msSinceCompleted,
            out string dropReason)
        {
            return EvaluateBargeInCommand(
                wavBytesLen,
                0,
                heard,
                referenceCmd,
                taskAlreadyFinished,
                stillSameActiveTask,
                msSinceCompleted,
                true,
                out dropReason);
        }

        internal static bool EvaluateBargeInCommand(
            int wavBytesLen,
            int voicedMs,
            string heard,
            string referenceCmd,
            bool taskAlreadyFinished,
            bool stillSameActiveTask,
            ulong msSinceCompleted,
            out string dropReason)
        {
            return EvaluateBargeInCommand(
                wavBytesLen,
                voicedMs,
                heard,
                referenceCmd,
                taskAlreadyFinished,
                stillSameActiveTask,
                msSinceCompleted,
                true,
                out dropReason);
        }

        internal static bool EvaluateBargeInCommand(
            int wavBytesLen,
            int voicedMs,
            string heard,
            string referenceCmd,
            bool taskAlreadyFinished,
            bool stillSameActiveTask,
            ulong msSinceCompleted,
            bool withinTtsEchoWindow,
            out string dropReason)
        {
            dropReason = "";
            if (wavBytesLen < MinCommandBargeInBytes)
            {
                dropReason = "BARGE_IN_SHORT_CMD_DROPPED";
                return false;
            }
            if (string.IsNullOrWhiteSpace(heard))
            {
                dropReason = "BARGE_IN_EMPTY_DROPPED";
                return false;
            }
            if (GeminiClient.IsHallucinatedSpeechRate(wavBytesLen, voicedMs, heard))
            {
                dropReason = "BARGE_IN_HALLUCINATION_DROPPED";
                return false;
            }
            if (VoicePolicy.IsPromptEchoOrTimestampHallucination(heard))
            {
                dropReason = "BARGE_IN_ECHO_PROMPT_DROPPED";
                return false;
            }
            if (VoicePolicy.IsProfanityWithoutAction(heard, stillSameActiveTask))
            {
                dropReason = "BARGE_IN_PROFANITY_DROPPED";
                return false;
            }
            if (taskAlreadyFinished &&
                msSinceCompleted < BargeInDuplicateWindowMs &&
                !string.IsNullOrEmpty(referenceCmd) &&
                ComputeTextSimilarity(heard, referenceCmd) >= BargeInDuplicateThreshold)
            {
                dropReason = "BARGE_IN_STALE_DROPPED";
                return false;
            }
            if (withinTtsEchoWindow &&
                stillSameActiveTask &&
                !string.IsNullOrEmpty(referenceCmd) &&
                ComputeTextSimilarity(heard, referenceCmd) >= BargeInEchoThreshold)
            {
                dropReason = "BARGE_IN_ECHO_DROPPED";
                return false;
            }
            return true;
        }

        internal static bool ShouldWrapBargeInRefinement(string heard, string prevCmd, bool isTaskStillActive)
        {
            return ShouldWrapBargeInRefinement(heard, prevCmd, isTaskStillActive, null);
        }

        internal static bool ShouldWrapBargeInRefinement(string heard, string prevCmd, bool isTaskStillActive, SkydiveEngine engine)
        {
            if (!isTaskStillActive) return false;
            if (string.IsNullOrWhiteSpace(heard) || string.IsNullOrWhiteSpace(prevCmd)) return false;
            string clean = heard.Trim();
            if (clean.Length >= 25) return false;
            if (ComputeTextSimilarity(clean, prevCmd) >= 0.55) return false;
            if (VoicePolicy.IsActionableCommand(clean)) return false;
            if (engine != null)
            {
                string fpBranch;
                if (engine.TryFastPathForTest(clean, true, out fpBranch))
                {
                    return false;
                }
            }
            return true;
        }

        internal static bool IsProfanityVentingOnly(string text)
        {
            return VoicePolicy.IsProfanityWithoutAction(text);
        }

        internal static double ComputeTextSimilarity(string a, string b)
        {
            string na = NormalizeForCompare(a);
            string nb = NormalizeForCompare(b);
            if (string.IsNullOrEmpty(na) || string.IsNullOrEmpty(nb)) return 0.0;
            if (string.Equals(na, nb, StringComparison.Ordinal)) return 1.0;

            string[] wa = na.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string[] wb = nb.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            double wordDice = 0.0;
            if (wa.Length > 0 && wb.Length > 0)
            {
                var setA = new HashSet<string>(wa, StringComparer.Ordinal);
                var setB = new HashSet<string>(wb, StringComparer.Ordinal);
                int common = 0;
                foreach (string w in setA)
                {
                    if (setB.Contains(w)) common++;
                }
                wordDice = (2.0 * common) / (double)(setA.Count + setB.Count);
            }

            double bigramDice = ComputeBigramDice(na, nb);
            return wordDice >= bigramDice ? wordDice : bigramDice;
        }

        private static double ComputeBigramDice(string a, string b)
        {
            if (a.Length < 2 || b.Length < 2) return 0.0;
            var gramsA = new HashSet<string>(StringComparer.Ordinal);
            var gramsB = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < a.Length - 1; i++) gramsA.Add(a.Substring(i, 2));
            for (int i = 0; i < b.Length - 1; i++) gramsB.Add(b.Substring(i, 2));
            if (gramsA.Count == 0 || gramsB.Count == 0) return 0.0;
            int overlap = 0;
            foreach (string g in gramsA)
            {
                if (gramsB.Contains(g)) overlap++;
            }
            return (2.0 * overlap) / (double)(gramsA.Count + gramsB.Count);
        }

        private static string NormalizeForCompare(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            bool prevSpace = true;
            for (int i = 0; i < s.Length; i++)
            {
                char ch = char.ToLowerInvariant(s[i]);
                if (ch == 'ё') ch = 'е';
                if (char.IsLetterOrDigit(ch))
                {
                    sb.Append(ch);
                    prevSpace = false;
                }
                else if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            return sb.ToString().Trim();
        }

        private static string GetFriendlyModelTierName(ModelTier tier)
        {
            if (tier == ModelTier.TurboLite) return "Быстрая";
            if (tier == ModelTier.DeepSmart) return "Глубокая";
            return "Умная";
        }

        private static string FormatHotkeyCombo(uint mods, uint vk)
        {
            var parts = new List<string>(4);
            if ((mods & NativeMethods.MOD_CONTROL) != 0u) parts.Add("Ctrl");
            if ((mods & NativeMethods.MOD_ALT) != 0u) parts.Add("Alt");
            if ((mods & NativeMethods.MOD_SHIFT) != 0u) parts.Add("Shift");
            if ((mods & 0x0008u) != 0u) parts.Add("Win");

            string keyName;
            if (vk == 0x20u) keyName = "Space";
            else if (vk == 0x09u) keyName = "Tab";
            else if (vk == 0xC0u) keyName = "`";
            else if (vk >= 0x30u && vk <= 0x39u) keyName = ((char)vk).ToString();
            else if (vk >= 0x41u && vk <= 0x5Au) keyName = ((char)vk).ToString();
            else if (vk >= 0x70u && vk <= 0x7Bu) keyName = "F" + (vk - 0x6Fu);
            else keyName = "0x" + vk.ToString("X2");

            parts.Add(keyName);
            return string.Join(" + ", parts.ToArray());
        }

        private static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.Length <= max) return s;
            if (max <= 1) return s.Substring(0, max);
            return s.Substring(0, max - 1) + "…";
        }

        private static System.Drawing.Icon BuildTrayIcon(System.Drawing.Color accent)
        {
            using (var bmp = new System.Drawing.Bitmap(32, 32))
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(System.Drawing.Color.Transparent);
                using (var bg = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(21, 23, 27)))
                {
                    g.FillEllipse(bg, 2, 2, 28, 28);
                }
                using (var ring = new System.Drawing.Pen(accent, 2.6f))
                {
                    g.DrawEllipse(ring, 3.5f, 3.5f, 25f, 25f);
                }
                using (var core = new System.Drawing.SolidBrush(accent))
                {
                    g.FillEllipse(core, 11.5f, 11.5f, 9f, 9f);
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (var tempIcon = System.Drawing.Icon.FromHandle(hIcon))
                    {
                        return (System.Drawing.Icon)tempIcon.Clone();
                    }
                }
                finally
                {
                    NativeMethods.DestroyIcon(hIcon);
                }
            }
        }
    }
}
