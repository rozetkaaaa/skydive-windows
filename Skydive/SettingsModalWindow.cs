using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;

namespace DeskDiveTray
{
    internal sealed class SettingsModalWindow : Window
    {
        private const double WindowWidthDip = 1040.0;
        private const double WindowHeightDip = 740.0;
        private const int QaWidthPx = 1080;
        private const int QaHeightPx = 780;

        private const int TabCount = 5;
        private const int TabIdxAi = 0;
        private const int TabIdxCli = 1;
        private const int TabIdxVoice = 2;
        private const int TabIdxKb = 3;
        private const int TabIdxUpdates = 4;

        private static readonly string[] TabTitles = new string[]
        {
            "Модели и ключи",
            "Подписки CLI",
            "Голос и окно",
            "Мой ПК и аккаунты",
            "Обновления"
        };

        private static readonly Regex SafeGitHubSlugRegex = new Regex(
            @"^[A-Za-z0-9_.\-]{1,64}/[A-Za-z0-9_.\-]{1,100}$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private sealed class OptionItem
        {
            public string Value;
            public string Label;

            public OptionItem(string value, string label)
            {
                Value = value;
                Label = label;
            }

            public override string ToString()
            {
                return Label ?? string.Empty;
            }
        }

        private sealed class KbRowTag
        {
            public string Category;
            public string Id;
            public string DisplayName;
        }

        private sealed class KbFilterPillButton : Border
        {
            private readonly TextBlock _label;
            private bool _active;

            public event Action Clicked;

            public KbFilterPillButton(string text)
            {
                CornerRadius = new CornerRadius(7);
                BorderThickness = new Thickness(1);
                Padding = new Thickness(10, 5, 10, 5);
                Margin = new Thickness(0, 0, 6, 0);
                MinHeight = 28.0;
                Cursor = Cursors.Hand;
                Focusable = true;
                FocusVisualStyle = null;
                SnapsToDevicePixels = true;

                _label = new TextBlock
                {
                    Text = text ?? string.Empty,
                    FontFamily = StudioTokens.UiFont,
                    FontSize = 12.0,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Child = _label;
                ApplyVisual();

                MouseEnter += delegate { ApplyVisual(); };
                MouseLeave += delegate { ApplyVisual(); };
                GotKeyboardFocus += delegate { ApplyVisual(); };
                LostKeyboardFocus += delegate { ApplyVisual(); };
                MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
                {
                    e.Handled = true;
                    if (Clicked != null) Clicked();
                };
                KeyDown += delegate(object s, KeyEventArgs e)
                {
                    if (e.Key == Key.Enter || e.Key == Key.Space)
                    {
                        e.Handled = true;
                        if (Clicked != null) Clicked();
                    }
                };
            }

            public void SetActive(bool active)
            {
                _active = active;
                ApplyVisual();
            }

            private void ApplyVisual()
            {
                if (_active)
                {
                    Background = StudioTokens.Brush(StudioTokens.RolePrimarySurface);
                    BorderBrush = IsKeyboardFocused
                        ? StudioTokens.Brush(StudioTokens.FocusRing)
                        : StudioTokens.Brush(StudioTokens.EmeraldBorder);
                    _label.Foreground = StudioTokens.Brush(StudioTokens.RolePrimaryInk);
                    _label.FontWeight = FontWeights.SemiBold;
                }
                else
                {
                    Background = IsMouseOver
                        ? StudioTokens.Brush(StudioTokens.AppSurfaceHover)
                        : Brushes.Transparent;
                    BorderBrush = IsKeyboardFocused
                        ? StudioTokens.Brush(StudioTokens.FocusRing)
                        : (IsMouseOver
                            ? StudioTokens.Brush(StudioTokens.AppBorderControlHover)
                            : StudioTokens.Brush(StudioTokens.AppBorderControl));
                    _label.Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary);
                    _label.FontWeight = FontWeights.Medium;
                }
            }
        }

        private sealed class SettingsPillButton : Border
        {
            private Brush _normalBg;
            private Brush _hoverBg;
            private Brush _pressedBg;
            private Brush _normalBorder;
            private Brush _hoverBorder;
            private bool _isPressed;
            private bool _isDisabled;
            private readonly TextBlock _textBlock;

            public event Action Clicked;

            public SettingsPillButton(string text, bool isPrimary, bool isDanger)
            {
                CornerRadius = new CornerRadius(8);
                BorderThickness = new Thickness(1);
                Padding = new Thickness(13, 6, 13, 6);
                MinHeight = 32.0;
                Cursor = Cursors.Hand;
                Focusable = true;
                FocusVisualStyle = null;
                SnapsToDevicePixels = true;
                UseLayoutRounding = true;

                _textBlock = new TextBlock
                {
                    Text = text ?? string.Empty,
                    FontFamily = StudioTokens.UiFont,
                    FontSize = 12.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Child = _textBlock;

                SetTone(isPrimary, isDanger);

                MouseEnter += delegate { ApplyVisual(); };
                MouseLeave += delegate
                {
                    _isPressed = false;
                    ApplyVisual();
                };
                MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
                {
                    if (_isDisabled) return;
                    e.Handled = true;
                    _isPressed = true;
                    CaptureMouse();
                    ApplyVisual();
                };
                MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
                {
                    if (_isDisabled) return;
                    e.Handled = true;
                    bool fire = _isPressed && IsMouseOver;
                    _isPressed = false;
                    if (IsMouseCaptured) ReleaseMouseCapture();
                    ApplyVisual();
                    if (fire && Clicked != null) Clicked();
                };
                LostMouseCapture += delegate
                {
                    _isPressed = false;
                    ApplyVisual();
                };
                KeyDown += delegate(object s, KeyEventArgs e)
                {
                    if (_isDisabled) return;
                    if (e.Key == Key.Enter || e.Key == Key.Space)
                    {
                        e.Handled = true;
                        if (Clicked != null) Clicked();
                    }
                };
                GotKeyboardFocus += delegate { ApplyVisual(); };
                LostKeyboardFocus += delegate { ApplyVisual(); };
            }

            public void SetTone(bool isPrimary, bool isDanger)
            {
                _textBlock.FontWeight = isPrimary ? FontWeights.SemiBold : FontWeights.Medium;
                if (isPrimary)
                {
                    _normalBg = StudioTokens.Brush(StudioTokens.EmeraldFill);
                    _hoverBg = StudioTokens.Brush(StudioTokens.EmeraldHover);
                    _pressedBg = StudioTokens.Brush(StudioTokens.EmeraldFill);
                    _normalBorder = StudioTokens.Brush(StudioTokens.EmeraldFill);
                    _hoverBorder = StudioTokens.Brush(StudioTokens.EmeraldBright);
                    _textBlock.Foreground = StudioTokens.Brush(StudioTokens.EmeraldInkDark);
                }
                else if (isDanger)
                {
                    _normalBg = StudioTokens.Brush(StudioTokens.RoleBackupSurface);
                    _hoverBg = StudioTokens.Brush(StudioTokens.CoralSurfaceHover);
                    _pressedBg = StudioTokens.Brush(StudioTokens.RoleBackupSurface);
                    _normalBorder = StudioTokens.Brush(StudioTokens.CoralBorder);
                    _hoverBorder = StudioTokens.Brush(StudioTokens.RoleBackupInk);
                    _textBlock.Foreground = StudioTokens.Brush(StudioTokens.RoleBackupInk);
                }
                else
                {
                    _normalBg = Brushes.Transparent;
                    _hoverBg = StudioTokens.Brush(StudioTokens.AppSurfaceHover);
                    _pressedBg = StudioTokens.Brush(StudioTokens.AppSurfaceSubtle);
                    _normalBorder = StudioTokens.Brush(StudioTokens.AppBorderControl);
                    _hoverBorder = StudioTokens.Brush(StudioTokens.AppBorderControlHover);
                    _textBlock.Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary);
                }
                ApplyVisual();
            }

            public void SetLabel(string text)
            {
                _textBlock.Text = text ?? string.Empty;
            }

            public void SetDisabled(bool disabled)
            {
                _isDisabled = disabled;
                IsEnabled = !disabled;
                Opacity = disabled ? 0.48 : 1.0;
                Cursor = disabled ? Cursors.Arrow : Cursors.Hand;
                ApplyVisual();
            }

            private void ApplyVisual()
            {
                if (_isDisabled)
                {
                    Background = _normalBg;
                    BorderBrush = _normalBorder;
                    return;
                }

                Background = _isPressed ? _pressedBg : (IsMouseOver ? _hoverBg : _normalBg);
                BorderBrush = IsKeyboardFocused
                    ? StudioTokens.Brush(StudioTokens.FocusRing)
                    : ((IsMouseOver || _isPressed) ? _hoverBorder : _normalBorder);
            }
        }

        private sealed class NavTabButton : Border
        {
            private readonly System.Windows.Shapes.Path _iconPath;
            private readonly TextBlock _titleText;
            private readonly TextBlock _badgeText;
            private bool _active;

            public event Action Selected;

            public NavTabButton(string title, Geometry iconGeometry, string initialBadge)
            {
                CornerRadius = new CornerRadius(8);
                BorderThickness = new Thickness(1);
                Padding = new Thickness(11, 9, 10, 9);
                Margin = new Thickness(0, 0, 0, 4);
                MinHeight = 38.0;
                Cursor = Cursors.Hand;
                Focusable = true;
                FocusVisualStyle = null;
                SnapsToDevicePixels = true;

                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                _iconPath = new System.Windows.Shapes.Path
                {
                    Data = iconGeometry,
                    StrokeThickness = 1.5,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    Width = 14.0,
                    Height = 14.0,
                    Margin = new Thickness(0, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(_iconPath, 0);
                row.Children.Add(_iconPath);

                _titleText = new TextBlock
                {
                    Text = title ?? string.Empty,
                    FontFamily = StudioTokens.UiFont,
                    FontSize = 13.0,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(_titleText, 1);
                row.Children.Add(_titleText);

                _badgeText = new TextBlock
                {
                    Text = initialBadge ?? string.Empty,
                    FontFamily = StudioTokens.MonoFont,
                    FontSize = 12.0,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 0, 0)
                };
                Grid.SetColumn(_badgeText, 2);
                row.Children.Add(_badgeText);

                Child = row;
                ApplyVisual();

                MouseEnter += delegate { ApplyVisual(); };
                MouseLeave += delegate { ApplyVisual(); };
                GotKeyboardFocus += delegate { ApplyVisual(); };
                LostKeyboardFocus += delegate { ApplyVisual(); };
                MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
                {
                    e.Handled = true;
                    if (Selected != null) Selected();
                };
                KeyDown += delegate(object s, KeyEventArgs e)
                {
                    if (e.Key == Key.Enter || e.Key == Key.Space)
                    {
                        e.Handled = true;
                        if (Selected != null) Selected();
                    }
                };
            }

            public void SetActive(bool active)
            {
                _active = active;
                ApplyVisual();
            }

            public void SetBadge(string badge)
            {
                _badgeText.Text = badge ?? string.Empty;
            }

            private void ApplyVisual()
            {
                if (_active)
                {
                    Background = StudioTokens.Brush(StudioTokens.RolePrimarySurface);
                    BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder);
                    _iconPath.Stroke = StudioTokens.Brush(StudioTokens.RolePrimaryInk);
                    _titleText.Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary);
                    _titleText.FontWeight = FontWeights.SemiBold;
                    _badgeText.Foreground = StudioTokens.Brush(StudioTokens.RolePrimaryInk);
                }
                else
                {
                    Background = IsMouseOver
                        ? StudioTokens.Brush(StudioTokens.AppSurfaceHover)
                        : Brushes.Transparent;
                    BorderBrush = IsKeyboardFocused
                        ? StudioTokens.Brush(StudioTokens.FocusRing)
                        : (IsMouseOver ? StudioTokens.Brush(StudioTokens.AppBorderHairline) : Brushes.Transparent);
                    _iconPath.Stroke = StudioTokens.Brush(StudioTokens.AppInkMuted);
                    _titleText.Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary);
                    _titleText.FontWeight = FontWeights.Medium;
                    _badgeText.Foreground = StudioTokens.Brush(StudioTokens.AppInkMuted);
                }
            }
        }

        private readonly UserSettings _workingSettings;
        private readonly bool _isQaSnapshotMode;
        private readonly List<ProviderKeyEntry> _entries = new List<ProviderKeyEntry>();
        private CancellationTokenSource _liveOpCts;
        private bool _hasWindowChrome;
        private bool _usesCpuRenderFallback;
        private bool _hasLayerShadow;
        private bool _cliProbedOnce;
        private bool _claudeLoggedIn;
        private bool _codexLoggedIn;
        private bool _isClosed;
        private bool _entriesMutatedByUser;
        private bool _autoStartTouchedByUser;
        private bool _cachedAutoStartEnabled;
        private int _cachedSkillsCount;
        private int _activeTabIndex = -1;
        private UpdateManifestInfo _pendingUpdate;
        private string _baselineSmartModel;
        private string _baselineFastModel;
        private string _selectedClaudeModel;
        private string _selectedCodexModel;
        private bool _claudeModelTouched;
        private bool _codexModelTouched;
        private string _lastEditedCliBridge;

        // Shared AppShell elements
        private readonly NavTabButton[] _navButtons = new NavTabButton[TabCount];
        private readonly UIElement[] _tabPages = new UIElement[TabCount];
        private Grid _tabsHost;
        private TextBlock _headerTitleText;
        private Border _activeBrainPill;
        private System.Windows.Shapes.Ellipse _activeBrainDot;
        private TextBlock _activeBrainBadgeText;
        private Border _failoverBanner;
        private TextBlock _failoverBannerText;
        private TextBlock _footerStatusText;
        private SettingsPillButton _footerSaveBtn;
        private System.Windows.Shapes.Ellipse _railClaudeDot;
        private TextBlock _railClaudeState;
        private System.Windows.Shapes.Ellipse _railCodexDot;
        private TextBlock _railCodexState;

        // Tab 1: Модели и ключи
        private ComboBox _strategyCombo;
        private ListView _keyListView;
        private Border _probeBanner;
        private TextBlock _probeBannerText;
        private SettingsPillButton _testKeyBtn;
        private ComboBox _addProviderCombo;
        private TextBox _addLabelBox;
        private PasswordBox _addKeyPasswordBox;
        private TextBox _addBaseUrlBox;
        private TextBox _addModelOverrideBox;
        private CheckBox _addAllowLoopbackCheck;

        // Tab 2: Подписки CLI
        private Border _claudeBadge;
        private TextBlock _claudeBadgeText;
        private TextBlock _claudeMetaText;
        private SettingsPillButton _probeClaudeBtn;
        private SettingsPillButton _resetClaudeCbBtn;
        private Border _codexBadge;
        private TextBlock _codexBadgeText;
        private TextBlock _codexMetaText;
        private SettingsPillButton _probeCodexBtn;
        private SettingsPillButton _resetCodexCbBtn;

        // Tab 3: Голос и окно
        private ComboBox _listeningModeCombo;
        private Slider _dialogTimeoutSlider;
        private TextBlock _dialogTimeoutValueText;
        private CheckBox _windowsAutoStartCheck;
        private bool _suppressAutoStartToggle;

        // Tab 4: Мой ПК и аккаунты
        private PersonalKbDocument _kbCachedDoc = new PersonalKbDocument();
        private string _kbActiveCategoryFilter = "all";
        private readonly Dictionary<string, KbFilterPillButton> _kbFilterButtons =
            new Dictionary<string, KbFilterPillButton>(StringComparer.OrdinalIgnoreCase);
        private Border _kbAsrModePill;
        private TextBlock _kbAsrModeText;
        private TextBox _kbPromptBox;
        private TextBox _kbSearchBox;
        private DispatcherTimer _kbSearchDebounceTimer;
        private SettingsPillButton _kbCompileBtn;
        private SettingsPillButton _kbDictateBtn;
        private SettingsPillButton _kbScanPcBtn;
        private SettingsPillButton _kbImportBtn;
        private SettingsPillButton _kbExportBtn;
        private SettingsPillButton _kbWipeBtn;
        private bool _kbWipeConfirmArmed;
        private DispatcherTimer _kbWipeResetTimer;
        private Border _kbStatusBanner;
        private TextBlock _kbStatusBannerText;
        private TextBlock _kbDictationSubtitleText;
        private ComboBox _kbAccRoleCombo;
        private TextBox _kbAccAliasBox;
        private TextBox _kbAccServicesBox;
        private TextBox _kbAccPhoneBox;
        private TextBox _kbAccLoginBox;
        private PasswordBox _kbAccPasswordBox;
        private SettingsPillButton _kbSaveAccountBtn;
        private ListView _kbListView;
        private TextBlock _kbCountBadgeText;
        private SettingsPillButton _kbDeleteSelectedBtn;
        private TextBlock _skillsCountBadgeText;
        private SettingsPillButton _clearSkillsBtn;
        private WaveInRecorder _kbDictationRecorder;
        private bool _kbDictationActive;
        private Stopwatch _kbDictationWatch;
        private DispatcherTimer _kbDictationTimer;
        private int _kbMicPausedFlag;
        private readonly object _kbDictationQueueLock = new object();
        private readonly Queue<byte[]> _kbDictationPendingWavs = new Queue<byte[]>();
        private bool _kbDictationDrainRunning;
        private bool _kbDictationStopFinalized;
        private int _kbDictationAppendedCount;
        private bool _kbDictationUsedCloud;
        private bool _kbDictationUsedLocal;

        // Tab 5: Обновления
        private TextBox _manifestUrlBox;
        private Border _updateStatusCard;
        private TextBlock _updateStatusTitle;
        private TextBlock _updateStatusDetail;
        private Border _updateProgressTrack;
        private Border _updateProgressFill;
        private SettingsPillButton _checkUpdateBtn;
        private SettingsPillButton _installUpdateBtn;

        public static Func<bool> IsLocalOfflineAsrReady { get; set; }

        public event Action<UserSettings> SettingsApplied;
        public event Action<bool> MicPauseRequested;
        public Func<byte[], CancellationToken, string> LocalOfflineTranscriber;

        internal bool UsesHardwareAcceleratedChrome
        {
            get { return !AllowsTransparency && _hasWindowChrome && !_usesCpuRenderFallback && !_hasLayerShadow; }
        }

        public SettingsModalWindow(UserSettings currentSettings, Action checkUpdatesNowCallback)
            : this(currentSettings, checkUpdatesNowCallback, false)
        {
        }

        private SettingsModalWindow(UserSettings currentSettings, Action checkUpdatesNowCallback, bool isQaSnapshotMode)
        {
            _isQaSnapshotMode = isQaSnapshotMode;
            if (checkUpdatesNowCallback == null) { }
            _workingSettings = CloneSettings(currentSettings);
            _baselineSmartModel = (_workingSettings.PreferredSmartModel ?? string.Empty).Trim();
            _baselineFastModel = (_workingSettings.PreferredFastModel ?? string.Empty).Trim();
            string savedClaudeCli = (_workingSettings.PreferredClaudeCliModel ?? string.Empty).Trim();
            string savedCodexCli = (_workingSettings.PreferredCodexCliModel ?? string.Empty).Trim();
            _selectedClaudeModel = InitClaudeModelChoice(
                string.IsNullOrEmpty(savedClaudeCli) ? _baselineSmartModel : savedClaudeCli);
            _selectedCodexModel = InitCodexModelChoice(
                string.IsNullOrEmpty(savedCodexCli) ? _baselineSmartModel : savedCodexCli,
                string.IsNullOrEmpty(savedCodexCli) ? _baselineFastModel : savedCodexCli);
            _lastEditedCliBridge = string.Empty;
            _liveOpCts = new CancellationTokenSource();

            Title = "Skydive v17.0.0 · Настройки";
            Width = WindowWidthDip;
            Height = WindowHeightDip;
            MinWidth = 880.0;
            MinHeight = 600.0;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = false;
            Background = StudioTokens.Brush(StudioTokens.AppCanvasBg);
            ResizeMode = ResizeMode.CanResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = true;
            Topmost = true;
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;

            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 52.0,
                CornerRadius = new CornerRadius(0),
                GlassFrameThickness = new Thickness(0),
                ResizeBorderThickness = new Thickness(6),
                UseAeroCaptionButtons = false
            });
            _hasWindowChrome = true;
            _usesCpuRenderFallback = false;
            _hasLayerShadow = false;

            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

            AutomationProperties.SetName(this, "Skydive v17.0.0 · Настройки");

            if (!_isQaSnapshotMode)
            {
                Content = BuildWindowRootVisual(false);
                SelectTab(TabIdxAi);
                StartAsyncInitialStateLoad();
            }

