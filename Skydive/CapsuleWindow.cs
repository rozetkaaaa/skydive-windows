using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DeskDiveTray
{
    internal sealed class DarkScrollTrack : Track
    {
        private static ControlTemplate _thumbTemplate;
        private static ControlTemplate _repeatTemplate;

        public DarkScrollTrack()
        {
            IsDirectionReversed = true;
            DecreaseRepeatButton = new RepeatButton
            {
                Command = ScrollBar.PageUpCommand,
                Focusable = false,
                Template = GetRepeatTemplate()
            };
            IncreaseRepeatButton = new RepeatButton
            {
                Command = ScrollBar.PageDownCommand,
                Focusable = false,
                Template = GetRepeatTemplate()
            };
            Thumb = new Thumb
            {
                Focusable = false,
                Template = GetThumbTemplate()
            };
        }

        private static ControlTemplate GetRepeatTemplate()
        {
            if (_repeatTemplate != null) return _repeatTemplate;

            var bg = new FrameworkElementFactory(typeof(Border));
            bg.SetValue(Border.BackgroundProperty, System.Windows.Media.Brushes.Transparent);

            var ct = new ControlTemplate(typeof(RepeatButton));
            ct.VisualTree = bg;
            ct.Seal();
            _repeatTemplate = ct;
            return ct;
        }

        private static ControlTemplate GetThumbTemplate()
        {
            if (_thumbTemplate != null) return _thumbTemplate;

            var pill = new FrameworkElementFactory(typeof(Border), "ThumbPill");
            pill.SetValue(FrameworkElement.WidthProperty, 5.0);
            pill.SetValue(Border.CornerRadiusProperty, new CornerRadius(2.5));
            pill.SetValue(FrameworkElement.MarginProperty, new Thickness(1, 2, 1, 2));
            pill.SetValue(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.ScrollThumbBg));
            pill.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            var ct = new ControlTemplate(typeof(Thumb));
            ct.VisualTree = pill;

            var hoverTrigger = new Trigger
            {
                Property = UIElement.IsMouseOverProperty,
                Value = true
            };
            hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.ScrollThumbHover), "ThumbPill"));
            ct.Triggers.Add(hoverTrigger);

            var dragTrigger = new Trigger
            {
                Property = Thumb.IsDraggingProperty,
                Value = true
            };
            dragTrigger.Setters.Add(new Setter(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.ScrollThumbHover), "ThumbPill"));
            ct.Triggers.Add(dragTrigger);

            ct.Seal();
            _thumbTemplate = ct;
            return ct;
        }
    }

    internal sealed class MinimalButton : Border
    {
        private System.Windows.Media.Brush _normalBg;
        private System.Windows.Media.Brush _hoverBg;
        private System.Windows.Media.Brush _pressedBg;
        private System.Windows.Media.Brush _normalBorder;
        private System.Windows.Media.Brush _hoverBorder;
        private bool _isPressed;
        private bool _isKeyPressed;
        private double _pressedScale = 0.95;
        public event Action Clicked;

        public double PressedScale
        {
            get { return _pressedScale; }
            set { _pressedScale = value; }
        }

        public MinimalButton(double width, double height, double radius)
        {
            Width = width;
            Height = height;
            InitializeCommon(radius);
        }

        public MinimalButton(double height, double radius, Thickness padding)
        {
            Height = height;
            Padding = padding;
            InitializeCommon(radius);
        }

        public MinimalButton(double radius, Thickness padding)
        {
            Padding = padding;
            InitializeCommon(radius);
        }

        private void InitializeCommon(double radius)
        {
            CornerRadius = new CornerRadius(radius);
            BorderThickness = new Thickness(1);
            Cursor = Cursors.Hand;
            Focusable = true;
            FocusVisualStyle = null;
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;
            RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
            RenderTransform = new ScaleTransform(1.0, 1.0);

            MouseEnter += delegate { ApplyVisual(); };
            MouseLeave += delegate
            {
                if (!_isPressed && !_isKeyPressed) SetScale(1.0);
                ApplyVisual();
            };
            GotKeyboardFocus += delegate { ApplyVisual(); };
            LostKeyboardFocus += delegate
            {
                _isKeyPressed = false;
                if (!_isPressed) SetScale(1.0);
                ApplyVisual();
            };
            KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Space || e.Key == Key.Enter)
                {
                    e.Handled = true;
                    if (!e.IsRepeat)
                    {
                        _isKeyPressed = true;
                        SetScale(_pressedScale);
                        ApplyVisual();
                    }
                }
            };
            KeyUp += delegate(object s, KeyEventArgs e)
            {
                if ((e.Key == Key.Space || e.Key == Key.Enter) && _isKeyPressed)
                {
                    e.Handled = true;
                    _isKeyPressed = false;
                    SetScale(1.0);
                    ApplyVisual();
                    if (Clicked != null) Clicked();
                }
            };
            MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                _isPressed = true;
                CaptureMouse();
                SetScale(_pressedScale);
                ApplyVisual();
            };
            MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                bool shouldFire = _isPressed && IsMouseOver;
                _isPressed = false;
                if (IsMouseCaptured) ReleaseMouseCapture();
                SetScale(1.0);
                ApplyVisual();
                if (shouldFire && Clicked != null) Clicked();
            };
            LostMouseCapture += delegate
            {
                _isPressed = false;
                SetScale(1.0);
                ApplyVisual();
            };
        }

        public void SetAccessibleName(string name)
        {
            AutomationProperties.SetName(this, name ?? "");
        }

        public void PerformClick()
        {
            Action handler = Clicked;
            if (handler != null) handler();
        }

        public void SetPalette(
            System.Windows.Media.Brush normalBg,
            System.Windows.Media.Brush hoverBg,
            System.Windows.Media.Brush normalBorder,
            System.Windows.Media.Brush hoverBorder)
        {
            SetPalette(normalBg, hoverBg, DerivePressedBrush(hoverBg), normalBorder, hoverBorder);
        }

        public void SetPalette(
            System.Windows.Media.Brush normalBg,
            System.Windows.Media.Brush hoverBg,
            System.Windows.Media.Brush pressedBg,
            System.Windows.Media.Brush normalBorder,
            System.Windows.Media.Brush hoverBorder)
        {
            _normalBg = normalBg;
            _hoverBg = hoverBg;
            _pressedBg = pressedBg;
            _normalBorder = normalBorder;
            _hoverBorder = hoverBorder;
            ApplyVisual();
        }

        private static System.Windows.Media.Brush DerivePressedBrush(System.Windows.Media.Brush hoverBg)
        {
            var sb = hoverBg as SolidColorBrush;
            if (sb == null || sb.Color.A < 32)
            {
                return StudioTokens.Brush(StudioTokens.PressedBg);
            }
            System.Windows.Media.Color c = sb.Color;
            int lum = (c.R * 299 + c.G * 587 + c.B * 114) / 1000;
            int delta = lum > 130 ? -18 : 14;
            byte r = ClampByte(c.R + delta);
            byte g = ClampByte(c.G + delta);
            byte b = ClampByte(c.B + delta);
            return StudioTokens.Brush(System.Windows.Media.Color.FromArgb(c.A, r, g, b));
        }

        private static byte ClampByte(int v)
        {
            if (v < 0) return 0;
            if (v > 255) return 255;
            return (byte)v;
        }

        private void ApplyVisual()
        {
            bool pressed = _isPressed || _isKeyPressed;
            if (pressed)
            {
                Background = _pressedBg != null ? _pressedBg : (_hoverBg != null ? _hoverBg : _normalBg);
            }
            else
            {
                Background = IsMouseOver ? _hoverBg : _normalBg;
            }

            if (IsKeyboardFocused)
            {
                BorderBrush = StudioTokens.Brush(StudioTokens.FocusRing);
            }
            else
            {
                BorderBrush = (IsMouseOver || pressed) ? _hoverBorder : _normalBorder;
            }
        }

        private void SetScale(double v)
        {
            var st = RenderTransform as ScaleTransform;
            if (st != null)
            {
                st.ScaleX = v;
                st.ScaleY = v;
            }
        }
    }

    internal sealed class CapsuleWindow : Window
    {
        private enum MicGlyphKind
        {
            Normal,
            Off,
            Stop
        }

        private sealed class AnswerHistoryEntry
        {
            public string AnswerText;
            public string UserTranscript;
            public AnswerCardSeverity Severity;
        }

        private sealed class ConfirmRequest
        {
            private readonly object _sync = new object();
            private ManualResetEventSlim _ev = new ManualResetEventSlim(false);
            private bool _resolved;
            private bool _disposed;
            public volatile bool Approved;
            public ulong DeadlineTickMs;

            public void Resolve(bool approved)
            {
                lock (_sync)
                {
                    if (_resolved) return;
                    _resolved = true;
                    Approved = approved;
                    if (!_disposed && _ev != null)
                    {
                        try { _ev.Set(); } catch { }
                    }
                }
            }

            public bool Wait(int timeoutMs)
            {
                ManualResetEventSlim ev;
                lock (_sync)
                {
                    if (_resolved) return Approved;
                    ev = _ev;
                }
                if (ev != null)
                {
                    try { ev.Wait(timeoutMs); } catch { }
                }
                Resolve(false);
                return Approved;
            }

            public void DisposeSafe()
            {
                lock (_sync)
                {
                    _disposed = true;
                    if (_ev != null)
                    {
                        try { _ev.Dispose(); } catch { }
                        _ev = null;
                    }
                }
            }
        }

        private const int HotkeyId = 0x5A11;
        private const int TypeHotkeyId = 0x5A12;
        private const int WmMouseActivate = 0x0021;
        private const int MaxCommandHistory = 20;
        private const int MaxAnswerHistory = 5;
        private const double DefaultAnswerAutoHideSeconds = 16.0;
        private const double AnswerResumeHideSeconds = 6.0;
        private const double CopyFeedbackSeconds = 1.4;
        private const double SteeringPulseMs = 2200.0;
        private const double LivePartialAutoClearMs = 3500.0;
        private const double AudioBarFixedHeight = 16.0;
        private const ulong AudioUiThrottleMs = 80UL;
        private const double AnchorMarginBottom = 10.0;
        private const double AnchorMarginTop = 8.0;
        private const double AnchorMarginSide = 14.0;
        private const double TopRightCaptionClearanceDip = 156.0;
        private const double DragThresholdDip = 4.0;
        private const uint ModWin = 0x0008u;
        private const uint DefaultTypeHkMods = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT;
        private const uint DefaultTypeHkVk = 0x4Bu; // 'K'

        private static readonly double[] BarBaseScales = new double[] { 0.24, 0.36, 0.30, 0.24 };
        private static readonly double[] BarMaxDeltaScales = new double[] { 0.56, 0.70, 0.64, 0.50 };
        private static readonly double[] BarRestScales = new double[] { 0.28, 0.47, 0.38, 0.28 };
        private static readonly double[] BarQaProfile = new double[] { 0.62, 1.00, 0.82, 0.50 };
        private static readonly IEasingFunction EaseOutCubic = CreateCubicEase(EasingMode.EaseOut);
        private static readonly IEasingFunction EaseInCubic = CreateCubicEase(EasingMode.EaseIn);
        private static readonly System.Windows.Media.FontFamily MissionGlyphFont =
            new System.Windows.Media.FontFamily("Segoe UI Symbol, Segoe UI Variable Text, Segoe UI");

        private static Style _cachedScrollBarStyle;
        private static ControlTemplate _cachedDarkContextMenuTemplate;
        private static Style _cachedDarkMenuItemStyle;

        private readonly bool _qaRenderMode;
        private readonly Border _qaRoot;
        private readonly StackPanel _dualSurfaceStack;
        private readonly Grid _capsuleHost;

        // Always-built Compact Idle Pill (self-explaining mode chip + quick controls, MaxWidth=360)
        private readonly Border _compactOuterRim;
        private readonly Border _compactShell;
        private readonly System.Windows.Shapes.Ellipse _compactStatusDot;
        private readonly System.Windows.Shapes.Ellipse _compactStatusHalo;
        private readonly StackPanel _compactAudioBarsPanel;
        private readonly ScaleTransform[] _compactAudioBarScales;
        private readonly System.Windows.Shapes.Rectangle[] _compactAudioBarRects;
        private readonly MinimalButton _compactModeBtn;
        private readonly TextBlock _compactStatusText;
        private readonly System.Windows.Shapes.Path _compactModeChevron;
        private readonly Border _compactCalmHintBadge;
        private readonly TextBlock _compactCalmHintText;
        private readonly MinimalButton _compactTypeBtn;
        private readonly MinimalButton _compactMicBtn;
        private readonly System.Windows.Shapes.Path _compactMicGlyphPath;
        private readonly System.Windows.Shapes.Rectangle _compactStopGlyphRect;
        private readonly MinimalButton _compactHelpBtn;
        private readonly MinimalButton _compactSettingsBtn;

        // Lazily-built Expanded 560px Obsidian Glass Command Bar (zero software blur)
        private bool _expandedBuilt;
        private Border _capsuleOuterRim;
        private Border _capsuleShell;
        private System.Windows.Shapes.Ellipse _statusDot;
        private System.Windows.Shapes.Ellipse _statusHalo;
        private StackPanel _audioBarsPanel;
        private ScaleTransform[] _audioBarScales;
        private System.Windows.Shapes.Rectangle[] _audioBarRects;
        private TextBox _input;
        private TextBlock _placeholder;
        private MinimalButton _sendBtn;
        private System.Windows.Shapes.Path _sendIcon;
        private MinimalButton _micBtn;
        private Border _micHaloRing;
        private System.Windows.Shapes.Path _micGlyphPath;
        private System.Windows.Shapes.Rectangle _stopGlyphRect;
        private MinimalButton _helpBtn;
        private MinimalButton _settingsBtn;
        private MinimalButton _hideBtn;
        private Grid _footerStatusHost;
        private TextBlock _footerStatus;
        private Border _expandedCalmHintBadge;
        private TextBlock _expandedCalmHintText;
        private StackPanel _footerBadgesPanel;
        private TextBlock _hotkeyBadge;
        private TextBlock _typeHotkeyBadge;

        // Lazily-built Obsidian Glass 1-Click Mode Switcher Popover (WS_EX_NOACTIVATE)
        private bool _modePopoverBuilt;
        private bool _modePopoverVisible;
        private Border _modePopoverOuterRim;
        private Border _modePopoverCard;
        private TextBlock _modePopoverMicText;
        private MinimalButton _modeRowWake;
        private Border _modeRadioRingWake;
        private System.Windows.Shapes.Ellipse _modeRadioDotWake;
        private TextBlock _modeDescWake;
        private MinimalButton _modeRowPtt;
        private Border _modeRadioRingPtt;
        private System.Windows.Shapes.Ellipse _modeRadioDotPtt;
        private TextBlock _modeTitlePtt;
        private MinimalButton _modeRowHandsFree;
        private Border _modeRadioRingHandsFree;
        private System.Windows.Shapes.Ellipse _modeRadioDotHandsFree;
        private MinimalButton _modePopoverResetPosBtn;

        // Lazily-built Obsidian Glass "?" Quick-Guide / Onboarding Card (MaxWidth=440, WS_EX_NOACTIVATE)
        private bool _quickGuideBuilt;
        private bool _quickGuideVisible;
        private bool _quickGuideIsFirstRun;
        private Border _quickGuideOuterRim;
        private Border _quickGuideCard;
        private TextBlock _quickGuideVoiceText;
        private TextBlock _quickGuideTextStepText;
        private MinimalButton _quickGuideResetPosBtn;

        // Lazily-built Semantic Floating Answer Card (single TextBox scroll, adaptive 460..600, 5-item history)
        private bool _answerBuilt;
        private Border _answerOuterRim;
        private Border _answerCard;
        private TranslateTransform _answerSlideTransform;
        private Border _answerAccentPill;
        private Border _transcriptHeaderContainer;
        private Grid _transcriptHeaderRow;
        private ScrollViewer _transcriptScrollViewer;
        private TextBlock _transcriptHeaderText;
        private MinimalButton _editTranscriptBtn;
        private TextBlock _answerFallbackHeaderText;
        private TextBox _answerTextBox;
        private StackPanel _historyNavPanel;
        private MinimalButton _prevAnswerBtn;
        private System.Windows.Shapes.Path _prevAnswerIcon;
        private TextBlock _historyCounterText;
        private MinimalButton _nextAnswerBtn;
        private System.Windows.Shapes.Path _nextAnswerIcon;
        private MinimalButton _retryAnswerBtn;
        private System.Windows.Shapes.Path _retryIconPath;
        private MinimalButton _pinAnswerBtn;
        private System.Windows.Shapes.Path _pinIconPath;
        private MinimalButton _copyAnswerBtn;
        private System.Windows.Shapes.Path _copyIconPath;
        private System.Windows.Shapes.Path _copiedCheckPath;
        private MinimalButton _closeAnswerBtn;

        // Lazily-built Inline 1-Click High-Risk Confirmation Card (20s countdown, ManualResetEventSlim)
        private bool _confirmBuilt;
        private Border _confirmOuterRim;
        private Border _confirmCard;
        private TextBlock _confirmTitleText;
        private TextBlock _confirmDetailText;
        private TextBlock _confirmCountdownText;
        private MinimalButton _confirmAllowBtn;
        private MinimalButton _confirmCancelBtn;
        private bool _confirmVisible;
        private ConfirmRequest _activeConfirmRequest;
        private readonly object _confirmCallGate = new object();

        // Lazily-built Calm Sky Update Pill (zero clutter when hidden)
        private bool _updatePillBuilt;
        private bool _updatePillVisible;
        private Border _updatePillOuterRim;
        private MinimalButton _updatePillBtn;
        private TextBlock _updatePillText;
        private Action _onUpdateInstallClicked;

        // Lazily-built Studio Forge v16 Zero-Truncation Context & Activity Card (auto-collapsed when empty)
        private bool _missionProgressBuilt;
        private bool _missionProgressVisible;
        private bool _missionProgressAwaitingUser;
        private string _missionProgressDisplayText = "";
        private Border _missionProgressOuterRim;
        private Border _missionProgressBadge;
        private Border _missionAccentPill;
        private TextBlock _missionProgressGlyph;
        private TextBlock _missionProgressText;
        private MinimalButton _dismissMissionBtn;
        private ScrollViewer _richDetailsScrollViewer;
        private StackPanel _richDetailsPanel;
        private Border _richTranscriptBox;
        private TextBlock _richTranscriptText;
        private StackPanel _richStepsPanel;
        private Border _richSteeringBox;
        private TextBlock _richSteeringText;

        private bool _missionBadgeActive;
        private bool _missionBadgeAwaitingUser;
        private string _missionBadgeFullText = "";
        private bool _richActivityActive;
        private bool _richAwaitingUser;
        private bool _preferBadgeHeader;
        private string _richUserTranscript = "";
        private string _richCurrentAction = "";
        private readonly List<string> _richStepLines = new List<string>();
        private string _richLatestSteering = "";

        private readonly DispatcherTimer _answerHideTimer;
        private readonly DispatcherTimer _copyFeedbackTimer;
        private readonly DispatcherTimer _elapsedTimer;
        private readonly DispatcherTimer _altBypassTimer;
        private readonly DispatcherTimer _confirmCountdownTimer;
        private readonly DispatcherTimer _popoverDismissTimer;
        private readonly DispatcherTimer _calmHintTimer;
        private readonly DispatcherTimer _steeringPulseTimer;
        private readonly DispatcherTimer _livePartialTimer;
        private ulong _popoverOpenedTickMs;
        private bool _popoverWaitMouseRelease;

        private readonly List<string> _commandHistory = new List<string>(MaxCommandHistory);
        private int _historyIndex = -1;
        private string _historyDraft = "";
        private bool _suppressDraftReset;

        private readonly List<AnswerHistoryEntry> _answerHistory = new List<AnswerHistoryEntry>(MaxAnswerHistory);
        private int _answerHistoryIndex = -1;
        private bool _hasUnreadNewerAnswer;

        // Settings & Anchoring State
        private bool _compactMode = true;
        private bool _isExpanded;
        private string _anchorPreset = "BottomCenter";
        private double _customLeft = double.NaN;
        private double _customTop = double.NaN;
        private double _customAnchorCenterX = double.NaN;
        private double _customAnchorEdgeY = double.NaN;
        private bool _customBottomAnchored = true;
        private bool _customAnchorInitialized;
        private bool _clickThroughIdle;
        private bool _excludeFromCapture = true;
        private double _answerAutoHideSeconds = DefaultAnswerAutoHideSeconds;
        private uint _hotkeyMods = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT;
        private uint _hotkeyVk = NativeMethods.VK_SPACE;
        private string _hotkeyLabel = "Ctrl + Alt + Space";
        private uint _typeHotkeyMods = DefaultTypeHkMods;
        private uint _typeHotkeyVk = DefaultTypeHkVk;
        private string _typeHotkeyLabel = "Ctrl + Alt + K";
        private string _listeningMode = UserSettings.ModeWakeWord;
        private int _dialogTimeoutSeconds = 30;
        private bool _wakeDialogOpen;
        private int _wakeDialogRemainingSec;
        private bool _calmHintActive;
        private string _calmHintText = "";
        private bool _steeringPulseActive;
        private string _steeringPulseText = "";
        private bool _livePartialActive;
        private string _livePartialText = "";
        private bool _recognizingPulseActive;
        private string _activeMicDeviceName = "";

        private bool _positionedOnce;
        private bool _isDragging;
        private bool _isRepositioning;
        private bool _hotkeyRegistered;
        private bool _typeHotkeyRegistered;
        private bool _tempActivatedForText;
        private bool _altBypassActive;
        private bool _hookAdded;
        private bool _displayEventsHooked;
        private volatile bool _isClosed;
        private HwndSource _hwndSource;
        private long _hwndRaw;

        private Storyboard _pulseStory;
        private bool _pulseRunning;
        private bool _pulseIncludesExpanded;
        private CapsuleState _currentState = CapsuleState.Standby;
        private bool _stateInitialized;
        private string _baseStatusDetail = "";
        private ulong _workStartTickMs;

        // Zero-idle-burn Audio Visualizer state
        private readonly object _audioLevelLock = new object();
        private double _pendingAudioLevel;
        private int _audioLevelDispatchPending;
        private double _smoothedAudioLevel;
        private double _qaLastAudioLevel = -1.0;
        private int _audioPhase;
        private long _lastAudioUiTickMs;
        private volatile bool _barsAtRest = true;

        // Answer Card state
        private string _currentAnswerText = "";
        private string _currentUserTranscript = "";
        private AnswerCardSeverity _currentAnswerSeverity = AnswerCardSeverity.Normal;
        private bool _answerVisible;
        private bool _answerHovered;
        private bool _answerHiding;
        private bool _answerPinned;
        private int _answerAnimGen;

        public event Action<string> CommandSubmitted;
        public event Action MicToggled;
        public event Action GlobalHotkeyPressed;
        public event Action TypeHotkeyPressed;
        public event Action HideRequested;
        public event Action<string> RetryRequested;
        public event Action<string> EditTranscriptRequested;
        public event Action<double, double> PositionChanged;
        public event Action SettingsMenuRequested;
        public event Action SettingsHubRequested;
        public event Action<string> ListeningModeSelected;
        public event Action ResetPositionRequested;
        public event Action OnboardingDismissed;
        public event Action OnMissionDismissRequested;

        public bool AllowRealClose { get; set; }

        public string HotkeyLabel
        {
            get { return _hotkeyLabel; }
        }

        public string TypeHotkeyLabel
        {
            get { return _typeHotkeyLabel; }
        }

        public IntPtr WindowHandle
        {
            get
            {
                IntPtr h = new IntPtr(Interlocked.Read(ref _hwndRaw));
                if (h != IntPtr.Zero) return h;
                if (_qaRenderMode || _isClosed) return IntPtr.Zero;
                if (Dispatcher != null && !Dispatcher.CheckAccess()) return IntPtr.Zero;
                try
                {
                    var helper = new WindowInteropHelper(this);
                    h = helper.Handle;
                    if (h != IntPtr.Zero)
                    {
                        Interlocked.Exchange(ref _hwndRaw, h.ToInt64());
                    }
                }
                catch { }
                return h;
            }
        }

        public FrameworkElement CapsuleVisualForQa
        {
            get { return _qaRoot; }
        }

        private IntPtr CurrentHwnd
        {
            get { return new IntPtr(Interlocked.Read(ref _hwndRaw)); }
        }

        public CapsuleWindow()
            : this(false)
        {
        }

        public CapsuleWindow(bool qaRenderMode)
        {
            _qaRenderMode = qaRenderMode;
            _compactMode = !qaRenderMode;
            _isExpanded = qaRenderMode;

            Title = "Skydive";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = System.Windows.Media.Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;

            // Background = null so outer margin NEVER intercepts mouse clicks!
            _qaRoot = new Border
            {
                Padding = qaRenderMode ? new Thickness(20, 12, 20, 16) : new Thickness(6, 6, 6, 6),
                Background = null,
                UseLayoutRounding = true,
                SnapsToDevicePixels = true
            };

            // =========================================================================
            // 1. COMPACT IDLE PILL (MaxWidth=360 DIP) — SELF-EXPLAINING & FAST STARTUP!
            // =========================================================================
            _compactOuterRim = new Border
            {
                CornerRadius = new CornerRadius(21),
                BorderBrush = StudioTokens.Brush(StudioTokens.AmbientRimOuter),
                BorderThickness = new Thickness(2),
                Background = null,
                HorizontalAlignment = HorizontalAlignment.Center,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };

            _compactShell = new Border
            {
                Height = 38,
                MinWidth = 220,
                MaxWidth = 360,
                CornerRadius = new CornerRadius(19),
                Background = StudioTokens.Brush(StudioTokens.AppCanvasBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderControl),
                BorderThickness = new Thickness(1),
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };
            _compactShell.MouseRightButtonUp += OnSurfaceRightClickSettings;

            var compactStack = new Grid();
            var compactTopSpecular = new Border
            {
                Height = 1,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(18, 0, 18, 0),
                Background = StudioTokens.TopSpecularBrush,
                IsHitTestVisible = false
            };

            var compactRow = new Grid
            {
                Margin = new Thickness(10, 0, 6, 0),
                Background = System.Windows.Media.Brushes.Transparent
            };
            compactRow.MouseLeftButtonDown += OnDragHandleMouseLeftButtonDown;
            compactRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            compactRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            compactRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            compactRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            compactRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            compactRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            compactRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            compactRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var compactStatusDrag = new Grid
            {
                Width = 22,
                Height = 36,
                Cursor = Cursors.SizeAll,
                Background = System.Windows.Media.Brushes.Transparent,
                ToolTip = "Перетащить панель (правая кнопка\u00A0— меню)"
            };
            compactStatusDrag.MouseLeftButtonDown += OnDragHandleMouseLeftButtonDown;

            _compactStatusHalo = new System.Windows.Shapes.Ellipse
            {
                Width = 16,
                Height = 16,
                Fill = StudioTokens.Brush(StudioTokens.SkyHalo),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.0,
                IsHitTestVisible = false
            };
            _compactStatusDot = new System.Windows.Shapes.Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = StudioTokens.Brush(StudioTokens.AppInkMuted),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            _compactAudioBarsPanel = BuildAudioBarsPanel(out _compactAudioBarScales, out _compactAudioBarRects);

            compactStatusDrag.Children.Add(_compactStatusHalo);
            compactStatusDrag.Children.Add(_compactStatusDot);
            compactStatusDrag.Children.Add(_compactAudioBarsPanel);
            Grid.SetColumn(compactStatusDrag, 0);
            compactRow.Children.Add(compactStatusDrag);

            _compactModeBtn = new MinimalButton(26, 13, new Thickness(8, 0, 7, 0))
            {
                Margin = new Thickness(2, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
                ToolTip = "Сменить режим голоса"
            };
            _compactModeBtn.SetAccessibleName("Режим голоса");
            _compactModeBtn.SetPalette(
                System.Windows.Media.Brushes.Transparent,
                StudioTokens.Brush(StudioTokens.AppSurfaceHover),
                System.Windows.Media.Brushes.Transparent,
                StudioTokens.Brush(StudioTokens.AppBorderHairline));

            var modeChipContent = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            _compactStatusText = new TextBlock
            {
                Text = "Скажите «Скайдайв»",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                MaxWidth = 178
            };
            _compactModeChevron = CreateVectorIcon(
                StudioTokens.ChevronDownSmallGeometry,
                10, 10,
                StudioTokens.Brush(StudioTokens.AppInkMuted),
                1.4);
            _compactModeChevron.Margin = new Thickness(4, 1, 0, 0);
            modeChipContent.Children.Add(_compactStatusText);
            modeChipContent.Children.Add(_compactModeChevron);
            _compactModeBtn.Child = modeChipContent;
            _compactModeBtn.Clicked += delegate
            {
                RememberExternalWindowSafe();
                ToggleModePopover();
            };
            Grid.SetColumn(_compactModeBtn, 1);
            compactRow.Children.Add(_compactModeBtn);

            _compactCalmHintBadge = new Border
            {
                Height = 26,
                CornerRadius = new CornerRadius(13),
                Background = StudioTokens.Brush(StudioTokens.CalmHintSurface),
                BorderBrush = StudioTokens.Brush(StudioTokens.CalmHintBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(9, 0, 9, 0),
                Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };
            _compactCalmHintText = new TextBlock
            {
                Text = "",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.CalmHintInk),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                MaxWidth = 250
            };
            _compactCalmHintBadge.Child = _compactCalmHintText;
            Grid.SetColumn(_compactCalmHintBadge, 2);
            compactRow.Children.Add(_compactCalmHintBadge);

            var compactDivider = new Border
            {
                Width = 1,
                Height = 14,
                Margin = new Thickness(0, 0, 5, 0),
                Background = StudioTokens.Brush(StudioTokens.AppBorderHairline),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            Grid.SetColumn(compactDivider, 3);
            compactRow.Children.Add(compactDivider);

            _compactTypeBtn = new MinimalButton(26, 26, 13)
            {
                Margin = new Thickness(0, 0, 3, 0),
                ToolTip = "Написать команду текстом (" + _typeHotkeyLabel + ")"
            };
            _compactTypeBtn.SetAccessibleName("Ввести команду текстом");
            _compactTypeBtn.SetPalette(
                System.Windows.Media.Brushes.Transparent,
                StudioTokens.Brush(StudioTokens.AppSurfaceHover),
                System.Windows.Media.Brushes.Transparent,
                StudioTokens.Brush(StudioTokens.AppBorderHairline));
            _compactTypeBtn.Child = CreateVectorIcon(
                StudioTokens.KeyboardIconGeometry,
                16, 16,
                StudioTokens.Brush(StudioTokens.AppInkSecondary),
                1.35);
            _compactTypeBtn.Clicked += delegate
            {
                RememberExternalWindowSafe();
                if (_modePopoverVisible) HideModePopover();
                SetCompactExpanded(true, true);
            };
            Grid.SetColumn(_compactTypeBtn, 4);
            compactRow.Children.Add(_compactTypeBtn);

            _compactMicBtn = new MinimalButton(28, 28, 14)
            {
                Margin = new Thickness(0, 0, 3, 0),
                ToolTip = "Голосовой ввод (" + _hotkeyLabel + ")"
            };
            _compactMicBtn.SetAccessibleName("Микрофон");
            var compactMicHost = new Grid
            {
                Width = 14,
                Height = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _compactMicGlyphPath = CreateVectorIcon(
                StudioTokens.CompactMicIconGeometry,
                14, 14,
                StudioTokens.Brush(StudioTokens.AppInkPrimary),
                1.45);
            _compactStopGlyphRect = new System.Windows.Shapes.Rectangle
            {
                Width = 8,
                Height = 8,
                RadiusX = 2.0,
                RadiusY = 2.0,
                Fill = StudioTokens.Brush(StudioTokens.SkyBright),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            compactMicHost.Children.Add(_compactMicGlyphPath);
            compactMicHost.Children.Add(_compactStopGlyphRect);
            _compactMicBtn.Child = compactMicHost;
            _compactMicBtn.Clicked += OnMicButtonClicked;
            Grid.SetColumn(_compactMicBtn, 5);
            compactRow.Children.Add(_compactMicBtn);

            _compactHelpBtn = new MinimalButton(26, 26, 13)
            {
                Margin = new Thickness(0, 0, 2, 0),
                ToolTip = "Как пользоваться"
            };
            _compactHelpBtn.SetAccessibleName("Как пользоваться");
            _compactHelpBtn.SetPalette(
                System.Windows.Media.Brushes.Transparent,
                StudioTokens.Brush(StudioTokens.AppSurfaceHover),
                System.Windows.Media.Brushes.Transparent,
                StudioTokens.Brush(StudioTokens.AppBorderHairline));
            _compactHelpBtn.Child = CreateVectorIcon(
                StudioTokens.HelpIconGeometry,
                14, 14,
                StudioTokens.Brush(StudioTokens.AppInkSecondary),
                1.5);
            _compactHelpBtn.Clicked += delegate
            {
                RememberExternalWindowSafe();
                ToggleQuickGuide();
            };
            Grid.SetColumn(_compactHelpBtn, 6);
            compactRow.Children.Add(_compactHelpBtn);

            _compactSettingsBtn = new MinimalButton(26, 26, 13)
            {
                ToolTip = "Настройки и аккаунты (правая кнопка\u00A0— меню)"
            };
            _compactSettingsBtn.SetAccessibleName("Настройки");
            _compactSettingsBtn.SetPalette(
                System.Windows.Media.Brushes.Transparent,
                StudioTokens.Brush(StudioTokens.AppSurfaceHover),
                System.Windows.Media.Brushes.Transparent,
                StudioTokens.Brush(StudioTokens.AppBorderHairline));
            _compactSettingsBtn.Child = CreateVectorIcon(
                StudioTokens.SettingsIconGeometry,
                14, 14,
                StudioTokens.Brush(StudioTokens.AppInkSecondary),
                1.35);
            _compactSettingsBtn.Clicked += OnSettingsButtonClicked;
            Grid.SetColumn(_compactSettingsBtn, 7);
            compactRow.Children.Add(_compactSettingsBtn);

            compactStack.Children.Add(compactRow);
            compactStack.Children.Add(compactTopSpecular);
            _compactShell.Child = compactStack;
            _compactOuterRim.Child = _compactShell;

            _capsuleHost = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = null
            };
            _capsuleHost.Children.Add(_compactOuterRim);

            // Background = null so gaps between pill and floating cards are 100% click-through!
            _dualSurfaceStack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Background = null,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            _qaRoot.Child = _dualSurfaceStack;

            if (_qaRenderMode)
            {
                EnsureExpandedSurfaceBuilt();
                EnsureAnswerSurfaceBuilt();
            }

            UpdateDualSurfaceOrder();
            ApplyCompactVisual();

            if (!_qaRenderMode)
            {
                Content = _qaRoot;

                _answerHideTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
                _answerHideTimer.Interval = TimeSpan.FromSeconds(_answerAutoHideSeconds);
                _answerHideTimer.Tick += OnAnswerHideTimerTick;

                _copyFeedbackTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
                _copyFeedbackTimer.Interval = TimeSpan.FromSeconds(CopyFeedbackSeconds);
                _copyFeedbackTimer.Tick += OnCopyFeedbackTimerTick;

                _elapsedTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
                _elapsedTimer.Interval = TimeSpan.FromSeconds(1.0);
                _elapsedTimer.Tick += OnElapsedTimerTick;

                _altBypassTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
                _altBypassTimer.Interval = TimeSpan.FromMilliseconds(120);
                _altBypassTimer.Tick += OnAltBypassTimerTick;

                _confirmCountdownTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
                _confirmCountdownTimer.Interval = TimeSpan.FromMilliseconds(250);
                _confirmCountdownTimer.Tick += OnConfirmCountdownTimerTick;

                _popoverDismissTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
                _popoverDismissTimer.Interval = TimeSpan.FromMilliseconds(80);
                _popoverDismissTimer.Tick += OnPopoverDismissTimerTick;

                _calmHintTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
                _calmHintTimer.Interval = TimeSpan.FromMilliseconds(2500);
                _calmHintTimer.Tick += OnCalmHintTimerTick;

                _steeringPulseTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
                _steeringPulseTimer.Interval = TimeSpan.FromMilliseconds(SteeringPulseMs);
                _steeringPulseTimer.Tick += OnSteeringPulseTimerTick;

                _livePartialTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
                _livePartialTimer.Interval = TimeSpan.FromMilliseconds(LivePartialAutoClearMs);
                _livePartialTimer.Tick += OnLivePartialTimerTick;

                SourceInitialized += OnSourceInitialized;
                SizeChanged += OnWindowSizeChanged;
                PreviewKeyDown += OnWindowPreviewKeyDown;
                Deactivated += OnWindowDeactivated;
                MouseEnter += delegate { RememberExternalWindowSafe(); };
                PreviewMouseDown += delegate { RememberExternalWindowSafe(); };
                IsVisibleChanged += OnIsVisibleChanged;

                try
                {
                    SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
                    _displayEventsHooked = true;
                }
                catch { }

                Closing += delegate(object s, CancelEventArgs e)
                {
                    if (!AllowRealClose)
                    {
                        e.Cancel = true;
                        Hide();
                    }
                    else
                    {
                        CleanupOnRealClose();
                    }
                };
                Closed += delegate
                {
                    CleanupOnRealClose();
                    Interlocked.Exchange(ref _hwndRaw, 0L);
                };
            }

            ApplyState(CapsuleState.Standby, null);
        }

        // =========================================================================
        // LAZY SURFACE BUILDERS (0 startup cost when CompactMode == true)
        // =========================================================================
        private void EnsureExpandedSurfaceBuilt()
        {
            if (_expandedBuilt) return;

            _capsuleOuterRim = new Border
            {
                CornerRadius = new CornerRadius(28),
                BorderBrush = StudioTokens.Brush(StudioTokens.AmbientRimOuter),
                BorderThickness = new Thickness(2),
                Background = null,
                HorizontalAlignment = HorizontalAlignment.Center,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };

            _capsuleShell = new Border
            {
                MinWidth = 460.0,
                Width = 560.0,
                MaxWidth = 600.0,
                CornerRadius = new CornerRadius(26),
                Background = StudioTokens.Brush(StudioTokens.AppCanvasBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderControl),
                BorderThickness = new Thickness(1),
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };

            var shellStack = new Grid();

            var topSpecular = new Border
            {
                Height = 1,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(26, 0, 26, 0),
                Background = StudioTokens.TopSpecularBrush,
                IsHitTestVisible = false
            };

            var innerRows = new StackPanel { Orientation = Orientation.Vertical };

            var mainRow = new Grid
            {
                Height = 54,
                Margin = new Thickness(10, 0, 8, 0),
                Background = System.Windows.Media.Brushes.Transparent
            };
            mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var statusHost = new Grid
            {
                Width = 34,
                Height = 38,
                Cursor = Cursors.SizeAll,
                Background = System.Windows.Media.Brushes.Transparent,
                ToolTip = "Перетащить панель (правая кнопка\u00A0— меню)"
            };
            statusHost.MouseLeftButtonDown += OnDragHandleMouseLeftButtonDown;
            statusHost.MouseRightButtonUp += OnSurfaceRightClickSettings;

            var statusSlotCenter = new Grid
            {
                Margin = new Thickness(0, 0, 4, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                IsHitTestVisible = false
            };

            _statusHalo = new System.Windows.Shapes.Ellipse
            {
                Width = 18,
                Height = 18,
                Fill = StudioTokens.Brush(StudioTokens.SkyHalo),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.0
            };
            _statusDot = new System.Windows.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = StudioTokens.Brush(StudioTokens.AppInkMuted),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            _audioBarsPanel = BuildAudioBarsPanel(out _audioBarScales, out _audioBarRects);

            statusSlotCenter.Children.Add(_statusHalo);
            statusSlotCenter.Children.Add(_statusDot);
            statusSlotCenter.Children.Add(_audioBarsPanel);
            statusHost.Children.Add(statusSlotCenter);

            var vSep = new Border
            {
                Width = 1,
                Height = 16,
                Background = StudioTokens.Brush(StudioTokens.AppBorderHairline),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            statusHost.Children.Add(vSep);
            Grid.SetColumn(statusHost, 0);
            mainRow.Children.Add(statusHost);

            var inputHost = new Grid
            {
                Margin = new Thickness(10, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };

            _placeholder = new TextBlock
            {
                Text = "Введите команду или нажмите микрофон…",
                FontFamily = StudioTokens.UiFont,
                FontSize = 14.0,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkMuted),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            _input = new TextBox
            {
                FontFamily = StudioTokens.UiFont,
                FontSize = 14.0,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                CaretBrush = StudioTokens.Brush(StudioTokens.EmeraldBright),
                SelectionBrush = StudioTokens.Brush(StudioTokens.SelectionEmerald),
                SelectionOpacity = 0.6,
                IsInactiveSelectionHighlightEnabled = true,
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0, 2, 0, 2),
                VerticalContentAlignment = VerticalAlignment.Center,
                AcceptsReturn = false
            };
            AutomationProperties.SetName(_input, "Поле ввода команды");
            _input.ContextMenu = BuildDarkTextContextMenu(_input, false);
            _input.TextChanged += delegate
            {
                if (!_suppressDraftReset)
                {
                    _historyIndex = -1;
                    _historyDraft = "";
                }
                bool hasText = !string.IsNullOrEmpty(_input.Text);
                _placeholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
                UpdateSendButtonVisual(hasText);
            };
            _input.PreviewKeyDown += OnInputPreviewKeyDown;

            inputHost.Children.Add(_placeholder);
            inputHost.Children.Add(_input);

            Grid.SetColumn(inputHost, 1);
            mainRow.Children.Add(inputHost);

            _sendBtn = new MinimalButton(32, 32, 16)
            {
                Margin = new Thickness(0, 0, 5, 0),
                ToolTip = "Отправить команду (Enter)",
                Visibility = Visibility.Collapsed
            };
            _sendBtn.SetAccessibleName("Отправить команду");
            _sendIcon = CreateVectorIcon(
                StudioTokens.SendIconGeometry,
                16, 16,
                StudioTokens.Brush(StudioTokens.AppInkPrimary),
                1.7);
            _sendBtn.Child = _sendIcon;
            _sendBtn.Clicked += delegate { SubmitText(); };
            UpdateSendButtonVisual(false);
            Grid.SetColumn(_sendBtn, 2);
            mainRow.Children.Add(_sendBtn);

            var micContainer = new Grid
            {
                Width = 42,
                Height = 42,
                Margin = new Thickness(0, 0, 3, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _micHaloRing = new Border
            {
                Width = 42,
                Height = 42,
                CornerRadius = new CornerRadius(21),
                BorderThickness = new Thickness(1.5),
                BorderBrush = StudioTokens.Brush(StudioTokens.SkyHalo),
                Background = System.Windows.Media.Brushes.Transparent,
                IsHitTestVisible = false,
                Opacity = 0.0
            };
            _micBtn = new MinimalButton(38, 38, 19)
            {
                ToolTip = "Голосовой ввод (" + _hotkeyLabel + ")"
            };
            _micBtn.SetAccessibleName("Микрофон");
            var micIconHost = new Grid
            {
                Width = 18,
                Height = 18,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _micGlyphPath = CreateVectorIcon(
                StudioTokens.MicIconGeometry,
                18, 18,
                StudioTokens.Brush(StudioTokens.AppInkPrimary),
                1.65);
            _stopGlyphRect = new System.Windows.Shapes.Rectangle
            {
                Width = 10,
                Height = 10,
                RadiusX = 2.5,
                RadiusY = 2.5,
                Fill = StudioTokens.Brush(StudioTokens.SkyBright),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            micIconHost.Children.Add(_micGlyphPath);
            micIconHost.Children.Add(_stopGlyphRect);
            _micBtn.Child = micIconHost;
            _micBtn.Clicked += OnMicButtonClicked;
            micContainer.Children.Add(_micHaloRing);
            micContainer.Children.Add(_micBtn);
            Grid.SetColumn(micContainer, 3);
            mainRow.Children.Add(micContainer);

            _helpBtn = new MinimalButton(28, 28, 14)
            {
                Margin = new Thickness(1, 0, 2, 0),
                ToolTip = "Как пользоваться"
            };
            _helpBtn.SetAccessibleName("Как пользоваться");
            _helpBtn.SetPalette(
                System.Windows.Media.Brushes.Transparent,
                StudioTokens.Brush(StudioTokens.AppSurfaceHover),
                System.Windows.Media.Brushes.Transparent,
                StudioTokens.Brush(StudioTokens.AppBorderHairline));
            _helpBtn.Child = CreateVectorIcon(
                StudioTokens.HelpIconGeometry,
                14, 14,
                StudioTokens.Brush(StudioTokens.AppInkSecondary),
                1.5);
            _helpBtn.Clicked += delegate
            {
                RememberExternalWindowSafe();
                ToggleQuickGuide();
            };
            Grid.SetColumn(_helpBtn, 4);
            mainRow.Children.Add(_helpBtn);

            _settingsBtn = new MinimalButton(28, 28, 14)
            {
                Margin = new Thickness(1, 0, 2, 0),
                ToolTip = "Настройки и аккаунты (правая кнопка\u00A0— меню)"
            };
            _settingsBtn.SetAccessibleName("Настройки");
            _settingsBtn.SetPalette(
                System.Windows.Media.Brushes.Transparent,
                StudioTokens.Brush(StudioTokens.AppSurfaceHover),
                System.Windows.Media.Brushes.Transparent,
                StudioTokens.Brush(StudioTokens.AppBorderHairline));
            _settingsBtn.Child = CreateVectorIcon(
                StudioTokens.SettingsIconGeometry,
                14, 14,
                StudioTokens.Brush(StudioTokens.AppInkSecondary),
                1.35);
            _settingsBtn.Clicked += OnSettingsButtonClicked;
            Grid.SetColumn(_settingsBtn, 5);
            mainRow.Children.Add(_settingsBtn);

            _hideBtn = new MinimalButton(28, 28, 14)
            {
                Margin = new Thickness(1, 0, 1, 0),
                ToolTip = _compactMode ? "Свернуть в компактный режим (Esc)" : "Свернуть в трей (Esc)"
            };
            _hideBtn.SetAccessibleName("Свернуть панель");
            _hideBtn.SetPalette(
                System.Windows.Media.Brushes.Transparent,
                StudioTokens.Brush(StudioTokens.AppSurfaceHover),
                System.Windows.Media.Brushes.Transparent,
                StudioTokens.Brush(StudioTokens.AppBorderHairline));
            _hideBtn.Child = CreateVectorIcon(
                StudioTokens.HideIconGeometry,
                14, 14,
                StudioTokens.Brush(StudioTokens.AppInkSecondary),
                1.7);
            _hideBtn.Clicked += delegate
            {
                if (_modePopoverVisible) HideModePopover();
                RestoreExternalFocusSafe();
                // NEVER cancel Working/Retrying on collapse! Cancel is strictly via Stop button.
                if (_compactMode && _isExpanded)
                {
                    SetCompactExpanded(false, false);
                }
                else if (HideRequested != null)
                {
                    HideRequested();
                }
            };
            Grid.SetColumn(_hideBtn, 6);
            mainRow.Children.Add(_hideBtn);

            var footerDivider = new Border
            {
                Height = 1,
                Margin = new Thickness(18, 0, 18, 0),
                Background = StudioTokens.Brush(StudioTokens.AppBorderHairline)
            };

            var footerRow = new Grid
            {
                Height = 36,
                Margin = new Thickness(18, 0, 18, 3),
                Background = System.Windows.Media.Brushes.Transparent,
                Cursor = Cursors.SizeAll
            };
            footerRow.MouseLeftButtonDown += OnDragHandleMouseLeftButtonDown;
            footerRow.MouseRightButtonUp += OnSurfaceRightClickSettings;
            footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _footerStatusHost = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            _footerStatusHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _footerStatusHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _footerStatus = new TextBlock
            {
                Text = "Готов",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap
            };
            _expandedCalmHintBadge = new Border
            {
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Background = StudioTokens.Brush(StudioTokens.CalmHintSurface),
                BorderBrush = StudioTokens.Brush(StudioTokens.CalmHintBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(9, 0, 9, 0),
                Margin = _calmHintActive ? new Thickness(8, 0, 0, 0) : new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = _calmHintActive ? Visibility.Visible : Visibility.Collapsed,
                IsHitTestVisible = false,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };
            _expandedCalmHintText = new TextBlock
            {
                Text = _calmHintText ?? "",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.CalmHintInk),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                MaxWidth = 340
            };
            _expandedCalmHintBadge.Child = _expandedCalmHintText;
            Grid.SetColumn(_footerStatus, 0);
            Grid.SetColumn(_expandedCalmHintBadge, 1);
            _footerStatusHost.Children.Add(_footerStatus);
            _footerStatusHost.Children.Add(_expandedCalmHintBadge);
            Grid.SetColumn(_footerStatusHost, 0);
            footerRow.Children.Add(_footerStatusHost);

            _footerBadgesPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            var voiceBadgeBorder = new Border
            {
                CornerRadius = new CornerRadius(9),
                Background = StudioTokens.Brush(StudioTokens.AppSurfaceSubtle),
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderHairline),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(7, 2, 7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Голосовой ввод"
            };
            var voiceBadgeRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            var voiceBadgeIcon = CreateScaledVectorIcon(
                StudioTokens.CompactMicIconGeometry,
                10, 10,
                StudioTokens.Brush(StudioTokens.AppInkSecondary),
                1.4);
            voiceBadgeIcon.Margin = new Thickness(0, 0, 4, 0);
            _hotkeyBadge = new TextBlock
            {
                Text = ShortHotkey(_hotkeyLabel),
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary),
                VerticalAlignment = VerticalAlignment.Center
            };
            voiceBadgeRow.Children.Add(voiceBadgeIcon);
            voiceBadgeRow.Children.Add(_hotkeyBadge);
            voiceBadgeBorder.Child = voiceBadgeRow;

            var typeBadgeBorder = new Border
            {
                CornerRadius = new CornerRadius(9),
                Background = StudioTokens.Brush(StudioTokens.AppSurfaceSubtle),
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderHairline),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(5, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Ввод команды текстом"
            };
            var typeBadgeRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            var typeBadgeIcon = CreateScaledVectorIcon(
                StudioTokens.KeyboardIconGeometry,
                12, 10,
                StudioTokens.Brush(StudioTokens.AppInkSecondary),
                1.35);
            typeBadgeIcon.Margin = new Thickness(0, 0, 4, 0);
            _typeHotkeyBadge = new TextBlock
            {
                Text = ShortHotkey(_typeHotkeyLabel),
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary),
                VerticalAlignment = VerticalAlignment.Center
            };
            typeBadgeRow.Children.Add(typeBadgeIcon);
            typeBadgeRow.Children.Add(_typeHotkeyBadge);
            typeBadgeBorder.Child = typeBadgeRow;

            _footerBadgesPanel.Children.Add(voiceBadgeBorder);
            _footerBadgesPanel.Children.Add(typeBadgeBorder);
            Grid.SetColumn(_footerBadgesPanel, 1);
            footerRow.Children.Add(_footerBadgesPanel);

            innerRows.Children.Add(mainRow);
            innerRows.Children.Add(footerDivider);
            innerRows.Children.Add(footerRow);

            shellStack.Children.Add(innerRows);
            shellStack.Children.Add(topSpecular);
            _capsuleShell.Child = shellStack;
            _capsuleOuterRim.Child = _capsuleShell;
            _capsuleOuterRim.Visibility = _isExpanded ? Visibility.Visible : Visibility.Collapsed;

            _capsuleHost.Children.Insert(0, _capsuleOuterRim);
            _expandedBuilt = true;

            // Sync newly created expanded controls with live state immediately
            if (_stateInitialized)
            {
                ApplyStateVisualsInternal(_currentState, false);
                RefreshMicTooltips();
                ApplyTimedStatusLabels();
                ApplySecondaryBadgeVisual();
                if (!_qaRenderMode)
                {
                    UpdatePulsePlayback();
                }
            }
        }

        private void EnsureAnswerSurfaceBuilt()
        {
            if (_answerBuilt) return;

            _answerSlideTransform = new TranslateTransform(0.0, 0.0);

            _answerOuterRim = new Border
            {
                Margin = new Thickness(0, 0, 0, 8),
                CornerRadius = new CornerRadius(22),
                BorderBrush = StudioTokens.Brush(StudioTokens.AmbientRimOuter),
                BorderThickness = new Thickness(2),
                Background = null,
                HorizontalAlignment = HorizontalAlignment.Center,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true,
                RenderTransform = _answerSlideTransform,
                Opacity = 0.0,
                Visibility = Visibility.Collapsed
            };

            _answerCard = new Border
            {
                MinWidth = 460.0,
                MaxWidth = 600.0,
                CornerRadius = new CornerRadius(20),
                Background = StudioTokens.Brush(StudioTokens.AnswerCardBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.BorderSpecularInner),
                BorderThickness = new Thickness(1),
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };
            _answerCard.MouseWheel += OnAnswerCardBubbledMouseWheel;

            var answerShell = new Grid();

            var answerTopSpecular = new Border
            {
                Height = 1,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(20, 0, 20, 0),
                Background = StudioTokens.TopSpecularBrush,
                IsHitTestVisible = false
            };

            var answerBody = new Grid
            {
                Margin = new Thickness(14, 12, 12, 12),
                Background = System.Windows.Media.Brushes.Transparent
            };
            answerBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            answerBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            answerBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            answerBody.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            answerBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            answerBody.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _answerAccentPill = new Border
            {
                Width = 3,
                MinHeight = 20,
                CornerRadius = new CornerRadius(1.5),
                Background = StudioTokens.Brush(StudioTokens.EmeraldBright),
                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(0, 2, 12, 2),
                SnapsToDevicePixels = true,
                IsHitTestVisible = false
            };
            Grid.SetRow(_answerAccentPill, 0);
            Grid.SetColumn(_answerAccentPill, 0);
            Grid.SetRowSpan(_answerAccentPill, 3);
            answerBody.Children.Add(_answerAccentPill);

            // Full-width zero-truncation scrollable user transcript box (FontSize=13.0, Wrap, MaxHeight=115)
            _transcriptHeaderContainer = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = StudioTokens.Brush(StudioTokens.TranscriptSurfaceBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.TranscriptSurfaceBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 7, 8, 7),
                Margin = new Thickness(0, 8, 0, 10),
                Visibility = Visibility.Collapsed,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };

            _transcriptHeaderRow = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Top,
                Visibility = Visibility.Collapsed
            };
            _transcriptHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _transcriptHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _transcriptHeaderText = new TextBlock
            {
                FontFamily = StudioTokens.UiFont,
                FontSize = 13.0,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.TranscriptInk),
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.None,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 0, 4, 0)
            };
            TextBlock.SetLineStackingStrategy(_transcriptHeaderText, LineStackingStrategy.BlockLineHeight);
            TextBlock.SetLineHeight(_transcriptHeaderText, 19.0);

            _transcriptScrollViewer = new ScrollViewer
            {
                MaxHeight = 115.0,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
                Padding = new Thickness(0),
                Margin = new Thickness(0),
                Content = _transcriptHeaderText
            };
            Style transcriptSbStyle = GetSlimDarkScrollBarStyle();
            if (transcriptSbStyle != null)
            {
                _transcriptScrollViewer.Resources.Add(typeof(ScrollBar), transcriptSbStyle);
            }
            Grid.SetColumn(_transcriptScrollViewer, 0);
            _transcriptHeaderRow.Children.Add(_transcriptScrollViewer);

            _editTranscriptBtn = new MinimalButton(26, 26, 13)
            {
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(8, 0, 0, 0),
                ToolTip = "Изменить и повторить запрос"
            };
            _editTranscriptBtn.SetAccessibleName("Изменить запрос");
            _editTranscriptBtn.SetPalette(
                StudioTokens.Brush(StudioTokens.AnswerActionBg),
                StudioTokens.Brush(StudioTokens.ElevatedHover),
                StudioTokens.Brush(StudioTokens.AnswerActionBorder),
                StudioTokens.Brush(StudioTokens.BorderTranslucentHover));
            _editTranscriptBtn.Child = CreateVectorIcon(
                StudioTokens.EditIconGeometry,
                14, 14,
                StudioTokens.Brush(StudioTokens.InkSecondary),
                1.35);
            _editTranscriptBtn.Clicked += OnEditTranscriptClicked;
            Grid.SetColumn(_editTranscriptBtn, 1);
            _transcriptHeaderRow.Children.Add(_editTranscriptBtn);

            _transcriptHeaderContainer.Child = _transcriptHeaderRow;
            Grid.SetRow(_transcriptHeaderContainer, 1);
            Grid.SetColumn(_transcriptHeaderContainer, 1);
            Grid.SetColumnSpan(_transcriptHeaderContainer, 2);
            answerBody.Children.Add(_transcriptHeaderContainer);

            _answerFallbackHeaderText = new TextBlock
            {
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.InkSecondary),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                Visibility = Visibility.Collapsed
            };
            Grid.SetRow(_answerFallbackHeaderText, 0);
            Grid.SetColumn(_answerFallbackHeaderText, 1);
            answerBody.Children.Add(_answerFallbackHeaderText);

            // SINGLE scrollable TextBox (ZERO outer ScrollViewer, ZERO XAML parsing, ZERO fake QA TextBlock!)
            _answerTextBox = new TextBox
            {
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = System.Windows.Media.Brushes.Transparent,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                CaretBrush = System.Windows.Media.Brushes.Transparent,
                SelectionBrush = StudioTokens.Brush(StudioTokens.SelectionEmerald),
                SelectionOpacity = 0.6,
                IsInactiveSelectionHighlightEnabled = true,
                FontFamily = StudioTokens.UiFont,
                FontSize = 14.0,
                FontWeight = FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = true,
                MaxHeight = 280.0,
                Padding = new Thickness(0, 1, 6, 1),
                Margin = new Thickness(0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            TextBlock.SetLineStackingStrategy(_answerTextBox, LineStackingStrategy.BlockLineHeight);
            TextBlock.SetLineHeight(_answerTextBox, 21.0);
            AutomationProperties.SetName(_answerTextBox, "Текст ответа ассистента");
            _answerTextBox.ContextMenu = BuildDarkTextContextMenu(_answerTextBox, true);

            Style sbStyle = GetSlimDarkScrollBarStyle();
            if (sbStyle != null)
            {
                _answerTextBox.Resources.Add(typeof(ScrollBar), sbStyle);
            }

            Grid.SetRow(_answerTextBox, 0);
            Grid.SetColumn(_answerTextBox, 1);
            Grid.SetColumnSpan(_answerTextBox, 1);
            answerBody.Children.Add(_answerTextBox);

            var answerActions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(10, 0, 0, 0)
            };

            // Compact 5-item history navigator (visible when history has >1 items)
            _historyNavPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
                Visibility = Visibility.Collapsed
            };

            _prevAnswerBtn = new MinimalButton(26, 26, 13)
            {
                ToolTip = "Предыдущий ответ"
            };
            _prevAnswerBtn.SetAccessibleName("Предыдущий ответ");
            _prevAnswerIcon = CreateVectorIcon(
                StudioTokens.ChevronLeftGeometry,
                14, 14,
                StudioTokens.Brush(StudioTokens.InkSecondary),
                1.4);
            _prevAnswerBtn.Child = _prevAnswerIcon;
            _prevAnswerBtn.Clicked += OnPrevAnswerClicked;

            _historyCounterText = new TextBlock
            {
                Text = "1/1",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.InkMuted),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 4, 0)
            };

            _nextAnswerBtn = new MinimalButton(26, 26, 13)
            {
                ToolTip = "Следующий ответ"
            };
            _nextAnswerBtn.SetAccessibleName("Следующий ответ");
            _nextAnswerIcon = CreateVectorIcon(
                StudioTokens.ChevronRightGeometry,
                14, 14,
                StudioTokens.Brush(StudioTokens.InkSecondary),
                1.4);
            _nextAnswerBtn.Child = _nextAnswerIcon;
            _nextAnswerBtn.Clicked += OnNextAnswerClicked;

            _historyNavPanel.Children.Add(_prevAnswerBtn);
            _historyNavPanel.Children.Add(_historyCounterText);
            _historyNavPanel.Children.Add(_nextAnswerBtn);

            _retryAnswerBtn = new MinimalButton(26, 26, 13)
            {
                Margin = new Thickness(0, 0, 5, 0),
                ToolTip = "Повторить команду",
                Visibility = Visibility.Collapsed
            };
            _retryAnswerBtn.SetAccessibleName("Повторить команду");
            _retryIconPath = CreateVectorIcon(
                StudioTokens.RetryIconGeometry,
                14, 14,
                StudioTokens.Brush(StudioTokens.CoralBright),
                1.45);
            _retryAnswerBtn.Child = _retryIconPath;
            _retryAnswerBtn.Clicked += OnRetryAnswerClicked;

            _pinAnswerBtn = new MinimalButton(26, 26, 13)
            {
                Margin = new Thickness(0, 0, 5, 0),
                ToolTip = "Закрепить ответ"
            };
            _pinAnswerBtn.SetAccessibleName("Закрепить ответ");
            _pinIconPath = CreateVectorIcon(
                StudioTokens.PinIconGeometry,
                14, 14,
                StudioTokens.Brush(StudioTokens.InkSecondary),
                1.35);
            _pinAnswerBtn.Child = _pinIconPath;
            ApplyPinVisual(false);
            _pinAnswerBtn.Clicked += OnPinAnswerClicked;

            _copyAnswerBtn = new MinimalButton(26, 26, 13)
            {
                Margin = new Thickness(0, 0, 5, 0),
                ToolTip = "Копировать ответ"
            };
            _copyAnswerBtn.SetAccessibleName("Копировать ответ");
            var copyIconHost = new Grid
            {
                Width = 14,
                Height = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _copyIconPath = CreateVectorIcon(
                StudioTokens.CopyIconGeometry,
                14, 14,
                StudioTokens.Brush(StudioTokens.InkSecondary),
                1.35);
            _copiedCheckPath = CreateVectorIcon(
                StudioTokens.CheckIconGeometry,
                14, 14,
                StudioTokens.Brush(StudioTokens.EmeraldBright),
                1.65);
            _copiedCheckPath.Visibility = Visibility.Collapsed;
            copyIconHost.Children.Add(_copyIconPath);
            copyIconHost.Children.Add(_copiedCheckPath);
            _copyAnswerBtn.Child = copyIconHost;
            ApplyCopyFeedbackVisual(false);
            _copyAnswerBtn.Clicked += OnCopyAnswerClicked;

            _closeAnswerBtn = new MinimalButton(26, 26, 13)
            {
                ToolTip = "Скрыть ответ (Esc)"
            };
            _closeAnswerBtn.SetAccessibleName("Скрыть ответ");
            _closeAnswerBtn.SetPalette(
                StudioTokens.Brush(StudioTokens.AnswerActionBg),
                StudioTokens.Brush(StudioTokens.ElevatedHover),
                StudioTokens.Brush(StudioTokens.AnswerActionBorder),
                StudioTokens.Brush(StudioTokens.BorderTranslucentHover));
            _closeAnswerBtn.Child = CreateVectorIcon(
                StudioTokens.CloseIconGeometry,
                12, 12,
                StudioTokens.Brush(StudioTokens.InkSecondary),
                1.5);
            _closeAnswerBtn.Clicked += delegate
            {
                _answerPinned = false;
                ApplyPinVisual(false);
                HideAnswer();
            };

            answerActions.Children.Add(_historyNavPanel);
            answerActions.Children.Add(_retryAnswerBtn);
            answerActions.Children.Add(_pinAnswerBtn);
            answerActions.Children.Add(_copyAnswerBtn);
            answerActions.Children.Add(_closeAnswerBtn);
            Grid.SetRow(answerActions, 0);
            Grid.SetColumn(answerActions, 2);
            answerBody.Children.Add(answerActions);

            answerShell.Children.Add(answerBody);
            answerShell.Children.Add(answerTopSpecular);
            _answerCard.Child = answerShell;
            _answerOuterRim.Child = _answerCard;

            if (!_qaRenderMode)
            {
                _answerOuterRim.MouseEnter += OnAnswerCardMouseEnter;
                _answerOuterRim.MouseLeave += OnAnswerCardMouseLeave;
            }

            _answerBuilt = true;
            UpdateDualSurfaceOrder();
        }

        private void EnsureConfirmSurfaceBuilt()
        {
            if (_confirmBuilt) return;

            _confirmOuterRim = new Border
            {
                Margin = new Thickness(0, 0, 0, 8),
                CornerRadius = new CornerRadius(22),
                BorderBrush = StudioTokens.Brush(StudioTokens.AmbientRimOuter),
                BorderThickness = new Thickness(2),
                Background = null,
                HorizontalAlignment = HorizontalAlignment.Center,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true,
                Visibility = Visibility.Collapsed
            };

            _confirmCard = new Border
            {
                MinWidth = 460.0,
                MaxWidth = 600.0,
                CornerRadius = new CornerRadius(20),
                Background = StudioTokens.Brush(StudioTokens.AnswerCardBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.CoralBorder),
                BorderThickness = new Thickness(1),
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };

            var shell = new Grid();
            var topSpec = new Border
            {
                Height = 1,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(20, 0, 20, 0),
                Background = StudioTokens.TopSpecularBrush,
                IsHitTestVisible = false
            };

            var body = new Grid
            {
                Margin = new Thickness(14, 12, 14, 12),
                Background = System.Windows.Media.Brushes.Transparent
            };
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var accent = new Border
            {
                Width = 3,
                CornerRadius = new CornerRadius(1.5),
                Background = StudioTokens.Brush(StudioTokens.CoralBright),
                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(0, 2, 12, 2),
                IsHitTestVisible = false
            };
            Grid.SetColumn(accent, 0);
            body.Children.Add(accent);

            var contentStack = new StackPanel { Orientation = Orientation.Vertical };

            var titleRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8)
            };
            var shieldIcon = CreateVectorIcon(
                StudioTokens.ShieldAlertGeometry,
                14, 14,
                StudioTokens.Brush(StudioTokens.CoralBright),
                1.4);
            shieldIcon.Margin = new Thickness(0, 0, 7, 0);
            _confirmTitleText = new TextBlock
            {
                Text = "Подтвердить действие",
                FontFamily = StudioTokens.UiFont,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 520
            };
            titleRow.Children.Add(shieldIcon);
            titleRow.Children.Add(_confirmTitleText);
            contentStack.Children.Add(titleRow);

            var codeBorder = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = StudioTokens.Brush(StudioTokens.ConfirmCodeBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.ConfirmCodeBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 10)
            };
            _confirmDetailText = new TextBlock
            {
                FontFamily = StudioTokens.MonoFont,
                FontSize = 12.5,
                Foreground = StudioTokens.Brush(StudioTokens.InkSecondary),
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 120.0,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            codeBorder.Child = _confirmDetailText;
            contentStack.Children.Add(codeBorder);

            var actionRow = new Grid();
            actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _confirmCountdownText = new TextBlock
            {
                Text = "Автоотмена через 20 с",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.InkMuted),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            Grid.SetColumn(_confirmCountdownText, 0);
            actionRow.Children.Add(_confirmCountdownText);

            _confirmAllowBtn = new MinimalButton(30, 15, new Thickness(12, 0, 12, 0))
            {
                Margin = new Thickness(0, 0, 6, 0),
                ToolTip = "Выполнить эту команду один раз"
            };
            _confirmAllowBtn.SetAccessibleName("Разрешить 1 раз");
            _confirmAllowBtn.SetPalette(
                StudioTokens.Brush(StudioTokens.CoralSurface),
                StudioTokens.Brush(StudioTokens.CoralSurfaceHover),
                StudioTokens.Brush(StudioTokens.CoralBorder),
                StudioTokens.Brush(StudioTokens.CoralBright));
            _confirmAllowBtn.Child = new TextBlock
            {
                Text = "Разрешить 1 раз",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.CoralBright),
                VerticalAlignment = VerticalAlignment.Center
            };
            _confirmAllowBtn.Clicked += delegate { ResolveActiveConfirmation(true); };
            Grid.SetColumn(_confirmAllowBtn, 1);
            actionRow.Children.Add(_confirmAllowBtn);

            _confirmCancelBtn = new MinimalButton(30, 15, new Thickness(12, 0, 12, 0))
            {
                ToolTip = "Отменить (Esc)"
            };
            _confirmCancelBtn.SetAccessibleName("Отмена");
            _confirmCancelBtn.SetPalette(
                StudioTokens.Brush(StudioTokens.ElevatedBg),
                StudioTokens.Brush(StudioTokens.ElevatedHover),
                StudioTokens.Brush(StudioTokens.BorderTranslucent),
                StudioTokens.Brush(StudioTokens.BorderTranslucentHover));
            _confirmCancelBtn.Child = new TextBlock
            {
                Text = "Отмена",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                VerticalAlignment = VerticalAlignment.Center
            };
            _confirmCancelBtn.Clicked += delegate { ResolveActiveConfirmation(false); };
            Grid.SetColumn(_confirmCancelBtn, 2);
            actionRow.Children.Add(_confirmCancelBtn);

            contentStack.Children.Add(actionRow);
            Grid.SetColumn(contentStack, 1);
            body.Children.Add(contentStack);

            shell.Children.Add(body);
            shell.Children.Add(topSpec);
            _confirmCard.Child = shell;
            _confirmOuterRim.Child = _confirmCard;

            _confirmBuilt = true;
            UpdateDualSurfaceOrder();
        }

        // =========================================================================
        // LAZY 1-CLICK OBSIDIAN GLASS MODE SWITCHER POPOVER (WS_EX_NOACTIVATE)
        // =========================================================================
        private void EnsureModePopoverBuilt()
        {
            if (_modePopoverBuilt) return;

            _modePopoverOuterRim = new Border
            {
                Margin = new Thickness(0, 0, 0, 8),
                CornerRadius = new CornerRadius(22),
                BorderBrush = StudioTokens.Brush(StudioTokens.AmbientRimOuter),
                BorderThickness = new Thickness(2),
                Background = null,
                HorizontalAlignment = HorizontalAlignment.Center,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true,
                Visibility = Visibility.Collapsed
            };

            _modePopoverCard = new Border
            {
                MinWidth = 372.0,
                Width = 400.0,
                MaxWidth = 420.0,
                CornerRadius = new CornerRadius(20),
                Background = StudioTokens.Brush(StudioTokens.AppSurfaceBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderControl),
                BorderThickness = new Thickness(1),
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };

            var shell = new Grid();
            var topSpec = new Border
            {
                Height = 1,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(20, 0, 20, 0),
                Background = StudioTokens.TopSpecularBrush,
                IsHitTestVisible = false
            };

            var body = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Margin = new Thickness(14, 12, 14, 12)
            };

            var headerGrid = new Grid
            {
                Margin = new Thickness(2, 0, 0, 8)
            };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleStack = new StackPanel { Orientation = Orientation.Vertical };
            var titleText = new TextBlock
            {
                Text = "Режим голоса",
                FontFamily = StudioTokens.UiFont,
                FontSize = 14.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary)
            };
            _modePopoverMicText = new TextBlock
            {
                Text = FormatActiveMicSubtitle(),
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkMuted),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 8, 0)
            };
            titleStack.Children.Add(titleText);
            titleStack.Children.Add(_modePopoverMicText);
            Grid.SetColumn(titleStack, 0);
            headerGrid.Children.Add(titleStack);

            var closeBtn = new MinimalButton(26, 26, 13)
            {
                VerticalAlignment = VerticalAlignment.Top,
                ToolTip = "Закрыть (Esc)"
            };
            closeBtn.SetAccessibleName("Закрыть выбор режима");
            closeBtn.SetPalette(
                StudioTokens.Brush(StudioTokens.AppSurfaceSubtle),
                StudioTokens.Brush(StudioTokens.AppSurfaceHover),
                StudioTokens.Brush(StudioTokens.AppBorderHairline),
                StudioTokens.Brush(StudioTokens.AppBorderControlHover));
            closeBtn.Child = CreateVectorIcon(
                StudioTokens.CloseIconGeometry,
                12, 12,
                StudioTokens.Brush(StudioTokens.AppInkSecondary),
                1.5);
            closeBtn.Clicked += delegate { HideModePopover(); };
            Grid.SetColumn(closeBtn, 1);
            headerGrid.Children.Add(closeBtn);
            body.Children.Add(headerGrid);

            TextBlock ignoredWakeTitle;
            _modeRowWake = BuildModeRadioRow(
                "По слову «Скайдайв»",
                "Рекомендуется",
                StudioTokens.WakeTealSurface,
                StudioTokens.WakeTealBright,
                FormatWakeModePopoverDescription(),
                UserSettings.ModeWakeWord,
                out _modeRadioRingWake,
                out _modeRadioDotWake,
                out ignoredWakeTitle,
                out _modeDescWake);
            body.Children.Add(_modeRowWake);

            TextBlock ignoredPttDesc;
            _modeRowPtt = BuildModeRadioRow(
                "По кнопке (" + _hotkeyLabel + ")",
                "Тихий",
                StudioTokens.PttActiveSurface,
                StudioTokens.PttActiveBright,
                "Слушает только по нажатию. Удобно для звонков и игр без случайных срабатываний.",
                UserSettings.ModePushToTalk,
                out _modeRadioRingPtt,
                out _modeRadioDotPtt,
                out _modeTitlePtt,
                out ignoredPttDesc);
            body.Children.Add(_modeRowPtt);

            _modeRowHandsFree = BuildModeRadioRow(
                "Свободные руки",
                null,
                StudioTokens.EmeraldSurface,
                StudioTokens.EmeraldBright,
                "Сразу принимает команды без ключевого слова. Подходит для тихой комнаты.",
                UserSettings.ModeSmartHandsFree,
                out _modeRadioRingHandsFree,
                out _modeRadioDotHandsFree);
            _modeRowHandsFree.Margin = new Thickness(0, 0, 0, 8);
            body.Children.Add(_modeRowHandsFree);

            var footerSep = new Border
            {
                Height = 1,
                Margin = new Thickness(0, 0, 0, 8),
                Background = StudioTokens.Brush(StudioTokens.AppBorderHairline)
            };
            body.Children.Add(footerSep);

            var footerRow = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            _modePopoverResetPosBtn = new MinimalButton(30, 15, new Thickness(11, 0, 11, 0))
            {
                Margin = new Thickness(0, 0, 6, 0),
                ToolTip = "Вернуть панель вниз по центру экрана",
                Visibility = Visibility.Collapsed
            };
            _modePopoverResetPosBtn.SetAccessibleName("Сбросить позицию");
            _modePopoverResetPosBtn.SetPalette(
                StudioTokens.Brush(StudioTokens.AppSurfaceSubtle),
                StudioTokens.Brush(StudioTokens.AppSurfaceHover),
                StudioTokens.Brush(StudioTokens.AppBorderControl),
                StudioTokens.Brush(StudioTokens.AppBorderControlHover));
            _modePopoverResetPosBtn.Child = new TextBlock
            {
                Text = "Сбросить позицию",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary),
                VerticalAlignment = VerticalAlignment.Center
            };
            _modePopoverResetPosBtn.Clicked += delegate
            {
                RememberExternalWindowSafe();
                HideModePopover();
                if (ResetPositionRequested != null) ResetPositionRequested();
            };
            footerRow.Children.Add(_modePopoverResetPosBtn);

            var guideBtn = new MinimalButton(30, 15, new Thickness(11, 0, 11, 0))
            {
                Margin = new Thickness(0, 0, 6, 0),
                ToolTip = "Открыть подсказки"
            };
            guideBtn.SetAccessibleName("Шпаргалка");
            guideBtn.SetPalette(
                StudioTokens.Brush(StudioTokens.AppSurfaceSubtle),
                StudioTokens.Brush(StudioTokens.AppSurfaceHover),
                StudioTokens.Brush(StudioTokens.AppBorderControl),
                StudioTokens.Brush(StudioTokens.AppBorderControlHover));
            var guideBtnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            var guideIcon = CreateScaledVectorIcon(
                StudioTokens.HelpIconGeometry,
                12, 12,
                StudioTokens.Brush(StudioTokens.AppInkSecondary),
                1.5);
            guideIcon.Margin = new Thickness(0, 0, 5, 0);
            guideBtnRow.Children.Add(guideIcon);
            guideBtnRow.Children.Add(new TextBlock
            {
                Text = "Шпаргалка",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                VerticalAlignment = VerticalAlignment.Center
            });
            guideBtn.Child = guideBtnRow;
            guideBtn.Clicked += delegate
            {
                RememberExternalWindowSafe();
                HideModePopover();
                ShowQuickGuide(false);
            };
            footerRow.Children.Add(guideBtn);

            var allSettingsBtn = new MinimalButton(30, 15, new Thickness(11, 0, 11, 0))
            {
                ToolTip = "Открыть настройки Skydive"
            };
            allSettingsBtn.SetAccessibleName("Все настройки");
            allSettingsBtn.SetPalette(
                StudioTokens.Brush(StudioTokens.AppSurfaceSubtle),
                StudioTokens.Brush(StudioTokens.AppSurfaceHover),
                StudioTokens.Brush(StudioTokens.AppBorderControl),
                StudioTokens.Brush(StudioTokens.AppBorderControlHover));
            var allSettingsRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            var settingsIcon = CreateScaledVectorIcon(
                StudioTokens.SettingsIconGeometry,
                12, 12,
                StudioTokens.Brush(StudioTokens.AppInkSecondary),
                1.35);
            settingsIcon.Margin = new Thickness(0, 0, 5, 0);
            allSettingsRow.Children.Add(settingsIcon);
            allSettingsRow.Children.Add(new TextBlock
            {
                Text = "Все настройки",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                VerticalAlignment = VerticalAlignment.Center
            });
            allSettingsBtn.Child = allSettingsRow;
            allSettingsBtn.Clicked += delegate
            {
                RememberExternalWindowSafe();
                HideModePopover();
                if (SettingsHubRequested != null) SettingsHubRequested();
                else if (SettingsMenuRequested != null) SettingsMenuRequested();
            };
            footerRow.Children.Add(allSettingsBtn);

            body.Children.Add(footerRow);

            shell.Children.Add(body);
            shell.Children.Add(topSpec);
            _modePopoverCard.Child = shell;
            _modePopoverOuterRim.Child = _modePopoverCard;

            _modePopoverBuilt = true;
            RefreshModePopoverContent();
            UpdateDualSurfaceOrder();
        }

        private MinimalButton BuildModeRadioRow(
            string title,
            string badgeText,
            System.Windows.Media.Color badgeBg,
            System.Windows.Media.Color badgeFg,
            string description,
            string modeId,
            out Border radioRing,
            out System.Windows.Shapes.Ellipse radioDot)
        {
            TextBlock ignoredTitle;
            TextBlock ignoredDesc;
            return BuildModeRadioRow(
                title, badgeText, badgeBg, badgeFg, description, modeId,
                out radioRing, out radioDot, out ignoredTitle, out ignoredDesc);
        }

        private MinimalButton BuildModeRadioRow(
            string title,
            string badgeText,
            System.Windows.Media.Color badgeBg,
            System.Windows.Media.Color badgeFg,
            string description,
            string modeId,
            out Border radioRing,
            out System.Windows.Shapes.Ellipse radioDot,
            out TextBlock titleBlock,
            out TextBlock descBlock)
        {
            var btn = new MinimalButton(10, new Thickness(10, 8, 10, 8))
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 6),
                PressedScale = 0.985
            };
            btn.SetAccessibleName(title);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            radioRing = new Border
            {
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1.5),
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderControl),
                Background = System.Windows.Media.Brushes.Transparent,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 10, 0),
                SnapsToDevicePixels = true
            };
            radioDot = new System.Windows.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = StudioTokens.Brush(badgeFg),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            radioRing.Child = radioDot;
            Grid.SetColumn(radioRing, 0);
            grid.Children.Add(radioRing);

            var textStack = new StackPanel { Orientation = Orientation.Vertical };
            var topLine = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            titleBlock = new TextBlock
            {
                Text = title,
                FontFamily = StudioTokens.UiFont,
                FontSize = 13.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            topLine.Children.Add(titleBlock);

            if (!string.IsNullOrEmpty(badgeText))
            {
                var pill = new Border
                {
                    CornerRadius = new CornerRadius(7),
                    Background = StudioTokens.Brush(badgeBg),
                    Padding = new Thickness(7, 2, 7, 2),
                    VerticalAlignment = VerticalAlignment.Center
                };
                pill.Child = new TextBlock
                {
                    Text = badgeText,
                    FontFamily = StudioTokens.UiFont,
                    FontSize = 12.0,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = StudioTokens.Brush(badgeFg)
                };
                topLine.Children.Add(pill);
            }

            descBlock = new TextBlock
            {
                Text = description,
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0)
            };

            textStack.Children.Add(topLine);
            textStack.Children.Add(descBlock);
            Grid.SetColumn(textStack, 1);
            grid.Children.Add(textStack);

            btn.Child = grid;
            string capturedMode = modeId;
            btn.Clicked += delegate
            {
                RememberExternalWindowSafe();
                HideModePopover();
                if (ListeningModeSelected != null)
                {
                    ListeningModeSelected(capturedMode);
                }
                else if (_qaRenderMode)
                {
                    _listeningMode = NormalizeListeningMode(capturedMode);
                    ApplyStateVisualsInternal(_currentState, false);
                    ApplyTimedStatusLabels();
                    RefreshMicTooltips();
                    RefreshModePopoverContent();
                }
            };
            return btn;
        }

        private string FormatWakeModePopoverDescription()
        {
            return "Ждёт «Скайдайв», затем держит диалог " + _dialogTimeoutSeconds + "\u00A0с без повтора слова.";
        }

        private string FormatActiveMicSubtitle()
        {
            if (string.IsNullOrEmpty(_activeMicDeviceName))
            {
                return "Микрофон: по умолчанию";
            }
            return "Микрофон: " + _activeMicDeviceName;
        }

        private void RefreshModePopoverContent()
        {
            if (!_modePopoverBuilt) return;

            if (_modePopoverMicText != null)
            {
                _modePopoverMicText.Text = FormatActiveMicSubtitle();
            }
            if (_modeDescWake != null)
            {
                _modeDescWake.Text = FormatWakeModePopoverDescription();
            }
            if (_modeTitlePtt != null)
            {
                _modeTitlePtt.Text = "По кнопке (" + _hotkeyLabel + ")";
            }

            ApplyModeRadioVisual(
                _modeRowWake, _modeRadioRingWake, _modeRadioDotWake,
                IsWakeWordMode(),
                StudioTokens.WakeTealSurface, StudioTokens.WakeTealSurfaceHover,
                StudioTokens.WakeTealBorder, StudioTokens.WakeTealBright);

            ApplyModeRadioVisual(
                _modeRowPtt, _modeRadioRingPtt, _modeRadioDotPtt,
                IsPushToTalkMode(),
                StudioTokens.PttActiveSurface, StudioTokens.PttActiveSurfaceHover,
                StudioTokens.PttActiveBorder, StudioTokens.PttActiveBright);

            ApplyModeRadioVisual(
                _modeRowHandsFree, _modeRadioRingHandsFree, _modeRadioDotHandsFree,
                !IsWakeWordMode() && !IsPushToTalkMode(),
                StudioTokens.EmeraldSurface, StudioTokens.AppSurfaceHover,
                StudioTokens.EmeraldBorder, StudioTokens.EmeraldBright);

            UpdateResetPositionButtonsVisibility();
        }

        private static void ApplyModeRadioVisual(
            MinimalButton row,
            Border ring,
            System.Windows.Shapes.Ellipse dot,
            bool selected,
            System.Windows.Media.Color selBg,
            System.Windows.Media.Color selHover,
            System.Windows.Media.Color selBorder,
            System.Windows.Media.Color accentBright)
        {
            if (row == null || ring == null || dot == null) return;
            if (selected)
            {
                row.SetPalette(
                    StudioTokens.Brush(selBg),
                    StudioTokens.Brush(selHover),
                    StudioTokens.Brush(selBorder),
                    StudioTokens.Brush(accentBright));
                ring.BorderBrush = StudioTokens.Brush(accentBright);
                dot.Fill = StudioTokens.Brush(accentBright);
                dot.Visibility = Visibility.Visible;
            }
            else
            {
                row.SetPalette(
                    StudioTokens.Brush(StudioTokens.AppSurfaceSubtle),
                    StudioTokens.Brush(StudioTokens.AppSurfaceHover),
                    StudioTokens.Brush(StudioTokens.AppBorderHairline),
                    StudioTokens.Brush(StudioTokens.AppBorderControlHover));
                ring.BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderControl);
                dot.Visibility = Visibility.Collapsed;
            }
        }

        private void ToggleModePopover()
        {
            if (_modePopoverVisible)
            {
                HideModePopover();
            }
            else
            {
                ShowModePopover();
            }
        }

        internal void ShowModePopover()
        {
            if (_isClosed) return;
            EnsureModePopoverBuilt();

            if (_quickGuideVisible)
            {
                HideQuickGuide();
            }

            RefreshModePopoverContent();
            _modePopoverVisible = true;
            UpdateDualSurfaceOrder();
            _modePopoverOuterRim.Visibility = Visibility.Visible;
            UpdateCompactModeButtonVisual();

            if (!_qaRenderMode)
            {
                if (!IsVisible) ShowAtPreferredAnchor(false);
                ApplyWindowExStyles();
                UpdateAltBypassTimer();

                if (_popoverDismissTimer != null)
                {
                    _popoverOpenedTickMs = NativeMethods.GetTickCount64();
                    _popoverWaitMouseRelease = true;
                    _popoverDismissTimer.Stop();
                    _popoverDismissTimer.Start();
                }
            }
        }

        public void HideModePopover()
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                try
                {
                    Dispatcher.BeginInvoke(new Action(HideModePopover));
                }
                catch { }
                return;
            }

            if (_popoverDismissTimer != null) _popoverDismissTimer.Stop();
            _modePopoverVisible = false;

            if (_modePopoverBuilt && _modePopoverOuterRim != null)
            {
                _modePopoverOuterRim.Visibility = Visibility.Collapsed;
            }

            UpdateCompactModeButtonVisual();
            ApplyWindowExStyles();
            UpdateAltBypassTimer();
        }

        private void OnPopoverDismissTimerTick(object sender, EventArgs e)
        {
            if (_isClosed || !_modePopoverVisible || !IsVisible)
            {
                if (_popoverDismissTimer != null) _popoverDismissTimer.Stop();
                return;
            }

            // Close on Escape even while window preserves WS_EX_NOACTIVATE
            try
            {
                if ((NativeMethods.GetAsyncKeyState(0x1B) & 0x8000) != 0)
                {
                    HideModePopover();
                    return;
                }
            }
            catch { }

            ulong now = NativeMethods.GetTickCount64();
            if (now >= _popoverOpenedTickMs && (now - _popoverOpenedTickMs) < 140UL)
            {
                return;
            }

            bool mouseDown = false;
            try
            {
                mouseDown = ((NativeMethods.GetAsyncKeyState(0x01) & 0x8000) != 0) ||
                            ((NativeMethods.GetAsyncKeyState(0x02) & 0x8000) != 0);
            }
            catch { }

            if (_popoverWaitMouseRelease)
            {
                if (!mouseDown)
                {
                    _popoverWaitMouseRelease = false;
                }
                return;
            }

            if (mouseDown)
            {
                NativeMethods.POINT pt;
                if (NativeMethods.GetCursorPos(out pt))
                {
                    var screenPt = new System.Windows.Point(pt.X, pt.Y);
                    bool insidePopover = _modePopoverBuilt && IsScreenPointOverElement(_modePopoverOuterRim, screenPt, 4.0);
                    bool insideModeBtn = IsScreenPointOverElement(_compactModeBtn, screenPt, 4.0);
                    if (!insidePopover && !insideModeBtn)
                    {
                        HideModePopover();
                    }
                }
            }
        }

        // =========================================================================
        // LAZY "?" QUICK-GUIDE / ONBOARDING CARD (MaxWidth=440, WS_EX_NOACTIVATE)
        // =========================================================================
        private void EnsureQuickGuideBuilt()
        {
            if (_quickGuideBuilt) return;

            _quickGuideOuterRim = new Border
            {
                Margin = new Thickness(0, 0, 0, 8),
                CornerRadius = new CornerRadius(22),
                BorderBrush = StudioTokens.Brush(StudioTokens.AmbientRimOuter),
                BorderThickness = new Thickness(2),
                Background = null,
                HorizontalAlignment = HorizontalAlignment.Center,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true,
                Visibility = Visibility.Collapsed
            };

            _quickGuideCard = new Border
            {
                MinWidth = 380.0,
                Width = 448.0,
                MaxWidth = 460.0,
                CornerRadius = new CornerRadius(20),
                Background = StudioTokens.Brush(StudioTokens.AppSurfaceBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderControl),
                BorderThickness = new Thickness(1),
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };

            var shell = new Grid();
            var topSpec = new Border
            {
                Height = 1,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(20, 0, 20, 0),
                Background = StudioTokens.TopSpecularBrush,
                IsHitTestVisible = false
            };

            var body = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Margin = new Thickness(15, 13, 14, 13)
            };

            var headerGrid = new Grid
            {
                Margin = new Thickness(0, 0, 0, 10)
            };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleRow.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = StudioTokens.Brush(StudioTokens.EmeraldBright),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
            titleRow.Children.Add(new TextBlock
            {
                Text = "Как пользоваться Skydive",
                FontFamily = StudioTokens.UiFont,
                FontSize = 14.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                VerticalAlignment = VerticalAlignment.Center
            });
            Grid.SetColumn(titleRow, 0);
            headerGrid.Children.Add(titleRow);

            var closeBtn = new MinimalButton(26, 26, 13)
            {
                ToolTip = "Закрыть (Esc)"
            };
            closeBtn.SetAccessibleName("Закрыть шпаргалку");
            closeBtn.SetPalette(
                StudioTokens.Brush(StudioTokens.AppSurfaceSubtle),
                StudioTokens.Brush(StudioTokens.AppSurfaceHover),
                StudioTokens.Brush(StudioTokens.AppBorderHairline),
                StudioTokens.Brush(StudioTokens.AppBorderControlHover));
            closeBtn.Child = CreateVectorIcon(
                StudioTokens.CloseIconGeometry,
                12, 12,
                StudioTokens.Brush(StudioTokens.AppInkSecondary),
                1.5);
            closeBtn.Clicked += delegate
            {
                DismissQuickGuide(_quickGuideIsFirstRun);
            };
            Grid.SetColumn(closeBtn, 1);
            headerGrid.Children.Add(closeBtn);
            body.Children.Add(headerGrid);

            body.Children.Add(BuildQuickGuideStepRow("1", "Голос", out _quickGuideVoiceText));
            body.Children.Add(BuildQuickGuideStepRow("2", "Текст", out _quickGuideTextStepText));

            TextBlock stopStepText;
            body.Children.Add(BuildQuickGuideStepRow("3", "Стоп и режимы", out stopStepText));
            stopStepText.Text = "Скажите «Стоп» или нажмите кнопку остановки, чтобы прервать задачу. Название режима на панели открывает быстрый выбор.";

            body.Children.Add(new TextBlock
            {
                Text = "Примеры команд:",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkMuted),
                Margin = new Thickness(0, 8, 0, 6)
            });

            var chipsWrap = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 6)
            };
            string[] examples = new string[]
            {
                "Курс доллара",
                "Погода сейчас",
                "Сделай потише",
                "Открой Telegram"
            };
            for (int i = 0; i < examples.Length; i++)
            {
                chipsWrap.Children.Add(BuildQuickGuideChip(examples[i]));
            }
            body.Children.Add(chipsWrap);

            var footerSep = new Border
            {
                Height = 1,
                Margin = new Thickness(0, 4, 0, 9),
                Background = StudioTokens.Brush(StudioTokens.AppBorderHairline)
            };
            body.Children.Add(footerSep);

            var footerGrid = new Grid();
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var leftActions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            var switchModeBtn = new MinimalButton(30, 15, new Thickness(11, 0, 11, 0))
            {
                Margin = new Thickness(0, 0, 6, 0),
                ToolTip = "Выбрать режим голоса"
            };
            switchModeBtn.SetAccessibleName("Сменить режим");
            switchModeBtn.SetPalette(
                StudioTokens.Brush(StudioTokens.AppSurfaceSubtle),
                StudioTokens.Brush(StudioTokens.AppSurfaceHover),
                StudioTokens.Brush(StudioTokens.AppBorderControl),
                StudioTokens.Brush(StudioTokens.AppBorderControlHover));
            switchModeBtn.Child = new TextBlock
            {
                Text = "Сменить режим",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary),
                VerticalAlignment = VerticalAlignment.Center
            };
            switchModeBtn.Clicked += delegate
            {
                RememberExternalWindowSafe();
                HideQuickGuide();
                ShowModePopover();
            };
            leftActions.Children.Add(switchModeBtn);

            _quickGuideResetPosBtn = new MinimalButton(30, 15, new Thickness(11, 0, 11, 0))
            {
                ToolTip = "Вернуть панель вниз по центру экрана",
                Visibility = Visibility.Collapsed
            };
            _quickGuideResetPosBtn.SetAccessibleName("Сбросить позицию");
            _quickGuideResetPosBtn.SetPalette(
                StudioTokens.Brush(StudioTokens.AppSurfaceSubtle),
                StudioTokens.Brush(StudioTokens.AppSurfaceHover),
                StudioTokens.Brush(StudioTokens.AppBorderControl),
                StudioTokens.Brush(StudioTokens.AppBorderControlHover));
            _quickGuideResetPosBtn.Child = new TextBlock
            {
                Text = "Сбросить позицию",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary),
                VerticalAlignment = VerticalAlignment.Center
            };
            _quickGuideResetPosBtn.Clicked += delegate
            {
                RememberExternalWindowSafe();
                HideQuickGuide();
                if (ResetPositionRequested != null) ResetPositionRequested();
            };
            leftActions.Children.Add(_quickGuideResetPosBtn);
            Grid.SetColumn(leftActions, 0);
            footerGrid.Children.Add(leftActions);

            var okBtn = new MinimalButton(30, 15, new Thickness(16, 0, 16, 0))
            {
                ToolTip = "Закрыть шпаргалку"
            };
            okBtn.SetAccessibleName("Понятно");
            okBtn.SetPalette(
                StudioTokens.Brush(StudioTokens.EmeraldFill),
                StudioTokens.Brush(StudioTokens.EmeraldHover),
                StudioTokens.Brush(StudioTokens.EmeraldFill),
                StudioTokens.Brush(StudioTokens.EmeraldHover));
            okBtn.Child = new TextBlock
            {
                Text = "Понятно",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.EmeraldInkDark),
                VerticalAlignment = VerticalAlignment.Center
            };
            okBtn.Clicked += delegate
            {
                DismissQuickGuide(true);
            };
            Grid.SetColumn(okBtn, 1);
            footerGrid.Children.Add(okBtn);

            body.Children.Add(footerGrid);

            shell.Children.Add(body);
            shell.Children.Add(topSpec);
            _quickGuideCard.Child = shell;
            _quickGuideOuterRim.Child = _quickGuideCard;

            _quickGuideBuilt = true;
            RefreshQuickGuideContent();
            UpdateDualSurfaceOrder();
        }

        private static Grid BuildQuickGuideStepRow(string num, string heading, out TextBlock bodyBlock)
        {
            var row = new Grid
            {
                Margin = new Thickness(0, 0, 0, 8)
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var badge = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Background = StudioTokens.Brush(StudioTokens.WakeTealSurface),
                BorderBrush = StudioTokens.Brush(StudioTokens.WakeTealBorder),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 1, 9, 0)
            };
            badge.Child = new TextBlock
            {
                Text = num,
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.WakeTealBright),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(badge, 0);
            row.Children.Add(badge);

            var textStack = new StackPanel { Orientation = Orientation.Vertical };
            textStack.Children.Add(new TextBlock
            {
                Text = heading,
                FontFamily = StudioTokens.UiFont,
                FontSize = 13.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary)
            });

            bodyBlock = new TextBlock
            {
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            };
            textStack.Children.Add(bodyBlock);
            Grid.SetColumn(textStack, 1);
            row.Children.Add(textStack);

            return row;
        }

        private MinimalButton BuildQuickGuideChip(string exampleCommand)
        {
            var chip = new MinimalButton(30, 15, new Thickness(12, 0, 12, 0))
            {
                Margin = new Thickness(0, 0, 6, 6),
                ToolTip = "Выполнить: «" + exampleCommand + "»"
            };
            chip.SetAccessibleName(exampleCommand);
            chip.SetPalette(
                StudioTokens.Brush(StudioTokens.AppSurfaceSubtle),
                StudioTokens.Brush(StudioTokens.AppSurfaceHover),
                StudioTokens.Brush(StudioTokens.AppBorderControl),
                StudioTokens.Brush(StudioTokens.EmeraldBorder));
            chip.Child = new TextBlock
            {
                Text = exampleCommand,
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                VerticalAlignment = VerticalAlignment.Center
            };
            string cmd = exampleCommand;
            chip.Clicked += delegate
            {
                RememberExternalWindowSafe();
                DismissQuickGuide(_quickGuideIsFirstRun);
                if (CommandSubmitted != null) CommandSubmitted(cmd);
            };
            return chip;
        }

        private void RefreshQuickGuideContent()
        {
            if (!_quickGuideBuilt) return;

            if (_quickGuideVoiceText != null)
            {
                if (IsWakeWordMode())
                {
                    _quickGuideVoiceText.Text =
                        "Скажите «Скайдайв, открой Telegram». После ответа диалог держится ещё " +
                        _dialogTimeoutSeconds + "\u00A0с, повторять слово не нужно.";
                }
                else if (IsPushToTalkMode())
                {
                    _quickGuideVoiceText.Text =
                        "Нажмите " + _hotkeyLabel + " или кнопку микрофона, скажите команду и нажмите снова.";
                }
                else
                {
                    _quickGuideVoiceText.Text =
                        "Говорите команду сразу вслух. Переключиться на слово «Скайдайв» можно одним нажатием.";
                }
            }

            if (_quickGuideTextStepText != null)
            {
                _quickGuideTextStepText.Text =
                    "Нажмите кнопку клавиатуры на панели или " + _typeHotkeyLabel + ", чтобы написать команду.";
            }

            UpdateResetPositionButtonsVisibility();
        }

        private void ToggleQuickGuide()
        {
            if (_quickGuideVisible)
            {
                DismissQuickGuide(_quickGuideIsFirstRun);
            }
            else
            {
                ShowQuickGuide(false);
            }
        }

        public void ShowQuickGuide(bool isFirstRun)
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate { ShowQuickGuide(isFirstRun); }));
                }
                catch { }
                return;
            }

            if (_isClosed) return;
            EnsureQuickGuideBuilt();

            if (_modePopoverVisible)
            {
                HideModePopover();
            }

            _quickGuideIsFirstRun = isFirstRun;
            RefreshQuickGuideContent();
            _quickGuideVisible = true;
            UpdateDualSurfaceOrder();
            _quickGuideOuterRim.Visibility = Visibility.Visible;

            if (!_qaRenderMode)
            {
                if (!IsVisible) ShowAtPreferredAnchor(false);
                ApplyWindowExStyles();
                UpdateAltBypassTimer();
            }
        }

        public void HideQuickGuide()
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                try
                {
                    Dispatcher.BeginInvoke(new Action(HideQuickGuide));
                }
                catch { }
                return;
            }

            _quickGuideVisible = false;
            _quickGuideIsFirstRun = false;
            if (_quickGuideBuilt && _quickGuideOuterRim != null)
            {
                _quickGuideOuterRim.Visibility = Visibility.Collapsed;
            }
            ApplyWindowExStyles();
            UpdateAltBypassTimer();
        }

        private void DismissQuickGuide(bool fireOnboardingDismissed)
        {
            HideQuickGuide();
            if (fireOnboardingDismissed && OnboardingDismissed != null)
            {
                OnboardingDismissed();
            }
        }

        public void SetActiveMicDeviceName(string deviceName)
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                string capName = deviceName;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate { SetActiveMicDeviceName(capName); }));
                }
                catch { }
                return;
            }

            _activeMicDeviceName = (deviceName ?? "").Trim();
            if (_modePopoverBuilt && _modePopoverMicText != null)
            {
                _modePopoverMicText.Text = FormatActiveMicSubtitle();
            }
        }

        public void SetDialogTimeoutSeconds(int seconds)
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate { SetDialogTimeoutSeconds(seconds); }));
                }
                catch { }
                return;
            }

            int clamped = seconds;
            if (clamped < 10) clamped = 10;
            else if (clamped > 60) clamped = 60;

            if (_dialogTimeoutSeconds == clamped) return;
            _dialogTimeoutSeconds = clamped;

            RefreshModePopoverContent();
            RefreshQuickGuideContent();
            RefreshMicTooltips();
            if (_stateInitialized)
            {
                ApplyTimedStatusLabels();
            }
        }

        internal static bool ContainsLegacyRecognizingLabel(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.IndexOf("\u0440\u0430\u0441\u043F\u043E\u0437\u043D\u0430\u044E", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public void SetLivePartialTranscript(string partialText)
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                string capPartial = partialText;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate { SetLivePartialTranscript(capPartial); }));
                }
                catch { }
                return;
            }

            if (_isClosed) return;

            string clean = SanitizeInlineLiveText(partialText, 120, true);
            if (clean.Length == 0 || ContainsLegacyRecognizingLabel(clean))
            {
                ClearLivePartialTranscriptInternal(true);
                return;
            }

            if (_calmHintActive)
            {
                _calmHintActive = false;
                _calmHintText = "";
                if (_calmHintTimer != null) _calmHintTimer.Stop();
            }

            _livePartialText = clean;
            _livePartialActive = true;

            if (!_qaRenderMode && _livePartialTimer != null)
            {
                _livePartialTimer.Stop();
                _livePartialTimer.Interval = TimeSpan.FromMilliseconds(LivePartialAutoClearMs);
                _livePartialTimer.Start();
            }

            ApplyLivePartialAndBadgeLayout();
        }

        public void ShowSteeringPulse(string steeringText)
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                string capSteer = steeringText;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate { ShowSteeringPulse(capSteer); }));
                }
                catch { }
                return;
            }

            if (_isClosed) return;

            string fullClean = SanitizeInlineLiveText(steeringText, 1200, false);
            if (ContainsLegacyRecognizingLabel(fullClean))
            {
                fullClean = "";
            }

            string shortText = TruncateCompactLabel(fullClean, 42);
            _steeringPulseText = shortText.Length > 0 ? ("Учёл: " + shortText) : "Учёл правку";
            _steeringPulseActive = true;

            if (_richActivityActive && fullClean.Length > 0)
            {
                _richLatestSteering = fullClean;
                RefreshContextActivityCardVisual();
            }

            if (_calmHintActive)
            {
                _calmHintActive = false;
                _calmHintText = "";
                if (_calmHintTimer != null) _calmHintTimer.Stop();
            }
            if (_livePartialActive)
            {
                _livePartialActive = false;
                _livePartialText = "";
                if (_livePartialTimer != null) _livePartialTimer.Stop();
            }

            ApplyLivePartialAndBadgeLayout();

            if (!_qaRenderMode && _steeringPulseTimer != null)
            {
                _steeringPulseTimer.Stop();
                _steeringPulseTimer.Interval = TimeSpan.FromMilliseconds(SteeringPulseMs);
                _steeringPulseTimer.Start();
            }
        }

        public void SetRecognizingPulse(bool active)
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate { SetRecognizingPulse(active); }));
                }
                catch { }
                return;
            }

            if (_isClosed) return;
            if (_recognizingPulseActive == active) return;

            _recognizingPulseActive = active;
            if (_stateInitialized)
            {
                ApplyStateVisualsInternal(_currentState, false);
            }
            else if (!_qaRenderMode)
            {
                UpdatePulsePlayback();
            }

            if (_qaRenderMode && _qaRoot != null)
            {
                _qaRoot.InvalidateMeasure();
                _qaRoot.InvalidateVisual();
                if (VisualTreeHelper.GetParent(_qaRoot) != null)
                {
                    _qaRoot.UpdateLayout();
                }
            }
        }

        public void ShowCalmUnheardHint(string hintText)
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                string capHint = hintText;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate { ShowCalmUnheardHint(capHint); }));
                }
                catch { }
                return;
            }

            if (_isClosed) return;

            string clean = (hintText ?? "").Trim();
            if (clean.Length == 0 || ContainsLegacyRecognizingLabel(clean))
            {
                clean = "Не расслышал\u00A0— повторите";
            }
            else if (clean.IndexOf("\u0020\u2014 ", StringComparison.Ordinal) >= 0)
            {
                clean = clean.Replace("\u0020\u2014 ", "\u00A0— ");
            }

            _calmHintText = clean;
            _calmHintActive = true;
            ApplySecondaryBadgeVisual();

            if (!_qaRenderMode && _calmHintTimer != null)
            {
                _calmHintTimer.Stop();
                _calmHintTimer.Interval = TimeSpan.FromMilliseconds(2500);
                _calmHintTimer.Start();
            }
        }

        private void ClearCalmUnheardHint()
        {
            if (_calmHintTimer != null)
            {
                _calmHintTimer.Stop();
            }
            if (!_calmHintActive && string.IsNullOrEmpty(_calmHintText))
            {
                return;
            }
            _calmHintActive = false;
            _calmHintText = "";
            ApplySecondaryBadgeVisual();
        }

        private void ClearSteeringPulseInternal(bool refreshVisuals)
        {
            if (_steeringPulseTimer != null)
            {
                _steeringPulseTimer.Stop();
            }
            if (!_steeringPulseActive && string.IsNullOrEmpty(_steeringPulseText))
            {
                return;
            }
            _steeringPulseActive = false;
            _steeringPulseText = "";
            if (refreshVisuals)
            {
                ApplySecondaryBadgeVisual();
            }
        }

        private void ClearLivePartialTranscriptInternal(bool refreshVisuals)
        {
            if (_livePartialTimer != null)
            {
                _livePartialTimer.Stop();
            }
            if (!_livePartialActive && string.IsNullOrEmpty(_livePartialText))
            {
                return;
            }
            _livePartialActive = false;
            _livePartialText = "";
            if (refreshVisuals)
            {
                ApplyLivePartialAndBadgeLayout();
            }
        }

        private void OnCalmHintTimerTick(object sender, EventArgs e)
        {
            ClearCalmUnheardHint();
        }

        private void OnSteeringPulseTimerTick(object sender, EventArgs e)
        {
            ClearSteeringPulseInternal(true);
        }

        private void OnLivePartialTimerTick(object sender, EventArgs e)
        {
            ClearLivePartialTranscriptInternal(true);
        }

        private void ApplyLivePartialAndBadgeLayout()
        {
            if (_stateInitialized)
            {
                ApplyStateVisualsInternal(_currentState, false);
                ApplyTimedStatusLabels();
            }
            else
            {
                UpdateCompactModeButtonVisual();
            }
            ApplySecondaryBadgeVisual();
            if (_qaRenderMode && _qaRoot != null)
            {
                _qaRoot.InvalidateMeasure();
                _qaRoot.InvalidateVisual();
                if (VisualTreeHelper.GetParent(_qaRoot) != null)
                {
                    _qaRoot.UpdateLayout();
                }
            }
        }

        private void ApplySecondaryBadgeVisual()
        {
            bool hasLivePartial = _livePartialActive && !string.IsNullOrEmpty(_livePartialText);
            bool showInlinePartial = hasLivePartial &&
                (_currentState == CapsuleState.Listening || _currentState == CapsuleState.Standby);
            bool showBusyPartialBadge = hasLivePartial && !showInlinePartial && !_steeringPulseActive;
            bool hideFooterBadges =
                (_currentState == CapsuleState.Working || _currentState == CapsuleState.Retrying) &&
                (_steeringPulseActive || hasLivePartial);

            bool badgeVisible = false;
            string badgeText = "";
            System.Windows.Media.Brush bgBrush = StudioTokens.Brush(StudioTokens.CalmHintSurface);
            System.Windows.Media.Brush borderBrush = StudioTokens.Brush(StudioTokens.CalmHintBorder);
            System.Windows.Media.Brush inkBrush = StudioTokens.Brush(StudioTokens.CalmHintInk);

            if (_steeringPulseActive && !string.IsNullOrEmpty(_steeringPulseText))
            {
                badgeVisible = true;
                badgeText = _steeringPulseText;
                bgBrush = StudioTokens.Brush(StudioTokens.EmeraldSurface);
                borderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder);
                inkBrush = StudioTokens.Brush(StudioTokens.DialogCyanDot);
            }
            else if (showBusyPartialBadge)
            {
                badgeVisible = true;
                badgeText = "«" + TruncateCompactLabelTail(_livePartialText, 36) + "»";
                bgBrush = StudioTokens.Brush(StudioTokens.SkySurface);
                borderBrush = StudioTokens.Brush(StudioTokens.SkyBorder);
                inkBrush = StudioTokens.Brush(StudioTokens.SkyBright);
            }
            else if (_calmHintActive && !string.IsNullOrEmpty(_calmHintText))
            {
                badgeVisible = true;
                badgeText = _calmHintText;
                bgBrush = StudioTokens.Brush(StudioTokens.CalmHintSurface);
                borderBrush = StudioTokens.Brush(StudioTokens.CalmHintBorder);
                inkBrush = StudioTokens.Brush(StudioTokens.CalmHintInk);
            }

            if (_compactCalmHintBadge != null && _compactCalmHintText != null)
            {
                _compactCalmHintBadge.Background = bgBrush;
                _compactCalmHintBadge.BorderBrush = borderBrush;
                _compactCalmHintText.Foreground = inkBrush;
                _compactCalmHintText.Text = badgeText;
                _compactCalmHintBadge.Visibility = badgeVisible ? Visibility.Visible : Visibility.Collapsed;
            }
            if (_compactStatusText != null)
            {
                _compactStatusText.MaxWidth = showInlinePartial ? 235.0 : 178.0;
            }
            if (_compactShell != null)
            {
                _compactShell.MaxWidth = badgeVisible ? 560.0 : (showInlinePartial ? 430.0 : 368.0);
            }
            if (_expandedBuilt)
            {
                if (_footerBadgesPanel != null)
                {
                    _footerBadgesPanel.Visibility = hideFooterBadges ? Visibility.Collapsed : Visibility.Visible;
                }
                if (_footerStatusHost != null)
                {
                    _footerStatusHost.Margin = hideFooterBadges ? new Thickness(0) : new Thickness(0, 0, 10, 0);
                }
                if (_expandedCalmHintBadge != null && _expandedCalmHintText != null)
                {
                    _expandedCalmHintBadge.Background = bgBrush;
                    _expandedCalmHintBadge.BorderBrush = borderBrush;
                    _expandedCalmHintText.Foreground = inkBrush;
                    _expandedCalmHintText.Text = badgeText;
                    _expandedCalmHintBadge.Margin = badgeVisible ? new Thickness(8, 0, 0, 0) : new Thickness(0);
                    _expandedCalmHintBadge.Visibility = badgeVisible ? Visibility.Visible : Visibility.Collapsed;
                }
            }
        }

        public void SetWakeDialogCountdown(int remainingSeconds)
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate { SetWakeDialogCountdown(remainingSeconds); }));
                }
                catch { }
                return;
            }

            int clamped = remainingSeconds < 0 ? 0 : remainingSeconds;
            bool prevOpen = _wakeDialogOpen;
            _wakeDialogRemainingSec = clamped;
            if (IsWakeWordMode())
            {
                _wakeDialogOpen = (clamped > 0);
            }

            if (_stateInitialized && _currentState == CapsuleState.Listening && IsWakeWordMode())
            {
                if (prevOpen != _wakeDialogOpen)
                {
                    ApplyStateVisualsInternal(CapsuleState.Listening, false);
                    RefreshMicTooltips();
                }
                ApplyTimedStatusLabels();
            }
        }

        public void SetAnchorPresetHint(string anchorPreset)
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                string capPreset = anchorPreset;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate { SetAnchorPresetHint(capPreset); }));
                }
                catch { }
                return;
            }

            _anchorPreset = NormalizeAnchorPreset(anchorPreset);
            UpdateResetPositionButtonsVisibility();
        }

        private void UpdateResetPositionButtonsVisibility()
        {
            bool isCustom = string.Equals(_anchorPreset, UserSettings.AnchorCustom, StringComparison.OrdinalIgnoreCase);
            Visibility vis = isCustom ? Visibility.Visible : Visibility.Collapsed;
            if (_modePopoverBuilt && _modePopoverResetPosBtn != null)
            {
                _modePopoverResetPosBtn.Visibility = vis;
            }
            if (_quickGuideBuilt && _quickGuideResetPosBtn != null)
            {
                _quickGuideResetPosBtn.Visibility = vis;
            }
        }

        private void UpdateHotkeyBadgesVisual()
        {
            if (_expandedBuilt)
            {
                if (_hotkeyBadge != null) _hotkeyBadge.Text = ShortHotkey(_hotkeyLabel);
                if (_typeHotkeyBadge != null) _typeHotkeyBadge.Text = ShortHotkey(_typeHotkeyLabel);
            }
            if (_compactTypeBtn != null)
            {
                _compactTypeBtn.ToolTip = "Написать команду текстом (" + _typeHotkeyLabel + ")";
            }
        }

        private void UpdateCompactModeButtonVisual()
        {
            if (_compactModeBtn == null || _compactModeChevron == null) return;

            bool busy = (_currentState == CapsuleState.Working || _currentState == CapsuleState.Retrying);
            bool inlinePartial = _livePartialActive &&
                (_currentState == CapsuleState.Listening || _currentState == CapsuleState.Standby);
            _compactModeChevron.Visibility = (busy || inlinePartial) ? Visibility.Collapsed : Visibility.Visible;

            if (_modePopoverVisible)
            {
                _compactModeBtn.SetPalette(
                    StudioTokens.Brush(StudioTokens.AppSurfaceBg),
                    StudioTokens.Brush(StudioTokens.AppSurfaceHover),
                    StudioTokens.Brush(StudioTokens.AppBorderControl),
                    StudioTokens.Brush(StudioTokens.AppBorderControlHover));
                _compactModeChevron.Stroke = StudioTokens.Brush(StudioTokens.AppInkPrimary);
            }
            else if (_currentState == CapsuleState.Listening && IsWakeWordMode() && _wakeDialogOpen)
            {
                _compactModeBtn.SetPalette(
                    StudioTokens.Brush(StudioTokens.EmeraldSurface),
                    StudioTokens.Brush(StudioTokens.WakeTealSurfaceHover),
                    StudioTokens.Brush(StudioTokens.EmeraldBorder),
                    StudioTokens.Brush(StudioTokens.DialogCyanDot));
                _compactModeChevron.Stroke = StudioTokens.Brush(StudioTokens.DialogCyanDot);
            }
            else
            {
                _compactModeBtn.SetPalette(
                    System.Windows.Media.Brushes.Transparent,
                    StudioTokens.Brush(StudioTokens.AppSurfaceHover),
                    System.Windows.Media.Brushes.Transparent,
                    StudioTokens.Brush(StudioTokens.AppBorderHairline));
                _compactModeChevron.Stroke = StudioTokens.Brush(StudioTokens.AppInkMuted);
            }
        }

        // =========================================================================
        // WINDOW LIFECYCLE, HOTKEYS, FOCUS AUTOMATON & DPI/WORKAREA
        // =========================================================================
        private void OnSourceInitialized(object sender, EventArgs e)
        {
            var helper = new WindowInteropHelper(this);
            IntPtr h = helper.Handle;
            Interlocked.Exchange(ref _hwndRaw, h.ToInt64());

            _hwndSource = HwndSource.FromHwnd(h);
            if (_hwndSource != null && !_hookAdded)
            {
                _hwndSource.AddHook(WndProc);
                _hookAdded = true;
            }

            ApplyWindowExStyles();
            ApplyDisplayAffinity();
            RegisterConfiguredHotkey();
        }

        private void CleanupOnRealClose()
        {
            _isClosed = true;
            ResolveActiveConfirmation(false);
            StopAllTimersAndAnimations();
            UnregisterGlobalHotkey();

            if (_hwndSource != null && _hookAdded)
            {
                try { _hwndSource.RemoveHook(WndProc); } catch { }
                _hookAdded = false;
                _hwndSource = null;
            }

            if (_displayEventsHooked)
            {
                try { SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
                _displayEventsHooked = false;
            }
        }

        public bool IsNonActivatingStyleActive()
        {
            IntPtr h = WindowHandle;
            if (h == IntPtr.Zero) return false;
            try
            {
                long ex = NativeMethods.GetWindowExStyle(h).ToInt64();
                return (ex & NativeMethods.WS_EX_NOACTIVATE) != 0;
            }
            catch
            {
                return false;
            }
        }

        public void ApplySettings(
            bool compactMode,
            string anchorPreset,
            double customLeft,
            double customTop,
            bool clickThroughIdle,
            bool excludeFromCapture,
            uint hkMods,
            uint hkVk,
            int answerAutoHideSec)
        {
            ApplySettings(
                compactMode,
                anchorPreset,
                customLeft,
                customTop,
                clickThroughIdle,
                excludeFromCapture,
                hkMods,
                hkVk,
                _typeHotkeyMods,
                _typeHotkeyVk,
                answerAutoHideSec,
                _listeningMode);
        }

        public void ApplySettings(
            bool compactMode,
            string anchorPreset,
            double customLeft,
            double customTop,
            bool clickThroughIdle,
            bool excludeFromCapture,
            uint hkMods,
            uint hkVk,
            uint typeHkMods,
            uint typeHkVk,
            int answerAutoHideSec,
            string listeningMode)
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                string capAnchor = anchorPreset;
                string capMode = listeningMode;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        ApplySettings(
                            compactMode, capAnchor, customLeft, customTop,
                            clickThroughIdle, excludeFromCapture,
                            hkMods, hkVk, typeHkMods, typeHkVk,
                            answerAutoHideSec, capMode);
                    }));
                }
                catch { }
                return;
            }

            string prevPreset = _anchorPreset;
            double prevCustomLeft = _customLeft;
            double prevCustomTop = _customTop;

            _compactMode = compactMode;
            _anchorPreset = NormalizeAnchorPreset(anchorPreset);
            _customLeft = double.IsInfinity(customLeft) ? double.NaN : customLeft;
            _customTop = double.IsInfinity(customTop) ? double.NaN : customTop;
            _clickThroughIdle = clickThroughIdle;
            _excludeFromCapture = excludeFromCapture;
            _answerAutoHideSeconds = (answerAutoHideSec <= 0)
                ? 0.0
                : Math.Max(4.0, Math.Min(120.0, (double)answerAutoHideSec));

            string normMode = NormalizeListeningMode(listeningMode);
            bool modeChanged = !string.Equals(_listeningMode, normMode, StringComparison.Ordinal);
            _listeningMode = normMode;
            if (!IsWakeWordMode())
            {
                _wakeDialogOpen = false;
                _wakeDialogRemainingSec = 0;
            }

            if (string.Equals(_anchorPreset, "Custom", StringComparison.OrdinalIgnoreCase) &&
                !double.IsNaN(_customLeft) && !double.IsNaN(_customTop))
            {
                bool customCoordsChanged =
                    !_customAnchorInitialized ||
                    !string.Equals(prevPreset, "Custom", StringComparison.OrdinalIgnoreCase) ||
                    double.IsNaN(prevCustomLeft) || double.IsNaN(prevCustomTop) ||
                    Math.Abs(_customLeft - prevCustomLeft) > 0.5 ||
                    Math.Abs(_customTop - prevCustomTop) > 0.5;
                if (customCoordsChanged)
                {
                    InitializeCustomAnchorFromSavedTopLeft(_customLeft, _customTop);
                }
            }
            else
            {
                _customAnchorInitialized = false;
                _customAnchorCenterX = double.NaN;
                _customAnchorEdgeY = double.NaN;
            }

            bool hotkeyChanged = false;
            if (hkVk != 0u && (_hotkeyMods != hkMods || _hotkeyVk != hkVk))
            {
                _hotkeyMods = hkMods;
                _hotkeyVk = hkVk;
                hotkeyChanged = true;
            }

            if (typeHkVk != 0u && (_typeHotkeyMods != typeHkMods || _typeHotkeyVk != typeHkVk))
            {
                _typeHotkeyMods = typeHkMods;
                _typeHotkeyVk = typeHkVk;
                hotkeyChanged = true;
            }

            if (!compactMode)
            {
                EnsureExpandedSurfaceBuilt();
            }

            if (_qaRenderMode)
            {
                _hotkeyLabel = FormatHotkeyLabel(_hotkeyMods, _hotkeyVk);
                _typeHotkeyLabel = FormatHotkeyLabel(_typeHotkeyMods, _typeHotkeyVk);
                UpdateHotkeyBadgesVisual();
                _isExpanded = !compactMode;
                ApplyCompactVisual();
                UpdateDualSurfaceOrder();
                ApplyState(_currentState, _baseStatusDetail);
                RefreshModePopoverContent();
                RefreshQuickGuideContent();
                return;
            }

            IntPtr h = CurrentHwnd;
            if (h != IntPtr.Zero)
            {
                if (hotkeyChanged || !_hotkeyRegistered || !_typeHotkeyRegistered)
                {
                    RegisterConfiguredHotkey();
                }
                ApplyDisplayAffinity();
            }
            else
            {
                _hotkeyLabel = FormatHotkeyLabel(_hotkeyMods, _hotkeyVk);
                _typeHotkeyLabel = FormatHotkeyLabel(_typeHotkeyMods, _typeHotkeyVk);
                UpdateHotkeyBadgesVisual();
            }

            bool keepExpandedForTyping = (_expandedBuilt && _input != null && (_input.IsKeyboardFocusWithin || !string.IsNullOrWhiteSpace(_input.Text)));
            if (!keepExpandedForTyping)
            {
                _isExpanded = !_compactMode;
                if (_isExpanded) EnsureExpandedSurfaceBuilt();
                ApplyCompactVisual();
            }

            UpdateDualSurfaceOrder();
            ApplyWindowExStyles();
            UpdateAltBypassTimer();
            UpdateResetPositionButtonsVisibility();

            if ((modeChanged || hotkeyChanged) && _stateInitialized)
            {
                ApplyStateVisualsInternal(_currentState, false);
                ApplyTimedStatusLabels();
            }
            RefreshMicTooltips();
            RefreshModePopoverContent();
            RefreshQuickGuideContent();

            if (_positionedOnce)
            {
                RepositionToAnchor();
            }
        }

        public void SetWakeDialogHint(bool dialogOpen)
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate { SetWakeDialogHint(dialogOpen); }));
                }
                catch { }
                return;
            }

            if (!dialogOpen)
            {
                _wakeDialogRemainingSec = 0;
            }
            if (_wakeDialogOpen == dialogOpen) return;
            _wakeDialogOpen = dialogOpen;

            if (_stateInitialized && _currentState == CapsuleState.Listening && IsWakeWordMode())
            {
                ApplyStateVisualsInternal(CapsuleState.Listening, false);
                RefreshMicTooltips();
                ApplyTimedStatusLabels();
            }
        }

        public void SetCompactExpanded(bool expanded, bool focusInput)
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate { SetCompactExpanded(expanded, focusInput); }));
                }
                catch { }
                return;
            }

            if (expanded)
            {
                if (_modePopoverVisible) HideModePopover();
                EnsureExpandedSurfaceBuilt();
            }

            _isExpanded = expanded;
            ApplyCompactVisual();

            if (_qaRenderMode) return;

            if (expanded && focusInput)
            {
                if (!IsVisible) ShowAtPreferredAnchor(false);
                ActivateAndFocusInputAsync(false);
            }
            else
            {
                if (!expanded)
                {
                    bool answerFocused = (_answerBuilt && _answerTextBox != null && _answerTextBox.IsKeyboardFocusWithin);
                    bool hadInputFocus = (_expandedBuilt && _input != null && _input.IsKeyboardFocusWithin);
                    if (!answerFocused)
                    {
                        _tempActivatedForText = false;
                    }
                    if (hadInputFocus)
                    {
                        Keyboard.ClearFocus();
                        RestoreExternalFocusSafe();
                    }
                }
                ApplyWindowExStyles();
                UpdateAltBypassTimer();
            }
        }

        public void FocusInputWithText(string text, bool selectAll)
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                string capText = text;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate { FocusInputWithText(capText, selectAll); }));
                }
                catch { }
                return;
            }

            if (_modePopoverVisible) HideModePopover();
            EnsureExpandedSurfaceBuilt();
            string val = text ?? "";

            _suppressDraftReset = true;
            try
            {
                _input.Text = val;
            }
            finally
            {
                _suppressDraftReset = false;
            }

            bool hasText = !string.IsNullOrEmpty(val);
            _placeholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
            UpdateSendButtonVisual(hasText);

            _isExpanded = true;
            ApplyCompactVisual();

            if (_qaRenderMode) return;

            if (!IsVisible) ShowAtPreferredAnchor(false);
            ActivateAndFocusInputAsync(selectAll);
        }

        public bool PromptHighRiskConfirmationSync(string title, string detail, int timeoutMs)
        {
            if (_qaRenderMode || _isClosed) return false;
            if (Dispatcher == null || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return false;
            // Never deadlock the UI thread!
            if (Dispatcher.CheckAccess()) return false;

            int clampedTimeout = timeoutMs <= 0 ? 20000 : Math.Max(3000, Math.Min(60000, timeoutMs));

            lock (_confirmCallGate)
            {
                if (_isClosed) return false;
                var req = new ConfirmRequest();
                req.DeadlineTickMs = NativeMethods.GetTickCount64() + (ulong)clampedTimeout;

                try
                {
                    Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(delegate
                    {
                        ShowConfirmCardOnUi(req, title, detail, clampedTimeout);
                    }));
                }
                catch
                {
                    req.DisposeSafe();
                    return false;
                }

                bool approved = req.Wait(clampedTimeout + 600);

                try
                {
                    if (!_isClosed && !Dispatcher.HasShutdownStarted)
                    {
                        Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(delegate
                        {
                            if (object.ReferenceEquals(_activeConfirmRequest, req))
                            {
                                HideConfirmCardOnUi();
                            }
                        }));
                    }
                }
                catch { }

                req.DisposeSafe();
                return approved;
            }
        }

        private void ShowConfirmCardOnUi(ConfirmRequest req, string title, string detail, int timeoutMs)
        {
            if (_isClosed)
            {
                req.Resolve(false);
                return;
            }

            if (_activeConfirmRequest != null && !object.ReferenceEquals(_activeConfirmRequest, req))
            {
                _activeConfirmRequest.Resolve(false);
            }

            EnsureConfirmSurfaceBuilt();

            _activeConfirmRequest = req;
            _confirmVisible = true;

            _confirmTitleText.Text = string.IsNullOrEmpty(title)
                ? "Подтвердите важное действие"
                : title.Trim();

            string preview = (detail ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            if (preview.Length > 320)
            {
                preview = preview.Substring(0, 317) + "…";
            }
            _confirmDetailText.Text = string.IsNullOrEmpty(preview) ? "(пустая команда)" : preview;

            int sec = Math.Max(1, (timeoutMs + 999) / 1000);
            _confirmCountdownText.Text = "Автоотмена через " + sec + " с";

            UpdateDualSurfaceOrder();
            _confirmOuterRim.Visibility = Visibility.Visible;

            if (!IsVisible)
            {
                ShowAtPreferredAnchor(false);
            }

            ApplyWindowExStyles();
            UpdateAltBypassTimer();

            if (_confirmCountdownTimer != null)
            {
                _confirmCountdownTimer.Stop();
                _confirmCountdownTimer.Start();
            }
        }

        private void OnConfirmCountdownTimerTick(object sender, EventArgs e)
        {
            ConfirmRequest req = _activeConfirmRequest;
            if (req == null || !_confirmVisible)
            {
                if (_confirmCountdownTimer != null) _confirmCountdownTimer.Stop();
                return;
            }

            ulong now = NativeMethods.GetTickCount64();
            if (now >= req.DeadlineTickMs)
            {
                ResolveActiveConfirmation(false);
                return;
            }

            ulong remMs = req.DeadlineTickMs - now;
            int remSec = (int)((remMs + 999UL) / 1000UL);
            if (remSec < 1) remSec = 1;
            if (_confirmCountdownText != null)
            {
                _confirmCountdownText.Text = "Автоотмена через " + remSec + " с";
            }
        }

        private void ResolveActiveConfirmation(bool approved)
        {
            ConfirmRequest req = _activeConfirmRequest;
            if (req != null)
            {
                req.Resolve(approved);
            }
            HideConfirmCardOnUi();
        }

        private void HideConfirmCardOnUi()
        {
            if (_confirmCountdownTimer != null) _confirmCountdownTimer.Stop();
            _activeConfirmRequest = null;
            _confirmVisible = false;
            if (_confirmBuilt && _confirmOuterRim != null)
            {
                _confirmOuterRim.Visibility = Visibility.Collapsed;
            }
            ApplyWindowExStyles();
            UpdateAltBypassTimer();
        }

        private void PrepareForInteractiveActivation()
        {
            if (_qaRenderMode) return;
            _tempActivatedForText = true;
            IntPtr h = CurrentHwnd;
            if (h != IntPtr.Zero)
            {
                try
                {
                    long ex = NativeMethods.GetWindowExStyle(h).ToInt64();
                    ex &= ~((long)NativeMethods.WS_EX_NOACTIVATE);
                    ex &= ~((long)NativeMethods.WS_EX_TRANSPARENT);
                    ex |= NativeMethods.WS_EX_TOOLWINDOW;
                    NativeMethods.SetWindowExStyle(h, new IntPtr(ex));
                }
                catch { }
            }
            Opacity = 1.0;
        }

        private void ActivateAndFocusInputAsync(bool selectAll)
        {
            if (_qaRenderMode || _isClosed) return;
            EnsureExpandedSurfaceBuilt();
            PrepareForInteractiveActivation();

            IntPtr h = WindowHandle;
            if (h != IntPtr.Zero)
            {
                try { NativeMethods.TryActivateWindowReliable(h); } catch { }
            }
            try { Activate(); } catch { }

            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate
            {
                if (_isClosed || !_isExpanded || _input == null) return;
                try
                {
                    IntPtr cur = CurrentHwnd;
                    if (cur != IntPtr.Zero) NativeMethods.TryActivateWindowReliable(cur);
                    Activate();
                    Keyboard.Focus(_input);
                    if (selectAll)
                    {
                        _input.SelectAll();
                    }
                    else
                    {
                        _input.CaretIndex = (_input.Text ?? "").Length;
                    }
                }
                catch { }
            }));
        }

        private void OnWindowDeactivated(object sender, EventArgs e)
        {
            if (_qaRenderMode || _isClosed) return;

            if (_modePopoverVisible)
            {
                HideModePopover();
            }

            _tempActivatedForText = false;
            ApplyWindowExStyles();

            if (_compactMode &&
                _isExpanded &&
                _expandedBuilt &&
                _input != null &&
                string.IsNullOrWhiteSpace(_input.Text) &&
                !IsAnyContextMenuOpen())
            {
                SetCompactExpanded(false, false);
            }
            else
            {
                UpdateAltBypassTimer();
            }
        }

        private bool IsAnyContextMenuOpen()
        {
            if (_expandedBuilt && _input != null && _input.ContextMenu != null && _input.ContextMenu.IsOpen)
            {
                return true;
            }
            if (_answerBuilt && _answerTextBox != null && _answerTextBox.ContextMenu != null && _answerTextBox.ContextMenu.IsOpen)
            {
                return true;
            }
            return false;
        }

        private void ApplyCompactVisual()
        {
            if (_expandedBuilt && _capsuleOuterRim != null)
            {
                _capsuleOuterRim.Visibility = _isExpanded ? Visibility.Visible : Visibility.Collapsed;
            }
            _compactOuterRim.Visibility = _isExpanded ? Visibility.Collapsed : Visibility.Visible;
            if (_expandedBuilt && _hideBtn != null)
            {
                _hideBtn.ToolTip = _compactMode ? "Свернуть в компактный режим (Esc)" : "Свернуть в трей (Esc)";
            }
        }

        private bool IsClickThroughGhostEligible()
        {
            return !_qaRenderMode &&
                   _clickThroughIdle &&
                   !_tempActivatedForText &&
                   !_isExpanded &&
                   !_answerVisible &&
                   !_confirmVisible &&
                   !_modePopoverVisible &&
                   !_quickGuideVisible &&
                   !_updatePillVisible &&
                   !_missionProgressVisible &&
                   (_currentState == CapsuleState.Listening || _currentState == CapsuleState.Standby);
        }

        private void ApplyWindowExStyles()
        {
            if (_qaRenderMode || _isClosed) return;
            IntPtr h = CurrentHwnd;
            if (h == IntPtr.Zero) return;

            try
            {
                long ex = NativeMethods.GetWindowExStyle(h).ToInt64();
                ex |= NativeMethods.WS_EX_TOOLWINDOW;

                if (_tempActivatedForText)
                {
                    ex &= ~((long)NativeMethods.WS_EX_NOACTIVATE);
                }
                else
                {
                    ex |= NativeMethods.WS_EX_NOACTIVATE;
                }

                bool altDown = false;
                if (_clickThroughIdle)
                {
                    try { altDown = NativeMethods.IsAltKeyDown(); } catch { }
                }

                bool idleGhost = IsClickThroughGhostEligible() && !_altBypassActive && !altDown;

                if (idleGhost)
                {
                    ex |= NativeMethods.WS_EX_TRANSPARENT;
                }
                else
                {
                    ex &= ~((long)NativeMethods.WS_EX_TRANSPARENT);
                }

                NativeMethods.SetWindowExStyle(h, new IntPtr(ex));
                // WCAG >= 4.8:1 even over white backgrounds when idleGhost!
                Opacity = idleGhost ? 0.80 : 1.0;
            }
            catch { }
        }

        private void UpdateAltBypassTimer()
        {
            if (_altBypassTimer == null || _qaRenderMode || _isClosed) return;

            bool shouldPoll = IsVisible && IsClickThroughGhostEligible();
            if (shouldPoll)
            {
                if (!_altBypassTimer.IsEnabled) _altBypassTimer.Start();
            }
            else
            {
                if (_altBypassTimer.IsEnabled) _altBypassTimer.Stop();
                if (_altBypassActive)
                {
                    _altBypassActive = false;
                    ApplyWindowExStyles();
                }
            }
        }

        private void OnAltBypassTimerTick(object sender, EventArgs e)
        {
            if (_isClosed || !IsVisible || !IsClickThroughGhostEligible())
            {
                UpdateAltBypassTimer();
                return;
            }

            bool altDown = false;
            try { altDown = NativeMethods.IsAltKeyDown(); } catch { }

            if (altDown)
            {
                if (!_altBypassActive)
                {
                    _altBypassActive = true;
                    ApplyWindowExStyles();
                }
            }
            else if (_altBypassActive)
            {
                // Keep clickable while pointer is interacting/dragging over the pill so it never locks mid-click
                if (!_isDragging && !IsMouseOver)
                {
                    _altBypassActive = false;
                    ApplyWindowExStyles();
                }
            }
        }

        private void ApplyDisplayAffinity()
        {
            if (_qaRenderMode || _isClosed) return;
            IntPtr h = CurrentHwnd;
            if (h == IntPtr.Zero) return;
            try
            {
                uint affinity = _excludeFromCapture ? NativeMethods.WDA_EXCLUDEFROMCAPTURE : NativeMethods.WDA_NONE;
                NativeMethods.SetWindowDisplayAffinity(h, affinity);
            }
            catch { }
        }

        private void RegisterConfiguredHotkey()
        {
            UnregisterGlobalHotkey();
            IntPtr h = CurrentHwnd;

            if (_qaRenderMode || h == IntPtr.Zero)
            {
                _hotkeyLabel = FormatHotkeyLabel(_hotkeyMods, _hotkeyVk);
                _typeHotkeyLabel = FormatHotkeyLabel(_typeHotkeyMods, _typeHotkeyVk);
                UpdateHotkeyBadgesVisual();
                return;
            }

            uint mods = _hotkeyMods;
            uint vk = _hotkeyVk != 0u ? _hotkeyVk : NativeMethods.VK_SPACE;
            uint activeVoiceMods = mods;
            uint activeVoiceVk = vk;

            if (NativeMethods.RegisterHotKey(h, HotkeyId, mods | NativeMethods.MOD_NOREPEAT, vk))
            {
                _hotkeyRegistered = true;
                _hotkeyLabel = FormatHotkeyLabel(mods, vk);
            }
            else
            {
                uint[] fbModsList = new uint[]
                {
                    NativeMethods.MOD_CONTROL | NativeMethods.MOD_SHIFT,
                    NativeMethods.MOD_ALT | NativeMethods.MOD_SHIFT,
                    NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT
                };
                uint[] fbVkList = new uint[]
                {
                    NativeMethods.VK_SPACE,
                    NativeMethods.VK_SPACE,
                    0x44u // 'D'
                };

                bool registered = false;
                for (int i = 0; i < fbModsList.Length; i++)
                {
                    if (mods == fbModsList[i] && vk == fbVkList[i]) continue;
                    if (NativeMethods.RegisterHotKey(h, HotkeyId, fbModsList[i] | NativeMethods.MOD_NOREPEAT, fbVkList[i]))
                    {
                        _hotkeyRegistered = true;
                        activeVoiceMods = fbModsList[i];
                        activeVoiceVk = fbVkList[i];
                        _hotkeyLabel = FormatHotkeyLabel(fbModsList[i], fbVkList[i]);
                        registered = true;
                        break;
                    }
                }

                if (!registered)
                {
                    _hotkeyRegistered = false;
                    _hotkeyLabel = "Трей";
                }
            }

            // Register 2nd global hotkey for direct text input (default Ctrl + Alt + K)
            uint tMods = _typeHotkeyMods != 0u ? _typeHotkeyMods : DefaultTypeHkMods;
            uint tVk = _typeHotkeyVk != 0u ? _typeHotkeyVk : DefaultTypeHkVk;

            bool typeRegistered = false;
            if (!(tMods == activeVoiceMods && tVk == activeVoiceVk) &&
                NativeMethods.RegisterHotKey(h, TypeHotkeyId, tMods | NativeMethods.MOD_NOREPEAT, tVk))
            {
                _typeHotkeyRegistered = true;
                _typeHotkeyLabel = FormatHotkeyLabel(tMods, tVk);
                typeRegistered = true;
            }
            else
            {
                uint[] typeFbMods = new uint[]
                {
                    NativeMethods.MOD_CONTROL | NativeMethods.MOD_SHIFT,
                    NativeMethods.MOD_ALT | NativeMethods.MOD_SHIFT,
                    NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT
                };
                uint[] typeFbVk = new uint[]
                {
                    0x4Bu, // 'K'
                    0x4Bu, // 'K'
                    0x54u  // 'T'
                };
                for (int i = 0; i < typeFbMods.Length; i++)
                {
                    if (typeFbMods[i] == activeVoiceMods && typeFbVk[i] == activeVoiceVk) continue;
                    if (typeFbMods[i] == tMods && typeFbVk[i] == tVk) continue;
                    if (NativeMethods.RegisterHotKey(h, TypeHotkeyId, typeFbMods[i] | NativeMethods.MOD_NOREPEAT, typeFbVk[i]))
                    {
                        _typeHotkeyRegistered = true;
                        _typeHotkeyLabel = FormatHotkeyLabel(typeFbMods[i], typeFbVk[i]);
                        typeRegistered = true;
                        break;
                    }
                }
            }

            if (!typeRegistered)
            {
                _typeHotkeyRegistered = false;
                _typeHotkeyLabel = FormatHotkeyLabel(tMods, tVk);
            }

            UpdateHotkeyBadgesVisual();
            RefreshMicTooltips();
            RefreshModePopoverContent();
            RefreshQuickGuideContent();
            if (_stateInitialized)
            {
                ApplyTimedStatusLabels();
            }
        }

        private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            UpdatePulsePlayback();
            UpdateElapsedTimer();
            UpdateAltBypassTimer();
        }

        private void UpdatePulsePlayback()
        {
            if (_qaRenderMode) return;
            // 0 FPS in passive Standby, WakeWord waiting, SmartHandsFree idle, and Error.
            // Subtle 8 FPS pulse ONLY in Working / Retrying / active WakeWord dialog / ambient recognizing pulse.
            bool activeWakeDialog = (_currentState == CapsuleState.Listening && IsWakeWordMode() && _wakeDialogOpen);
            bool shouldRun = IsVisible && (
                _currentState == CapsuleState.Working ||
                _currentState == CapsuleState.Retrying ||
                activeWakeDialog ||
                _recognizingPulseActive);
            if (shouldRun)
            {
                if (_pulseStory == null || _pulseIncludesExpanded != _expandedBuilt)
                {
                    if (_pulseStory != null && _pulseRunning)
                    {
                        try { _pulseStory.Stop(_qaRoot); } catch { }
                        _pulseRunning = false;
                    }
                    BuildPulseAnimation();
                }

                if (!_pulseRunning && _pulseStory != null)
                {
                    _pulseStory.Begin(_qaRoot, true);
                    _pulseRunning = true;
                }
            }
            else
            {
                if (_pulseStory != null && _pulseRunning)
                {
                    try { _pulseStory.Stop(_qaRoot); } catch { }
                    _pulseRunning = false;
                }
                _compactStatusHalo.Opacity = 0.0;
                if (_expandedBuilt)
                {
                    _statusHalo.Opacity = 0.0;
                    _micHaloRing.Opacity = 0.0;
                }
            }
        }

        private void UpdateElapsedTimer()
        {
            if (_elapsedTimer == null) return;
            bool shouldTick = IsVisible && (_currentState == CapsuleState.Working || _currentState == CapsuleState.Retrying);
            if (shouldTick)
            {
                if (!_elapsedTimer.IsEnabled) _elapsedTimer.Start();
            }
            else
            {
                if (_elapsedTimer.IsEnabled) _elapsedTimer.Stop();
            }
        }

        private void OnElapsedTimerTick(object sender, EventArgs e)
        {
            if (_currentState != CapsuleState.Working && _currentState != CapsuleState.Retrying)
            {
                if (_elapsedTimer != null) _elapsedTimer.Stop();
                return;
            }
            ApplyTimedStatusLabels();
        }

        private void StopAllTimersAndAnimations()
        {
            if (_answerHideTimer != null) _answerHideTimer.Stop();
            if (_copyFeedbackTimer != null) _copyFeedbackTimer.Stop();
            if (_elapsedTimer != null) _elapsedTimer.Stop();
            if (_altBypassTimer != null) _altBypassTimer.Stop();
            if (_confirmCountdownTimer != null) _confirmCountdownTimer.Stop();
            if (_popoverDismissTimer != null) _popoverDismissTimer.Stop();
            if (_calmHintTimer != null) _calmHintTimer.Stop();
            if (_steeringPulseTimer != null) _steeringPulseTimer.Stop();
            if (_livePartialTimer != null) _livePartialTimer.Stop();
            if (_pulseStory != null && _pulseRunning)
            {
                try { _pulseStory.Stop(_qaRoot); } catch { }
                _pulseRunning = false;
            }
        }

        public void UnregisterGlobalHotkey()
        {
            IntPtr h = CurrentHwnd;
            if (_hotkeyRegistered)
            {
                try
                {
                    if (h != IntPtr.Zero) NativeMethods.UnregisterHotKey(h, HotkeyId);
                }
                catch { }
                _hotkeyRegistered = false;
            }
            if (_typeHotkeyRegistered)
            {
                try
                {
                    if (h != IntPtr.Zero) NativeMethods.UnregisterHotKey(h, TypeHotkeyId);
                }
                catch { }
                _typeHotkeyRegistered = false;
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeMethods.WM_HOTKEY)
            {
                int hkId = wParam.ToInt32();
                if (hkId == HotkeyId)
                {
                    RememberExternalWindowSafe();
                    handled = true;
                    if (GlobalHotkeyPressed != null) GlobalHotkeyPressed();
                }
                else if (hkId == TypeHotkeyId)
                {
                    RememberExternalWindowSafe();
                    handled = true;
                    if (TypeHotkeyPressed != null)
                    {
                        TypeHotkeyPressed();
                    }
                    else
                    {
                        SetCompactExpanded(true, true);
                    }
                }
            }
            else if (msg == WmMouseActivate)
            {
                RememberExternalWindowSafe();
                TextBox interactiveTb = GetInteractiveTextBoxUnderCursor();
                if (interactiveTb == null)
                {
                    handled = true;
                    return new IntPtr(NativeMethods.MA_NOACTIVATE);
                }

                // Two-phase focus automaton: temporarily allow activation for _input or _answerTextBox!
                PrepareForInteractiveActivation();
                try { NativeMethods.TryActivateWindowReliable(hwnd); } catch { }
                handled = true;

                TextBox targetTb = interactiveTb;
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate
                {
                    if (_isClosed || targetTb == null || !targetTb.IsVisible) return;
                    try
                    {
                        if (!targetTb.IsKeyboardFocused)
                        {
                            Keyboard.Focus(targetTb);
                        }
                    }
                    catch { }
                }));
                return new IntPtr(NativeMethods.MA_ACTIVATE);
            }
            else if (unchecked((uint)msg) == NativeMethods.WM_DPICHANGED ||
                     unchecked((uint)msg) == NativeMethods.WM_DISPLAYCHANGE)
            {
                ScheduleDisplayReposition();
            }
            return IntPtr.Zero;
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            ScheduleDisplayReposition();
        }

        private void ScheduleDisplayReposition()
        {
            if (_qaRenderMode || _isClosed || Dispatcher == null) return;
            try
            {
                if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate
                {
                    if (_isClosed || !_positionedOnce || _isDragging) return;
                    UpdateDualSurfaceOrder();
                    RepositionToAnchor();
                }));
            }
            catch { }
        }

        private TextBox GetInteractiveTextBoxUnderCursor()
        {
            NativeMethods.POINT pt;
            if (!NativeMethods.GetCursorPos(out pt)) return null;
            var screenPt = new System.Windows.Point(pt.X, pt.Y);

            if (_isExpanded && _expandedBuilt && IsScreenPointOverElement(_input, screenPt, 6.0))
            {
                return _input;
            }
            if (_answerVisible && _answerBuilt && IsScreenPointOverElement(_answerTextBox, screenPt, 4.0))
            {
                return _answerTextBox;
            }
            return null;
        }

        private static bool IsScreenPointOverElement(FrameworkElement element, System.Windows.Point screenPt, double pad)
        {
            if (element == null || !element.IsVisible || element.ActualWidth <= 0.0 || element.ActualHeight <= 0.0)
            {
                return false;
            }
            try
            {
                System.Windows.Point local = element.PointFromScreen(screenPt);
                return local.X >= -pad && local.X <= element.ActualWidth + pad &&
                       local.Y >= -pad && local.Y <= element.ActualHeight + pad;
            }
            catch
            {
                return false;
            }
        }

        public void ShowAtPreferredAnchor(bool focusInput)
        {
            RememberExternalWindowSafe();

            if (focusInput && !_isExpanded)
            {
                EnsureExpandedSurfaceBuilt();
                _isExpanded = true;
                ApplyCompactVisual();
            }

            UpdateDualSurfaceOrder();

            if (!_positionedOnce)
            {
                RepositionToAnchor();
                _positionedOnce = true;
            }

            if (!IsVisible)
            {
                Show();
                RepositionToAnchor();
            }

            if (focusInput)
            {
                ActivateAndFocusInputAsync(false);
            }
            else
            {
                ApplyWindowExStyles();
                UpdateAltBypassTimer();
            }
        }

        private bool IsBottomAnchored()
        {
            if (string.Equals(_anchorPreset, "TopCenter", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(_anchorPreset, "TopRight", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (string.Equals(_anchorPreset, "Custom", StringComparison.OrdinalIgnoreCase))
            {
                if (_customAnchorInitialized)
                {
                    return _customBottomAnchored;
                }
                if (!double.IsNaN(_customTop))
                {
                    double estH = EstimateCapsuleOnlyHeight();
                    Rect wa = GetWorkAreaDipForDipPoint(
                        double.IsNaN(_customLeft) ? (SystemParameters.WorkArea.Left + 200.0) : (_customLeft + EstimateCapsuleOnlyWidth() * 0.5),
                        _customTop + estH * 0.5);
                    return (_customTop + estH * 0.5) >= (wa.Top + wa.Height * 0.5);
                }
            }
            return true;
        }

        private void UpdateDualSurfaceOrder()
        {
            bool bottom = IsBottomAnchored();
            Thickness cardMargin = bottom ? new Thickness(0, 0, 0, 8) : new Thickness(0, 8, 0, 0);
            Thickness updatePillMargin = bottom ? new Thickness(0, 0, 0, 6) : new Thickness(0, 6, 0, 0);

            if (_answerBuilt && _answerOuterRim != null)
            {
                _answerOuterRim.Margin = cardMargin;
            }
            if (_confirmBuilt && _confirmOuterRim != null)
            {
                _confirmOuterRim.Margin = cardMargin;
            }
            if (_quickGuideBuilt && _quickGuideOuterRim != null)
            {
                _quickGuideOuterRim.Margin = cardMargin;
            }
            if (_modePopoverBuilt && _modePopoverOuterRim != null)
            {
                _modePopoverOuterRim.Margin = cardMargin;
            }
            if (_updatePillBuilt && _updatePillOuterRim != null)
            {
                _updatePillOuterRim.Margin = updatePillMargin;
            }
            if (_missionProgressBuilt && _missionProgressOuterRim != null)
            {
                _missionProgressOuterRim.Margin = cardMargin;
            }

            var desired = new List<UIElement>(7);
            if (bottom)
            {
                if (_answerBuilt && _answerOuterRim != null) desired.Add(_answerOuterRim);
                if (_confirmBuilt && _confirmOuterRim != null) desired.Add(_confirmOuterRim);
                if (_quickGuideBuilt && _quickGuideOuterRim != null) desired.Add(_quickGuideOuterRim);
                if (_modePopoverBuilt && _modePopoverOuterRim != null) desired.Add(_modePopoverOuterRim);
                if (_updatePillBuilt && _updatePillOuterRim != null) desired.Add(_updatePillOuterRim);
                if (_missionProgressBuilt && _missionProgressOuterRim != null) desired.Add(_missionProgressOuterRim);
                desired.Add(_capsuleHost);
            }
            else
            {
                desired.Add(_capsuleHost);
                if (_missionProgressBuilt && _missionProgressOuterRim != null) desired.Add(_missionProgressOuterRim);
                if (_updatePillBuilt && _updatePillOuterRim != null) desired.Add(_updatePillOuterRim);
                if (_modePopoverBuilt && _modePopoverOuterRim != null) desired.Add(_modePopoverOuterRim);
                if (_quickGuideBuilt && _quickGuideOuterRim != null) desired.Add(_quickGuideOuterRim);
                if (_confirmBuilt && _confirmOuterRim != null) desired.Add(_confirmOuterRim);
                if (_answerBuilt && _answerOuterRim != null) desired.Add(_answerOuterRim);
            }

            if (_dualSurfaceStack.Children.Count == desired.Count)
            {
                bool same = true;
                for (int i = 0; i < desired.Count; i++)
                {
                    if (!object.ReferenceEquals(_dualSurfaceStack.Children[i], desired[i]))
                    {
                        same = false;
                        break;
                    }
                }
                if (same) return;
            }

            _dualSurfaceStack.Children.Clear();
            for (int i = 0; i < desired.Count; i++)
            {
                _dualSurfaceStack.Children.Add(desired[i]);
            }
        }

        private void InitializeCustomAnchorFromSavedTopLeft(double savedLeft, double savedTop)
        {
            double baseW = EstimateCapsuleOnlyWidth();
            double baseH = EstimateCapsuleOnlyHeight();
            double centerX = savedLeft + baseW * 0.5;
            double midY = savedTop + baseH * 0.5;

            Rect wa = GetWorkAreaDipForDipPoint(centerX, midY);
            _customBottomAnchored = midY >= (wa.Top + wa.Height * 0.5);
            _customAnchorCenterX = centerX;
            _customAnchorEdgeY = _customBottomAnchored ? (savedTop + baseH) : savedTop;
            _customAnchorInitialized = true;
        }

        private Rect GetWorkAreaDipForDipPoint(double dipX, double dipY)
        {
            if (_qaRenderMode) return SystemParameters.WorkArea;
            try
            {
                PresentationSource src = PresentationSource.FromVisual(this);
                if (src != null && src.CompositionTarget != null)
                {
                    Matrix toDev = src.CompositionTarget.TransformToDevice;
                    Matrix fromDev = src.CompositionTarget.TransformFromDevice;
                    if (toDev.M11 > 0.1 && toDev.M22 > 0.1 && fromDev.M11 > 0.1 && fromDev.M22 > 0.1)
                    {
                        System.Windows.Point physPt = toDev.Transform(new System.Windows.Point(dipX, dipY));
                        NativeMethods.RECT workPx;
                        NativeMethods.RECT monPx;
                        if (NativeMethods.TryGetMonitorWorkAreaForPoint(
                            (int)Math.Round(physPt.X),
                            (int)Math.Round(physPt.Y),
                            out workPx,
                            out monPx))
                        {
                            System.Windows.Point tl = fromDev.Transform(new System.Windows.Point(workPx.Left, workPx.Top));
                            System.Windows.Point br = fromDev.Transform(new System.Windows.Point(workPx.Right, workPx.Bottom));
                            double w = br.X - tl.X;
                            double h = br.Y - tl.Y;
                            if (w >= 200.0 && h >= 120.0)
                            {
                                return new Rect(tl.X, tl.Y, w, h);
                            }
                        }
                    }
                }
            }
            catch { }
            return SystemParameters.WorkArea;
        }

        private Rect GetPreferredPresetWorkAreaDip()
        {
            if (_positionedOnce && !double.IsNaN(Left) && !double.IsNaN(Top) && ActualWidth > 0.0 && ActualHeight > 0.0)
            {
                return GetWorkAreaDipForDipPoint(Left + ActualWidth * 0.5, Top + ActualHeight * 0.5);
            }
            return SystemParameters.WorkArea;
        }

        private void ClampToMonitorWorkArea(ref double left, ref double top, double w, double h)
        {
            Rect wa = GetWorkAreaDipForDipPoint(left + w * 0.5, top + h * 0.5);
            if (left < wa.Left) left = wa.Left;
            if (top < wa.Top) top = wa.Top;
            if (left + w > wa.Right) left = Math.Max(wa.Left, wa.Right - w);
            if (top + h > wa.Bottom) top = Math.Max(wa.Top, wa.Bottom - h);
        }

        private void RepositionToAnchor()
        {
            if (_qaRenderMode || _isRepositioning || _isClosed) return;
            _isRepositioning = true;
            try
            {
                double w = ActualWidth > 0.0 ? ActualWidth : EstimateCurrentWidth();
                double h = ActualHeight > 0.0 ? ActualHeight : EstimateCurrentHeight();

                double targetLeft;
                double targetTop;

                if (string.Equals(_anchorPreset, "Custom", StringComparison.OrdinalIgnoreCase) &&
                    (_customAnchorInitialized || (!double.IsNaN(_customLeft) && !double.IsNaN(_customTop))))
                {
                    if (!_customAnchorInitialized)
                    {
                        InitializeCustomAnchorFromSavedTopLeft(_customLeft, _customTop);
                    }
                    // Anchor strictly on immutable capsule center/edge -> 0 DIP drift & 0 Y-flip on card open/close!
                    targetLeft = _customAnchorCenterX - w * 0.5;
                    targetTop = _customBottomAnchored ? (_customAnchorEdgeY - h) : _customAnchorEdgeY;
                }
                else
                {
                    Rect wa = GetPreferredPresetWorkAreaDip();
                    if (string.Equals(_anchorPreset, "TopCenter", StringComparison.OrdinalIgnoreCase))
                    {
                        targetLeft = wa.Left + (wa.Width - w) / 2.0;
                        targetTop = wa.Top + AnchorMarginTop;
                    }
                    else if (string.Equals(_anchorPreset, "TopRight", StringComparison.OrdinalIgnoreCase))
                    {
                        // Safe 156 DIP clearance from window caption buttons (− □ ×)
                        targetLeft = wa.Right - w - TopRightCaptionClearanceDip;
                        targetTop = wa.Top + AnchorMarginTop;
                    }
                    else if (string.Equals(_anchorPreset, "BottomRight", StringComparison.OrdinalIgnoreCase))
                    {
                        targetLeft = wa.Right - w - AnchorMarginSide;
                        targetTop = wa.Bottom - h - AnchorMarginBottom;
                    }
                    else if (string.Equals(_anchorPreset, "BottomLeft", StringComparison.OrdinalIgnoreCase))
                    {
                        targetLeft = wa.Left + AnchorMarginSide;
                        targetTop = wa.Bottom - h - AnchorMarginBottom;
                    }
                    else
                    {
                        // Default: BottomCenter
                        targetLeft = wa.Left + (wa.Width - w) / 2.0;
                        targetTop = wa.Bottom - h - AnchorMarginBottom;
                    }
                }

                ClampToMonitorWorkArea(ref targetLeft, ref targetTop, w, h);
                Left = Math.Round(targetLeft);
                Top = Math.Round(targetTop);
            }
            finally
            {
                _isRepositioning = false;
            }
        }

        private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_qaRenderMode || !_positionedOnce || _isDragging || _isRepositioning || _isClosed) return;

            double newW = e.NewSize.Width;
            double newH = e.NewSize.Height;
            if (newW <= 0.0 || newH <= 0.0) return;

            // Both preset AND Custom re-anchor from the canonical anchor without mutating _customAnchor*!
            RepositionToAnchor();
        }

        private double EstimateCapsuleOnlyWidth()
        {
            double pad = _qaRoot.Padding.Left + _qaRoot.Padding.Right + 4.0;
            if (_isExpanded) return 560.0 + pad;
            if (_capsuleHost != null && _capsuleHost.ActualWidth > 0.0) return _capsuleHost.ActualWidth + pad;
            return 290.0 + pad;
        }

        private double EstimateCapsuleOnlyHeight()
        {
            double pad = _qaRoot.Padding.Top + _qaRoot.Padding.Bottom + 4.0;
            if (_isExpanded) return 91.0 + pad;
            if (_capsuleHost != null && _capsuleHost.ActualHeight > 0.0) return _capsuleHost.ActualHeight + pad;
            return 38.0 + pad;
        }

        private double EstimateCurrentWidth()
        {
            double pad = _qaRoot.Padding.Left + _qaRoot.Padding.Right + 4.0;
            if (_answerVisible || _confirmVisible || _missionProgressVisible) return 600.0 + pad;
            if (_isExpanded) return 560.0 + pad;
            if (_quickGuideVisible) return 432.0 + pad;
            if (_modePopoverVisible) return 376.0 + pad;
            return 290.0 + pad;
        }

        private double EstimateCurrentHeight()
        {
            double pad = _qaRoot.Padding.Top + _qaRoot.Padding.Bottom + 4.0;
            double shellH = _isExpanded ? 91.0 : 38.0;
            double cardH = _answerVisible ? 132.0 : 0.0;
            double confirmH = _confirmVisible ? 156.0 : 0.0;
            double popoverH = _modePopoverVisible ? 260.0 : 0.0;
            double guideH = _quickGuideVisible ? 290.0 : 0.0;
            double updatePillH = _updatePillVisible ? 38.0 : 0.0;
            double missionCardH = _missionProgressVisible ? (_richActivityActive ? 148.0 : 58.0) : 0.0;
            return shellH + cardH + confirmH + popoverH + guideH + updatePillH + missionCardH + pad;
        }

        // =========================================================================
        // LAZY STUDIO FORGE v16 ZERO-TRUNCATION CONTEXT & ACTIVITY CARD (460..600)
        // =========================================================================
        private void EnsureMissionProgressBuilt()
        {
            if (_missionProgressBuilt) return;

            _missionProgressOuterRim = new Border
            {
                Margin = IsBottomAnchored() ? new Thickness(0, 0, 0, 8) : new Thickness(0, 8, 0, 0),
                CornerRadius = new CornerRadius(22),
                BorderBrush = StudioTokens.Brush(StudioTokens.AmbientRimOuter),
                BorderThickness = new Thickness(2),
                Background = null,
                HorizontalAlignment = HorizontalAlignment.Center,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true,
                Visibility = Visibility.Collapsed
            };

            _missionProgressBadge = new Border
            {
                MinWidth = 460.0,
                MaxWidth = 600.0,
                CornerRadius = new CornerRadius(20),
                Background = StudioTokens.Brush(StudioTokens.ContextCardBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder),
                BorderThickness = new Thickness(1),
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };
            _missionProgressBadge.MouseWheel += OnContextCardBubbledMouseWheel;
            AutomationProperties.SetName(_missionProgressBadge, "Ход выполнения задачи");

            var shellStack = new Grid();
            var topSpec = new Border
            {
                Height = 1,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(20, 0, 20, 0),
                Background = StudioTokens.TopSpecularBrush,
                IsHitTestVisible = false
            };

            var cardGrid = new Grid
            {
                Margin = new Thickness(14, 12, 12, 12),
                Background = System.Windows.Media.Brushes.Transparent
            };
            cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _missionAccentPill = new Border
            {
                Width = 3,
                MinHeight = 24,
                CornerRadius = new CornerRadius(1.5),
                Background = StudioTokens.Brush(StudioTokens.EmeraldBright),
                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(0, 2, 12, 2),
                SnapsToDevicePixels = true,
                IsHitTestVisible = false
            };
            Grid.SetColumn(_missionAccentPill, 0);
            cardGrid.Children.Add(_missionAccentPill);

            var cardContent = new StackPanel
            {
                Orientation = Orientation.Vertical
            };

            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _missionProgressGlyph = new TextBlock
            {
                Text = "\u25C6",
                FontFamily = MissionGlyphFont,
                FontSize = 14.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.EmeraldBright),
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 8, 0),
                IsHitTestVisible = false
            };
            Grid.SetColumn(_missionProgressGlyph, 0);
            headerGrid.Children.Add(_missionProgressGlyph);

            _missionProgressText = new TextBlock
            {
                Text = "",
                FontFamily = StudioTokens.UiFont,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                VerticalAlignment = VerticalAlignment.Top,
                TextTrimming = TextTrimming.None,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 1, 10, 0),
                IsHitTestVisible = false
            };
            TextBlock.SetLineStackingStrategy(_missionProgressText, LineStackingStrategy.BlockLineHeight);
            TextBlock.SetLineHeight(_missionProgressText, 19.5);
            Grid.SetColumn(_missionProgressText, 1);
            headerGrid.Children.Add(_missionProgressText);

            _dismissMissionBtn = new MinimalButton(28, 28, 14)
            {
                VerticalAlignment = VerticalAlignment.Top,
                ToolTip = "Скрыть карточку задачи"
            };
            _dismissMissionBtn.SetAccessibleName("Закрыть карточку задачи");
            _dismissMissionBtn.SetPalette(
                StudioTokens.Brush(StudioTokens.AnswerActionBg),
                StudioTokens.Brush(StudioTokens.DismissBtnHoverBg),
                StudioTokens.Brush(StudioTokens.AnswerActionBorder),
                StudioTokens.Brush(StudioTokens.DismissBtnHoverBorder));
            _dismissMissionBtn.Child = CreateVectorIcon(
                StudioTokens.CloseIconGeometry,
                12, 12,
                StudioTokens.Brush(StudioTokens.InkSecondary),
                1.6);
            _dismissMissionBtn.Clicked += OnDismissMissionClicked;
            Grid.SetColumn(_dismissMissionBtn, 2);
            headerGrid.Children.Add(_dismissMissionBtn);

            cardContent.Children.Add(headerGrid);

            _richDetailsPanel = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Margin = new Thickness(0, 0, 4, 0)
            };

            _richTranscriptBox = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = StudioTokens.Brush(StudioTokens.ContextCardSectionBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.ContextCardSectionBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 7),
                Visibility = Visibility.Collapsed,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };
            _richTranscriptText = new TextBlock
            {
                Text = "",
                FontFamily = StudioTokens.UiFont,
                FontSize = 13.0,
                FontWeight = FontWeights.Normal,
                Foreground = StudioTokens.Brush(StudioTokens.TranscriptInk),
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.None
            };
            TextBlock.SetLineStackingStrategy(_richTranscriptText, LineStackingStrategy.BlockLineHeight);
            TextBlock.SetLineHeight(_richTranscriptText, 19.0);
            _richTranscriptBox.Child = _richTranscriptText;
            _richDetailsPanel.Children.Add(_richTranscriptBox);

            _richStepsPanel = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Margin = new Thickness(2, 0, 0, 4),
                Visibility = Visibility.Collapsed
            };
            _richDetailsPanel.Children.Add(_richStepsPanel);

            _richSteeringBox = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = StudioTokens.Brush(StudioTokens.SteeringCardBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.SteeringCardBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 3, 0, 0),
                Visibility = Visibility.Collapsed,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };
            _richSteeringText = new TextBlock
            {
                Text = "",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.DialogCyanDot),
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.None
            };
            TextBlock.SetLineStackingStrategy(_richSteeringText, LineStackingStrategy.BlockLineHeight);
            TextBlock.SetLineHeight(_richSteeringText, 18.5);
            _richSteeringBox.Child = _richSteeringText;
            _richDetailsPanel.Children.Add(_richSteeringBox);

            _richDetailsScrollViewer = new ScrollViewer
            {
                MaxHeight = 220.0,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
                Margin = new Thickness(0, 9, 0, 0),
                Padding = new Thickness(0),
                Visibility = Visibility.Collapsed,
                Content = _richDetailsPanel
            };
            Style richSbStyle = GetSlimDarkScrollBarStyle();
            if (richSbStyle != null)
            {
                _richDetailsScrollViewer.Resources.Add(typeof(ScrollBar), richSbStyle);
            }
            cardContent.Children.Add(_richDetailsScrollViewer);

            Grid.SetColumn(cardContent, 1);
            cardGrid.Children.Add(cardContent);

            shellStack.Children.Add(cardGrid);
            shellStack.Children.Add(topSpec);
            _missionProgressBadge.Child = shellStack;
            _missionProgressOuterRim.Child = _missionProgressBadge;

            _missionProgressBuilt = true;
            UpdateDualSurfaceOrder();
        }

        private void OnContextCardBubbledMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled || !_missionProgressBuilt || _richDetailsScrollViewer == null) return;
            if (_richDetailsScrollViewer.Visibility != Visibility.Visible) return;
            if (_richDetailsScrollViewer.ScrollableHeight > 0.0)
            {
                double nextOffset = _richDetailsScrollViewer.VerticalOffset - (e.Delta / 3.0);
                if (nextOffset < 0.0) nextOffset = 0.0;
                if (nextOffset > _richDetailsScrollViewer.ScrollableHeight) nextOffset = _richDetailsScrollViewer.ScrollableHeight;
                _richDetailsScrollViewer.ScrollToVerticalOffset(nextOffset);
                e.Handled = true;
            }
        }

        private void OnDismissMissionClicked()
        {
            RememberExternalWindowSafe();
            bool wasAwaiting = _missionProgressAwaitingUser || _richAwaitingUser || _missionBadgeAwaitingUser;
            ClearMissionAndRichActivityStateInternal();
            if (wasAwaiting && _answerVisible && !_answerPinned && _currentAnswerSeverity == AnswerCardSeverity.Warning)
            {
                HideAnswer();
                if (_qaRenderMode)
                {
                    RefreshQaRootLayout();
                }
            }
            Action handler = OnMissionDismissRequested;
            if (handler != null)
            {
                handler();
            }
        }

        private void ClearMissionAndRichActivityStateInternal()
        {
            _missionBadgeActive = false;
            _missionBadgeAwaitingUser = false;
            _missionBadgeFullText = "";
            _missionProgressDisplayText = "";
            _richActivityActive = false;
            _richAwaitingUser = false;
            _preferBadgeHeader = false;
            _richUserTranscript = "";
            _richCurrentAction = "";
            _richStepLines.Clear();
            _richLatestSteering = "";
            RefreshContextActivityCardVisual();
        }

        public void SetMissionProgress(string badgeText, bool awaitingUser)
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                string capBadge = badgeText;
                bool capAwait = awaitingUser;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate { SetMissionProgress(capBadge, capAwait); }));
                }
                catch { }
                return;
            }

            if (_isClosed) return;

            string cleanFull = SanitizeInlineLiveText(badgeText, 1200, false);
            if (ContainsLegacyRecognizingLabel(cleanFull))
            {
                cleanFull = "";
            }
            cleanFull = StripLeadingMissionGlyph(cleanFull);

            if (string.IsNullOrWhiteSpace(cleanFull))
            {
                _missionBadgeActive = false;
                _missionBadgeAwaitingUser = false;
                _missionBadgeFullText = "";
                _missionProgressDisplayText = "";

                // Clear rich activity too if awaiting was dismissed or task is no longer actively Working/Retrying
                if (_richAwaitingUser || (_currentState != CapsuleState.Working && _currentState != CapsuleState.Retrying))
                {
                    _richActivityActive = false;
                    _richAwaitingUser = false;
                    _preferBadgeHeader = false;
                    _richUserTranscript = "";
                    _richCurrentAction = "";
                    _richStepLines.Clear();
                    _richLatestSteering = "";
                }

                RefreshContextActivityCardVisual();
                return;
            }

            string glyph = awaitingUser ? "||" : "\u25C6";
            _missionBadgeActive = true;
            _missionBadgeAwaitingUser = awaitingUser;
            _missionBadgeFullText = cleanFull;
            // Preserve <=52 char legacy QA format for v15_g29 while rendering 100% untruncated text in UI!
            _missionProgressDisplayText = glyph + " " + TruncateCompactLabel(cleanFull, 46);
            _preferBadgeHeader = true;

            RefreshContextActivityCardVisual();
        }

        public void SetRichActivityState(
            string fullUserTranscript,
            string currentActionRu,
            List<string> stepLines,
            bool awaitingUser,
            string latestSteeringText)
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                string capTr = fullUserTranscript;
                string capAct = currentActionRu;
                List<string> capSteps = (stepLines != null) ? new List<string>(stepLines) : null;
                bool capAwait = awaitingUser;
                string capSteer = latestSteeringText;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        SetRichActivityState(capTr, capAct, capSteps, capAwait, capSteer);
                    }));
                }
                catch { }
                return;
            }

            if (_isClosed) return;

            string cleanTr = SanitizeInlineLiveText(fullUserTranscript, 2000, false);
            if (ContainsLegacyRecognizingLabel(cleanTr)) cleanTr = "";

            string cleanAct = StripLeadingMissionGlyph(SanitizeInlineLiveText(currentActionRu, 1200, false));
            if (ContainsLegacyRecognizingLabel(cleanAct)) cleanAct = "";

            string cleanSteer = SanitizeInlineLiveText(latestSteeringText, 1200, false);
            if (ContainsLegacyRecognizingLabel(cleanSteer)) cleanSteer = "";

            var cleanSteps = new List<string>();
            if (stepLines != null)
            {
                int limit = Math.Min(stepLines.Count, 24);
                for (int i = 0; i < limit; i++)
                {
                    string step = SanitizeInlineLiveText(stepLines[i], 600, false);
                    if (step.Length > 0 && !ContainsLegacyRecognizingLabel(step))
                    {
                        cleanSteps.Add(step);
                    }
                }
            }

            bool allEmpty = (cleanTr.Length == 0 && cleanAct.Length == 0 && cleanSteps.Count == 0 && cleanSteer.Length == 0);
            if (allEmpty)
            {
                _richActivityActive = false;
                _richAwaitingUser = false;
                _richUserTranscript = "";
                _richCurrentAction = "";
                _richStepLines.Clear();
                _richLatestSteering = "";

                if (!awaitingUser && _missionBadgeActive && !_missionBadgeAwaitingUser)
                {
                    _missionBadgeActive = false;
                    _missionBadgeFullText = "";
                    _missionProgressDisplayText = "";
                }

                RefreshContextActivityCardVisual();
                return;
            }

            _richActivityActive = true;
            _richUserTranscript = cleanTr;
            _richCurrentAction = cleanAct;
            _richStepLines.Clear();
            _richStepLines.AddRange(cleanSteps);
            _richAwaitingUser = awaitingUser;
            _richLatestSteering = cleanSteer;
            if (cleanAct.Length > 0)
            {
                _preferBadgeHeader = false;
            }

            if (awaitingUser && !_answerPinned)
            {
                HideAnswer();
            }

            if (!_missionBadgeActive || string.IsNullOrEmpty(_missionProgressDisplayText))
            {
                string glyph = awaitingUser ? "||" : "\u25C6";
                string legacyBase = cleanAct.Length > 0 ? cleanAct : (cleanTr.Length > 0 ? cleanTr : "Выполняю задачу");
                _missionProgressDisplayText = glyph + " " + TruncateCompactLabel(legacyBase, 46);
            }

            RefreshContextActivityCardVisual();
        }

        public void ClearLiveActivityIfNotAwaiting(bool isAwaitingUserCheckpoint)
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate { ClearLiveActivityIfNotAwaiting(isAwaitingUserCheckpoint); }));
                }
                catch { }
                return;
            }

            if (_isClosed) return;
            if (isAwaitingUserCheckpoint)
            {
                return;
            }

            ClearMissionAndRichActivityStateInternal();
        }

        public string GetRichActivityDebugSummaryForQa()
        {
            if (!_missionProgressVisible)
            {
                return "";
            }

            var sb = new StringBuilder(256);
            sb.Append("visible=true awaiting=");
            sb.Append(_missionProgressAwaitingUser ? "true" : "false");

            string header = (_missionProgressBuilt && _missionProgressText != null)
                ? (_missionProgressText.Text ?? "")
                : (!string.IsNullOrEmpty(_richCurrentAction) ? _richCurrentAction : (_missionBadgeFullText ?? ""));
            if (!string.IsNullOrEmpty(header))
            {
                sb.Append(" | header=");
                sb.Append(header);
            }
            if (!string.IsNullOrEmpty(_richUserTranscript))
            {
                sb.Append(" | transcript=");
                sb.Append(_richUserTranscript);
            }
            if (_richStepLines.Count > 0)
            {
                sb.Append(" | steps=");
                for (int i = 0; i < _richStepLines.Count; i++)
                {
                    if (i > 0) sb.Append(" ; ");
                    sb.Append(_richStepLines[i]);
                }
            }
            if (!string.IsNullOrEmpty(_richLatestSteering))
            {
                sb.Append(" | steering=");
                sb.Append(_richLatestSteering);
            }
            return sb.ToString();
        }

        private void RefreshContextActivityCardVisual()
        {
            bool wasAwaiting = _missionProgressAwaitingUser;
            bool anyVisible = _missionBadgeActive || _richActivityActive;

            if (!anyVisible)
            {
                _missionProgressVisible = false;
                _missionProgressAwaitingUser = false;
                _missionProgressDisplayText = "";
                if (_missionProgressBuilt)
                {
                    if (_missionProgressText != null) _missionProgressText.Text = "";
                    if (_richTranscriptText != null) _richTranscriptText.Text = "";
                    if (_richTranscriptBox != null) _richTranscriptBox.Visibility = Visibility.Collapsed;
                    if (_richStepsPanel != null)
                    {
                        _richStepsPanel.Children.Clear();
                        _richStepsPanel.Visibility = Visibility.Collapsed;
                    }
                    if (_richSteeringText != null) _richSteeringText.Text = "";
                    if (_richSteeringBox != null) _richSteeringBox.Visibility = Visibility.Collapsed;
                    if (_richDetailsScrollViewer != null) _richDetailsScrollViewer.Visibility = Visibility.Collapsed;
                    if (_missionProgressBadge != null) _missionProgressBadge.ToolTip = null;
                    if (_missionProgressOuterRim != null) _missionProgressOuterRim.Visibility = Visibility.Collapsed;
                }

                if (_qaRenderMode)
                {
                    RefreshQaRootLayout();
                    return;
                }

                if (wasAwaiting)
                {
                    ResumeAnswerAutoHideIfEligible();
                }

                ApplyWindowExStyles();
                UpdateAltBypassTimer();
                return;
            }

            EnsureMissionProgressBuilt();

            bool awaiting;
            if (_richActivityActive && _missionBadgeActive)
            {
                awaiting = _preferBadgeHeader ? _missionBadgeAwaitingUser : _richAwaitingUser;
            }
            else
            {
                awaiting = (_richActivityActive && _richAwaitingUser) || (_missionBadgeActive && _missionBadgeAwaitingUser);
            }
            string headerFull;
            if (_preferBadgeHeader && _missionBadgeActive && !string.IsNullOrEmpty(_missionBadgeFullText))
            {
                headerFull = _missionBadgeFullText;
            }
            else if (_richActivityActive && !string.IsNullOrEmpty(_richCurrentAction))
            {
                headerFull = _richCurrentAction;
            }
            else if (_missionBadgeActive && !string.IsNullOrEmpty(_missionBadgeFullText))
            {
                headerFull = _missionBadgeFullText;
            }
            else
            {
                headerFull = awaiting ? "Ожидаю вашего действия" : "Выполняю задачу";
            }

            string glyph = awaiting ? "||" : "\u25C6";
            _missionProgressAwaitingUser = awaiting;
            _missionProgressVisible = true;
            if (string.IsNullOrEmpty(_missionProgressDisplayText))
            {
                _missionProgressDisplayText = glyph + " " + TruncateCompactLabel(headerFull, 46);
            }

            _missionProgressGlyph.Text = glyph;
            _missionProgressText.Text = headerFull;
            _missionProgressBadge.ToolTip = awaiting
                ? ("Ожидает вашего действия: " + headerFull)
                : ("Задача: " + headerFull);

            if (awaiting)
            {
                _missionProgressBadge.Background = StudioTokens.Brush(StudioTokens.ContextAwaitBg);
                _missionProgressBadge.BorderBrush = StudioTokens.Brush(StudioTokens.ContextAwaitBorder);
                _missionAccentPill.Background = StudioTokens.Brush(StudioTokens.AmberBright);
                _missionProgressGlyph.Foreground = StudioTokens.Brush(StudioTokens.AmberBright);
                _missionProgressText.Foreground = StudioTokens.Brush(StudioTokens.AmberBright);
                _richTranscriptBox.Background = StudioTokens.Brush(StudioTokens.ContextAwaitSectionBg);
            }
            else
            {
                _missionProgressBadge.Background = StudioTokens.Brush(StudioTokens.ContextCardBg);
                _missionProgressBadge.BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder);
                _missionAccentPill.Background = StudioTokens.Brush(StudioTokens.EmeraldBright);
                _missionProgressGlyph.Foreground = StudioTokens.Brush(StudioTokens.EmeraldBright);
                _missionProgressText.Foreground = StudioTokens.Brush(StudioTokens.InkPrimary);
                _richTranscriptBox.Background = StudioTokens.Brush(StudioTokens.ContextCardSectionBg);
            }

            bool hasTranscript = _richActivityActive && !string.IsNullOrEmpty(_richUserTranscript);
            if (hasTranscript)
            {
                _richTranscriptText.Text = "Вы сказали: «" + _richUserTranscript + "»";
                _richTranscriptBox.Visibility = Visibility.Visible;
            }
            else
            {
                _richTranscriptText.Text = "";
                _richTranscriptBox.Visibility = Visibility.Collapsed;
            }

            _richStepsPanel.Children.Clear();
            bool hasSteps = _richActivityActive && _richStepLines.Count > 0;
            if (hasSteps)
            {
                for (int i = 0; i < _richStepLines.Count; i++)
                {
                    string line = _richStepLines[i];
                    System.Windows.Media.Color stepColor = StudioTokens.ContextStepPendingInk;
                    FontWeight stepWeight = FontWeights.Normal;
                    if (line.Length > 0 && (line[0] == (char)0x2713 || line[0] == (char)0x2714))
                    {
                        stepColor = StudioTokens.ContextStepDoneInk;
                    }
                    else if (line.Length > 0 && (line[0] == (char)0x23F8 || line.StartsWith("||", StringComparison.Ordinal)))
                    {
                        stepColor = StudioTokens.AmberBright;
                        stepWeight = FontWeights.SemiBold;
                    }
                    else if (line.StartsWith("\u25CF", StringComparison.Ordinal) ||
                             line.StartsWith("\u25B6", StringComparison.Ordinal) ||
                             line.StartsWith("\u25B8", StringComparison.Ordinal))
                    {
                        stepColor = StudioTokens.ContextStepActiveInk;
                        stepWeight = FontWeights.SemiBold;
                    }

                    var stepBlock = new TextBlock
                    {
                        Text = line,
                        FontFamily = StudioTokens.UiFont,
                        FontSize = 12.5,
                        FontWeight = stepWeight,
                        Foreground = StudioTokens.Brush(stepColor),
                        TextWrapping = TextWrapping.Wrap,
                        TextTrimming = TextTrimming.None,
                        Margin = new Thickness(0, 0, 0, (i == _richStepLines.Count - 1) ? 0 : 4)
                    };
                    TextBlock.SetLineStackingStrategy(stepBlock, LineStackingStrategy.BlockLineHeight);
                    TextBlock.SetLineHeight(stepBlock, 18.5);
                    _richStepsPanel.Children.Add(stepBlock);
                }
                _richStepsPanel.Visibility = Visibility.Visible;
            }
            else
            {
                _richStepsPanel.Visibility = Visibility.Collapsed;
            }

            bool hasSteering = _richActivityActive && !string.IsNullOrEmpty(_richLatestSteering);
            if (hasSteering)
            {
                _richSteeringText.Text = "Учёл правку: " + _richLatestSteering;
                _richSteeringBox.Visibility = Visibility.Visible;
            }
            else
            {
                _richSteeringText.Text = "";
                _richSteeringBox.Visibility = Visibility.Collapsed;
            }

            bool hasRichDetails = hasTranscript || hasSteps || hasSteering;
            _richDetailsScrollViewer.Visibility = hasRichDetails ? Visibility.Visible : Visibility.Collapsed;
            if (hasRichDetails)
            {
                _richDetailsScrollViewer.ScrollToTop();
            }

            UpdateDualSurfaceOrder();
            _missionProgressOuterRim.Visibility = Visibility.Visible;

            if (_qaRenderMode)
            {
                RefreshQaRootLayout();
                return;
            }

            if (awaiting)
            {
                if (_answerHideTimer != null && _answerVisible && _currentAnswerSeverity == AnswerCardSeverity.Warning)
                {
                    _answerHideTimer.Stop();
                }
            }
            else if (wasAwaiting)
            {
                ResumeAnswerAutoHideIfEligible();
            }

            ApplyWindowExStyles();
            UpdateAltBypassTimer();
        }

        public string GetMissionProgressTextForQa()
        {
            if (!_missionProgressVisible)
            {
                return "";
            }
            return _missionProgressDisplayText ?? "";
        }

        public bool IsMissionProgressVisibleForQa()
        {
            return _missionProgressVisible &&
                   _missionProgressBuilt &&
                   _missionProgressOuterRim != null &&
                   _missionProgressOuterRim.Visibility == Visibility.Visible;
        }

        private void RefreshQaRootLayout()
        {
            if (_qaRoot != null)
            {
                _qaRoot.InvalidateMeasure();
                _qaRoot.InvalidateVisual();
                if (VisualTreeHelper.GetParent(_qaRoot) != null)
                {
                    _qaRoot.UpdateLayout();
                }
            }
        }

        private static string StripLeadingMissionGlyph(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int i = 0;
            while (i < text.Length)
            {
                char c = text[i];
                if (c == '\u25C6' || c == '|' || c == (char)0x23F8 || c == (char)0xFE0E || c == (char)0xFE0F || char.IsWhiteSpace(c))
                {
                    i++;
                    continue;
                }
                break;
            }
            return i > 0 ? text.Substring(i).Trim() : text;
        }

        // =========================================================================
        // LAZY CALM SKY UPDATE PILL (ZERO CLUTTER WHEN HIDDEN, PRESERVES 2-COL FOOTER)
        // =========================================================================
        private void EnsureUpdatePillBuilt()
        {
            if (_updatePillBuilt) return;

            _updatePillOuterRim = new Border
            {
                Margin = new Thickness(0, 0, 0, 6),
                CornerRadius = new CornerRadius(17),
                BorderBrush = StudioTokens.Brush(StudioTokens.AmbientRimOuter),
                BorderThickness = new Thickness(1.5),
                Background = null,
                HorizontalAlignment = HorizontalAlignment.Center,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true,
                Visibility = Visibility.Collapsed
            };

            var pillShell = new Border
            {
                Height = 30,
                MaxWidth = 344,
                CornerRadius = new CornerRadius(15),
                Background = StudioTokens.Brush(StudioTokens.SkySurface),
                BorderBrush = StudioTokens.Brush(StudioTokens.SkyBorder),
                BorderThickness = new Thickness(1),
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };

            var shellStack = new Grid();
            var topSpec = new Border
            {
                Height = 1,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(14, 0, 14, 0),
                Background = StudioTokens.TopSpecularBrush,
                IsHitTestVisible = false
            };

            var pillRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            _updatePillBtn = new MinimalButton(28, 14, new Thickness(10, 0, 9, 0))
            {
                VerticalAlignment = VerticalAlignment.Center,
                BorderThickness = new Thickness(0)
            };
            _updatePillBtn.SetAccessibleName("Установить обновление Skydive");
            _updatePillBtn.SetPalette(
                System.Windows.Media.Brushes.Transparent,
                StudioTokens.Brush(StudioTokens.SkySurfaceHover),
                System.Windows.Media.Brushes.Transparent,
                StudioTokens.Brush(StudioTokens.SkyPillBorderHover));

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            btnRow.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = StudioTokens.Brush(StudioTokens.SkyBright),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
                IsHitTestVisible = false
            });
            var arrowIcon = CreateScaledVectorIcon(
                StudioTokens.UpdateArrowIconGeometry,
                12, 12,
                StudioTokens.Brush(StudioTokens.SkyBright),
                1.5);
            arrowIcon.Margin = new Thickness(0, 0, 6, 0);
            btnRow.Children.Add(arrowIcon);

            _updatePillText = new TextBlock
            {
                Text = "Доступно обновление · Установить",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.SkyBright),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                MaxWidth = 270
            };
            btnRow.Children.Add(_updatePillText);
            _updatePillBtn.Child = btnRow;
            _updatePillBtn.Clicked += delegate
            {
                RememberExternalWindowSafe();
                Action cb = _onUpdateInstallClicked;
                if (cb != null)
                {
                    cb();
                }
            };
            pillRow.Children.Add(_updatePillBtn);

            pillRow.Children.Add(new Border
            {
                Width = 1,
                Height = 14,
                Background = StudioTokens.Brush(StudioTokens.SkyBorder),
                Opacity = 0.55,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 2, 0),
                IsHitTestVisible = false
            });

            var dismissBtn = new MinimalButton(24, 24, 12)
            {
                Margin = new Thickness(0, 0, 3, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Скрыть уведомление об обновлении"
            };
            dismissBtn.SetAccessibleName("Скрыть обновление");
            dismissBtn.SetPalette(
                System.Windows.Media.Brushes.Transparent,
                StudioTokens.Brush(StudioTokens.SkySurfaceHover),
                System.Windows.Media.Brushes.Transparent,
                StudioTokens.Brush(StudioTokens.SkyBorder));
            dismissBtn.Child = CreateVectorIcon(
                StudioTokens.CloseIconGeometry,
                10, 10,
                StudioTokens.Brush(StudioTokens.SkyBright),
                1.4);
            dismissBtn.Clicked += delegate
            {
                RememberExternalWindowSafe();
                HideUpdateAvailable();
            };
            pillRow.Children.Add(dismissBtn);

            shellStack.Children.Add(pillRow);
            shellStack.Children.Add(topSpec);
            pillShell.Child = shellStack;
            _updatePillOuterRim.Child = pillShell;

            _updatePillBuilt = true;
            UpdateDualSurfaceOrder();
        }

        public void ShowUpdateAvailable(string version, string notes, Action onInstallClicked)
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                string capVer = version;
                string capNotes = notes;
                Action capCb = onInstallClicked;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate { ShowUpdateAvailable(capVer, capNotes, capCb); }));
                }
                catch { }
                return;
            }

            if (_isClosed) return;
            EnsureUpdatePillBuilt();

            string cleanVer = SanitizeInlineLiveText(version, 24, false);
            if (cleanVer.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                cleanVer = cleanVer.Substring(1).Trim();
            }
            if (ContainsLegacyRecognizingLabel(cleanVer))
            {
                cleanVer = "";
            }

            string label = cleanVer.Length > 0
                ? ("Доступна v" + cleanVer + " · Обновить")
                : "Доступно обновление · Обновить";
            _updatePillText.Text = label;

            string safeNotes = SecurityPolicy.ScrubSecretsPreserveNewlines(notes ?? "").Trim();
            if (ContainsLegacyRecognizingLabel(safeNotes))
            {
                safeNotes = "";
            }
            if (safeNotes.Length > 360)
            {
                safeNotes = safeNotes.Substring(0, 357).TrimEnd() + "…";
            }

            string tipHeader = cleanVer.Length > 0
                ? ("Обновление Skydive v" + cleanVer)
                : "Доступно обновление Skydive";
            _updatePillBtn.ToolTip = safeNotes.Length > 0
                ? (tipHeader + "\n" + safeNotes + "\n\nНажмите, чтобы установить")
                : (tipHeader + "\nНажмите, чтобы установить");

            _onUpdateInstallClicked = onInstallClicked;
            _updatePillVisible = true;
            UpdateDualSurfaceOrder();
            _updatePillOuterRim.Visibility = Visibility.Visible;

            if (_qaRenderMode)
            {
                if (_qaRoot != null)
                {
                    _qaRoot.InvalidateMeasure();
                    _qaRoot.InvalidateVisual();
                    if (VisualTreeHelper.GetParent(_qaRoot) != null)
                    {
                        _qaRoot.UpdateLayout();
                    }
                }
                return;
            }

            ApplyWindowExStyles();
            UpdateAltBypassTimer();
        }

        public void HideUpdateAvailable()
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                try
                {
                    Dispatcher.BeginInvoke(new Action(HideUpdateAvailable));
                }
                catch { }
                return;
            }

            _updatePillVisible = false;
            _onUpdateInstallClicked = null;
            if (_updatePillBuilt && _updatePillOuterRim != null)
            {
                _updatePillOuterRim.Visibility = Visibility.Collapsed;
            }

            if (_qaRenderMode)
            {
                if (_qaRoot != null)
                {
                    _qaRoot.InvalidateMeasure();
                    _qaRoot.InvalidateVisual();
                    if (VisualTreeHelper.GetParent(_qaRoot) != null)
                    {
                        _qaRoot.UpdateLayout();
                    }
                }
                return;
            }

            ApplyWindowExStyles();
            UpdateAltBypassTimer();
        }

        private void OnDragHandleMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            e.Handled = true;
            RememberExternalWindowSafe();
            if (_modePopoverVisible) HideModePopover();

            double startLeft = Left;
            double startTop = Top;
            bool wasBottomAnchored = IsBottomAnchored();

            _isDragging = true;
            try
            {
                DragMove();
            }
            catch { }
            finally
            {
                _isDragging = false;
            }

            if (_qaRenderMode) return;

            double dx = Left - startLeft;
            double dy = Top - startTop;
            double dist = Math.Sqrt(dx * dx + dy * dy);

            if (dist < DragThresholdDip)
            {
                // Accidental click / micro-jitter (< 4 DIP): NEVER switch AnchorPreset to Custom!
                _isRepositioning = true;
                try
                {
                    Left = startLeft;
                    Top = startTop;
                }
                finally
                {
                    _isRepositioning = false;
                }
                RestoreExternalFocusSafe();
                return;
            }

            double w = ActualWidth > 0.0 ? ActualWidth : EstimateCurrentWidth();
            double h = ActualHeight > 0.0 ? ActualHeight : EstimateCurrentHeight();
            double clampedLeft = Left;
            double clampedTop = Top;
            ClampToMonitorWorkArea(ref clampedLeft, ref clampedTop, w, h);

            _isRepositioning = true;
            try
            {
                Left = Math.Round(clampedLeft);
                Top = Math.Round(clampedTop);
            }
            finally
            {
                _isRepositioning = false;
            }

            // Compute intrinsic capsule center/edge so future card open/close has 0 DIP drift & 0 Y-flip!
            double padTop = _qaRoot.Padding.Top;
            double padBottom = _qaRoot.Padding.Bottom;
            double capsuleH = (_capsuleHost != null && _capsuleHost.ActualHeight > 0.0)
                ? _capsuleHost.ActualHeight
                : (_isExpanded ? 91.0 : 42.0);
            double capsuleTop = wasBottomAnchored ? (Top + h - padBottom - capsuleH) : (Top + padTop);
            double capsuleBottom = capsuleTop + capsuleH;
            double capsuleMidY = (capsuleTop + capsuleBottom) * 0.5;
            double centerX = Left + w * 0.5;

            Rect wa = GetWorkAreaDipForDipPoint(centerX, capsuleMidY);
            bool newBottomAnchored = capsuleMidY >= (wa.Top + wa.Height * 0.5);

            _anchorPreset = "Custom";
            _customAnchorCenterX = centerX;
            _customBottomAnchored = newBottomAnchored;
            _customAnchorEdgeY = newBottomAnchored ? (capsuleBottom + padBottom) : (capsuleTop - padTop);
            _customAnchorInitialized = true;

            // Persist resting capsule-only top-left so reloading restores the exact same spot
            double baseW = EstimateCapsuleOnlyWidth();
            double baseH = EstimateCapsuleOnlyHeight();
            _customLeft = Math.Round(_customAnchorCenterX - baseW * 0.5);
            _customTop = Math.Round(newBottomAnchored ? (_customAnchorEdgeY - baseH) : _customAnchorEdgeY);

            UpdateResetPositionButtonsVisibility();
            UpdateDualSurfaceOrder();
            if (newBottomAnchored != wasBottomAnchored &&
                (_answerVisible || _confirmVisible || _modePopoverVisible || _quickGuideVisible || _updatePillVisible || _missionProgressVisible))
            {
                RepositionToAnchor();
            }

            RestoreExternalFocusSafe();

            if (PositionChanged != null)
            {
                PositionChanged(_customLeft, _customTop);
            }
        }

        // =========================================================================
        // STATE & LISTENING MODE VISUALS
        // =========================================================================
        public void ApplyState(CapsuleState state, string detailText)
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                string capDetail = detailText;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate { ApplyState(state, capDetail); }));
                }
                catch { }
                return;
            }

            bool isLegacyRecognizing = ContainsLegacyRecognizingLabel(detailText);
            if (isLegacyRecognizing)
            {
                detailText = "";
                _recognizingPulseActive = true;
                if (state == CapsuleState.Working)
                {
                    state = CapsuleState.Listening;
                }
            }
            else
            {
                _recognizingPulseActive = false;
            }

            bool wasActiveWork = (_currentState == CapsuleState.Working || _currentState == CapsuleState.Retrying);
            bool isActiveWork = (state == CapsuleState.Working || state == CapsuleState.Retrying);
            bool stateChanged = (!_stateInitialized || _currentState != state);

            _currentState = state;
            _stateInitialized = true;
            _baseStatusDetail = detailText ?? "";

            if (state != CapsuleState.Listening && state != CapsuleState.Standby && _calmHintActive)
            {
                ClearCalmUnheardHint();
            }
            if ((state == CapsuleState.Working || state == CapsuleState.Error || state == CapsuleState.Standby) && _livePartialActive)
            {
                ClearLivePartialTranscriptInternal(false);
            }
            if ((state == CapsuleState.Standby || state == CapsuleState.Error) && _steeringPulseActive)
            {
                ClearSteeringPulseInternal(false);
            }

            if (isActiveWork)
            {
                if (!wasActiveWork || _workStartTickMs == 0UL)
                {
                    _workStartTickMs = NativeMethods.GetTickCount64();
                }
            }
            else
            {
                _workStartTickMs = 0UL;
            }

            ApplyStateVisualsInternal(state, stateChanged);
            RefreshMicTooltips();
            ApplyTimedStatusLabels();
            ApplySecondaryBadgeVisual();
        }

        private void ApplyStateVisualsInternal(CapsuleState state, bool stateChanged)
        {
            bool isListening = (state == CapsuleState.Listening);
            bool useWakeDot = isListening && IsWakeWordMode();
            bool showAudioBars = isListening && !useWakeDot;

            if (showAudioBars)
            {
                _compactStatusDot.Visibility = Visibility.Collapsed;
                _compactStatusHalo.Visibility = _recognizingPulseActive ? Visibility.Visible : Visibility.Collapsed;
                _compactAudioBarsPanel.Visibility = Visibility.Visible;

                if (_expandedBuilt)
                {
                    _statusDot.Visibility = Visibility.Collapsed;
                    _statusHalo.Visibility = _recognizingPulseActive ? Visibility.Visible : Visibility.Collapsed;
                    _audioBarsPanel.Visibility = Visibility.Visible;
                }

                if (stateChanged)
                {
                    _smoothedAudioLevel = 0.0;
                    _audioPhase = 0;
                    if (_qaRenderMode && _qaLastAudioLevel >= 0.0)
                    {
                        ApplyAudioLevelOnUi(_qaLastAudioLevel);
                    }
                    else
                    {
                        ResetAudioBarsToRest();
                    }
                }
            }
            else
            {
                _compactAudioBarsPanel.Visibility = Visibility.Collapsed;
                _compactStatusDot.Visibility = Visibility.Visible;
                _compactStatusHalo.Visibility = Visibility.Visible;

                if (_expandedBuilt)
                {
                    _audioBarsPanel.Visibility = Visibility.Collapsed;
                    _statusDot.Visibility = Visibility.Visible;
                    _statusHalo.Visibility = Visibility.Visible;
                }

                if (stateChanged)
                {
                    _smoothedAudioLevel = 0.0;
                    ResetAudioBarsToRest();
                }
            }

            if (_qaRenderMode)
            {
                // Honest --render-qa: 0 FPS passive listening has ZERO fake halo ring;
                // active Working / Retrying, active WakeWord dialog, and recognizing pulse show soft calibrated halo.
                if (state == CapsuleState.Working || state == CapsuleState.Retrying)
                {
                    _compactStatusHalo.Opacity = 0.72;
                    if (_expandedBuilt)
                    {
                        _statusHalo.Opacity = 0.72;
                        _micHaloRing.Opacity = 0.64;
                    }
                }
                else if ((useWakeDot && _wakeDialogOpen) || _recognizingPulseActive)
                {
                    _compactStatusHalo.Opacity = 0.56;
                    if (_expandedBuilt)
                    {
                        _statusHalo.Opacity = 0.56;
                        _micHaloRing.Opacity = 0.48;
                    }
                }
                else
                {
                    _compactStatusHalo.Opacity = 0.0;
                    if (_expandedBuilt)
                    {
                        _statusHalo.Opacity = 0.0;
                        _micHaloRing.Opacity = 0.0;
                    }
                }
            }
            else
            {
                UpdatePulsePlayback();
                UpdateElapsedTimer();
                ApplyWindowExStyles();
                UpdateAltBypassTimer();
            }

            if (state == CapsuleState.Listening)
            {
                ApplyListeningModePalette();
            }
            else if (state == CapsuleState.Working)
            {
                var skyBright = StudioTokens.Brush(StudioTokens.SkyBright);
                var skyHalo = StudioTokens.Brush(StudioTokens.SkyHalo);
                var skySurf = StudioTokens.Brush(StudioTokens.SkySurface);
                var skyHover = StudioTokens.Brush(StudioTokens.SkySurfaceHover);
                var skyBorder = StudioTokens.Brush(StudioTokens.SkyBorder);

                _compactStatusDot.Fill = skyBright;
                _compactStatusHalo.Fill = skyHalo;
                _compactMicBtn.SetPalette(skySurf, skyHover, skyBorder, skyBright);
                _compactStatusText.Foreground = skyBright;
                _compactStatusText.FontWeight = FontWeights.Medium;

                if (_expandedBuilt)
                {
                    _statusDot.Fill = skyBright;
                    _statusHalo.Fill = skyHalo;
                    _micHaloRing.BorderBrush = skyHalo;
                    _micBtn.SetPalette(skySurf, skyHover, skyBorder, skyBright);
                    _placeholder.Text = "Уточнить или ввести новую команду…";
                    _footerStatus.Foreground = skyBright;
                }
                SetMicIcons(MicGlyphKind.Stop, skyBright);
            }
            else if (state == CapsuleState.Retrying)
            {
                var ambBright = StudioTokens.Brush(StudioTokens.AmberBright);
                var ambHalo = StudioTokens.Brush(StudioTokens.AmberHalo);
                var ambSurf = StudioTokens.Brush(StudioTokens.AmberSurface);
                var ambHover = StudioTokens.Brush(StudioTokens.AmberSurfaceHover);
                var ambBorder = StudioTokens.Brush(StudioTokens.AmberBorder);

                _compactStatusDot.Fill = ambBright;
                _compactStatusHalo.Fill = ambHalo;
                _compactMicBtn.SetPalette(ambSurf, ambHover, ambBorder, ambBright);
                _compactStatusText.Foreground = ambBright;
                _compactStatusText.FontWeight = FontWeights.Medium;

                if (_expandedBuilt)
                {
                    _statusDot.Fill = ambBright;
                    _statusHalo.Fill = ambHalo;
                    _micHaloRing.BorderBrush = ambHalo;
                    _micBtn.SetPalette(ambSurf, ambHover, ambBorder, ambBright);
                    _placeholder.Text = "Повторное подключение…";
                    _footerStatus.Foreground = ambBright;
                }
                SetMicIcons(MicGlyphKind.Stop, ambBright);
            }
            else if (state == CapsuleState.Error)
            {
                var coralBright = StudioTokens.Brush(StudioTokens.CoralBright);
                var coralSurf = StudioTokens.Brush(StudioTokens.CoralSurface);
                var coralHover = StudioTokens.Brush(StudioTokens.CoralSurfaceHover);
                var coralBorder = StudioTokens.Brush(StudioTokens.CoralBorder);

                _compactStatusDot.Fill = coralBright;
                _compactMicBtn.SetPalette(coralSurf, coralHover, coralBorder, coralBright);
                _compactStatusText.Foreground = coralBright;
                _compactStatusText.FontWeight = FontWeights.Medium;

                if (_expandedBuilt)
                {
                    _statusDot.Fill = coralBright;
                    _micBtn.SetPalette(coralSurf, coralHover, coralBorder, coralBright);
                    _placeholder.Text = "Введите команду или нажмите микрофон…";
                    _footerStatus.Foreground = coralBright;
                }
                SetMicIcons(MicGlyphKind.Normal, coralBright);
            }
            else
            {
                var muted = StudioTokens.Brush(StudioTokens.AppInkMuted);
                var elevBg = StudioTokens.Brush(StudioTokens.AppSurfaceBg);
                var elevHover = StudioTokens.Brush(StudioTokens.AppSurfaceHover);
                var border = StudioTokens.Brush(StudioTokens.AppBorderControl);
                bool ptt = IsPushToTalkMode();
                var accentHover = ptt
                    ? StudioTokens.Brush(StudioTokens.PttActiveBright)
                    : (IsWakeWordMode() ? StudioTokens.Brush(StudioTokens.WakeTealBright) : StudioTokens.Brush(StudioTokens.EmeraldBright));
                var inkPrim = StudioTokens.Brush(StudioTokens.AppInkPrimary);
                var inkSec = StudioTokens.Brush(StudioTokens.AppInkSecondary);

                var skyHalo = StudioTokens.Brush(StudioTokens.SkyHalo);
                _compactStatusDot.Fill = muted;
                _compactStatusHalo.Fill = skyHalo;
                _compactMicBtn.SetPalette(elevBg, elevHover, border, accentHover);
                _compactStatusText.Foreground = ptt ? inkPrim : inkSec;
                _compactStatusText.FontWeight = FontWeights.Medium;

                if (_expandedBuilt)
                {
                    _statusDot.Fill = muted;
                    _statusHalo.Fill = skyHalo;
                    _micHaloRing.BorderBrush = skyHalo;
                    _micBtn.SetPalette(elevBg, elevHover, border, accentHover);
                    _placeholder.Text = "Введите команду или нажмите микрофон…";
                    _footerStatus.Foreground = ptt ? inkPrim : inkSec;
                }
                SetMicIcons(ptt ? MicGlyphKind.Normal : MicGlyphKind.Off, ptt ? inkPrim : inkSec);
            }

            if (_livePartialActive && (state == CapsuleState.Listening || state == CapsuleState.Standby))
            {
                var inkLive = StudioTokens.Brush(StudioTokens.AppInkPrimary);
                _compactStatusText.Foreground = inkLive;
                _compactStatusText.FontWeight = FontWeights.Medium;
                if (_expandedBuilt && _footerStatus != null)
                {
                    _footerStatus.Foreground = inkLive;
                    _footerStatus.FontWeight = FontWeights.Medium;
                }
            }

            UpdateCompactModeButtonVisual();
        }

        private void ApplyListeningModePalette()
        {
            if (IsPushToTalkMode())
            {
                var fill = StudioTokens.Brush(StudioTokens.PttActiveFill);
                var hover = StudioTokens.Brush(StudioTokens.PttActiveHover);
                var ink = StudioTokens.Brush(StudioTokens.PttActiveInkDark);
                var bright = StudioTokens.Brush(StudioTokens.PttActiveBright);
                var halo = StudioTokens.Brush(StudioTokens.PttActiveHalo);

                _compactStatusDot.Fill = bright;
                _compactStatusHalo.Fill = halo;
                _compactMicBtn.SetPalette(fill, hover, fill, hover);
                _compactStatusText.Foreground = bright;
                _compactStatusText.FontWeight = FontWeights.Medium;
                SetAudioBarBrushes(bright, fill);

                if (_expandedBuilt)
                {
                    _statusDot.Fill = bright;
                    _statusHalo.Fill = halo;
                    _micHaloRing.BorderBrush = halo;
                    _micBtn.SetPalette(fill, hover, fill, hover);
                    _placeholder.Text = "Запись голоса… нажмите снова для отправки";
                    _footerStatus.Foreground = bright;
                }
                SetMicIcons(MicGlyphKind.Normal, ink);
            }
            else if (IsWakeWordMode() && !_wakeDialogOpen)
            {
                // Calm muted slate waiting state (distinct from active pulsing emerald/cyan dialog)
                var slateDot = StudioTokens.Brush(StudioTokens.SlateDotMuted);
                var surf = StudioTokens.Brush(StudioTokens.WakeTealSurface);
                var hover = StudioTokens.Brush(StudioTokens.WakeTealSurfaceHover);
                var border = StudioTokens.Brush(StudioTokens.WakeTealBorder);
                var bright = StudioTokens.Brush(StudioTokens.WakeTealBright);
                var fill = StudioTokens.Brush(StudioTokens.WakeTealFill);
                var halo = StudioTokens.Brush(StudioTokens.WakeTealHalo);
                var inkSec = StudioTokens.Brush(StudioTokens.AppInkSecondary);

                _compactStatusDot.Fill = slateDot;
                _compactStatusHalo.Fill = halo;
                _compactMicBtn.SetPalette(surf, hover, border, bright);
                _compactStatusText.Foreground = inkSec;
                _compactStatusText.FontWeight = FontWeights.Medium;
                SetAudioBarBrushes(bright, fill);

                if (_expandedBuilt)
                {
                    _statusDot.Fill = slateDot;
                    _statusHalo.Fill = halo;
                    _micHaloRing.BorderBrush = halo;
                    _micBtn.SetPalette(surf, hover, border, bright);
                    _placeholder.Text = "Скажите «Скайдайв» или введите текст…";
                    _footerStatus.Foreground = inkSec;
                }
                SetMicIcons(MicGlyphKind.Normal, bright);
            }
            else if (IsWakeWordMode() && _wakeDialogOpen)
            {
                // Active WakeWord conversation dialog: calm pulsing emerald/cyan dot + crystal-clear countdown
                var cyanDot = StudioTokens.Brush(StudioTokens.DialogCyanDot);
                var cyanHalo = StudioTokens.Brush(StudioTokens.DialogCyanHalo);
                var emFill = StudioTokens.Brush(StudioTokens.EmeraldFill);
                var emHover = StudioTokens.Brush(StudioTokens.EmeraldHover);
                var emInk = StudioTokens.Brush(StudioTokens.EmeraldInkDark);

                _compactStatusDot.Fill = cyanDot;
                _compactStatusHalo.Fill = cyanHalo;
                _compactMicBtn.SetPalette(emFill, emHover, emFill, emHover);
                _compactStatusText.Foreground = cyanDot;
                _compactStatusText.FontWeight = FontWeights.SemiBold;
                SetAudioBarBrushes(cyanDot, emFill);

                if (_expandedBuilt)
                {
                    _statusDot.Fill = cyanDot;
                    _statusHalo.Fill = cyanHalo;
                    _micHaloRing.BorderBrush = cyanHalo;
                    _micBtn.SetPalette(emFill, emHover, emFill, emHover);
                    _placeholder.Text = "Диалог открыт: говорите или введите текст…";
                    _footerStatus.Foreground = cyanDot;
                }
                SetMicIcons(MicGlyphKind.Normal, emInk);
            }
            else
            {
                // SmartHandsFree continuous active listening
                var emBright = StudioTokens.Brush(StudioTokens.EmeraldBright);
                var emHalo = StudioTokens.Brush(StudioTokens.EmeraldHalo);
                var emFill = StudioTokens.Brush(StudioTokens.EmeraldFill);
                var emHover = StudioTokens.Brush(StudioTokens.EmeraldHover);
                var emInk = StudioTokens.Brush(StudioTokens.EmeraldInkDark);

                _compactStatusDot.Fill = emBright;
                _compactStatusHalo.Fill = emHalo;
                _compactMicBtn.SetPalette(emFill, emHover, emFill, emHover);
                _compactStatusText.Foreground = emBright;
                _compactStatusText.FontWeight = FontWeights.Medium;
                SetAudioBarBrushes(emBright, emFill);

                if (_expandedBuilt)
                {
                    _statusDot.Fill = emBright;
                    _statusHalo.Fill = emHalo;
                    _micHaloRing.BorderBrush = emHalo;
                    _micBtn.SetPalette(emFill, emHover, emFill, emHover);
                    _placeholder.Text = "Говорите задачу или введите текст…";
                    _footerStatus.Foreground = emBright;
                }
                SetMicIcons(MicGlyphKind.Normal, emInk);
            }
        }

        private void SetAudioBarBrushes(System.Windows.Media.Brush centerBrush, System.Windows.Media.Brush outerBrush)
        {
            for (int i = 0; i < 4; i++)
            {
                bool isCenter = (i == 1 || i == 2);
                System.Windows.Media.Brush b = isCenter ? centerBrush : outerBrush;
                if (_compactAudioBarRects != null && _compactAudioBarRects[i] != null)
                {
                    _compactAudioBarRects[i].Fill = b;
                }
                if (_expandedBuilt && _audioBarRects != null && _audioBarRects[i] != null)
                {
                    _audioBarRects[i].Fill = b;
                }
            }
        }

        private bool IsWakeWordMode()
        {
            return string.Equals(_listeningMode, UserSettings.ModeWakeWord, StringComparison.OrdinalIgnoreCase);
        }

        private bool IsPushToTalkMode()
        {
            return string.Equals(_listeningMode, UserSettings.ModePushToTalk, StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeListeningMode(string mode)
        {
            if (string.Equals(mode, UserSettings.ModeWakeWord, StringComparison.OrdinalIgnoreCase))
            {
                return UserSettings.ModeWakeWord;
            }
            if (string.Equals(mode, UserSettings.ModePushToTalk, StringComparison.OrdinalIgnoreCase))
            {
                return UserSettings.ModePushToTalk;
            }
            return UserSettings.ModeSmartHandsFree;
        }

        private void ApplyTimedStatusLabels()
        {
            string detail = (_baseStatusDetail ?? "").Trim();
            if (ContainsLegacyRecognizingLabel(detail))
            {
                detail = "";
            }
            int elapsedSec = 0;
            string elapsedSuffix = "";

            if (!_qaRenderMode && (_currentState == CapsuleState.Working || _currentState == CapsuleState.Retrying) && _workStartTickMs > 0UL)
            {
                ulong diffMs = NativeMethods.GetTickCount64() - _workStartTickMs;
                elapsedSec = (int)(diffMs / 1000UL);
                if (elapsedSec >= 1)
                {
                    elapsedSuffix = " · " + elapsedSec + "\u00A0с";
                }
            }

            string footerTxt;
            string compactTxt;

            if (_livePartialActive && (_currentState == CapsuleState.Listening || _currentState == CapsuleState.Standby))
            {
                compactTxt = "«" + TruncateCompactLabelTail(_livePartialText, 24) + "»";
                footerTxt = "«" + TruncateCompactLabelTail(_livePartialText, 44) + "»";
            }
            else if (_currentState == CapsuleState.Listening)
            {
                if (!IsGenericListeningDetail(detail))
                {
                    footerTxt = detail;
                    compactTxt = TruncateCompactLabel(detail, 22);
                }
                else if (IsPushToTalkMode())
                {
                    footerTxt = "Запись · говорите команду";
                    compactTxt = "Говорите…";
                }
                else if (IsWakeWordMode())
                {
                    if (_wakeDialogOpen)
                    {
                        compactTxt = _wakeDialogRemainingSec > 0
                            ? ("Диалог · " + _wakeDialogRemainingSec + "\u00A0с")
                            : "Диалог";
                        footerTxt = _wakeDialogRemainingSec > 0
                            ? ("Диалог · " + _wakeDialogRemainingSec + "\u00A0с")
                            : "Диалог открыт · говорите команду";
                    }
                    else
                    {
                        compactTxt = "Скажите «Скайдайв»";
                        footerTxt = "Скажите «Скайдайв» · затем " + _dialogTimeoutSeconds + "\u00A0с диалога";
                    }
                }
                else
                {
                    compactTxt = "Слушаю всё";
                    footerTxt = "Слушаю всё · говорите команду";
                }
            }
            else if (_currentState == CapsuleState.Working)
            {
                string baseTxt = string.IsNullOrEmpty(detail) ? "Выполняю…" : detail;
                footerTxt = baseTxt + elapsedSuffix;
                compactTxt = TruncateCompactLabel(baseTxt, 18) + elapsedSuffix;
            }
            else if (_currentState == CapsuleState.Retrying)
            {
                string baseTxt = string.IsNullOrEmpty(detail) ? "Повторное подключение…" : detail;
                footerTxt = baseTxt + elapsedSuffix;
                compactTxt = TruncateCompactLabel(string.IsNullOrEmpty(detail) ? "Повтор…" : baseTxt, 16) + elapsedSuffix;
            }
            else if (_currentState == CapsuleState.Error)
            {
                footerTxt = string.IsNullOrEmpty(detail) ? "Ошибка · повторите команду" : detail;
                compactTxt = string.IsNullOrEmpty(detail) ? "Ошибка" : TruncateCompactLabel(detail, 20);
            }
            else
            {
                if (!IsGenericStandbyDetail(detail))
                {
                    footerTxt = detail;
                    compactTxt = TruncateCompactLabel(detail, 22);
                }
                else if (IsPushToTalkMode())
                {
                    string shortHk = ShortHotkey(_hotkeyLabel);
                    bool useShortHk = !string.IsNullOrEmpty(shortHk) &&
                                      !string.Equals(shortHk, "Трей", StringComparison.OrdinalIgnoreCase) &&
                                      shortHk.Length <= 16;
                    compactTxt = useShortHk ? ("Нажмите " + shortHk) : "По кнопке";
                    footerTxt = "По кнопке · нажмите микрофон или пишите";
                }
                else
                {
                    compactTxt = "Микрофон выкл";
                    footerTxt = "Микрофон выкл · нажмите, чтобы включить";
                }
            }

            _compactStatusText.Text = compactTxt;
            if (_expandedBuilt && _footerStatus != null)
            {
                _footerStatus.Text = footerTxt;
            }
        }

        private static bool IsGenericListeningDetail(string detail)
        {
            if (string.IsNullOrEmpty(detail)) return true;
            if (string.Equals(detail, "Слушаю", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(detail, "Слушаю всё", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(detail, "Слушаю (диалог)", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(detail, "Жду «Скайдайв»", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(detail, "Скажи «Скайдайв»", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(detail, "Скажите «Скайдайв»", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(detail, "Говорите…", StringComparison.OrdinalIgnoreCase)) return true;
            if (detail.StartsWith("Слушаю ·", StringComparison.OrdinalIgnoreCase)) return true;
            if (detail.StartsWith("Слушаю всё ·", StringComparison.OrdinalIgnoreCase)) return true;
            if (detail.StartsWith("Запись ·", StringComparison.OrdinalIgnoreCase)) return true;
            if (detail.StartsWith("Диалог", StringComparison.OrdinalIgnoreCase)) return true;
            if (detail.StartsWith("Остановлено", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool IsGenericStandbyDetail(string detail)
        {
            if (string.IsNullOrEmpty(detail)) return true;
            if (detail.StartsWith("Готов", StringComparison.OrdinalIgnoreCase)) return true;
            if (detail.StartsWith("Push-to-Talk", StringComparison.OrdinalIgnoreCase)) return true;
            if (detail.StartsWith("По кнопке", StringComparison.OrdinalIgnoreCase)) return true;
            if (detail.StartsWith("Жми ", StringComparison.OrdinalIgnoreCase)) return true;
            if (detail.StartsWith("Нажмите ", StringComparison.OrdinalIgnoreCase)) return true;
            if (detail.StartsWith("Микрофон выкл", StringComparison.OrdinalIgnoreCase)) return true;
            if (detail.StartsWith("Остановлено", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private void RefreshMicTooltips()
        {
            string tip;
            if (_currentState == CapsuleState.Listening)
            {
                if (IsPushToTalkMode())
                {
                    tip = "Идёт запись · нажмите или " + _hotkeyLabel + ", чтобы отправить";
                }
                else if (IsWakeWordMode())
                {
                    tip = _wakeDialogOpen
                        ? ("Диалог открыт · нажмите или " + _hotkeyLabel + ", чтобы выключить")
                        : ("Режим «Скайдайв» (диалог " + _dialogTimeoutSeconds + "\u00A0с) · нажмите или " + _hotkeyLabel + ", чтобы выключить");
                }
                else
                {
                    tip = "Свободные руки · нажмите или " + _hotkeyLabel + ", чтобы выключить";
                }
            }
            else if (_currentState == CapsuleState.Working)
            {
                tip = "Выполняю задачу · нажмите или " + _hotkeyLabel + ", чтобы остановить";
            }
            else if (_currentState == CapsuleState.Retrying)
            {
                tip = "Повторное подключение · нажмите или " + _hotkeyLabel + ", чтобы остановить";
            }
            else if (_currentState == CapsuleState.Error)
            {
                tip = "Ошибка · нажмите или " + _hotkeyLabel + ", чтобы включить микрофон";
            }
            else
            {
                if (IsPushToTalkMode())
                {
                    tip = "По кнопке · нажмите или " + _hotkeyLabel + ", чтобы начать запись";
                }
                else if (IsWakeWordMode())
                {
                    tip = "Режим «Скайдайв» выключен · нажмите или " + _hotkeyLabel + ", чтобы включить";
                }
                else
                {
                    tip = "Микрофон выключен · нажмите или " + _hotkeyLabel + ", чтобы включить";
                }
            }

            _compactMicBtn.ToolTip = tip;
            if (_expandedBuilt && _micBtn != null)
            {
                _micBtn.ToolTip = tip;
            }
        }

        // =========================================================================
        // AUDIO LEVEL METER (0 FPS IN SILENCE, INTERLOCKED THROTTLE)
        // =========================================================================
        public void UpdateAudioLevel(double level01)
        {
            if (double.IsNaN(level01) || double.IsInfinity(level01)) level01 = 0.0;
            if (level01 < 0.0) level01 = 0.0;
            else if (level01 > 1.0) level01 = 1.0;

            if (!_qaRenderMode)
            {
                // Deadband fast-path: 0 Dispatcher wakes in silence once settled!
                if (_barsAtRest && level01 < 0.02)
                {
                    return;
                }

                // Throttle active frames to <= 12.5 Hz (>= 80ms), always letting final 0.0 settle through
                if (level01 >= 0.02)
                {
                    ulong now = NativeMethods.GetTickCount64();
                    ulong last = (ulong)Interlocked.Read(ref _lastAudioUiTickMs);
                    if (now >= last && (now - last) < AudioUiThrottleMs)
                    {
                        return;
                    }
                }
            }

            if (Dispatcher == null || _isClosed) return;

            if (!Dispatcher.CheckAccess())
            {
                lock (_audioLevelLock)
                {
                    _pendingAudioLevel = level01;
                }
                if (Interlocked.CompareExchange(ref _audioLevelDispatchPending, 1, 0) == 0)
                {
                    try
                    {
                        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(ApplyPendingAudioLevel));
                    }
                    catch
                    {
                        Interlocked.Exchange(ref _audioLevelDispatchPending, 0);
                    }
                }
                return;
            }

            ApplyAudioLevelOnUi(level01);
        }

        public void SetInputTextForQa(string text)
        {
            if (_modePopoverVisible) HideModePopover();
            EnsureExpandedSurfaceBuilt();
            string val = text ?? "";
            if (!string.IsNullOrEmpty(val) && !_isExpanded)
            {
                _isExpanded = true;
                ApplyCompactVisual();
            }

            _suppressDraftReset = true;
            try
            {
                _input.Text = val;
            }
            finally
            {
                _suppressDraftReset = false;
            }

            bool hasText = !string.IsNullOrEmpty(val);
            _placeholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
            UpdateSendButtonVisual(hasText);
        }

        // =========================================================================
        // ANSWER CARD (PIN HISTORY 5 ITEMS, ADAPTIVE 460..600, SINGLE SCROLL)
        // =========================================================================
        public void ShowAnswer(string answerText)
        {
            ShowAnswer(answerText, null, AnswerCardSeverity.Normal);
        }

        public void ShowAnswer(string answerText, string userTranscript, AnswerCardSeverity severity)
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                string capAns = answerText;
                string capTr = userTranscript;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate { ShowAnswer(capAns, capTr, severity); }));
                }
                catch { }
                return;
            }

            string clean = NormalizeAnswerText(answerText);
            if (string.IsNullOrEmpty(clean)) return;

            EnsureAnswerSurfaceBuilt();

            string cleanTr = (userTranscript ?? "").Trim();
            bool preservePinnedView = _answerPinned && _answerVisible && !_answerHiding && !_qaRenderMode;

            PushAnswerHistory(clean, cleanTr, severity, preservePinnedView);

            if (preservePinnedView)
            {
                // Keep the pinned answer intact and highlight `›` so user sees the newer reply!
                _hasUnreadNewerAnswer = true;
                UpdateAnswerHistoryNavVisual();
                return;
            }

            _answerHistoryIndex = _answerHistory.Count - 1;
            _hasUnreadNewerAnswer = false;
            _answerAnimGen++;
            _answerHiding = false;

            ApplyAnswerCardContent(clean, cleanTr, severity);
            UpdateAnswerHistoryNavVisual();

            if (_copyFeedbackTimer != null) _copyFeedbackTimer.Stop();
            ApplyCopyFeedbackVisual(false);

            if (_qaRenderMode)
            {
                _answerVisible = true;
                _answerOuterRim.BeginAnimation(OpacityProperty, null);
                _answerSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
                _answerSlideTransform.Y = 0.0;
                _answerOuterRim.Opacity = 1.0;
                _answerOuterRim.Visibility = Visibility.Visible;
                return;
            }

            bool wasVisible = _answerVisible && _answerOuterRim.Visibility == Visibility.Visible;
            _answerVisible = true;
            UpdateDualSurfaceOrder();
            _answerOuterRim.Visibility = Visibility.Visible;
            ApplyWindowExStyles();
            UpdateAltBypassTimer();

            double slideStartY = IsBottomAnchored() ? 6.0 : -6.0;

            if (!IsVisible)
            {
                _answerOuterRim.BeginAnimation(OpacityProperty, null);
                _answerSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
                _answerSlideTransform.Y = 0.0;
                _answerOuterRim.Opacity = 1.0;
            }
            else if (!wasVisible)
            {
                _answerOuterRim.BeginAnimation(OpacityProperty, null);
                _answerSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
                _answerOuterRim.Opacity = 0.0;
                _answerSlideTransform.Y = slideStartY;

                var fadeIn = new DoubleAnimation(0.0, 1.0, new Duration(TimeSpan.FromMilliseconds(170)))
                {
                    EasingFunction = EaseOutCubic
                };
                var slide = new DoubleAnimation(slideStartY, 0.0, new Duration(TimeSpan.FromMilliseconds(190)))
                {
                    EasingFunction = EaseOutCubic
                };
                _answerOuterRim.BeginAnimation(OpacityProperty, fadeIn);
                _answerSlideTransform.BeginAnimation(TranslateTransform.YProperty, slide);
            }
            else
            {
                _answerSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
                _answerSlideTransform.Y = 0.0;
                var refreshFade = new DoubleAnimation(0.78, 1.0, new Duration(TimeSpan.FromMilliseconds(130)))
                {
                    EasingFunction = EaseOutCubic
                };
                _answerOuterRim.BeginAnimation(OpacityProperty, refreshFade);
            }

            if (_answerHideTimer != null)
            {
                _answerHideTimer.Stop();
                _answerHovered = _answerOuterRim.IsMouseOver;
                if (!_answerHovered && !_answerPinned && !ShouldSuppressAnswerAutoHide(severity) && _answerAutoHideSeconds > 0.0)
                {
                    double hideSec = (severity == AnswerCardSeverity.Error)
                        ? Math.Max(_answerAutoHideSeconds, 20.0)
                        : _answerAutoHideSeconds;
                    _answerHideTimer.Interval = TimeSpan.FromSeconds(hideSec);
                    _answerHideTimer.Start();
                }
            }
        }

        private void PushAnswerHistory(string cleanAnswer, string cleanTranscript, AnswerCardSeverity severity, bool protectCurrentIndex)
        {
            if (_answerHistory.Count > 0)
            {
                AnswerHistoryEntry last = _answerHistory[_answerHistory.Count - 1];
                if (string.Equals(last.AnswerText, cleanAnswer, StringComparison.Ordinal) &&
                    string.Equals(last.UserTranscript, cleanTranscript, StringComparison.Ordinal) &&
                    last.Severity == severity)
                {
                    return;
                }
            }

            if (_answerHistory.Count >= MaxAnswerHistory)
            {
                int removeIdx = 0;
                if (protectCurrentIndex && _answerHistoryIndex == 0 && _answerHistory.Count > 1)
                {
                    removeIdx = 1;
                }
                _answerHistory.RemoveAt(removeIdx);
                if (_answerHistoryIndex > removeIdx)
                {
                    _answerHistoryIndex--;
                }
                else if (_answerHistoryIndex >= _answerHistory.Count)
                {
                    _answerHistoryIndex = _answerHistory.Count - 1;
                }
            }

            _answerHistory.Add(new AnswerHistoryEntry
            {
                AnswerText = cleanAnswer,
                UserTranscript = cleanTranscript,
                Severity = severity
            });
        }

        private void OnPrevAnswerClicked()
        {
            if (_answerHistory.Count <= 1 || _answerHistoryIndex <= 0) return;
            _answerHistoryIndex--;
            DisplayHistoryEntry(_answerHistoryIndex);
        }

        private void OnNextAnswerClicked()
        {
            if (_answerHistory.Count <= 1 || _answerHistoryIndex >= _answerHistory.Count - 1) return;
            _answerHistoryIndex++;
            if (_answerHistoryIndex == _answerHistory.Count - 1)
            {
                _hasUnreadNewerAnswer = false;
            }
            DisplayHistoryEntry(_answerHistoryIndex);
        }

        private void DisplayHistoryEntry(int index)
        {
            if (index < 0 || index >= _answerHistory.Count) return;
            AnswerHistoryEntry entry = _answerHistory[index];
            ApplyAnswerCardContent(entry.AnswerText, entry.UserTranscript, entry.Severity);
            UpdateAnswerHistoryNavVisual();
        }

        private void UpdateAnswerHistoryNavVisual()
        {
            if (!_answerBuilt || _historyNavPanel == null) return;

            int count = _answerHistory.Count;
            if (count <= 1)
            {
                _historyNavPanel.Visibility = Visibility.Collapsed;
                return;
            }

            _historyNavPanel.Visibility = Visibility.Visible;
            int idx = _answerHistoryIndex;
            if (idx < 0) idx = count - 1;
            if (idx >= count) idx = count - 1;
            _historyCounterText.Text = (idx + 1) + "/" + count;

            bool canPrev = idx > 0;
            bool canNext = idx < count - 1;

            _prevAnswerIcon.Stroke = StudioTokens.Brush(canPrev ? StudioTokens.InkSecondary : StudioTokens.DividerHairline);
            _prevAnswerBtn.Opacity = canPrev ? 1.0 : 0.45;
            _prevAnswerBtn.SetPalette(
                StudioTokens.Brush(StudioTokens.AnswerActionBg),
                StudioTokens.Brush(StudioTokens.ElevatedHover),
                StudioTokens.Brush(StudioTokens.AnswerActionBorder),
                StudioTokens.Brush(StudioTokens.BorderTranslucentHover));

            if (canNext && _hasUnreadNewerAnswer)
            {
                _nextAnswerIcon.Stroke = StudioTokens.Brush(StudioTokens.EmeraldBright);
                _nextAnswerBtn.Opacity = 1.0;
                _nextAnswerBtn.ToolTip = "Новый ответ (" + count + "/" + count + ")";
                _nextAnswerBtn.SetPalette(
                    StudioTokens.Brush(StudioTokens.EmeraldSurface),
                    StudioTokens.Brush(StudioTokens.EmeraldSurface),
                    StudioTokens.Brush(StudioTokens.EmeraldBorder),
                    StudioTokens.Brush(StudioTokens.EmeraldBright));
            }
            else
            {
                _nextAnswerIcon.Stroke = StudioTokens.Brush(canNext ? StudioTokens.InkSecondary : StudioTokens.DividerHairline);
                _nextAnswerBtn.Opacity = canNext ? 1.0 : 0.45;
                _nextAnswerBtn.ToolTip = "Следующий ответ";
                _nextAnswerBtn.SetPalette(
                    StudioTokens.Brush(StudioTokens.AnswerActionBg),
                    StudioTokens.Brush(StudioTokens.ElevatedHover),
                    StudioTokens.Brush(StudioTokens.AnswerActionBorder),
                    StudioTokens.Brush(StudioTokens.BorderTranslucentHover));
            }
        }

        public void HideAnswer()
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                try
                {
                    Dispatcher.BeginInvoke(new Action(HideAnswer));
                }
                catch { }
                return;
            }

            if (_answerHideTimer != null) _answerHideTimer.Stop();
            if (_copyFeedbackTimer != null) _copyFeedbackTimer.Stop();

            if (!_answerBuilt || (!_answerVisible && _answerOuterRim.Visibility == Visibility.Collapsed))
            {
                return;
            }

            int hideGen = ++_answerAnimGen;
            if (_qaRenderMode || !IsVisible)
            {
                CollapseAnswerImmediate();
                return;
            }

            _answerHiding = true;
            double startOpacity = _answerOuterRim.Opacity;
            if (startOpacity <= 0.02)
            {
                CollapseAnswerImmediate();
                return;
            }

            var fadeOut = new DoubleAnimation(startOpacity, 0.0, new Duration(TimeSpan.FromMilliseconds(140)))
            {
                EasingFunction = EaseInCubic
            };
            fadeOut.Completed += delegate
            {
                if (hideGen != _answerAnimGen || !_answerHiding) return;
                CollapseAnswerImmediate();
            };
            _answerOuterRim.BeginAnimation(OpacityProperty, fadeOut);
        }

        public void HideAnswerCardSafe()
        {
            if (!_qaRenderMode && Dispatcher != null && !Dispatcher.CheckAccess())
            {
                try
                {
                    Dispatcher.BeginInvoke(new Action(HideAnswerCardSafe));
                }
                catch { }
                return;
            }

            if (_isClosed) return;
            if (_answerPinned) return;
            HideAnswer();
            if (_qaRenderMode)
            {
                RefreshQaRootLayout();
            }
        }

        public void ShowAnswerForQa(string text)
        {
            ShowAnswerForQa(text, null, AnswerCardSeverity.Normal);
        }

        public void ShowAnswerForQa(string text, string userTranscript, AnswerCardSeverity severity)
        {
            EnsureAnswerSurfaceBuilt();

            string clean = NormalizeAnswerText(text);
            if (string.IsNullOrEmpty(clean))
            {
                CollapseAnswerImmediate();
                return;
            }

            _answerHistory.Clear();
            _answerHistory.Add(new AnswerHistoryEntry
            {
                AnswerText = clean,
                UserTranscript = (userTranscript ?? "").Trim(),
                Severity = severity
            });
            _answerHistoryIndex = 0;
            _hasUnreadNewerAnswer = false;

            _answerAnimGen++;
            _answerHiding = false;
            _answerVisible = true;
            _answerPinned = false;
            ApplyPinVisual(false);
            ApplyAnswerCardContent(clean, userTranscript, severity);
            UpdateAnswerHistoryNavVisual();

            if (_answerHideTimer != null) _answerHideTimer.Stop();
            if (_copyFeedbackTimer != null) _copyFeedbackTimer.Stop();
            ApplyCopyFeedbackVisual(false);

            _answerOuterRim.BeginAnimation(OpacityProperty, null);
            _answerSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
            _answerSlideTransform.Y = 0.0;
            _answerOuterRim.Opacity = 1.0;
            _answerOuterRim.Visibility = Visibility.Visible;
        }

        private void ApplyAnswerCardContent(string cleanAnswer, string userTranscript, AnswerCardSeverity severity)
        {
            _currentAnswerText = cleanAnswer;
            _currentUserTranscript = (userTranscript ?? "").Trim();
            _currentAnswerSeverity = severity;

            _answerTextBox.Text = cleanAnswer;
            _answerTextBox.ScrollToHome();
            _answerTextBox.ScrollToVerticalOffset(0.0);

            bool hasTranscript = !string.IsNullOrEmpty(_currentUserTranscript);
            bool isMultiLineNoTranscript = !hasTranscript && (cleanAnswer.IndexOf('\n') >= 0 || cleanAnswer.Length > 42);

            if (hasTranscript)
            {
                if (severity == AnswerCardSeverity.Error)
                {
                    _answerFallbackHeaderText.Text = "Ошибка";
                    _answerFallbackHeaderText.Foreground = StudioTokens.Brush(StudioTokens.CoralBright);
                }
                else if (severity == AnswerCardSeverity.Warning)
                {
                    _answerFallbackHeaderText.Text = "Предупреждение";
                    _answerFallbackHeaderText.Foreground = StudioTokens.Brush(StudioTokens.AmberBright);
                }
                else
                {
                    _answerFallbackHeaderText.Text = "Ответ";
                    _answerFallbackHeaderText.Foreground = StudioTokens.Brush(StudioTokens.InkSecondary);
                }
                _answerFallbackHeaderText.Visibility = Visibility.Visible;

                _transcriptHeaderText.Text = "Вы: «" + _currentUserTranscript + "»";
                _transcriptHeaderRow.Visibility = Visibility.Visible;
                _transcriptHeaderContainer.Visibility = Visibility.Visible;
                if (_transcriptScrollViewer != null)
                {
                    _transcriptScrollViewer.ScrollToTop();
                }

                Grid.SetRow(_answerTextBox, 2);
                Grid.SetColumn(_answerTextBox, 1);
                Grid.SetColumnSpan(_answerTextBox, 2);
                _answerTextBox.Margin = new Thickness(0);
            }
            else if (isMultiLineNoTranscript)
            {
                _transcriptHeaderText.Text = "";
                _transcriptHeaderRow.Visibility = Visibility.Collapsed;
                _transcriptHeaderContainer.Visibility = Visibility.Collapsed;

                if (severity == AnswerCardSeverity.Error)
                {
                    _answerFallbackHeaderText.Text = "Ошибка";
                    _answerFallbackHeaderText.Foreground = StudioTokens.Brush(StudioTokens.CoralBright);
                }
                else if (severity == AnswerCardSeverity.Warning)
                {
                    _answerFallbackHeaderText.Text = "Предупреждение";
                    _answerFallbackHeaderText.Foreground = StudioTokens.Brush(StudioTokens.AmberBright);
                }
                else
                {
                    _answerFallbackHeaderText.Text = "Ответ";
                    _answerFallbackHeaderText.Foreground = StudioTokens.Brush(StudioTokens.InkSecondary);
                }
                _answerFallbackHeaderText.Visibility = Visibility.Visible;

                Grid.SetRow(_answerTextBox, 2);
                Grid.SetColumn(_answerTextBox, 1);
                Grid.SetColumnSpan(_answerTextBox, 2);
                _answerTextBox.Margin = new Thickness(0, 8, 0, 0);
            }
            else
            {
                // Sleek single-row layout for short responses with no transcript
                _transcriptHeaderText.Text = "";
                _transcriptHeaderRow.Visibility = Visibility.Collapsed;
                _transcriptHeaderContainer.Visibility = Visibility.Collapsed;
                _answerFallbackHeaderText.Visibility = Visibility.Collapsed;

                Grid.SetRow(_answerTextBox, 0);
                Grid.SetColumn(_answerTextBox, 1);
                Grid.SetColumnSpan(_answerTextBox, 1);
                _answerTextBox.Margin = new Thickness(0, 3, 0, 2);
            }

            if (severity == AnswerCardSeverity.Error)
            {
                _answerAccentPill.Background = StudioTokens.Brush(StudioTokens.CoralBright);
                _answerCard.BorderBrush = StudioTokens.Brush(StudioTokens.CoralBorder);
                _retryIconPath.Stroke = StudioTokens.Brush(StudioTokens.CoralBright);
                _retryAnswerBtn.SetPalette(
                    StudioTokens.Brush(StudioTokens.CoralSurface),
                    StudioTokens.Brush(StudioTokens.CoralSurfaceHover),
                    StudioTokens.Brush(StudioTokens.CoralBorder),
                    StudioTokens.Brush(StudioTokens.CoralBright));
                _retryAnswerBtn.Visibility = hasTranscript ? Visibility.Visible : Visibility.Collapsed;
            }
            else if (severity == AnswerCardSeverity.Warning)
            {
                _answerAccentPill.Background = StudioTokens.Brush(StudioTokens.AmberBright);
                _answerCard.BorderBrush = StudioTokens.Brush(StudioTokens.AmberBorder);
                _retryIconPath.Stroke = StudioTokens.Brush(StudioTokens.AmberBright);
                _retryAnswerBtn.SetPalette(
                    StudioTokens.Brush(StudioTokens.AmberSurface),
                    StudioTokens.Brush(StudioTokens.AmberSurfaceHover),
                    StudioTokens.Brush(StudioTokens.AmberBorder),
                    StudioTokens.Brush(StudioTokens.AmberBright));
                _retryAnswerBtn.Visibility = hasTranscript ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                _answerAccentPill.Background = StudioTokens.Brush(StudioTokens.EmeraldBright);
                _answerCard.BorderBrush = StudioTokens.Brush(StudioTokens.BorderSpecularInner);
                _retryAnswerBtn.Visibility = Visibility.Collapsed;
            }
        }

        private void OnAnswerCardBubbledMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled || !_answerBuilt) return;
            if (_transcriptScrollViewer != null &&
                _transcriptHeaderContainer != null &&
                _transcriptHeaderContainer.Visibility == Visibility.Visible &&
                _transcriptScrollViewer.IsMouseOver &&
                _transcriptScrollViewer.ScrollableHeight > 0.0)
            {
                double nextTr = _transcriptScrollViewer.VerticalOffset - (e.Delta / 3.0);
                if (nextTr < 0.0) nextTr = 0.0;
                if (nextTr > _transcriptScrollViewer.ScrollableHeight) nextTr = _transcriptScrollViewer.ScrollableHeight;
                _transcriptScrollViewer.ScrollToVerticalOffset(nextTr);
                e.Handled = true;
                return;
            }
            if (_answerTextBox == null) return;
            if (_answerTextBox.ExtentHeight > _answerTextBox.ViewportHeight)
            {
                double nextOffset = _answerTextBox.VerticalOffset - (e.Delta / 3.0);
                if (nextOffset < 0.0) nextOffset = 0.0;
                double maxOffset = Math.Max(0.0, _answerTextBox.ExtentHeight - _answerTextBox.ViewportHeight);
                if (nextOffset > maxOffset) nextOffset = maxOffset;
                _answerTextBox.ScrollToVerticalOffset(nextOffset);
                e.Handled = true;
            }
        }

        private bool ShouldSuppressAnswerAutoHide(AnswerCardSeverity severity)
        {
            return _missionProgressAwaitingUser && severity == AnswerCardSeverity.Warning;
        }

        private void ResumeAnswerAutoHideIfEligible()
        {
            if (_qaRenderMode || _answerHideTimer == null || _answerHideTimer.IsEnabled)
            {
                return;
            }
            if (_answerVisible && !_answerHiding && !_answerPinned && !_answerHovered &&
                !ShouldSuppressAnswerAutoHide(_currentAnswerSeverity) && _answerAutoHideSeconds > 0.0)
            {
                _answerHideTimer.Interval = TimeSpan.FromSeconds(AnswerResumeHideSeconds);
                _answerHideTimer.Start();
            }
        }

        private void CollapseAnswerImmediate()
        {
            _answerHiding = false;
            _answerVisible = false;
            _answerHovered = false;
            _answerPinned = false;
            _hasUnreadNewerAnswer = false;
            _currentAnswerSeverity = AnswerCardSeverity.Normal;
            if (_answerBuilt && _answerOuterRim != null)
            {
                _answerOuterRim.BeginAnimation(OpacityProperty, null);
                _answerSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
                _answerSlideTransform.Y = 0.0;
                _answerOuterRim.Opacity = 0.0;
                _answerOuterRim.Visibility = Visibility.Collapsed;
                ApplyPinVisual(false);
                ApplyCopyFeedbackVisual(false);
            }
            ApplyWindowExStyles();
            UpdateAltBypassTimer();
        }

        private void OnAnswerHideTimerTick(object sender, EventArgs e)
        {
            if (_answerHideTimer != null) _answerHideTimer.Stop();
            if (_answerHovered || _answerPinned || ShouldSuppressAnswerAutoHide(_currentAnswerSeverity)) return;
            HideAnswer();
        }

        private void OnAnswerCardMouseEnter(object sender, MouseEventArgs e)
        {
            _answerHovered = true;
            if (_answerHideTimer != null) _answerHideTimer.Stop();
            if (_answerHiding && _answerBuilt && _answerOuterRim != null)
            {
                _answerAnimGen++;
                _answerHiding = false;
                _answerVisible = true;
                var restore = new DoubleAnimation(_answerOuterRim.Opacity, 1.0, new Duration(TimeSpan.FromMilliseconds(120)))
                {
                    EasingFunction = EaseOutCubic
                };
                _answerOuterRim.BeginAnimation(OpacityProperty, restore);
            }
        }

        private void OnAnswerCardMouseLeave(object sender, MouseEventArgs e)
        {
            _answerHovered = false;
            if (_answerVisible && !_answerHiding && !_answerPinned && !ShouldSuppressAnswerAutoHide(_currentAnswerSeverity) && _answerAutoHideSeconds > 0.0 && _answerHideTimer != null)
            {
                _answerHideTimer.Stop();
                _answerHideTimer.Interval = TimeSpan.FromSeconds(AnswerResumeHideSeconds);
                _answerHideTimer.Start();
            }
        }

        private void OnRetryAnswerClicked()
        {
            RememberExternalWindowSafe();
            string retryCmd = (_currentUserTranscript ?? "").Trim();
            if (string.IsNullOrEmpty(retryCmd)) return;
            if (RetryRequested != null)
            {
                RetryRequested(retryCmd);
            }
        }

        private void OnEditTranscriptClicked()
        {
            RememberExternalWindowSafe();
            string tr = _currentUserTranscript ?? "";
            FocusInputWithText(tr, true);
            if (EditTranscriptRequested != null)
            {
                EditTranscriptRequested(tr);
            }
        }

        private void OnPinAnswerClicked()
        {
            _answerPinned = !_answerPinned;
            ApplyPinVisual(_answerPinned);
            if (_answerHideTimer != null)
            {
                if (_answerPinned || ShouldSuppressAnswerAutoHide(_currentAnswerSeverity))
                {
                    _answerHideTimer.Stop();
                }
                else if (!_answerHovered && _answerAutoHideSeconds > 0.0)
                {
                    _answerHideTimer.Stop();
                    _answerHideTimer.Interval = TimeSpan.FromSeconds(AnswerResumeHideSeconds);
                    _answerHideTimer.Start();
                }
            }
        }

        private void ApplyPinVisual(bool pinned)
        {
            if (!_answerBuilt || _pinIconPath == null || _pinAnswerBtn == null) return;
            if (pinned)
            {
                _pinIconPath.Stroke = StudioTokens.Brush(StudioTokens.EmeraldBright);
                _pinAnswerBtn.ToolTip = "Открепить ответ";
                _pinAnswerBtn.SetPalette(
                    StudioTokens.Brush(StudioTokens.EmeraldSurface),
                    StudioTokens.Brush(StudioTokens.EmeraldSurface),
                    StudioTokens.Brush(StudioTokens.EmeraldBorder),
                    StudioTokens.Brush(StudioTokens.EmeraldBright));
            }
            else
            {
                _pinIconPath.Stroke = StudioTokens.Brush(StudioTokens.InkSecondary);
                _pinAnswerBtn.ToolTip = "Закрепить ответ";
                _pinAnswerBtn.SetPalette(
                    StudioTokens.Brush(StudioTokens.AnswerActionBg),
                    StudioTokens.Brush(StudioTokens.ElevatedHover),
                    StudioTokens.Brush(StudioTokens.AnswerActionBorder),
                    StudioTokens.Brush(StudioTokens.BorderTranslucentHover));
            }
        }

        private void OnCopyAnswerClicked()
        {
            string text = _currentAnswerText;
            if (string.IsNullOrEmpty(text)) return;

            if (TryCopyToClipboardNoSleep(text))
            {
                ApplyCopyFeedbackVisual(true);
                if (_copyFeedbackTimer != null)
                {
                    _copyFeedbackTimer.Stop();
                    _copyFeedbackTimer.Start();
                }
            }
        }

        private void OnCopyFeedbackTimerTick(object sender, EventArgs e)
        {
            if (_copyFeedbackTimer != null) _copyFeedbackTimer.Stop();
            ApplyCopyFeedbackVisual(false);
        }

        private void ApplyCopyFeedbackVisual(bool copied)
        {
            if (!_answerBuilt || _copyIconPath == null || _copiedCheckPath == null || _copyAnswerBtn == null) return;
            if (copied)
            {
                _copyIconPath.Visibility = Visibility.Collapsed;
                _copiedCheckPath.Visibility = Visibility.Visible;
                _copyAnswerBtn.ToolTip = "Скопировано";
                _copyAnswerBtn.SetPalette(
                    StudioTokens.Brush(StudioTokens.EmeraldSurface),
                    StudioTokens.Brush(StudioTokens.EmeraldSurface),
                    StudioTokens.Brush(StudioTokens.EmeraldBorder),
                    StudioTokens.Brush(StudioTokens.EmeraldBright));
            }
            else
            {
                _copiedCheckPath.Visibility = Visibility.Collapsed;
                _copyIconPath.Visibility = Visibility.Visible;
                _copyAnswerBtn.ToolTip = "Копировать ответ";
                _copyAnswerBtn.SetPalette(
                    StudioTokens.Brush(StudioTokens.AnswerActionBg),
                    StudioTokens.Brush(StudioTokens.ElevatedHover),
                    StudioTokens.Brush(StudioTokens.AnswerActionBorder),
                    StudioTokens.Brush(StudioTokens.BorderTranslucentHover));
            }
        }

        // Zero blocking sleep on UI thread
        private static bool TryCopyToClipboardNoSleep(string text)
        {
            try
            {
                System.Windows.Clipboard.SetDataObject(text, true);
                return true;
            }
            catch
            {
                try
                {
                    System.Windows.Clipboard.SetText(text);
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        private static string NormalizeAnswerText(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string normalized = raw.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            while (normalized.IndexOf("\n\n\n", StringComparison.Ordinal) >= 0)
            {
                normalized = normalized.Replace("\n\n\n", "\n\n");
            }
            return normalized;
        }

        private static string TruncateCompactLabel(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string t = text.Trim();
            if (t.Length > maxChars)
            {
                return t.Substring(0, maxChars - 1).TrimEnd() + "…";
            }
            return t;
        }

        private static string TruncateCompactLabelTail(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string t = text.Trim();
            if (t.Length <= maxChars) return t;
            if (maxChars <= 2) return t.Substring(t.Length - maxChars);
            string tail = t.Substring(t.Length - (maxChars - 1)).TrimStart();
            return "…" + tail;
        }

        private static string SanitizeInlineLiveText(string raw, int maxChars, bool takeTail)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string scrubbed = SecurityPolicy.ScrubSecretsForLog(raw);
            var sb = new StringBuilder(scrubbed.Length);
            bool prevSpace = true;
            for (int i = 0; i < scrubbed.Length; i++)
            {
                char c = scrubbed[i];
                if (c < 0x20 || char.IsWhiteSpace(c))
                {
                    if (!prevSpace && sb.Length > 0)
                    {
                        sb.Append(' ');
                        prevSpace = true;
                    }
                    continue;
                }
                sb.Append(c);
                prevSpace = false;
            }
            string clean = sb.ToString().Trim();
            if (maxChars > 0 && clean.Length > maxChars)
            {
                clean = takeTail
                    ? clean.Substring(clean.Length - maxChars).TrimStart()
                    : clean.Substring(0, maxChars).TrimEnd();
            }
            return clean;
        }

        private static string ShortHotkey(string label)
        {
            if (string.IsNullOrEmpty(label)) return "";
            return label.Replace(" + ", "+").Trim();
        }

        private static string NormalizeAnchorPreset(string preset)
        {
            if (string.IsNullOrEmpty(preset)) return "BottomCenter";
            if (string.Equals(preset, "BottomCenter", StringComparison.OrdinalIgnoreCase)) return "BottomCenter";
            if (string.Equals(preset, "BottomLeft", StringComparison.OrdinalIgnoreCase)) return "BottomLeft";
            if (string.Equals(preset, "BottomRight", StringComparison.OrdinalIgnoreCase)) return "BottomRight";
            if (string.Equals(preset, "TopRight", StringComparison.OrdinalIgnoreCase)) return "TopRight";
            if (string.Equals(preset, "TopCenter", StringComparison.OrdinalIgnoreCase)) return "TopCenter";
            if (string.Equals(preset, "Custom", StringComparison.OrdinalIgnoreCase)) return "Custom";
            return "BottomCenter";
        }

        private static string FormatHotkeyLabel(uint mods, uint vk)
        {
            var sb = new StringBuilder(32);
            if ((mods & NativeMethods.MOD_CONTROL) != 0u) AppendHotkeyPart(sb, "Ctrl");
            if ((mods & NativeMethods.MOD_ALT) != 0u) AppendHotkeyPart(sb, "Alt");
            if ((mods & NativeMethods.MOD_SHIFT) != 0u) AppendHotkeyPart(sb, "Shift");
            if ((mods & ModWin) != 0u) AppendHotkeyPart(sb, "Win");

            string keyName;
            if (vk == NativeMethods.VK_SPACE) keyName = "Space";
            else if (vk >= 0x41u && vk <= 0x5Au) keyName = ((char)vk).ToString();
            else if (vk >= 0x30u && vk <= 0x39u) keyName = ((char)vk).ToString();
            else if (vk >= 0x70u && vk <= 0x7Bu) keyName = "F" + (vk - 0x6Fu);
            else if (vk == 0x09u) keyName = "Tab";
            else if (vk == 0xC0u) keyName = "`";
            else keyName = KeyInterop.KeyFromVirtualKey((int)vk).ToString();

            AppendHotkeyPart(sb, keyName);
            return sb.ToString();
        }

        private static void AppendHotkeyPart(StringBuilder sb, string part)
        {
            if (string.IsNullOrEmpty(part)) return;
            if (sb.Length > 0) sb.Append(" + ");
            sb.Append(part);
        }

        private static IEasingFunction CreateCubicEase(EasingMode mode)
        {
            var ease = new CubicEase { EasingMode = mode };
            ease.Freeze();
            return ease;
        }

        private void ApplyPendingAudioLevel()
        {
            double level;
            lock (_audioLevelLock)
            {
                level = _pendingAudioLevel;
            }
            Interlocked.Exchange(ref _audioLevelDispatchPending, 0);
            if (_isClosed) return;
            ApplyAudioLevelOnUi(level);
        }

        private void ApplyAudioLevelOnUi(double level01)
        {
            if (_qaRenderMode)
            {
                _qaLastAudioLevel = level01;
            }
            if (_currentState != CapsuleState.Listening) return;

            if (_qaRenderMode)
            {
                double shaped = Math.Sqrt(level01);
                for (int i = 0; i < 4; i++)
                {
                    double sy = ClampBarScale(BarBaseScales[i] + BarMaxDeltaScales[i] * shaped * BarQaProfile[i]);
                    SetBarScale(i, sy);
                }
                _barsAtRest = (level01 < 0.02);
                return;
            }

            // Explicit zero / silence settle -> immediately settle once to rest so 0 UI touches occur in silence!
            if (level01 <= 0.001 || (level01 < 0.02 && _smoothedAudioLevel < 0.015))
            {
                if (!_barsAtRest)
                {
                    _smoothedAudioLevel = 0.0;
                    ResetAudioBarsToRest();
                }
                return;
            }

            ulong now = NativeMethods.GetTickCount64();
            ulong last = (ulong)Interlocked.Read(ref _lastAudioUiTickMs);
            if (now >= last && (now - last) < AudioUiThrottleMs)
            {
                return;
            }
            Interlocked.Exchange(ref _lastAudioUiTickMs, (long)now);

            double alpha = (level01 > _smoothedAudioLevel) ? 0.72 : 0.42;
            _smoothedAudioLevel = _smoothedAudioLevel * (1.0 - alpha) + level01 * alpha;

            if (level01 < 0.02 && _smoothedAudioLevel < 0.015)
            {
                _smoothedAudioLevel = 0.0;
                ResetAudioBarsToRest();
                return;
            }

            _barsAtRest = false;
            _audioPhase++;

            double energy = Math.Sqrt(_smoothedAudioLevel);
            for (int i = 0; i < 4; i++)
            {
                double wave = 0.88 + 0.16 * Math.Sin(_audioPhase * 0.85 + i * 1.35);
                double sy = ClampBarScale(BarBaseScales[i] + BarMaxDeltaScales[i] * energy * wave);
                SetBarScale(i, sy);
            }
        }

        private static double ClampBarScale(double sy)
        {
            if (sy < 0.20) return 0.20;
            if (sy > 1.0) return 1.0;
            return Math.Round(sy, 3);
        }

        private void SetBarScale(int index, double sy)
        {
            if (_expandedBuilt && _audioBarScales != null && _audioBarScales[index] != null)
            {
                _audioBarScales[index].ScaleY = sy;
            }
            if (_compactAudioBarScales != null && _compactAudioBarScales[index] != null)
            {
                _compactAudioBarScales[index].ScaleY = sy;
            }
        }

        private void ResetAudioBarsToRest()
        {
            for (int i = 0; i < 4; i++)
            {
                SetBarScale(i, BarRestScales[i]);
            }
            _barsAtRest = true;
        }

        private static StackPanel BuildAudioBarsPanel(out ScaleTransform[] scales, out System.Windows.Shapes.Rectangle[] rects)
        {
            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };

            scales = new ScaleTransform[4];
            rects = new System.Windows.Shapes.Rectangle[4];
            for (int i = 0; i < 4; i++)
            {
                bool isCenterBar = (i == 1 || i == 2);
                var st = new ScaleTransform(1.0, BarRestScales[i]);
                scales[i] = st;

                // CONSTANT Height = 16.0 -> 0 layout / SizeToContent passes! Animated ONLY via ScaleTransform.ScaleY!
                var bar = new System.Windows.Shapes.Rectangle
                {
                    Width = 2.0,
                    Height = AudioBarFixedHeight,
                    RadiusX = 1.0,
                    RadiusY = 1.0,
                    Fill = StudioTokens.Brush(isCenterBar ? StudioTokens.EmeraldBright : StudioTokens.EmeraldFill),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(i == 0 ? 0.0 : 2.0, 0.0, 0.0, 0.0),
                    RenderTransformOrigin = new System.Windows.Point(0.5, 0.5),
                    RenderTransform = st,
                    SnapsToDevicePixels = true
                };
                rects[i] = bar;
                panel.Children.Add(bar);
            }
            return panel;
        }

        private void OnMicButtonClicked()
        {
            RememberExternalWindowSafe();
            if (_modePopoverVisible) HideModePopover();
            if (MicToggled != null) MicToggled();
        }

        private void OnSettingsButtonClicked()
        {
            RememberExternalWindowSafe();
            if (_modePopoverVisible) HideModePopover();
            if (SettingsHubRequested != null) SettingsHubRequested();
            else if (SettingsMenuRequested != null) SettingsMenuRequested();
        }

        private void OnSurfaceRightClickSettings(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            RememberExternalWindowSafe();
            if (_modePopoverVisible) HideModePopover();
            if (SettingsMenuRequested != null) SettingsMenuRequested();
        }

        private void RememberExternalWindowSafe()
        {
            if (_qaRenderMode) return;
            try
            {
                ScreenAndUia.RememberExternalForeground(WindowHandle);
            }
            catch { }
        }

        private void RestoreExternalFocusSafe()
        {
            if (_qaRenderMode) return;
            try
            {
                IntPtr target = ScreenAndUia.LastExternalHwnd;
                IntPtr self = WindowHandle;
                if (target != IntPtr.Zero && target != self && NativeMethods.IsWindow(target) && !NativeMethods.IsIconic(target))
                {
                    NativeMethods.SetForegroundWindow(target);
                }
            }
            catch { }
        }

        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                HandleEscapeKey();
            }
        }

        private void HandleEscapeKey()
        {
            if (_confirmVisible)
            {
                ResolveActiveConfirmation(false);
                RestoreExternalFocusSafe();
                return;
            }

            if (_modePopoverVisible)
            {
                HideModePopover();
                RestoreExternalFocusSafe();
                return;
            }

            if (_quickGuideVisible)
            {
                DismissQuickGuide(_quickGuideIsFirstRun);
                RestoreExternalFocusSafe();
                return;
            }

            if (_answerVisible)
            {
                _answerPinned = false;
                ApplyPinVisual(false);
                HideAnswer();
                if (!_isExpanded)
                {
                    _tempActivatedForText = false;
                    ApplyWindowExStyles();
                    RestoreExternalFocusSafe();
                }
                return;
            }

            if (_missionProgressVisible)
            {
                OnDismissMissionClicked();
                if (!_isExpanded)
                {
                    _tempActivatedForText = false;
                    ApplyWindowExStyles();
                    RestoreExternalFocusSafe();
                }
                return;
            }

            if (_compactMode && _isExpanded)
            {
                // Collapse to compact pill without canceling Working!
                _tempActivatedForText = false;
                SetCompactExpanded(false, false);
                RestoreExternalFocusSafe();
                return;
            }

            _tempActivatedForText = false;
            ApplyWindowExStyles();
            RestoreExternalFocusSafe();
            if (HideRequested != null) HideRequested();
        }

        private void OnInputPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                SubmitText();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                HandleEscapeKey();
            }
            else if (e.Key == Key.Up)
            {
                if (_commandHistory.Count == 0) return;
                e.Handled = true;
                if (_historyIndex == -1)
                {
                    _historyDraft = _input.Text ?? "";
                    _historyIndex = _commandHistory.Count - 1;
                }
                else if (_historyIndex > 0)
                {
                    _historyIndex--;
                }
                SetInputFromHistory(_commandHistory[_historyIndex]);
            }
            else if (e.Key == Key.Down)
            {
                if (_historyIndex == -1) return;
                e.Handled = true;
                if (_historyIndex < _commandHistory.Count - 1)
                {
                    _historyIndex++;
                    SetInputFromHistory(_commandHistory[_historyIndex]);
                }
                else
                {
                    _historyIndex = -1;
                    string draft = _historyDraft ?? "";
                    _historyDraft = "";
                    SetInputFromHistory(draft);
                }
            }
        }

        private void SetInputFromHistory(string text)
        {
            if (!_expandedBuilt || _input == null) return;
            _suppressDraftReset = true;
            try
            {
                _input.Text = text ?? "";
                _input.CaretIndex = _input.Text.Length;
            }
            finally
            {
                _suppressDraftReset = false;
            }
        }

        private void BuildPulseAnimation()
        {
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            ease.Freeze();

            var animCompactDot = new DoubleAnimation(0.18, 0.88, new Duration(TimeSpan.FromSeconds(1.35)))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = ease
            };
            Storyboard.SetTarget(animCompactDot, _compactStatusHalo);
            Storyboard.SetTargetProperty(animCompactDot, new PropertyPath(OpacityProperty));

            _pulseStory = new Storyboard();
            Timeline.SetDesiredFrameRate(_pulseStory, 8);
            _pulseStory.Children.Add(animCompactDot);

            if (_expandedBuilt && _statusHalo != null && _micHaloRing != null)
            {
                var animDot = new DoubleAnimation(0.18, 0.88, new Duration(TimeSpan.FromSeconds(1.35)))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = ease
                };
                var animRing = new DoubleAnimation(0.22, 0.80, new Duration(TimeSpan.FromSeconds(1.35)))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = ease
                };
                Storyboard.SetTarget(animDot, _statusHalo);
                Storyboard.SetTargetProperty(animDot, new PropertyPath(OpacityProperty));
                Storyboard.SetTarget(animRing, _micHaloRing);
                Storyboard.SetTargetProperty(animRing, new PropertyPath(OpacityProperty));
                _pulseStory.Children.Add(animDot);
                _pulseStory.Children.Add(animRing);
                _pulseIncludesExpanded = true;
            }
            else
            {
                _pulseIncludesExpanded = false;
            }
        }

        private void UpdateSendButtonVisual(bool hasText)
        {
            if (!_expandedBuilt || _sendBtn == null || _sendIcon == null) return;
            if (hasText)
            {
                _sendBtn.Visibility = Visibility.Visible;
                _sendIcon.Stroke = StudioTokens.Brush(StudioTokens.AppInkPrimary);
                _sendBtn.SetPalette(
                    StudioTokens.Brush(StudioTokens.AppSurfaceBg),
                    StudioTokens.Brush(StudioTokens.AppSurfaceHover),
                    StudioTokens.Brush(StudioTokens.AppBorderControl),
                    StudioTokens.Brush(StudioTokens.AppBorderControlHover));
            }
            else
            {
                _sendBtn.Visibility = Visibility.Collapsed;
            }
        }

        private void SetMicIcons(MicGlyphKind kind, System.Windows.Media.Brush brush)
        {
            if (kind == MicGlyphKind.Stop)
            {
                _compactMicGlyphPath.Visibility = Visibility.Collapsed;
                _compactStopGlyphRect.Fill = brush;
                _compactStopGlyphRect.Visibility = Visibility.Visible;

                if (_expandedBuilt)
                {
                    _micGlyphPath.Visibility = Visibility.Collapsed;
                    _stopGlyphRect.Fill = brush;
                    _stopGlyphRect.Visibility = Visibility.Visible;
                }
            }
            else
            {
                bool micOff = (kind == MicGlyphKind.Off);
                _compactStopGlyphRect.Visibility = Visibility.Collapsed;
                _compactMicGlyphPath.Data = micOff
                    ? StudioTokens.MicOffIconGeometry
                    : StudioTokens.CompactMicIconGeometry;
                _compactMicGlyphPath.Stroke = brush;
                _compactMicGlyphPath.Visibility = Visibility.Visible;

                if (_expandedBuilt)
                {
                    _stopGlyphRect.Visibility = Visibility.Collapsed;
                    _micGlyphPath.Data = micOff
                        ? StudioTokens.MicOffLargeIconGeometry
                        : StudioTokens.MicIconGeometry;
                    _micGlyphPath.Stroke = brush;
                    _micGlyphPath.Visibility = Visibility.Visible;
                }
            }
        }

        private static System.Windows.Shapes.Path CreateVectorIcon(
            System.Windows.Media.Geometry geometry,
            double width,
            double height,
            System.Windows.Media.Brush stroke,
            double strokeThickness)
        {
            return new System.Windows.Shapes.Path
            {
                Data = geometry,
                Width = width,
                Height = height,
                Stroke = stroke,
                StrokeThickness = strokeThickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Stretch = Stretch.None,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                SnapsToDevicePixels = false
            };
        }

        private static System.Windows.Shapes.Path CreateScaledVectorIcon(
            System.Windows.Media.Geometry geometry,
            double width,
            double height,
            System.Windows.Media.Brush stroke,
            double strokeThickness)
        {
            return new System.Windows.Shapes.Path
            {
                Data = geometry,
                Width = width,
                Height = height,
                Stroke = stroke,
                StrokeThickness = strokeThickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                SnapsToDevicePixels = false
            };
        }

        // Pure code-built dark ScrollBar Style using FrameworkElementFactory (0 XAML parsing!)
        private static Style GetSlimDarkScrollBarStyle()
        {
            if (_cachedScrollBarStyle != null) return _cachedScrollBarStyle;

            var gridFactory = new FrameworkElementFactory(typeof(Grid));
            gridFactory.SetValue(Panel.BackgroundProperty, System.Windows.Media.Brushes.Transparent);

            var trackFactory = new FrameworkElementFactory(typeof(DarkScrollTrack), "PART_Track");
            gridFactory.AppendChild(trackFactory);

            var sbTemplate = new ControlTemplate(typeof(ScrollBar));
            sbTemplate.VisualTree = gridFactory;
            sbTemplate.Seal();

            var style = new Style(typeof(ScrollBar));
            style.Setters.Add(new Setter(FrameworkElement.WidthProperty, 8.0));
            style.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 8.0));
            style.Setters.Add(new Setter(Control.BackgroundProperty, System.Windows.Media.Brushes.Transparent));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            style.Setters.Add(new Setter(Control.TemplateProperty, sbTemplate));
            style.Seal();

            _cachedScrollBarStyle = style;
            return style;
        }

        // Pure code-built dark ContextMenu for _input and _answerTextBox (0 XAML parsing!)
        private static ContextMenu BuildDarkTextContextMenu(TextBox target, bool readOnly)
        {
            var menu = new ContextMenu
            {
                Template = GetDarkContextMenuTemplate(),
                HasDropShadow = false,
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                Background = StudioTokens.Brush(StudioTokens.ContextMenuBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.ContextMenuBorder)
            };

            Style itemStyle = GetDarkMenuItemStyle();

            if (!readOnly)
            {
                menu.Items.Add(CreateDarkMenuItem("Вырезать", "Ctrl+X", ApplicationCommands.Cut, target, itemStyle));
            }
            menu.Items.Add(CreateDarkMenuItem("Копировать", "Ctrl+C", ApplicationCommands.Copy, target, itemStyle));
            if (!readOnly)
            {
                menu.Items.Add(CreateDarkMenuItem("Вставить", "Ctrl+V", ApplicationCommands.Paste, target, itemStyle));
            }
            menu.Items.Add(CreateDarkMenuItem("Выделить всё", "Ctrl+A", ApplicationCommands.SelectAll, target, itemStyle));

            return menu;
        }

        private static MenuItem CreateDarkMenuItem(string header, string gestureText, ICommand command, IInputElement target, Style style)
        {
            return new MenuItem
            {
                Header = header,
                InputGestureText = gestureText,
                Command = command,
                CommandTarget = target,
                Style = style
            };
        }

        private static ControlTemplate GetDarkContextMenuTemplate()
        {
            if (_cachedDarkContextMenuTemplate != null) return _cachedDarkContextMenuTemplate;

            var outer = new FrameworkElementFactory(typeof(Border));
            outer.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
            outer.SetValue(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.AmbientRimOuter));
            outer.SetValue(Border.BorderThicknessProperty, new Thickness(1.5));
            outer.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            var inner = new FrameworkElementFactory(typeof(Border));
            inner.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
            inner.SetValue(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.ContextMenuBg));
            inner.SetValue(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.ContextMenuBorder));
            inner.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            inner.SetValue(Border.PaddingProperty, new Thickness(4));
            inner.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            var items = new FrameworkElementFactory(typeof(ItemsPresenter));
            inner.AppendChild(items);
            outer.AppendChild(inner);

            var ct = new ControlTemplate(typeof(ContextMenu));
            ct.VisualTree = outer;
            ct.Seal();
            _cachedDarkContextMenuTemplate = ct;
            return ct;
        }

        private static Style GetDarkMenuItemStyle()
        {
            if (_cachedDarkMenuItemStyle != null) return _cachedDarkMenuItemStyle;

            var bgBorder = new FrameworkElementFactory(typeof(Border), "ItemBg");
            bgBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            bgBorder.SetValue(Border.BackgroundProperty, System.Windows.Media.Brushes.Transparent);
            bgBorder.SetValue(Border.PaddingProperty, new Thickness(10, 6, 10, 6));
            bgBorder.SetValue(FrameworkElement.MinWidthProperty, 168.0);
            bgBorder.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            var grid = new FrameworkElementFactory(typeof(Grid));
            var col0 = new FrameworkElementFactory(typeof(ColumnDefinition));
            col0.SetValue(ColumnDefinition.WidthProperty, new GridLength(1, GridUnitType.Star));
            var col1 = new FrameworkElementFactory(typeof(ColumnDefinition));
            col1.SetValue(ColumnDefinition.WidthProperty, GridLength.Auto);
            grid.AppendChild(col0);
            grid.AppendChild(col1);

            var headerPresenter = new FrameworkElementFactory(typeof(ContentPresenter), "HeaderHost");
            headerPresenter.SetValue(ContentPresenter.ContentSourceProperty, "Header");
            headerPresenter.SetValue(Grid.ColumnProperty, 0);
            headerPresenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            headerPresenter.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 18, 0));

            var gestureText = new FrameworkElementFactory(typeof(TextBlock), "GestureHost");
            gestureText.SetValue(TextBlock.TextProperty, new TemplateBindingExtension(MenuItem.InputGestureTextProperty));
            gestureText.SetValue(TextBlock.ForegroundProperty, StudioTokens.Brush(StudioTokens.AppInkMuted));
            gestureText.SetValue(TextBlock.FontSizeProperty, 12.0);
            gestureText.SetValue(Grid.ColumnProperty, 1);
            gestureText.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

            grid.AppendChild(headerPresenter);
            grid.AppendChild(gestureText);
            bgBorder.AppendChild(grid);

            var ct = new ControlTemplate(typeof(MenuItem));
            ct.VisualTree = bgBorder;

            var highlightTrigger = new Trigger
            {
                Property = MenuItem.IsHighlightedProperty,
                Value = true
            };
            highlightTrigger.Setters.Add(new Setter(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.ContextMenuHover), "ItemBg"));
            ct.Triggers.Add(highlightTrigger);

            var disabledTrigger = new Trigger
            {
                Property = UIElement.IsEnabledProperty,
                Value = false
            };
            disabledTrigger.Setters.Add(new Setter(Control.ForegroundProperty, StudioTokens.Brush(StudioTokens.InkMuted)));
            disabledTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.55));
            ct.Triggers.Add(disabledTrigger);

            ct.Seal();

            var style = new Style(typeof(MenuItem));
            style.Setters.Add(new Setter(Control.ForegroundProperty, StudioTokens.Brush(StudioTokens.InkPrimary)));
            style.Setters.Add(new Setter(Control.FontFamilyProperty, StudioTokens.UiFont));
            style.Setters.Add(new Setter(Control.FontSizeProperty, 12.5));
            style.Setters.Add(new Setter(Control.TemplateProperty, ct));
            style.Seal();

            _cachedDarkMenuItemStyle = style;
            return style;
        }

        private void SubmitText()
        {
            if (!_expandedBuilt || _input == null) return;
            string cmd = (_input.Text ?? "").Trim();
            if (cmd.Length == 0) return;

            if (_commandHistory.Count == 0 || !string.Equals(_commandHistory[_commandHistory.Count - 1], cmd, StringComparison.Ordinal))
            {
                _commandHistory.Add(cmd);
                if (_commandHistory.Count > MaxCommandHistory)
                {
                    _commandHistory.RemoveAt(0);
                }
            }
            _historyIndex = -1;
            _historyDraft = "";

            _input.Clear();
            _tempActivatedForText = false;
            if (_compactMode)
            {
                SetCompactExpanded(false, false);
            }
            else
            {
                ApplyWindowExStyles();
            }
            RestoreExternalFocusSafe();

            if (CommandSubmitted != null) CommandSubmitted(cmd);
        }
    }
}
