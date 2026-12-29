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
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DeskDiveTray
{
    internal sealed class SettingsModalWindow : Window
    {
        private const double WindowWidthDip = 980.0;
        private const double WindowHeightDip = 716.0;
        private const int QaWidthPx = 1024;
        private const int QaHeightPx = 748;

        private const int TabCount = 5;
        private const int TabIdxAi = 0;
        private const int TabIdxCli = 1;
        private const int TabIdxVoice = 2;
        private const int TabIdxKb = 3;
        private const int TabIdxUpdates = 4;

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
                CornerRadius = new CornerRadius(6);
                BorderThickness = new Thickness(1);
                Padding = new Thickness(9, 4, 9, 4);
                Margin = new Thickness(0, 0, 5, 0);
                Cursor = Cursors.Hand;
                Focusable = true;
                FocusVisualStyle = null;
                SnapsToDevicePixels = true;

                _label = new TextBlock
                {
                    Text = text ?? string.Empty,
                    FontFamily = StudioTokens.UiFont,
                    FontSize = 11.0,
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
                    Background = StudioTokens.Brush(StudioTokens.EmeraldSurface);
                    BorderBrush = IsKeyboardFocused
                        ? StudioTokens.Brush(StudioTokens.FocusRing)
                        : StudioTokens.Brush(StudioTokens.EmeraldBorder);
                    BorderThickness = IsKeyboardFocused ? new Thickness(2) : new Thickness(1);
                    _label.Foreground = StudioTokens.Brush(StudioTokens.EmeraldBright);
                    _label.FontWeight = FontWeights.SemiBold;
                }
                else
                {
                    Background = IsMouseOver
                        ? StudioTokens.Brush(StudioTokens.ElevatedHover)
                        : StudioTokens.Brush(StudioTokens.ConfirmCodeBg);
                    BorderBrush = IsKeyboardFocused
                        ? StudioTokens.Brush(StudioTokens.FocusRing)
                        : (IsMouseOver
                            ? StudioTokens.Brush(StudioTokens.BorderTranslucentHover)
                            : StudioTokens.Brush(StudioTokens.BorderTranslucent));
                    BorderThickness = IsKeyboardFocused ? new Thickness(2) : new Thickness(1);
                    _label.Foreground = StudioTokens.Brush(StudioTokens.InkSecondary);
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
                CornerRadius = new CornerRadius(7);
                BorderThickness = new Thickness(1);
                Padding = new Thickness(12, 6, 12, 6);
                MinHeight = 30.0;
                Cursor = Cursors.Hand;
                Focusable = true;
                FocusVisualStyle = null;
                SnapsToDevicePixels = true;
                UseLayoutRounding = true;

                _textBlock = new TextBlock
                {
                    Text = text ?? string.Empty,
                    FontFamily = StudioTokens.UiFont,
                    FontSize = 12.0,
                    FontWeight = isPrimary ? FontWeights.SemiBold : FontWeights.Medium,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Child = _textBlock;

                if (isPrimary)
                {
                    _normalBg = StudioTokens.Brush(StudioTokens.EmeraldFill);
                    _hoverBg = StudioTokens.Brush(StudioTokens.EmeraldHover);
                    _pressedBg = StudioTokens.Brush(StudioTokens.EmeraldFill);
                    _normalBorder = StudioTokens.Brush(StudioTokens.EmeraldBright);
                    _hoverBorder = StudioTokens.Brush(StudioTokens.EmeraldBright);
                    _textBlock.Foreground = StudioTokens.Brush(StudioTokens.EmeraldInkDark);
                }
                else if (isDanger)
                {
                    _normalBg = StudioTokens.Brush(StudioTokens.CoralSurface);
                    _hoverBg = StudioTokens.Brush(StudioTokens.CoralSurfaceHover);
                    _pressedBg = StudioTokens.Brush(StudioTokens.CoralSurface);
                    _normalBorder = StudioTokens.Brush(StudioTokens.CoralBorder);
                    _hoverBorder = StudioTokens.Brush(StudioTokens.CoralBright);
                    _textBlock.Foreground = StudioTokens.Brush(StudioTokens.CoralBright);
                }
                else
                {
                    _normalBg = StudioTokens.Brush(StudioTokens.ElevatedBg);
                    _hoverBg = StudioTokens.Brush(StudioTokens.ElevatedHover);
                    _pressedBg = StudioTokens.Brush(StudioTokens.PressedBg);
                    _normalBorder = StudioTokens.Brush(StudioTokens.BorderTranslucent);
                    _hoverBorder = StudioTokens.Brush(StudioTokens.BorderTranslucentHover);
                    _textBlock.Foreground = StudioTokens.Brush(StudioTokens.InkPrimary);
                }

                ApplyVisual();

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

                if (_isPressed)
                {
                    Background = _pressedBg;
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
                    BorderBrush = (IsMouseOver || _isPressed) ? _hoverBorder : _normalBorder;
                }
            }
        }

        private sealed class NavTabButton : Border
        {
            private readonly System.Windows.Shapes.Ellipse _dot;
            private readonly TextBlock _titleText;
            private readonly TextBlock _badgeText;
            private bool _active;

            public event Action Selected;

            public NavTabButton(string title, string initialBadge)
            {
                CornerRadius = new CornerRadius(8);
                BorderThickness = new Thickness(1);
                Padding = new Thickness(12, 9, 10, 9);
                Margin = new Thickness(0, 0, 0, 5);
                Cursor = Cursors.Hand;
                Focusable = true;
                FocusVisualStyle = null;
                SnapsToDevicePixels = true;

                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                _dot = new System.Windows.Shapes.Ellipse
                {
                    Width = 7.0,
                    Height = 7.0,
                    Margin = new Thickness(0, 0, 9, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(_dot, 0);
                row.Children.Add(_dot);

                _titleText = new TextBlock
                {
                    Text = title ?? string.Empty,
                    FontFamily = StudioTokens.UiFont,
                    FontSize = 12.5,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(_titleText, 1);
                row.Children.Add(_titleText);

                _badgeText = new TextBlock
                {
                    Text = initialBadge ?? string.Empty,
                    FontFamily = StudioTokens.MonoFont,
                    FontSize = 10.5,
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
                    Background = StudioTokens.Brush(StudioTokens.EmeraldSurface);
                    BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder);
                    _dot.Fill = StudioTokens.Brush(StudioTokens.EmeraldBright);
                    _titleText.Foreground = StudioTokens.Brush(StudioTokens.InkPrimary);
                    _titleText.FontWeight = FontWeights.SemiBold;
                    _badgeText.Foreground = StudioTokens.Brush(StudioTokens.EmeraldBright);
                }
                else
                {
                    Background = IsMouseOver
                        ? StudioTokens.Brush(StudioTokens.ElevatedBg)
                        : Brushes.Transparent;
                    BorderBrush = IsMouseOver
                        ? StudioTokens.Brush(StudioTokens.BorderTranslucent)
                        : Brushes.Transparent;
                    _dot.Fill = StudioTokens.Brush(StudioTokens.SlateDotMuted);
                    _titleText.Foreground = StudioTokens.Brush(StudioTokens.InkSecondary);
                    _titleText.FontWeight = FontWeights.Medium;
                    _badgeText.Foreground = StudioTokens.Brush(StudioTokens.InkMuted);
                }
            }
        }

        private readonly UserSettings _workingSettings;
        private readonly bool _isQaSnapshotMode;
        private readonly List<ProviderKeyEntry> _entries = new List<ProviderKeyEntry>();
        private CancellationTokenSource _liveOpCts;
        private bool _cliProbedOnce;
        private bool _claudeLoggedIn;
        private bool _codexLoggedIn;
        private bool _isClosed;
        private UpdateManifestInfo _pendingUpdate;
        private string _baselineSmartModel;
        private string _baselineFastModel;
        private string _selectedClaudeModel;
        private string _selectedCodexModel;
        private bool _claudeModelTouched;
        private bool _codexModelTouched;
        private string _lastEditedCliBridge;

        // Shared header/rail/footer elements
        private readonly NavTabButton[] _navButtons = new NavTabButton[TabCount];
        private readonly UIElement[] _tabPages = new UIElement[TabCount];
        private Border _activeBrainPill;
        private System.Windows.Shapes.Ellipse _activeBrainDot;
        private TextBlock _activeBrainBadgeText;
        private Border _failoverBanner;
        private TextBlock _failoverBannerText;
        private TextBlock _footerStatusText;
        private System.Windows.Shapes.Ellipse _railClaudeDot;
        private TextBlock _railClaudeState;
        private System.Windows.Shapes.Ellipse _railCodexDot;
        private TextBlock _railCodexState;

        // Tab 1: AI & Keys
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

        // Tab 2: CLI Subscriptions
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

        // Tab 3: Voice & Screen
        private ComboBox _listeningModeCombo;
        private Slider _dialogTimeoutSlider;
        private TextBlock _dialogTimeoutValueText;
        private CheckBox _windowsAutoStartCheck;
        private bool _suppressAutoStartToggle;

        // Tab 4 (index 3): Profile & Personal Knowledge Base
        private PersonalKbDocument _kbCachedDoc;
        private string _kbActiveCategoryFilter = "all";
        private readonly Dictionary<string, KbFilterPillButton> _kbFilterButtons =
            new Dictionary<string, KbFilterPillButton>(StringComparer.OrdinalIgnoreCase);
        private TextBox _kbPromptBox;
        private TextBox _kbSearchBox;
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
        private TextBox _kbAccAliasBox;
        private TextBox _kbAccServicesBox;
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
        private int _kbMicPausedFlag;
        private readonly object _kbDictationQueueLock = new object();
        private readonly Queue<byte[]> _kbDictationPendingWavs = new Queue<byte[]>();
        private bool _kbDictationDrainRunning;
        private bool _kbDictationStopFinalized;
        private int _kbDictationAppendedCount;
        private bool _kbDictationUsedCloud;
        private bool _kbDictationUsedLocal;

        // Tab 5 (index 4): Updates
        private TextBox _manifestUrlBox;
        private Border _updateStatusCard;
        private TextBlock _updateStatusTitle;
        private TextBlock _updateStatusDetail;
        private Border _updateProgressTrack;
        private Border _updateProgressFill;
        private SettingsPillButton _checkUpdateBtn;
        private SettingsPillButton _installUpdateBtn;

        public event Action<UserSettings> SettingsApplied;
        public event Action<bool> MicPauseRequested;
        public Func<byte[], CancellationToken, string> LocalOfflineTranscriber;

        public SettingsModalWindow(UserSettings currentSettings, Action checkUpdatesNowCallback)
            : this(currentSettings, checkUpdatesNowCallback, false)
        {
        }

        private SettingsModalWindow(UserSettings currentSettings, Action checkUpdatesNowCallback, bool isQaSnapshotMode)
        {
            _isQaSnapshotMode = isQaSnapshotMode;
            if (checkUpdatesNowCallback == null) { } // Retained in ctor signature for contract compatibility; modal runs update checks directly without duplicate Capsule toasts.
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

            Title = "Skydive v16.0.0 · Настройки и AI Hub";
            Width = WindowWidthDip;
            Height = WindowHeightDip;
            MinWidth = 860.0;
            MinHeight = 620.0;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = true;
            Topmost = true;
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;

            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

            AutomationProperties.SetName(this, "Skydive v16.0.0 · Настройки и AI Hub");

            if (!_isQaSnapshotMode)
            {
                LoadEntriesFromVault();
                LoadKbDocumentSafe();
                Content = BuildWindowRootVisual(false);
                SelectTab(TabIdxAi);
                RefreshActiveBrainBadge();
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

        public static void RenderQaSamplePng(string outputPngPath)
        {
            RenderTabQaSamplePng(outputPngPath, TabIdxAi, "SETTINGS_RENDER_QA_OK", "RenderQaSamplePng");
        }

        public static void RenderKbTabQaSamplePng(string outputPngPath)
        {
            RenderTabQaSamplePng(outputPngPath, TabIdxKb, "SETTINGS_KB_RENDER_QA_OK", "RenderKbTabQaSamplePng");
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
                new Application
                {
                    ShutdownMode = ShutdownMode.OnExplicitShutdown
                };
            }

            string fullPath = Path.GetFullPath(outputPngPath);
            string parentDir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            // Build isolated synthetic sample settings & key pool (zero disk/network/secret touch)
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

            var helper = new SettingsModalWindow(sampleSettings, null, true);
            helper.PopulateQaSampleState();

            var canvasRoot = new Grid
            {
                Width = QaWidthPx,
                Height = QaHeightPx,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };
            TextOptions.SetTextFormattingMode(canvasRoot, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(canvasRoot, TextRenderingMode.Grayscale);
            RenderOptions.SetBitmapScalingMode(canvasRoot, BitmapScalingMode.HighQuality);

            var studioBg = new LinearGradientBrush();
            studioBg.StartPoint = new Point(0.0, 0.0);
            studioBg.EndPoint = new Point(1.0, 1.0);
            studioBg.GradientStops.Add(new GradientStop(StudioTokens.ColorFromHex(0xFF, 0x0B, 0x0E, 0x14), 0.0));
            studioBg.GradientStops.Add(new GradientStop(StudioTokens.ColorFromHex(0xFF, 0x11, 0x16, 0x20), 1.0));
            studioBg.Freeze();
            canvasRoot.Background = studioBg;

            UIElement modalVisual = helper.BuildWindowRootVisual(true);
            var modalHost = new Border
            {
                Width = 996.0,
                Height = 724.0,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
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
            // Synthetic masked-safe QA fixtures (concatenated prefixes, never real secrets)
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

            // Anonymized synthetic Personal KB sample (ZERO real user data, ZERO secrets)
            _kbCachedDoc = BuildQaSampleKbDocument();
        }

        private static PersonalKbDocument BuildQaSampleKbDocument()
        {
            var doc = new PersonalKbDocument();
            doc.SchemaVersion = 1;
            doc.UpdatedUtc = "2026-01-15T10:00:00Z";
            doc.Profile = new KbProfileSummary
            {
                OwnerName = "Алекс",
                Role = "Разработчик",
                WorkStyle = "Быстрые голосовые команды",
                Languages = "RU, EN",
                Notes = "Предпочитает краткие ответы без лишних шагов"
            };
            doc.Apps = new List<KbAppEntry>
            {
                new KbAppEntry
                {
                    Id = "qa_app_1",
                    Name = "WorkTG (клон Telegram)",
                    Aliases = new List<string> { "рабочий телеграм", "worktg" },
                    Kind = "clone",
                    TargetPath = "%LOCALAPPDATA%\\WorkTG\\Telegram.exe",
                    WindowTitleHint = "WorkTG",
                    Notes = "Рабочий мессенджер"
                }
            };
            doc.Plugins = new List<KbPluginScriptEntry>
            {
                new KbPluginScriptEntry
                {
                    Id = "qa_plg_1",
                    Name = "Synapse Swarm",
                    Aliases = new List<string> { "синапс", "сварм" },
                    HarnessOrTool = "Antigravity CLI",
                    HowToOpen = "Команда /swarm",
                    PathOrCommand = "/swarm",
                    Purpose = "Параллельная оркестрация агентов"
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
                    AccountHint = "WorkTG",
                    HandleOrChatName = "@ivan_dev_demo",
                    Notes = "Писать в рабочий клон"
                }
            };
            doc.Accounts = new List<KbAccountEntry>
            {
                new KbAccountEntry
                {
                    Id = "qa_acc_1",
                    Alias = "Рабочая почта",
                    Services = new List<string> { "mail", "calendar", "git" },
                    Login = "alex.dev@example.com",
                    Notes = "Корпоративный вход",
                    HasPassword = true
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
                if (_navButtons[TabIdxCli] != null) _navButtons[TabIdxCli].SetBadge("1 CLI");
                UpdateRailCliVisual(_railClaudeDot, _railClaudeState, "Пауза", StudioTokens.AmberBright);
                UpdateRailCliVisual(_railCodexDot, _railCodexState, "Активен", StudioTokens.EmeraldBright);

                if (_activeBrainBadgeText != null)
                {
                    _activeBrainBadgeText.Text = "Гибрид · Flash + Codex";
                }
                if (_kbPromptBox != null)
                {
                    _kbPromptBox.Text =
                        "Мой основной браузер — Opera GX, рабочий клон Telegram называется WorkTG. " +
                        "Контакт Иван (тимлид) в WorkTG: @ivan_dev_demo. " +
                        "Плагин Synapse Swarm открывается командой /swarm. Отвечай коротко и по делу.";
                }
                ShowKbStatusBanner(
                    true,
                    "База обновлена · Приложений: 1, плагинов: 1, контактов: 1, аккаунтов: 1 (в сейфе: 1), фактов: 1");
                RenderKbListItems();
                RefreshProceduralSkillsCountUi();
                if (_kbListView != null && _kbListView.Items.Count > 3)
                {
                    _kbListView.SelectedIndex = 3;
                }
                if (_footerStatusText != null)
                {
                    _footerStatusText.Text = "Персональная база хранится локально · пароли защищены локальным сейфом Windows";
                }
                return;
            }

            if (_navButtons[TabIdxCli] != null) _navButtons[TabIdxCli].SetBadge("2 CLI");
            UpdateRailCliVisual(_railClaudeDot, _railClaudeState, "Активен", StudioTokens.EmeraldBright);
            UpdateRailCliVisual(_railCodexDot, _railCodexState, "Готов", StudioTokens.SkyBright);

            if (_activeBrainBadgeText != null)
            {
                _activeBrainBadgeText.Text = "Gemini 3 Flash · Авто";
            }
            if (_keyListView != null && _keyListView.Items.Count > 0)
            {
                _keyListView.SelectedIndex = 0;
            }
            ShowProbeBanner(true, "Ключ активен · Gemini 3 Flash · gemini-3-flash-preview · 380 мс");
            if (_footerStatusText != null)
            {
                _footerStatusText.Text = "Защищённое хранилище Windows активно · ключи не записываются в настройки";
            }
        }

        private void OnWindowSourceInitialized(object sender, EventArgs e)
        {
            try
            {
                var source = PresentationSource.FromVisual(this) as HwndSource;
                if (source != null && source.CompositionTarget != null)
                {
                    source.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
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
            try
            {
                if (_addKeyPasswordBox != null)
                {
                    _addKeyPasswordBox.Clear();
                }
            }
            catch { }

            try
            {
                if (_kbAccPasswordBox != null)
                {
                    _kbAccPasswordBox.Clear();
                }
            }
            catch { }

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
            var outerHost = new Grid
            {
                Margin = forQaRender ? new Thickness(4) : new Thickness(12),
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };
            outerHost.Resources.Add(typeof(ScrollBar), BuildDarkScrollBarStyle());

            // Sibling shadow backdrop so ALL Cyrillic text stays razor-sharp under SoftwareOnly
            var shadowBackdrop = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = StudioTokens.Brush(StudioTokens.ObsidianBg),
                IsHitTestVisible = false,
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 26.0,
                    ShadowDepth = 6.0,
                    Direction = 270.0,
                    Opacity = 0.58
                }
            };
            outerHost.Children.Add(shadowBackdrop);

            var mainShell = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = StudioTokens.Brush(StudioTokens.ObsidianBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.BorderTranslucent),
                BorderThickness = new Thickness(1),
                ClipToBounds = true,
                SnapsToDevicePixels = true
            };

            var shellGrid = new Grid();
            shellGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0) }); // specular rim
            shellGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(50.0) }); // header
            shellGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) }); // body
            shellGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48.0) }); // footer

            // Top specular hairline
            var specularLine = new Border
            {
                Height = 1.0,
                Background = StudioTokens.TopSpecularBrush,
                IsHitTestVisible = false
            };
            Grid.SetRow(specularLine, 0);
            shellGrid.Children.Add(specularLine);

            // Header bar
            UIElement header = BuildHeaderBar();
            Grid.SetRow(header, 1);
            shellGrid.Children.Add(header);

            // Body: Left nav rail + Right tab host
            var bodyGrid = new Grid();
            bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(206.0) });
            bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

            UIElement leftRail = BuildLeftNavRail(forQaRender);
            Grid.SetColumn(leftRail, 0);
            bodyGrid.Children.Add(leftRail);

            var contentHost = new Grid
            {
                Background = StudioTokens.Brush(StudioTokens.ColorFromHex(0xFF, 0x16, 0x19, 0x20))
            };
            contentHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contentHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });

            _failoverBanner = BuildFailoverBanner();
            Grid.SetRow(_failoverBanner, 0);
            contentHost.Children.Add(_failoverBanner);

            var tabsHost = new Grid();
            _tabPages[TabIdxAi] = BuildTab1AiAndKeys();
            _tabPages[TabIdxCli] = BuildTab2CliSubscriptions();
            _tabPages[TabIdxVoice] = BuildTab3VoiceAndScreen();
            _tabPages[TabIdxKb] = BuildTab4ProfileAndKb();
            _tabPages[TabIdxUpdates] = BuildTab5Updates();

            for (int i = 0; i < _tabPages.Length; i++)
            {
                _tabPages[i].Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
                tabsHost.Children.Add(_tabPages[i]);
            }

            Grid.SetRow(tabsHost, 1);
            contentHost.Children.Add(tabsHost);

            Grid.SetColumn(contentHost, 1);
            bodyGrid.Children.Add(contentHost);

            Grid.SetRow(bodyGrid, 2);
            shellGrid.Children.Add(bodyGrid);

            // Footer bar
            UIElement footer = BuildFooterBar();
            Grid.SetRow(footer, 3);
            shellGrid.Children.Add(footer);

            mainShell.Child = shellGrid;
            outerHost.Children.Add(mainShell);

            RefreshKeyPoolUi();
            RenderKbListItems();
            return outerHost;
        }

        private UIElement BuildHeaderBar()
        {
            var header = new Border
            {
                Background = StudioTokens.Brush(StudioTokens.ColorFromHex(0xFF, 0x14, 0x17, 0x1E)),
                BorderBrush = StudioTokens.Brush(StudioTokens.DividerHairline),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(18, 0, 14, 0)
            };

            if (!_isQaSnapshotMode)
            {
                header.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
                {
                    if (e.ButtonState == MouseButtonState.Pressed)
                    {
                        try { DragMove(); } catch { }
                    }
                };
            }

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Title cluster
            var titleStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            var iconCircle = new Border
            {
                Width = 28.0,
                Height = 28.0,
                CornerRadius = new CornerRadius(8),
                Background = StudioTokens.Brush(StudioTokens.EmeraldSurface),
                BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 11, 0),
                Child = new System.Windows.Shapes.Path
                {
                    Data = StudioTokens.SettingsIconGeometry,
                    Stroke = StudioTokens.Brush(StudioTokens.EmeraldBright),
                    StrokeThickness = 1.4,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    Width = 14.0,
                    Height = 14.0,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            titleStack.Children.Add(iconCircle);

            var titleTextStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titleTextStack.Children.Add(new TextBlock
            {
                Text = "Skydive v16.0.0 · Настройки и AI Hub",
                FontFamily = StudioTokens.UiFont,
                FontSize = 14.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary)
            });
            titleTextStack.Children.Add(new TextBlock
            {
                Text = "Гибрид, пул ключей, CLI-подписки, персональная база знаний и обновления",
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.0,
                Foreground = StudioTokens.Brush(StudioTokens.InkMuted)
            });
            titleStack.Children.Add(titleTextStack);

            Grid.SetColumn(titleStack, 0);
            grid.Children.Add(titleStack);

            // Live Active Brain Pill
            _activeBrainPill = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = StudioTokens.Brush(StudioTokens.EmeraldSurface),
                BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var brainRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _activeBrainDot = new System.Windows.Shapes.Ellipse
            {
                Width = 7.0,
                Height = 7.0,
                Fill = StudioTokens.Brush(StudioTokens.EmeraldBright),
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            brainRow.Children.Add(_activeBrainDot);
            _activeBrainBadgeText = new TextBlock
            {
                Text = "Авто",
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.EmeraldBright),
                VerticalAlignment = VerticalAlignment.Center
            };
            brainRow.Children.Add(_activeBrainBadgeText);
            _activeBrainPill.Child = brainRow;
            Grid.SetColumn(_activeBrainPill, 1);
            grid.Children.Add(_activeBrainPill);

            // Close button
            var closeBtn = new Border
            {
                Width = 28.0,
                Height = 28.0,
                CornerRadius = new CornerRadius(7),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Закрыть (Esc)",
                Child = new System.Windows.Shapes.Path
                {
                    Data = StudioTokens.CloseIconGeometry,
                    Stroke = StudioTokens.Brush(StudioTokens.InkSecondary),
                    StrokeThickness = 1.5,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    Width = 12.0,
                    Height = 12.0,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            closeBtn.MouseEnter += delegate
            {
                closeBtn.Background = StudioTokens.Brush(StudioTokens.ElevatedHover);
                closeBtn.BorderBrush = StudioTokens.Brush(StudioTokens.BorderTranslucent);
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
                Background = StudioTokens.Brush(StudioTokens.ColorFromHex(0xFF, 0x13, 0x16, 0x1D)),
                BorderBrush = StudioTokens.Brush(StudioTokens.DividerHairline),
                BorderThickness = new Thickness(0, 0, 1, 0),
                Padding = new Thickness(12, 14, 12, 12)
            };

            var railGrid = new Grid();
            railGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            railGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
            railGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var sectionHeader = new TextBlock
            {
                Text = "РАЗДЕЛЫ",
                FontFamily = StudioTokens.UiFont,
                FontSize = 10.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.InkMuted),
                Margin = new Thickness(10, 0, 0, 10)
            };
            Grid.SetRow(sectionHeader, 0);
            railGrid.Children.Add(sectionHeader);

            var navStack = new StackPanel { Orientation = Orientation.Vertical };
            string[] tabTitles = new string[]
            {
                "ИИ и ключи",
                "CLI-подписки",
                "Голос и экран",
                "Профиль и База",
                "Обновления"
            };
            string[] tabBadges = new string[]
            {
                _entries.Count.ToString(CultureInfo.InvariantCulture),
                "CLI",
                string.Empty,
                CountKbEntries(_kbCachedDoc).ToString(CultureInfo.InvariantCulture),
                "v" + AutoUpdater.CurrentVersion
            };

            for (int i = 0; i < TabCount; i++)
            {
                int idx = i;
                var btn = new NavTabButton(tabTitles[i], tabBadges[i]);
                btn.Selected += delegate { SelectTab(idx); };
                _navButtons[i] = btn;
                navStack.Children.Add(btn);
            }

            Grid.SetRow(navStack, 1);
            railGrid.Children.Add(navStack);

            // Bottom summary & Windows protected storage card (live in both interactive & QA modes)
            var bottomStack = new StackPanel { Orientation = Orientation.Vertical };

            var cliMiniCard = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = StudioTokens.Brush(StudioTokens.ElevatedBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.DividerHairline),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var cliMiniStack = new StackPanel();
            cliMiniStack.Children.Add(new TextBlock
            {
                Text = "CLI-ПОДПИСКИ",
                FontFamily = StudioTokens.UiFont,
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.InkMuted),
                Margin = new Thickness(0, 0, 0, 5)
            });
            cliMiniStack.Children.Add(BuildMiniStatusRow(
                "Claude Code",
                forQaRender ? "Активен" : "Проверка…",
                forQaRender ? StudioTokens.EmeraldBright : StudioTokens.InkMuted,
                out _railClaudeDot,
                out _railClaudeState));
            cliMiniStack.Children.Add(BuildMiniStatusRow(
                "Codex CLI",
                forQaRender ? "Готов" : "Проверка…",
                forQaRender ? StudioTokens.SkyBright : StudioTokens.InkMuted,
                out _railCodexDot,
                out _railCodexState));
            cliMiniCard.Child = cliMiniStack;
            bottomStack.Children.Add(cliMiniCard);

            var secCard = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = StudioTokens.Brush(StudioTokens.ColorFromHex(0xFF, 0x17, 0x1D, 0x26)),
                BorderBrush = StudioTokens.Brush(StudioTokens.DividerHairline),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 8, 10, 8)
            };
            var secRow = new StackPanel { Orientation = Orientation.Horizontal };
            secRow.Children.Add(new System.Windows.Shapes.Path
            {
                Data = StudioTokens.ShieldAlertGeometry,
                Stroke = StudioTokens.Brush(StudioTokens.EmeraldBright),
                StrokeThickness = 1.3,
                Width = 14.0,
                Height = 14.0,
                Margin = new Thickness(0, 1, 8, 0),
                VerticalAlignment = VerticalAlignment.Top
            });
            secRow.Children.Add(new TextBlock
            {
                Text = "Защищённое хранилище\nWindows · Ноль телеметрии",
                FontFamily = StudioTokens.UiFont,
                FontSize = 10.5,
                LineHeight = 15.0,
                Foreground = StudioTokens.Brush(StudioTokens.InkSecondary)
            });
            secCard.Child = secRow;
            bottomStack.Children.Add(secCard);

            Grid.SetRow(bottomStack, 2);
            railGrid.Children.Add(bottomStack);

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
            var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            dotOut = new System.Windows.Shapes.Ellipse
            {
                Width = 6.0,
                Height = 6.0,
                Fill = StudioTokens.Brush(dotColor),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(dotOut, 0);
            g.Children.Add(dotOut);

            var label = new TextBlock
            {
                Text = name,
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.0,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(label, 1);
            g.Children.Add(label);

            stateTextOut = new TextBlock
            {
                Text = state,
                FontFamily = StudioTokens.UiFont,
                FontSize = 10.5,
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

        private UIElement BuildTab1AiAndKeys()
        {
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(16, 10, 16, 10)
            };

            var stack = new StackPanel { Orientation = Orientation.Vertical };

            // Card 1: Active provider strategy
            var stratCard = CreateSectionCard("Стратегия выбора провайдера", 7);
            var stratGrid = new Grid();
            stratGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(292.0) });
            stratGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

            _strategyCombo = CreateDarkComboBox();
            _strategyCombo.Items.Add(new OptionItem(ProviderRouter.StrategyHybridFastDeep, "Гибрид: Быстро + Умно (рекомендуется)"));
            _strategyCombo.Items.Add(new OptionItem("auto", "Авто (Gemini 3 Flash / CLI)"));
            _strategyCombo.Items.Add(new OptionItem("gemini", "Gemini 3 Flash (gemini-3-flash-preview)"));
            _strategyCombo.Items.Add(new OptionItem("openai", "OpenAI"));
            _strategyCombo.Items.Add(new OptionItem("anthropic", "Anthropic Claude"));
            _strategyCombo.Items.Add(new OptionItem("openrouter", "OpenRouter"));
            _strategyCombo.Items.Add(new OptionItem("custom", "Custom / Ollama"));
            _strategyCombo.Items.Add(new OptionItem("claude_cli", "Claude Code CLI"));
            _strategyCombo.Items.Add(new OptionItem("codex_cli", "OpenAI Codex (GPT-6.3 Astra / GPT-6.2 Astra)"));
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
                Text = "Гибрид: быстрые команды идут через Gemini 3 Flash (~1.5с), а сложное зрение и планирование — через Codex/Claude CLI. При лимите 429 резерв включается за 0 мс.",
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.5,
                Foreground = StudioTokens.Brush(StudioTokens.InkSecondary),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, 0, 0)
            };
            Grid.SetColumn(stratHint, 1);
            stratGrid.Children.Add(stratHint);

            ((StackPanel)stratCard.Child).Children.Add(stratGrid);
            stack.Children.Add(stratCard);

            // Card 2: Multi-key pool ListView + controls
            var poolCard = CreateSectionCard("Пул ваших ключей", 7);
            var poolBody = (StackPanel)poolCard.Child;

            _keyListView = CreateDarkKeyListView();
            _keyListView.Height = 126.0;
            _keyListView.Margin = new Thickness(0, 0, 0, 7);
            poolBody.Children.Add(_keyListView);

            // Action toolbar
            var actionRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var leftActions = new StackPanel { Orientation = Orientation.Horizontal };
            _testKeyBtn = new SettingsPillButton("Проверить", true, false);
            _testKeyBtn.Margin = new Thickness(0, 0, 8, 0);
            _testKeyBtn.Clicked += OnTestSelectedKeyClicked;
            leftActions.Children.Add(_testKeyBtn);

            var upBtn = new SettingsPillButton("Вверх", false, false);
            upBtn.Margin = new Thickness(0, 0, 6, 0);
            upBtn.Clicked += delegate { MoveSelectedKeyPriority(-1); };
            leftActions.Children.Add(upBtn);

            var downBtn = new SettingsPillButton("Вниз", false, false);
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

            // Live probe banner
            _probeBannerText = new TextBlock
            {
                Text = string.Empty,
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                TextWrapping = TextWrapping.Wrap
            };
            _probeBanner = new Border
            {
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 6, 10, 6),
                Visibility = Visibility.Collapsed,
                Child = _probeBannerText
            };
            poolBody.Children.Add(_probeBanner);

            stack.Children.Add(poolCard);

            // Card 3: Add Key panel (compact 2-row grid)
            var addCard = CreateSectionCard("Добавить ключ в пул", 0);
            var addBody = (StackPanel)addCard.Child;

            var row1 = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(165.0) });
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10.0) });
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(175.0) });
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10.0) });
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

            _addProviderCombo = CreateDarkComboBox();
            _addProviderCombo.Items.Add(new OptionItem(ProviderVault.ProviderGemini, "Gemini 3 Flash"));
            _addProviderCombo.Items.Add(new OptionItem(ProviderVault.ProviderOpenAi, "OpenAI"));
            _addProviderCombo.Items.Add(new OptionItem(ProviderVault.ProviderAnthropic, "Anthropic Claude"));
            _addProviderCombo.Items.Add(new OptionItem(ProviderVault.ProviderOpenRouter, "OpenRouter"));
            _addProviderCombo.Items.Add(new OptionItem(ProviderVault.ProviderCustom, "Custom / Ollama"));
            _addProviderCombo.SelectedIndex = 0;

            UIElement provField = WrapField("Провайдер", _addProviderCombo);
            Grid.SetColumn(provField, 0);
            row1.Children.Add(provField);

            _addLabelBox = CreateDarkTextBox("Например: Gemini 3 Flash");
            UIElement labelField = WrapField("Метка", WrapTextBoxWithWatermark(_addLabelBox, "Например: Gemini 3 Flash"));
            Grid.SetColumn(labelField, 2);
            row1.Children.Add(labelField);

            _addKeyPasswordBox = CreateDarkPasswordBox();
            UIElement keyField = WrapField(
                "API-ключ (защищённое хранилище Windows)",
                WrapPasswordBoxWithWatermark(_addKeyPasswordBox, "Вставьте секретный ключ API"));
            Grid.SetColumn(keyField, 4);
            row1.Children.Add(keyField);
            addBody.Children.Add(row1);

            var row2 = new Grid();
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10.0) });
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170.0) });
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10.0) });
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _addBaseUrlBox = CreateDarkTextBox("https://api.deepseek.com/v1 или http://127.0.0.1:11434/v1");
            UIElement urlField = WrapField(
                "Свой адрес сервера (опционально)",
                WrapTextBoxWithWatermark(_addBaseUrlBox, "https://api.deepseek.com/v1 или http://127.0.0.1:11434/v1"));
            Grid.SetColumn(urlField, 0);
            row2.Children.Add(urlField);

            _addModelOverrideBox = CreateDarkTextBox("По умолчанию для Gemini: gemini-3-flash-preview");
            UIElement modelField = WrapField(
                "Модель (опц.)",
                WrapTextBoxWithWatermark(_addModelOverrideBox, "Авто (gemini-3-flash-preview)"));
            Grid.SetColumn(modelField, 2);
            row2.Children.Add(modelField);

            var addBtn = new SettingsPillButton("Добавить ключ", true, false);
            addBtn.VerticalAlignment = VerticalAlignment.Bottom;
            addBtn.Height = 31.0;
            addBtn.Clicked += OnAddKeyClicked;
            Grid.SetColumn(addBtn, 4);
            row2.Children.Add(addBtn);
            addBody.Children.Add(row2);

            _addAllowLoopbackCheck = CreateDarkCheckBox("Разрешить локальный адрес (Ollama / LM Studio на 127.0.0.1)", false);
            _addAllowLoopbackCheck.Margin = new Thickness(0, 8, 0, 0);
            addBody.Children.Add(_addAllowLoopbackCheck);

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
                Padding = new Thickness(18, 14, 18, 14)
            };

            var stack = new StackPanel { Orientation = Orientation.Vertical };

            var intro = new TextBlock
            {
                Text = "Подключайте официальные подписки Claude Code и OpenAI Codex без ключей API. " +
                       "Skydive запускает установленные программы напрямую и никогда не читает файлы токенов.",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                LineHeight = 18.0,
                Foreground = StudioTokens.Brush(StudioTokens.InkSecondary),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 0, 2, 12)
            };
            stack.Children.Add(intro);

            // Card 1: Claude Code CLI
            var claudeCard = BuildCliCard(
                "Claude Code CLI",
                "Официальный клиент Anthropic для подписки Claude Pro / Max (тёплый постоянный поток)",
                _workingSettings.EnableClaudeCliBridge,
                delegate(bool val)
                {
                    _workingSettings.EnableClaudeCliBridge = val;
                    RefreshActiveBrainBadge();
                },
                delegate { ProbeClaudeAsync(); },
                delegate { OnResetCliCircuitBreakerClicked(CliBridgeProvider.BridgeClaude); },
                delegate { LaunchCliLoginTerminal("claude", "auth login --claudeai"); },
                out _claudeBadge,
                out _claudeBadgeText,
                out _claudeMetaText,
                out _probeClaudeBtn,
                out _resetClaudeCbBtn);

            // Model selector for Claude Code CLI subscription (isolated from Codex combo)
            var claudeBody = claudeCard.Child as StackPanel;
            if (claudeBody != null)
            {
                var claudeModelCombo = CreateDarkComboBox();
                claudeModelCombo.Items.Add(new OptionItem("claude-sonnet-5-6", "Claude Sonnet 5.6 (умный и быстрый, рекомендуется)"));
                claudeModelCombo.Items.Add(new OptionItem("claude-haiku-5-5", "Claude Haiku 5.5 (экономия лимита Pro)"));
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
                        string strat = (_workingSettings.ActiveProviderStrategy ?? string.Empty).Trim().ToLowerInvariant();
                        if (strat == CliBridgeProvider.BridgeCodex)
                        {
                            SetFooterStatus("Модель Claude сохранена для режима Claude Code CLI (активная модель Codex не изменена).");
                        }
                    }
                };
                UIElement modelWrap = WrapField("Модель Claude для подписки", claudeModelCombo);
                var modelHolder = new Border { Margin = new Thickness(0, 12, 0, 0), Child = modelWrap };
                claudeBody.Children.Add(modelHolder);
            }
            stack.Children.Add(claudeCard);

            // Card 2: OpenAI Codex CLI (GPT-6.3 Astra / GPT-6.2 Astra)
            var codexCard = BuildCliCard(
                "OpenAI Codex CLI",
                "Официальный клиент OpenAI (GPT-6.3 Astra / GPT-6.2 Astra) для подписки ChatGPT Plus / Pro (тёплый app-server)",
                _workingSettings.EnableCodexCliBridge,
                delegate(bool val)
                {
                    _workingSettings.EnableCodexCliBridge = val;
                    RefreshActiveBrainBadge();
                },
                delegate { ProbeCodexAsync(); },
                delegate { OnResetCliCircuitBreakerClicked(CliBridgeProvider.BridgeCodex); },
                delegate { LaunchCliLoginTerminal("codex", "login"); },
                out _codexBadge,
                out _codexBadgeText,
                out _codexMetaText,
                out _probeCodexBtn,
                out _resetCodexCbBtn);

            // Model selector for OpenAI Codex CLI subscription (isolated from Claude combo)
            var codexBody = codexCard.Child as StackPanel;
            if (codexBody != null)
            {
                var codexModelCombo = CreateDarkComboBox();
                codexModelCombo.Items.Add(new OptionItem("auto", "Авто (GPT-6.3 Astra / GPT-6.2 Astra, рекомендуется)"));
                codexModelCombo.Items.Add(new OptionItem("gpt-6.3-astra", "GPT-6.3 Astra (глубокое зрение и сложные задачи)"));
                codexModelCombo.Items.Add(new OptionItem("gpt-6.2-astra", "GPT-6.2 Astra (быстрые голосовые команды)"));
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
                        string strat = (_workingSettings.ActiveProviderStrategy ?? string.Empty).Trim().ToLowerInvariant();
                        if (strat == CliBridgeProvider.BridgeClaude)
                        {
                            SetFooterStatus("Модель OpenAI Codex сохранена для режима Codex CLI (активная модель Claude не изменена).");
                        }
                    }
                };
                UIElement codexModelWrap = WrapField("Модель OpenAI Codex для подписки", codexModelCombo);
                var codexModelHolder = new Border { Margin = new Thickness(0, 12, 0, 0), Child = codexModelWrap };
                codexBody.Children.Add(codexModelHolder);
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
                CornerRadius = new CornerRadius(10),
                Background = StudioTokens.Brush(StudioTokens.ElevatedBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.BorderTranslucent),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 14, 16, 14),
                Margin = new Thickness(0, 0, 0, 12)
            };

            var body = new StackPanel { Orientation = Orientation.Vertical };

            var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleStack = new StackPanel();
            titleStack.Children.Add(new TextBlock
            {
                Text = title,
                FontFamily = StudioTokens.UiFont,
                FontSize = 14.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary)
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.5,
                Foreground = StudioTokens.Brush(StudioTokens.InkMuted),
                Margin = new Thickness(0, 2, 0, 0)
            });
            Grid.SetColumn(titleStack, 0);
            headerGrid.Children.Add(titleStack);

            statusBadgeText = new TextBlock
            {
                Text = "Проверка…",
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.InkSecondary)
            };
            statusBadge = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = StudioTokens.Brush(StudioTokens.BadgeBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.BadgeBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 4, 10, 4),
                VerticalAlignment = VerticalAlignment.Center,
                Child = statusBadgeText
            };
            Grid.SetColumn(statusBadge, 1);
            headerGrid.Children.Add(statusBadge);
            body.Children.Add(headerGrid);

            metaText = new TextBlock
            {
                Text = "Нажмите «Проверить», чтобы обнаружить установленный CLI и состояние входа.",
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.5,
                Foreground = StudioTokens.Brush(StudioTokens.InkSecondary),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            };
            body.Children.Add(metaText);

            CheckBox enableCheck = CreateDarkCheckBox("Использовать этот CLI в маршрутизации Skydive", initialEnabled);
            enableCheck.Margin = new Thickness(0, 0, 0, 12);
            enableCheck.Checked += delegate { onToggleChanged(true); };
            enableCheck.Unchecked += delegate { onToggleChanged(false); };
            body.Children.Add(enableCheck);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal };
            probeBtn = new SettingsPillButton("Проверить", false, false);
            probeBtn.Margin = new Thickness(0, 0, 8, 0);
            probeBtn.Clicked += onProbeClicked;
            btnRow.Children.Add(probeBtn);

            resetBreakerBtn = new SettingsPillButton("Сбросить блокировку", false, true);
            resetBreakerBtn.Margin = new Thickness(0, 0, 8, 0);
            resetBreakerBtn.Visibility = Visibility.Collapsed;
            resetBreakerBtn.ToolTip = "Сбросить временную блокировку (circuit breaker) и выполнить повторную проверку";
            resetBreakerBtn.Clicked += onResetBreakerClicked;
            btnRow.Children.Add(resetBreakerBtn);

            var loginBtn = new SettingsPillButton("Войти в терминале", true, false);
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
                Padding = new Thickness(18, 14, 18, 14)
            };

            var stack = new StackPanel { Orientation = Orientation.Vertical };

            // Card 1: Listening mode & Dialog timeout
            var voiceCard = CreateSectionCard("Режим прослушивания и диалог", 12);
            var voiceBody = (StackPanel)voiceCard.Child;

            _listeningModeCombo = CreateDarkComboBox();
            _listeningModeCombo.Width = 280.0;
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
            voiceBody.Children.Add(WrapField("Режим микрофона", _listeningModeCombo));

            // Dialog timeout slider (10..60s)
            var timeoutHeader = new Grid { Margin = new Thickness(0, 14, 0, 6) };
            timeoutHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            timeoutHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            timeoutHeader.Children.Add(new TextBlock
            {
                Text = "Окно продолжения диалога без повторного «Скайдайв» (10–60 сек)",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                VerticalAlignment = VerticalAlignment.Center
            });

            _dialogTimeoutValueText = new TextBlock
            {
                Text = _workingSettings.DialogTimeoutSec.ToString(CultureInfo.InvariantCulture) + " с",
                FontFamily = StudioTokens.MonoFont,
                FontSize = 12.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.EmeraldBright),
                VerticalAlignment = VerticalAlignment.Center
            };
            var timeoutPill = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = StudioTokens.Brush(StudioTokens.EmeraldSurface),
                BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 2, 8, 2),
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
                    _dialogTimeoutValueText.Text = sec.ToString(CultureInfo.InvariantCulture) + " с";
                }
            };
            voiceBody.Children.Add(_dialogTimeoutSlider);

            stack.Children.Add(voiceCard);

            // Card 2: Screen Overlay & Live Streaming toggles
            var screenCard = CreateSectionCard("Экранный оверлей и потоковый движок", 12);
            var screenBody = (StackPanel)screenCard.Child;

            CheckBox enableOverlayCheck = CreateDarkCheckBox(
                "Прозрачный экранный оверлей (подсветка целей, кружки и подсказки поверх окон)",
                _workingSettings.EnableScreenOverlay);
            enableOverlayCheck.Margin = new Thickness(0, 2, 0, 10);
            enableOverlayCheck.Checked += delegate { _workingSettings.EnableScreenOverlay = true; };
            enableOverlayCheck.Unchecked += delegate { _workingSettings.EnableScreenOverlay = false; };
            screenBody.Children.Add(enableOverlayCheck);

            CheckBox enableLiveStreamingCheck = CreateDarkCheckBox(
                "Потоковое распознавание речи в реальном времени (минимальная задержка)",
                _workingSettings.EnableLiveStreaming);
            enableLiveStreamingCheck.Margin = new Thickness(0, 0, 0, 10);
            enableLiveStreamingCheck.Checked += delegate { _workingSettings.EnableLiveStreaming = true; };
            enableLiveStreamingCheck.Unchecked += delegate { _workingSettings.EnableLiveStreaming = false; };
            screenBody.Children.Add(enableLiveStreamingCheck);

            CheckBox enableLiveBrainWsCheck = CreateDarkCheckBox(
                "Экспериментальный Live WebSocket с мозгом (по умолчанию выкл. — REST Gemini 3 Flash быстрее и точнее)",
                _workingSettings.EnableLiveBrainWs);
            enableLiveBrainWsCheck.Margin = new Thickness(0, 0, 0, 10);
            enableLiveBrainWsCheck.Checked += delegate { _workingSettings.EnableLiveBrainWs = true; };
            enableLiveBrainWsCheck.Unchecked += delegate { _workingSettings.EnableLiveBrainWs = false; };
            screenBody.Children.Add(enableLiveBrainWsCheck);

            CheckBox excludeFromCaptureCheck = CreateDarkCheckBox(
                "Скрывать панель Skydive и окно настроек от захвата экрана и скриншотов",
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

            // Card 3: Independent Windows Auto-Start
            var startupCard = CreateSectionCard("Система и независимый автозапуск", 0);
            var startupBody = (StackPanel)startupCard.Child;

            bool initialAutoStart = false;
            if (!_isQaSnapshotMode)
            {
                try { initialAutoStart = ProcessDetacher.IsWindowsAutoStartEnabled(); } catch { initialAutoStart = false; }
            }

            _windowsAutoStartCheck = CreateDarkCheckBox(
                "Автозапуск с Windows (независимо от AntiGravity/IDE)",
                initialAutoStart);
            _windowsAutoStartCheck.Margin = new Thickness(0, 2, 0, 6);
            _windowsAutoStartCheck.Checked += delegate { OnWindowsAutoStartToggled(true); };
            _windowsAutoStartCheck.Unchecked += delegate { OnWindowsAutoStartToggled(false); };
            startupBody.Children.Add(_windowsAutoStartCheck);

            startupBody.Children.Add(new TextBlock
            {
                Text = "Запускает Skydive отдельно от IDE и терминала при входе в Windows (HKCU\\...\\Run с флагом --detached).",
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.0,
                Foreground = StudioTokens.Brush(StudioTokens.InkMuted),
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
                Padding = new Thickness(16, 8, 16, 8)
            };

            var stack = new StackPanel { Orientation = Orientation.Vertical };

            // Card 1: Обучение из текста / голосом
            var teachCard = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = StudioTokens.Brush(StudioTokens.ElevatedBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.BorderTranslucent),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 7)
            };
            var teachBody = new StackPanel { Orientation = Orientation.Vertical };

            var teachHeader = new Grid { Margin = new Thickness(0, 0, 0, 3) };
            teachHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            teachHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var teachTitle = new TextBlock
            {
                Text = "Обучение из текста / голосом",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(teachTitle, 0);
            teachHeader.Children.Add(teachTitle);

            CheckBox enableKbCheck = CreateDarkCheckBox("База знаний активна", _workingSettings.EnablePersonalKnowledgeBase);
            enableKbCheck.FontSize = 11.0;
            enableKbCheck.Checked += delegate { _workingSettings.EnablePersonalKnowledgeBase = true; };
            enableKbCheck.Unchecked += delegate { _workingSettings.EnablePersonalKnowledgeBase = false; };
            Grid.SetColumn(enableKbCheck, 1);
            teachHeader.Children.Add(enableKbCheck);
            teachBody.Children.Add(teachHeader);

            teachBody.Children.Add(new TextBlock
            {
                Text = "Опишите себя, клоны приложений, плагины, редакторы и инструменты, контакты и аккаунты — ИИ соберёт структурированную базу. Пароли вводите текстом или в блок ниже — не диктуйте их вслух.",
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.0,
                LineHeight = 14.5,
                Foreground = StudioTokens.Brush(StudioTokens.InkSecondary),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 5)
            });

            _kbPromptBox = CreateDarkMultilineTextBox(
                92.0,
                "Опишите приложения, клоны, плагины, контакты, предпочтения и аккаунты");
            UIElement promptWrapped = WrapMultilineTextBoxWithWatermark(
                _kbPromptBox,
                "Например: «Мой браузер — Opera GX, рабочий клон Telegram — WorkTG. Плагин Synapse открывается через /swarm. Контакт Иван в WorkTG @ivan_dev.» Пароли вводите текстом или в блок ниже — не диктуйте их вслух.");
            teachBody.Children.Add(promptWrapped);

            var kbBtnRow = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            kbBtnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            kbBtnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            kbBtnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var kbLeftBtns = new StackPanel { Orientation = Orientation.Horizontal };
            _kbCompileBtn = new SettingsPillButton("Собрать базу ИИ", true, false);
            _kbCompileBtn.Padding = new Thickness(10, 5, 10, 5);
            _kbCompileBtn.Margin = new Thickness(0, 0, 5, 0);
            _kbCompileBtn.Clicked += OnKbCompileClicked;
            kbLeftBtns.Children.Add(_kbCompileBtn);

            _kbDictateBtn = new SettingsPillButton("Надиктовать", false, false);
            _kbDictateBtn.Padding = new Thickness(10, 5, 10, 5);
            _kbDictateBtn.Margin = new Thickness(0, 0, 5, 0);
            _kbDictateBtn.ToolTip = "Непрерывная диктовка до нажатия «Стоп запись» (сначала локальный ASR; не диктуйте пароли вслух)";
            _kbDictateBtn.Clicked += OnKbDictateClicked;
            kbLeftBtns.Children.Add(_kbDictateBtn);

            _kbScanPcBtn = new SettingsPillButton("Сканировать ПК", false, false);
            _kbScanPcBtn.Padding = new Thickness(10, 5, 10, 5);
            _kbScanPcBtn.Margin = new Thickness(0, 0, 5, 0);
            _kbScanPcBtn.Clicked += OnKbScanPcClicked;
            kbLeftBtns.Children.Add(_kbScanPcBtn);

            _kbImportBtn = new SettingsPillButton("Импорт", false, false);
            _kbImportBtn.Padding = new Thickness(10, 5, 10, 5);
            _kbImportBtn.Margin = new Thickness(0, 0, 5, 0);
            _kbImportBtn.ToolTip = "Импортировать базу знаний из JSON-файла с объединением записей";
            _kbImportBtn.Clicked += OnKbImportSafeClicked;
            kbLeftBtns.Children.Add(_kbImportBtn);

            _kbExportBtn = new SettingsPillButton("Экспорт без паролей", false, false);
            _kbExportBtn.Padding = new Thickness(10, 5, 10, 5);
            _kbExportBtn.Clicked += OnKbExportSafeClicked;
            kbLeftBtns.Children.Add(_kbExportBtn);

            Grid.SetColumn(kbLeftBtns, 0);
            kbBtnRow.Children.Add(kbLeftBtns);

            _kbWipeBtn = new SettingsPillButton("Очистить", false, true);
            _kbWipeBtn.Padding = new Thickness(10, 5, 10, 5);
            _kbWipeBtn.ToolTip = "Двойное нажатие удалит всю персональную базу и сохранённые пароли";
            _kbWipeBtn.Clicked += OnKbWipeAllClicked;
            Grid.SetColumn(_kbWipeBtn, 2);
            kbBtnRow.Children.Add(_kbWipeBtn);
            teachBody.Children.Add(kbBtnRow);

            _kbStatusBannerText = new TextBlock
            {
                Text = string.Empty,
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.0,
                FontWeight = FontWeights.Medium,
                TextWrapping = TextWrapping.Wrap
            };
            _kbStatusBanner = new Border
            {
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 5, 0, 0),
                Visibility = Visibility.Collapsed,
                Child = _kbStatusBannerText
            };
            teachBody.Children.Add(_kbStatusBanner);

            teachCard.Child = teachBody;
            stack.Children.Add(teachCard);

            // Card 2: Быстрое добавление аккаунта (локальный сейф Windows)
            var accCard = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = StudioTokens.Brush(StudioTokens.ElevatedBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.BorderTranslucent),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 7)
            };
            var accBody = new StackPanel { Orientation = Orientation.Vertical };

            var accHeader = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            accHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            accHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            accHeader.Children.Add(new TextBlock
            {
                Text = "Добавить аккаунт (локальный сейф)",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                VerticalAlignment = VerticalAlignment.Center
            });

            var vaultChip = new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = StudioTokens.Brush(StudioTokens.EmeraldSurface),
                BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(7, 2, 7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "Локальный сейф Windows",
                    FontFamily = StudioTokens.UiFont,
                    FontSize = 10.0,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = StudioTokens.Brush(StudioTokens.EmeraldBright)
                }
            };
            Grid.SetColumn(vaultChip, 1);
            accHeader.Children.Add(vaultChip);
            accBody.Children.Add(accHeader);

            var accRow = new Grid();
            accRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(116.0) });
            accRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8.0) });
            accRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(132.0) });
            accRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8.0) });
            accRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150.0) });
            accRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8.0) });
            accRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            accRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8.0) });
            accRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _kbAccAliasBox = CreateDarkTextBox("Название аккаунта, например: Рабочая почта");
            UIElement aliasField = WrapField("Название", WrapTextBoxWithWatermark(_kbAccAliasBox, "Рабочая почта"));
            Grid.SetColumn(aliasField, 0);
            accRow.Children.Add(aliasField);

            _kbAccServicesBox = CreateDarkTextBox("Сервисы через запятую: mail, github, telegram");
            UIElement servicesField = WrapField("Сервисы", WrapTextBoxWithWatermark(_kbAccServicesBox, "mail, github"));
            Grid.SetColumn(servicesField, 2);
            accRow.Children.Add(servicesField);

            _kbAccLoginBox = CreateDarkTextBox("Логин или email");
            UIElement loginField = WrapField("Логин / Email", WrapTextBoxWithWatermark(_kbAccLoginBox, "user@example.com"));
            Grid.SetColumn(loginField, 4);
            accRow.Children.Add(loginField);

            _kbAccPasswordBox = CreateDarkPasswordBox();
            _kbAccPasswordBox.ToolTip = "Пароль шифруется локально сейфом Windows и никогда не отправляется в ИИ";
            UIElement passField = WrapField("Пароль (сейф)", WrapPasswordBoxWithWatermark(_kbAccPasswordBox, "••••••"));
            Grid.SetColumn(passField, 6);
            accRow.Children.Add(passField);

            _kbSaveAccountBtn = new SettingsPillButton("Сохранить в сейф", true, false);
            _kbSaveAccountBtn.VerticalAlignment = VerticalAlignment.Bottom;
            _kbSaveAccountBtn.Height = 31.0;
            _kbSaveAccountBtn.Clicked += OnKbSaveAccountClicked;
            Grid.SetColumn(_kbSaveAccountBtn, 8);
            accRow.Children.Add(_kbSaveAccountBtn);

            accBody.Children.Add(accRow);
            accCard.Child = accBody;
            stack.Children.Add(accCard);

            // Card 3: Сохранённые знания
            var listCard = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = StudioTokens.Brush(StudioTokens.ElevatedBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.BorderTranslucent),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 0)
            };
            var listBody = new StackPanel { Orientation = Orientation.Vertical };

            var listHeader = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            listHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            listHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            listHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(224.0) });

            var listTitleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            listTitleStack.Children.Add(new TextBlock
            {
                Text = "Сохранённые знания",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                VerticalAlignment = VerticalAlignment.Center
            });

            _kbCountBadgeText = new TextBlock
            {
                Text = "Пусто",
                FontFamily = StudioTokens.MonoFont,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.InkSecondary)
            };
            var countPill = new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = StudioTokens.Brush(StudioTokens.BadgeBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.BadgeBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(7, 1, 7, 1),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = _kbCountBadgeText
            };
            listTitleStack.Children.Add(countPill);
            Grid.SetColumn(listTitleStack, 0);
            listHeader.Children.Add(listTitleStack);

            _kbSearchBox = CreateDarkTextBox("Поиск по названию, логину, пути или тегам");
            _kbSearchBox.Height = 26.0;
            _kbSearchBox.FontSize = 11.5;
            _kbSearchBox.TextChanged += delegate { RenderKbListItems(); };
            UIElement searchWrapped = WrapTextBoxWithWatermark(_kbSearchBox, "Поиск по базе…");
            Grid.SetColumn(searchWrapped, 2);
            listHeader.Children.Add(searchWrapped);
            listBody.Children.Add(listHeader);

            // Category filter pills + Delete Selected toolbar
            var filterToolbar = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            filterToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            filterToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _kbFilterButtons.Clear();
            var pillsRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            string[,] filterSpecs = new string[,]
            {
                { "all", "Все" },
                { "app", "Приложения" },
                { "plugin", "Плагины" },
                { "contact", "Контакты" },
                { "account", "Аккаунты" },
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
            _kbDeleteSelectedBtn.MinHeight = 25.0;
            _kbDeleteSelectedBtn.Padding = new Thickness(10, 3, 10, 3);
            _kbDeleteSelectedBtn.Clicked += OnKbDeleteSelectedClicked;
            Grid.SetColumn(_kbDeleteSelectedBtn, 1);
            filterToolbar.Children.Add(_kbDeleteSelectedBtn);
            listBody.Children.Add(filterToolbar);

            _kbListView = CreateDarkKbListView();
            _kbListView.Height = 134.0;
            listBody.Children.Add(_kbListView);

            listCard.Child = listBody;
            stack.Children.Add(listCard);

            // Card 4: Выученные алгоритмы (ProceduralSkillMemory)
            var skillsCard = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = StudioTokens.Brush(StudioTokens.ElevatedBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.BorderTranslucent),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 7, 0, 0)
            };

            var skillsRow = new Grid();
            skillsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            skillsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            skillsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var skillsTitleStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            skillsTitleStack.Children.Add(new TextBlock
            {
                Text = "Выученные алгоритмы",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                VerticalAlignment = VerticalAlignment.Center
            });

            _skillsCountBadgeText = new TextBlock
            {
                Text = "0 алгоритмов",
                FontFamily = StudioTokens.MonoFont,
                FontSize = 12.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.EmeraldBright)
            };
            var skillsCountPill = new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = StudioTokens.Brush(StudioTokens.EmeraldSurface),
                BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(7, 1, 7, 1),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = _skillsCountBadgeText
            };
            skillsTitleStack.Children.Add(skillsCountPill);
            Grid.SetColumn(skillsTitleStack, 0);
            skillsRow.Children.Add(skillsTitleStack);

            var skillsHint = new TextBlock
            {
                Text = "Локальная память успешных многошаговых сценариев (без паролей)",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                Foreground = StudioTokens.Brush(StudioTokens.InkMuted),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(10, 0, 10, 0)
            };
            Grid.SetColumn(skillsHint, 1);
            skillsRow.Children.Add(skillsHint);

            _clearSkillsBtn = new SettingsPillButton("Очистить алгоритмы", false, true);
            _clearSkillsBtn.MinHeight = 25.0;
            _clearSkillsBtn.Padding = new Thickness(10, 3, 10, 3);
            _clearSkillsBtn.ToolTip = "Удалить все сохранённые выученные алгоритмы";
            _clearSkillsBtn.Clicked += OnClearProceduralSkillsClicked;
            Grid.SetColumn(_clearSkillsBtn, 2);
            skillsRow.Children.Add(_clearSkillsBtn);

            skillsCard.Child = skillsRow;
            stack.Children.Add(skillsCard);

            RefreshProceduralSkillsCountUi();

            scroll.Content = stack;
            return scroll;
        }

        private UIElement BuildTab5Updates()
        {
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(18, 14, 18, 14)
            };

            var stack = new StackPanel { Orientation = Orientation.Vertical };

            // Card 1: Current version & live update controls
            var verCard = CreateSectionCard("Версия и установка обновлений", 12);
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
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary)
            });
            verInfo.Children.Add(new TextBlock
            {
                Text = "Windows x64 · Проверка целостности SHA-256 перед заменой файла",
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.5,
                Foreground = StudioTokens.Brush(StudioTokens.InkMuted),
                Margin = new Thickness(0, 2, 0, 0)
            });
            Grid.SetColumn(verInfo, 0);
            verHeader.Children.Add(verInfo);

            var verPill = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = StudioTokens.Brush(StudioTokens.SkySurface),
                BorderBrush = StudioTokens.Brush(StudioTokens.SkyBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 4, 10, 4),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "v" + AutoUpdater.CurrentVersion,
                    FontFamily = StudioTokens.MonoFont,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = StudioTokens.Brush(StudioTokens.SkyBright)
                }
            };
            Grid.SetColumn(verPill, 1);
            verHeader.Children.Add(verPill);
            verBody.Children.Add(verHeader);

            _updateStatusTitle = new TextBlock
            {
                Text = "Обновления проверяются без телеметрии и идентификаторов устройства.",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                TextWrapping = TextWrapping.Wrap
            };
            _updateStatusDetail = new TextBlock
            {
                Text = "Нажмите «Проверить обновления», чтобы сверить манифест с сервером релизов.",
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.5,
                Foreground = StudioTokens.Brush(StudioTokens.InkSecondary),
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
                Background = StudioTokens.Brush(StudioTokens.ConfirmCodeBg),
                Margin = new Thickness(0, 10, 0, 0),
                Visibility = Visibility.Collapsed,
                Child = _updateProgressFill
            };
            statusStack.Children.Add(_updateProgressTrack);

            _updateStatusCard = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = StudioTokens.Brush(StudioTokens.ConfirmCodeBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.ConfirmCodeBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 12),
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

            // Card 2: Channel & Repository links
            var cfgCard = CreateSectionCard("Канал обновлений и репозиторий", 0);
            var cfgBody = (StackPanel)cfgCard.Child;

            CheckBox enableAutoUpdateCheck = CreateDarkCheckBox(
                "Автоматически проверять обновления каждые 6 часов в фоне",
                _workingSettings.EnableAutoUpdateCheck);
            enableAutoUpdateCheck.Margin = new Thickness(0, 0, 0, 12);
            enableAutoUpdateCheck.Checked += delegate { _workingSettings.EnableAutoUpdateCheck = true; };
            enableAutoUpdateCheck.Unchecked += delegate { _workingSettings.EnableAutoUpdateCheck = false; };
            cfgBody.Children.Add(enableAutoUpdateCheck);

            _manifestUrlBox = CreateDarkTextBox(AutoUpdater.DefaultManifestUrl);
            _manifestUrlBox.Text = string.IsNullOrWhiteSpace(_workingSettings.UpdateManifestUrl)
                ? AutoUpdater.DefaultManifestUrl
                : _workingSettings.UpdateManifestUrl;
            UIElement manifestField = WrapField("URL манифеста обновлений (только доверенный HTTPS)", _manifestUrlBox);
            cfgBody.Children.Add(manifestField);

            var repoRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 12, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            repoRow.Children.Add(new TextBlock
            {
                Text = "Репозиторий GitHub: ",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                Foreground = StudioTokens.Brush(StudioTokens.InkSecondary),
                VerticalAlignment = VerticalAlignment.Center
            });

            string slugDisplay = string.IsNullOrWhiteSpace(_workingSettings.GitHubRepoSlug)
                ? "не задан"
                : ("https://github.com/" + _workingSettings.GitHubRepoSlug.Trim());
            var repoLinkText = new TextBlock
            {
                Text = slugDisplay,
                FontFamily = StudioTokens.MonoFont,
                FontSize = 11.5,
                Foreground = StudioTokens.Brush(StudioTokens.SkyBright),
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
                Background = StudioTokens.Brush(StudioTokens.ColorFromHex(0xFF, 0x14, 0x17, 0x1E)),
                BorderBrush = StudioTokens.Brush(StudioTokens.DividerHairline),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(18, 0, 16, 0)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _footerStatusText = new TextBlock
            {
                Text = "Изменения ключей сохраняются мгновенно в защищённом хранилище Windows.",
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.5,
                Foreground = StudioTokens.Brush(StudioTokens.InkMuted),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(_footerStatusText, 0);
            grid.Children.Add(_footerStatusText);

            var btns = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0)
            };

            var cancelBtn = new SettingsPillButton("Отмена", false, false);
            cancelBtn.Margin = new Thickness(0, 0, 8, 0);
            cancelBtn.Clicked += delegate
            {
                if (!_isQaSnapshotMode) Close();
            };
            btns.Children.Add(cancelBtn);

            var saveBtn = new SettingsPillButton("Сохранить и применить", true, false);
            saveBtn.Clicked += OnSaveAndApplyClicked;
            btns.Children.Add(saveBtn);

            Grid.SetColumn(btns, 1);
            grid.Children.Add(btns);

            footer.Child = grid;
            return footer;
        }

        private void SelectTab(int index)
        {
            for (int i = 0; i < TabCount; i++)
            {
                if (_navButtons[i] != null)
                {
                    _navButtons[i].SetActive(i == index);
                }
                if (_tabPages[i] != null)
                {
                    _tabPages[i].Visibility = (i == index) ? Visibility.Visible : Visibility.Collapsed;
                }
            }

            if (index != TabIdxKb)
            {
                DisarmKbWipeConfirm();
            }

            if (index == TabIdxCli && !_cliProbedOnce && !_isQaSnapshotMode)
            {
                _cliProbedOnce = true;
                ProbeClaudeAsync(true);
                ProbeCodexAsync(true);
            }
            else if (index == TabIdxKb && !_isQaSnapshotMode)
            {
                RefreshKbListFromDisk();
            }
        }

        private void LoadEntriesFromVault()
        {
            _entries.Clear();
            try
            {
                List<ProviderKeyEntry> loaded = ProviderVault.LoadEntries();
                if (loaded != null)
                {
                    loaded.Sort(delegate(ProviderKeyEntry a, ProviderKeyEntry b)
                    {
                        return a.Priority.CompareTo(b.Priority);
                    });
                    _entries.AddRange(loaded);
                }
            }
            catch (Exception ex)
            {
                TrayLogger.Log("SETTINGS_VAULT_LOAD_ERR: " + ex.Message);
            }
        }

        private void RefreshKeyPoolUi()
        {
            if (_keyListView == null) return;

            int prevIndex = _keyListView.SelectedIndex;
            _keyListView.Items.Clear();

            if (_entries.Count == 0)
            {
                var emptyItem = new ListViewItem
                {
                    Focusable = false,
                    IsHitTestVisible = false,
                    Content = new TextBlock
                    {
                        Text = "Пул ключей пуст. Добавьте API-ключ ниже или подключите CLI-подписку на вкладке «CLI-подписки».",
                        FontFamily = StudioTokens.UiFont,
                        FontSize = 12.0,
                        Foreground = StudioTokens.Brush(StudioTokens.InkMuted),
                        TextWrapping = TextWrapping.Wrap,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(8, 12, 8, 12)
                    }
                };
                _keyListView.Items.Add(emptyItem);
            }
            else
            {
                for (int i = 0; i < _entries.Count; i++)
                {
                    _keyListView.Items.Add(BuildKeyPoolRowItem(_entries[i], i + 1));
                }

                if (prevIndex >= 0 && prevIndex < _entries.Count)
                {
                    _keyListView.SelectedIndex = prevIndex;
                }
                else
                {
                    _keyListView.SelectedIndex = 0;
                }
            }

            if (_navButtons[0] != null)
            {
                _navButtons[0].SetBadge(_entries.Count.ToString(CultureInfo.InvariantCulture));
            }
            RefreshActiveBrainBadge();
        }

        private ListViewItem BuildKeyPoolRowItem(ProviderKeyEntry entry, int orderIndex)
        {
            var grid = new Grid { Margin = new Thickness(2, 1, 2, 1) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30.0) });  // priority
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82.0) });  // provider badge
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) }); // label
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(132.0) }); // masked key
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60.0) });  // tier
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92.0) });  // status

            // Priority #
            var prioText = new TextBlock
            {
                Text = "#" + orderIndex.ToString(CultureInfo.InvariantCulture),
                FontFamily = StudioTokens.MonoFont,
                FontSize = 11.0,
                Foreground = StudioTokens.Brush(StudioTokens.InkMuted),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(prioText, 0);
            grid.Children.Add(prioText);

            // Provider pill
            Color provColor = ResolveProviderAccent(entry.Provider);
            var provPill = new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = StudioTokens.Brush(StudioTokens.ColorFromHex(0x28, provColor.R, provColor.G, provColor.B)),
                BorderBrush = StudioTokens.Brush(StudioTokens.ColorFromHex(0x66, provColor.R, provColor.G, provColor.B)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 2, 6, 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = FormatProviderShortName(entry.Provider),
                    FontFamily = StudioTokens.UiFont,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = StudioTokens.Brush(provColor)
                }
            };
            Grid.SetColumn(provPill, 1);
            grid.Children.Add(provPill);

            // Label + optional model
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
                FontSize = 12.0,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(entry.Enabled ? StudioTokens.InkPrimary : StudioTokens.InkMuted),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Grid.SetColumn(labelText, 2);
            grid.Children.Add(labelText);

            // Masked key via ProviderVault.MaskKeyForUi
            string masked = _isQaSnapshotMode
                ? MaskKeyFallback(entry.ApiKey)
                : ProviderVault.MaskKeyForUi(entry.ApiKey);
            var maskText = new TextBlock
            {
                Text = string.IsNullOrEmpty(masked) ? "(локально)" : masked,
                FontFamily = StudioTokens.MonoFont,
                FontSize = 11.0,
                Foreground = StudioTokens.Brush(StudioTokens.InkSecondary),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(maskText, 3);
            grid.Children.Add(maskText);

            // Tier badge
            string tier = (entry.DetectedTier ?? "unknown").Trim().ToLowerInvariant();
            string tierLabel = tier == "paid" ? "Paid" : (tier == "free" ? "Free" : "Авто");
            Color tierColor = tier == "paid" ? StudioTokens.EmeraldBright : (tier == "free" ? StudioTokens.SkyBright : StudioTokens.InkMuted);
            var tierBadge = new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = StudioTokens.Brush(StudioTokens.BadgeBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.ColorFromHex(0x55, tierColor.R, tierColor.G, tierColor.B)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 1, 6, 1),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = tierLabel,
                    FontFamily = StudioTokens.UiFont,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = StudioTokens.Brush(tierColor)
                }
            };
            Grid.SetColumn(tierBadge, 4);
            grid.Children.Add(tierBadge);

            // Cooldown / Enabled status
            long cooldownSec = GetEntryCooldownSec(entry);
            string statusText;
            Color statusColor;
            if (!entry.Enabled)
            {
                statusText = "Выкл";
                statusColor = StudioTokens.InkMuted;
            }
            else if (cooldownSec > 0L)
            {
                statusText = "Пауза " + cooldownSec.ToString(CultureInfo.InvariantCulture) + "с";
                statusColor = StudioTokens.AmberBright;
            }
            else
            {
                statusText = "Готов";
                statusColor = StudioTokens.EmeraldBright;
            }

            var statusStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            statusStack.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 6.0,
                Height = 6.0,
                Fill = StudioTokens.Brush(statusColor),
                Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            statusStack.Children.Add(new TextBlock
            {
                Text = statusText,
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.0,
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
                ShowProbeBanner(false, "Введите API-ключ (для локального Ollama включите разрешение локального адреса).");
                return;
            }

            if (!string.IsNullOrEmpty(baseUrl))
            {
                Uri parsedBase;
                if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out parsedBase) ||
                    !SecurityPolicy.IsAllowedAiEndpointUri(parsedBase, allowLoopback))
                {
                    ShowProbeBanner(false, "Недопустимый адрес сервера. Нужен HTTPS (или 127.0.0.1 при включённой галочке локального адреса).");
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
                ProviderVault.AddOrUpdateEntry(newEntry);
                ProviderVault.RegisterAllSecretsForScrubbing();
                LoadEntriesFromVault();
            }
            catch (Exception ex)
            {
                TrayLogger.Log("SETTINGS_ADD_KEY_ERR: " + ex.Message);
                ShowProbeBanner(false, "Не удалось сохранить ключ в защищённом хранилище Windows.");
                return;
            }

            // Immediately wipe plaintext secret from PasswordBox
            if (_addKeyPasswordBox != null) _addKeyPasswordBox.Clear();
            if (_addLabelBox != null) _addLabelBox.Text = string.Empty;
            if (_addBaseUrlBox != null) _addBaseUrlBox.Text = string.Empty;
            if (_addModelOverrideBox != null) _addModelOverrideBox.Text = string.Empty;
            if (_addAllowLoopbackCheck != null) _addAllowLoopbackCheck.IsChecked = false;

            RefreshKeyPoolUi();
            if (_entries.Count > 0 && _keyListView != null)
            {
                _keyListView.SelectedIndex = _entries.Count - 1;
            }
            ShowProbeBanner(true, "Ключ «" + label + "» сохранён в защищённом хранилище Windows и добавлен в пул.");
        }

        private void OnDeleteSelectedKeyClicked()
        {
            ProviderKeyEntry selected = GetSelectedEntry();
            if (selected == null) return;

            try
            {
                ProviderVault.RemoveEntry(selected.Id);
                LoadEntriesFromVault();
                RefreshKeyPoolUi();
                ShowProbeBanner(true, "Ключ удалён из защищённого пула.");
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
                TrayLogger.Log("SETTINGS_SAVE_VAULT_ERR: " + ex.Message);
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
                            : "Ключ не прошёл проверку. Проверьте токен и доступ к сети.";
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
                _probeBanner.Background = StudioTokens.Brush(StudioTokens.EmeraldSurface);
                _probeBanner.BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder);
                _probeBannerText.Foreground = StudioTokens.Brush(StudioTokens.EmeraldBright);
            }
            else
            {
                _probeBanner.Background = StudioTokens.Brush(StudioTokens.CoralSurface);
                _probeBanner.BorderBrush = StudioTokens.Brush(StudioTokens.CoralBorder);
                _probeBannerText.Foreground = StudioTokens.Brush(StudioTokens.CoralBright);
            }
        }

        private void ProbeClaudeAsync(bool useCacheIfFresh = false)
        {
            if (!useCacheIfFresh)
            {
                try { CliBridgeProvider.ResetBridgeCircuitBreaker(CliBridgeProvider.BridgeClaude); } catch { }
                RefreshActiveBrainBadge();
                SetFooterStatus("Блокировка Claude Code CLI сброшена — выполняю живую проверку…");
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

        private void ProbeCodexAsync(bool useCacheIfFresh = false)
        {
            if (!useCacheIfFresh)
            {
                try { CliBridgeProvider.ResetBridgeCircuitBreaker(CliBridgeProvider.BridgeCodex); } catch { }
                RefreshActiveBrainBadge();
                SetFooterStatus("Блокировка OpenAI Codex CLI сброшена — выполняю живую проверку…");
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
                return "Блокировка · " + hrs.ToString(CultureInfo.InvariantCulture) + "ч";
            }
            if (remainingSec >= 60)
            {
                int mins = (remainingSec + 30) / 60;
                return "Блокировка · " + mins.ToString(CultureInfo.InvariantCulture) + "м";
            }
            if (remainingSec > 0)
            {
                return "Пауза · " + remainingSec.ToString(CultureInfo.InvariantCulture) + "с";
            }
            return "Блокировка";
        }

        private static void UpdateRailCliFromStatus(
            string bridgeName,
            System.Windows.Shapes.Ellipse dot,
            TextBlock stateText,
            CliBridgeStatus status)
        {
            if (IsCliBridgeOnCooldown(bridgeName))
            {
                UpdateRailCliVisual(dot, stateText, "Блокировка", StudioTokens.CoralBright);
            }
            else if (status != null && status.Installed && status.LoggedIn)
            {
                UpdateRailCliVisual(dot, stateText, "Активен", StudioTokens.EmeraldBright);
            }
            else if (status != null && status.Installed)
            {
                UpdateRailCliVisual(dot, stateText, "Вход", StudioTokens.AmberBright);
            }
            else
            {
                UpdateRailCliVisual(dot, stateText, "Не найден", StudioTokens.InkMuted);
            }
        }

        private void RefreshCliNavBadge()
        {
            if (_navButtons[1] == null) return;
            int activeCount = (_claudeLoggedIn ? 1 : 0) + (_codexLoggedIn ? 1 : 0);
            _navButtons[1].SetBadge(activeCount > 0
                ? (activeCount.ToString(CultureInfo.InvariantCulture) + " CLI")
                : "CLI");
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

            if (resetBtn != null)
            {
                resetBtn.Visibility = onCooldown ? Visibility.Visible : Visibility.Collapsed;
            }

            if (status == null || !status.Installed)
            {
                string notInstalledMsg = displayName + " не найден в системе. Установите официальный CLI и нажмите «Проверить».";
                if (onCooldown && !string.IsNullOrWhiteSpace(cbNotice))
                {
                    notInstalledMsg = cbNotice + "\n" + notInstalledMsg;
                }
                SetCliCardStatus(
                    badge,
                    badgeText,
                    metaText,
                    false,
                    false,
                    onCooldown,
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
                    : ("Временная блокировка (" + (string.IsNullOrWhiteSpace(cbReason) ? "cooldown" : cbReason) + ").");
                string fullMsg = "Автообход активен: " + noticeLine +
                    "\nНажмите «Сбросить блокировку» или «Проверить» после исправления." + pathPart;
                SetCliCardStatus(
                    badge,
                    badgeText,
                    metaText,
                    true,
                    false,
                    true,
                    FormatCircuitCooldownBadge(cbRemSec),
                    fullMsg);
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
                badge.Background = StudioTokens.Brush(StudioTokens.CoralSurface);
                badge.BorderBrush = StudioTokens.Brush(StudioTokens.CoralBorder);
                badgeText.Foreground = StudioTokens.Brush(StudioTokens.CoralBright);
            }
            else if (installed && loggedIn)
            {
                badge.Background = StudioTokens.Brush(StudioTokens.EmeraldSurface);
                badge.BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder);
                badgeText.Foreground = StudioTokens.Brush(StudioTokens.EmeraldBright);
            }
            else if (installed)
            {
                badge.Background = StudioTokens.Brush(StudioTokens.AmberSurface);
                badge.BorderBrush = StudioTokens.Brush(StudioTokens.AmberBorder);
                badgeText.Foreground = StudioTokens.Brush(StudioTokens.AmberBright);
            }
            else
            {
                badge.Background = StudioTokens.Brush(StudioTokens.BadgeBg);
                badge.BorderBrush = StudioTokens.Brush(StudioTokens.BadgeBorder);
                badgeText.Foreground = StudioTokens.Brush(StudioTokens.InkMuted);
            }
        }

        private void OnResetCliCircuitBreakerClicked(string bridgeName)
        {
            try
            {
                CliBridgeProvider.ResetBridgeCircuitBreaker(bridgeName);
            }
            catch { }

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
                if (claudeTripped || !codexTripped)
                {
                    CliBridgeProvider.ResetBridgeCircuitBreaker(CliBridgeProvider.BridgeClaude);
                }
                if (codexTripped || !claudeTripped)
                {
                    CliBridgeProvider.ResetBridgeCircuitBreaker(CliBridgeProvider.BridgeCodex);
                }
            }
            catch { }

            RefreshActiveBrainBadge();
            if (claudeTripped)
            {
                ProbeClaudeAsync(false);
            }
            if (codexTripped)
            {
                ProbeCodexAsync(false);
            }
            if (!claudeTripped && !codexTripped)
            {
                SetFooterStatus("Блокировки CLI сброшены.");
            }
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

                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/k " + command,
                    UseShellExecute = true
                };
                Process.Start(psi);
                SetFooterStatus("Открыто окно терминала для входа в " + cliName + ". После входа нажмите «Проверить».");
            }
            catch (Exception ex)
            {
                TrayLogger.Log("SETTINGS_CLI_LOGIN_ERR: " + ex.Message);
                SetFooterStatus("Не удалось запустить терминал для входа в " + cliName + ".");
            }
        }

        private void OnCheckUpdatesClicked()
        {
            if (_checkUpdateBtn != null)
            {
                _checkUpdateBtn.SetDisabled(true);
                _checkUpdateBtn.SetLabel("Проверка…");
            }
            if (_installUpdateBtn != null) _installUpdateBtn.SetDisabled(true);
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
                    UpdateStatusDisplay(false, "Недопустимый URL манифеста.", "Разрешены только доверенные HTTPS-адреса GitHub и Cloudflare Workers.");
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
                            ? "Нажмите «Установить» для загрузки, проверки SHA-256 и безопасного обновления."
                            : manifest.ReleaseNotesRu;
                        UpdateStatusDisplay(true, statusRu, notes);
                        if (_installUpdateBtn != null) _installUpdateBtn.SetDisabled(false);
                    }
                    else
                    {
                        UpdateStatusDisplay(true, statusRu, "Текущая версия: v" + AutoUpdater.CurrentVersion + ".");
                        if (_installUpdateBtn != null) _installUpdateBtn.SetDisabled(true);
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
            UpdateStatusDisplay(true, "Загрузка Skydive v" + target.Version + "…", "Проверка контрольной суммы SHA-256 и целостности файла.");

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
                            if (Application.Current != null)
                            {
                                Application.Current.Shutdown();
                            }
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

        // ---- Tab 4 (index 3): Profile & Personal Knowledge Base Logic ----

        private void LoadKbDocumentSafe()
        {
            if (_isQaSnapshotMode) return;
            try
            {
                _kbCachedDoc = PersonalKnowledgeBase.Load();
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

        private void OnWindowsAutoStartToggled(bool enable)
        {
            if (_isQaSnapshotMode || _suppressAutoStartToggle) return;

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
                SetFooterStatus(enable
                    ? "Автозапуск с Windows включён (независимо от AntiGravity/IDE)."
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
                    (string.IsNullOrWhiteSpace(err) ? "ошибка реестра" : SecurityPolicy.ScrubSecretsForLog(err)));
            }
        }

        private void RefreshProceduralSkillsCountUi()
        {
            int count = 0;
            if (_isQaSnapshotMode)
            {
                count = 2;
            }
            else
            {
                try { count = ProceduralSkillMemory.GetCount(); } catch { count = 0; }
            }

            if (_skillsCountBadgeText != null)
            {
                _skillsCountBadgeText.Text = FormatSkillsCountRu(count);
            }
        }

        private static string FormatSkillsCountRu(int count)
        {
            if (count <= 0) return "0 алгоритмов";
            int mod100 = count % 100;
            int mod10 = count % 10;
            if (mod100 >= 11 && mod100 <= 14)
            {
                return count.ToString(CultureInfo.InvariantCulture) + " алгоритмов";
            }
            if (mod10 == 1)
            {
                return count.ToString(CultureInfo.InvariantCulture) + " алгоритм";
            }
            if (mod10 >= 2 && mod10 <= 4)
            {
                return count.ToString(CultureInfo.InvariantCulture) + " алгоритма";
            }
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
                ShowKbStatusBanner(true, "Выученные алгоритмы полностью очищены.");
                SetFooterStatus("Память выученных алгоритмов очищена.");
            }
            else
            {
                ShowKbStatusBanner(false, "Ошибка очистки алгоритмов: " +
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
            if (mod100 >= 11 && mod100 <= 14)
            {
                return count.ToString(CultureInfo.InvariantCulture) + " записей";
            }
            if (mod10 == 1)
            {
                return count.ToString(CultureInfo.InvariantCulture) + " запись";
            }
            if (mod10 >= 2 && mod10 <= 4)
            {
                return count.ToString(CultureInfo.InvariantCulture) + " записи";
            }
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
                if (!string.IsNullOrEmpty(f) && f.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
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
                            app.WindowTitleHint,
                            app.Notes);
                        _kbListView.Items.Add(BuildKbListRowItem(
                            "app",
                            app.Id,
                            "Приложение",
                            StudioTokens.EmeraldBright,
                            title,
                            details,
                            kindLabel,
                            StudioTokens.InkSecondary,
                            false));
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
                        string launchDetail = FormatPluginLaunchDetail(plg.HowToOpen, plg.PathOrCommand);
                        string details = JoinNonEmpty(" · ",
                            launchDetail,
                            plg.Purpose,
                            aliasSummary);
                        _kbListView.Items.Add(BuildKbListRowItem(
                            "plugin",
                            plg.Id,
                            "Плагин",
                            StudioTokens.SkyBright,
                            title,
                            details,
                            tool,
                            StudioTokens.SkyBright,
                            false));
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
                        string details = JoinNonEmpty(" · ",
                            cnt.HandleOrChatName,
                            cnt.AccountHint,
                            cnt.Notes,
                            aliasSummary);
                        _kbListView.Items.Add(BuildKbListRowItem(
                            "contact",
                            cnt.Id,
                            "Контакт",
                            StudioTokens.WakeTealBright,
                            title,
                            details,
                            messenger,
                            StudioTokens.WakeTealBright,
                            false));
                        shownCount++;
                    }
                }

                if ((filter == "all" || filter == "account") && doc.Accounts != null)
                {
                    for (int i = 0; i < doc.Accounts.Count; i++)
                    {
                        KbAccountEntry acc = doc.Accounts[i];
                        if (acc == null) continue;
                        string svcText = JoinCompactList(acc.Services, 3);
                        string title = string.IsNullOrWhiteSpace(acc.Alias) ? (acc.Login ?? "(аккаунт)") : acc.Alias.Trim();
                        if (!MatchesKbSearch(searchQuery, title, svcText, acc.Login, acc.Notes, "аккаунт", "сейф"))
                        {
                            continue;
                        }
                        string pwDisplay = acc.HasPassword ? "пароль: ••••••" : "без пароля";
                        string details = JoinNonEmpty(" · ", svcText, acc.Login, pwDisplay, acc.Notes);
                        _kbListView.Items.Add(BuildKbListRowItem(
                            "account",
                            acc.Id,
                            "Аккаунт",
                            StudioTokens.AmberBright,
                            title,
                            details,
                            acc.HasPassword ? "•••••• Сейф" : "логин",
                            acc.HasPassword ? StudioTokens.EmeraldBright : StudioTokens.InkMuted,
                            acc.HasPassword));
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
                            "fact",
                            fact.Id,
                            "Факт",
                            StudioTokens.CalmHintInk,
                            title,
                            details,
                            categoryLabel,
                            StudioTokens.InkMuted,
                            false));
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
                    emptyMsg = "База знаний пуста. Расскажите о себе выше и нажмите «Собрать базу ИИ» или «Сканировать ПК».";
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
                        FontSize = 11.5,
                        Foreground = StudioTokens.Brush(StudioTokens.InkMuted),
                        TextWrapping = TextWrapping.Wrap,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(8, 28, 8, 28)
                    }
                });
            }
        }

        private static ListViewItem BuildKbListRowItem(
            string categoryKey,
            string entryId,
            string categoryLabelRu,
            Color categoryAccent,
            string title,
            string details,
            string rightTag,
            Color rightTagAccent,
            bool highlightRightPill)
        {
            var grid = new Grid { Margin = new Thickness(2, 1, 2, 1) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82.0) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160.0) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var catPill = new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = StudioTokens.Brush(StudioTokens.ColorFromHex(0x28, categoryAccent.R, categoryAccent.G, categoryAccent.B)),
                BorderBrush = StudioTokens.Brush(StudioTokens.ColorFromHex(0x66, categoryAccent.R, categoryAccent.G, categoryAccent.B)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 1, 6, 1),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = categoryLabelRu ?? string.Empty,
                    FontFamily = StudioTokens.UiFont,
                    FontSize = 10.0,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = StudioTokens.Brush(categoryAccent)
                }
            };
            Grid.SetColumn(catPill, 0);
            grid.Children.Add(catPill);

            var titleText = new TextBlock
            {
                Text = title ?? string.Empty,
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Grid.SetColumn(titleText, 1);
            grid.Children.Add(titleText);

            var detailText = new TextBlock
            {
                Text = details ?? string.Empty,
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.0,
                Foreground = StudioTokens.Brush(StudioTokens.InkSecondary),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Grid.SetColumn(detailText, 2);
            grid.Children.Add(detailText);

            if (!string.IsNullOrWhiteSpace(rightTag))
            {
                var rightPill = new Border
                {
                    CornerRadius = new CornerRadius(5),
                    Background = StudioTokens.Brush(highlightRightPill ? StudioTokens.EmeraldSurface : StudioTokens.BadgeBg),
                    BorderBrush = StudioTokens.Brush(highlightRightPill
                        ? StudioTokens.EmeraldBorder
                        : StudioTokens.ColorFromHex(0x48, rightTagAccent.R, rightTagAccent.G, rightTagAccent.B)),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(6, 1, 6, 1),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = rightTag.Trim(),
                        FontFamily = StudioTokens.MonoFont,
                        FontSize = 10.0,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = StudioTokens.Brush(rightTagAccent)
                    }
                };
                Grid.SetColumn(rightPill, 3);
                grid.Children.Add(rightPill);
            }

            return new ListViewItem
            {
                Tag = new KbRowTag
                {
                    Category = categoryKey,
                    Id = entryId,
                    DisplayName = title
                },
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
                _kbStatusBanner.Background = StudioTokens.Brush(StudioTokens.EmeraldSurface);
                _kbStatusBanner.BorderBrush = StudioTokens.Brush(StudioTokens.EmeraldBorder);
                _kbStatusBannerText.Foreground = StudioTokens.Brush(StudioTokens.EmeraldBright);
            }
            else
            {
                _kbStatusBanner.Background = StudioTokens.Brush(StudioTokens.CoralSurface);
                _kbStatusBanner.BorderBrush = StudioTokens.Brush(StudioTokens.CoralBorder);
                _kbStatusBannerText.Foreground = StudioTokens.Brush(StudioTokens.CoralBright);
            }
        }

        private void SetKbButtonsBusy(bool busy, string compileLabel, string scanLabel)
        {
            if (_kbCompileBtn != null)
            {
                _kbCompileBtn.SetDisabled(busy);
                _kbCompileBtn.SetLabel(string.IsNullOrEmpty(compileLabel) ? "Собрать базу ИИ" : compileLabel);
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
            if (_kbWipeBtn != null)
            {
                _kbWipeBtn.SetLabel("Очистить");
            }
        }

        private void OnKbCompileClicked()
        {
            if (_isQaSnapshotMode) return;
            DisarmKbWipeConfirm();
            string rawPrompt = (_kbPromptBox != null ? _kbPromptBox.Text : string.Empty).Trim();
            if (string.IsNullOrEmpty(rawPrompt))
            {
                ShowKbStatusBanner(false, "Опишите приложения, плагины, контакты или аккаунты перед сборкой базы.");
                return;
            }

            SetKbButtonsBusy(true, "Сборка ИИ…", "Сканировать ПК");
            ShowKbStatusBanner(true, "Перехватываю пароли локально в сейф Windows и собираю базу знаний через ИИ…");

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
                        SummaryRu = "Ошибка сборки базы знаний.",
                        ErrorDetail = SecurityPolicy.ScrubSecretsForLog(ex.Message)
                    };
                }

                if (_isClosed) return;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_isClosed) return;
                    SetKbButtonsBusy(false, "Собрать базу ИИ", "Сканировать ПК");

                    if (res != null && res.Ok)
                    {
                        // Immediately wipe raw prompt so any typed password never lingers in UI memory
                        if (_kbPromptBox != null) _kbPromptBox.Text = string.Empty;
                        RefreshKbListFromDisk();

                        string summary = !string.IsNullOrWhiteSpace(res.SummaryRu)
                            ? res.SummaryRu
                            : string.Format(
                                CultureInfo.InvariantCulture,
                                "База обновлена · Прил: {0}, плагины: {1}, контакты: {2}, аккаунты: {3} (в сейфе: {4}), факты: {5}",
                                res.AddedOrUpdatedApps,
                                res.AddedOrUpdatedPlugins,
                                res.AddedOrUpdatedContacts,
                                res.AddedOrUpdatedAccounts,
                                res.VaultedPasswordsCount,
                                res.AddedOrUpdatedFacts);
                        if (!string.IsNullOrWhiteSpace(res.UsedModel))
                        {
                            summary = summary + " · " + res.UsedModel.Trim();
                        }
                        ShowKbStatusBanner(true, summary);
                        SetFooterStatus("Персональная база знаний обновлена и сохранена локально.");
                    }
                    else
                    {
                        string errMsg = (res != null && !string.IsNullOrWhiteSpace(res.SummaryRu))
                            ? res.SummaryRu
                            : "Не удалось собрать базу знаний через ИИ.";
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
            SetKbButtonsBusy(true, "Собрать базу ИИ", "Сканирование…");
            ShowKbStatusBanner(true, "Сканирую ярлыки меню Пуск, рабочий стол, браузеры и открытые окна…");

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
                    SetKbButtonsBusy(false, "Собрать базу ИИ", "Сканировать ПК");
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
                        SetFooterStatus("Сканирование окружения ПК завершено.");
                    }
                    else
                    {
                        ShowKbStatusBanner(
                            false,
                            (res != null && !string.IsNullOrWhiteSpace(res.SummaryRu))
                                ? res.SummaryRu
                                : "Не удалось просканировать окружение ПК.");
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
                    Title = "Импорт персональной базы знаний (JSON)",
                    Filter = "JSON файлы (*.json)|*.json|Все файлы (*.*)|*.*",
                    CheckFileExists = true,
                    Multiselect = false
                };

                bool? chosen = dlg.ShowDialog(this);
                if (chosen != true || string.IsNullOrWhiteSpace(dlg.FileName)) return;

                string fullPath = Path.GetFullPath(dlg.FileName);
                if (SecurityPolicy.HasReparsePointInHierarchy(fullPath))
                {
                    ShowKbStatusBanner(false, "Импорт отклонён: путь содержит символическую ссылку или junction.");
                    return;
                }

                var fi = new FileInfo(fullPath);
                if (!fi.Exists || fi.Length <= 0L || fi.Length > 4L * 1024L * 1024L)
                {
                    ShowKbStatusBanner(false, "Файл импорта пустой или превышает допустимый размер (4 МБ).");
                    return;
                }

                string json = File.ReadAllText(fullPath, new System.Text.UTF8Encoding(false));
                string err;
                bool ok = PersonalKnowledgeBase.ImportSafeJson(json, true, out err);
                RefreshKbListFromDisk();

                if (ok)
                {
                    ShowKbStatusBanner(true, "Импорт завершён: данные из «" + Path.GetFileName(fullPath) + "» объединены с базой.");
                    SetFooterStatus("Записи импортированы в локальную базу знаний.");
                }
                else
                {
                    ShowKbStatusBanner(false, "Ошибка импорта: " + (string.IsNullOrWhiteSpace(err) ? "некорректный JSON" : SecurityPolicy.ScrubSecretsForLog(err)));
                }
            }
            catch (Exception ex)
            {
                TrayLogger.Log("SETTINGS_KB_IMPORT_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                ShowKbStatusBanner(false, "Не удалось прочитать файл импорта.");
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
                    Title = "Экспорт персональной базы знаний без паролей",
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
                    ShowKbStatusBanner(false, "Экспорт отклонён: путь содержит символическую ссылку или junction.");
                    return;
                }

                File.WriteAllText(fullPath, safeJson ?? "{}", new System.Text.UTF8Encoding(false));
                ShowKbStatusBanner(true, "Безопасный экспорт без паролей сохранён: " + Path.GetFileName(fullPath));
                SetFooterStatus("База знаний экспортирована без паролей.");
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

            // Dark-mode inline 2-click confirmation (no jarring light-mode Win32 MessageBox)
            if (!_kbWipeConfirmArmed)
            {
                _kbWipeConfirmArmed = true;
                if (_kbWipeBtn != null)
                {
                    _kbWipeBtn.SetLabel("Точно очистить?");
                }
                ShowKbStatusBanner(false, "Нажмите «Точно очистить?» ещё раз в течение 5 сек для удаления всей базы и сохранённых паролей.");

                if (_kbWipeResetTimer != null)
                {
                    try { _kbWipeResetTimer.Stop(); } catch { }
                }
                _kbWipeResetTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(5.0)
                };
                _kbWipeResetTimer.Tick += delegate
                {
                    DisarmKbWipeConfirm();
                };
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
                ShowKbStatusBanner(true, "Персональная база знаний и локальный сейф паролей полностью очищены.");
                SetFooterStatus("Персональная база знаний очищена.");
            }
            else
            {
                ShowKbStatusBanner(false, "Ошибка очистки базы: " + (string.IsNullOrWhiteSpace(err) ? "неизвестная ошибка" : err));
            }
        }

        private void OnKbSaveAccountClicked()
        {
            if (_isQaSnapshotMode) return;
            DisarmKbWipeConfirm();

            string alias = (_kbAccAliasBox != null ? _kbAccAliasBox.Text : string.Empty).Trim();
            string servicesRaw = (_kbAccServicesBox != null ? _kbAccServicesBox.Text : string.Empty).Trim();
            string login = (_kbAccLoginBox != null ? _kbAccLoginBox.Text : string.Empty).Trim();
            string plainPassword = _kbAccPasswordBox != null ? _kbAccPasswordBox.Password : string.Empty;

            if (string.IsNullOrEmpty(alias) && string.IsNullOrEmpty(login))
            {
                ShowKbStatusBanner(false, "Укажите название или логин аккаунта для сохранения.");
                return;
            }
            if (string.IsNullOrEmpty(alias))
            {
                alias = login;
            }

            var servicesList = new List<string>();
            if (!string.IsNullOrEmpty(servicesRaw))
            {
                string[] parts = servicesRaw.Split(new char[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    string svc = parts[i].Trim();
                    if (!string.IsNullOrEmpty(svc) && !servicesList.Contains(svc))
                    {
                        servicesList.Add(svc);
                    }
                }
            }

            bool hasPw = !string.IsNullOrEmpty(plainPassword);
            var entry = new KbAccountEntry
            {
                Id = "acc_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Alias = alias,
                Services = servicesList,
                Login = login,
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

            // Always wipe PasswordBox immediately after save attempt (ZERO secret retention in UI)
            if (_kbAccPasswordBox != null) _kbAccPasswordBox.Clear();

            if (!ok)
            {
                ShowKbStatusBanner(false, "Не удалось сохранить аккаунт: " + (string.IsNullOrWhiteSpace(err) ? "ошибка локального сейфа" : err));
                return;
            }

            if (_kbAccAliasBox != null) _kbAccAliasBox.Text = string.Empty;
            if (_kbAccServicesBox != null) _kbAccServicesBox.Text = string.Empty;
            if (_kbAccLoginBox != null) _kbAccLoginBox.Text = string.Empty;

            RefreshKbListFromDisk();
            ShowKbStatusBanner(
                true,
                "Аккаунт «" + alias + "» сохранён" + (hasPw ? " · пароль зашифрован в локальном сейфе Windows (••••••)." : " (без пароля)."));
            SetFooterStatus("Аккаунт добавлен в локальный сейф Windows.");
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
                ShowKbStatusBanner(false, "Выберите запись в списке «Сохранённые знания» для удаления.");
                return;
            }

            string err;
            bool ok = false;
            try
            {
                if (string.Equals(tag.Category, "account", StringComparison.OrdinalIgnoreCase))
                {
                    ok = PersonalKnowledgeBase.DeleteAccount(tag.Id, out err);
                }
                else
                {
                    ok = PersonalKnowledgeBase.DeleteEntryById(tag.Category, tag.Id, out err);
                }
            }
            catch (Exception ex)
            {
                err = SecurityPolicy.ScrubSecretsForLog(ex.Message);
            }

            RefreshKbListFromDisk();
            if (ok)
            {
                ShowKbStatusBanner(true, "Запись «" + (tag.DisplayName ?? tag.Id) + "» удалена.");
            }
            else
            {
                ShowKbStatusBanner(false, "Не удалось удалить запись: " + (string.IsNullOrWhiteSpace(err) ? "ошибка" : err));
            }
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

        private void OnKbDictateClicked()
        {
            if (_isQaSnapshotMode) return;
            DisarmKbWipeConfirm();

            if (_kbDictationActive)
            {
                _kbDictationActive = false;
                WaveInRecorder activeRec = _kbDictationRecorder;
                _kbDictationRecorder = null;

                if (_kbDictateBtn != null)
                {
                    _kbDictateBtn.SetDisabled(true);
                    _kbDictateBtn.SetLabel("Распознаю…");
                }
                ShowKbStatusBanner(true, "Завершаю запись и распознаю финальный фрагмент…");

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
                        if (!_kbDictationDrainRunning)
                        {
                            shouldFinishNow = true;
                        }
                    }

                    if (shouldFinishNow)
                    {
                        FinishKbDictationUiOnDispatcher();
                    }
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

            _kbDictationActive = true;
            SetMicPaused(true);
            SetKbButtonsBusy(true, "Собрать базу ИИ", "Сканировать ПК");

            if (_kbDictateBtn != null)
            {
                _kbDictateBtn.SetDisabled(false);
                _kbDictateBtn.SetLabel("Стоп запись");
            }
            ShowKbStatusBanner(
                true,
                "Запись голоса (непрерывно)… Делайте паузы спокойно — запись завершится только по «Стоп запись». Не диктуйте пароли вслух!");

            var rec = new WaveInRecorder();
            rec.ContinuousMode = true;
            rec.DialogActiveMode = true;
            rec.FastBargeInMode = false;
            rec.RecordingFinished += OnKbDictationRecordingFinished;
            rec.ErrorOccurred += OnKbDictationError;
            _kbDictationRecorder = rec;

            ThreadPool.QueueUserWorkItem(delegate
            {
                // Brief pause lets tray WaveInRecorder release hWaveIn cleanly without MMSYSERR_ALLOCATED
                Thread.Sleep(120);
                if (_isClosed || !_kbDictationActive || !object.ReferenceEquals(_kbDictationRecorder, rec))
                {
                    try { rec.Dispose(); } catch { }
                    SetMicPaused(false);
                    return;
                }

                bool started = false;
                try
                {
                    started = rec.Start();
                }
                catch { }

                if (!started)
                {
                    try { rec.Dispose(); } catch { }
                    if (object.ReferenceEquals(_kbDictationRecorder, rec))
                    {
                        _kbDictationRecorder = null;
                    }
                    SetMicPaused(false);
                    if (_isClosed) return;
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (_isClosed) return;
                        _kbDictationActive = false;
                        SetKbButtonsBusy(false, "Собрать базу ИИ", "Сканировать ПК");
                        if (_kbDictateBtn != null)
                        {
                            _kbDictateBtn.SetDisabled(false);
                            _kbDictateBtn.SetLabel("Надиктовать");
                        }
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
                SetKbButtonsBusy(false, "Собрать базу ИИ", "Сканировать ПК");
                if (_kbDictateBtn != null)
                {
                    _kbDictateBtn.SetDisabled(false);
                    _kbDictateBtn.SetLabel("Надиктовать");
                }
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
                    if (doneAfterDrain)
                    {
                        FinishKbDictationUiOnDispatcher();
                    }
                    return;
                }

                bool usedLocalOffline = false;
                long asrMs = 0L;
                string transcript = string.Empty;

                // 1. Prefer 100% local offline ASR first (zero audio upload to cloud)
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

                // 2. Fall back to cloud Gemini/OpenAI ASR only when local offline ASR is unavailable
                if (string.IsNullOrEmpty(transcript) && !_isClosed && !token.IsCancellationRequested)
                {
                    try
                    {
                        using (var asrClient = new GeminiClient())
                        {
                            asrClient.ActiveSettings = settingsSnap;
                            string cloudRes = asrClient.TranscribeRussianAudio(nextWav, token, out asrMs);
                            if (!string.IsNullOrWhiteSpace(cloudRes))
                            {
                                transcript = cloudRes.Trim();
                            }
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
                        if (_kbPromptBox != null)
                        {
                            string existing = (_kbPromptBox.Text ?? string.Empty).TrimEnd();
                            _kbPromptBox.Text = string.IsNullOrEmpty(existing)
                                ? capturedText
                                : (existing + " " + capturedText);
                            _kbPromptBox.CaretIndex = _kbPromptBox.Text.Length;
                        }

                        if (_kbDictationActive)
                        {
                            string liveMsg = capturedLocal
                                ? string.Format(
                                    CultureInfo.InvariantCulture,
                                    "Распознано локально ({0} мс) · запись продолжается, нажмите «Стоп запись» по завершении.",
                                    capturedMs)
                                : string.Format(
                                    CultureInfo.InvariantCulture,
                                    "Распознано через облако ({0} мс) · запись продолжается. Не диктуйте пароли вслух!",
                                    capturedMs);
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
                SetKbButtonsBusy(false, "Собрать базу ИИ", "Сканировать ПК");
                if (_kbDictateBtn != null)
                {
                    _kbDictateBtn.SetDisabled(false);
                    _kbDictateBtn.SetLabel("Надиктовать");
                }

                if (appended > 0)
                {
                    string modeText;
                    if (usedLocal && !usedCloud)
                    {
                        modeText = "Распознано локально";
                    }
                    else if (usedCloud && !usedLocal)
                    {
                        modeText = "Распознано через облако (не диктуйте пароли вслух)";
                    }
                    else
                    {
                        modeText = "Распознано локально и через облако";
                    }
                    ShowKbStatusBanner(true, modeText + ". Проверьте текст и нажмите «Собрать базу ИИ».");
                }
                else
                {
                    ShowKbStatusBanner(false, "Речь не обнаружена. Проверьте микрофон, локальный ASR или API-ключ.");
                }
            }));
        }

        private void StopAndCleanupKbDictationOnClose()
        {
            _kbDictationActive = false;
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
                        UpdateStatusDisplay(false, "Недопустимый URL манифеста.", "Укажите доверенный HTTPS-адрес GitHub или Cloudflare Workers.");
                        SetFooterStatus("Сохранение отменено: проверьте URL манифеста обновлений.");
                        return;
                    }
                    _workingSettings.UpdateManifestUrl = parsed.AbsoluteUri;
                }
            }

            if (_addKeyPasswordBox != null)
            {
                _addKeyPasswordBox.Clear();
            }
            if (_kbAccPasswordBox != null)
            {
                _kbAccPasswordBox.Clear();
            }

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

        private Border BuildFailoverBanner()
        {
            var banner = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = StudioTokens.Brush(StudioTokens.AmberSurface),
                BorderBrush = StudioTokens.Brush(StudioTokens.AmberBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(16, 10, 16, 0),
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
                FontSize = 11.5,
                LineHeight = 16.5,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.AmberBright),
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.None,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_failoverBannerText, 1);
            row.Children.Add(_failoverBannerText);

            var resetBtn = new SettingsPillButton("Сбросить блокировку", false, false);
            resetBtn.Margin = new Thickness(10, 0, 0, 0);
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
            if (cur == "claude-sonnet-5-6" || cur == "claude-haiku-5-5" || cur == "claude-opus-5-5")
            {
                return cur;
            }
            return "claude-sonnet-5-6";
        }

        private static string InitCodexModelChoice(string smartModel, string fastModel)
        {
            string curSmart = (smartModel ?? string.Empty).Trim().ToLowerInvariant();
            string curFast = (fastModel ?? string.Empty).Trim().ToLowerInvariant();
            if (curSmart == "gpt-6.3-astra" && (curFast == "gpt-6.3-astra" || curFast.Length == 0))
            {
                return "gpt-6.3-astra";
            }
            if (curSmart == "gpt-6.2-astra")
            {
                return "gpt-6.2-astra";
            }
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
                _activeBrainPill.Background = StudioTokens.Brush(isFailover ? StudioTokens.AmberSurface : StudioTokens.EmeraldSurface);
                _activeBrainPill.BorderBrush = StudioTokens.Brush(isFailover ? StudioTokens.AmberBorder : StudioTokens.EmeraldBorder);
                _activeBrainPill.ToolTip = string.IsNullOrWhiteSpace(tooltip) ? null : tooltip;
            }
            if (_activeBrainDot != null)
            {
                _activeBrainDot.Fill = StudioTokens.Brush(isFailover ? StudioTokens.AmberBright : StudioTokens.EmeraldBright);
            }
            if (_activeBrainBadgeText != null)
            {
                _activeBrainBadgeText.Foreground = StudioTokens.Brush(isFailover ? StudioTokens.AmberBright : StudioTokens.EmeraldBright);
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
                try
                {
                    badge = ProviderRouter.GetActiveBrainBadgeText(_workingSettings);
                }
                catch
                {
                    badge = "Авто";
                }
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
            if (_footerStatusText != null)
            {
                _footerStatusText.Text = text ?? string.Empty;
            }
        }

        // ---- Studio Forge Obsidian Dark WPF Control Builders ----

        private static Border CreateSectionCard(string headerTitle, double bottomMargin)
        {
            var stack = new StackPanel { Orientation = Orientation.Vertical };
            if (!string.IsNullOrEmpty(headerTitle))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = headerTitle,
                    FontFamily = StudioTokens.UiFont,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                    Margin = new Thickness(0, 0, 0, 8)
                });
            }

            return new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = StudioTokens.Brush(StudioTokens.ElevatedBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.BorderTranslucent),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 9, 12, 9),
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
                FontSize = 11.0,
                Foreground = StudioTokens.Brush(StudioTokens.InkMuted),
                Margin = new Thickness(0, 0, 0, 4)
            });
            stack.Children.Add(control);
            return stack;
        }

        private static TextBox CreateDarkTextBox(string tooltipHint)
        {
            return new TextBox
            {
                Height = 31.0,
                Background = StudioTokens.Brush(StudioTokens.ConfirmCodeBg),
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                CaretBrush = StudioTokens.Brush(StudioTokens.EmeraldBright),
                SelectionBrush = StudioTokens.Brush(StudioTokens.SelectionEmerald),
                BorderBrush = StudioTokens.Brush(StudioTokens.BorderTranslucent),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 0, 8, 0),
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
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
                Background = StudioTokens.Brush(StudioTokens.ConfirmCodeBg),
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                CaretBrush = StudioTokens.Brush(StudioTokens.EmeraldBright),
                SelectionBrush = StudioTokens.Brush(StudioTokens.SelectionEmerald),
                BorderBrush = StudioTokens.Brush(StudioTokens.BorderTranslucent),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 6, 8, 6),
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.5,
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
                FontSize = 11.0,
                LineHeight = 15.5,
                Foreground = StudioTokens.Brush(StudioTokens.ColorFromHex(0xFF, 0x7D, 0x85, 0x96)),
                Margin = new Thickness(10, 7, 10, 6),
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
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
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
            focusTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.EmeraldBorder), "InputBd"));
            ct.Triggers.Add(focusTrigger);

            ct.Seal();
            return ct;
        }

        private static PasswordBox CreateDarkPasswordBox()
        {
            return new PasswordBox
            {
                Height = 31.0,
                Background = StudioTokens.Brush(StudioTokens.ConfirmCodeBg),
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                CaretBrush = StudioTokens.Brush(StudioTokens.EmeraldBright),
                SelectionBrush = StudioTokens.Brush(StudioTokens.SelectionEmerald),
                BorderBrush = StudioTokens.Brush(StudioTokens.BorderTranslucent),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 0, 8, 0),
                FontFamily = StudioTokens.MonoFont,
                FontSize = 12.0,
                VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = "Секретный ключ API (хранится в защищённом хранилище Windows)",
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
                FontSize = 11.5,
                Foreground = StudioTokens.Brush(StudioTokens.ColorFromHex(0xFF, 0x7D, 0x85, 0x96)),
                Margin = new Thickness(10, 0, 8, 0),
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
                FontSize = 11.5,
                Foreground = StudioTokens.Brush(StudioTokens.ColorFromHex(0xFF, 0x7D, 0x85, 0x96)),
                Margin = new Thickness(10, 0, 8, 0),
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
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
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
            focusTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.EmeraldBorder), "InputBd"));
            ct.Triggers.Add(focusTrigger);

            ct.Seal();
            return ct;
        }

        private static CheckBox CreateDarkCheckBox(string label, bool isChecked)
        {
            var cb = new CheckBox
            {
                Content = label ?? string.Empty,
                IsChecked = isChecked,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                Cursor = Cursors.Hand,
                VerticalContentAlignment = VerticalAlignment.Center,
                Template = BuildDarkCheckBoxTemplate()
            };
            return cb;
        }

        private static ControlTemplate BuildDarkCheckBoxTemplate()
        {
            var ct = new ControlTemplate(typeof(CheckBox));

            var panel = new FrameworkElementFactory(typeof(StackPanel));
            panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            panel.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

            var box = new FrameworkElementFactory(typeof(Border), "CheckBoxOuter");
            box.SetValue(FrameworkElement.WidthProperty, 16.0);
            box.SetValue(FrameworkElement.HeightProperty, 16.0);
            box.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            box.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            box.SetValue(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.ConfirmCodeBg));
            box.SetValue(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.BorderTranslucentHover));
            box.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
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

            ct.Seal();
            return ct;
        }

        private static ComboBox CreateDarkComboBox()
        {
            var combo = new ComboBox
            {
                Height = 31.0,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                Background = StudioTokens.Brush(StudioTokens.ConfirmCodeBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.BorderTranslucent),
                BorderThickness = new Thickness(1),
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                Cursor = Cursors.Hand,
                Template = BuildDarkComboBoxTemplate(),
                ItemContainerStyle = BuildDarkComboBoxItemStyle()
            };
            return combo;
        }

        private static ControlTemplate BuildDarkComboBoxTemplate()
        {
            var ct = new ControlTemplate(typeof(ComboBox));
            var root = new FrameworkElementFactory(typeof(Grid));

            var toggle = new FrameworkElementFactory(typeof(ToggleButton), "ToggleButton");
            toggle.SetValue(ToggleButton.FocusableProperty, false);
            toggle.SetValue(ToggleButton.ClickModeProperty, ClickMode.Press);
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
            dropBorder.SetValue(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.ContextMenuBg));
            dropBorder.SetValue(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.ContextMenuBorder));
            dropBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            dropBorder.SetValue(Border.PaddingProperty, new Thickness(4));
            dropBorder.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 3, 0, 0));

            var sv = new FrameworkElementFactory(typeof(ScrollViewer));
            sv.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            var items = new FrameworkElementFactory(typeof(StackPanel));
            items.SetValue(Panel.IsItemsHostProperty, true);
            sv.AppendChild(items);
            dropBorder.AppendChild(sv);
            popup.AppendChild(dropBorder);
            root.AppendChild(popup);

            ct.VisualTree = root;
            ct.Seal();
            return ct;
        }

        private static ControlTemplate BuildDarkComboToggleTemplate()
        {
            var ct = new ControlTemplate(typeof(ToggleButton));
            var border = new FrameworkElementFactory(typeof(Border), "ComboBorder");
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            border.SetValue(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.ConfirmCodeBg));
            border.SetValue(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.BorderTranslucent));
            border.SetValue(Border.BorderThicknessProperty, new Thickness(1));

            var chevron = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
            chevron.SetValue(System.Windows.Shapes.Path.DataProperty, StudioTokens.ChevronDownSmallGeometry);
            chevron.SetValue(System.Windows.Shapes.Shape.StrokeProperty, StudioTokens.Brush(StudioTokens.InkSecondary));
            chevron.SetValue(System.Windows.Shapes.Shape.StrokeThicknessProperty, 1.5);
            chevron.SetValue(FrameworkElement.WidthProperty, 10.0);
            chevron.SetValue(FrameworkElement.HeightProperty, 10.0);
            chevron.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
            chevron.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            chevron.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 10, 0));
            border.AppendChild(chevron);

            ct.VisualTree = border;

            var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.BorderTranslucentHover), "ComboBorder"));
            ct.Triggers.Add(hoverTrigger);

            ct.Seal();
            return ct;
        }

        private static Style BuildDarkComboBoxItemStyle()
        {
            var style = new Style(typeof(ComboBoxItem));
            style.Setters.Add(new Setter(Control.ForegroundProperty, StudioTokens.Brush(StudioTokens.InkPrimary)));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 6, 8, 6)));
            style.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));

            var ct = new ControlTemplate(typeof(ComboBoxItem));
            var bd = new FrameworkElementFactory(typeof(Border), "ItemBd");
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));

            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            bd.AppendChild(cp);
            ct.VisualTree = bd;

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.ContextMenuHover), "ItemBd"));
            ct.Triggers.Add(hover);

            var sel = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            sel.Setters.Add(new Setter(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.EmeraldSurface), "ItemBd"));
            sel.Setters.Add(new Setter(Control.ForegroundProperty, StudioTokens.Brush(StudioTokens.EmeraldBright)));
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
            lv.Padding = new Thickness(4, 3, 4, 3);

            var itemStyle = new Style(typeof(ListViewItem));
            itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            itemStyle.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));
            itemStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 1, 0, 1)));

            var ct = new ControlTemplate(typeof(ListViewItem));
            var bd = new FrameworkElementFactory(typeof(Border), "RowBd");
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            bd.SetValue(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.ElevatedBg));
            bd.SetValue(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.DividerHairline));
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            bd.SetValue(Border.PaddingProperty, new Thickness(8, 3, 8, 3));

            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            bd.AppendChild(cp);
            ct.VisualTree = bd;

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.ElevatedHover), "RowBd"));
            ct.Triggers.Add(hover);

            var sel = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            sel.Setters.Add(new Setter(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.EmeraldSurface), "RowBd"));
            sel.Setters.Add(new Setter(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.EmeraldBorder), "RowBd"));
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
                Background = StudioTokens.Brush(StudioTokens.ConfirmCodeBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.ConfirmCodeBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(4),
                SelectionMode = SelectionMode.Single,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            lv.Resources.Add(typeof(ScrollBar), BuildDarkScrollBarStyle());
            ScrollViewer.SetHorizontalScrollBarVisibility(lv, ScrollBarVisibility.Disabled);

            var listCt = new ControlTemplate(typeof(ListView));
            var listBd = new FrameworkElementFactory(typeof(Border));
            listBd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            listBd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            listBd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            listBd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            listBd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            var sv = new FrameworkElementFactory(typeof(ScrollViewer));
            sv.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            sv.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            var ip = new FrameworkElementFactory(typeof(ItemsPresenter));
            sv.AppendChild(ip);
            listBd.AppendChild(sv);
            listCt.VisualTree = listBd;
            listCt.Seal();
            lv.Template = listCt;

            var itemStyle = new Style(typeof(ListViewItem));
            itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            itemStyle.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));
            itemStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 1, 0, 2)));

            var ct = new ControlTemplate(typeof(ListViewItem));
            var bd = new FrameworkElementFactory(typeof(Border), "RowBd");
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
            bd.SetValue(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.ElevatedBg));
            bd.SetValue(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.DividerHairline));
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            bd.SetValue(Border.PaddingProperty, new Thickness(8, 5, 8, 5));

            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            bd.AppendChild(cp);
            ct.VisualTree = bd;

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.ElevatedHover), "RowBd"));
            ct.Triggers.Add(hover);

            var sel = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            sel.Setters.Add(new Setter(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.EmeraldSurface), "RowBd"));
            sel.Setters.Add(new Setter(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.EmeraldBorder), "RowBd"));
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
                DecreaseRepeatButton = new RepeatButton
                {
                    Command = Slider.DecreaseLarge,
                    Focusable = false,
                    Template = repeatCt
                };
                IncreaseRepeatButton = new RepeatButton
                {
                    Command = Slider.IncreaseLarge,
                    Focusable = false,
                    Template = repeatCt
                };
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
            rail.SetValue(Border.BackgroundProperty, StudioTokens.Brush(StudioTokens.ConfirmCodeBg));
            rail.SetValue(Border.BorderBrushProperty, StudioTokens.Brush(StudioTokens.BorderTranslucent));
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
            if (p == ProviderVault.ProviderGemini) return StudioTokens.EmeraldBright;
            if (p == ProviderVault.ProviderOpenAi) return StudioTokens.SkyBright;
            if (p == ProviderVault.ProviderAnthropic) return StudioTokens.AmberBright;
            if (p == ProviderVault.ProviderOpenRouter) return StudioTokens.WakeTealBright;
            return StudioTokens.InkSecondary;
        }

        private static string FormatProviderShortName(string provider)
        {
            string p = (provider ?? string.Empty).Trim().ToLowerInvariant();
            if (p == ProviderVault.ProviderGemini) return "Gemini";
            if (p == ProviderVault.ProviderOpenAi) return "OpenAI";
            if (p == ProviderVault.ProviderAnthropic) return "Claude";
            if (p == ProviderVault.ProviderOpenRouter) return "OpenRouter";
            if (p == ProviderVault.ProviderCustom) return "Custom";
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