            SourceInitialized += OnWindowSourceInitialized;
            Closed += OnWindowClosed;
            PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    Close();
                }
            };
        }

        internal void SelectTabForStartup(int tabIndex)
        {
            int target = ClampInt(tabIndex, 0, TabCount - 1);
            SelectTab(target);
        }

        public static void RenderQaSamplePng(string outputPngPath)
        {
            RenderTabQaSamplePng(outputPngPath, TabIdxAi, "SETTINGS_RENDER_QA_OK", "RenderQaSamplePng");
        }

        public static void RenderKbTabQaSamplePng(string outputPngPath)
        {
            RenderTabQaSamplePng(outputPngPath, TabIdxKb, "SETTINGS_KB_RENDER_QA_OK", "RenderKbTabQaSamplePng");
        }

        public static void RenderSettingsQaPng(string outputPath, int tabIndex)
        {
            int clamped = ClampInt(tabIndex, 0, TabCount - 1);
            RenderTabQaSamplePng(outputPath, clamped, "SETTINGS_TAB_RENDER_QA_OK", "RenderSettingsQaPng");
        }

        internal static bool RenderSettingsV17MultiViewQaPng(string outputPath, out string diag)
        {
            diag = string.Empty;
            if (string.IsNullOrWhiteSpace(outputPath))
            {
                diag = "error:empty_output_path";
                return false;
            }

            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                return RenderSettingsV17MultiViewQaPngOnSta(outputPath, out diag);
            }

            bool ok = false;
            string capturedDiag = string.Empty;
            var thread = new Thread((ThreadStart)delegate
            {
                string d;
                ok = RenderSettingsV17MultiViewQaPngOnSta(outputPath, out d);
                capturedDiag = d;
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            thread.Join();

            diag = capturedDiag;
            return ok;
        }

        private static bool RenderSettingsV17MultiViewQaPngOnSta(string outputPath, out string diag)
        {
            diag = string.Empty;
            try
            {
                if (Application.Current == null)
                {
                    new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                }

                string fullPath = Path.GetFullPath(outputPath);
                string parentDir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
                {
                    Directory.CreateDirectory(parentDir);
                }

                // Render 3 core v17 views at 2x HiDPI (192 DPI) into crisp bitmaps, then assemble a Studio Forge sheet
                BitmapSource bmpKb = RenderSingleViewToBitmap2x(TabIdxKb);
                BitmapSource bmpAi = RenderSingleViewToBitmap2x(TabIdxAi);
                BitmapSource bmpVoice = RenderSingleViewToBitmap2x(TabIdxVoice);
                BitmapSource bmpCli = RenderSingleViewToBitmap2x(TabIdxCli);

                const int pad = 28;
                const int headerH = 36;
                const int tileW = 1040;
                const int tileH = 740;
                int sheetW = (tileW * 2) + (pad * 3);
                int sheetH = ((tileH + headerH) * 2) + (pad * 3);

                var dv = new DrawingVisual();
                using (DrawingContext dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(
                        StudioTokens.Brush(StudioTokens.ColorFromHex(0xFF, 0x08, 0x0A, 0x0E)),
                        null,
                        new Rect(0, 0, sheetW, sheetH));

                    DrawQaCompositeTile(dc, bmpKb, "01 · Мой ПК и аккаунты (Диктовка и сейф)", pad, pad, tileW, tileH, headerH);
                    DrawQaCompositeTile(dc, bmpAi, "02 · Модели и ключи (Studio Forge v5.2)", pad * 2 + tileW, pad, tileW, tileH, headerH);
                    DrawQaCompositeTile(dc, bmpVoice, "03 · Голос и окно (Микрофон и автозапуск)", pad, pad * 2 + tileH + headerH, tileW, tileH, headerH);
                    DrawQaCompositeTile(dc, bmpCli, "04 · Подписки CLI (Claude Code и OpenAI Codex)", pad * 2 + tileW, pad * 2 + tileH + headerH, tileW, tileH, headerH);
                }

                var rtb = new RenderTargetBitmap(sheetW, sheetH, 96.0, 96.0, PixelFormats.Pbgra32);
                rtb.Render(dv);

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(rtb));
                using (var fs = new FileStream(fullPath, FileMode.Create, FileAccess.Write))
                {
                    encoder.Save(fs);
                }

                long bytes = new FileInfo(fullPath).Length;
                diag = string.Format(
                    CultureInfo.InvariantCulture,
                    "ok path={0} px={1}x{2} tile_src_px={3}x{4} bytes={5}",
                    fullPath, sheetW, sheetH, bmpKb.PixelWidth, bmpKb.PixelHeight, bytes);
                TrayLogger.Log("SETTINGS_V17_MULTIVIEW_QA_OK " + diag);
                return true;
            }
            catch (Exception ex)
            {
                diag = "error:" + ex.GetType().Name + ":" + ex.Message;
                return false;
            }
        }

        private static void DrawQaCompositeTile(
            DrawingContext dc,
            BitmapSource bmp,
            string caption,
            int x,
            int y,
            int tileW,
            int tileH,
            int headerH)
        {
            var ft = new FormattedText(
                caption,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(StudioTokens.UiFont, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                15.0,
                StudioTokens.Brush(StudioTokens.AppInkPrimary),
                1.0);
            dc.DrawText(ft, new Point(x + 4, y + 8));

            var tileRect = new Rect(x, y + headerH, tileW, tileH);
            dc.DrawImage(bmp, tileRect);
            dc.DrawRectangle(null, StudioTokens.FrozenPen(StudioTokens.AppBorderControl, 1.0), tileRect);
        }

        private static BitmapSource RenderSingleViewToBitmap2x(int targetTabIndex)
        {
            const double renderDpi = 192.0;
            const double dipW = WindowWidthDip;
            const double dipH = WindowHeightDip;
            int pxW = (int)Math.Round(dipW * (renderDpi / 96.0));
            int pxH = (int)Math.Round(dipH * (renderDpi / 96.0));

            var sampleSettings = BuildQaSampleSettings(targetTabIndex);
            var helper = new SettingsModalWindow(sampleSettings, null, true);
            helper.PopulateQaSampleState();

            UIElement modalVisual = helper.BuildWindowRootVisual(true);
            var root = new Border
            {
                Width = dipW,
                Height = dipH,
                Background = StudioTokens.Brush(StudioTokens.AppCanvasBg),
                SnapsToDevicePixels = true,
                UseLayoutRounding = true,
                Child = modalVisual
            };
            TextOptions.SetTextFormattingMode(root, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(root, TextRenderingMode.Grayscale);
            RenderOptions.SetBitmapScalingMode(root, BitmapScalingMode.HighQuality);

            helper.SelectTab(targetTabIndex);
            helper.ApplyQaOverlayPolish(targetTabIndex);

            var hp = new HwndSourceParameters("SkydiveV17QaTileHost");
            hp.Width = (int)dipW;
            hp.Height = (int)dipH;
            hp.WindowStyle = 0;

            RenderTargetBitmap rtb;
            using (var src = new HwndSource(hp))
            {
                src.RootVisual = root;
                root.Measure(new Size(dipW, dipH));
                root.Arrange(new Rect(0, 0, dipW, dipH));
                root.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Render, new Action(delegate { }));

                rtb = new RenderTargetBitmap(pxW, pxH, renderDpi, renderDpi, PixelFormats.Pbgra32);
                rtb.Render(root);
                src.RootVisual = null;
            }

            helper.DisposeInternal();
            rtb.Freeze();
            return rtb;
        }

        private static UserSettings BuildQaSampleSettings(int targetTabIndex)
        {
            var sampleSettings = new UserSettings();
            sampleSettings.ActiveProviderStrategy = (targetTabIndex == TabIdxKb)
                ? ProviderRouter.StrategyHybridFastDeep
                : "auto";
            sampleSettings.EnableClaudeCliBridge = true;
            sampleSettings.EnableCodexCliBridge = true;
            sampleSettings.EnableAutoUpdateCheck = true;
            sampleSettings.EnablePersonalKnowledgeBase = true;
            sampleSettings.DialogTimeoutSec = 30;
            sampleSettings.EnableScreenOverlay = true;
            sampleSettings.EnableLiveStreaming = true;
            sampleSettings.EnableLiveBrainWs = false;
            sampleSettings.ListeningMode = UserSettings.ModeSmartHandsFree;
            return sampleSettings;
        }

        private static void RenderTabQaSamplePng(
            string outputPngPath,
            int targetTabIndex,
            string logTag,
            string methodLabel)
        {
            if (string.IsNullOrWhiteSpace(outputPngPath))
            {
                throw new ArgumentException("outputPngPath must not be empty.", "outputPngPath");
            }

            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                RenderTabQaSamplePngOnSta(outputPngPath, targetTabIndex, logTag);
                return;
            }

            Exception captured = null;
            var thread = new Thread((ThreadStart)delegate
            {
                try
                {
                    RenderTabQaSamplePngOnSta(outputPngPath, targetTabIndex, logTag);
                }
                catch (Exception ex)
                {
                    captured = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            thread.Join();

            if (captured != null)
            {
                throw new InvalidOperationException("SettingsModalWindow." + methodLabel + " failed: " + captured.Message, captured);
            }
        }

        private static void RenderTabQaSamplePngOnSta(string outputPngPath, int targetTabIndex, string logTag)
        {
            const double dpi = 96.0;

            if (Application.Current == null)
            {
                new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            }

            string fullPath = Path.GetFullPath(outputPngPath);
            string parentDir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            var sampleSettings = BuildQaSampleSettings(targetTabIndex);
            var helper = new SettingsModalWindow(sampleSettings, null, true);
            helper.PopulateQaSampleState();

            var canvasRoot = new Grid
            {
                Width = QaWidthPx,
                Height = QaHeightPx,
                Background = StudioTokens.Brush(StudioTokens.ColorFromHex(0xFF, 0x09, 0x0C, 0x10)),
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };
            TextOptions.SetTextFormattingMode(canvasRoot, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(canvasRoot, TextRenderingMode.Grayscale);
            RenderOptions.SetBitmapScalingMode(canvasRoot, BitmapScalingMode.HighQuality);

            UIElement modalVisual = helper.BuildWindowRootVisual(true);
            var modalHost = new Border
            {
                Width = WindowWidthDip,
                Height = WindowHeightDip,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderControl),
                BorderThickness = new Thickness(1),
                Child = modalVisual
            };
            canvasRoot.Children.Add(modalHost);

            helper.SelectTab(targetTabIndex);
            helper.ApplyQaOverlayPolish(targetTabIndex);

            var hp = new HwndSourceParameters("SkydiveSettingsQaRenderHost");
            hp.Width = QaWidthPx;
            hp.Height = QaHeightPx;
            hp.WindowStyle = 0;

            using (var src = new HwndSource(hp))
            {
                src.RootVisual = canvasRoot;
                canvasRoot.Measure(new Size(QaWidthPx, QaHeightPx));
                canvasRoot.Arrange(new Rect(0, 0, QaWidthPx, QaHeightPx));
                canvasRoot.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Render, new Action(delegate { }));

                var rtb = new RenderTargetBitmap(QaWidthPx, QaHeightPx, dpi, dpi, PixelFormats.Pbgra32);
                rtb.Render(canvasRoot);

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(rtb));
                using (var fs = new FileStream(fullPath, FileMode.Create, FileAccess.Write))
                {
                    encoder.Save(fs);
                }

                src.RootVisual = null;
            }

            helper.DisposeInternal();

            long bytes = new FileInfo(fullPath).Length;
            TrayLogger.Log(string.Format(
                CultureInfo.InvariantCulture,
                "{0} path={1} px={2}x{3} bytes={4}",
                logTag, fullPath, QaWidthPx, QaHeightPx, bytes));
        }

        private void PopulateQaSampleState()
        {
            _entries.Clear();
            _entries.Add(new ProviderKeyEntry
            {
                Id = "qa_k1",
                Provider = ProviderVault.ProviderGemini,
                Label = "Основной Gemini 3 Flash",
                ApiKey = "AIza" + "SampleQaKey0000000000009f2Q",
                BaseUrl = string.Empty,
                ModelOverride = "gemini-3-flash-preview",
                Enabled = true,
                Priority = 0,
                DetectedTier = "paid",
                AllowLocalLoopback = false
            });
            _entries.Add(new ProviderKeyEntry
            {
                Id = "qa_k2",
                Provider = ProviderVault.ProviderOpenAi,
                Label = "Резерв OpenAI Work",
                ApiKey = "sk-proj" + "-SampleQaKey0000000004b8E",
                BaseUrl = string.Empty,
                ModelOverride = "gpt-4.1",
                Enabled = true,
                Priority = 10,
                DetectedTier = "paid",
                AllowLocalLoopback = false
            });
            _entries.Add(new ProviderKeyEntry
            {
                Id = "qa_k3",
                Provider = ProviderVault.ProviderAnthropic,
                Label = "Claude Sonnet 4.5",
                ApiKey = "sk-ant" + "-SampleQaKey0000000007c1A",
                BaseUrl = string.Empty,
                ModelOverride = "claude-sonnet-4-5",
                Enabled = true,
                Priority = 20,
                DetectedTier = "paid",
                AllowLocalLoopback = false
            });

            _kbCachedDoc = BuildQaSampleKbDocument();
            _cachedSkillsCount = 3;
            _cachedAutoStartEnabled = true;
        }

        private static PersonalKbDocument BuildQaSampleKbDocument()
        {
            var doc = new PersonalKbDocument();
            doc.SchemaVersion = 2;
            doc.UpdatedUtc = "2026-01-15T10:00:00Z";
            doc.Profile = new KbProfileSummary
            {
                OwnerName = "Алекс",
                Role = "Разработчик",
                WorkStyle = "Быстрые голосовые команды",
                Languages = "RU, EN",
                Notes = "Предпочитает краткие ответы по делу"
            };
            doc.Accounts = new List<KbAccountEntry>
            {
                new KbAccountEntry
                {
                    Id = "qa_acc_primary",
                    Alias = "Основной Google",
                    Services = new List<string> { "gmail", "google", "youtube" },
                    Login = "alex.main@example.com",
                    PhoneNumber = string.Empty,
                    AccountRole = KbAccountEntry.RolePrimary,
                    Priority = 100,
                    DoNotUseByDefault = false,
                    Notes = "Вход по умолчанию",
                    HasPassword = true
                },
                new KbAccountEntry
                {
                    Id = "qa_acc_tg",
                    Alias = "Telegram (2 аккаунта)",
                    Services = new List<string> { "telegram" },
                    Login = "@alex_demo",
                    PhoneNumber = "+7 999 123-45-67",
                    AccountRole = KbAccountEntry.RoleTelegram,
                    Priority = 70,
                    DoNotUseByDefault = false,
                    Notes = "Личный и рабочий чаты",
                    HasPassword = false
                },
                new KbAccountEntry
                {
                    Id = "qa_acc_backup",
                    Alias = "Старая почта",
                    Services = new List<string> { "mail" },
                    Login = "old.backup@example.com",
                    PhoneNumber = string.Empty,
                    AccountRole = KbAccountEntry.RoleBackupDoNotUse,
                    Priority = 10,
                    DoNotUseByDefault = true,
                    Notes = "Только по прямому запросу",
                    HasPassword = true
                },
                new KbAccountEntry
                {
                    Id = "qa_acc_work",
                    Alias = "Рабочий GitHub",
                    Services = new List<string> { "github", "mail" },
                    Login = "alex.work@corp.example",
                    PhoneNumber = string.Empty,
                    AccountRole = KbAccountEntry.RoleWork,
                    Priority = 60,
                    DoNotUseByDefault = false,
                    Notes = "Корпоративные репозитории",
                    HasPassword = true
                }
            };
            doc.Apps = new List<KbAppEntry>
            {
                new KbAppEntry
                {
                    Id = "qa_app_1",
                    Name = "Opera GX",
                    Aliases = new List<string> { "браузер", "опера" },
                    Kind = "browser",
                    TargetPath = "%LOCALAPPDATA%\\Programs\\Opera GX\\opera.exe",
                    WindowTitleHint = "Opera GX",
                    Notes = "Основной браузер"
                }
            };
            doc.Contacts = new List<KbContactEntry>
            {
                new KbContactEntry
                {
                    Id = "qa_cnt_1",
                    Name = "Иван (тимлид)",
                    Aliases = new List<string> { "ваня", "тимлид" },
                    Messenger = "Telegram",
                    AccountHint = "Рабочий",
                    HandleOrChatName = "@ivan_dev_demo",
                    Notes = "Писать в рабочий чат"
                }
            };
            doc.Facts = new List<KbFactEntry>
            {
                new KbFactEntry
                {
                    Id = "qa_fct_1",
                    Category = "preference",
                    Key = "Стиль ответов",
                    Value = "Коротко и по делу на русском языке",
                    Tags = new List<string> { "стиль", "голос" }
                }
            };
            return doc;
        }

        private void ApplyQaOverlayPolish(int targetTabIndex)
        {
            if (_navButtons[TabIdxAi] != null) _navButtons[TabIdxAi].SetBadge("3");
            if (_navButtons[TabIdxKb] != null)
            {
                _navButtons[TabIdxKb].SetBadge(CountKbEntries(_kbCachedDoc).ToString(CultureInfo.InvariantCulture));
            }
            if (_navButtons[TabIdxUpdates] != null) _navButtons[TabIdxUpdates].SetBadge("v" + AutoUpdater.CurrentVersion);

            if (targetTabIndex == TabIdxKb)
            {
                if (_navButtons[TabIdxCli] != null) _navButtons[TabIdxCli].SetBadge("2");
                UpdateRailCliVisual(_railClaudeDot, _railClaudeState, "Активен", StudioTokens.RolePrimaryInk);
                UpdateRailCliVisual(_railCodexDot, _railCodexState, "Готов", StudioTokens.RoleTelegramInk);
                if (_activeBrainBadgeText != null) _activeBrainBadgeText.Text = "Гибрид · Flash + Codex";
                UpdateKbAsrModePillVisual(true);
                if (_kbPromptBox != null)
                {
                    _kbPromptBox.Text =
                        "Моя основная почта\u00A0— alex.main@example.com, Telegram привязан к +7 999 123-45-67. " +
                        "Старую почту old.backup@example.com держи в резерве и по умолчанию не используй.";
                }
                ShowKbStatusBanner(true, "Разобрано и сохранено · Аккаунтов: 4 (в сейфе: 3), приложений: 1, контактов: 1");
                RenderKbListItems();
                RefreshProceduralSkillsCountUi();
                if (_footerStatusText != null)
                {
                    _footerStatusText.Text = "Все данные хранятся на этом ПК · пароли зашифрованы в сейфе Windows";
                }
                return;
            }

            if (targetTabIndex == TabIdxCli)
            {
                if (_navButtons[TabIdxCli] != null) _navButtons[TabIdxCli].SetBadge("2");
                UpdateRailCliVisual(_railClaudeDot, _railClaudeState, "Активен", StudioTokens.RolePrimaryInk);
                UpdateRailCliVisual(_railCodexDot, _railCodexState, "Готов", StudioTokens.RoleTelegramInk);
                SetCliCardStatus(_claudeBadge, _claudeBadgeText, _claudeMetaText, true, true, false, "Подписка активна", "Claude Code CLI готов к работе в постоянном режиме.");
                SetCliCardStatus(_codexBadge, _codexBadgeText, _codexMetaText, true, true, false, "Подписка активна", "OpenAI Codex CLI готов к сложным задачам и анализу экрана.");
                if (_activeBrainBadgeText != null) _activeBrainBadgeText.Text = "Claude + Codex";
                return;
            }

            if (targetTabIndex == TabIdxVoice)
            {
                if (_navButtons[TabIdxCli] != null) _navButtons[TabIdxCli].SetBadge("2");
                UpdateRailCliVisual(_railClaudeDot, _railClaudeState, "Активен", StudioTokens.RolePrimaryInk);
                UpdateRailCliVisual(_railCodexDot, _railCodexState, "Готов", StudioTokens.RoleTelegramInk);
                if (_activeBrainBadgeText != null) _activeBrainBadgeText.Text = "Gemini 3 Flash · Авто";
                if (_windowsAutoStartCheck != null)
                {
                    _suppressAutoStartToggle = true;
                    try { _windowsAutoStartCheck.IsChecked = true; }
                    finally { _suppressAutoStartToggle = false; }
                }
                return;
            }

            if (_navButtons[TabIdxCli] != null) _navButtons[TabIdxCli].SetBadge("2");
            UpdateRailCliVisual(_railClaudeDot, _railClaudeState, "Активен", StudioTokens.RolePrimaryInk);
            UpdateRailCliVisual(_railCodexDot, _railCodexState, "Готов", StudioTokens.RoleTelegramInk);
            if (_activeBrainBadgeText != null) _activeBrainBadgeText.Text = "Gemini 3 Flash · Авто";
            if (_keyListView != null && _keyListView.Items.Count > 0) _keyListView.SelectedIndex = 0;
            ShowProbeBanner(true, "Ключ активен · Gemini 3 Flash · gemini-3-flash-preview · 380 мс");
            if (_footerStatusText != null)
            {
                _footerStatusText.Text = "Ключи защищены сейфом Windows и не попадают в открытые файлы";
            }
        }

        private void StartAsyncInitialStateLoad()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<ProviderKeyEntry> loadedKeys = new List<ProviderKeyEntry>();
                try
                {
                    List<ProviderKeyEntry> raw = ProviderVault.LoadEntries();
                    if (raw != null)
                    {
                        raw.Sort(delegate(ProviderKeyEntry a, ProviderKeyEntry b) { return a.Priority.CompareTo(b.Priority); });
                        loadedKeys.AddRange(raw);
                    }
                }
                catch (Exception ex)
                {
                    TrayLogger.Log("SETTINGS_VAULT_LOAD_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                }

                PersonalKbDocument loadedKb = new PersonalKbDocument();
                try
                {
                    PersonalKbDocument doc = PersonalKnowledgeBase.Load();
                    if (doc != null) loadedKb = doc;
                }
                catch (Exception ex)
                {
                    TrayLogger.Log("SETTINGS_KB_LOAD_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                }

                int skillsCount = 0;
                try { skillsCount = ProceduralSkillMemory.GetCount(); } catch { skillsCount = 0; }

                bool autoStart = false;
                try { autoStart = ProcessDetacher.IsWindowsAutoStartEnabled(); } catch { autoStart = false; }

                if (_isClosed) return;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_isClosed) return;
                    if (!_entriesMutatedByUser)
                    {
                        _entries.Clear();
                        _entries.AddRange(loadedKeys);
                        RefreshKeyPoolUi();
                    }
                    _kbCachedDoc = loadedKb;
                    _cachedSkillsCount = skillsCount;
                    _cachedAutoStartEnabled = autoStart;

                    if (_navButtons[TabIdxKb] != null)
                    {
                        _navButtons[TabIdxKb].SetBadge(CountKbEntries(_kbCachedDoc).ToString(CultureInfo.InvariantCulture));
                    }
                    if (_tabPages[TabIdxKb] != null)
                    {
                        RenderKbListItems();
                        ApplyCachedProceduralSkillsCountUi();
                    }
                    if (!_autoStartTouchedByUser && _windowsAutoStartCheck != null)
                    {
                        _suppressAutoStartToggle = true;
                        try { _windowsAutoStartCheck.IsChecked = autoStart; }
                        finally { _suppressAutoStartToggle = false; }
                    }
                    RefreshActiveBrainBadge();
                }));
            });
        }

        private void OnWindowSourceInitialized(object sender, EventArgs e)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    NativeMethods.ApplyWindows11DarkRoundedFrame(hwnd, 0x002B241E);
                }
            }
            catch { }

            ApplyDisplayAffinity(_workingSettings.ExcludeFromCapture);

            if (!_isQaSnapshotMode && !_cliProbedOnce)
            {
                _cliProbedOnce = true;
                ProbeClaudeAsync(true);
                ProbeCodexAsync(true);
            }
        }

        private void OnWindowClosed(object sender, EventArgs e)
        {
            DisposeInternal();
        }

        private void DisposeInternal()
        {
            _isClosed = true;
            try { if (_addKeyPasswordBox != null) _addKeyPasswordBox.Clear(); } catch { }
            try { if (_kbAccPasswordBox != null) _kbAccPasswordBox.Clear(); } catch { }

            if (_kbSearchDebounceTimer != null)
            {
                try { _kbSearchDebounceTimer.Stop(); } catch { }
                _kbSearchDebounceTimer = null;
            }
            StopKbDictationElapsedTimer();
            DisarmKbWipeConfirm();
            StopAndCleanupKbDictationOnClose();

            try
            {
                if (_liveOpCts != null)
                {
                    _liveOpCts.Cancel();
                    _liveOpCts.Dispose();
                    _liveOpCts = null;
                }
            }
            catch { }
        }

        private void ApplyDisplayAffinity(bool excludeFromCapture)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    NativeMethods.SetWindowDisplayAffinity(
                        hwnd,
                        excludeFromCapture ? NativeMethods.WDA_EXCLUDEFROMCAPTURE : NativeMethods.WDA_NONE);
                }
            }
            catch { }
        }

        private UIElement BuildWindowRootVisual(bool forQaRender)
        {
            var mainShell = new Grid
            {
                Background = StudioTokens.Brush(StudioTokens.AppCanvasBg),
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };
            mainShell.Resources.Add(typeof(ScrollBar), BuildDarkScrollBarStyle());
            mainShell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(228.0) });
            mainShell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

            UIElement leftRail = BuildLeftNavRail(forQaRender);
            Grid.SetColumn(leftRail, 0);
            mainShell.Children.Add(leftRail);

            var rightShell = new Grid
            {
                Background = StudioTokens.Brush(StudioTokens.AppCanvasBg)
            };
            rightShell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(52.0) }); // minimal top bar
            rightShell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // failover banner
            rightShell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) }); // lazy tab host
            rightShell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(54.0) }); // footer bar

            UIElement header = BuildHeaderBar();
            Grid.SetRow(header, 0);
            rightShell.Children.Add(header);

            _failoverBanner = BuildFailoverBanner();
            Grid.SetRow(_failoverBanner, 1);
            rightShell.Children.Add(_failoverBanner);

            _tabsHost = new Grid();
            Grid.SetRow(_tabsHost, 2);
            rightShell.Children.Add(_tabsHost);

            UIElement footer = BuildFooterBar();
            Grid.SetRow(footer, 3);
            rightShell.Children.Add(footer);

            Grid.SetColumn(rightShell, 1);
            mainShell.Children.Add(rightShell);

            return mainShell;
        }

        private UIElement BuildHeaderBar()
        {
            var header = new Border
            {
                Background = StudioTokens.Brush(StudioTokens.AppCanvasBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderHairline),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(24, 0, 16, 0)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _headerTitleText = new TextBlock
            {
                Text = TabTitles[TabIdxAi],
                FontFamily = StudioTokens.UiFont,
                FontSize = 19.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(_headerTitleText, 0);
            grid.Children.Add(_headerTitleText);

            _activeBrainPill = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = StudioTokens.Brush(StudioTokens.RolePrimarySurface),
                BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 3, 10, 3),
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            WindowChrome.SetIsHitTestVisibleInChrome(_activeBrainPill, true);

            var brainRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _activeBrainDot = new System.Windows.Shapes.Ellipse
            {
                Width = 7.0,
                Height = 7.0,
                Fill = StudioTokens.Brush(StudioTokens.RolePrimaryInk),
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            brainRow.Children.Add(_activeBrainDot);
            _activeBrainBadgeText = new TextBlock
            {
                Text = "Авто",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.RolePrimaryInk),
                VerticalAlignment = VerticalAlignment.Center
            };
            brainRow.Children.Add(_activeBrainBadgeText);
            _activeBrainPill.Child = brainRow;
            Grid.SetColumn(_activeBrainPill, 1);
            grid.Children.Add(_activeBrainPill);

            var closeBtn = new Border
            {
                Width = 32.0,
                Height = 32.0,
                CornerRadius = new CornerRadius(8),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Закрыть (Esc)",
                Child = new System.Windows.Shapes.Path
                {
                    Data = StudioTokens.CloseIconGeometry,
                    Stroke = StudioTokens.Brush(StudioTokens.AppInkSecondary),
                    StrokeThickness = 1.6,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    Width = 12.0,
                    Height = 12.0,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            WindowChrome.SetIsHitTestVisibleInChrome(closeBtn, true);
            closeBtn.MouseEnter += delegate
            {
                closeBtn.Background = StudioTokens.Brush(StudioTokens.AppSurfaceHover);
                closeBtn.BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderHairline);
            };
            closeBtn.MouseLeave += delegate
            {
                closeBtn.Background = Brushes.Transparent;
                closeBtn.BorderBrush = Brushes.Transparent;
            };
            closeBtn.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                if (!_isQaSnapshotMode) Close();
            };
            Grid.SetColumn(closeBtn, 2);
            grid.Children.Add(closeBtn);

            header.Child = grid;
            return header;
        }

        private UIElement BuildLeftNavRail(bool forQaRender)
        {
            var rail = new Border
            {
                Background = StudioTokens.Brush(StudioTokens.AppSidebarBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderHairline),
                BorderThickness = new Thickness(0, 0, 1, 0),
                Padding = new Thickness(14, 14, 14, 14)
            };

            var railGrid = new Grid();
            railGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            railGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
            railGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Brand header (draggable caption zone aligned with 52px top bar)
            var brandRow = new Grid { Margin = new Thickness(6, 2, 4, 18) };
            brandRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            brandRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            brandRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var brandMark = new Border
            {
                Width = 26.0,
                Height = 26.0,
                CornerRadius = new CornerRadius(7),
                Background = StudioTokens.Brush(StudioTokens.RolePrimarySurface),
                BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 9, 0),
                Child = new System.Windows.Shapes.Path
                {
                    Data = StudioTokens.SettingsIconGeometry,
                    Stroke = StudioTokens.Brush(StudioTokens.RolePrimaryInk),
                    StrokeThickness = 1.5,
                    Width = 13.0,
                    Height = 13.0,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(brandMark, 0);
            brandRow.Children.Add(brandMark);

            var brandTitle = new TextBlock
            {
                Text = "Skydive",
                FontFamily = StudioTokens.UiFont,
                FontSize = 15.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(brandTitle, 1);
            brandRow.Children.Add(brandTitle);

            var verText = new TextBlock
            {
                Text = "v" + AutoUpdater.CurrentVersion,
                FontFamily = StudioTokens.MonoFont,
                FontSize = 12.0,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkMuted),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(verText, 2);
            brandRow.Children.Add(verText);

            Grid.SetRow(brandRow, 0);
            railGrid.Children.Add(brandRow);

            var navStack = new StackPanel { Orientation = Orientation.Vertical };
            Geometry[] tabIcons = new Geometry[]
            {
                StudioTokens.NavAiIconGeometry,
                StudioTokens.NavCliIconGeometry,
                StudioTokens.NavVoiceIconGeometry,
                StudioTokens.NavProfileIconGeometry,
                StudioTokens.NavUpdateIconGeometry
            };
            string[] tabBadges = new string[]
            {
                _entries.Count.ToString(CultureInfo.InvariantCulture),
                string.Empty,
                string.Empty,
                CountKbEntries(_kbCachedDoc).ToString(CultureInfo.InvariantCulture),
                string.Empty
            };

            for (int i = 0; i < TabCount; i++)
            {
                int idx = i;
                var btn = new NavTabButton(TabTitles[i], tabIcons[i], tabBadges[i]);
                btn.Selected += delegate { SelectTab(idx); };
                _navButtons[i] = btn;
                navStack.Children.Add(btn);
            }

            Grid.SetRow(navStack, 1);
            railGrid.Children.Add(navStack);

            // Quiet hairline bottom status block (no nested cards)
            var bottomBlock = new Border
            {
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderHairline),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(6, 12, 6, 2)
            };
            var bottomStack = new StackPanel();
            bottomStack.Children.Add(BuildMiniStatusRow(
                "Claude Code",
                forQaRender ? "Активен" : "Проверка…",
                forQaRender ? StudioTokens.RolePrimaryInk : StudioTokens.AppInkMuted,
                out _railClaudeDot,
                out _railClaudeState));
            bottomStack.Children.Add(BuildMiniStatusRow(
                "Codex CLI",
                forQaRender ? "Готов" : "Проверка…",
                forQaRender ? StudioTokens.RoleTelegramInk : StudioTokens.AppInkMuted,
                out _railCodexDot,
                out _railCodexState));

            var vaultRow = new Grid
            {
                Margin = new Thickness(0, 10, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            vaultRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            vaultRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

            var vaultIcon = new System.Windows.Shapes.Path
            {
                Data = StudioTokens.LockVaultGeometry,
                Stroke = StudioTokens.Brush(StudioTokens.RolePrimaryInk),
                StrokeThickness = 1.4,
                Width = 13.0,
                Height = 13.0,
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(vaultIcon, 0);
            vaultRow.Children.Add(vaultIcon);

            var vaultLabel = new TextBlock
            {
                Text = "Сейф Windows · Локально",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkMuted),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(vaultLabel, 1);
            vaultRow.Children.Add(vaultLabel);
            bottomStack.Children.Add(vaultRow);

            bottomBlock.Child = bottomStack;
            Grid.SetRow(bottomBlock, 2);
            railGrid.Children.Add(bottomBlock);

            rail.Child = railGrid;
            return rail;
        }

        private static UIElement BuildMiniStatusRow(
            string name,
            string state,
            Color dotColor,
            out System.Windows.Shapes.Ellipse dotOut,
            out TextBlock stateTextOut)
        {
            var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            dotOut = new System.Windows.Shapes.Ellipse
            {
                Width = 7.0,
                Height = 7.0,
                Fill = StudioTokens.Brush(dotColor),
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(dotOut, 0);
            g.Children.Add(dotOut);

            var label = new TextBlock
            {
                Text = name,
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(label, 1);
            g.Children.Add(label);

            stateTextOut = new TextBlock
            {
                Text = state,
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(dotColor),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(stateTextOut, 2);
            g.Children.Add(stateTextOut);
            return g;
        }

        private static void UpdateRailCliVisual(
            System.Windows.Shapes.Ellipse dot,
            TextBlock stateText,
            string label,
            Color accent)
        {
            if (dot != null) dot.Fill = StudioTokens.Brush(accent);
            if (stateText != null)
            {
                stateText.Text = label ?? string.Empty;
                stateText.Foreground = StudioTokens.Brush(accent);
            }
        }

        private void EnsureTabMaterialized(int index)
        {
            if (index < 0 || index >= TabCount || _tabsHost == null) return;
            if (_tabPages[index] != null) return;

            UIElement page = null;
            if (index == TabIdxAi)
            {
                page = BuildTab1AiAndKeys();
            }
            else if (index == TabIdxCli)
            {
                page = BuildTab2CliSubscriptions();
            }
            else if (index == TabIdxVoice)
            {
                page = BuildTab3VoiceAndScreen();
            }
            else if (index == TabIdxKb)
            {
                page = BuildTab4ProfileAndKb();
            }
            else if (index == TabIdxUpdates)
            {
                page = BuildTab5Updates();
            }

            if (page != null)
            {
                page.Visibility = Visibility.Collapsed;
                _tabPages[index] = page;
                _tabsHost.Children.Add(page);

                if (index == TabIdxAi) RefreshKeyPoolUi();
                else if (index == TabIdxKb)
                {
                    RenderKbListItems();
                    ApplyCachedProceduralSkillsCountUi();
                    UpdateKbAsrModePillVisual(CheckLocalAsrAvailableSafe());
                }
            }
        }

        private void SelectTab(int index)
        {
            int target = ClampInt(index, 0, TabCount - 1);
            EnsureTabMaterialized(target);
            _activeTabIndex = target;

            if (_headerTitleText != null)
            {
                _headerTitleText.Text = TabTitles[target];
            }

            for (int i = 0; i < TabCount; i++)
            {
                if (_navButtons[i] != null) _navButtons[i].SetActive(i == target);
                if (_tabPages[i] != null)
                {
                    _tabPages[i].Visibility = (i == target) ? Visibility.Visible : Visibility.Collapsed;
                }
            }

            // Strictly ONE filled emerald CTA per view: tabs 0, 3, 4 have their own view hero CTA; tabs 1, 2 use Footer Save as primary
            if (_footerSaveBtn != null)
            {
                bool footerIsPrimary = (target == TabIdxCli || target == TabIdxVoice);
                _footerSaveBtn.SetTone(footerIsPrimary, false);
            }

            if (target != TabIdxKb)
            {
                DisarmKbWipeConfirm();
            }

            if (target == TabIdxCli && !_cliProbedOnce && !_isQaSnapshotMode)
            {
                _cliProbedOnce = true;
                ProbeClaudeAsync(true);
                ProbeCodexAsync(true);
            }
            else if (target == TabIdxKb && !_isQaSnapshotMode)
            {
                UpdateKbAsrModePillVisual(CheckLocalAsrAvailableSafe());
                RefreshKbListFromDiskAsync();
            }
        }

        private UIElement BuildTab1AiAndKeys()
        {
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(24, 16, 24, 16)
            };

            var stack = new StackPanel { Orientation = Orientation.Vertical };

            // Section 1: Strategy
            var stratCard = CreateSectionCard("Выбор модели по умолчанию", 12);
            var stratGrid = new Grid();
            stratGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300.0) });
            stratGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

            _strategyCombo = CreateDarkComboBox();
            _strategyCombo.Items.Add(new OptionItem(ProviderRouter.StrategyHybridFastDeep, "Гибрид: быстро и умно (рекомендуется)"));
            _strategyCombo.Items.Add(new OptionItem("auto", "Авто (Gemini 3 Flash / подписки CLI)"));
            _strategyCombo.Items.Add(new OptionItem("gemini", "Gemini 3 Flash"));
            _strategyCombo.Items.Add(new OptionItem("openai", "OpenAI"));
            _strategyCombo.Items.Add(new OptionItem("anthropic", "Anthropic Claude"));
            _strategyCombo.Items.Add(new OptionItem("openrouter", "OpenRouter"));
            _strategyCombo.Items.Add(new OptionItem("custom", "Свой сервер / Ollama"));
            _strategyCombo.Items.Add(new OptionItem("claude_cli", "Claude Code CLI"));
            _strategyCombo.Items.Add(new OptionItem("codex_cli", "OpenAI Codex CLI"));
            SelectComboByValue(_strategyCombo, _workingSettings.ActiveProviderStrategy);
            _strategyCombo.SelectionChanged += delegate
            {
                var opt = _strategyCombo.SelectedItem as OptionItem;
                if (opt != null)
                {
                    _workingSettings.ActiveProviderStrategy = opt.Value;
                    SyncEffectivePreferredModelsToWorkingSettings();
                    RefreshActiveBrainBadge();
                }
            };
            Grid.SetColumn(_strategyCombo, 0);
            stratGrid.Children.Add(_strategyCombo);

            var stratHint = new TextBlock
            {
                Text = "Быстрые команды выполняются мгновенно через Gemini, а сложные сценарии\u00A0— через Codex или Claude. При лимите запасной ключ подхватывает задачу автоматически.",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                LineHeight = 18.0,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(16, 0, 0, 0)
            };
            Grid.SetColumn(stratHint, 1);
            stratGrid.Children.Add(stratHint);

            ((StackPanel)stratCard.Child).Children.Add(stratGrid);
            stack.Children.Add(stratCard);

            // Section 2: Key Pool
            var poolCard = CreateSectionCard("Подключённые ключи", 12);
            var poolBody = (StackPanel)poolCard.Child;

            _keyListView = CreateDarkKeyListView();
            _keyListView.Height = 148.0;
            _keyListView.Margin = new Thickness(0, 0, 0, 10);
            poolBody.Children.Add(_keyListView);

            var actionRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var leftActions = new StackPanel { Orientation = Orientation.Horizontal };
            _testKeyBtn = new SettingsPillButton("Проверить", false, false);
            _testKeyBtn.Margin = new Thickness(0, 0, 8, 0);
            _testKeyBtn.Clicked += OnTestSelectedKeyClicked;
            leftActions.Children.Add(_testKeyBtn);

            var upBtn = new SettingsPillButton("Выше", false, false);
            upBtn.Margin = new Thickness(0, 0, 6, 0);
            upBtn.Clicked += delegate { MoveSelectedKeyPriority(-1); };
            leftActions.Children.Add(upBtn);

            var downBtn = new SettingsPillButton("Ниже", false, false);
            downBtn.Margin = new Thickness(0, 0, 6, 0);
            downBtn.Clicked += delegate { MoveSelectedKeyPriority(1); };
            leftActions.Children.Add(downBtn);

            var toggleBtn = new SettingsPillButton("Вкл / Выкл", false, false);
            toggleBtn.Clicked += OnToggleSelectedKeyClicked;
            leftActions.Children.Add(toggleBtn);

            Grid.SetColumn(leftActions, 0);
            actionRow.Children.Add(leftActions);

            var delBtn = new SettingsPillButton("Удалить", false, true);
            delBtn.Clicked += OnDeleteSelectedKeyClicked;
            Grid.SetColumn(delBtn, 2);
            actionRow.Children.Add(delBtn);
            poolBody.Children.Add(actionRow);

            _probeBannerText = new TextBlock
            {
                Text = string.Empty,
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                TextWrapping = TextWrapping.Wrap
            };
            _probeBanner = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 7, 12, 7),
                Margin = new Thickness(0, 4, 0, 0),
                Visibility = Visibility.Collapsed,
                Child = _probeBannerText
            };
            poolBody.Children.Add(_probeBanner);
            stack.Children.Add(poolCard);

            // Section 3: Add Key (ONLY primary emerald CTA on Tab 1)
            var addCard = CreateSectionCard("Добавить новый ключ", 0);
            var addBody = (StackPanel)addCard.Child;

            var row1 = new Grid { Margin = new Thickness(0) };
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(165.0) });
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10.0) });
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(155.0) });
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10.0) });
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10.0) });
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _addProviderCombo = CreateDarkComboBox();
            _addProviderCombo.Items.Add(new OptionItem(ProviderVault.ProviderGemini, "Gemini 3 Flash"));
            _addProviderCombo.Items.Add(new OptionItem(ProviderVault.ProviderOpenAi, "OpenAI"));
            _addProviderCombo.Items.Add(new OptionItem(ProviderVault.ProviderAnthropic, "Anthropic Claude"));
            _addProviderCombo.Items.Add(new OptionItem(ProviderVault.ProviderOpenRouter, "OpenRouter"));
            _addProviderCombo.Items.Add(new OptionItem(ProviderVault.ProviderCustom, "Свой сервер / Ollama"));
            _addProviderCombo.SelectedIndex = 0;

            UIElement provField = WrapField("Сервис", _addProviderCombo);
            Grid.SetColumn(provField, 0);
            row1.Children.Add(provField);

            _addLabelBox = CreateDarkTextBox("Название ключа для списка");
            UIElement labelField = WrapField("Название", WrapTextBoxWithWatermark(_addLabelBox, "Например: Основной"));
            Grid.SetColumn(labelField, 2);
            row1.Children.Add(labelField);

            _addKeyPasswordBox = CreateDarkPasswordBox();
            UIElement keyField = WrapField("Секретный ключ (сейф Windows)", WrapPasswordBoxWithWatermark(_addKeyPasswordBox, "Вставьте ключ API"));
            Grid.SetColumn(keyField, 4);
            row1.Children.Add(keyField);

            var addBtn = new SettingsPillButton("Добавить ключ", true, false);
            addBtn.VerticalAlignment = VerticalAlignment.Bottom;
            addBtn.Height = 34.0;
            addBtn.Clicked += OnAddKeyClicked;
            Grid.SetColumn(addBtn, 6);
            row1.Children.Add(addBtn);
            addBody.Children.Add(row1);

            var row2 = new Grid { Visibility = Visibility.Collapsed };
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10.0) });
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210.0) });

            _addBaseUrlBox = CreateDarkTextBox("Адрес сервера, если используете свой или локальный");
            UIElement urlField = WrapField("Адрес сервера (необязательно)", WrapTextBoxWithWatermark(_addBaseUrlBox, "https://api.example.com/v1"));
            Grid.SetColumn(urlField, 0);
            row2.Children.Add(urlField);

            _addModelOverrideBox = CreateDarkTextBox("Конкретная модель, если нужна не по умолчанию");
            UIElement modelField = WrapField("Модель (необязательно)", WrapTextBoxWithWatermark(_addModelOverrideBox, "Авто"));
            Grid.SetColumn(modelField, 2);
            row2.Children.Add(modelField);
            addBody.Children.Add(row2);

            _addAllowLoopbackCheck = CreateDarkCheckBox("Разрешить локальный сервер на этом ПК (Ollama / LM Studio)", false);
            _addAllowLoopbackCheck.Margin = new Thickness(0, 10, 0, 0);
            _addAllowLoopbackCheck.Visibility = Visibility.Collapsed;
            addBody.Children.Add(_addAllowLoopbackCheck);

            _addProviderCombo.SelectionChanged += delegate
            {
                var opt = _addProviderCombo.SelectedItem as OptionItem;
                bool isCustom = opt != null && string.Equals(opt.Value, ProviderVault.ProviderCustom, StringComparison.OrdinalIgnoreCase);
                row1.Margin = isCustom ? new Thickness(0, 0, 0, 10) : new Thickness(0);
                row2.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
                _addAllowLoopbackCheck.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
            };

            stack.Children.Add(addCard);
            scroll.Content = stack;
            return scroll;
        }

        private UIElement BuildTab2CliSubscriptions()
        {
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(24, 16, 24, 16)
            };

            var stack = new StackPanel { Orientation = Orientation.Vertical };

            stack.Children.Add(new TextBlock
            {
                Text = "Подключайте официальные подписки Claude Code и OpenAI Codex без ключей API. Skydive запускает установленные программы напрямую и не читает ваши файлы входа.",
                FontFamily = StudioTokens.UiFont,
                FontSize = 13.0,
                LineHeight = 19.0,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 14)
            });

            var claudeCard = BuildCliCard(
                "Claude Code CLI",
                "Официальное приложение Anthropic для подписки Claude Pro и Max",
                _workingSettings.EnableClaudeCliBridge,
                delegate(bool val)
                {
                    _workingSettings.EnableClaudeCliBridge = val;
                    RefreshActiveBrainBadge();
                },
                delegate { ProbeClaudeAsync(false); },
                delegate { OnResetCliCircuitBreakerClicked(CliBridgeProvider.BridgeClaude); },
                delegate { LaunchCliLoginTerminal("claude", "auth login --claudeai"); },
                out _claudeBadge,
                out _claudeBadgeText,
                out _claudeMetaText,
                out _probeClaudeBtn,
                out _resetClaudeCbBtn);

            var claudeBody = claudeCard.Child as StackPanel;
            if (claudeBody != null)
            {
                var claudeModelCombo = CreateDarkComboBox();
                claudeModelCombo.Items.Add(new OptionItem("claude-sonnet-5-6", "Claude Sonnet 5.6 (сбалансированная, рекомендуется)"));
                claudeModelCombo.Items.Add(new OptionItem("claude-haiku-5-5", "Claude Haiku 5.5 (быстрая и экономная)"));
                claudeModelCombo.Items.Add(new OptionItem("claude-opus-5-5", "Claude Opus 5.5 (максимальная глубина)"));
                SelectComboByValue(claudeModelCombo, _selectedClaudeModel);
                claudeModelCombo.SelectionChanged += delegate
                {
                    var opt = claudeModelCombo.SelectedItem as OptionItem;
                    if (opt != null && !string.IsNullOrEmpty(opt.Value))
                    {
                        _selectedClaudeModel = opt.Value;
                        _claudeModelTouched = true;
                        _lastEditedCliBridge = CliBridgeProvider.BridgeClaude;
                        SyncEffectivePreferredModelsToWorkingSettings();
                        RefreshActiveBrainBadge();
                    }
                };
                claudeBody.Children.Add(new Border
                {
                    Margin = new Thickness(0, 12, 0, 0),
                    Child = WrapField("Модель Claude для подписки", claudeModelCombo)
                });
            }
            stack.Children.Add(claudeCard);

            var codexCard = BuildCliCard(
                "OpenAI Codex CLI",
                "Официальное приложение OpenAI для подписки ChatGPT Plus и Pro",
                _workingSettings.EnableCodexCliBridge,
                delegate(bool val)
                {
                    _workingSettings.EnableCodexCliBridge = val;
                    RefreshActiveBrainBadge();
                },
                delegate { ProbeCodexAsync(false); },
                delegate { OnResetCliCircuitBreakerClicked(CliBridgeProvider.BridgeCodex); },
                delegate { LaunchCliLoginTerminal("codex", "login"); },
                out _codexBadge,
                out _codexBadgeText,
                out _codexMetaText,
                out _probeCodexBtn,
                out _resetCodexCbBtn);

            var codexBody = codexCard.Child as StackPanel;
            if (codexBody != null)
            {
                var codexModelCombo = CreateDarkComboBox();
                codexModelCombo.Items.Add(new OptionItem("auto", "Авто (GPT-6.3 Astra / GPT-6.2 Astra, рекомендуется)"));
                codexModelCombo.Items.Add(new OptionItem("gpt-6.3-astra", "GPT-6.3 Astra (сложные задачи и экран)"));
                codexModelCombo.Items.Add(new OptionItem("gpt-6.2-astra", "GPT-6.2 Astra (быстрые команды)"));
                SelectComboByValue(codexModelCombo, _selectedCodexModel);
                codexModelCombo.SelectionChanged += delegate
                {
                    var opt = codexModelCombo.SelectedItem as OptionItem;
                    if (opt != null && !string.IsNullOrEmpty(opt.Value))
                    {
                        _selectedCodexModel = opt.Value;
                        _codexModelTouched = true;
                        _lastEditedCliBridge = CliBridgeProvider.BridgeCodex;
                        SyncEffectivePreferredModelsToWorkingSettings();
                        RefreshActiveBrainBadge();
                    }
                };
                codexBody.Children.Add(new Border
                {
                    Margin = new Thickness(0, 12, 0, 0),
                    Child = WrapField("Модель Codex для подписки", codexModelCombo)
                });
            }
            stack.Children.Add(codexCard);

            scroll.Content = stack;
            return scroll;
        }

        private Border BuildCliCard(
            string title,
            string subtitle,
            bool initialEnabled,
            Action<bool> onToggleChanged,
            Action onProbeClicked,
            Action onResetBreakerClicked,
            Action onLoginClicked,
            out Border statusBadge,
            out TextBlock statusBadgeText,
            out TextBlock metaText,
            out SettingsPillButton probeBtn,
            out SettingsPillButton resetBreakerBtn)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = StudioTokens.Brush(StudioTokens.AppSurfaceBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderHairline),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(18, 16, 18, 16),
                Margin = new Thickness(0, 0, 0, 14)
            };

            var body = new StackPanel { Orientation = Orientation.Vertical };

            var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleStack = new StackPanel();
            titleStack.Children.Add(new TextBlock
            {
                Text = title,
                FontFamily = StudioTokens.UiFont,
                FontSize = 15.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary)
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkMuted),
                Margin = new Thickness(0, 3, 0, 0)
            });
            Grid.SetColumn(titleStack, 0);
            headerGrid.Children.Add(titleStack);

            statusBadgeText = new TextBlock
            {
                Text = "Проверка…",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary)
            };
            statusBadge = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = StudioTokens.Brush(StudioTokens.AppSurfaceSubtle),
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderHairline),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 3, 10, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = statusBadgeText
            };
            Grid.SetColumn(statusBadge, 1);
            headerGrid.Children.Add(statusBadge);
            body.Children.Add(headerGrid);

            metaText = new TextBlock
            {
                Text = "Нажмите «Проверить», чтобы убедиться, что приложение установлено и вход выполнен.",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            };
            body.Children.Add(metaText);

            CheckBox enableCheck = CreateDarkCheckBox("Использовать эту подписку при работе Skydive", initialEnabled);
            enableCheck.Margin = new Thickness(0, 0, 0, 12);
            enableCheck.Checked += delegate { onToggleChanged(true); };
            enableCheck.Unchecked += delegate { onToggleChanged(false); };
            body.Children.Add(enableCheck);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal };
            probeBtn = new SettingsPillButton("Проверить", false, false);
            probeBtn.Margin = new Thickness(0, 0, 8, 0);
            probeBtn.Clicked += onProbeClicked;
            btnRow.Children.Add(probeBtn);

            resetBreakerBtn = new SettingsPillButton("Сбросить паузу", false, true);
            resetBreakerBtn.Margin = new Thickness(0, 0, 8, 0);
            resetBreakerBtn.Visibility = Visibility.Collapsed;
            resetBreakerBtn.ToolTip = "Снять защитную паузу после сбоя и повторить проверку";
            resetBreakerBtn.Clicked += onResetBreakerClicked;
            btnRow.Children.Add(resetBreakerBtn);

            var loginBtn = new SettingsPillButton("Войти в терминале", false, false);
            loginBtn.Clicked += onLoginClicked;
            btnRow.Children.Add(loginBtn);
            body.Children.Add(btnRow);

            card.Child = body;
            return card;
        }

        private UIElement BuildTab3VoiceAndScreen()
        {
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(24, 16, 24, 16)
            };

            var stack = new StackPanel { Orientation = Orientation.Vertical };

            // Section 1: Microphone & Dialog
            var voiceCard = CreateSectionCard("Микрофон и диалог", 14);
            var voiceBody = (StackPanel)voiceCard.Child;

            _listeningModeCombo = CreateDarkComboBox();
            _listeningModeCombo.Width = 300.0;
            _listeningModeCombo.HorizontalAlignment = HorizontalAlignment.Left;
            _listeningModeCombo.Items.Add(new OptionItem(UserSettings.ModeSmartHandsFree, "Свободные руки"));
            _listeningModeCombo.Items.Add(new OptionItem(UserSettings.ModeWakeWord, "По слову «Скайдайв»"));
            _listeningModeCombo.Items.Add(new OptionItem(UserSettings.ModePushToTalk, "По горячей клавише"));
            SelectComboByValue(_listeningModeCombo, _workingSettings.ListeningMode);
            _listeningModeCombo.SelectionChanged += delegate
            {
                var opt = _listeningModeCombo.SelectedItem as OptionItem;
                if (opt != null) _workingSettings.ListeningMode = opt.Value;
            };
            voiceBody.Children.Add(WrapField("Режим прослушивания", _listeningModeCombo));

            var timeoutHeader = new Grid { Margin = new Thickness(0, 16, 0, 8) };
            timeoutHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            timeoutHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            timeoutHeader.Children.Add(new TextBlock
            {
                Text = "Пауза ожидания продолжения диалога без повтора «Скайдайв»",
                FontFamily = StudioTokens.UiFont,
                FontSize = 13.0,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                VerticalAlignment = VerticalAlignment.Center
            });

            _dialogTimeoutValueText = new TextBlock
            {
                Text = _workingSettings.DialogTimeoutSec.ToString(CultureInfo.InvariantCulture) + " сек",
                FontFamily = StudioTokens.MonoFont,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.RolePrimaryInk),
                VerticalAlignment = VerticalAlignment.Center
            };
            var timeoutPill = new Border
            {
                CornerRadius = new CornerRadius(7),
                Background = StudioTokens.Brush(StudioTokens.RolePrimarySurface),
                BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(9, 3, 9, 3),
                Child = _dialogTimeoutValueText
            };
            Grid.SetColumn(timeoutPill, 1);
            timeoutHeader.Children.Add(timeoutPill);
            voiceBody.Children.Add(timeoutHeader);

            _dialogTimeoutSlider = new Slider
            {
                Minimum = UserSettings.MinDialogTimeoutSec,
                Maximum = UserSettings.MaxDialogTimeoutSec,
                Value = ClampInt(_workingSettings.DialogTimeoutSec, UserSettings.MinDialogTimeoutSec, UserSettings.MaxDialogTimeoutSec),
                TickFrequency = 5.0,
                SmallChange = 5.0,
                LargeChange = 10.0,
                IsSnapToTickEnabled = true,
                Style = BuildDarkSliderStyle()
            };
            _dialogTimeoutSlider.ValueChanged += delegate
            {
                int sec = (int)Math.Round(_dialogTimeoutSlider.Value);
                _workingSettings.DialogTimeoutSec = sec;
                if (_dialogTimeoutValueText != null)
                {
                    _dialogTimeoutValueText.Text = sec.ToString(CultureInfo.InvariantCulture) + " сек";
                }
            };
            voiceBody.Children.Add(_dialogTimeoutSlider);
            stack.Children.Add(voiceCard);

            // Section 2: Screen & Speech Options
            var screenCard = CreateSectionCard("Экранные подсказки и скорость речи", 14);
            var screenBody = (StackPanel)screenCard.Child;

            CheckBox enableOverlayCheck = CreateDarkCheckBox(
                "Показывать экранные подсказки и подсветку кнопок поверх окон",
                _workingSettings.EnableScreenOverlay);
            enableOverlayCheck.Margin = new Thickness(0, 2, 0, 12);
            enableOverlayCheck.Checked += delegate { _workingSettings.EnableScreenOverlay = true; };
            enableOverlayCheck.Unchecked += delegate { _workingSettings.EnableScreenOverlay = false; };
            screenBody.Children.Add(enableOverlayCheck);

            CheckBox enableLiveStreamingCheck = CreateDarkCheckBox(
                "Ускоренное распознавание речи в реальном времени",
                _workingSettings.EnableLiveStreaming);
            enableLiveStreamingCheck.Margin = new Thickness(0, 0, 0, 12);
            enableLiveStreamingCheck.Checked += delegate { _workingSettings.EnableLiveStreaming = true; };
            enableLiveStreamingCheck.Unchecked += delegate { _workingSettings.EnableLiveStreaming = false; };
            screenBody.Children.Add(enableLiveStreamingCheck);

            CheckBox enableLiveBrainWsCheck = CreateDarkCheckBox(
                "Экспериментальный голосовой канал напрямую с моделью (обычно быстрее оставить выключенным)",
                _workingSettings.EnableLiveBrainWs);
            enableLiveBrainWsCheck.Margin = new Thickness(0, 0, 0, 12);
            enableLiveBrainWsCheck.Checked += delegate { _workingSettings.EnableLiveBrainWs = true; };
            enableLiveBrainWsCheck.Unchecked += delegate { _workingSettings.EnableLiveBrainWs = false; };
            screenBody.Children.Add(enableLiveBrainWsCheck);

            CheckBox excludeFromCaptureCheck = CreateDarkCheckBox(
                "Скрывать панель Skydive и окно настроек на скриншотах и записи экрана",
                _workingSettings.ExcludeFromCapture);
            excludeFromCaptureCheck.Checked += delegate
            {
                _workingSettings.ExcludeFromCapture = true;
                ApplyDisplayAffinity(true);
            };
            excludeFromCaptureCheck.Unchecked += delegate
            {
                _workingSettings.ExcludeFromCapture = false;
                ApplyDisplayAffinity(false);
            };
            screenBody.Children.Add(excludeFromCaptureCheck);
            stack.Children.Add(screenCard);

            // Section 3: Windows Auto-Start (populated asynchronously, zero blocking on UI thread)
            var startupCard = CreateSectionCard("Запуск вместе с Windows", 0);
            var startupBody = (StackPanel)startupCard.Child;

            _windowsAutoStartCheck = CreateDarkCheckBox(
                "Запускать Skydive автоматически при входе в Windows",
                _cachedAutoStartEnabled);
            _windowsAutoStartCheck.Margin = new Thickness(0, 2, 0, 8);
            _windowsAutoStartCheck.Checked += delegate { OnWindowsAutoStartToggled(true); };
            _windowsAutoStartCheck.Unchecked += delegate { OnWindowsAutoStartToggled(false); };
            startupBody.Children.Add(_windowsAutoStartCheck);

            startupBody.Children.Add(new TextBlock
            {
                Text = "Skydive запускается самостоятельно и продолжает работать в фоне, даже если вы закроете редактор или терминал.",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                LineHeight = 18.0,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkMuted),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(24, 0, 0, 0)
            });

            stack.Children.Add(startupCard);
            scroll.Content = stack;
            return scroll;
        }

        private UIElement BuildTab4ProfileAndKb()
        {
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(20, 8, 20, 8)
            };

            var stack = new StackPanel { Orientation = Orientation.Vertical };

            // Section 1: Hero Natural Dictation-to-Vault Studio
            var teachCard = CreateSectionCard(string.Empty, 6);
            teachCard.Padding = new Thickness(14, 8, 14, 8);
            var teachBody = (StackPanel)teachCard.Child;

            var teachHeader = new Grid { Margin = new Thickness(0, 0, 0, 3) };
            teachHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            teachHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            teachHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var teachTitle = new TextBlock
            {
                Text = "Расскажите о своём ПК и аккаунтах",
                FontFamily = StudioTokens.UiFont,
                FontSize = 15.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(teachTitle, 0);
            teachHeader.Children.Add(teachTitle);

            _kbAsrModeText = new TextBlock
            {
                Text = "Локально на ПК",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.RolePrimaryInk)
            };
            _kbAsrModePill = new Border
            {
                CornerRadius = new CornerRadius(11),
                Background = StudioTokens.Brush(StudioTokens.RolePrimarySurface),
                BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 3, 10, 3),
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = _kbAsrModeText
            };
            Grid.SetColumn(_kbAsrModePill, 1);
            teachHeader.Children.Add(_kbAsrModePill);

            CheckBox enableKbCheck = CreateDarkCheckBox("База активна", _workingSettings.EnablePersonalKnowledgeBase);
            enableKbCheck.Checked += delegate { _workingSettings.EnablePersonalKnowledgeBase = true; };
            enableKbCheck.Unchecked += delegate { _workingSettings.EnablePersonalKnowledgeBase = false; };
            Grid.SetColumn(enableKbCheck, 2);
            teachHeader.Children.Add(enableKbCheck);
            teachBody.Children.Add(teachHeader);

            _kbDictationSubtitleText = new TextBlock
            {
                Text = "Надиктуйте простым языком про ваши программы и аккаунты с телефонами\u00A0— пароли сразу перехватываются и шифруются в локальный сейф Windows.",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                LineHeight = 17.0,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4)
            };
            teachBody.Children.Add(_kbDictationSubtitleText);

            _kbPromptBox = CreateDarkMultilineTextBox(
                56.0,
                "Опишите голосом или текстом свои аккаунты, роли (основной / резерв), телефоны и рабочие программы");
            UIElement promptWrapped = WrapMultilineTextBoxWithWatermark(
                _kbPromptBox,
                "Например: «Основная почта alex.main@example.com, два Telegram на +7 999 123-45-67, старую почту держи в резерве и по умолчанию не используй…»");
            teachBody.Children.Add(promptWrapped);

            var kbBtnRow = new Grid { Margin = new Thickness(0, 5, 0, 0) };
            kbBtnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            kbBtnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            kbBtnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var kbLeftBtns = new StackPanel { Orientation = Orientation.Horizontal };

            // STRICTLY ONE filled emerald primary CTA on Tab 4
            _kbDictateBtn = new SettingsPillButton("Надиктовать всё", true, false);
            _kbDictateBtn.Margin = new Thickness(0, 0, 8, 0);
            _kbDictateBtn.ToolTip = "Свободная запись голоса до нажатия «Остановить запись»";
            _kbDictateBtn.Clicked += OnKbDictateClicked;
            kbLeftBtns.Children.Add(_kbDictateBtn);

            _kbCompileBtn = new SettingsPillButton("Разобрать и сохранить", false, false);
            _kbCompileBtn.Margin = new Thickness(0, 0, 8, 0);
            _kbCompileBtn.Clicked += OnKbCompileClicked;
            kbLeftBtns.Children.Add(_kbCompileBtn);

            _kbScanPcBtn = new SettingsPillButton("Сканировать ПК", false, false);
            _kbScanPcBtn.Clicked += OnKbScanPcClicked;
            kbLeftBtns.Children.Add(_kbScanPcBtn);

            Grid.SetColumn(kbLeftBtns, 0);
            kbBtnRow.Children.Add(kbLeftBtns);

            var kbRightBtns = new StackPanel { Orientation = Orientation.Horizontal };
            _kbImportBtn = new SettingsPillButton("Импорт", false, false);
            _kbImportBtn.Margin = new Thickness(0, 0, 6, 0);
            _kbImportBtn.ToolTip = "Загрузить сохранённую копию базы из файла";
            _kbImportBtn.Clicked += OnKbImportSafeClicked;
            kbRightBtns.Children.Add(_kbImportBtn);

            _kbExportBtn = new SettingsPillButton("Экспорт", false, false);
            _kbExportBtn.Margin = new Thickness(0, 0, 6, 0);
            _kbExportBtn.ToolTip = "Сохранить копию базы без паролей в файл";
            _kbExportBtn.Clicked += OnKbExportSafeClicked;
            kbRightBtns.Children.Add(_kbExportBtn);

            _kbWipeBtn = new SettingsPillButton("Очистить", false, true);
            _kbWipeBtn.ToolTip = "Двойное нажатие удалит всю базу и сохранённые пароли";
            _kbWipeBtn.Clicked += OnKbWipeAllClicked;
            kbRightBtns.Children.Add(_kbWipeBtn);

            Grid.SetColumn(kbRightBtns, 2);
            kbBtnRow.Children.Add(kbRightBtns);
            teachBody.Children.Add(kbBtnRow);

            _kbStatusBannerText = new TextBlock
            {
                Text = string.Empty,
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                TextWrapping = TextWrapping.Wrap
            };
            _kbStatusBanner = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 6, 0, 0),
                Visibility = Visibility.Collapsed,
                Child = _kbStatusBannerText
            };
            teachBody.Children.Add(_kbStatusBanner);
            stack.Children.Add(teachCard);

            // Section 2: Quick Account Add with Role & Phone
            var accCard = CreateSectionCard(string.Empty, 6);
            accCard.Padding = new Thickness(14, 7, 14, 7);
            var accBody = (StackPanel)accCard.Child;

            var accHeader = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            accHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            accHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            accHeader.Children.Add(new TextBlock
            {
                Text = "Быстрое добавление аккаунта",
                FontFamily = StudioTokens.UiFont,
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                VerticalAlignment = VerticalAlignment.Center
            });

            var vaultBadgeRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            vaultBadgeRow.Children.Add(new System.Windows.Shapes.Path
            {
                Data = StudioTokens.LockVaultGeometry,
                Stroke = StudioTokens.Brush(StudioTokens.RolePrimaryInk),
                StrokeThickness = 1.4,
                Width = 12.0,
                Height = 12.0,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            vaultBadgeRow.Children.Add(new TextBlock
            {
                Text = "Сейф Windows",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.RolePrimaryInk)
            });
            var vaultChip = new Border
            {
                CornerRadius = new CornerRadius(11),
                Background = StudioTokens.Brush(StudioTokens.RolePrimarySurface),
                BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 3, 10, 3),
                Child = vaultBadgeRow
            };
            Grid.SetColumn(vaultChip, 1);
            accHeader.Children.Add(vaultChip);
            accBody.Children.Add(accHeader);

            var accRow1 = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            accRow1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200.0) });
            accRow1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8.0) });
            accRow1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            accRow1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8.0) });
            accRow1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

            _kbAccRoleCombo = CreateDarkComboBox();
            _kbAccRoleCombo.Height = 30.0;
            _kbAccRoleCombo.Items.Add(new OptionItem(KbAccountEntry.RolePrimary, "Основной"));
            _kbAccRoleCombo.Items.Add(new OptionItem(KbAccountEntry.RoleWork, "Рабочий"));
            _kbAccRoleCombo.Items.Add(new OptionItem(KbAccountEntry.RoleTelegram, "Telegram"));
            _kbAccRoleCombo.Items.Add(new OptionItem(KbAccountEntry.RoleSecondary, "Обычный"));
            _kbAccRoleCombo.Items.Add(new OptionItem(KbAccountEntry.RoleBackupDoNotUse, "Резерв\u00A0— не использовать"));
            _kbAccRoleCombo.SelectedIndex = 0;
            UIElement roleField = WrapField("Роль", _kbAccRoleCombo);
            Grid.SetColumn(roleField, 0);
            accRow1.Children.Add(roleField);

            _kbAccAliasBox = CreateDarkTextBox("Понятное название аккаунта");
            _kbAccAliasBox.Height = 30.0;
            UIElement aliasField = WrapField("Название", WrapTextBoxWithWatermark(_kbAccAliasBox, "Например: Основной Google"));
            Grid.SetColumn(aliasField, 2);
            accRow1.Children.Add(aliasField);

            _kbAccServicesBox = CreateDarkTextBox("Сайты или приложения через запятую");
            _kbAccServicesBox.Height = 30.0;
            UIElement servicesField = WrapField("Сервисы", WrapTextBoxWithWatermark(_kbAccServicesBox, "gmail, telegram, github"));
            Grid.SetColumn(servicesField, 4);
            accRow1.Children.Add(servicesField);
            accBody.Children.Add(accRow1);

            var accRow2 = new Grid();
            accRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(168.0) });
            accRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8.0) });
            accRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            accRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8.0) });
            accRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            accRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8.0) });
            accRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _kbAccPhoneBox = CreateDarkTextBox("Номер телефона, если привязан к аккаунту");
            _kbAccPhoneBox.Height = 30.0;
            UIElement phoneField = WrapField("Телефон", WrapTextBoxWithWatermark(_kbAccPhoneBox, "+7 999 123-45-67"));
            Grid.SetColumn(phoneField, 0);
            accRow2.Children.Add(phoneField);

            _kbAccLoginBox = CreateDarkTextBox("Почта, логин или @username");
            _kbAccLoginBox.Height = 30.0;
            UIElement loginField = WrapField("Логин / Email", WrapTextBoxWithWatermark(_kbAccLoginBox, "user@example.com"));
            Grid.SetColumn(loginField, 2);
            accRow2.Children.Add(loginField);

            _kbAccPasswordBox = CreateDarkPasswordBox();
            _kbAccPasswordBox.Height = 30.0;
            _kbAccPasswordBox.ToolTip = "Шифруется локально в сейфе Windows и никогда не отправляется в сеть";
            UIElement passField = WrapField("Пароль (сейф)", WrapPasswordBoxWithWatermark(_kbAccPasswordBox, "••••••"));
            Grid.SetColumn(passField, 4);
            accRow2.Children.Add(passField);

            _kbSaveAccountBtn = new SettingsPillButton("Добавить", false, false);
            _kbSaveAccountBtn.VerticalAlignment = VerticalAlignment.Bottom;
            _kbSaveAccountBtn.MinHeight = 30.0;
            _kbSaveAccountBtn.Height = 30.0;
            _kbSaveAccountBtn.Clicked += OnKbSaveAccountClicked;
            Grid.SetColumn(_kbSaveAccountBtn, 6);
            accRow2.Children.Add(_kbSaveAccountBtn);
            accBody.Children.Add(accRow2);
            stack.Children.Add(accCard);

            // Section 3: Scannable Single-Line Account & Knowledge List (Virtualized Recycling + 120ms Debounced Search)
            var listCard = CreateSectionCard(string.Empty, 6);
            listCard.Padding = new Thickness(14, 7, 14, 7);
            var listBody = (StackPanel)listCard.Child;

            var listHeader = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            listHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            listHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            listHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240.0) });

            var listTitleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            listTitleStack.Children.Add(new TextBlock
            {
                Text = "Сохранённые аккаунты и знания",
                FontFamily = StudioTokens.UiFont,
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                VerticalAlignment = VerticalAlignment.Center
            });

            _kbCountBadgeText = new TextBlock
            {
                Text = "Пусто",
                FontFamily = StudioTokens.MonoFont,
                FontSize = 12.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary)
            };
            var countPill = new Border
            {
                CornerRadius = new CornerRadius(11),
                Background = StudioTokens.Brush(StudioTokens.AppSurfaceSubtle),
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderHairline),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 3, 10, 3),
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = _kbCountBadgeText
            };
            listTitleStack.Children.Add(countPill);
            Grid.SetColumn(listTitleStack, 0);
            listHeader.Children.Add(listTitleStack);

            _kbSearchBox = CreateDarkTextBox("Поиск по названию, логину, телефону или приложению");
            _kbSearchBox.Height = 30.0;
            _kbSearchBox.TextChanged += OnKbSearchTextChanged;
            UIElement searchWrapped = WrapTextBoxWithWatermark(_kbSearchBox, "Поиск по базе…");
            Grid.SetColumn(searchWrapped, 2);
            listHeader.Children.Add(searchWrapped);
            listBody.Children.Add(listHeader);

            var filterToolbar = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            filterToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            filterToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _kbFilterButtons.Clear();
            var pillsRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            string[,] filterSpecs = new string[,]
            {
                { "all", "Все" },
                { "account", "Аккаунты" },
                { "app", "Приложения" },
                { "plugin", "Плагины" },
                { "contact", "Контакты" },
                { "fact", "Факты" }
            };
            for (int i = 0; i < filterSpecs.GetLength(0); i++)
            {
                string catKey = filterSpecs[i, 0];
                string catLabel = filterSpecs[i, 1];
                var pill = new KbFilterPillButton(catLabel);
                pill.SetActive(string.Equals(catKey, _kbActiveCategoryFilter, StringComparison.OrdinalIgnoreCase));
                pill.Clicked += delegate { SelectKbCategoryFilter(catKey); };
                _kbFilterButtons[catKey] = pill;
                pillsRow.Children.Add(pill);
            }
            Grid.SetColumn(pillsRow, 0);
            filterToolbar.Children.Add(pillsRow);

            _kbDeleteSelectedBtn = new SettingsPillButton("Удалить выбранное", false, true);
            _kbDeleteSelectedBtn.MinHeight = 28.0;
            _kbDeleteSelectedBtn.Padding = new Thickness(11, 4, 11, 4);
            _kbDeleteSelectedBtn.Clicked += OnKbDeleteSelectedClicked;
            Grid.SetColumn(_kbDeleteSelectedBtn, 1);
            filterToolbar.Children.Add(_kbDeleteSelectedBtn);
            listBody.Children.Add(filterToolbar);

            _kbListView = CreateDarkKbListView();
            _kbListView.Height = 188.0;
            listBody.Children.Add(_kbListView);
            stack.Children.Add(listCard);

            // Section 4: Выученные алгоритмы (SOTA-R2-MIN-02: wrapped >=12px hint linked to «База активна»)
            var skillsCard = CreateSectionCard(string.Empty, 0);
            skillsCard.Padding = new Thickness(14, 9, 14, 9);
            var skillsGrid = new Grid();
            skillsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            skillsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var skillsLeft = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 0, 14, 0) };
            var skillsTitleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            skillsTitleRow.Children.Add(new TextBlock
            {
                Text = "Выученные алгоритмы",
                FontFamily = StudioTokens.UiFont,
                FontSize = 14.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                VerticalAlignment = VerticalAlignment.Center
            });

            _skillsCountBadgeText = new TextBlock
            {
                Text = "0 алгоритмов",
                FontFamily = StudioTokens.MonoFont,
                FontSize = 12.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.RolePrimaryInk)
            };
            skillsTitleRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(11),
                Background = StudioTokens.Brush(StudioTokens.RolePrimarySurface),
                BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 3, 10, 3),
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = _skillsCountBadgeText
            });
            skillsLeft.Children.Add(skillsTitleRow);

            skillsLeft.Children.Add(new TextBlock
            {
                Text = "Локальная память успешных многошаговых действий (без паролей). Управляется переключателем «База активна» выше.",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                LineHeight = 17.0,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkMuted),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 5, 0, 0)
            });
            Grid.SetColumn(skillsLeft, 0);
            skillsGrid.Children.Add(skillsLeft);

            _clearSkillsBtn = new SettingsPillButton("Очистить алгоритмы", false, true);
            _clearSkillsBtn.VerticalAlignment = VerticalAlignment.Center;
            _clearSkillsBtn.ToolTip = "Удалить все сохранённые выученные алгоритмы";
            _clearSkillsBtn.Clicked += OnClearProceduralSkillsClicked;
            Grid.SetColumn(_clearSkillsBtn, 1);
            skillsGrid.Children.Add(_clearSkillsBtn);

            ((StackPanel)skillsCard.Child).Children.Add(skillsGrid);
            stack.Children.Add(skillsCard);

            scroll.Content = stack;
            return scroll;
        }

        private UIElement BuildTab5Updates()
        {
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(24, 16, 24, 16)
            };

            var stack = new StackPanel { Orientation = Orientation.Vertical };

            var verCard = CreateSectionCard("Версия и обновления", 14);
            var verBody = (StackPanel)verCard.Child;

            var verHeader = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            verHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            verHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var verInfo = new StackPanel();
            verInfo.Children.Add(new TextBlock
            {
                Text = "Skydive v" + AutoUpdater.CurrentVersion,
                FontFamily = StudioTokens.UiFont,
                FontSize = 18.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary)
            });
            verInfo.Children.Add(new TextBlock
            {
                Text = "Windows 64-bit · Проверка подлинности файла перед установкой",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkMuted),
                Margin = new Thickness(0, 3, 0, 0)
            });
            Grid.SetColumn(verInfo, 0);
            verHeader.Children.Add(verInfo);

            var verPill = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = StudioTokens.Brush(StudioTokens.RoleTelegramSurface),
                BorderBrush = StudioTokens.Brush(StudioTokens.SkyBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 3, 10, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "v" + AutoUpdater.CurrentVersion,
                    FontFamily = StudioTokens.MonoFont,
                    FontSize = 12.0,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = StudioTokens.Brush(StudioTokens.RoleTelegramInk)
                }
            };
            Grid.SetColumn(verPill, 1);
            verHeader.Children.Add(verPill);
            verBody.Children.Add(verHeader);

            _updateStatusTitle = new TextBlock
            {
                Text = "Обновления проверяются анонимно\u00A0— без телеметрии и идентификаторов ПК.",
                FontFamily = StudioTokens.UiFont,
                FontSize = 13.0,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                TextWrapping = TextWrapping.Wrap
            };
            _updateStatusDetail = new TextBlock
            {
                Text = "Нажмите «Проверить обновления», чтобы узнать о выходе новой версии.",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            };

            var statusStack = new StackPanel();
            statusStack.Children.Add(_updateStatusTitle);
            statusStack.Children.Add(_updateStatusDetail);

            _updateProgressFill = new Border
            {
                Height = 5.0,
                Width = 0.0,
                CornerRadius = new CornerRadius(2.5),
                Background = StudioTokens.Brush(StudioTokens.EmeraldFill),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            _updateProgressTrack = new Border
            {
                Height = 5.0,
                CornerRadius = new CornerRadius(2.5),
                Background = StudioTokens.Brush(StudioTokens.AppCanvasBg),
                Margin = new Thickness(0, 10, 0, 0),
                Visibility = Visibility.Collapsed,
                Child = _updateProgressFill
            };
            statusStack.Children.Add(_updateProgressTrack);

            _updateStatusCard = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = StudioTokens.Brush(StudioTokens.AppSurfaceSubtle),
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderHairline),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 14),
                Child = statusStack
            };
            verBody.Children.Add(_updateStatusCard);

            var updateBtns = new StackPanel { Orientation = Orientation.Horizontal };
            _checkUpdateBtn = new SettingsPillButton("Проверить обновления", true, false);
            _checkUpdateBtn.Margin = new Thickness(0, 0, 8, 0);
            _checkUpdateBtn.Clicked += OnCheckUpdatesClicked;
            updateBtns.Children.Add(_checkUpdateBtn);

            _installUpdateBtn = new SettingsPillButton("Установить", false, false);
            _installUpdateBtn.SetDisabled(true);
            _installUpdateBtn.Clicked += OnInstallUpdateClicked;
            updateBtns.Children.Add(_installUpdateBtn);
            verBody.Children.Add(updateBtns);
            stack.Children.Add(verCard);

            var cfgCard = CreateSectionCard("Параметры проверки и страница проекта", 0);
            var cfgBody = (StackPanel)cfgCard.Child;

            CheckBox enableAutoUpdateCheck = CreateDarkCheckBox(
                "Автоматически проверять обновления каждые 6 часов в фоне",
                _workingSettings.EnableAutoUpdateCheck);
            enableAutoUpdateCheck.Margin = new Thickness(0, 0, 0, 14);
            enableAutoUpdateCheck.Checked += delegate { _workingSettings.EnableAutoUpdateCheck = true; };
            enableAutoUpdateCheck.Unchecked += delegate { _workingSettings.EnableAutoUpdateCheck = false; };
            cfgBody.Children.Add(enableAutoUpdateCheck);

            _manifestUrlBox = CreateDarkTextBox(AutoUpdater.DefaultManifestUrl);
            _manifestUrlBox.Text = string.IsNullOrWhiteSpace(_workingSettings.UpdateManifestUrl)
                ? AutoUpdater.DefaultManifestUrl
                : _workingSettings.UpdateManifestUrl;
            cfgBody.Children.Add(WrapField("Адрес проверки обновлений (только защищённый HTTPS)", _manifestUrlBox));

            var repoRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 14, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            repoRow.Children.Add(new TextBlock
            {
                Text = "Страница релизов: ",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary),
                VerticalAlignment = VerticalAlignment.Center
            });

            string slugDisplay = string.IsNullOrWhiteSpace(_workingSettings.GitHubRepoSlug)
                ? "не указана"
                : ("https://github.com/" + _workingSettings.GitHubRepoSlug.Trim());
            var repoLinkText = new TextBlock
            {
                Text = slugDisplay,
                FontFamily = StudioTokens.MonoFont,
                FontSize = 12.5,
                Foreground = StudioTokens.Brush(StudioTokens.RoleTelegramInk),
                TextDecorations = TextDecorations.Underline,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center
            };
            repoLinkText.MouseLeftButtonUp += delegate { OpenGitHubRepoInBrowser(); };
            repoRow.Children.Add(repoLinkText);
            cfgBody.Children.Add(repoRow);

            stack.Children.Add(cfgCard);
            scroll.Content = stack;
            return scroll;
        }

        private UIElement BuildFooterBar()
        {
            var footer = new Border
            {
                Background = StudioTokens.Brush(StudioTokens.AppCanvasBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderHairline),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(24, 0, 20, 0)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _footerStatusText = new TextBlock
            {
                Text = "Ключи и пароли сохраняются в локальном сейфе Windows.",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkMuted),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(_footerStatusText, 0);
            grid.Children.Add(_footerStatusText);

            var btns = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, 0, 0)
            };

            var cancelBtn = new SettingsPillButton("Закрыть", false, false);
            cancelBtn.Margin = new Thickness(0, 0, 8, 0);
            cancelBtn.Clicked += delegate
            {
                if (!_isQaSnapshotMode) Close();
            };
            btns.Children.Add(cancelBtn);

            _footerSaveBtn = new SettingsPillButton("Сохранить и применить", false, false);
            _footerSaveBtn.Clicked += OnSaveAndApplyClicked;
            btns.Children.Add(_footerSaveBtn);

            Grid.SetColumn(btns, 1);
            grid.Children.Add(btns);

            footer.Child = grid;
            return footer;
        }

        internal int ActiveTabIndex
        {
            get { return _activeTabIndex; }
        }

        private void LoadEntriesFromVault()
        {
            _entries.Clear();
            try
            {
                List<ProviderKeyEntry> loaded = ProviderVault.LoadEntries();
                if (loaded != null)
                {
                    loaded.Sort(delegate(ProviderKeyEntry a, ProviderKeyEntry b) { return a.Priority.CompareTo(b.Priority); });
                    _entries.AddRange(loaded);
                }
            }
            catch (Exception ex)
            {
                TrayLogger.Log("SETTINGS_VAULT_LOAD_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
            }
        }

        private void RefreshKeyPoolUi()
        {
            if (_navButtons[TabIdxAi] != null)
            {
                _navButtons[TabIdxAi].SetBadge(_entries.Count.ToString(CultureInfo.InvariantCulture));
            }
            if (_keyListView == null)
            {
                RefreshActiveBrainBadge();
                return;
            }

            int prevIndex = _keyListView.SelectedIndex;
            _keyListView.Items.Clear();

            if (_entries.Count == 0)
            {
                _keyListView.Items.Add(new ListViewItem
                {
                    Focusable = false,
                    IsHitTestVisible = false,
                    Content = new TextBlock
                    {
                        Text = "Ключей пока нет. Добавьте API-ключ ниже или подключите подписку в разделе «Подписки CLI».",
                        FontFamily = StudioTokens.UiFont,
                        FontSize = 12.5,
                        Foreground = StudioTokens.Brush(StudioTokens.AppInkMuted),
                        TextWrapping = TextWrapping.Wrap,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(10, 18, 10, 18)
                    }
                });
            }
            else
            {
                for (int i = 0; i < _entries.Count; i++)
                {
                    _keyListView.Items.Add(BuildKeyPoolRowItem(_entries[i], i + 1));
                }

                _keyListView.SelectedIndex = (prevIndex >= 0 && prevIndex < _entries.Count) ? prevIndex : 0;
            }

            RefreshActiveBrainBadge();
        }

        private ListViewItem BuildKeyPoolRowItem(ProviderKeyEntry entry, int orderIndex)
        {
            var grid = new Grid { MinHeight = 36.0, Margin = new Thickness(2, 2, 2, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34.0) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92.0) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(142.0) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68.0) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(98.0) });

            var prioText = new TextBlock
            {
                Text = "#" + orderIndex.ToString(CultureInfo.InvariantCulture),
                FontFamily = StudioTokens.MonoFont,
                FontSize = 12.0,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkMuted),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(prioText, 0);
            grid.Children.Add(prioText);

            Color provColor = ResolveProviderAccent(entry.Provider);
            var provPill = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = StudioTokens.Brush(StudioTokens.ColorFromHex(0x28, provColor.R, provColor.G, provColor.B)),
                BorderBrush = StudioTokens.Brush(StudioTokens.ColorFromHex(0x66, provColor.R, provColor.G, provColor.B)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(7, 2, 7, 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = FormatProviderShortName(entry.Provider),
                    FontFamily = StudioTokens.UiFont,
                    FontSize = 12.0,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = StudioTokens.Brush(provColor)
                }
            };
            Grid.SetColumn(provPill, 1);
            grid.Children.Add(provPill);

            string displayLabel = string.IsNullOrWhiteSpace(entry.Label)
                ? FormatProviderShortName(entry.Provider)
                : entry.Label.Trim();
            if (!string.IsNullOrWhiteSpace(entry.ModelOverride))
            {
                displayLabel = displayLabel + " · " + entry.ModelOverride.Trim();
            }
            var labelText = new TextBlock
            {
                Text = displayLabel,
                FontFamily = StudioTokens.UiFont,
                FontSize = 13.0,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(entry.Enabled ? StudioTokens.AppInkPrimary : StudioTokens.AppInkMuted),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 10, 0)
            };
            Grid.SetColumn(labelText, 2);
            grid.Children.Add(labelText);

            string masked = _isQaSnapshotMode
                ? MaskKeyFallback(entry.ApiKey)
                : ProviderVault.MaskKeyForUi(entry.ApiKey);
            var maskText = new TextBlock
            {
                Text = string.IsNullOrEmpty(masked) ? "(локально)" : masked,
                FontFamily = StudioTokens.MonoFont,
                FontSize = 12.0,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(maskText, 3);
            grid.Children.Add(maskText);

            string tier = (entry.DetectedTier ?? "unknown").Trim().ToLowerInvariant();
            string tierLabel = tier == "paid" ? "Платн." : (tier == "free" ? "Беспл." : "Авто");
            Color tierColor = tier == "paid" ? StudioTokens.RolePrimaryInk : (tier == "free" ? StudioTokens.RoleTelegramInk : StudioTokens.AppInkMuted);
            var tierBadge = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = StudioTokens.Brush(StudioTokens.AppSurfaceSubtle),
                BorderBrush = StudioTokens.Brush(StudioTokens.ColorFromHex(0x55, tierColor.R, tierColor.G, tierColor.B)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(7, 2, 7, 2),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = tierLabel,
                    FontFamily = StudioTokens.UiFont,
                    FontSize = 12.0,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = StudioTokens.Brush(tierColor)
                }
            };
            Grid.SetColumn(tierBadge, 4);
            grid.Children.Add(tierBadge);

            long cooldownSec = GetEntryCooldownSec(entry);
            string statusText;
            Color statusColor;
            if (!entry.Enabled)
            {
                statusText = "Выкл";
                statusColor = StudioTokens.AppInkMuted;
            }
            else if (cooldownSec > 0L)
            {
                statusText = "Пауза " + cooldownSec.ToString(CultureInfo.InvariantCulture) + "с";
                statusColor = StudioTokens.AmberBright;
            }
            else
            {
                statusText = "Готов";
                statusColor = StudioTokens.RolePrimaryInk;
            }

            var statusStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            statusStack.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 7.0,
                Height = 7.0,
                Fill = StudioTokens.Brush(statusColor),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            statusStack.Children.Add(new TextBlock
            {
                Text = statusText,
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(statusColor),
                VerticalAlignment = VerticalAlignment.Center
            });
            Grid.SetColumn(statusStack, 5);
            grid.Children.Add(statusStack);

            return new ListViewItem
            {
                Tag = entry,
                Content = grid
            };
        }

        private long GetEntryCooldownSec(ProviderKeyEntry entry)
        {
            if (_isQaSnapshotMode)
            {
                return string.Equals(entry.Id, "qa_k3", StringComparison.Ordinal) ? 42L : 0L;
            }
            if (entry == null || string.IsNullOrEmpty(entry.Id)) return 0L;

            long best = 0L;
            try
            {
                long anyCd = ProviderVault.GetCooldownRemainingSec(entry.Id, string.Empty);
                if (anyCd > best) best = anyCd;

                string smartModel = ProviderRouter.SelectSmartModelForProvider(
                    entry.Provider,
                    entry.DetectedTier,
                    AiWorkload.VoiceFastAction,
                    entry.ModelOverride);
                if (!string.IsNullOrEmpty(smartModel))
                {
                    long fastCd = ProviderVault.GetCooldownRemainingSec(entry.Id, smartModel);
                    if (fastCd > best) best = fastCd;
                }

                string deepModel = ProviderRouter.SelectSmartModelForProvider(
                    entry.Provider,
                    entry.DetectedTier,
                    AiWorkload.DeepVisionGround,
                    entry.ModelOverride);
                if (!string.IsNullOrEmpty(deepModel))
                {
                    long deepCd = ProviderVault.GetCooldownRemainingSec(entry.Id, deepModel);
                    if (deepCd > best) best = deepCd;
                }
            }
            catch { }
            return best;
        }

        private ProviderKeyEntry GetSelectedEntry()
        {
            if (_keyListView == null) return null;
            var item = _keyListView.SelectedItem as ListViewItem;
            return item != null ? item.Tag as ProviderKeyEntry : null;
        }

        private void OnAddKeyClicked()
        {
            var provOpt = _addProviderCombo != null ? _addProviderCombo.SelectedItem as OptionItem : null;
            string provider = provOpt != null ? provOpt.Value : ProviderVault.ProviderGemini;
            string label = (_addLabelBox != null ? _addLabelBox.Text : string.Empty).Trim();
            string rawKey = (_addKeyPasswordBox != null ? _addKeyPasswordBox.Password : string.Empty).Trim();
            string baseUrl = (_addBaseUrlBox != null ? _addBaseUrlBox.Text : string.Empty).Trim();
            string modelOverride = (_addModelOverrideBox != null ? _addModelOverrideBox.Text : string.Empty).Trim();
            bool allowLoopback = _addAllowLoopbackCheck != null && _addAllowLoopbackCheck.IsChecked == true;

            bool isCustomLocal = string.Equals(provider, ProviderVault.ProviderCustom, StringComparison.OrdinalIgnoreCase) &&
                                 allowLoopback && !string.IsNullOrWhiteSpace(baseUrl);

            if (string.IsNullOrEmpty(rawKey) && !isCustomLocal)
            {
                ShowProbeBanner(false, "Вставьте секретный ключ API (или включите разрешение локального сервера для Ollama).");
                return;
            }

            if (!string.IsNullOrEmpty(baseUrl))
            {
                Uri parsedBase;
                if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out parsedBase) ||
                    !SecurityPolicy.IsAllowedAiEndpointUri(parsedBase, allowLoopback))
                {
                    ShowProbeBanner(false, "Неподходящий адрес сервера. Нужен защищённый HTTPS (или локальный адрес при включённой галочке).");
                    return;
                }
            }

            if (string.IsNullOrEmpty(label))
            {
                label = FormatProviderShortName(provider) + " #" + (_entries.Count + 1).ToString(CultureInfo.InvariantCulture);
            }

            var newEntry = new ProviderKeyEntry
            {
                Id = "k_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Provider = provider,
                Label = label,
                ApiKey = rawKey,
                BaseUrl = baseUrl,
                ModelOverride = modelOverride,
                Enabled = true,
                Priority = _entries.Count * 10,
                DetectedTier = "unknown",
                AllowLocalLoopback = allowLoopback
            };

            try
            {
                _entriesMutatedByUser = true;
                ProviderVault.AddOrUpdateEntry(newEntry);
                ProviderVault.RegisterAllSecretsForScrubbing();
                LoadEntriesFromVault();
            }
            catch (Exception ex)
            {
                TrayLogger.Log("SETTINGS_ADD_KEY_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                ShowProbeBanner(false, "Не удалось сохранить ключ в сейфе Windows.");
                return;
            }

            if (_addKeyPasswordBox != null) _addKeyPasswordBox.Clear();
            if (_addLabelBox != null) _addLabelBox.Text = string.Empty;
            if (_addBaseUrlBox != null) _addBaseUrlBox.Text = string.Empty;
            if (_addModelOverrideBox != null) _addModelOverrideBox.Text = string.Empty;
            if (_addAllowLoopbackCheck != null) _addAllowLoopbackCheck.IsChecked = false;

            RefreshKeyPoolUi();
            if (_entries.Count > 0 && _keyListView != null) _keyListView.SelectedIndex = _entries.Count - 1;
            ShowProbeBanner(true, "Ключ «" + label + "» сохранён в сейфе Windows.");
        }

        private void OnDeleteSelectedKeyClicked()
        {
            ProviderKeyEntry selected = GetSelectedEntry();
            if (selected == null) return;

            try
            {
                _entriesMutatedByUser = true;
                ProviderVault.RemoveEntry(selected.Id);
                LoadEntriesFromVault();
                RefreshKeyPoolUi();
                ShowProbeBanner(true, "Ключ удалён из списка.");
            }
            catch
            {
                ShowProbeBanner(false, "Не удалось удалить выбранный ключ.");
            }
        }

        private void OnToggleSelectedKeyClicked()
        {
            ProviderKeyEntry selected = GetSelectedEntry();
            if (selected == null) return;

            _entriesMutatedByUser = true;
            selected.Enabled = !selected.Enabled;
            PersistEntriesOrder();
            RefreshKeyPoolUi();
        }

        private void MoveSelectedKeyPriority(int delta)
        {
            if (_keyListView == null) return;
            int idx = _keyListView.SelectedIndex;
            if (idx < 0 || idx >= _entries.Count) return;

            int targetIdx = idx + delta;
            if (targetIdx < 0 || targetIdx >= _entries.Count) return;

            _entriesMutatedByUser = true;
            ProviderKeyEntry moved = _entries[idx];
            _entries.RemoveAt(idx);
            _entries.Insert(targetIdx, moved);
            PersistEntriesOrder();
            RefreshKeyPoolUi();
            _keyListView.SelectedIndex = targetIdx;
        }

        private void PersistEntriesOrder()
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                _entries[i].Priority = i * 10;
            }
            try
            {
                ProviderVault.SaveEntries(_entries);
            }
            catch (Exception ex)
            {
                TrayLogger.Log("SETTINGS_SAVE_VAULT_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
            }
        }

        private void OnTestSelectedKeyClicked()
        {
            ProviderKeyEntry selected = GetSelectedEntry();
            if (selected == null)
            {
                ShowProbeBanner(false, "Выберите ключ в списке для проверки.");
                return;
            }

            if (_testKeyBtn != null)
            {
                _testKeyBtn.SetDisabled(true);
                _testKeyBtn.SetLabel("Проверка…");
            }
            ShowProbeBanner(true, "Проверяю ключ «" + (selected.Label ?? selected.Provider) + "»…");

            CancellationToken token = _liveOpCts != null ? _liveOpCts.Token : CancellationToken.None;
            ProviderKeyEntry entrySnapshot = CloneEntry(selected);

            ThreadPool.QueueUserWorkItem(delegate
            {
                ProviderTestResult result = null;
                try
                {
                    result = ProviderRouter.TestKeyLive(entrySnapshot, token);
                }
                catch (Exception ex)
                {
                    result = new ProviderTestResult
                    {
                        Ok = false,
                        Provider = entrySnapshot.Provider,
                        MessageRu = "Ошибка проверки: " + SecurityPolicy.ScrubSecretsForLog(ex.Message)
                    };
                }

                if (_isClosed) return;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_isClosed) return;
                    if (_testKeyBtn != null)
                    {
                        _testKeyBtn.SetDisabled(false);
                        _testKeyBtn.SetLabel("Проверить");
                    }

                    if (result != null && result.Ok)
                    {
                        if (!string.IsNullOrWhiteSpace(result.Tier))
                        {
                            try { ProviderVault.UpdateDetectedTier(entrySnapshot.Id, result.Tier); } catch { }
                            LoadEntriesFromVault();
                            RefreshKeyPoolUi();
                        }

                        string summary = !string.IsNullOrWhiteSpace(result.MessageRu)
                            ? result.MessageRu
                            : string.Format(
                                CultureInfo.InvariantCulture,
                                "Ключ активен · {0} · {1} мс",
                                result.Model ?? entrySnapshot.Provider,
                                result.LatencyMs);
                        ShowProbeBanner(true, summary);
                    }
                    else
                    {
                        string errMsg = (result != null && !string.IsNullOrWhiteSpace(result.MessageRu))
                            ? result.MessageRu
                            : "Ключ не прошёл проверку. Проверьте его и подключение к сети.";
                        ShowProbeBanner(false, errMsg);
                    }
                }));
            });
        }

        private void ShowProbeBanner(bool ok, string text)
        {
            if (_probeBanner == null || _probeBannerText == null) return;
            _probeBanner.Visibility = Visibility.Visible;
            _probeBannerText.Text = text ?? string.Empty;

            if (ok)
            {
                _probeBanner.Background = StudioTokens.Brush(StudioTokens.RolePrimarySurface);
                _probeBanner.BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder);
                _probeBannerText.Foreground = StudioTokens.Brush(StudioTokens.RolePrimaryInk);
            }
            else
            {
                _probeBanner.Background = StudioTokens.Brush(StudioTokens.RoleBackupSurface);
                _probeBanner.BorderBrush = StudioTokens.Brush(StudioTokens.CoralBorder);
                _probeBannerText.Foreground = StudioTokens.Brush(StudioTokens.RoleBackupInk);
            }
        }

        // ---- Tab 2: CLI Subscriptions Logic ----

        private void ProbeClaudeAsync(bool useCacheIfFresh)
        {
            if (!useCacheIfFresh)
            {
                try { CliBridgeProvider.ResetBridgeCircuitBreaker(CliBridgeProvider.BridgeClaude); } catch { }
                RefreshActiveBrainBadge();
                SetFooterStatus("Проверяю Claude Code CLI…");
            }
            if (_probeClaudeBtn != null) _probeClaudeBtn.SetDisabled(true);
            SetCliCardStatus(_claudeBadge, _claudeBadgeText, _claudeMetaText, false, false, false, "Проверка…", "Проверяю Claude Code CLI…");

            ThreadPool.QueueUserWorkItem(delegate
            {
                CliBridgeStatus status = null;
                try
                {
                    status = useCacheIfFresh
                        ? CliBridgeProvider.GetCachedOrProbeStatus(CliBridgeProvider.BridgeClaude, true)
                        : CliBridgeProvider.ProbeClaudeCodeCli();
                }
                catch { }

                if (_isClosed) return;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_isClosed) return;
                    if (_probeClaudeBtn != null) _probeClaudeBtn.SetDisabled(false);
                    ApplyCliStatusToCard(
                        CliBridgeProvider.BridgeClaude,
                        _claudeBadge,
                        _claudeBadgeText,
                        _claudeMetaText,
                        _resetClaudeCbBtn,
                        status,
                        "Claude Code CLI");
                    _claudeLoggedIn = status != null && status.Installed && status.LoggedIn &&
                                      !IsCliBridgeOnCooldown(CliBridgeProvider.BridgeClaude);
                    UpdateRailCliFromStatus(CliBridgeProvider.BridgeClaude, _railClaudeDot, _railClaudeState, status);
                    RefreshCliNavBadge();
                    RefreshActiveBrainBadge();
                    if (!useCacheIfFresh)
                    {
                        SetFooterStatus(_claudeLoggedIn
                            ? "Claude Code CLI проверен и готов к работе."
                            : "Проверка Claude Code CLI завершена.");
                    }
                }));
            });
        }

        private void ProbeCodexAsync(bool useCacheIfFresh)
        {
            if (!useCacheIfFresh)
            {
                try { CliBridgeProvider.ResetBridgeCircuitBreaker(CliBridgeProvider.BridgeCodex); } catch { }
                RefreshActiveBrainBadge();
                SetFooterStatus("Проверяю OpenAI Codex CLI…");
            }
            if (_probeCodexBtn != null) _probeCodexBtn.SetDisabled(true);
            SetCliCardStatus(_codexBadge, _codexBadgeText, _codexMetaText, false, false, false, "Проверка…", "Проверяю OpenAI Codex CLI…");

            ThreadPool.QueueUserWorkItem(delegate
            {
                CliBridgeStatus status = null;
                try
                {
                    status = useCacheIfFresh
                        ? CliBridgeProvider.GetCachedOrProbeStatus(CliBridgeProvider.BridgeCodex, true)
                        : CliBridgeProvider.ProbeCodexCli();
                }
                catch { }

                if (_isClosed) return;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_isClosed) return;
                    if (_probeCodexBtn != null) _probeCodexBtn.SetDisabled(false);
                    ApplyCliStatusToCard(
                        CliBridgeProvider.BridgeCodex,
                        _codexBadge,
                        _codexBadgeText,
                        _codexMetaText,
                        _resetCodexCbBtn,
                        status,
                        "OpenAI Codex CLI");
                    _codexLoggedIn = status != null && status.Installed && status.LoggedIn &&
                                     !IsCliBridgeOnCooldown(CliBridgeProvider.BridgeCodex);
                    UpdateRailCliFromStatus(CliBridgeProvider.BridgeCodex, _railCodexDot, _railCodexState, status);
                    RefreshCliNavBadge();
                    RefreshActiveBrainBadge();
                    if (!useCacheIfFresh)
                    {
                        SetFooterStatus(_codexLoggedIn
                            ? "OpenAI Codex CLI проверен и готов к работе."
                            : "Проверка OpenAI Codex CLI завершена.");
                    }
                }));
            });
        }

        private static bool TryGetCliCooldown(
            string bridgeName,
            out string reasonCode,
            out string noticeRu,
            out int remainingSec)
        {
            reasonCode = string.Empty;
            noticeRu = string.Empty;
            remainingSec = 0;
            try
            {
                return CliBridgeProvider.IsBridgeOnCircuitCooldown(bridgeName, out reasonCode, out noticeRu, out remainingSec);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsCliBridgeOnCooldown(string bridgeName)
        {
            string reasonCode;
            string noticeRu;
            int remainingSec;
            return TryGetCliCooldown(bridgeName, out reasonCode, out noticeRu, out remainingSec);
        }

        private static string FormatCircuitCooldownBadge(int remainingSec)
        {
            if (remainingSec >= 3600)
            {
                int hrs = (remainingSec + 1800) / 3600;
                return "Пауза · " + hrs.ToString(CultureInfo.InvariantCulture) + "ч";
            }
            if (remainingSec >= 60)
            {
                int mins = (remainingSec + 30) / 60;
                return "Пауза · " + mins.ToString(CultureInfo.InvariantCulture) + "м";
            }
            if (remainingSec > 0)
            {
                return "Пауза · " + remainingSec.ToString(CultureInfo.InvariantCulture) + "с";
            }
            return "Пауза";
        }

        private static void UpdateRailCliFromStatus(
            string bridgeName,
            System.Windows.Shapes.Ellipse dot,
            TextBlock stateText,
            CliBridgeStatus status)
        {
            if (IsCliBridgeOnCooldown(bridgeName))
            {
                UpdateRailCliVisual(dot, stateText, "Пауза", StudioTokens.RoleBackupInk);
            }
            else if (status != null && status.Installed && status.LoggedIn)
            {
                UpdateRailCliVisual(dot, stateText, "Активен", StudioTokens.RolePrimaryInk);
            }
            else if (status != null && status.Installed)
            {
                UpdateRailCliVisual(dot, stateText, "Вход", StudioTokens.AmberBright);
            }
            else
            {
                UpdateRailCliVisual(dot, stateText, "Не найден", StudioTokens.AppInkMuted);
            }
        }

        private void RefreshCliNavBadge()
        {
            if (_navButtons[TabIdxCli] == null) return;
            int activeCount = (_claudeLoggedIn ? 1 : 0) + (_codexLoggedIn ? 1 : 0);
            _navButtons[TabIdxCli].SetBadge(activeCount > 0 ? activeCount.ToString(CultureInfo.InvariantCulture) : string.Empty);
        }

        private static void ApplyCliStatusToCard(
            string bridgeName,
            Border badge,
            TextBlock badgeText,
            TextBlock metaText,
            SettingsPillButton resetBtn,
            CliBridgeStatus status,
            string displayName)
        {
            string cbReason;
            string cbNotice;
            int cbRemSec;
            bool onCooldown = TryGetCliCooldown(bridgeName, out cbReason, out cbNotice, out cbRemSec);

            if (resetBtn != null) resetBtn.Visibility = onCooldown ? Visibility.Visible : Visibility.Collapsed;

            if (status == null || !status.Installed)
            {
                string notInstalledMsg = displayName + " не найден на этом ПК. Установите официальное приложение и нажмите «Проверить».";
                if (onCooldown && !string.IsNullOrWhiteSpace(cbNotice))
                {
                    notInstalledMsg = cbNotice + "\n" + notInstalledMsg;
                }
                SetCliCardStatus(
                    badge, badgeText, metaText,
                    false, false, onCooldown,
                    onCooldown ? FormatCircuitCooldownBadge(cbRemSec) : "Не установлен",
                    notInstalledMsg);
                return;
            }

            string verPart = string.IsNullOrWhiteSpace(status.Version) ? string.Empty : (" (v" + status.Version + ")");
            string pathPart = string.IsNullOrWhiteSpace(status.ExecutablePath) ? string.Empty : ("\nПуть: " + status.ExecutablePath);
            string summary = !string.IsNullOrWhiteSpace(status.SummaryRu)
                ? status.SummaryRu + pathPart
                : (displayName + verPart + pathPart);

            if (onCooldown)
            {
                string noticeLine = !string.IsNullOrWhiteSpace(cbNotice)
                    ? cbNotice
                    : "Включена защитная пауза после временного сбоя.";
                string fullMsg = noticeLine + "\nНажмите «Сбросить паузу» или «Проверить» для повторного подключения." + pathPart;
                SetCliCardStatus(badge, badgeText, metaText, true, false, true, FormatCircuitCooldownBadge(cbRemSec), fullMsg);
                return;
            }

            if (status.LoggedIn)
            {
                SetCliCardStatus(badge, badgeText, metaText, true, true, false, "Подписка активна", summary);
            }
            else
            {
                SetCliCardStatus(badge, badgeText, metaText, true, false, false, "Требуется вход", summary);
            }
        }

        private static void SetCliCardStatus(
            Border badge,
            TextBlock badgeText,
            TextBlock metaText,
            bool installed,
            bool loggedIn,
            bool isCircuitBroken,
            string label,
            string details)
        {
            if (badgeText != null) badgeText.Text = label ?? string.Empty;
            if (metaText != null) metaText.Text = details ?? string.Empty;
            if (badge == null || badgeText == null) return;

            if (isCircuitBroken)
            {
                badge.Background = StudioTokens.Brush(StudioTokens.RoleBackupSurface);
                badge.BorderBrush = StudioTokens.Brush(StudioTokens.CoralBorder);
                badgeText.Foreground = StudioTokens.Brush(StudioTokens.RoleBackupInk);
            }
            else if (installed && loggedIn)
            {
                badge.Background = StudioTokens.Brush(StudioTokens.RolePrimarySurface);
                badge.BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder);
                badgeText.Foreground = StudioTokens.Brush(StudioTokens.RolePrimaryInk);
            }
            else if (installed)
            {
                badge.Background = StudioTokens.Brush(StudioTokens.AmberSurface);
                badge.BorderBrush = StudioTokens.Brush(StudioTokens.AmberBorder);
                badgeText.Foreground = StudioTokens.Brush(StudioTokens.AmberBright);
            }
            else
            {
                badge.Background = StudioTokens.Brush(StudioTokens.AppSurfaceSubtle);
                badge.BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderHairline);
                badgeText.Foreground = StudioTokens.Brush(StudioTokens.AppInkMuted);
            }
        }

        private void OnResetCliCircuitBreakerClicked(string bridgeName)
        {
            try { CliBridgeProvider.ResetBridgeCircuitBreaker(bridgeName); } catch { }
            RefreshActiveBrainBadge();
            if (string.Equals(bridgeName, CliBridgeProvider.BridgeClaude, StringComparison.OrdinalIgnoreCase))
            {
                ProbeClaudeAsync(false);
            }
            else if (string.Equals(bridgeName, CliBridgeProvider.BridgeCodex, StringComparison.OrdinalIgnoreCase))
            {
                ProbeCodexAsync(false);
            }
        }

        private void OnResetAllFailoverBreakersClicked()
        {
            bool claudeTripped = IsCliBridgeOnCooldown(CliBridgeProvider.BridgeClaude);
            bool codexTripped = IsCliBridgeOnCooldown(CliBridgeProvider.BridgeCodex);

            try
            {
                if (claudeTripped || !codexTripped) CliBridgeProvider.ResetBridgeCircuitBreaker(CliBridgeProvider.BridgeClaude);
                if (codexTripped || !claudeTripped) CliBridgeProvider.ResetBridgeCircuitBreaker(CliBridgeProvider.BridgeCodex);
            }
            catch { }

            RefreshActiveBrainBadge();
            if (claudeTripped) ProbeClaudeAsync(false);
            if (codexTripped) ProbeCodexAsync(false);
            if (!claudeTripped && !codexTripped) SetFooterStatus("Защитные паузы подписок сняты.");
        }

        private void LaunchCliLoginTerminal(string cliName, string loginArgs)
        {
            try
            {
                string exe = string.Equals(cliName, "claude", StringComparison.OrdinalIgnoreCase)
                    ? CliBridgeProvider.ResolveClaudeExecutable()
                    : CliBridgeProvider.ResolveCodexExecutable();

                string command = !string.IsNullOrWhiteSpace(exe) && File.Exists(exe)
                    ? ("\"" + exe + "\" " + loginArgs)
                    : (cliName + " " + loginArgs);

                Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/k " + command,
                    UseShellExecute = true
                });
                SetFooterStatus("Открыто окно входа для " + cliName + ". После завершения нажмите «Проверить».");
            }
            catch (Exception ex)
            {
                TrayLogger.Log("SETTINGS_CLI_LOGIN_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                SetFooterStatus("Не удалось открыть терминал для входа в " + cliName + ".");
            }
        }

        // ---- Tab 5: Updates Logic ----

        private void OnCheckUpdatesClicked()
        {
            if (_checkUpdateBtn != null)
            {
                _checkUpdateBtn.SetDisabled(true);
                _checkUpdateBtn.SetLabel("Проверка…");
            }
            if (_installUpdateBtn != null)
            {
                _installUpdateBtn.SetDisabled(true);
                _installUpdateBtn.SetTone(false, false);
            }
            if (_updateProgressTrack != null) _updateProgressTrack.Visibility = Visibility.Collapsed;

            string candidateUrl = _manifestUrlBox != null ? _manifestUrlBox.Text.Trim() : string.Empty;
            if (!string.IsNullOrEmpty(candidateUrl))
            {
                Uri parsed;
                if (Uri.TryCreate(candidateUrl, UriKind.Absolute, out parsed) &&
                    SecurityPolicy.IsAllowedUpdateUri(parsed))
                {
                    _workingSettings.UpdateManifestUrl = parsed.AbsoluteUri;
                }
                else
                {
                    if (_checkUpdateBtn != null)
                    {
                        _checkUpdateBtn.SetDisabled(false);
                        _checkUpdateBtn.SetLabel("Проверить обновления");
                    }
                    UpdateStatusDisplay(false, "Неподходящий адрес обновлений.", "Разрешены только доверенные защищённые адреса релизов.");
                    return;
                }
            }

            UpdateStatusDisplay(true, "Проверяю наличие обновлений…", "Соединение с сервером релизов без телеметрии.");

            UserSettings snapshot = CloneSettings(_workingSettings);
            CancellationToken token = _liveOpCts != null ? _liveOpCts.Token : CancellationToken.None;

            ThreadPool.QueueUserWorkItem(delegate
            {
                string statusRu;
                UpdateManifestInfo manifest = null;
                try
                {
                    manifest = AutoUpdater.CheckForUpdateSync(snapshot, token, out statusRu);
                }
                catch
                {
                    statusRu = "Не удалось проверить обновления. Попробуйте позже.";
                }

                if (_isClosed) return;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_isClosed) return;
                    if (_checkUpdateBtn != null)
                    {
                        _checkUpdateBtn.SetDisabled(false);
                        _checkUpdateBtn.SetLabel("Проверить обновления");
                    }

                    _pendingUpdate = manifest;
                    if (manifest != null)
                    {
                        string notes = string.IsNullOrWhiteSpace(manifest.ReleaseNotesRu)
                            ? "Нажмите «Установить» для безопасной загрузки и обновления."
                            : manifest.ReleaseNotesRu;
                        UpdateStatusDisplay(true, statusRu, notes);
                        if (_checkUpdateBtn != null) _checkUpdateBtn.SetTone(false, false);
                        if (_installUpdateBtn != null)
                        {
                            _installUpdateBtn.SetDisabled(false);
                            _installUpdateBtn.SetTone(true, false);
                        }
                    }
                    else
                    {
                        UpdateStatusDisplay(true, statusRu, "Установлена актуальная версия: v" + AutoUpdater.CurrentVersion + ".");
                        if (_checkUpdateBtn != null) _checkUpdateBtn.SetTone(true, false);
                        if (_installUpdateBtn != null)
                        {
                            _installUpdateBtn.SetDisabled(true);
                            _installUpdateBtn.SetTone(false, false);
                        }
                    }
                }));
            });
        }

        private void OnInstallUpdateClicked()
        {
            UpdateManifestInfo target = _pendingUpdate;
            if (target == null) return;

            if (_checkUpdateBtn != null) _checkUpdateBtn.SetDisabled(true);
            if (_installUpdateBtn != null)
            {
                _installUpdateBtn.SetDisabled(true);
                _installUpdateBtn.SetLabel("Загрузка…");
            }
            if (_updateProgressTrack != null) _updateProgressTrack.Visibility = Visibility.Visible;
            SetUpdateProgressPercent(5);
            UpdateStatusDisplay(true, "Загрузка Skydive v" + target.Version + "…", "Проверка подлинности и целостности файла.");

            CancellationToken token = _liveOpCts != null ? _liveOpCts.Token : CancellationToken.None;

            ThreadPool.QueueUserWorkItem(delegate
            {
                string stagedExe;
                string stagedCfg;
                string stageErr;
                bool ok = AutoUpdater.DownloadAndStageUpdate(
                    target,
                    delegate(int pct)
                    {
                        if (_isClosed) return;
                        Dispatcher.BeginInvoke(new Action(delegate { SetUpdateProgressPercent(pct); }));
                    },
                    token,
                    out stagedExe,
                    out stagedCfg,
                    out stageErr);

                if (!ok)
                {
                    if (_isClosed) return;
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (_isClosed) return;
                        if (_checkUpdateBtn != null) _checkUpdateBtn.SetDisabled(false);
                        if (_installUpdateBtn != null)
                        {
                            _installUpdateBtn.SetDisabled(false);
                            _installUpdateBtn.SetLabel("Установить");
                        }
                        UpdateStatusDisplay(false, "Установка прервана", stageErr);
                    }));
                    return;
                }

                string swapErr;
                bool launched = AutoUpdater.LaunchAtomicSwapAndRestart(stagedExe, stagedCfg, out swapErr);

                if (_isClosed) return;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_isClosed) return;
                    if (launched)
                    {
                        UpdateStatusDisplay(true, "Перезапуск для завершения обновления…", "Skydive обновится и запустится автоматически.");
                        Close();
                        try
                        {
                            if (Application.Current != null) Application.Current.Shutdown();
                        }
                        catch { }
                    }
                    else
                    {
                        if (_checkUpdateBtn != null) _checkUpdateBtn.SetDisabled(false);
                        if (_installUpdateBtn != null)
                        {
                            _installUpdateBtn.SetDisabled(false);
                            _installUpdateBtn.SetLabel("Установить");
                        }
                        UpdateStatusDisplay(false, "Не удалось запустить обновление", swapErr);
                    }
                }));
            });
        }

        private void SetUpdateProgressPercent(int pct)
        {
            if (_updateProgressTrack == null || _updateProgressFill == null) return;
            double trackW = _updateProgressTrack.ActualWidth > 10.0 ? _updateProgressTrack.ActualWidth : 660.0;
            int clamped = ClampInt(pct, 0, 100);
            _updateProgressFill.Width = (trackW * clamped) / 100.0;
        }

        private void UpdateStatusDisplay(bool ok, string title, string detail)
        {
            if (_updateStatusTitle != null) _updateStatusTitle.Text = title ?? string.Empty;
            if (_updateStatusDetail != null) _updateStatusDetail.Text = detail ?? string.Empty;
            if (_updateStatusCard != null)
            {
                _updateStatusCard.BorderBrush = StudioTokens.Brush(ok ? StudioTokens.EmeraldBorder : StudioTokens.CoralBorder);
            }
        }

        private void OpenGitHubRepoInBrowser()
        {
            string slug = (_workingSettings.GitHubRepoSlug ?? string.Empty).Trim();
            if (!SafeGitHubSlugRegex.IsMatch(slug)) return;
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "https://github.com/" + slug,
                    UseShellExecute = true
                });
            }
            catch { }
        }

        // ---- Tab 4: Мой ПК и аккаунты Logic ----

        private bool CheckLocalAsrAvailableSafe()
        {
            if (_isQaSnapshotMode) return true;
            Func<bool> fn = IsLocalOfflineAsrReady;
            if (fn != null)
            {
                try { return fn(); } catch { }
            }
            return LocalOfflineTranscriber != null;
        }

        private void UpdateKbAsrModePillVisual(bool isLocal)
        {
            if (_kbAsrModePill == null || _kbAsrModeText == null) return;
            if (isLocal)
            {
                _kbAsrModeText.Text = "Локально на ПК";
                _kbAsrModeText.Foreground = StudioTokens.Brush(StudioTokens.RolePrimaryInk);
                _kbAsrModePill.Background = StudioTokens.Brush(StudioTokens.RolePrimarySurface);
                _kbAsrModePill.BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder);
                if (_kbDictationSubtitleText != null)
                {
                    _kbDictationSubtitleText.Text =
                        "Надиктуйте простым языком про ваши программы и аккаунты с телефонами\u00A0— пароли сразу перехватываются и шифруются в локальный сейф Windows.";
                }
            }
            else
            {
                _kbAsrModeText.Text = "Облачное распознавание";
                _kbAsrModeText.Foreground = StudioTokens.Brush(StudioTokens.RoleTelegramInk);
                _kbAsrModePill.Background = StudioTokens.Brush(StudioTokens.RoleTelegramSurface);
                _kbAsrModePill.BorderBrush = StudioTokens.Brush(StudioTokens.SkyBorder);
                if (_kbDictationSubtitleText != null)
                {
                    _kbDictationSubtitleText.Text =
                        "Распознавание речи идёт через облако\u00A0— надиктуйте программы и логины, а пароли лучше впишите текстом или в блок ниже (они шифруются локально).";
                }
            }
        }

        private void OnKbSearchTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isQaSnapshotMode)
            {
                RenderKbListItems();
                return;
            }
            if (_kbSearchDebounceTimer == null)
            {
                _kbSearchDebounceTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(120.0)
                };
                _kbSearchDebounceTimer.Tick += delegate
                {
                    if (_kbSearchDebounceTimer != null) _kbSearchDebounceTimer.Stop();
                    if (!_isClosed) RenderKbListItems();
                };
            }
            _kbSearchDebounceTimer.Stop();
            _kbSearchDebounceTimer.Start();
        }

        private void LoadKbDocumentSafe()
        {
            if (_isQaSnapshotMode) return;
            try
            {
                PersonalKbDocument doc = PersonalKnowledgeBase.Load();
                _kbCachedDoc = doc ?? new PersonalKbDocument();
            }
            catch (Exception ex)
            {
                TrayLogger.Log("SETTINGS_KB_LOAD_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                _kbCachedDoc = new PersonalKbDocument();
            }
        }

        private void RefreshKbListFromDisk()
        {
            LoadKbDocumentSafe();
            RenderKbListItems();
            RefreshProceduralSkillsCountUi();
        }

        private void RefreshKbListFromDiskAsync()
        {
            if (_isQaSnapshotMode) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                PersonalKbDocument doc = new PersonalKbDocument();
                try
                {
                    PersonalKbDocument loaded = PersonalKnowledgeBase.Load();
                    if (loaded != null) doc = loaded;
                }
                catch { }

                int skillsCnt = 0;
                try { skillsCnt = ProceduralSkillMemory.GetCount(); } catch { skillsCnt = 0; }

                if (_isClosed) return;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_isClosed) return;
                    _kbCachedDoc = doc;
                    _cachedSkillsCount = skillsCnt;
                    RenderKbListItems();
                    ApplyCachedProceduralSkillsCountUi();
                }));
            });
        }

        private void OnWindowsAutoStartToggled(bool enable)
        {
            if (_isQaSnapshotMode || _suppressAutoStartToggle) return;
            _autoStartTouchedByUser = true;

            string err;
            bool ok = false;
            try
            {
                ok = ProcessDetacher.SetWindowsAutoStart(enable, null, out err);
            }
            catch (Exception ex)
            {
                err = SecurityPolicy.ScrubSecretsForLog(ex.Message);
            }

            if (ok)
            {
                _cachedAutoStartEnabled = enable;
                SetFooterStatus(enable
                    ? "Автозапуск с Windows включён."
                    : "Автозапуск с Windows отключён.");
            }
            else
            {
                if (_windowsAutoStartCheck != null)
                {
                    _suppressAutoStartToggle = true;
                    try { _windowsAutoStartCheck.IsChecked = !enable; }
                    finally { _suppressAutoStartToggle = false; }
                }
                SetFooterStatus("Не удалось изменить автозапуск: " +
                    (string.IsNullOrWhiteSpace(err) ? "ошибка доступа" : SecurityPolicy.ScrubSecretsForLog(err)));
            }
        }

        private void ApplyCachedProceduralSkillsCountUi()
        {
            if (_skillsCountBadgeText != null)
            {
                _skillsCountBadgeText.Text = FormatSkillsCountRu(_cachedSkillsCount);
            }
        }

        private void RefreshProceduralSkillsCountUi()
        {
            int count = _cachedSkillsCount;
            if (!_isQaSnapshotMode)
            {
                try { count = ProceduralSkillMemory.GetCount(); } catch { count = _cachedSkillsCount; }
                _cachedSkillsCount = count;
            }

            ApplyCachedProceduralSkillsCountUi();
        }

        private static string FormatSkillsCountRu(int count)
        {
            if (count <= 0) return "0 алгоритмов";
            int mod100 = count % 100;
            int mod10 = count % 10;
            if (mod100 >= 11 && mod100 <= 14) return count.ToString(CultureInfo.InvariantCulture) + " алгоритмов";
            if (mod10 == 1) return count.ToString(CultureInfo.InvariantCulture) + " алгоритм";
            if (mod10 >= 2 && mod10 <= 4) return count.ToString(CultureInfo.InvariantCulture) + " алгоритма";
            return count.ToString(CultureInfo.InvariantCulture) + " алгоритмов";
        }

        private void OnClearProceduralSkillsClicked()
        {
            if (_isQaSnapshotMode) return;
            DisarmKbWipeConfirm();

            string err;
            bool ok = false;
            try
            {
                ok = ProceduralSkillMemory.WipeAll(out err);
            }
            catch (Exception ex)
            {
                err = SecurityPolicy.ScrubSecretsForLog(ex.Message);
            }

            RefreshProceduralSkillsCountUi();

            if (ok)
            {
                ShowKbStatusBanner(true, "Выученные алгоритмы очищены.");
                SetFooterStatus("Память выученных алгоритмов очищена.");
            }
            else
            {
                ShowKbStatusBanner(false, "Не удалось очистить алгоритмы: " +
                    (string.IsNullOrWhiteSpace(err) ? "неизвестная ошибка" : SecurityPolicy.ScrubSecretsForLog(err)));
            }
        }

        private static int CountKbEntries(PersonalKbDocument doc)
        {
            if (doc == null) return 0;
            int total = 0;
            if (doc.Apps != null) total += doc.Apps.Count;
            if (doc.Plugins != null) total += doc.Plugins.Count;
            if (doc.Contacts != null) total += doc.Contacts.Count;
            if (doc.Accounts != null) total += doc.Accounts.Count;
            if (doc.Facts != null) total += doc.Facts.Count;
            return total;
        }

        private static string FormatKbCountRu(int count)
        {
            if (count <= 0) return "Пусто";
            int mod100 = count % 100;
            int mod10 = count % 10;
            if (mod100 >= 11 && mod100 <= 14) return count.ToString(CultureInfo.InvariantCulture) + " записей";
            if (mod10 == 1) return count.ToString(CultureInfo.InvariantCulture) + " запись";
            if (mod10 >= 2 && mod10 <= 4) return count.ToString(CultureInfo.InvariantCulture) + " записи";
            return count.ToString(CultureInfo.InvariantCulture) + " записей";
        }

        private void SelectKbCategoryFilter(string catKey)
        {
            _kbActiveCategoryFilter = string.IsNullOrWhiteSpace(catKey) ? "all" : catKey.Trim().ToLowerInvariant();
            foreach (KeyValuePair<string, KbFilterPillButton> kv in _kbFilterButtons)
            {
                if (kv.Value != null)
                {
                    kv.Value.SetActive(string.Equals(kv.Key, _kbActiveCategoryFilter, StringComparison.OrdinalIgnoreCase));
                }
            }
            RenderKbListItems();
        }

        private static bool MatchesKbSearch(string query, params string[] fields)
        {
            if (string.IsNullOrEmpty(query)) return true;
            if (fields == null || fields.Length == 0) return false;
            for (int i = 0; i < fields.Length; i++)
            {
                string f = fields[i];
                if (!string.IsNullOrEmpty(f) && f.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private static string FormatPluginLaunchDetail(string howToOpen, string pathOrCommand)
        {
            string h = (howToOpen ?? string.Empty).Trim();
            string p = (pathOrCommand ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(h)) return p;
            if (string.IsNullOrEmpty(p)) return h;
            if (h.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0) return h;
            if (p.IndexOf(h, StringComparison.OrdinalIgnoreCase) >= 0) return p;
            return h + " · " + p;
        }

        private static string LocalizeKbAppKindDisplay(string kind)
        {
            string k = (kind ?? string.Empty).Trim().ToLowerInvariant();
            if (k == "clone") return "клон";
            if (k == "app" || k.Length == 0) return "приложение";
            if (k == "browser") return "браузер";
            if (k == "harness") return "инструмент";
            if (k == "ide" || k == "editor") return "редактор";
            if (k == "messenger") return "мессенджер";
            if (k == "terminal") return "терминал";
            return kind.Trim();
        }

        private static string LocalizeKbFactCategoryDisplay(string category)
        {
            string c = (category ?? string.Empty).Trim().ToLowerInvariant();
            if (c == "preference" || c == "pref") return "предпочтение";
            if (c == "workflow") return "процесс";
            if (c == "rule") return "правило";
            if (c == "note") return "заметка";
            if (c == "fact" || c.Length == 0) return "факт";
            if (c == "profile") return "профиль";
            return category.Trim();
        }

        private static int DefaultPriorityForAccountRole(string role)
        {
            string r = (role ?? string.Empty).Trim().ToLowerInvariant();
            if (r == KbAccountEntry.RolePrimary) return 100;
            if (r == KbAccountEntry.RoleTelegram) return 70;
            if (r == KbAccountEntry.RoleWork) return 60;
            if (r == KbAccountEntry.RoleBackupDoNotUse) return 10;
            return 50;
        }

        private void RenderKbListItems()
        {
            PersonalKbDocument doc = _kbCachedDoc;
            int totalCount = CountKbEntries(doc);

            if (_navButtons[TabIdxKb] != null)
            {
                _navButtons[TabIdxKb].SetBadge(totalCount.ToString(CultureInfo.InvariantCulture));
            }
            if (_kbListView == null)
            {
                if (_kbCountBadgeText != null) _kbCountBadgeText.Text = FormatKbCountRu(totalCount);
                return;
            }

            _kbListView.Items.Clear();

            string filter = (_kbActiveCategoryFilter ?? "all").Trim().ToLowerInvariant();
            string searchQuery = (_kbSearchBox != null ? _kbSearchBox.Text : string.Empty).Trim();
            int shownCount = 0;

            if (doc != null)
            {
                // Show accounts first so primary / Telegram / backup roles are immediately scannable
                if ((filter == "all" || filter == "account") && doc.Accounts != null)
                {
                    for (int i = 0; i < doc.Accounts.Count; i++)
                    {
                        KbAccountEntry acc = doc.Accounts[i];
                        if (acc == null) continue;
                        string svcText = JoinCompactList(acc.Services, 3);
                        string title = string.IsNullOrWhiteSpace(acc.Alias) ? (acc.Login ?? "(аккаунт)") : acc.Alias.Trim();
                        string roleStr = (acc.AccountRole ?? string.Empty).Trim().ToLowerInvariant();
                        if (!MatchesKbSearch(searchQuery, title, svcText, acc.Login, acc.PhoneNumber, acc.Notes, roleStr, "аккаунт", "сейф", "основной", "резерв", "telegram"))
                        {
                            continue;
                        }
                        _kbListView.Items.Add(BuildKbAccountRowItem(acc, title, svcText));
                        shownCount++;
                    }
                }

                if ((filter == "all" || filter == "app") && doc.Apps != null)
                {
                    for (int i = 0; i < doc.Apps.Count; i++)
                    {
                        KbAppEntry app = doc.Apps[i];
                        if (app == null) continue;
                        string aliasSummary = JoinCompactList(app.Aliases, 3);
                        string title = string.IsNullOrWhiteSpace(app.Name) ? "(без названия)" : app.Name.Trim();
                        string kind = string.IsNullOrWhiteSpace(app.Kind) ? "app" : app.Kind.Trim();
                        string kindLabel = LocalizeKbAppKindDisplay(kind);
                        if (!MatchesKbSearch(searchQuery, title, aliasSummary, app.TargetPath, app.WindowTitleHint, app.Notes, kind, kindLabel, "приложение"))
                        {
                            continue;
                        }
                        string details = JoinNonEmpty(" · ",
                            string.IsNullOrEmpty(aliasSummary) ? string.Empty : ("синонимы: " + aliasSummary),
                            app.TargetPath,
                            app.Notes);
                        _kbListView.Items.Add(BuildKbListRowItem(
                            "app", app.Id, "Приложение", StudioTokens.RolePrimarySurface, StudioTokens.RolePrimaryInk,
                            title, details, kindLabel, StudioTokens.AppInkSecondary));
                        shownCount++;
                    }
                }

                if ((filter == "all" || filter == "plugin") && doc.Plugins != null)
                {
                    for (int i = 0; i < doc.Plugins.Count; i++)
                    {
                        KbPluginScriptEntry plg = doc.Plugins[i];
                        if (plg == null) continue;
                        string aliasSummary = JoinCompactList(plg.Aliases, 2);
                        string title = string.IsNullOrWhiteSpace(plg.Name) ? "(плагин)" : plg.Name.Trim();
                        string tool = string.IsNullOrWhiteSpace(plg.HarnessOrTool) ? "инструмент" : plg.HarnessOrTool.Trim();
                        if (!MatchesKbSearch(searchQuery, title, plg.HowToOpen, plg.PathOrCommand, plg.Purpose, tool, aliasSummary, "плагин"))
                        {
                            continue;
                        }
                        string details = JoinNonEmpty(" · ", FormatPluginLaunchDetail(plg.HowToOpen, plg.PathOrCommand), plg.Purpose, aliasSummary);
                        _kbListView.Items.Add(BuildKbListRowItem(
                            "plugin", plg.Id, "Плагин", StudioTokens.RoleTelegramSurface, StudioTokens.RoleTelegramInk,
                            title, details, tool, StudioTokens.RoleTelegramInk));
                        shownCount++;
                    }
                }

                if ((filter == "all" || filter == "contact") && doc.Contacts != null)
                {
                    for (int i = 0; i < doc.Contacts.Count; i++)
                    {
                        KbContactEntry cnt = doc.Contacts[i];
                        if (cnt == null) continue;
                        string aliasSummary = JoinCompactList(cnt.Aliases, 2);
                        string title = string.IsNullOrWhiteSpace(cnt.Name) ? "(контакт)" : cnt.Name.Trim();
                        string messenger = string.IsNullOrWhiteSpace(cnt.Messenger) ? "чат" : cnt.Messenger.Trim();
                        if (!MatchesKbSearch(searchQuery, title, cnt.HandleOrChatName, cnt.AccountHint, cnt.Notes, messenger, aliasSummary, "контакт"))
                        {
                            continue;
                        }
                        string details = JoinNonEmpty(" · ", cnt.HandleOrChatName, cnt.AccountHint, cnt.Notes);
                        _kbListView.Items.Add(BuildKbListRowItem(
                            "contact", cnt.Id, "Контакт", StudioTokens.RoleWorkSurface, StudioTokens.RoleWorkInk,
                            title, details, messenger, StudioTokens.AppInkSecondary));
                        shownCount++;
                    }
                }

                if ((filter == "all" || filter == "fact") && doc.Facts != null)
                {
                    for (int i = 0; i < doc.Facts.Count; i++)
                    {
                        KbFactEntry fact = doc.Facts[i];
                        if (fact == null) continue;
                        string tagSummary = JoinCompactList(fact.Tags, 3);
                        string title = string.IsNullOrWhiteSpace(fact.Key) ? "(факт)" : fact.Key.Trim();
                        string category = string.IsNullOrWhiteSpace(fact.Category) ? "факт" : fact.Category.Trim();
                        string categoryLabel = LocalizeKbFactCategoryDisplay(category);
                        if (!MatchesKbSearch(searchQuery, title, fact.Value, category, categoryLabel, tagSummary, "факт"))
                        {
                            continue;
                        }
                        string details = JoinNonEmpty(" · ", fact.Value, tagSummary);
                        _kbListView.Items.Add(BuildKbListRowItem(
                            "fact", fact.Id, "Факт", StudioTokens.AppSurfaceSubtle, StudioTokens.AppInkSecondary,
                            title, details, categoryLabel, StudioTokens.AppInkMuted));
                        shownCount++;
                    }
                }
            }

            if (_kbCountBadgeText != null)
            {
                bool isFiltered = (filter != "all" || !string.IsNullOrEmpty(searchQuery)) && totalCount > 0;
                _kbCountBadgeText.Text = isFiltered
                    ? (shownCount.ToString(CultureInfo.InvariantCulture) + " из " + totalCount.ToString(CultureInfo.InvariantCulture))
                    : FormatKbCountRu(totalCount);
            }

            if (shownCount == 0)
            {
                string emptyMsg;
                if (totalCount == 0)
                {
                    emptyMsg = "База пока пуста. Нажмите «Надиктовать всё», опишите аккаунты или нажмите «Сканировать ПК».";
                }
                else if (!string.IsNullOrEmpty(searchQuery))
                {
                    emptyMsg = "Ничего не найдено по запросу «" + searchQuery + "».";
                }
                else
                {
                    emptyMsg = "В выбранной категории пока нет записей.";
                }
                _kbListView.Items.Add(new ListViewItem
                {
                    Focusable = false,
                    IsHitTestVisible = false,
                    Content = new TextBlock
                    {
                        Text = emptyMsg,
                        FontFamily = StudioTokens.UiFont,
                        FontSize = 12.5,
                        Foreground = StudioTokens.Brush(StudioTokens.AppInkMuted),
                        TextWrapping = TextWrapping.Wrap,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(12, 32, 12, 32)
                    }
                });
            }
        }

        private ListViewItem BuildKbAccountRowItem(KbAccountEntry acc, string title, string svcText)
        {
            string role = (acc.AccountRole ?? KbAccountEntry.RoleSecondary).Trim().ToLowerInvariant();
            bool isBackup = acc.DoNotUseByDefault || role == KbAccountEntry.RoleBackupDoNotUse;
            bool isPrimary = !isBackup && role == KbAccountEntry.RolePrimary;
            bool isTelegram = !isBackup && role == KbAccountEntry.RoleTelegram;
            bool isWork = !isBackup && role == KbAccountEntry.RoleWork;

            Color badgeBg;
            Color badgeInk;
            string roleLabel;
            Geometry roleIcon = null;

            if (isPrimary)
            {
                badgeBg = StudioTokens.RolePrimarySurface;
                badgeInk = StudioTokens.RolePrimaryInk;
                roleLabel = "Основной";
                roleIcon = StudioTokens.StarPrimaryGeometry;
            }
            else if (isBackup)
            {
                badgeBg = StudioTokens.RoleBackupSurface;
                badgeInk = StudioTokens.RoleBackupInk;
                roleLabel = "Резерв";
                roleIcon = StudioTokens.BanBackupGeometry;
            }
            else if (isTelegram)
            {
                badgeBg = StudioTokens.RoleTelegramSurface;
                badgeInk = StudioTokens.RoleTelegramInk;
                roleLabel = "Telegram";
            }
            else if (isWork)
            {
                badgeBg = StudioTokens.RoleWorkSurface;
                badgeInk = StudioTokens.RoleWorkInk;
                roleLabel = "Рабочий";
            }
            else
            {
                badgeBg = StudioTokens.AppSurfaceSubtle;
                badgeInk = StudioTokens.AppInkSecondary;
                roleLabel = "Аккаунт";
            }

            var grid = new Grid { MinHeight = 40.0, Margin = new Thickness(2, 2, 2, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(114.0) }); // Role badge
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(154.0) }); // Alias
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) }); // Login / Phone / Services
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Vault lock pill
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92.0) }); // Inline role switch

            // Role badge with vector icon
            var roleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (roleIcon != null)
            {
                roleStack.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = roleIcon,
                    Stroke = StudioTokens.Brush(badgeInk),
                    StrokeThickness = 1.4,
                    Width = 11.0,
                    Height = 11.0,
                    Margin = new Thickness(0, 0, 5, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            roleStack.Children.Add(new TextBlock
            {
                Text = roleLabel,
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(badgeInk),
                VerticalAlignment = VerticalAlignment.Center
            });
            var rolePill = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = StudioTokens.Brush(badgeBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.ColorFromHex(0x55, badgeInk.R, badgeInk.G, badgeInk.B)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 3, 8, 3),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = roleStack
            };
            Grid.SetColumn(rolePill, 0);
            grid.Children.Add(rolePill);

            var titleText = new TextBlock
            {
                Text = title ?? string.Empty,
                FontFamily = StudioTokens.UiFont,
                FontSize = 13.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(isBackup ? StudioTokens.AppInkMuted : StudioTokens.AppInkPrimary),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 10, 0)
            };
            Grid.SetColumn(titleText, 1);
            grid.Children.Add(titleText);

            string detailLine = JoinNonEmpty(" · ", acc.Login, acc.PhoneNumber, svcText);
            var detailGrid = new Grid
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            detailGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            detailGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            if (!string.IsNullOrWhiteSpace(acc.PhoneNumber))
            {
                var phoneIcon = new System.Windows.Shapes.Path
                {
                    Data = StudioTokens.PhoneIconGeometry,
                    Stroke = StudioTokens.Brush(StudioTokens.AppInkMuted),
                    StrokeThickness = 1.3,
                    Width = 12.0,
                    Height = 12.0,
                    Margin = new Thickness(0, 0, 5, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(phoneIcon, 0);
                detailGrid.Children.Add(phoneIcon);
            }
            var detailText = new TextBlock
            {
                Text = detailLine,
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(detailText, 1);
            detailGrid.Children.Add(detailText);
            Grid.SetColumn(detailGrid, 2);
            grid.Children.Add(detailGrid);

            if (acc.HasPassword)
            {
                var vaultStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                vaultStack.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = StudioTokens.LockVaultGeometry,
                    Stroke = StudioTokens.Brush(StudioTokens.RolePrimaryInk),
                    StrokeThickness = 1.4,
                    Width = 11.0,
                    Height = 11.0,
                    Margin = new Thickness(0, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                vaultStack.Children.Add(new TextBlock
                {
                    Text = "Сейф",
                    FontFamily = StudioTokens.UiFont,
                    FontSize = 12.0,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = StudioTokens.Brush(StudioTokens.RolePrimaryInk)
                });
                var vaultPill = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Background = StudioTokens.Brush(StudioTokens.RolePrimarySurface),
                    BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(8, 3, 8, 3),
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = vaultStack
                };
                Grid.SetColumn(vaultPill, 3);
                grid.Children.Add(vaultPill);
            }

            // Inline 1-click role toggle (Primary <-> Backup)
            string accId = acc.Id ?? string.Empty;
            string toggleLabel = isPrimary ? "В резерв" : "Основной";
            string targetRole = isPrimary ? KbAccountEntry.RoleBackupDoNotUse : KbAccountEntry.RolePrimary;
            bool targetDoNotUse = isPrimary;

            var roleToggleBtn = new SettingsPillButton(toggleLabel, false, false);
            roleToggleBtn.MinHeight = 26.0;
            roleToggleBtn.MinWidth = 88.0;
            roleToggleBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
            roleToggleBtn.Padding = new Thickness(9, 3, 9, 3);
            roleToggleBtn.ToolTip = isPrimary
                ? "Перевести в резерв\u00A0— Skydive не будет использовать аккаунт без прямого запроса"
                : "Сделать основным аккаунтом по умолчанию";
            roleToggleBtn.Clicked += delegate { OnToggleAccountRoleClicked(accId, title, targetRole, targetDoNotUse); };
            Grid.SetColumn(roleToggleBtn, 4);
            grid.Children.Add(roleToggleBtn);

            return new ListViewItem
            {
                Tag = new KbRowTag { Category = "account", Id = acc.Id, DisplayName = title },
                Content = grid
            };
        }

        private void OnToggleAccountRoleClicked(string accountId, string displayName, string nextRole, bool doNotUseByDefault)
        {
            if (_isQaSnapshotMode || string.IsNullOrWhiteSpace(accountId)) return;
            DisarmKbWipeConfirm();

            string err;
            bool ok = false;
            try
            {
                ok = PersonalKnowledgeBase.SetAccountRoleAndPriority(accountId, nextRole, doNotUseByDefault, out err);
            }
            catch (Exception ex)
            {
                err = SecurityPolicy.ScrubSecretsForLog(ex.Message);
            }

            RefreshKbListFromDisk();
            if (ok)
            {
                string msg = doNotUseByDefault
                    ? ("Аккаунт «" + displayName + "» переведён в резерв (не используется по умолчанию).")
                    : ("Аккаунт «" + displayName + "» назначен основным по умолчанию.");
                ShowKbStatusBanner(true, msg);
                SetFooterStatus(msg);
            }
            else
            {
                ShowKbStatusBanner(false, "Не удалось обновить роль: " + (string.IsNullOrWhiteSpace(err) ? "ошибка" : err));
            }
        }

        private static ListViewItem BuildKbListRowItem(
            string categoryKey,
            string entryId,
            string categoryLabelRu,
            Color badgeBg,
            Color badgeInk,
            string title,
            string details,
            string rightTag,
            Color rightTagAccent)
        {
            var grid = new Grid { MinHeight = 38.0, Margin = new Thickness(2, 2, 2, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(114.0) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(154.0) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var catPill = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = StudioTokens.Brush(badgeBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.ColorFromHex(0x48, badgeInk.R, badgeInk.G, badgeInk.B)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 3, 8, 3),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = categoryLabelRu ?? string.Empty,
                    FontFamily = StudioTokens.UiFont,
                    FontSize = 12.0,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = StudioTokens.Brush(badgeInk)
                }
            };
            Grid.SetColumn(catPill, 0);
            grid.Children.Add(catPill);

            var titleText = new TextBlock
            {
                Text = title ?? string.Empty,
                FontFamily = StudioTokens.UiFont,
                FontSize = 13.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 10, 0)
            };
            Grid.SetColumn(titleText, 1);
            grid.Children.Add(titleText);

            var detailText = new TextBlock
            {
                Text = details ?? string.Empty,
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkSecondary),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 10, 0)
            };
            Grid.SetColumn(detailText, 2);
            grid.Children.Add(detailText);

            if (!string.IsNullOrWhiteSpace(rightTag))
            {
                var rightPill = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Background = StudioTokens.Brush(StudioTokens.AppSurfaceSubtle),
                    BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderHairline),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(8, 3, 8, 3),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = rightTag.Trim(),
                        FontFamily = StudioTokens.MonoFont,
                        FontSize = 12.0,
                        FontWeight = FontWeights.Medium,
                        Foreground = StudioTokens.Brush(rightTagAccent)
                    }
                };
                Grid.SetColumn(rightPill, 3);
                grid.Children.Add(rightPill);
            }

            return new ListViewItem
            {
                Tag = new KbRowTag { Category = categoryKey, Id = entryId, DisplayName = title },
                Content = grid
            };
        }

        private static string JoinCompactList(List<string> items, int maxItems)
        {
            if (items == null || items.Count == 0) return string.Empty;
            var parts = new List<string>();
            for (int i = 0; i < items.Count && parts.Count < maxItems; i++)
            {
                string s = (items[i] ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(s)) parts.Add(s);
            }
            return string.Join(", ", parts.ToArray());
        }

        private static string JoinNonEmpty(string separator, params string[] values)
        {
            if (values == null || values.Length == 0) return string.Empty;
            var parts = new List<string>();
            for (int i = 0; i < values.Length; i++)
            {
                string v = (values[i] ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(v)) parts.Add(v);
            }
            return string.Join(separator, parts.ToArray());
        }

        private void ShowKbStatusBanner(bool ok, string text)
        {
            if (_kbStatusBanner == null || _kbStatusBannerText == null) return;
            _kbStatusBanner.Visibility = Visibility.Visible;
            _kbStatusBannerText.Text = text ?? string.Empty;

            if (ok)
            {
                _kbStatusBanner.Background = StudioTokens.Brush(StudioTokens.RolePrimarySurface);
                _kbStatusBanner.BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder);
                _kbStatusBannerText.Foreground = StudioTokens.Brush(StudioTokens.RolePrimaryInk);
            }
            else
            {
                _kbStatusBanner.Background = StudioTokens.Brush(StudioTokens.RoleBackupSurface);
                _kbStatusBanner.BorderBrush = StudioTokens.Brush(StudioTokens.CoralBorder);
                _kbStatusBannerText.Foreground = StudioTokens.Brush(StudioTokens.RoleBackupInk);
            }
        }

        private void SetKbButtonsBusy(bool busy, string compileLabel, string scanLabel)
        {
            if (_kbCompileBtn != null)
            {
                _kbCompileBtn.SetDisabled(busy);
                _kbCompileBtn.SetLabel(string.IsNullOrEmpty(compileLabel) ? "Разобрать и сохранить" : compileLabel);
            }
            if (_kbScanPcBtn != null)
            {
                _kbScanPcBtn.SetDisabled(busy);
                _kbScanPcBtn.SetLabel(string.IsNullOrEmpty(scanLabel) ? "Сканировать ПК" : scanLabel);
            }
            if (_kbImportBtn != null) _kbImportBtn.SetDisabled(busy);
            if (_kbExportBtn != null) _kbExportBtn.SetDisabled(busy);
            if (_kbWipeBtn != null) _kbWipeBtn.SetDisabled(busy);
            if (_clearSkillsBtn != null) _clearSkillsBtn.SetDisabled(busy);
            if (_kbDictateBtn != null && !_kbDictationActive) _kbDictateBtn.SetDisabled(busy);
        }

        private void DisarmKbWipeConfirm()
        {
            _kbWipeConfirmArmed = false;
            if (_kbWipeResetTimer != null)
            {
                try { _kbWipeResetTimer.Stop(); } catch { }
                _kbWipeResetTimer = null;
            }
            if (_kbWipeBtn != null) _kbWipeBtn.SetLabel("Очистить");
        }

        private void OnKbCompileClicked()
        {
            if (_isQaSnapshotMode) return;
            DisarmKbWipeConfirm();
            string rawPrompt = (_kbPromptBox != null ? _kbPromptBox.Text : string.Empty).Trim();
            if (string.IsNullOrEmpty(rawPrompt))
            {
                ShowKbStatusBanner(false, "Надиктуйте или напишите текст о своих аккаунтах, программах или контактах.");
                return;
            }

            SetKbButtonsBusy(true, "Разбираю…", "Сканировать ПК");
            ShowKbStatusBanner(true, "Перехватываю пароли в локальный сейф Windows и разбираю записи…");

            UserSettings settingsSnap = CloneSettings(_workingSettings);
            CancellationToken token = _liveOpCts != null ? _liveOpCts.Token : CancellationToken.None;

            ThreadPool.QueueUserWorkItem(delegate
            {
                KbCompileResult res = null;
                try
                {
                    res = PersonalKnowledgeBase.CompileFromPrompt(settingsSnap, rawPrompt, token);
                }
                catch (Exception ex)
                {
                    res = new KbCompileResult
                    {
                        Ok = false,
                        SummaryRu = "Не удалось подключиться к модели.",
                        ErrorDetail = SecurityPolicy.ScrubSecretsForLog(ex.Message)
                    };
                }

                // Automatic offline deterministic fallback when no LLM key/bridge is available
                if (res == null || !res.Ok)
                {
                    try
                    {
                        KbCompileResult localRes = PersonalKnowledgeBase.CompileFromDictationLocalOnly(rawPrompt);
                        if (localRes != null && localRes.Ok)
                        {
                            res = localRes;
                        }
                    }
                    catch { }
                }

                if (_isClosed) return;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_isClosed) return;
                    SetKbButtonsBusy(false, "Разобрать и сохранить", "Сканировать ПК");

                    if (res != null && res.Ok)
                    {
                        if (_kbPromptBox != null) _kbPromptBox.Text = string.Empty;
                        RefreshKbListFromDisk();

                        string summary = !string.IsNullOrWhiteSpace(res.SummaryRu)
                            ? res.SummaryRu
                            : string.Format(
                                CultureInfo.InvariantCulture,
                                "Сохранено · Аккаунтов: {0} (в сейфе: {1}), приложений: {2}, контактов: {3}, фактов: {4}",
                                res.AddedOrUpdatedAccounts,
                                res.VaultedPasswordsCount,
                                res.AddedOrUpdatedApps,
                                res.AddedOrUpdatedContacts,
                                res.AddedOrUpdatedFacts);
                        ShowKbStatusBanner(true, summary);
                        SetFooterStatus("Данные сохранены локально на этом ПК.");
                    }
                    else
                    {
                        string errMsg = (res != null && !string.IsNullOrWhiteSpace(res.SummaryRu))
                            ? res.SummaryRu
                            : "Не удалось разобрать текст. Попробуйте добавить аккаунт через форму ниже.";
                        if (res != null && !string.IsNullOrWhiteSpace(res.ErrorDetail))
                        {
                            errMsg = errMsg + " (" + SecurityPolicy.ScrubSecretsForLog(res.ErrorDetail) + ")";
                        }
                        ShowKbStatusBanner(false, errMsg);
                    }
                }));
            });
        }

        private void OnKbScanPcClicked()
        {
            if (_isQaSnapshotMode) return;
            DisarmKbWipeConfirm();
            SetKbButtonsBusy(true, "Разобрать и сохранить", "Сканирование…");
            ShowKbStatusBanner(true, "Ищу установленные программы и открытые браузеры на этом ПК…");

            ThreadPool.QueueUserWorkItem(delegate
            {
                KbScanResult res = null;
                try
                {
                    res = PersonalKnowledgeBase.ScanPcEnvironmentAndMerge();
                }
                catch (Exception ex)
                {
                    res = new KbScanResult
                    {
                        Ok = false,
                        SummaryRu = "Ошибка сканирования ПК: " + SecurityPolicy.ScrubSecretsForLog(ex.Message)
                    };
                }

                if (_isClosed) return;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_isClosed) return;
                    SetKbButtonsBusy(false, "Разобрать и сохранить", "Сканировать ПК");
                    RefreshKbListFromDisk();

                    if (res != null && res.Ok)
                    {
                        string msg = !string.IsNullOrWhiteSpace(res.SummaryRu)
                            ? res.SummaryRu
                            : string.Format(
                                CultureInfo.InvariantCulture,
                                "Сканирование завершено · Найдено программ: {0}, добавлено новых: {1}",
                                res.DiscoveredTotal,
                                res.AddedCount);
                        ShowKbStatusBanner(true, msg);
                        SetFooterStatus("Программы этого ПК добавлены в базу.");
                    }
                    else
                    {
                        ShowKbStatusBanner(
                            false,
                            (res != null && !string.IsNullOrWhiteSpace(res.SummaryRu))
                                ? res.SummaryRu
                                : "Не удалось просканировать программы ПК.");
                    }
                }));
            });
        }

        private void OnKbImportSafeClicked()
        {
            if (_isQaSnapshotMode) return;
            DisarmKbWipeConfirm();
            try
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Импорт базы знаний (JSON)",
                    Filter = "JSON файлы (*.json)|*.json|Все файлы (*.*)|*.*",
                    CheckFileExists = true,
                    Multiselect = false
                };

                bool? chosen = dlg.ShowDialog(this);
                if (chosen != true || string.IsNullOrWhiteSpace(dlg.FileName)) return;

                string fullPath = Path.GetFullPath(dlg.FileName);
                if (SecurityPolicy.HasReparsePointInHierarchy(fullPath))
                {
                    ShowKbStatusBanner(false, "Импорт отклонён: путь содержит символическую ссылку.");
                    return;
                }

                var fi = new FileInfo(fullPath);
                if (!fi.Exists || fi.Length <= 0L || fi.Length > 4L * 1024L * 1024L)
                {
                    ShowKbStatusBanner(false, "Файл пустой или больше 4 МБ.");
                    return;
                }

                string json = File.ReadAllText(fullPath, new System.Text.UTF8Encoding(false));
                string err;
                bool ok = PersonalKnowledgeBase.ImportSafeJson(json, true, out err);
                RefreshKbListFromDisk();

                if (ok)
                {
                    ShowKbStatusBanner(true, "Записи из «" + Path.GetFileName(fullPath) + "» добавлены в базу.");
                    SetFooterStatus("Импорт базы выполнен.");
                }
                else
                {
                    ShowKbStatusBanner(false, "Ошибка импорта: " + (string.IsNullOrWhiteSpace(err) ? "некорректный файл" : SecurityPolicy.ScrubSecretsForLog(err)));
                }
            }
            catch (Exception ex)
            {
                TrayLogger.Log("SETTINGS_KB_IMPORT_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                ShowKbStatusBanner(false, "Не удалось открыть файл импорта.");
            }
        }

        private void OnKbExportSafeClicked()
        {
            if (_isQaSnapshotMode) return;
            DisarmKbWipeConfirm();
            try
            {
                string safeJson = PersonalKnowledgeBase.ExportSafeJsonWithoutPasswords();
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "Экспорт базы без паролей",
                    Filter = "JSON файлы (*.json)|*.json|Все файлы (*.*)|*.*",
                    FileName = "skydive_personal_kb_safe.json",
                    AddExtension = true,
                    DefaultExt = ".json"
                };

                bool? chosen = dlg.ShowDialog(this);
                if (chosen != true || string.IsNullOrWhiteSpace(dlg.FileName)) return;

                string fullPath = Path.GetFullPath(dlg.FileName);
                if (SecurityPolicy.HasReparsePointInHierarchy(fullPath))
                {
                    ShowKbStatusBanner(false, "Экспорт отклонён: путь содержит символическую ссылку.");
                    return;
                }

                File.WriteAllText(fullPath, safeJson ?? "{}", new System.Text.UTF8Encoding(false));
                ShowKbStatusBanner(true, "Копия без паролей сохранена: " + Path.GetFileName(fullPath));
                SetFooterStatus("База сохранена в файл без паролей.");
            }
            catch (Exception ex)
            {
                TrayLogger.Log("SETTINGS_KB_EXPORT_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                ShowKbStatusBanner(false, "Не удалось сохранить файл экспорта.");
            }
        }

        private void OnKbWipeAllClicked()
        {
            if (_isQaSnapshotMode) return;

            if (!_kbWipeConfirmArmed)
            {
                _kbWipeConfirmArmed = true;
                if (_kbWipeBtn != null) _kbWipeBtn.SetLabel("Точно очистить?");
                ShowKbStatusBanner(false, "Нажмите «Точно очистить?» ещё раз в течение 5 сек для удаления базы и сохранённых паролей.");

                if (_kbWipeResetTimer != null)
                {
                    try { _kbWipeResetTimer.Stop(); } catch { }
                }
                _kbWipeResetTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5.0) };
                _kbWipeResetTimer.Tick += delegate { DisarmKbWipeConfirm(); };
                _kbWipeResetTimer.Start();
                return;
            }

            DisarmKbWipeConfirm();

            string err;
            bool ok = false;
            try
            {
                ok = PersonalKnowledgeBase.WipeAll(out err);
            }
            catch (Exception ex)
            {
                err = SecurityPolicy.ScrubSecretsForLog(ex.Message);
            }

            if (_kbPromptBox != null) _kbPromptBox.Text = string.Empty;
            if (_kbSearchBox != null) _kbSearchBox.Text = string.Empty;
            if (_kbAccPasswordBox != null) _kbAccPasswordBox.Clear();
            RefreshKbListFromDisk();

            if (ok)
            {
                ShowKbStatusBanner(true, "База и локальный сейф паролей полностью очищены.");
                SetFooterStatus("Персональная база очищена.");
            }
            else
            {
                ShowKbStatusBanner(false, "Не удалось очистить базу: " + (string.IsNullOrWhiteSpace(err) ? "ошибка" : err));
            }
        }

        private void OnKbSaveAccountClicked()
        {
            if (_isQaSnapshotMode) return;
            DisarmKbWipeConfirm();

            var roleOpt = _kbAccRoleCombo != null ? _kbAccRoleCombo.SelectedItem as OptionItem : null;
            string role = roleOpt != null ? roleOpt.Value : KbAccountEntry.RolePrimary;
            string alias = (_kbAccAliasBox != null ? _kbAccAliasBox.Text : string.Empty).Trim();
            string servicesRaw = (_kbAccServicesBox != null ? _kbAccServicesBox.Text : string.Empty).Trim();
            string phone = (_kbAccPhoneBox != null ? _kbAccPhoneBox.Text : string.Empty).Trim();
            string login = (_kbAccLoginBox != null ? _kbAccLoginBox.Text : string.Empty).Trim();
            string plainPassword = _kbAccPasswordBox != null ? _kbAccPasswordBox.Password : string.Empty;

            if (string.IsNullOrEmpty(alias) && string.IsNullOrEmpty(login) && string.IsNullOrEmpty(phone))
            {
                ShowKbStatusBanner(false, "Укажите название, логин или телефон аккаунта.");
                return;
            }
            if (string.IsNullOrEmpty(alias))
            {
                alias = !string.IsNullOrEmpty(login) ? login : phone;
            }

            var servicesList = new List<string>();
            if (!string.IsNullOrEmpty(servicesRaw))
            {
                string[] parts = servicesRaw.Split(new char[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    string svc = parts[i].Trim();
                    if (!string.IsNullOrEmpty(svc) && !servicesList.Contains(svc)) servicesList.Add(svc);
                }
            }
            if (servicesList.Count == 0 && string.Equals(role, KbAccountEntry.RoleTelegram, StringComparison.OrdinalIgnoreCase))
            {
                servicesList.Add("telegram");
            }

            bool hasPw = !string.IsNullOrEmpty(plainPassword);
            bool isBackup = string.Equals(role, KbAccountEntry.RoleBackupDoNotUse, StringComparison.OrdinalIgnoreCase);

            var entry = new KbAccountEntry
            {
                Id = "acc_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Alias = alias,
                Services = servicesList,
                Login = login,
                PhoneNumber = phone,
                AccountRole = role,
                Priority = DefaultPriorityForAccountRole(role),
                DoNotUseByDefault = isBackup,
                Notes = string.Empty,
                HasPassword = hasPw
            };

            string err;
            bool ok = false;
            try
            {
                ok = PersonalKnowledgeBase.UpsertAccountWithPassword(entry, hasPw ? plainPassword : null, out err);
            }
            catch (Exception ex)
            {
                err = SecurityPolicy.ScrubSecretsForLog(ex.Message);
            }

            if (_kbAccPasswordBox != null) _kbAccPasswordBox.Clear();

            if (!ok)
            {
                ShowKbStatusBanner(false, "Не удалось сохранить аккаунт: " + (string.IsNullOrWhiteSpace(err) ? "ошибка сейфа" : err));
                return;
            }

            if (_kbAccAliasBox != null) _kbAccAliasBox.Text = string.Empty;
            if (_kbAccServicesBox != null) _kbAccServicesBox.Text = string.Empty;
            if (_kbAccPhoneBox != null) _kbAccPhoneBox.Text = string.Empty;
            if (_kbAccLoginBox != null) _kbAccLoginBox.Text = string.Empty;

            RefreshKbListFromDisk();
            ShowKbStatusBanner(
                true,
                "Аккаунт «" + alias + "» добавлен" + (hasPw ? " · пароль зашифрован в сейфе Windows." : "."));
            SetFooterStatus("Аккаунт сохранён.");
        }

        private void OnKbDeleteSelectedClicked()
        {
            if (_isQaSnapshotMode) return;
            DisarmKbWipeConfirm();
            if (_kbListView == null) return;
            var item = _kbListView.SelectedItem as ListViewItem;
            KbRowTag tag = item != null ? item.Tag as KbRowTag : null;
            if (tag == null || string.IsNullOrEmpty(tag.Id))
            {
                ShowKbStatusBanner(false, "Выберите запись в списке для удаления.");
                return;
            }

            string err;
            bool ok = false;
            try
            {
                ok = string.Equals(tag.Category, "account", StringComparison.OrdinalIgnoreCase)
                    ? PersonalKnowledgeBase.DeleteAccount(tag.Id, out err)
                    : PersonalKnowledgeBase.DeleteEntryById(tag.Category, tag.Id, out err);
            }
            catch (Exception ex)
            {
                err = SecurityPolicy.ScrubSecretsForLog(ex.Message);
            }

            RefreshKbListFromDisk();
            if (ok) ShowKbStatusBanner(true, "Запись «" + (tag.DisplayName ?? tag.Id) + "» удалена.");
            else ShowKbStatusBanner(false, "Не удалось удалить запись: " + (string.IsNullOrWhiteSpace(err) ? "ошибка" : err));
        }

        private void SetMicPaused(bool paused)
        {
            if (paused)
            {
                if (Interlocked.CompareExchange(ref _kbMicPausedFlag, 1, 0) != 0) return;
            }
            else
            {
                if (Interlocked.CompareExchange(ref _kbMicPausedFlag, 0, 1) != 1) return;
            }

            Action<bool> handler = MicPauseRequested;
            if (handler != null)
            {
                try { handler(paused); } catch { }
            }
        }

        private void StartKbDictationElapsedTimer()
        {
            StopKbDictationElapsedTimer();
            _kbDictationWatch = Stopwatch.StartNew();
            _kbDictationTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500.0) };
            _kbDictationTimer.Tick += delegate
            {
                if (!_kbDictationActive || _isClosed || _kbDictateBtn == null || _kbDictationWatch == null) return;
                TimeSpan el = _kbDictationWatch.Elapsed;
                int mins = (int)el.TotalMinutes;
                int secs = el.Seconds;
                _kbDictateBtn.SetLabel(string.Format(
                    CultureInfo.InvariantCulture,
                    "Остановить запись · {0:00}:{1:00}",
                    mins, secs));
            };
            _kbDictationTimer.Start();
        }

        private void StopKbDictationElapsedTimer()
        {
            if (_kbDictationTimer != null)
            {
                try { _kbDictationTimer.Stop(); } catch { }
                _kbDictationTimer = null;
            }
            if (_kbDictationWatch != null)
            {
                try { _kbDictationWatch.Stop(); } catch { }
                _kbDictationWatch = null;
            }
        }

        private void RestoreDictateButtonIdle()
        {
            StopKbDictationElapsedTimer();
            if (_kbDictateBtn != null)
            {
                _kbDictateBtn.SetDisabled(false);
                _kbDictateBtn.SetTone(true, false);
                _kbDictateBtn.SetLabel("Надиктовать всё");
            }
        }

        private void OnKbDictateClicked()
        {
            if (_isQaSnapshotMode) return;
            DisarmKbWipeConfirm();

            if (_kbDictationActive)
            {
                _kbDictationActive = false;
                StopKbDictationElapsedTimer();
                WaveInRecorder activeRec = _kbDictationRecorder;
                _kbDictationRecorder = null;

                if (_kbDictateBtn != null)
                {
                    _kbDictateBtn.SetDisabled(true);
                    _kbDictateBtn.SetTone(false, false);
                    _kbDictateBtn.SetLabel("Распознаю…");
                }
                ShowKbStatusBanner(true, "Завершаю запись и добираю последний фрагмент…");

                ThreadPool.QueueUserWorkItem(delegate
                {
                    if (activeRec != null)
                    {
                        try { activeRec.Stop(true); } catch { }
                        try { activeRec.Dispose(); } catch { }
                    }
                    SetMicPaused(false);

                    bool shouldFinishNow = false;
                    lock (_kbDictationQueueLock)
                    {
                        _kbDictationStopFinalized = true;
                        if (!_kbDictationDrainRunning) shouldFinishNow = true;
                    }

                    if (shouldFinishNow) FinishKbDictationUiOnDispatcher();
                });
                return;
            }

            lock (_kbDictationQueueLock)
            {
                _kbDictationPendingWavs.Clear();
                _kbDictationStopFinalized = false;
                _kbDictationAppendedCount = 0;
                _kbDictationUsedCloud = false;
                _kbDictationUsedLocal = false;
            }

            bool localReady = CheckLocalAsrAvailableSafe();
            UpdateKbAsrModePillVisual(localReady);

            _kbDictationActive = true;
            SetMicPaused(true);
            SetKbButtonsBusy(true, "Разобрать и сохранить", "Сканировать ПК");

            if (_kbDictateBtn != null)
            {
                _kbDictateBtn.SetDisabled(false);
                _kbDictateBtn.SetTone(false, true);
                _kbDictateBtn.SetLabel("Остановить запись · 00:00");
            }
            StartKbDictationElapsedTimer();

            ShowKbStatusBanner(
                true,
                localReady
                    ? "Идёт локальная запись… Говорите спокойно с паузами, затем нажмите «Остановить запись»."
                    : "Распознавание через облако\u00A0— пароли лучше не диктовать вслух, а вписать текстом или в блок ниже. Идёт запись…");

            var rec = new WaveInRecorder();
            rec.ContinuousMode = true;
            rec.DialogActiveMode = true;
            rec.FastBargeInMode = false;
            rec.RecordingFinished += OnKbDictationRecordingFinished;
            rec.ErrorOccurred += OnKbDictationError;
            _kbDictationRecorder = rec;

            ThreadPool.QueueUserWorkItem(delegate
            {
                Thread.Sleep(120);
                if (_isClosed || !_kbDictationActive || !object.ReferenceEquals(_kbDictationRecorder, rec))
                {
                    try { rec.Dispose(); } catch { }
                    SetMicPaused(false);
                    return;
                }

                bool started = false;
                try { started = rec.Start(); } catch { }

                if (!started)
                {
                    try { rec.Dispose(); } catch { }
                    if (object.ReferenceEquals(_kbDictationRecorder, rec)) _kbDictationRecorder = null;
                    SetMicPaused(false);
                    if (_isClosed) return;
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (_isClosed) return;
                        _kbDictationActive = false;
                        SetKbButtonsBusy(false, "Разобрать и сохранить", "Сканировать ПК");
                        RestoreDictateButtonIdle();
                        ShowKbStatusBanner(false, "Не удалось открыть микрофон для диктовки.");
                    }));
                }
            });
        }

        private void OnKbDictationError(string errMsg)
        {
            _kbDictationActive = false;
            WaveInRecorder recToDispose = _kbDictationRecorder;
            _kbDictationRecorder = null;

            lock (_kbDictationQueueLock)
            {
                _kbDictationPendingWavs.Clear();
                _kbDictationStopFinalized = true;
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                if (recToDispose != null)
                {
                    try { recToDispose.Dispose(); } catch { }
                }
                SetMicPaused(false);
            });

            if (_isClosed) return;
            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (_isClosed) return;
                SetKbButtonsBusy(false, "Разобрать и сохранить", "Сканировать ПК");
                RestoreDictateButtonIdle();
                ShowKbStatusBanner(false, "Ошибка микрофона: " + SecurityPolicy.ScrubSecretsForLog(errMsg ?? string.Empty));
            }));
        }

        private void OnKbDictationRecordingFinished(byte[] wavBytes, bool hadSpeech)
        {
            if (_isClosed) return;
            if (wavBytes == null || wavBytes.Length <= 44) return;
            if (!hadSpeech && _kbDictationActive) return;

            bool startDrain = false;
            lock (_kbDictationQueueLock)
            {
                _kbDictationPendingWavs.Enqueue(wavBytes);
                if (!_kbDictationDrainRunning)
                {
                    _kbDictationDrainRunning = true;
                    startDrain = true;
                }
            }

            if (startDrain)
            {
                ThreadPool.QueueUserWorkItem(delegate { DrainKbDictationQueue(); });
            }
        }

        private void DrainKbDictationQueue()
        {
            CancellationToken token = _liveOpCts != null ? _liveOpCts.Token : CancellationToken.None;
            UserSettings settingsSnap = CloneSettings(_workingSettings);

            while (true)
            {
                byte[] nextWav = null;
                bool doneAfterDrain = false;
                lock (_kbDictationQueueLock)
                {
                    if (_kbDictationPendingWavs.Count > 0 && !_isClosed && !token.IsCancellationRequested)
                    {
                        nextWav = _kbDictationPendingWavs.Dequeue();
                    }
                    else
                    {
                        _kbDictationPendingWavs.Clear();
                        _kbDictationDrainRunning = false;
                        doneAfterDrain = _kbDictationStopFinalized;
                    }
                }

                if (nextWav == null)
                {
                    if (doneAfterDrain) FinishKbDictationUiOnDispatcher();
                    return;
                }

                bool usedLocalOffline = false;
                long asrMs = 0L;
                string transcript = string.Empty;

                Func<byte[], CancellationToken, string> localFn = LocalOfflineTranscriber;
                if (localFn != null)
                {
                    Stopwatch swLocal = Stopwatch.StartNew();
                    try
                    {
                        string localRes = localFn(nextWav, token);
                        swLocal.Stop();
                        if (!string.IsNullOrWhiteSpace(localRes))
                        {
                            transcript = localRes.Trim();
                            usedLocalOffline = true;
                            asrMs = swLocal.ElapsedMilliseconds;
                        }
                    }
                    catch (Exception ex)
                    {
                        swLocal.Stop();
                        TrayLogger.Log("SETTINGS_KB_LOCAL_ASR_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                    }
                }

                if (string.IsNullOrEmpty(transcript) && !_isClosed && !token.IsCancellationRequested)
                {
                    // SEC-V17-R1-05: Immediately flip pill off "Локально на ПК" when falling back to cloud ASR
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (_isClosed) return;
                        UpdateKbAsrModePillVisual(false);
                        ShowKbStatusBanner(true, "Распознавание через облако\u00A0— пароли лучше вписать текстом или в блок ниже");
                    }));

                    try
                    {
                        using (var asrClient = new GeminiClient())
                        {
                            asrClient.ActiveSettings = settingsSnap;
                            string cloudRes = asrClient.TranscribeRussianAudio(nextWav, token, out asrMs);
                            if (!string.IsNullOrWhiteSpace(cloudRes)) transcript = cloudRes.Trim();
                        }
                    }
                    catch (Exception ex)
                    {
                        TrayLogger.Log("SETTINGS_KB_DICTATE_ASR_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                    }
                }

                if (!string.IsNullOrEmpty(transcript) && !_isClosed)
                {
                    lock (_kbDictationQueueLock)
                    {
                        _kbDictationAppendedCount++;
                        if (usedLocalOffline) _kbDictationUsedLocal = true;
                        else _kbDictationUsedCloud = true;
                    }

                    string capturedText = transcript;
                    bool capturedLocal = usedLocalOffline;
                    long capturedMs = asrMs;
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (_isClosed) return;
                        if (!capturedLocal)
                        {
                            UpdateKbAsrModePillVisual(false);
                        }
                        if (_kbPromptBox != null)
                        {
                            string existing = (_kbPromptBox.Text ?? string.Empty).TrimEnd();
                            _kbPromptBox.Text = string.IsNullOrEmpty(existing)
                                ? capturedText
                                : (existing + " " + capturedText);
                            _kbPromptBox.CaretIndex = _kbPromptBox.Text.Length;
                        }

                        if (!capturedLocal)
                        {
                            ShowKbStatusBanner(true, "Распознавание через облако\u00A0— пароли лучше вписать текстом или в блок ниже");
                        }
                        else if (_kbDictationActive)
                        {
                            string liveMsg = string.Format(CultureInfo.InvariantCulture, "Распознано локально ({0} мс) · запись продолжается.", capturedMs);
                            ShowKbStatusBanner(true, liveMsg);
                        }
                    }));
                }
            }
        }

        private void FinishKbDictationUiOnDispatcher()
        {
            if (_isClosed) return;
            int appended;
            bool usedLocal;
            bool usedCloud;
            lock (_kbDictationQueueLock)
            {
                appended = _kbDictationAppendedCount;
                usedLocal = _kbDictationUsedLocal;
                usedCloud = _kbDictationUsedCloud;
            }

            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (_isClosed) return;
                _kbDictationActive = false;
                SetKbButtonsBusy(false, "Разобрать и сохранить", "Сканировать ПК");
                RestoreDictateButtonIdle();

                if (usedCloud)
                {
                    UpdateKbAsrModePillVisual(false);
                }

                if (appended > 0)
                {
                    if (usedCloud)
                    {
                        ShowKbStatusBanner(true, "Распознавание через облако\u00A0— пароли лучше вписать текстом или в блок ниже. Нажмите «Разобрать и сохранить».");
                    }
                    else
                    {
                        string modeText = usedLocal ? "Распознано локально" : "Запись распознана";
                        ShowKbStatusBanner(true, modeText + ". Нажмите «Разобрать и сохранить», чтобы обновить базу и сейф.");
                    }
                }
                else
                {
                    ShowKbStatusBanner(false, "Речь не обнаружена. Проверьте микрофон или подключение модели.");
                }
            }));
        }

        private void StopAndCleanupKbDictationOnClose()
        {
            _kbDictationActive = false;
            StopKbDictationElapsedTimer();
            lock (_kbDictationQueueLock)
            {
                _kbDictationPendingWavs.Clear();
                _kbDictationStopFinalized = true;
            }
            WaveInRecorder recToDispose = _kbDictationRecorder;
            _kbDictationRecorder = null;
            if (recToDispose != null)
            {
                try { recToDispose.Stop(false); } catch { }
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { recToDispose.Dispose(); } catch { }
                    SetMicPaused(false);
                });
            }
            else
            {
                SetMicPaused(false);
            }
        }

        private void OnSaveAndApplyClicked()
        {
            if (_isQaSnapshotMode) return;

            if (_manifestUrlBox != null)
            {
                string rawUrl = _manifestUrlBox.Text.Trim();
                if (!string.IsNullOrEmpty(rawUrl))
                {
                    Uri parsed;
                    if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out parsed) ||
                        !SecurityPolicy.IsAllowedUpdateUri(parsed))
                    {
                        SelectTab(TabIdxUpdates);
                        UpdateStatusDisplay(false, "Неподходящий адрес обновлений.", "Укажите доверенный защищённый адрес релизов.");
                        SetFooterStatus("Сохранение отменено: проверьте адрес обновлений.");
                        return;
                    }
                    _workingSettings.UpdateManifestUrl = parsed.AbsoluteUri;
                }
            }

            if (_addKeyPasswordBox != null) _addKeyPasswordBox.Clear();
            if (_kbAccPasswordBox != null) _kbAccPasswordBox.Clear();

            SyncEffectivePreferredModelsToWorkingSettings();
            _workingSettings.Normalize();
            bool saved = _workingSettings.Save();
            if (!saved)
            {
                SetFooterStatus("Не удалось сохранить настройки.");
                return;
            }

            if (SettingsApplied != null)
            {
                try { SettingsApplied(CloneSettings(_workingSettings)); } catch { }
            }

            Close();
        }

        // ---- Failover Banner & CLI Model Resolution ----

        private Border BuildFailoverBanner()
        {
            var banner = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = StudioTokens.Brush(StudioTokens.AmberSurface),
                BorderBrush = StudioTokens.Brush(StudioTokens.AmberBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 8, 14, 8),
                Margin = new Thickness(24, 12, 24, 0),
                Visibility = Visibility.Collapsed
            };

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new System.Windows.Shapes.Path
            {
                Data = StudioTokens.ShieldAlertGeometry,
                Stroke = StudioTokens.Brush(StudioTokens.AmberBright),
                StrokeThickness = 1.4,
                Width = 14.0,
                Height = 14.0,
                Margin = new Thickness(0, 1, 9, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(icon, 0);
            row.Children.Add(icon);

            _failoverBannerText = new TextBlock
            {
                Text = string.Empty,
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                LineHeight = 18.0,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.AmberBright),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_failoverBannerText, 1);
            row.Children.Add(_failoverBannerText);

            var resetBtn = new SettingsPillButton("Сбросить паузу", false, false);
            resetBtn.Margin = new Thickness(12, 0, 0, 0);
            resetBtn.VerticalAlignment = VerticalAlignment.Center;
            resetBtn.Clicked += OnResetAllFailoverBreakersClicked;
            Grid.SetColumn(resetBtn, 2);
            row.Children.Add(resetBtn);

            banner.Child = row;
            return banner;
        }

        internal static bool IsClaudeModelChoice(string model)
        {
            string m = (model ?? string.Empty).Trim().ToLowerInvariant();
            return m.StartsWith("claude-", StringComparison.Ordinal);
        }

        internal static bool IsCodexModelChoice(string model)
        {
            string m = (model ?? string.Empty).Trim().ToLowerInvariant();
            return m.StartsWith("gpt-", StringComparison.Ordinal);
        }

        private static string InitClaudeModelChoice(string smartModel)
        {
            string cur = (smartModel ?? string.Empty).Trim().ToLowerInvariant();
            if (cur == "claude-sonnet-5-6" || cur == "claude-haiku-5-5" || cur == "claude-opus-5-5") return cur;
            return "claude-sonnet-5-6";
        }

        private static string InitCodexModelChoice(string smartModel, string fastModel)
        {
            string curSmart = (smartModel ?? string.Empty).Trim().ToLowerInvariant();
            string curFast = (fastModel ?? string.Empty).Trim().ToLowerInvariant();
            if (curSmart == "gpt-6.3-astra" && (curFast == "gpt-6.3-astra" || curFast.Length == 0)) return "gpt-6.3-astra";
            if (curSmart == "gpt-6.2-astra") return "gpt-6.2-astra";
            return "auto";
        }

        internal static void ResolveEffectiveCliModelPrefs(
            string activeStrategy,
            string selectedClaudeModel,
            bool claudeTouched,
            string selectedCodexModel,
            bool codexTouched,
            string lastEditedBridge,
            string baselineSmart,
            string baselineFast,
            out string outSmartModel,
            out string outFastModel)
        {
            string strat = (activeStrategy ?? string.Empty).Trim().ToLowerInvariant();
            string claudeVal = string.IsNullOrWhiteSpace(selectedClaudeModel) ? "claude-sonnet-5-6" : selectedClaudeModel.Trim();
            string codexVal = string.IsNullOrWhiteSpace(selectedCodexModel) ? "auto" : selectedCodexModel.Trim();
            string baseSmart = (baselineSmart ?? string.Empty).Trim();
            string baseFast = (baselineFast ?? string.Empty).Trim();

            if (strat == CliBridgeProvider.BridgeClaude)
            {
                if (claudeTouched || IsClaudeModelChoice(baseSmart))
                {
                    outSmartModel = claudeVal;
                    outFastModel = claudeVal;
                    return;
                }
                if (IsCodexModelChoice(baseSmart))
                {
                    outSmartModel = string.Empty;
                    outFastModel = string.Empty;
                    return;
                }
                outSmartModel = baseSmart;
                outFastModel = baseFast;
                return;
            }

            if (strat == CliBridgeProvider.BridgeCodex)
            {
                if (codexTouched || IsCodexModelChoice(baseSmart))
                {
                    if (string.Equals(codexVal, "auto", StringComparison.OrdinalIgnoreCase))
                    {
                        outSmartModel = string.Empty;
                        outFastModel = string.Empty;
                    }
                    else
                    {
                        outSmartModel = codexVal;
                        outFastModel = codexVal;
                    }
                    return;
                }
                if (IsClaudeModelChoice(baseSmart))
                {
                    outSmartModel = string.Empty;
                    outFastModel = string.Empty;
                    return;
                }
                outSmartModel = baseSmart;
                outFastModel = baseFast;
                return;
            }

            if (claudeTouched && !codexTouched)
            {
                outSmartModel = claudeVal;
                outFastModel = claudeVal;
                return;
            }

            if (codexTouched && !claudeTouched)
            {
                if (string.Equals(codexVal, "auto", StringComparison.OrdinalIgnoreCase))
                {
                    if (IsCodexModelChoice(baseSmart))
                    {
                        outSmartModel = string.Empty;
                        outFastModel = string.Empty;
                    }
                    else
                    {
                        outSmartModel = baseSmart;
                        outFastModel = baseFast;
                    }
                    return;
                }
                outSmartModel = codexVal;
                outFastModel = codexVal;
                return;
            }

            if (claudeTouched && codexTouched)
            {
                if (string.Equals(codexVal, "auto", StringComparison.OrdinalIgnoreCase))
                {
                    outSmartModel = claudeVal;
                    outFastModel = claudeVal;
                    return;
                }
                if (string.Equals(lastEditedBridge, CliBridgeProvider.BridgeCodex, StringComparison.OrdinalIgnoreCase))
                {
                    outSmartModel = codexVal;
                    outFastModel = codexVal;
                    return;
                }
                outSmartModel = claudeVal;
                outFastModel = claudeVal;
                return;
            }

            outSmartModel = baseSmart;
            outFastModel = baseFast;
        }

        private void SyncEffectivePreferredModelsToWorkingSettings()
        {
            if (_workingSettings == null) return;
            if (_claudeModelTouched)
            {
                _workingSettings.PreferredClaudeCliModel = string.IsNullOrWhiteSpace(_selectedClaudeModel)
                    ? string.Empty
                    : _selectedClaudeModel.Trim();
            }
            if (_codexModelTouched)
            {
                _workingSettings.PreferredCodexCliModel =
                    (string.IsNullOrWhiteSpace(_selectedCodexModel) ||
                     string.Equals(_selectedCodexModel.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
                        ? string.Empty
                        : _selectedCodexModel.Trim();
            }

            string strat = (_workingSettings.ActiveProviderStrategy ?? string.Empty).Trim().ToLowerInvariant();
            bool effectiveClaudeTouched = _claudeModelTouched ||
                (strat == CliBridgeProvider.BridgeClaude && !string.IsNullOrWhiteSpace(_workingSettings.PreferredClaudeCliModel));
            bool effectiveCodexTouched = _codexModelTouched ||
                (strat == CliBridgeProvider.BridgeCodex && !string.IsNullOrWhiteSpace(_workingSettings.PreferredCodexCliModel));

            string smart;
            string fast;
            ResolveEffectiveCliModelPrefs(
                _workingSettings.ActiveProviderStrategy,
                _selectedClaudeModel,
                effectiveClaudeTouched,
                _selectedCodexModel,
                effectiveCodexTouched,
                _lastEditedCliBridge,
                _baselineSmartModel,
                _baselineFastModel,
                out smart,
                out fast);
            _workingSettings.PreferredSmartModel = smart;
            _workingSettings.PreferredFastModel = fast;
        }

        internal static string FormatFailoverBannerNoticeForUi(string rawNotice)
        {
            if (string.IsNullOrWhiteSpace(rawNotice)) return string.Empty;
            string s = rawNotice.Trim();
            s = s.Replace(" — переключено на резервный ИИ · переключено на ", " → ");
            s = s.Replace(" - переключено на резервный ИИ · переключено на ", " → ");
            s = s.Replace(" · переключено на ", " → ");
            return s.Trim();
        }

        private void ApplyHeaderBrainPillStyle(bool isFailover, string tooltip)
        {
            if (_activeBrainPill != null)
            {
                _activeBrainPill.Background = StudioTokens.Brush(isFailover ? StudioTokens.AmberSurface : StudioTokens.RolePrimarySurface);
                _activeBrainPill.BorderBrush = StudioTokens.Brush(isFailover ? StudioTokens.AmberBorder : StudioTokens.EmeraldBorder);
                _activeBrainPill.ToolTip = string.IsNullOrWhiteSpace(tooltip) ? null : tooltip;
            }
            if (_activeBrainDot != null)
            {
                _activeBrainDot.Fill = StudioTokens.Brush(isFailover ? StudioTokens.AmberBright : StudioTokens.RolePrimaryInk);
            }
            if (_activeBrainBadgeText != null)
            {
                _activeBrainBadgeText.Foreground = StudioTokens.Brush(isFailover ? StudioTokens.AmberBright : StudioTokens.RolePrimaryInk);
            }
        }

        private void UpdateFailoverBanner(string noticeRu)
        {
            if (_failoverBanner == null || _failoverBannerText == null) return;
            string cleanNotice = FormatFailoverBannerNoticeForUi(noticeRu);
            if (string.IsNullOrWhiteSpace(cleanNotice))
            {
                _failoverBanner.Visibility = Visibility.Collapsed;
                _failoverBannerText.Text = string.Empty;
                return;
            }

            _failoverBannerText.Text = cleanNotice;
            _failoverBanner.Visibility = Visibility.Visible;
        }

        private void RefreshActiveBrainBadge()
        {
            if (_activeBrainBadgeText == null) return;
            if (_isQaSnapshotMode)
            {
                _activeBrainBadgeText.Text = "Gemini 3 Flash · Авто";
                ApplyHeaderBrainPillStyle(false, null);
                UpdateFailoverBanner(string.Empty);
                return;
            }

            string badge = string.Empty;
            string failoverNotice = string.Empty;
            try
            {
                badge = ProviderRouter.GetEffectiveActiveBrainBadgeText(_workingSettings, string.Empty);
            }
            catch
            {
                try { badge = ProviderRouter.GetActiveBrainBadgeText(_workingSettings); }
                catch { badge = "Авто"; }
            }

            try
            {
                failoverNotice = FormatFailoverBannerNoticeForUi(
                    ProviderRouter.GetActiveFailoverNoticeRu(_workingSettings, string.Empty));
            }
            catch
            {
                failoverNotice = string.Empty;
            }

            _activeBrainBadgeText.Text = string.IsNullOrWhiteSpace(badge) ? "Не настроен" : badge;
            bool hasFailover = !string.IsNullOrWhiteSpace(failoverNotice);
            ApplyHeaderBrainPillStyle(hasFailover, hasFailover ? failoverNotice : null);
            UpdateFailoverBanner(failoverNotice);
        }

        private void SetFooterStatus(string text)
        {
            if (_footerStatusText != null) _footerStatusText.Text = text ?? string.Empty;
        }

        // ---- Studio Forge v5.2 Flat Hairline Control Builders (>= 12.0 DIP Floor) ----

        private static Border CreateSectionCard(string headerTitle, double bottomMargin)
        {
            var stack = new StackPanel { Orientation = Orientation.Vertical };
            if (!string.IsNullOrEmpty(headerTitle))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = headerTitle,
                    FontFamily = StudioTokens.UiFont,
                    FontSize = 15.0,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                    Margin = new Thickness(0, 0, 0, 10)
                });
            }

            return new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = StudioTokens.Brush(StudioTokens.AppSurfaceBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderHairline),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 14, 16, 14),
                Margin = new Thickness(0, 0, 0, bottomMargin),
                Child = stack
            };
        }

        private static UIElement WrapField(string label, UIElement control)
        {
            var stack = new StackPanel { Orientation = Orientation.Vertical };
            stack.Children.Add(new TextBlock
            {
                Text = label ?? string.Empty,
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkMuted),
                Margin = new Thickness(0, 0, 0, 5)
            });
            stack.Children.Add(control);
            return stack;
        }

        private static TextBox CreateDarkTextBox(string tooltipHint)
        {
            return new TextBox
            {
                Height = 34.0,
                Background = StudioTokens.Brush(StudioTokens.AppCanvasBg),
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                CaretBrush = StudioTokens.Brush(StudioTokens.RolePrimaryInk),
                SelectionBrush = StudioTokens.Brush(StudioTokens.SelectionEmerald),
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderControl),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 0, 10, 0),
                FontFamily = StudioTokens.UiFont,
                FontSize = 13.0,
                VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = tooltipHint,
                Template = BuildRoundedInputTemplate(typeof(TextBox))
            };
        }

        private static TextBox CreateDarkMultilineTextBox(double height, string tooltipHint)
        {
            var tb = new TextBox
            {
                Height = height,
                Background = StudioTokens.Brush(StudioTokens.AppCanvasBg),
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                CaretBrush = StudioTokens.Brush(StudioTokens.RolePrimaryInk),
                SelectionBrush = StudioTokens.Brush(StudioTokens.SelectionEmerald),
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderControl),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 8, 10, 8),
                FontFamily = StudioTokens.UiFont,
                FontSize = 13.0,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalContentAlignment = VerticalAlignment.Top,
                ToolTip = tooltipHint,
                Template = BuildRoundedMultilineInputTemplate()
            };
            tb.Resources.Add(typeof(ScrollBar), BuildDarkScrollBarStyle());
            return tb;
        }

        private static UIElement WrapMultilineTextBoxWithWatermark(TextBox textBox, string placeholder)
        {
            var host = new Grid();
            host.Children.Add(textBox);

            var hint = new TextBlock
            {
                Text = placeholder ?? string.Empty,
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                LineHeight = 18.0,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkMuted),
                Opacity = 0.72,
                Margin = new Thickness(12, 9, 12, 8),
                VerticalAlignment = VerticalAlignment.Top,
                TextWrapping = TextWrapping.Wrap,
                IsHitTestVisible = false,
                Visibility = string.IsNullOrEmpty(textBox.Text) ? Visibility.Visible : Visibility.Collapsed
            };
            textBox.TextChanged += delegate
            {
                hint.Visibility = string.IsNullOrEmpty(textBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            };
            host.Children.Add(hint);
            return host;
        }

        private static ControlTemplate BuildRoundedMultilineInputTemplate()
        {
            var ct = new ControlTemplate(typeof(TextBox));
            var bd = new FrameworkElementFactory(typeof(Border), "InputBd");
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            bd.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
            host.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Stretch);
            host.SetValue(Control.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            bd.AppendChild(host);

            ct.VisualTree = bd;

            var focusTrigger = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            focusTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.FocusRing), "InputBd"));
            ct.Triggers.Add(focusTrigger);

            ct.Seal();
            return ct;
        }

        private static PasswordBox CreateDarkPasswordBox()
        {
            return new PasswordBox
            {
                Height = 34.0,
                Background = StudioTokens.Brush(StudioTokens.AppCanvasBg),
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                CaretBrush = StudioTokens.Brush(StudioTokens.RolePrimaryInk),
                SelectionBrush = StudioTokens.Brush(StudioTokens.SelectionEmerald),
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderControl),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 0, 10, 0),
                FontFamily = StudioTokens.MonoFont,
                FontSize = 13.0,
                VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = "Секретное поле (шифруется в локальном сейфе Windows)",
                Template = BuildRoundedInputTemplate(typeof(PasswordBox))
            };
        }

        private static UIElement WrapTextBoxWithWatermark(TextBox textBox, string placeholder)
        {
            var host = new Grid();
            host.Children.Add(textBox);

            var hint = new TextBlock
            {
                Text = placeholder ?? string.Empty,
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkMuted),
                Opacity = 0.72,
                Margin = new Thickness(12, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false,
                Visibility = string.IsNullOrEmpty(textBox.Text) ? Visibility.Visible : Visibility.Collapsed
            };
            textBox.TextChanged += delegate
            {
                hint.Visibility = string.IsNullOrEmpty(textBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            };
            host.Children.Add(hint);
            return host;
        }

        private static UIElement WrapPasswordBoxWithWatermark(PasswordBox passwordBox, string placeholder)
        {
            var host = new Grid();
            host.Children.Add(passwordBox);

            var hint = new TextBlock
            {
                Text = placeholder ?? string.Empty,
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkMuted),
                Opacity = 0.72,
                Margin = new Thickness(12, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false,
                Visibility = string.IsNullOrEmpty(passwordBox.Password) ? Visibility.Visible : Visibility.Collapsed
            };
            passwordBox.PasswordChanged += delegate
            {
                hint.Visibility = string.IsNullOrEmpty(passwordBox.Password) ? Visibility.Visible : Visibility.Collapsed;
            };
            host.Children.Add(hint);
            return host;
        }

        private static ControlTemplate BuildRoundedInputTemplate(Type targetType)
        {
            var ct = new ControlTemplate(targetType);
            var bd = new FrameworkElementFactory(typeof(Border), "InputBd");
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            bd.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
            host.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            host.SetValue(Control.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
            host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
            bd.AppendChild(host);

            ct.VisualTree = bd;

            var focusTrigger = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            focusTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.FocusRing), "InputBd"));
            ct.Triggers.Add(focusTrigger);

            ct.Seal();
            return ct;
        }

        private static CheckBox CreateDarkCheckBox(string label, bool isChecked)
        {
            return new CheckBox
            {
                Content = label ?? string.Empty,
                IsChecked = isChecked,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                FontFamily = StudioTokens.UiFont,
                FontSize = 13.0,
                Cursor = Cursors.Hand,
                VerticalContentAlignment = VerticalAlignment.Center,
                Template = BuildDarkCheckBoxTemplate()
            };
        }

        private static ControlTemplate BuildDarkCheckBoxTemplate()
        {
            var ct = new ControlTemplate(typeof(CheckBox));

            var panel = new FrameworkElementFactory(typeof(StackPanel));
            panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            panel.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

            var box = new FrameworkElementFactory(typeof(Border), "CheckBoxOuter");
            box.SetValue(FrameworkElement.WidthProperty, 17.0);
            box.SetValue(FrameworkElement.HeightProperty, 17.0);
            box.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            box.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            box.SetValue(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.AppCanvasBg));
            box.SetValue(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.AppBorderControl));
            box.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 9, 0));
            box.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

            var mark = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path), "CheckMark");
            mark.SetValue(System.Windows.Shapes.Path.DataProperty, StudioTokens.CheckIconGeometry);
            mark.SetValue(System.Windows.Shapes.Shape.StrokeProperty, StudioTokens.Brush(StudioTokens.EmeraldInkDark));
            mark.SetValue(System.Windows.Shapes.Shape.StrokeThicknessProperty, 2.0);
            mark.SetValue(System.Windows.Shapes.Shape.StrokeStartLineCapProperty, PenLineCap.Round);
            mark.SetValue(System.Windows.Shapes.Shape.StrokeEndLineCapProperty, PenLineCap.Round);
            mark.SetValue(FrameworkElement.WidthProperty, 12.0);
            mark.SetValue(FrameworkElement.HeightProperty, 12.0);
            mark.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            box.AppendChild(mark);
            panel.AppendChild(box);

            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            panel.AppendChild(content);

            ct.VisualTree = panel;

            var checkedTrigger = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
            checkedTrigger.Setters.Add(new Setter(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.EmeraldFill), "CheckBoxOuter"));
            checkedTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.EmeraldBright), "CheckBoxOuter"));
            checkedTrigger.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "CheckMark"));
            ct.Triggers.Add(checkedTrigger);

            var focusTrigger = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            focusTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.FocusRing), "CheckBoxOuter"));
            ct.Triggers.Add(focusTrigger);

            ct.Seal();
            return ct;
        }

        private static ComboBox CreateDarkComboBox()
        {
            return new ComboBox
            {
                Height = 34.0,
                Foreground = StudioTokens.Brush(StudioTokens.AppInkPrimary),
                Background = StudioTokens.Brush(StudioTokens.AppCanvasBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderControl),
                BorderThickness = new Thickness(1),
                FontFamily = StudioTokens.UiFont,
                FontSize = 13.0,
                Cursor = Cursors.Hand,
                Template = BuildDarkComboBoxTemplate(),
                ItemContainerStyle = BuildDarkComboBoxItemStyle()
            };
        }

        private static ControlTemplate BuildDarkComboBoxTemplate()
        {
            var ct = new ControlTemplate(typeof(ComboBox));
            var root = new FrameworkElementFactory(typeof(Grid));

            var toggle = new FrameworkElementFactory(typeof(ToggleButton), "ToggleButton");
            toggle.SetValue(ToggleButton.FocusableProperty, false);
            toggle.SetValue(ToggleButton.ClickModeProperty, ClickMode.Press);
            toggle.SetValue(Control.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            toggle.SetBinding(
                ToggleButton.IsCheckedProperty,
                new System.Windows.Data.Binding("IsDropDownOpen")
                {
                    RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent),
                    Mode = System.Windows.Data.BindingMode.TwoWay
                });
            toggle.SetValue(Control.TemplateProperty, BuildDarkComboToggleTemplate());
            root.AppendChild(toggle);

            var contentSite = new FrameworkElementFactory(typeof(ContentPresenter), "ContentSite");
            contentSite.SetValue(UIElement.IsHitTestVisibleProperty, false);
            contentSite.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(ComboBox.SelectionBoxItemProperty));
            contentSite.SetValue(ContentPresenter.ContentTemplateProperty, new TemplateBindingExtension(ComboBox.SelectionBoxItemTemplateProperty));
            contentSite.SetValue(FrameworkElement.MarginProperty, new Thickness(10, 0, 28, 0));
            contentSite.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            contentSite.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            root.AppendChild(contentSite);

            var popup = new FrameworkElementFactory(typeof(Popup), "Popup");
            popup.SetValue(Popup.PlacementProperty, PlacementMode.Bottom);
            popup.SetValue(Popup.IsOpenProperty, new TemplateBindingExtension(ComboBox.IsDropDownOpenProperty));
            popup.SetValue(Popup.AllowsTransparencyProperty, true);
            popup.SetValue(Popup.FocusableProperty, false);
            popup.SetValue(Popup.PopupAnimationProperty, PopupAnimation.Fade);

            var dropBorder = new FrameworkElementFactory(typeof(Border));
            dropBorder.SetValue(FrameworkElement.MinWidthProperty, new TemplateBindingExtension(FrameworkElement.ActualWidthProperty));
            dropBorder.SetValue(FrameworkElement.MaxHeightProperty, 240.0);
            dropBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            dropBorder.SetValue(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.AppSidebarBg));
            dropBorder.SetValue(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.AppBorderControl));
            dropBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            dropBorder.SetValue(Border.PaddingProperty, new Thickness(4));
            dropBorder.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 4, 0, 0));

            var sv = new FrameworkElementFactory(typeof(ScrollViewer));
            sv.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            var items = new FrameworkElementFactory(typeof(StackPanel));
            items.SetValue(Panel.IsItemsHostProperty, true);
            sv.AppendChild(items);
            dropBorder.AppendChild(sv);
            popup.AppendChild(dropBorder);
            root.AppendChild(popup);

            ct.VisualTree = root;

            var focusTrigger = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            focusTrigger.Setters.Add(new Setter(Control.BorderBrushProperty, StudioTokens.Brush(StudioTokens.FocusRing), "ToggleButton"));
            ct.Triggers.Add(focusTrigger);

            ct.Seal();
            return ct;
        }

        private static ControlTemplate BuildDarkComboToggleTemplate()
        {
            var ct = new ControlTemplate(typeof(ToggleButton));
            var border = new FrameworkElementFactory(typeof(Border), "ComboBorder");
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            border.SetValue(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.AppCanvasBg));
            border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            border.SetValue(Border.BorderThicknessProperty, new Thickness(1));

            var chevron = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
            chevron.SetValue(System.Windows.Shapes.Path.DataProperty, StudioTokens.ChevronDownSmallGeometry);
            chevron.SetValue(System.Windows.Shapes.Shape.StrokeProperty, StudioTokens.Brush(StudioTokens.AppInkSecondary));
            chevron.SetValue(System.Windows.Shapes.Shape.StrokeThicknessProperty, 1.5);
            chevron.SetValue(FrameworkElement.WidthProperty, 10.0);
            chevron.SetValue(FrameworkElement.HeightProperty, 10.0);
            chevron.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
            chevron.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            chevron.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 10, 0));
            border.AppendChild(chevron);

            ct.VisualTree = border;

            var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.AppBorderControlHover), "ComboBorder"));
            ct.Triggers.Add(hoverTrigger);

            var toggleFocusTrigger = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            toggleFocusTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.FocusRing), "ComboBorder"));
            ct.Triggers.Add(toggleFocusTrigger);

            ct.Seal();
            return ct;
        }

        private static Style BuildDarkComboBoxItemStyle()
        {
            var style = new Style(typeof(ComboBoxItem));
            style.Setters.Add(new Setter(Control.ForegroundProperty, StudioTokens.Brush(StudioTokens.AppInkPrimary)));
            style.Setters.Add(new Setter(Control.FontSizeProperty, 13.0));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(9, 7, 9, 7)));
            style.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));

            var ct = new ControlTemplate(typeof(ComboBoxItem));
            var bd = new FrameworkElementFactory(typeof(Border), "ItemBd");
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));

            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            bd.AppendChild(cp);
            ct.VisualTree = bd;

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.AppSurfaceHover), "ItemBd"));
            ct.Triggers.Add(hover);

            var sel = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            sel.Setters.Add(new Setter(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.RolePrimarySurface), "ItemBd"));
            sel.Setters.Add(new Setter(Control.ForegroundProperty, StudioTokens.Brush(StudioTokens.RolePrimaryInk)));
            ct.Triggers.Add(sel);

            ct.Seal();
            style.Setters.Add(new Setter(Control.TemplateProperty, ct));
            return style;
        }

        private sealed class DarkThinScrollTrack : Track
        {
            public DarkThinScrollTrack()
            {
                IsDirectionReversed = true;
                var repeatCt = new ControlTemplate(typeof(RepeatButton));
                var bg = new FrameworkElementFactory(typeof(Border));
                bg.SetValue(Border.BackgroundProperty, Brushes.Transparent);
                repeatCt.VisualTree = bg;
                repeatCt.Seal();

                var thumbCt = new ControlTemplate(typeof(Thumb));
                var pill = new FrameworkElementFactory(typeof(Border), "ThumbPill");
                pill.SetValue(FrameworkElement.WidthProperty, 5.0);
                pill.SetValue(Border.CornerRadiusProperty, new CornerRadius(2.5));
                pill.SetValue(FrameworkElement.MarginProperty, new Thickness(1, 2, 1, 2));
                pill.SetValue(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.ScrollThumbBg));
                thumbCt.VisualTree = pill;
                var hoverTr = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                hoverTr.Setters.Add(new Setter(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.ScrollThumbHover), "ThumbPill"));
                thumbCt.Triggers.Add(hoverTr);
                thumbCt.Seal();

                DecreaseRepeatButton = new RepeatButton { Command = ScrollBar.PageUpCommand, Focusable = false, Template = repeatCt };
                IncreaseRepeatButton = new RepeatButton { Command = ScrollBar.PageDownCommand, Focusable = false, Template = repeatCt };
                Thumb = new Thumb { Focusable = false, Template = thumbCt };
            }
        }

        private static Style BuildDarkScrollBarStyle()
        {
            var style = new Style(typeof(ScrollBar));
            style.Setters.Add(new Setter(FrameworkElement.WidthProperty, 8.0));
            style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));

            var ct = new ControlTemplate(typeof(ScrollBar));
            var grid = new FrameworkElementFactory(typeof(Grid));
            var track = new FrameworkElementFactory(typeof(DarkThinScrollTrack), "PART_Track");
            grid.AppendChild(track);
            ct.VisualTree = grid;
            ct.Seal();

            style.Setters.Add(new Setter(Control.TemplateProperty, ct));
            return style;
        }

        private static ListView CreateDarkKbListView()
        {
            ListView lv = CreateDarkKeyListView();
            lv.Padding = new Thickness(0);

            VirtualizingPanel.SetIsVirtualizing(lv, true);
            VirtualizingPanel.SetVirtualizationMode(lv, VirtualizationMode.Recycling);
            ScrollViewer.SetCanContentScroll(lv, true);
            lv.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));

            // Flat hairline rows (ZERO boxed-cards-inside-a-card soup!)
            var itemStyle = new Style(typeof(ListViewItem));
            itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            itemStyle.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));
            itemStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 44.0));
            itemStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0)));

            var ct = new ControlTemplate(typeof(ListViewItem));
            var bd = new FrameworkElementFactory(typeof(Border), "RowBd");
            bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            bd.SetValue(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.AppBorderHairline));
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 1));
            bd.SetValue(Border.PaddingProperty, new Thickness(10, 4, 10, 4));

            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            ct.VisualTree = bd;

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.AppSurfaceHover), "RowBd"));
            ct.Triggers.Add(hover);

            var sel = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            sel.Setters.Add(new Setter(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.RolePrimarySurface), "RowBd"));
            ct.Triggers.Add(sel);

            ct.Seal();
            itemStyle.Setters.Add(new Setter(Control.TemplateProperty, ct));
            lv.ItemContainerStyle = itemStyle;
            return lv;
        }

        private static ListView CreateDarkKeyListView()
        {
            var lv = new ListView
            {
                Background = StudioTokens.Brush(StudioTokens.AppCanvasBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.AppBorderHairline),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(0),
                SelectionMode = SelectionMode.Single,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            lv.Resources.Add(typeof(ScrollBar), BuildDarkScrollBarStyle());
            ScrollViewer.SetHorizontalScrollBarVisibility(lv, ScrollBarVisibility.Disabled);
            VirtualizingPanel.SetIsVirtualizing(lv, true);
            VirtualizingPanel.SetVirtualizationMode(lv, VirtualizationMode.Recycling);

            var listCt = new ControlTemplate(typeof(ListView));
            var listBd = new FrameworkElementFactory(typeof(Border));
            listBd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            listBd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            listBd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            listBd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            listBd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            listBd.SetValue(UIElement.ClipToBoundsProperty, true);
            var sv = new FrameworkElementFactory(typeof(ScrollViewer));
            sv.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            sv.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            sv.SetValue(ScrollViewer.CanContentScrollProperty, true);
            var ip = new FrameworkElementFactory(typeof(ItemsPresenter));
            sv.AppendChild(ip);
            listBd.AppendChild(sv);
            listCt.VisualTree = listBd;
            listCt.Seal();
            lv.Template = listCt;

            var itemStyle = new Style(typeof(ListViewItem));
            itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            itemStyle.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));
            itemStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 42.0));
            itemStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0)));

            var ct = new ControlTemplate(typeof(ListViewItem));
            var bd = new FrameworkElementFactory(typeof(Border), "RowBd");
            bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            bd.SetValue(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.AppBorderHairline));
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 1));
            bd.SetValue(Border.PaddingProperty, new Thickness(10, 4, 10, 4));

            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            ct.VisualTree = bd;

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.AppSurfaceHover), "RowBd"));
            ct.Triggers.Add(hover);

            var sel = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            sel.Setters.Add(new Setter(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.RolePrimarySurface), "RowBd"));
            ct.Triggers.Add(sel);

            ct.Seal();
            itemStyle.Setters.Add(new Setter(Control.TemplateProperty, ct));
            lv.ItemContainerStyle = itemStyle;
            return lv;
        }

        private sealed class DarkSliderTrack : Track
        {
            public DarkSliderTrack()
            {
                var thumbCt = new ControlTemplate(typeof(Thumb));
                var ell = new FrameworkElementFactory(typeof(System.Windows.Shapes.Ellipse));
                ell.SetValue(System.Windows.Shapes.Shape.FillProperty, StudioTokens.Brush(StudioTokens.EmeraldFill));
                ell.SetValue(System.Windows.Shapes.Shape.StrokeProperty, StudioTokens.Brush(StudioTokens.EmeraldBright));
                ell.SetValue(System.Windows.Shapes.Shape.StrokeThicknessProperty, 1.5);
                thumbCt.VisualTree = ell;
                thumbCt.Seal();

                var repeatCt = new ControlTemplate(typeof(RepeatButton));
                var bg = new FrameworkElementFactory(typeof(Border));
                bg.SetValue(Border.BackgroundProperty, Brushes.Transparent);
                repeatCt.VisualTree = bg;
                repeatCt.Seal();

                Thumb = new Thumb
                {
                    Width = 16.0,
                    Height = 16.0,
                    Cursor = Cursors.Hand,
                    Focusable = false,
                    Template = thumbCt
                };
                DecreaseRepeatButton = new RepeatButton { Command = Slider.DecreaseLarge, Focusable = false, Template = repeatCt };
                IncreaseRepeatButton = new RepeatButton { Command = Slider.IncreaseLarge, Focusable = false, Template = repeatCt };
            }
        }

        private static Style BuildDarkSliderStyle()
        {
            var style = new Style(typeof(Slider));
            var ct = new ControlTemplate(typeof(Slider));

            var root = new FrameworkElementFactory(typeof(Grid));
            root.SetValue(FrameworkElement.HeightProperty, 24.0);

            var rail = new FrameworkElementFactory(typeof(Border));
            rail.SetValue(FrameworkElement.HeightProperty, 4.0);
            rail.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
            rail.SetValue(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.AppCanvasBg));
            rail.SetValue(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.AppBorderControl));
            rail.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            rail.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            root.AppendChild(rail);

            var track = new FrameworkElementFactory(typeof(DarkSliderTrack), "PART_Track");
            root.AppendChild(track);

            ct.VisualTree = root;
            ct.Seal();
            style.Setters.Add(new Setter(Control.TemplateProperty, ct));
            return style;
        }

        private static void SelectComboByValue(ComboBox combo, string value)
        {
            if (combo == null || combo.Items.Count == 0) return;
            string target = (value ?? string.Empty).Trim();
            for (int i = 0; i < combo.Items.Count; i++)
            {
                var opt = combo.Items[i] as OptionItem;
                if (opt != null && string.Equals(opt.Value, target, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
            combo.SelectedIndex = 0;
        }

        private static Color ResolveProviderAccent(string provider)
        {
            string p = (provider ?? string.Empty).Trim().ToLowerInvariant();
            if (p == ProviderVault.ProviderGemini) return StudioTokens.RolePrimaryInk;
            if (p == ProviderVault.ProviderOpenAi) return StudioTokens.RoleTelegramInk;
            if (p == ProviderVault.ProviderAnthropic) return StudioTokens.AmberBright;
            if (p == ProviderVault.ProviderOpenRouter) return StudioTokens.WakeTealBright;
            return StudioTokens.AppInkSecondary;
        }

        private static string FormatProviderShortName(string provider)
        {
            string p = (provider ?? string.Empty).Trim().ToLowerInvariant();
            if (p == ProviderVault.ProviderGemini) return "Gemini";
            if (p == ProviderVault.ProviderOpenAi) return "OpenAI";
            if (p == ProviderVault.ProviderAnthropic) return "Claude";
            if (p == ProviderVault.ProviderOpenRouter) return "OpenRouter";
            if (p == ProviderVault.ProviderCustom) return "Свой";
            return string.IsNullOrEmpty(p) ? "AI" : p;
        }

        private static string MaskKeyFallback(string rawKey)
        {
            if (string.IsNullOrWhiteSpace(rawKey)) return string.Empty;
            string s = rawKey.Trim();
            if (s.Length <= 8) return "••••";
            return s.Substring(0, 4) + "••••" + s.Substring(s.Length - 4);
        }

        private static ProviderKeyEntry CloneEntry(ProviderKeyEntry src)
        {
            if (src == null) return new ProviderKeyEntry();
            return new ProviderKeyEntry
            {
                Id = src.Id,
                Provider = src.Provider,
                Label = src.Label,
                ApiKey = src.ApiKey,
                BaseUrl = src.BaseUrl,
                ModelOverride = src.ModelOverride,
                Enabled = src.Enabled,
                Priority = src.Priority,
                DetectedTier = src.DetectedTier,
                AllowLocalLoopback = src.AllowLocalLoopback
            };
        }

        private static UserSettings CloneSettings(UserSettings src)
        {
            var dst = new UserSettings();
            if (src == null)
            {
                dst.Normalize();
                return dst;
            }

            dst.SettingsVersion = src.SettingsVersion;
            dst.OnboardingSeen = src.OnboardingSeen;
            dst.LocalAsrMode = src.LocalAsrMode;
            dst.LocalPythonPath = src.LocalPythonPath;
            dst.AnchorPreset = src.AnchorPreset;
            dst.CustomLeft = src.CustomLeft;
            dst.CustomTop = src.CustomTop;
            dst.CompactMode = src.CompactMode;
            dst.ListeningMode = src.ListeningMode;
            dst.ModelTier = src.ModelTier;
            dst.SoundCuesEnabled = src.SoundCuesEnabled;
            dst.ClickThroughIdle = src.ClickThroughIdle;
            dst.ExcludeFromCapture = src.ExcludeFromCapture;
            dst.HotkeyMods = src.HotkeyMods;
            dst.HotkeyVk = src.HotkeyVk;
            dst.TypeHotkeyMods = src.TypeHotkeyMods;
            dst.TypeHotkeyVk = src.TypeHotkeyVk;
            dst.AnswerAutoHideSec = src.AnswerAutoHideSec;
            dst.DialogTimeoutSec = src.DialogTimeoutSec;
            dst.EnableLiveStreaming = src.EnableLiveStreaming;
            dst.EnableScreenOverlay = src.EnableScreenOverlay;
            dst.EnableLiveBrainWs = src.EnableLiveBrainWs;

            dst.ActiveProviderStrategy = src.ActiveProviderStrategy;
            dst.EnableClaudeCliBridge = src.EnableClaudeCliBridge;
            dst.EnableCodexCliBridge = src.EnableCodexCliBridge;
            dst.EnableAutoUpdateCheck = src.EnableAutoUpdateCheck;
            dst.UpdateManifestUrl = src.UpdateManifestUrl;
            dst.GitHubRepoSlug = src.GitHubRepoSlug;
            dst.PreferredSmartModel = src.PreferredSmartModel;
            dst.PreferredFastModel = src.PreferredFastModel;
            dst.PreferredClaudeCliModel = src.PreferredClaudeCliModel;
            dst.PreferredCodexCliModel = src.PreferredCodexCliModel;
            dst.EnablePersonalKnowledgeBase = src.EnablePersonalKnowledgeBase;
            dst.EnableSpeculativeLiveCapture = src.EnableSpeculativeLiveCapture;
            dst.EnableFastPathWindowFocus = src.EnableFastPathWindowFocus;

            dst.Normalize();
            return dst;
        }

        private static int ClampInt(int v, int min, int max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }
    }
}
