using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DeskDiveTray
{
    internal static class ScreenOverlayHost
    {
        private static readonly object HostLock = new object();
        private static ScreenOverlayWindow _current;

        public static void AttachWindow(ScreenOverlayWindow window)
        {
            lock (HostLock)
            {
                _current = window;
            }
        }

        internal static void DetachIfCurrent(ScreenOverlayWindow window)
        {
            if (window == null) return;
            lock (HostLock)
            {
                if (ReferenceEquals(_current, window))
                {
                    _current = null;
                }
            }
        }

        public static ScreenOverlayWindow Current
        {
            get
            {
                lock (HostLock)
                {
                    return _current;
                }
            }
        }

        public static string ShowHighlight(
            double x1000,
            double y1000,
            double w1000,
            double h1000,
            string label,
            string style,
            int durationMs)
        {
            return ShowHighlight(x1000, y1000, w1000, h1000, label, style, durationMs, "rect");
        }

        public static string ShowHighlight(
            double x1000,
            double y1000,
            double w1000,
            double h1000,
            string label,
            string style,
            int durationMs,
            string shape)
        {
            ScreenOverlayWindow win = Current;
            if (win == null || win.IsOverlayClosed)
            {
                return "overlay_not_attached";
            }

            Dispatcher disp = win.Dispatcher;
            if (disp == null || disp.HasShutdownStarted || disp.HasShutdownFinished)
            {
                return "overlay_unavailable";
            }

            if (disp.CheckAccess())
            {
                try
                {
                    return win.AddHighlight(x1000, y1000, w1000, h1000, label, style, durationMs, shape);
                }
                catch (Exception ex)
                {
                    TrayLogger.Log("OVERLAY_HIGHLIGHT_ERR: " + ex.Message);
                    return "overlay_error";
                }
            }

            try
            {
                disp.BeginInvoke(DispatcherPriority.Normal, new Action(delegate
                {
                    if (win.IsOverlayClosed) return;
                    try
                    {
                        win.AddHighlight(x1000, y1000, w1000, h1000, label, style, durationMs, shape);
                    }
                    catch (Exception ex)
                    {
                        TrayLogger.Log("OVERLAY_HIGHLIGHT_ERR: " + ex.Message);
                    }
                }));
                return "queued:highlight";
            }
            catch
            {
                return "overlay_unavailable";
            }
        }

        public static string ShowCallout(
            double x1000,
            double y1000,
            string text,
            string style,
            int durationMs)
        {
            string cleanText = SecurityPolicy.SanitizeOverlayText(text);
            if (string.IsNullOrWhiteSpace(cleanText))
            {
                return "skipped:empty_text";
            }

            ScreenOverlayWindow win = Current;
            if (win == null || win.IsOverlayClosed)
            {
                return "overlay_not_attached";
            }

            Dispatcher disp = win.Dispatcher;
            if (disp == null || disp.HasShutdownStarted || disp.HasShutdownFinished)
            {
                return "overlay_unavailable";
            }

            if (disp.CheckAccess())
            {
                try
                {
                    return win.AddCallout(x1000, y1000, cleanText, style, durationMs);
                }
                catch (Exception ex)
                {
                    TrayLogger.Log("OVERLAY_CALLOUT_ERR: " + ex.Message);
                    return "overlay_error";
                }
            }

            try
            {
                disp.BeginInvoke(DispatcherPriority.Normal, new Action(delegate
                {
                    if (win.IsOverlayClosed) return;
                    try
                    {
                        win.AddCallout(x1000, y1000, cleanText, style, durationMs);
                    }
                    catch (Exception ex)
                    {
                        TrayLogger.Log("OVERLAY_CALLOUT_ERR: " + ex.Message);
                    }
                }));
                return "queued:callout";
            }
            catch
            {
                return "overlay_unavailable";
            }
        }

        public static string ShowClickPulse(double x1000, double y1000)
        {
            ScreenOverlayWindow win = Current;
            if (win == null || win.IsOverlayClosed)
            {
                return "overlay_not_attached";
            }

            Dispatcher disp = win.Dispatcher;
            if (disp == null || disp.HasShutdownStarted || disp.HasShutdownFinished)
            {
                return "overlay_unavailable";
            }

            if (disp.CheckAccess())
            {
                try
                {
                    win.PulseClick(x1000, y1000);
                    return "ok:click_pulse";
                }
                catch (Exception ex)
                {
                    TrayLogger.Log("OVERLAY_PULSE_ERR: " + ex.Message);
                    return "overlay_error";
                }
            }

            try
            {
                disp.BeginInvoke(DispatcherPriority.Normal, new Action(delegate
                {
                    if (win.IsOverlayClosed) return;
                    try
                    {
                        win.PulseClick(x1000, y1000);
                    }
                    catch (Exception ex)
                    {
                        TrayLogger.Log("OVERLAY_PULSE_ERR: " + ex.Message);
                    }
                }));
                return "queued:click_pulse";
            }
            catch
            {
                return "overlay_unavailable";
            }
        }

        public static void ShowReadingHud(string statusText, string speedLabel, bool paused)
        {
            ScreenOverlayWindow win = Current;
            if (win == null || win.IsOverlayClosed) return;

            Dispatcher disp = win.Dispatcher;
            if (disp == null || disp.HasShutdownStarted || disp.HasShutdownFinished) return;

            if (disp.CheckAccess())
            {
                try { win.SetReadingHud(statusText, speedLabel, paused, true); } catch { }
                return;
            }

            try
            {
                disp.BeginInvoke(DispatcherPriority.Normal, new Action(delegate
                {
                    if (win.IsOverlayClosed) return;
                    try { win.SetReadingHud(statusText, speedLabel, paused, true); } catch { }
                }));
            }
            catch { }
        }

        public static void HideReadingHud()
        {
            ScreenOverlayWindow win = Current;
            if (win == null || win.IsOverlayClosed) return;

            Dispatcher disp = win.Dispatcher;
            if (disp == null || disp.HasShutdownStarted || disp.HasShutdownFinished) return;

            if (disp.CheckAccess())
            {
                try { win.SetReadingHud(string.Empty, string.Empty, false, false); } catch { }
                return;
            }

            try
            {
                disp.BeginInvoke(DispatcherPriority.Normal, new Action(delegate
                {
                    if (win.IsOverlayClosed) return;
                    try { win.SetReadingHud(string.Empty, string.Empty, false, false); } catch { }
                }));
            }
            catch { }
        }

        public static void ClearAll()
        {
            ScreenOverlayWindow win = Current;
            if (win == null || win.IsOverlayClosed) return;

            Dispatcher disp = win.Dispatcher;
            if (disp == null || disp.HasShutdownStarted || disp.HasShutdownFinished) return;

            if (disp.CheckAccess())
            {
                try
                {
                    win.ClearAnnotations();
                    win.SetReadingHud(string.Empty, string.Empty, false, false);
                }
                catch { }
                return;
            }

            try
            {
                disp.BeginInvoke(DispatcherPriority.Normal, new Action(delegate
                {
                    if (win.IsOverlayClosed) return;
                    try
                    {
                        win.ClearAnnotations();
                        win.SetReadingHud(string.Empty, string.Empty, false, false);
                    }
                    catch { }
                }));
            }
            catch { }
        }
    }

    internal sealed class ScreenOverlayWindow : System.Windows.Window
    {
        private const int WmMouseActivate = 0x0021;
        private const int WmNcHitTest = 0x0084;
        private const int HtTransparent = -1;

        // Win11 edge-bug mitigation: keep >= 4px physical inner margin from virtual-screen bounds
        private const int VirtualEdgeInsetPx = 4;
        private const double VisualInnerMarginDip = 4.0;
        private const double CalloutEdgePaddingDip = 8.0;
        private const double CalloutPointerGapDip = 14.0;
        private const double CalloutTailHeightDip = 10.0;
        private const double CalloutTailHalfWidthDip = 8.0;
        private const double CalloutMaxWidthDip = 340.0;
        private const double CalloutMinWidthDip = 136.0;
        private const double CalloutMaxHeightDip = 220.0;

        private const int MaxActiveHighlights = 12;
        private const int MaxActiveCallouts = 8;
        private const int MaxActivePulses = 6;
        private const int DefaultHighlightDurationMs = 5000;
        private const int DefaultCalloutDurationMs = 6000;
        private const int ClickPulseDurationMs = 460;
        private const int AnimTickMs = 33;

        private enum OverlayItemKind
        {
            Highlight,
            Callout,
            ClickPulse
        }

        private struct StylePalette
        {
            public Color Stroke;
            public Color Fill;
            public Color AccentInk;
        }

        private sealed class ActiveOverlayItem
        {
            public OverlayItemKind Kind;
            public FrameworkElement RootElement;
            public UIElement GlowElement;
            public ScaleTransform Scale;
            public TranslateTransform Translate;
            public double EntryOffsetY;
            public ulong CreatedTick;
            public int DurationMs;
        }

        private readonly Canvas _rootCanvas;
        private readonly Canvas _annotationLayer;
        private readonly Canvas _hudLayer;
        private readonly List<ActiveOverlayItem> _activeItems = new List<ActiveOverlayItem>(16);
        private readonly DispatcherTimer _animTimer;

        private IntPtr _hwnd;
        private HwndSource _hwndSource;
        private NativeMethods.RECT _cachedWinRectPx;
        private bool _hasCachedWinRectPx;
        private bool _hookAdded;
        private bool _displayHooked;
        private bool _isClickThroughVerified;
        private bool _isCaptureExcluded;
        private volatile bool _isClosed;
        private int _nextId;

        // Reusable Reading Scroll HUD pill elements (zero recreation churn on updates)
        private FrameworkElement _hudRoot;
        private System.Windows.Shapes.Ellipse _hudStatusDot;
        private TextBlock _hudStatusLabel;
        private Border _hudSpeedBadge;
        private TextBlock _hudSpeedLabel;
        private bool _hudVisible;
        private bool _hudPaused;

        public ScreenOverlayWindow()
        {
            Title = "SkydiveOverlay";
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            IsHitTestVisible = false;
            IsTabStop = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;

            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

            _rootCanvas = new Canvas
            {
                Background = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                IsHitTestVisible = false,
                Focusable = false,
                ClipToBounds = true,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };

            _annotationLayer = new Canvas
            {
                Background = Brushes.Transparent,
                IsHitTestVisible = false,
                Focusable = false
            };

            _hudLayer = new Canvas
            {
                Background = Brushes.Transparent,
                IsHitTestVisible = false,
                Focusable = false
            };

            _rootCanvas.Children.Add(_annotationLayer);
            _rootCanvas.Children.Add(_hudLayer);
            Content = _rootCanvas;

            _animTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher);
            _animTimer.Interval = TimeSpan.FromMilliseconds(AnimTickMs);
            _animTimer.Tick += OnAnimTimerTick;

            ApplyVirtualScreenBounds();

            SourceInitialized += OnSourceInitialized;
            Loaded += OnWindowLoaded;
            Closed += OnWindowClosed;

            try
            {
                SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
                _displayHooked = true;
            }
            catch { }
        }

        internal bool IsOverlayClosed
        {
            get { return _isClosed; }
        }

        public bool IsClickThroughVerified
        {
            get
            {
                if (_isClosed) return false;
                IntPtr h = _hwnd;
                if (h == IntPtr.Zero) return _isClickThroughVerified;
                try
                {
                    long ex = NativeMethods.GetWindowExStyle(h).ToInt64();
                    long required = GetRequiredExStyleMask();
                    bool verified = (ex & required) == required;
                    _isClickThroughVerified = verified;
                    return verified;
                }
                catch
                {
                    return _isClickThroughVerified;
                }
            }
        }

        public bool IsCaptureExcluded
        {
            get { return !_isClosed && _isCaptureExcluded; }
        }

        private static long GetRequiredExStyleMask()
        {
            return (long)NativeMethods.WS_EX_TRANSPARENT |
                   (long)NativeMethods.WS_EX_NOACTIVATE |
                   (long)NativeMethods.WS_EX_TOOLWINDOW |
                   (long)NativeMethods.WS_EX_LAYERED;
        }

        public void EnsureHandleInitialized()
        {
            if (_isClosed) return;

            try
            {
                var helper = new WindowInteropHelper(this);
                IntPtr hwnd = helper.EnsureHandle();
                if (hwnd == IntPtr.Zero) return;

                InitializeFromHandle(hwnd);
            }
            catch (Exception ex)
            {
                TrayLogger.Log("OVERLAY_ENSURE_HANDLE_ERR: " + ex.Message);
            }
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            if (_isClosed) return;

            try
            {
                var helper = new WindowInteropHelper(this);
                if (helper.Handle == IntPtr.Zero) return;

                InitializeFromHandle(helper.Handle);
            }
            catch (Exception ex)
            {
                TrayLogger.Log("OVERLAY_INIT_ERR: " + ex.Message);
            }
        }

        private void InitializeFromHandle(IntPtr hwnd)
        {
            if (_isClosed || hwnd == IntPtr.Zero) return;

            _hwnd = hwnd;

            if (_hwndSource == null)
            {
                _hwndSource = HwndSource.FromHwnd(_hwnd);
            }
            if (_hwndSource != null && !_hookAdded)
            {
                _hwndSource.AddHook(WndProc);
                _hookAdded = true;
            }

            ApplyClickThroughExStyles(_hwnd);
            ApplyCaptureAffinity(_hwnd);
            ApplyVirtualScreenBounds();
        }

        private void ApplyClickThroughExStyles(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                long required = GetRequiredExStyleMask();
                long ex = NativeMethods.GetWindowExStyle(hwnd).ToInt64();
                ex |= required;
                NativeMethods.SetWindowExStyle(hwnd, new IntPtr(ex));
                NativeMethods.SetWindowPos(
                    hwnd,
                    NativeMethods.HWND_TOPMOST,
                    0,
                    0,
                    0,
                    0,
                    NativeMethods.SWP_NOMOVE |
                    NativeMethods.SWP_NOSIZE |
                    NativeMethods.SWP_NOACTIVATE |
                    NativeMethods.SWP_FRAMECHANGED);

                long readBack = NativeMethods.GetWindowExStyle(hwnd).ToInt64();
                _isClickThroughVerified = (readBack & required) == required;
            }
            catch
            {
                _isClickThroughVerified = false;
            }
        }

        private void ApplyCaptureAffinity(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                bool ok = NativeMethods.SetWindowDisplayAffinity(hwnd, NativeMethods.WDA_EXCLUDEFROMCAPTURE);
                if (!ok)
                {
                    ok = NativeMethods.SetWindowDisplayAffinity(hwnd, NativeMethods.WDA_MONITOR);
                }
                _isCaptureExcluded = ok;
            }
            catch
            {
                _isCaptureExcluded = false;
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmMouseActivate)
            {
                handled = true;
                return new IntPtr(NativeMethods.MA_NOACTIVATE);
            }

            if (msg == WmNcHitTest)
            {
                handled = true;
                return new IntPtr(HtTransparent);
            }

            if ((uint)msg == NativeMethods.WM_DISPLAYCHANGE || (uint)msg == NativeMethods.WM_DPICHANGED)
            {
                ScheduleVirtualBoundsRefresh();
            }

            return IntPtr.Zero;
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            if (_isClosed) return;
            if (_hwnd != IntPtr.Zero)
            {
                ApplyClickThroughExStyles(_hwnd);
                if (!_isCaptureExcluded)
                {
                    ApplyCaptureAffinity(_hwnd);
                }
            }
            ApplyVirtualScreenBounds();
            if (_hudVisible)
            {
                PositionReadingHud();
            }
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            ScheduleVirtualBoundsRefresh();
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            ScheduleVirtualBoundsRefresh();
        }

        private void ScheduleVirtualBoundsRefresh()
        {
            if (_isClosed) return;
            try
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                {
                    if (_isClosed) return;
                    ApplyVirtualScreenBounds();
                    if (_hudVisible)
                    {
                        PositionReadingHud();
                    }
                }));
            }
            catch { }
        }

        private void OnWindowClosed(object sender, EventArgs e)
        {
            _isClosed = true;
            try { _animTimer.Stop(); } catch { }
            try { _animTimer.Tick -= OnAnimTimerTick; } catch { }

            ClearAnnotationsInternal();
            _hudVisible = false;
            _hudPaused = false;
            _hudLayer.Children.Clear();
            _hudRoot = null;
            _hudStatusDot = null;
            _hudStatusLabel = null;
            _hudSpeedBadge = null;
            _hudSpeedLabel = null;

            if (_hwndSource != null && _hookAdded)
            {
                try { _hwndSource.RemoveHook(WndProc); } catch { }
                _hookAdded = false;
                _hwndSource = null;
            }

            if (_displayHooked)
            {
                try { SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
                _displayHooked = false;
            }

            _hwnd = IntPtr.Zero;
            _hasCachedWinRectPx = false;
            ScreenOverlayHost.DetachIfCurrent(this);
        }

        internal static Point ScreenPhysicalToOverlayDip(
            double physX,
            double physY,
            double windowOriginPhysX,
            double windowOriginPhysY,
            double dpiScaleX,
            double dpiScaleY)
        {
            double sx = dpiScaleX > 0.1 ? dpiScaleX : 1.0;
            double sy = dpiScaleY > 0.1 ? dpiScaleY : 1.0;
            return new Point(
                (physX - windowOriginPhysX) / sx,
                (physY - windowOriginPhysY) / sy);
        }

        private void GetOverlayDpiScale(out double dpiScaleX, out double dpiScaleY)
        {
            dpiScaleX = 1.0;
            dpiScaleY = 1.0;

            try
            {
                DpiScale dpi = VisualTreeHelper.GetDpi(this);
                if (dpi.DpiScaleX > 0.1 && dpi.DpiScaleY > 0.1)
                {
                    dpiScaleX = dpi.DpiScaleX;
                    dpiScaleY = dpi.DpiScaleY;
                    return;
                }
            }
            catch { }

            try
            {
                PresentationSource src = PresentationSource.FromVisual(this);
                if (src != null && src.CompositionTarget != null)
                {
                    Matrix m = src.CompositionTarget.TransformToDevice;
                    if (m.M11 > 0.1 && m.M22 > 0.1)
                    {
                        dpiScaleX = m.M11;
                        dpiScaleY = m.M22;
                        return;
                    }
                }
            }
            catch { }

            try
            {
                int physW = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
                int physH = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
                double dipW = SystemParameters.VirtualScreenWidth;
                double dipH = SystemParameters.VirtualScreenHeight;
                if (physW > 0 && dipW > 0.0) dpiScaleX = (double)physW / dipW;
                if (physH > 0 && dipH > 0.0) dpiScaleY = (double)physH / dipH;
            }
            catch { }
        }

        private bool TryGetOverlayPhysicalRect(out NativeMethods.RECT winRectPx)
        {
            winRectPx = new NativeMethods.RECT();
            IntPtr h = _hwnd;
            if (h != IntPtr.Zero)
            {
                try
                {
                    NativeMethods.RECT liveRect;
                    if (NativeMethods.GetWindowRect(h, out liveRect) &&
                        (liveRect.Right - liveRect.Left) > 0 &&
                        (liveRect.Bottom - liveRect.Top) > 0)
                    {
                        _cachedWinRectPx = liveRect;
                        _hasCachedWinRectPx = true;
                        winRectPx = liveRect;
                        return true;
                    }
                }
                catch { }
            }

            if (_hasCachedWinRectPx)
            {
                winRectPx = _cachedWinRectPx;
                return true;
            }

            return false;
        }

        private Point ScreenPhysicalToOverlayDip(double physX, double physY)
        {
            double dpiScaleX;
            double dpiScaleY;
            GetOverlayDpiScale(out dpiScaleX, out dpiScaleY);

            NativeMethods.RECT winRectPx;
            if (TryGetOverlayPhysicalRect(out winRectPx))
            {
                return ScreenPhysicalToOverlayDip(
                    physX,
                    physY,
                    winRectPx.Left,
                    winRectPx.Top,
                    dpiScaleX,
                    dpiScaleY);
            }

            return new Point(
                (physX / dpiScaleX) - Left,
                (physY / dpiScaleY) - Top);
        }

        private void ApplyVirtualScreenBounds()
        {
            int vsLeftPx = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
            int vsTopPx = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
            int vsWidthPx = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
            int vsHeightPx = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);

            if (vsWidthPx <= 0 || vsHeightPx <= 0)
            {
                vsLeftPx = 0;
                vsTopPx = 0;
                vsWidthPx = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN);
                vsHeightPx = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN);
                if (vsWidthPx <= 0) vsWidthPx = 1920;
                if (vsHeightPx <= 0) vsHeightPx = 1080;
            }

            // Win11 edge-bug mitigation: keep >= 4px physical inner margin from virtual-screen bounds
            int targetLeftPx = vsLeftPx + VirtualEdgeInsetPx;
            int targetTopPx = vsTopPx + VirtualEdgeInsetPx;
            int targetWidthPx = Math.Max(64, vsWidthPx - (VirtualEdgeInsetPx * 2));
            int targetHeightPx = Math.Max(64, vsHeightPx - (VirtualEdgeInsetPx * 2));

            IntPtr h = _hwnd;
            if (h != IntPtr.Zero)
            {
                try
                {
                    NativeMethods.SetWindowPos(
                        h,
                        NativeMethods.HWND_TOPMOST,
                        targetLeftPx,
                        targetTopPx,
                        targetWidthPx,
                        targetHeightPx,
                        NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);

                    NativeMethods.RECT actualRect;
                    if (NativeMethods.GetWindowRect(h, out actualRect) &&
                        (actualRect.Right - actualRect.Left) > 0 &&
                        (actualRect.Bottom - actualRect.Top) > 0)
                    {
                        _cachedWinRectPx = actualRect;
                        _hasCachedWinRectPx = true;
                        return;
                    }
                }
                catch { }

                _cachedWinRectPx = new NativeMethods.RECT
                {
                    Left = targetLeftPx,
                    Top = targetTopPx,
                    Right = targetLeftPx + targetWidthPx,
                    Bottom = targetTopPx + targetHeightPx
                };
                _hasCachedWinRectPx = true;
                return;
            }

            double dpiScaleX;
            double dpiScaleY;
            GetOverlayDpiScale(out dpiScaleX, out dpiScaleY);

            Left = targetLeftPx / dpiScaleX;
            Top = targetTopPx / dpiScaleY;
            Width = Math.Max(64.0, targetWidthPx / dpiScaleX);
            Height = Math.Max(64.0, targetHeightPx / dpiScaleY);
        }

        private void EnsureVisibleNonActivating()
        {
            if (_isClosed) return;
            bool wasVisible = IsVisible;
            if (!wasVisible)
            {
                ShowActivated = false;
                Show();
            }

            if (_hwnd == IntPtr.Zero)
            {
                try
                {
                    IntPtr h = new WindowInteropHelper(this).Handle;
                    if (h != IntPtr.Zero)
                    {
                        InitializeFromHandle(h);
                    }
                }
                catch { }
            }

            if (_hwnd != IntPtr.Zero)
            {
                if (!wasVisible || !IsClickThroughVerified)
                {
                    ApplyClickThroughExStyles(_hwnd);
                }
                if (!wasVisible || !_isCaptureExcluded)
                {
                    ApplyCaptureAffinity(_hwnd);
                }
                if (!wasVisible)
                {
                    ApplyVirtualScreenBounds();
                }
            }
        }

        private void MapNormalizedPointToCanvas(
            double x1000,
            double y1000,
            out double canvasX,
            out double canvasY,
            out int physX,
            out int physY)
        {
            double cx = ClampDouble(x1000, 0.0, 1000.0);
            double cy = ClampDouble(y1000, 0.0, 1000.0);

            CaptureViewport vp = GetSafeCaptureViewport();
            double px = vp.Left + (cx / 1000.0) * Math.Max(1, vp.Width - 1);
            double py = vp.Top + (cy / 1000.0) * Math.Max(1, vp.Height - 1);
            physX = (int)Math.Round(px);
            physY = (int)Math.Round(py);

            Point dipPt = ScreenPhysicalToOverlayDip(px, py);
            canvasX = dipPt.X;
            canvasY = dipPt.Y;
        }

        internal static Rect ComputeCenteredHighlightRect(
            double centerX,
            double centerY,
            double width,
            double height,
            Rect safeBounds)
        {
            double safeLeft = safeBounds.IsEmpty ? 0.0 : safeBounds.Left;
            double safeTop = safeBounds.IsEmpty ? 0.0 : safeBounds.Top;
            double safeW = safeBounds.IsEmpty || safeBounds.Width <= 0.0 ? 1280.0 : safeBounds.Width;
            double safeH = safeBounds.IsEmpty || safeBounds.Height <= 0.0 ? 720.0 : safeBounds.Height;
            double safeRight = safeLeft + safeW;
            double safeBottom = safeTop + safeH;

            double lw = Math.Max(24.0, (double.IsNaN(width) || double.IsInfinity(width)) ? 24.0 : width);
            double lh = Math.Max(20.0, (double.IsNaN(height) || double.IsInfinity(height)) ? 20.0 : height);
            if (lw > safeW) lw = safeW;
            if (lh > safeH) lh = safeH;

            double cx = (double.IsNaN(centerX) || double.IsInfinity(centerX)) ? (safeLeft + (safeW * 0.5)) : centerX;
            double cy = (double.IsNaN(centerY) || double.IsInfinity(centerY)) ? (safeTop + (safeH * 0.5)) : centerY;

            double lx = ClampDouble(cx - (lw * 0.5), safeLeft, Math.Max(safeLeft, safeRight - lw));
            double ly = ClampDouble(cy - (lh * 0.5), safeTop, Math.Max(safeTop, safeBottom - lh));
            return new Rect(lx, ly, lw, lh);
        }

        private void MapNormalizedRectToCanvas(
            double x1000,
            double y1000,
            double w1000,
            double h1000,
            out Rect rectDip,
            out int centerPhysX,
            out int centerPhysY)
        {
            double cx = ClampDouble(x1000, 0.0, 1000.0);
            double cy = ClampDouble(y1000, 0.0, 1000.0);
            double cw = ClampDouble(w1000, 1.0, 1000.0);
            double ch = ClampDouble(h1000, 1.0, 1000.0);

            CaptureViewport vp = GetSafeCaptureViewport();
            // Treat (x1000, y1000) as CENTER so highlights align 1:1 with click(x, y) and SoM marks
            double centerPx = vp.Left + (cx / 1000.0) * Math.Max(1, vp.Width - 1);
            double centerPy = vp.Top + (cy / 1000.0) * Math.Max(1, vp.Height - 1);
            double pw = (cw / 1000.0) * Math.Max(1, vp.Width);
            double ph = (ch / 1000.0) * Math.Max(1, vp.Height);

            centerPhysX = (int)Math.Round(centerPx);
            centerPhysY = (int)Math.Round(centerPy);

            Point centerDip = ScreenPhysicalToOverlayDip(centerPx, centerPy);
            Point topLeftRawDip = ScreenPhysicalToOverlayDip(centerPx - (pw * 0.5), centerPy - (ph * 0.5));
            Point bottomRightRawDip = ScreenPhysicalToOverlayDip(centerPx + (pw * 0.5), centerPy + (ph * 0.5));

            double rawWidthDip = bottomRightRawDip.X - topLeftRawDip.X;
            double rawHeightDip = bottomRightRawDip.Y - topLeftRawDip.Y;
            Rect safeCanvas = GetSafeCanvasBounds();
            rectDip = ComputeCenteredHighlightRect(centerDip.X, centerDip.Y, rawWidthDip, rawHeightDip, safeCanvas);
        }

        private static CaptureViewport GetSafeCaptureViewport()
        {
            CaptureViewport vp = ScreenAndUia.GetLastCaptureViewport();
            if (vp.Width > 0 && vp.Height > 0)
            {
                return vp;
            }

            int w = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN);
            int h = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN);
            if (w <= 0) w = 1920;
            if (h <= 0) h = 1080;

            CaptureViewport fallback;
            fallback.Left = 0;
            fallback.Top = 0;
            fallback.Width = w;
            fallback.Height = h;
            return fallback;
        }

        private Rect GetSafeCanvasBounds()
        {
            double w;
            double h;
            double dpiScaleX;
            double dpiScaleY;
            GetOverlayDpiScale(out dpiScaleX, out dpiScaleY);

            NativeMethods.RECT winRectPx;
            if (TryGetOverlayPhysicalRect(out winRectPx))
            {
                w = (winRectPx.Right - winRectPx.Left) / dpiScaleX;
                h = (winRectPx.Bottom - winRectPx.Top) / dpiScaleY;
            }
            else
            {
                w = ActualWidth > 0.0 ? ActualWidth : (Width > 0.0 ? Width : 1280.0);
                h = ActualHeight > 0.0 ? ActualHeight : (Height > 0.0 ? Height : 720.0);
            }

            double innerW = Math.Max(32.0, w - (VisualInnerMarginDip * 2.0));
            double innerH = Math.Max(32.0, h - (VisualInnerMarginDip * 2.0));
            return new Rect(VisualInnerMarginDip, VisualInnerMarginDip, innerW, innerH);
        }

        private Rect GetMonitorWorkAreaInCanvas(int physX, int physY)
        {
            Rect safeCanvas = GetSafeCanvasBounds();

            NativeMethods.RECT workPx;
            NativeMethods.RECT monPx;
            if (NativeMethods.TryGetMonitorWorkAreaForPoint(physX, physY, out workPx, out monPx))
            {
                Point workTl = ScreenPhysicalToOverlayDip(workPx.Left, workPx.Top);
                Point workBr = ScreenPhysicalToOverlayDip(workPx.Right, workPx.Bottom);

                double clampedLeft = Math.Max(safeCanvas.Left, workTl.X);
                double clampedTop = Math.Max(safeCanvas.Top, workTl.Y);
                double clampedRight = Math.Min(safeCanvas.Right, workBr.X);
                double clampedBottom = Math.Min(safeCanvas.Bottom, workBr.Y);

                if (clampedRight - clampedLeft >= 64.0 && clampedBottom - clampedTop >= 64.0)
                {
                    return new Rect(
                        clampedLeft,
                        clampedTop,
                        clampedRight - clampedLeft,
                        clampedBottom - clampedTop);
                }
            }

            return safeCanvas;
        }

        public string AddHighlight(
            double x1000,
            double y1000,
            double w1000,
            double h1000,
            string label,
            string style,
            int durationMs)
        {
            return AddHighlight(x1000, y1000, w1000, h1000, label, style, durationMs, "rect");
        }

        public string AddHighlight(
            double x1000,
            double y1000,
            double w1000,
            double h1000,
            string label,
            string style,
            int durationMs,
            string shape)
        {
            if (_isClosed) return "overlay_closed";

            EnsureVisibleNonActivating();

            string safeLabel = SecurityPolicy.SanitizeOverlayText(label);
            int clampedDuration = durationMs <= 0 ? DefaultHighlightDurationMs : ClampInt(durationMs, 600, 30000);
            StylePalette palette = ResolveStylePalette(style);

            Rect boxDip;
            int centerPhysX;
            int centerPhysY;
            MapNormalizedRectToCanvas(x1000, y1000, w1000, h1000, out boxDip, out centerPhysX, out centerPhysY);
            Rect workArea = GetMonitorWorkAreaInCanvas(centerPhysX, centerPhysY);

            EvictOldestIfNeeded(OverlayItemKind.Highlight, MaxActiveHighlights);

            UIElement glowElement;
            ScaleTransform scaleTransform;
            FrameworkElement visual = BuildHighlightVisual(
                boxDip,
                safeLabel,
                palette,
                workArea,
                shape,
                out glowElement,
                out scaleTransform);

            visual.Opacity = 0.0;
            _annotationLayer.Children.Add(visual);

            string id = "hl_" + (++_nextId);
            var item = new ActiveOverlayItem
            {
                Kind = OverlayItemKind.Highlight,
                RootElement = visual,
                GlowElement = glowElement,
                Scale = scaleTransform,
                Translate = null,
                EntryOffsetY = 0.0,
                CreatedTick = NativeMethods.GetTickCount64(),
                DurationMs = clampedDuration
            };
            _activeItems.Add(item);
            EnsureAnimTimerRunning();

            return "ok:" + id;
        }

        public string AddCallout(
            double x1000,
            double y1000,
            string text,
            string style,
            int durationMs)
        {
            if (_isClosed) return "overlay_closed";

            string safeText = SecurityPolicy.SanitizeOverlayText(text);
            if (string.IsNullOrWhiteSpace(safeText))
            {
                return "skipped:empty_text";
            }

            EnsureVisibleNonActivating();

            int clampedDuration = durationMs <= 0 ? DefaultCalloutDurationMs : ClampInt(durationMs, 1000, 30000);
            StylePalette palette = ResolveStylePalette(style);

            double anchorX;
            double anchorY;
            int physX;
            int physY;
            MapNormalizedPointToCanvas(x1000, y1000, out anchorX, out anchorY, out physX, out physY);
            Rect workArea = GetMonitorWorkAreaInCanvas(physX, physY);

            EvictOldestIfNeeded(OverlayItemKind.Callout, MaxActiveCallouts);

            TranslateTransform translateTransform;
            bool placedAbove;
            FrameworkElement visual = BuildCalloutVisual(
                anchorX,
                anchorY,
                safeText,
                palette,
                workArea,
                out placedAbove,
                out translateTransform);

            visual.Opacity = 0.0;
            _annotationLayer.Children.Add(visual);

            string id = "co_" + (++_nextId);
            var item = new ActiveOverlayItem
            {
                Kind = OverlayItemKind.Callout,
                RootElement = visual,
                GlowElement = null,
                Scale = null,
                Translate = translateTransform,
                EntryOffsetY = placedAbove ? 8.0 : -8.0,
                CreatedTick = NativeMethods.GetTickCount64(),
                DurationMs = clampedDuration
            };
            _activeItems.Add(item);
            EnsureAnimTimerRunning();

            return "ok:" + id;
        }

        public void PulseClick(double x1000, double y1000)
        {
            if (_isClosed) return;

            EnsureVisibleNonActivating();

            double anchorX;
            double anchorY;
            int physX;
            int physY;
            MapNormalizedPointToCanvas(x1000, y1000, out anchorX, out anchorY, out physX, out physY);

            Rect safeCanvas = GetSafeCanvasBounds();
            anchorX = ClampDouble(anchorX, safeCanvas.Left + 24.0, Math.Max(safeCanvas.Left + 24.0, safeCanvas.Right - 24.0));
            anchorY = ClampDouble(anchorY, safeCanvas.Top + 24.0, Math.Max(safeCanvas.Top + 24.0, safeCanvas.Bottom - 24.0));

            EvictOldestIfNeeded(OverlayItemKind.ClickPulse, MaxActivePulses);

            ScaleTransform ringScale;
            FrameworkElement visual = BuildClickPulseVisual(
                anchorX,
                anchorY,
                ResolveStylePalette("emerald"),
                out ringScale);

            _annotationLayer.Children.Add(visual);

            var item = new ActiveOverlayItem
            {
                Kind = OverlayItemKind.ClickPulse,
                RootElement = visual,
                GlowElement = null,
                Scale = ringScale,
                Translate = null,
                EntryOffsetY = 0.0,
                CreatedTick = NativeMethods.GetTickCount64(),
                DurationMs = ClickPulseDurationMs
            };
            _activeItems.Add(item);
            EnsureAnimTimerRunning();
        }

        public void SetReadingHud(string statusText, string speedLabel, bool paused, bool visible)
        {
            if (_isClosed) return;

            if (!visible)
            {
                _hudVisible = false;
                _hudPaused = false;
                if (_hudRoot != null)
                {
                    _hudRoot.Visibility = Visibility.Collapsed;
                }
                StopAnimTimerIfIdle();
                return;
            }

            EnsureVisibleNonActivating();

            string safeStatus = SecurityPolicy.SanitizeOverlayText(statusText);
            if (string.IsNullOrWhiteSpace(safeStatus))
            {
                safeStatus = paused ? "Пауза прокрутки" : "Плавная прокрутка";
            }
            string safeSpeed = SecurityPolicy.SanitizeOverlayText(speedLabel);

            EnsureReadingHudCreated();
            UpdateReadingHudElements(
                _hudStatusDot,
                _hudStatusLabel,
                _hudSpeedBadge,
                _hudSpeedLabel,
                safeStatus,
                safeSpeed,
                paused);

            _hudVisible = true;
            _hudPaused = paused;
            _hudRoot.Visibility = Visibility.Visible;
            PositionReadingHud();

            if (!paused)
            {
                EnsureAnimTimerRunning();
            }
            else
            {
                if (_hudStatusDot != null) _hudStatusDot.Opacity = 0.95;
                StopAnimTimerIfIdle();
            }
        }

        public void ClearAnnotations()
        {
            if (_isClosed) return;
            ClearAnnotationsInternal();
            StopAnimTimerIfIdle();
        }

        public static Rect ClampCalloutToWorkArea(
            double anchorX,
            double anchorY,
            double bubbleW,
            double bubbleH,
            Rect workArea,
            out bool placedAbove)
        {
            double safeWorkW = workArea.IsEmpty || workArea.Width <= 0.0 ? 1280.0 : workArea.Width;
            double safeWorkH = workArea.IsEmpty || workArea.Height <= 0.0 ? 720.0 : workArea.Height;
            double workLeft = workArea.IsEmpty ? 0.0 : workArea.Left;
            double workTop = workArea.IsEmpty ? 0.0 : workArea.Top;
            double workRight = workLeft + safeWorkW;
            double workBottom = workTop + safeWorkH;

            double w = Math.Min(Math.Max(1.0, bubbleW), safeWorkW);
            double h = Math.Min(Math.Max(1.0, bubbleH), safeWorkH);

            double padX = Math.Min(CalloutEdgePaddingDip, Math.Max(0.0, (safeWorkW - w) * 0.5));
            double padY = Math.Min(CalloutEdgePaddingDip, Math.Max(0.0, (safeWorkH - h) * 0.5));

            double minX = workLeft + padX;
            double maxX = workRight - padX - w;
            if (maxX < minX)
            {
                minX = workLeft;
                maxX = workLeft;
            }

            double minY = workTop + padY;
            double maxY = workBottom - padY - h;
            if (maxY < minY)
            {
                minY = workTop;
                maxY = workTop;
            }

            double x = ClampDouble(anchorX - (w * 0.5), minX, maxX);

            double aboveY = anchorY - CalloutPointerGapDip - h;
            double belowY = anchorY + CalloutPointerGapDip;

            bool aboveFits = (aboveY >= minY) && (aboveY + h <= workBottom - padY);
            bool belowFits = (belowY >= minY) && (belowY + h <= workBottom - padY);

            double y;
            if (aboveFits)
            {
                placedAbove = true;
                y = ClampDouble(aboveY, minY, maxY);
            }
            else if (belowFits)
            {
                placedAbove = false;
                y = ClampDouble(belowY, minY, maxY);
            }
            else
            {
                double roomAbove = anchorY - workTop;
                double roomBelow = workBottom - anchorY;
                if (roomAbove >= roomBelow)
                {
                    placedAbove = true;
                    y = ClampDouble(aboveY, minY, maxY);
                }
                else
                {
                    placedAbove = false;
                    y = ClampDouble(belowY, minY, maxY);
                }
            }

            return new Rect(x, y, w, h);
        }

        public static void RenderQaSamplePng(string outputPngPath)
        {
            if (string.IsNullOrWhiteSpace(outputPngPath))
            {
                throw new ArgumentException("outputPngPath must not be empty.", "outputPngPath");
            }

            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                RenderQaSamplePngOnSta(outputPngPath);
                return;
            }

            Exception captured = null;
            var thread = new Thread((ThreadStart)delegate
            {
                try
                {
                    RenderQaSamplePngOnSta(outputPngPath);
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
                throw new InvalidOperationException("RenderQaSamplePng failed on STA thread: " + captured.Message, captured);
            }
        }

        private static void RenderQaSamplePngOnSta(string outputPngPath)
        {
            const int pxW = 1280;
            const int pxH = 720;
            const double dpi = 96.0;
            const double taskbarH = 40.0;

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

            var root = new Canvas
            {
                Width = pxW,
                Height = pxH,
                ClipToBounds = true,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };

            TextOptions.SetTextFormattingMode(root, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(root, TextRenderingMode.Grayscale);
            RenderOptions.SetBitmapScalingMode(root, BitmapScalingMode.HighQuality);

            // Layer 0: Studio Forge Obsidian Dark desktop & IDE workspace mock (1280x720)
            BuildQaDesktopMockLayer(root, pxW, pxH, taskbarH);

            // Layer 1: Authentic Skydive v11 ScreenOverlay visuals (circle ring on T3 + sky rect + callout bubble + click pulse + reading HUD)
            Rect qaWorkArea = new Rect(
                VisualInnerMarginDip,
                VisualInnerMarginDip,
                pxW - (VisualInnerMarginDip * 2.0),
                pxH - taskbarH - (VisualInnerMarginDip * 2.0));

            StylePalette emerald = ResolveStylePalette("emerald");
            StylePalette sky = ResolveStylePalette("sky");

            // Glowing emerald circle ring centered directly on desktop shortcut "T3" (center 106, 232)
            UIElement circleGlow;
            ScaleTransform circleScale;
            FrameworkElement t3CircleHighlight = BuildHighlightVisual(
                ComputeCenteredHighlightRect(106.0, 232.0, 112.0, 112.0, qaWorkArea),
                SecurityPolicy.SanitizeOverlayText("Ярлык T3"),
                emerald,
                qaWorkArea,
                "circle",
                out circleGlow,
                out circleScale);
            if (circleGlow != null) circleGlow.Opacity = 1.0;
            if (circleScale != null) { circleScale.ScaleX = 1.0; circleScale.ScaleY = 1.0; }
            root.Children.Add(t3CircleHighlight);

            UIElement summaryGlow;
            ScaleTransform summaryScale;
            FrameworkElement summaryHighlight = BuildHighlightVisual(
                new Rect(256.0, 318.0, 612.0, 146.0),
                SecurityPolicy.SanitizeOverlayText("Сводка задачи"),
                sky,
                qaWorkArea,
                "rect",
                out summaryGlow,
                out summaryScale);
            if (summaryGlow != null) summaryGlow.Opacity = 1.0;
            if (summaryScale != null) { summaryScale.ScaleX = 1.0; summaryScale.ScaleY = 1.0; }
            root.Children.Add(summaryHighlight);

            ScaleTransform pulseScale;
            FrameworkElement clickPulse = BuildClickPulseVisual(836.0, 434.0, emerald, out pulseScale);
            pulseScale.ScaleX = 0.72;
            pulseScale.ScaleY = 0.72;
            clickPulse.Opacity = 0.78;
            root.Children.Add(clickPulse);

            bool placedAbove;
            TranslateTransform calloutTranslate;
            FrameworkElement calloutBubble = BuildCalloutVisual(
                640.0,
                318.0,
                SecurityPolicy.SanitizeOverlayText(
                    "Ярлык T3 обведён кругом слева, а сводка задачи открыта ниже. Пролистайте вниз, чтобы увидеть журнал этапов."),
                emerald,
                qaWorkArea,
                out placedAbove,
                out calloutTranslate);
            if (calloutTranslate != null) calloutTranslate.Y = 0.0;
            calloutBubble.Opacity = 1.0;
            root.Children.Add(calloutBubble);

            System.Windows.Shapes.Ellipse qaHudDot;
            TextBlock qaHudStatus;
            Border qaHudSpeedBadge;
            TextBlock qaHudSpeedText;
            FrameworkElement qaHud = BuildReadingHudVisual(
                out qaHudDot,
                out qaHudStatus,
                out qaHudSpeedBadge,
                out qaHudSpeedText);
            UpdateReadingHudElements(
                qaHudDot,
                qaHudStatus,
                qaHudSpeedBadge,
                qaHudSpeedText,
                SecurityPolicy.SanitizeOverlayText("Плавная прокрутка · вниз"),
                SecurityPolicy.SanitizeOverlayText("1.0×"),
                false);
            qaHud.Measure(new Size(460.0, 80.0));
            double hudW = Math.Ceiling(qaHud.DesiredSize.Width);
            double hudH = Math.Ceiling(qaHud.DesiredSize.Height);
            Canvas.SetLeft(qaHud, qaWorkArea.Right - hudW - 18.0);
            Canvas.SetTop(qaHud, qaWorkArea.Bottom - hudH - 16.0);
            root.Children.Add(qaHud);

            var hp = new HwndSourceParameters("SkydiveOverlayQaRenderHost");
            hp.Width = pxW;
            hp.Height = pxH;
            hp.WindowStyle = 0;

            using (var src = new HwndSource(hp))
            {
                src.RootVisual = root;
                root.Measure(new Size(pxW, pxH));
                root.Arrange(new Rect(0, 0, pxW, pxH));
                root.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Render, new Action(delegate { }));

                var rtb = new RenderTargetBitmap(pxW, pxH, dpi, dpi, PixelFormats.Pbgra32);
                rtb.Render(root);

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(rtb));
                using (var fs = new FileStream(fullPath, FileMode.Create, FileAccess.Write))
                {
                    encoder.Save(fs);
                }

                src.RootVisual = null;
            }

            long bytes = new FileInfo(fullPath).Length;
            TrayLogger.Log(string.Format(
                "OVERLAY_RENDER_QA_OK path={0} px={1}x{2} above={3} bytes={4}",
                fullPath, pxW, pxH, placedAbove, bytes));
        }

        private static void BuildQaDesktopMockLayer(Canvas root, double w, double h, double taskbarH)
        {
            var desktopBg = new LinearGradientBrush();
            desktopBg.StartPoint = new Point(0.0, 0.0);
            desktopBg.EndPoint = new Point(1.0, 1.0);
            desktopBg.GradientStops.Add(new GradientStop(StudioTokens.ColorFromHex(0xFF, 0x0A, 0x0C, 0x12), 0.0));
            desktopBg.GradientStops.Add(new GradientStop(StudioTokens.ColorFromHex(0xFF, 0x10, 0x14, 0x1E), 1.0));
            desktopBg.Freeze();

            var bgRect = new Border
            {
                Width = w,
                Height = h,
                Background = desktopBg
            };
            root.Children.Add(bgRect);

            // Left Windows 11 Obsidian desktop shortcuts strip (showcasing desktop shortcut "T3")
            var desktopCaption = new TextBlock
            {
                Width = 120.0,
                Text = "РАБОЧИЙ СТОЛ",
                TextAlignment = TextAlignment.Center,
                FontFamily = StudioTokens.UiFont,
                FontSize = 10.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.InkMuted)
            };
            Canvas.SetLeft(desktopCaption, 46.0);
            Canvas.SetTop(desktopCaption, 22.0);
            root.Children.Add(desktopCaption);

            FrameworkElement iconCodex = CreateMockDesktopShortcut("CX", "Codex", false);
            Canvas.SetLeft(iconCodex, 63.0);
            Canvas.SetTop(iconCodex, 52.0);
            root.Children.Add(iconCodex);

            // Desktop shortcut T3 centered at (106, 232) inside the glowing emerald circle ring
            FrameworkElement iconT3 = CreateMockDesktopShortcut("T3", "T3", true);
            Canvas.SetLeft(iconT3, 63.0);
            Canvas.SetTop(iconT3, 198.0);
            root.Children.Add(iconT3);

            FrameworkElement iconProjects = CreateMockDesktopShortcut("ПР", "Проекты", false);
            Canvas.SetLeft(iconProjects, 63.0);
            Canvas.SetTop(iconProjects, 326.0);
            root.Children.Add(iconProjects);

            FrameworkElement iconDownloads = CreateMockDesktopShortcut("ЗГ", "Загрузки", false);
            Canvas.SetLeft(iconDownloads, 63.0);
            Canvas.SetTop(iconDownloads, 428.0);
            root.Children.Add(iconDownloads);

            // Right floating Studio Forge Obsidian workspace window
            double winLeft = 224.0;
            double winTop = 22.0;
            double winW = w - winLeft - 24.0;
            double winH = h - taskbarH - winTop - 16.0;

            var workspaceFrame = new Border
            {
                Width = winW,
                Height = winH,
                CornerRadius = new CornerRadius(12),
                Background = StudioTokens.Brush(StudioTokens.ColorFromHex(0xFF, 0x10, 0x14, 0x1C)),
                BorderBrush = StudioTokens.Brush(StudioTokens.BorderTranslucent),
                BorderThickness = new Thickness(1)
            };
            Canvas.SetLeft(workspaceFrame, winLeft);
            Canvas.SetTop(workspaceFrame, winTop);
            root.Children.Add(workspaceFrame);

            // Window titlebar
            var titleBar = new Border
            {
                Width = winW - 2.0,
                Height = 38.0,
                CornerRadius = new CornerRadius(11, 11, 0, 0),
                Background = StudioTokens.Brush(StudioTokens.ColorFromHex(0xFF, 0x14, 0x18, 0x22)),
                BorderBrush = StudioTokens.Brush(StudioTokens.DividerHairline),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(16, 0, 16, 0)
            };
            var titleRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleRow.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 9,
                Height = 9,
                Fill = StudioTokens.Brush(StudioTokens.EmeraldBright),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            titleRow.Children.Add(new TextBlock
            {
                Text = "Antigravity · Рабочее пространство",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                VerticalAlignment = VerticalAlignment.Center
            });
            titleRow.Children.Add(new Border
            {
                Margin = new Thickness(14, 0, 0, 0),
                CornerRadius = new CornerRadius(6),
                Background = StudioTokens.Brush(StudioTokens.BadgeBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.BadgeBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 2, 8, 2),
                Child = new TextBlock
                {
                    Text = "Skydive v11 · Оверлей",
                    FontFamily = StudioTokens.UiFont,
                    FontSize = 11.0,
                    Foreground = StudioTokens.Brush(StudioTokens.InkSecondary)
                }
            });
            titleBar.Child = titleRow;
            Canvas.SetLeft(titleBar, winLeft + 1.0);
            Canvas.SetTop(titleBar, winTop + 1.0);
            root.Children.Add(titleBar);

            // Main content area cards
            double mainLeft = 256.0;
            var headerText = new TextBlock
            {
                Text = "Турбо-рой · Проверка v11",
                FontFamily = StudioTokens.UiFont,
                FontSize = 20.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary)
            };
            Canvas.SetLeft(headerText, mainLeft);
            Canvas.SetTop(headerText, 82.0);
            root.Children.Add(headerText);

            var subText = new TextBlock
            {
                Text = "Точные круговые подсветки, потоковый голос и плавная прокрутка активны.",
                FontFamily = StudioTokens.UiFont,
                FontSize = 13.0,
                Foreground = StudioTokens.Brush(StudioTokens.InkMuted)
            };
            Canvas.SetLeft(subText, mainLeft);
            Canvas.SetTop(subText, 114.0);
            root.Children.Add(subText);

            var mainCard = new Border
            {
                Width = 612.0,
                Height = 146.0,
                CornerRadius = new CornerRadius(12),
                Background = StudioTokens.Brush(StudioTokens.ColorFromHex(0xFF, 0x16, 0x1B, 0x26)),
                BorderBrush = StudioTokens.Brush(StudioTokens.BorderTranslucent),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(20, 16, 20, 16)
            };
            var cardStack = new StackPanel { Orientation = Orientation.Vertical };
            cardStack.Children.Add(new TextBlock
            {
                Text = "Итоги проверки сборки",
                FontFamily = StudioTokens.UiFont,
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                Margin = new Thickness(0, 0, 0, 8)
            });
            cardStack.Children.Add(new TextBlock
            {
                Text = "• Прозрачный оверлей пропускает клики и исключён из захвата экрана\n" +
                       "• Подсветки центрируются 1:1 с координатами клика и OCR-меток\n" +
                       "• Голосовые правки применяются сразу, без потери контекста",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                LineHeight = 20.0,
                Foreground = StudioTokens.Brush(StudioTokens.InkSecondary)
            });
            mainCard.Child = cardStack;
            Canvas.SetLeft(mainCard, mainLeft);
            Canvas.SetTop(mainCard, 318.0);
            root.Children.Add(mainCard);

            // Secondary subtle content skeleton below so page looks realistically scrollable
            var lowerCard = new Border
            {
                Width = 612.0,
                Height = 132.0,
                CornerRadius = new CornerRadius(12),
                Background = StudioTokens.Brush(StudioTokens.ColorFromHex(0xFF, 0x14, 0x18, 0x22)),
                BorderBrush = StudioTokens.Brush(StudioTokens.DividerHairline),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(20, 16, 20, 16)
            };
            var lowerStack = new StackPanel { Orientation = Orientation.Vertical };
            lowerStack.Children.Add(new TextBlock
            {
                Text = "Журнал этапов",
                FontFamily = StudioTokens.UiFont,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.InkSecondary),
                Margin = new Thickness(0, 0, 0, 8)
            });
            lowerStack.Children.Add(new TextBlock
            {
                Text = "01. Контракт интерфейсов зафиксирован и проверен.\n" +
                       "02. Круговые и прямоугольные подсветки центрируются по цели.\n" +
                       "03. Проверки версий v6–v11 готовы к запуску.",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                LineHeight = 19.0,
                Foreground = StudioTokens.Brush(StudioTokens.InkMuted)
            });
            lowerCard.Child = lowerStack;
            Canvas.SetLeft(lowerCard, mainLeft);
            Canvas.SetTop(lowerCard, 486.0);
            root.Children.Add(lowerCard);

            // Right context metrics panel for balanced 1280x720 workspace composition
            var sideMetrics = new Border
            {
                Width = 316.0,
                Height = 228.0,
                CornerRadius = new CornerRadius(12),
                Background = StudioTokens.Brush(StudioTokens.ColorFromHex(0xFF, 0x13, 0x17, 0x20)),
                BorderBrush = StudioTokens.Brush(StudioTokens.DividerHairline),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(18, 16, 18, 16)
            };
            var metricStack = new StackPanel { Orientation = Orientation.Vertical };
            metricStack.Children.Add(new TextBlock
            {
                Text = "СОСТОЯНИЕ ОВЕРЛЕЯ",
                FontFamily = StudioTokens.UiFont,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.InkMuted),
                Margin = new Thickness(0, 0, 0, 12)
            });
            metricStack.Children.Add(new TextBlock
            {
                Text = "Пропуск кликов\nАктивен · фокус остаётся в окне\n\nЗахват экрана\nИсключён сразу при подключении\n\nНагрузка в простое\n0% · таймер выключен без подсказок",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.0,
                LineHeight = 19.0,
                Foreground = StudioTokens.Brush(StudioTokens.InkSecondary)
            });
            sideMetrics.Child = metricStack;
            Canvas.SetLeft(sideMetrics, 900.0);
            Canvas.SetTop(sideMetrics, 318.0);
            root.Children.Add(sideMetrics);

            // Right subtle scrollbar mock
            var scrollTrack = new Border
            {
                Width = 6.0,
                Height = 110.0,
                CornerRadius = new CornerRadius(3),
                Background = StudioTokens.Brush(StudioTokens.ScrollThumbBg)
            };
            Canvas.SetLeft(scrollTrack, winLeft + winW - 14.0);
            Canvas.SetTop(scrollTrack, 120.0);
            root.Children.Add(scrollTrack);

            // Bottom Windows 11 dark taskbar mock
            var taskbar = new Border
            {
                Width = w,
                Height = taskbarH,
                Background = StudioTokens.Brush(StudioTokens.ColorFromHex(0xFF, 0x0C, 0x0E, 0x14)),
                BorderBrush = StudioTokens.Brush(StudioTokens.DividerHairline),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(20, 0, 20, 0)
            };
            var taskGrid = new Grid();
            taskGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            taskGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var taskIcons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            for (int i = 0; i < 4; i++)
            {
                taskIcons.Children.Add(new Border
                {
                    Width = 22.0,
                    Height = 22.0,
                    CornerRadius = new CornerRadius(5),
                    Margin = new Thickness(5, 0, 5, 0),
                    Background = StudioTokens.Brush(i == 1
                        ? StudioTokens.ColorFromHex(0x38, 0x2D, 0xD4, 0x9A)
                        : StudioTokens.ColorFromHex(0x1E, 0xFF, 0xFF, 0xFF))
                });
            }
            Grid.SetColumn(taskIcons, 0);
            taskGrid.Children.Add(taskIcons);

            var clockText = new TextBlock
            {
                Text = "11:20",
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.5,
                Foreground = StudioTokens.Brush(StudioTokens.InkMuted),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(clockText, 1);
            taskGrid.Children.Add(clockText);
            taskbar.Child = taskGrid;

            Canvas.SetLeft(taskbar, 0.0);
            Canvas.SetTop(taskbar, h - taskbarH);
            root.Children.Add(taskbar);
        }

        private static FrameworkElement CreateMockDesktopShortcut(string monogram, string label, bool isHighlightedTarget)
        {
            var stack = new StackPanel
            {
                Width = 86.0,
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            var tile = new Border
            {
                Width = 46.0,
                Height = 46.0,
                CornerRadius = new CornerRadius(11),
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = StudioTokens.Brush(isHighlightedTarget
                    ? StudioTokens.ColorFromHex(0xFF, 0x18, 0x24, 0x26)
                    : StudioTokens.ColorFromHex(0xFF, 0x16, 0x1A, 0x24)),
                BorderBrush = StudioTokens.Brush(isHighlightedTarget
                    ? StudioTokens.EmeraldBorder
                    : StudioTokens.BorderTranslucent),
                BorderThickness = new Thickness(1)
            };

            var tileGrid = new Grid();
            tileGrid.Children.Add(new TextBlock
            {
                Text = monogram,
                FontFamily = StudioTokens.UiFont,
                FontSize = 14.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(isHighlightedTarget ? StudioTokens.EmeraldBright : StudioTokens.InkSecondary),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });

            // Subtle Windows shortcut arrow badge in bottom-left corner of the tile
            var shortcutBadge = new Border
            {
                Width = 12.0,
                Height = 12.0,
                CornerRadius = new CornerRadius(3),
                Background = StudioTokens.Brush(StudioTokens.ColorFromHex(0xEE, 0x0E, 0x11, 0x18)),
                BorderBrush = StudioTokens.Brush(StudioTokens.BorderTranslucent),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(3, 0, 0, 3),
                Child = new TextBlock
                {
                    Text = "↗",
                    FontFamily = StudioTokens.UiFont,
                    FontSize = 8.0,
                    Foreground = StudioTokens.Brush(StudioTokens.InkSecondary),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            tileGrid.Children.Add(shortcutBadge);
            tile.Child = tileGrid;

            stack.Children.Add(tile);
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.5,
                FontWeight = isHighlightedTarget ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = StudioTokens.Brush(isHighlightedTarget ? StudioTokens.InkPrimary : StudioTokens.InkSecondary),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0)
            });

            return stack;
        }

        private static bool IsCircularHighlightShape(string shape)
        {
            if (string.IsNullOrWhiteSpace(shape)) return false;
            string norm = shape.Trim().ToLowerInvariant();
            return norm == "circle" || norm == "ellipse" || norm == "oval" || norm == "ring";
        }

        private static FrameworkElement BuildHighlightVisual(
            Rect boxDip,
            string label,
            StylePalette palette,
            Rect workArea,
            string shape,
            out UIElement glowElement,
            out ScaleTransform scaleTransform)
        {
            bool isCircle = IsCircularHighlightShape(shape);

            var container = new Canvas
            {
                IsHitTestVisible = false,
                Focusable = false,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };

            scaleTransform = new ScaleTransform(1.0, 1.0, boxDip.Left + (boxDip.Width * 0.5), boxDip.Top + (boxDip.Height * 0.5));
            container.RenderTransform = scaleTransform;

            if (isCircle)
            {
                // Sibling backdrop Ellipse carries the DropShadowEffect so the primary ring stays razor-sharp
                var glowRing = new System.Windows.Shapes.Ellipse
                {
                    Width = boxDip.Width,
                    Height = boxDip.Height,
                    Fill = StudioTokens.Brush(palette.Fill),
                    Stroke = StudioTokens.Brush(palette.Stroke),
                    StrokeThickness = 2.5,
                    SnapsToDevicePixels = true,
                    IsHitTestVisible = false,
                    Effect = new DropShadowEffect
                    {
                        Color = palette.Stroke,
                        BlurRadius = 18.0,
                        ShadowDepth = 0.0,
                        Opacity = 0.56
                    }
                };
                Canvas.SetLeft(glowRing, boxDip.Left);
                Canvas.SetTop(glowRing, boxDip.Top);
                container.Children.Add(glowRing);
                glowElement = glowRing;

                // Crisp primary Studio Forge Ellipse ring (zero blur effect)
                var crispRing = new System.Windows.Shapes.Ellipse
                {
                    Width = boxDip.Width,
                    Height = boxDip.Height,
                    Fill = Brushes.Transparent,
                    Stroke = StudioTokens.Brush(palette.Stroke),
                    StrokeThickness = 2.5,
                    SnapsToDevicePixels = true,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(crispRing, boxDip.Left);
                Canvas.SetTop(crispRing, boxDip.Top);
                container.Children.Add(crispRing);

                // Inner 1px specular sheen ring for Studio Forge glass depth
                if (boxDip.Width > 10.0 && boxDip.Height > 10.0)
                {
                    const double innerInset = 3.5;
                    var specularRing = new System.Windows.Shapes.Ellipse
                    {
                        Width = Math.Max(4.0, boxDip.Width - (innerInset * 2.0)),
                        Height = Math.Max(4.0, boxDip.Height - (innerInset * 2.0)),
                        Fill = Brushes.Transparent,
                        Stroke = StudioTokens.Brush(StudioTokens.BorderSpecularInner),
                        StrokeThickness = 1.0,
                        SnapsToDevicePixels = true,
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(specularRing, boxDip.Left + innerInset);
                    Canvas.SetTop(specularRing, boxDip.Top + innerInset);
                    container.Children.Add(specularRing);
                }
            }
            else
            {
                // Glowing outer highlight frame + subtle translucent fill
                var glowFrame = new Border
                {
                    Width = boxDip.Width,
                    Height = boxDip.Height,
                    CornerRadius = new CornerRadius(10),
                    Background = StudioTokens.Brush(palette.Fill),
                    BorderBrush = StudioTokens.Brush(palette.Stroke),
                    BorderThickness = new Thickness(2.0),
                    SnapsToDevicePixels = true,
                    Effect = new DropShadowEffect
                    {
                        Color = palette.Stroke,
                        BlurRadius = 16.0,
                        ShadowDepth = 0.0,
                        Opacity = 0.48
                    }
                };

                // Inner 1px specular sheen border for Studio Forge glass depth
                glowFrame.Child = new Border
                {
                    CornerRadius = new CornerRadius(8.5),
                    BorderBrush = StudioTokens.Brush(StudioTokens.BorderSpecularInner),
                    BorderThickness = new Thickness(1.0),
                    Background = Brushes.Transparent
                };

                Canvas.SetLeft(glowFrame, boxDip.Left);
                Canvas.SetTop(glowFrame, boxDip.Top);
                container.Children.Add(glowFrame);
                glowElement = glowFrame;

                // Crisp corner accent reticles
                var cornerPath = BuildCornerReticlePath(boxDip.Width, boxDip.Height, palette.AccentInk);
                Canvas.SetLeft(cornerPath, boxDip.Left);
                Canvas.SetTop(cornerPath, boxDip.Top);
                container.Children.Add(cornerPath);
            }

            // Optional crisp Obsidian label badge above (centered pill for circle/ellipse, top-left aligned for rect)
            if (!string.IsNullOrWhiteSpace(label))
            {
                double badgeMaxW = Math.Min(300.0, Math.Max(140.0, workArea.Width - 16.0));
                CornerRadius badgeRadius = isCircle ? new CornerRadius(11) : new CornerRadius(8);
                Thickness badgePadding = isCircle ? new Thickness(10, 4, 11, 4) : new Thickness(9, 4, 10, 4);

                var badgeHost = new Grid
                {
                    MaxWidth = badgeMaxW,
                    SnapsToDevicePixels = true,
                    IsHitTestVisible = false
                };

                // Keep DropShadowEffect on a sibling backdrop so label text stays crisp under SoftwareOnly
                var badgeShadow = new Border
                {
                    CornerRadius = badgeRadius,
                    Background = StudioTokens.Brush(StudioTokens.OverlayCalloutBg),
                    SnapsToDevicePixels = true,
                    IsHitTestVisible = false,
                    Effect = new DropShadowEffect
                    {
                        Color = Colors.Black,
                        BlurRadius = 12.0,
                        ShadowDepth = 3.0,
                        Direction = 270.0,
                        Opacity = 0.45
                    }
                };

                var badge = new Border
                {
                    CornerRadius = badgeRadius,
                    Background = StudioTokens.Brush(StudioTokens.OverlayCalloutBg),
                    BorderBrush = StudioTokens.Brush(palette.Stroke),
                    BorderThickness = new Thickness(1.0),
                    Padding = badgePadding,
                    SnapsToDevicePixels = true,
                    IsHitTestVisible = false
                };

                var badgeRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center
                };
                badgeRow.Children.Add(new System.Windows.Shapes.Ellipse
                {
                    Width = 6.5,
                    Height = 6.5,
                    Fill = StudioTokens.Brush(palette.AccentInk),
                    Margin = new Thickness(0, 0, 7, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                badgeRow.Children.Add(new TextBlock
                {
                    Text = label,
                    FontFamily = StudioTokens.UiFont,
                    FontSize = 12.0,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                });
                badge.Child = badgeRow;

                badgeHost.Children.Add(badgeShadow);
                badgeHost.Children.Add(badge);

                badgeHost.Measure(new Size(badgeMaxW, 40.0));
                double badgeW = Math.Ceiling(badgeHost.DesiredSize.Width);
                double badgeH = Math.Ceiling(badgeHost.DesiredSize.Height);

                double desiredBadgeX = isCircle
                    ? (boxDip.Left + (boxDip.Width * 0.5) - (badgeW * 0.5))
                    : boxDip.Left;
                double badgeX = ClampDouble(
                    desiredBadgeX,
                    workArea.Left + 4.0,
                    Math.Max(workArea.Left + 4.0, workArea.Right - badgeW - 4.0));

                double badgeGap = isCircle ? 8.0 : 6.0;
                double badgeY = boxDip.Top - badgeH - badgeGap;
                if (badgeY < workArea.Top + 4.0)
                {
                    if (isCircle && (boxDip.Bottom + badgeGap + badgeH <= workArea.Bottom - 4.0))
                    {
                        badgeY = boxDip.Bottom + badgeGap;
                    }
                    else
                    {
                        badgeY = Math.Min(workArea.Bottom - badgeH - 4.0, boxDip.Top + 6.0);
                    }
                }

                Canvas.SetLeft(badgeHost, badgeX);
                Canvas.SetTop(badgeHost, badgeY);
                container.Children.Add(badgeHost);
            }

            return container;
        }

        private static System.Windows.Shapes.Path BuildCornerReticlePath(double w, double h, Color strokeColor)
        {
            double arm = Math.Min(14.0, Math.Min(w, h) * 0.25);
            if (arm < 5.0) arm = 5.0;
            const double pad = 1.0;

            var geom = new StreamGeometry();
            using (StreamGeometryContext ctx = geom.Open())
            {
                // Top-left
                ctx.BeginFigure(new Point(pad, pad + arm), false, false);
                ctx.LineTo(new Point(pad, pad), true, false);
                ctx.LineTo(new Point(pad + arm, pad), true, false);

                // Top-right
                ctx.BeginFigure(new Point(w - pad - arm, pad), false, false);
                ctx.LineTo(new Point(w - pad, pad), true, false);
                ctx.LineTo(new Point(w - pad, pad + arm), true, false);

                // Bottom-left
                ctx.BeginFigure(new Point(pad, h - pad - arm), false, false);
                ctx.LineTo(new Point(pad, h - pad), true, false);
                ctx.LineTo(new Point(pad + arm, h - pad), true, false);

                // Bottom-right
                ctx.BeginFigure(new Point(w - pad - arm, h - pad), false, false);
                ctx.LineTo(new Point(w - pad, h - pad), true, false);
                ctx.LineTo(new Point(w - pad, h - pad - arm), true, false);
            }
            geom.Freeze();

            return new System.Windows.Shapes.Path
            {
                Data = geom,
                Stroke = StudioTokens.Brush(strokeColor),
                StrokeThickness = 2.0,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false
            };
        }

        private static FrameworkElement BuildCalloutVisual(
            double anchorX,
            double anchorY,
            string text,
            StylePalette palette,
            Rect workArea,
            out bool placedAbove,
            out TranslateTransform translateTransform)
        {
            double maxCardW = Math.Min(CalloutMaxWidthDip, Math.Max(CalloutMinWidthDip, workArea.Width - 24.0));
            double minCardW = Math.Min(CalloutMinWidthDip, maxCardW);

            // Build glassmorphic Obsidian Dark "облачко" card with sibling shadow backdrop (keeps text razor-sharp)
            var cardHost = new Grid
            {
                MinWidth = minCardW,
                MaxWidth = maxCardW,
                MaxHeight = CalloutMaxHeightDip,
                SnapsToDevicePixels = true,
                IsHitTestVisible = false
            };

            var cardShadow = new Border
            {
                CornerRadius = new CornerRadius(15),
                Margin = new Thickness(1.0),
                Background = StudioTokens.Brush(StudioTokens.OverlayCalloutBg),
                SnapsToDevicePixels = true,
                IsHitTestVisible = false,
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 24.0,
                    ShadowDepth = 6.0,
                    Direction = 270.0,
                    Opacity = 0.56
                }
            };

            var outerRim = new Border
            {
                CornerRadius = new CornerRadius(15),
                BorderBrush = StudioTokens.Brush(StudioTokens.AmbientRimOuter),
                BorderThickness = new Thickness(1.0),
                SnapsToDevicePixels = true,
                IsHitTestVisible = false
            };

            var glassBody = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = StudioTokens.Brush(StudioTokens.OverlayCalloutBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.OverlayCalloutBorder),
                BorderThickness = new Thickness(1.0),
                SnapsToDevicePixels = true
            };

            var cardLayout = new Grid();
            cardLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cardLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Top 1px specular glass sheen line
            var topSpecular = new Border
            {
                Height = 1.0,
                Margin = new Thickness(14, 0, 14, 0),
                Background = StudioTokens.TopSpecularBrush,
                VerticalAlignment = VerticalAlignment.Top
            };
            Grid.SetRow(topSpecular, 0);
            cardLayout.Children.Add(topSpecular);

            // Accent indicator + crisp Cyrillic text body
            var bodyGrid = new Grid
            {
                Margin = new Thickness(14, 11, 16, 12)
            };
            bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var accentPill = new Border
            {
                Width = 3.5,
                CornerRadius = new CornerRadius(2),
                Background = StudioTokens.Brush(palette.Stroke),
                Margin = new Thickness(0, 2, 11, 2),
                VerticalAlignment = VerticalAlignment.Stretch
            };
            Grid.SetColumn(accentPill, 0);
            bodyGrid.Children.Add(accentPill);

            var textBlock = new TextBlock
            {
                Text = text,
                FontFamily = StudioTokens.UiFont,
                FontSize = 13.5,
                LineHeight = 19.5,
                FontWeight = FontWeights.Normal,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = CalloutMaxHeightDip - 28.0
            };
            Grid.SetColumn(textBlock, 1);
            bodyGrid.Children.Add(textBlock);

            Grid.SetRow(bodyGrid, 1);
            cardLayout.Children.Add(bodyGrid);

            glassBody.Child = cardLayout;
            outerRim.Child = glassBody;
            cardHost.Children.Add(cardShadow);
            cardHost.Children.Add(outerRim);

            cardHost.Measure(new Size(maxCardW, CalloutMaxHeightDip));
            double bubbleW = Math.Min(maxCardW, Math.Max(minCardW, Math.Ceiling(cardHost.DesiredSize.Width) + 4.0));
            cardHost.Width = bubbleW;
            // Re-measure at the exact locked width so line wrapping and height stay 100% in sync (zero bottom clipping)
            cardHost.Measure(new Size(bubbleW, CalloutMaxHeightDip));
            double bubbleH = Math.Min(CalloutMaxHeightDip, Math.Max(42.0, Math.Ceiling(cardHost.DesiredSize.Height) + 2.0));
            cardHost.Height = bubbleH;

            Rect bubbleRect = ClampCalloutToWorkArea(anchorX, anchorY, bubbleW, bubbleH, workArea, out placedAbove);

            var container = new Canvas
            {
                IsHitTestVisible = false,
                Focusable = false,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };
            translateTransform = new TranslateTransform(0.0, 0.0);
            container.RenderTransform = translateTransform;

            Canvas.SetLeft(cardHost, bubbleRect.Left);
            Canvas.SetTop(cardHost, bubbleRect.Top);
            container.Children.Add(cardHost);

            // Seamless directional pointer tail clamped away from rounded corners
            double tailTipX = ClampDouble(
                anchorX,
                bubbleRect.Left + 22.0,
                Math.Max(bubbleRect.Left + 22.0, bubbleRect.Right - 22.0));

            System.Windows.Shapes.Path tailFill;
            System.Windows.Shapes.Path tailStroke;
            BuildCalloutTailPaths(bubbleRect, tailTipX, placedAbove, out tailFill, out tailStroke);
            container.Children.Add(tailFill);
            container.Children.Add(tailStroke);

            // Subtle luminous target anchor dot so pointer clearly locks onto target
            double dotX = ClampDouble(anchorX, workArea.Left + 6.0, Math.Max(workArea.Left + 6.0, workArea.Right - 6.0));
            double dotY = ClampDouble(anchorY, workArea.Top + 6.0, Math.Max(workArea.Top + 6.0, workArea.Bottom - 6.0));
            var anchorHalo = new System.Windows.Shapes.Ellipse
            {
                Width = 12.0,
                Height = 12.0,
                Fill = StudioTokens.Brush(palette.Fill),
                Stroke = StudioTokens.Brush(palette.Stroke),
                StrokeThickness = 1.5,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(anchorHalo, dotX - 6.0);
            Canvas.SetTop(anchorHalo, dotY - 6.0);
            container.Children.Add(anchorHalo);

            var anchorCore = new System.Windows.Shapes.Ellipse
            {
                Width = 4.0,
                Height = 4.0,
                Fill = StudioTokens.Brush(palette.AccentInk),
                IsHitTestVisible = false
            };
            Canvas.SetLeft(anchorCore, dotX - 2.0);
            Canvas.SetTop(anchorCore, dotY - 2.0);
            container.Children.Add(anchorCore);

            return container;
        }

        private static void BuildCalloutTailPaths(
            Rect bubbleRect,
            double tailTipX,
            bool placedAbove,
            out System.Windows.Shapes.Path tailFill,
            out System.Windows.Shapes.Path tailStroke)
        {
            double leftBaseX = tailTipX - CalloutTailHalfWidthDip;
            double rightBaseX = tailTipX + CalloutTailHalfWidthDip;

            double fillBaseY;
            double strokeBaseY;
            double tipY;

            if (placedAbove)
            {
                // Bubble above anchor -> tail points DOWN
                fillBaseY = bubbleRect.Bottom - 2.5;
                strokeBaseY = bubbleRect.Bottom - 1.0;
                tipY = bubbleRect.Bottom + CalloutTailHeightDip - 1.0;
            }
            else
            {
                // Bubble below anchor -> tail points UP
                fillBaseY = bubbleRect.Top + 2.5;
                strokeBaseY = bubbleRect.Top + 1.0;
                tipY = bubbleRect.Top - CalloutTailHeightDip + 1.0;
            }

            var fillGeom = new StreamGeometry();
            using (StreamGeometryContext ctx = fillGeom.Open())
            {
                ctx.BeginFigure(new Point(leftBaseX + 0.5, fillBaseY), true, true);
                ctx.LineTo(new Point(tailTipX, tipY), true, false);
                ctx.LineTo(new Point(rightBaseX - 0.5, fillBaseY), true, false);
            }
            fillGeom.Freeze();

            tailFill = new System.Windows.Shapes.Path
            {
                Data = fillGeom,
                Fill = StudioTokens.Brush(StudioTokens.OverlayCalloutBg),
                IsHitTestVisible = false
            };

            var strokeGeom = new StreamGeometry();
            using (StreamGeometryContext ctx = strokeGeom.Open())
            {
                ctx.BeginFigure(new Point(leftBaseX, strokeBaseY), false, false);
                ctx.LineTo(new Point(tailTipX, tipY), true, false);
                ctx.LineTo(new Point(rightBaseX, strokeBaseY), true, false);
            }
            strokeGeom.Freeze();

            tailStroke = new System.Windows.Shapes.Path
            {
                Data = strokeGeom,
                Stroke = StudioTokens.Brush(StudioTokens.OverlayCalloutBorder),
                StrokeThickness = 1.0,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false
            };
        }

        private static FrameworkElement BuildClickPulseVisual(
            double anchorX,
            double anchorY,
            StylePalette palette,
            out ScaleTransform ringScale)
        {
            const double maxDiameter = 46.0;
            const double half = maxDiameter * 0.5;

            var host = new Grid
            {
                Width = maxDiameter,
                Height = maxDiameter,
                IsHitTestVisible = false,
                Focusable = false
            };

            ringScale = new ScaleTransform(0.24, 0.24, half, half);

            var outerRing = new System.Windows.Shapes.Ellipse
            {
                Width = maxDiameter,
                Height = maxDiameter,
                Stroke = StudioTokens.Brush(palette.Stroke),
                StrokeThickness = 2.0,
                Fill = StudioTokens.Brush(palette.Fill),
                RenderTransform = ringScale,
                IsHitTestVisible = false
            };
            host.Children.Add(outerRing);

            var centerDot = new System.Windows.Shapes.Ellipse
            {
                Width = 6.0,
                Height = 6.0,
                Fill = StudioTokens.Brush(palette.AccentInk),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            host.Children.Add(centerDot);

            Canvas.SetLeft(host, anchorX - half);
            Canvas.SetTop(host, anchorY - half);
            return host;
        }

        private void EnsureReadingHudCreated()
        {
            if (_hudRoot != null) return;

            _hudRoot = BuildReadingHudVisual(
                out _hudStatusDot,
                out _hudStatusLabel,
                out _hudSpeedBadge,
                out _hudSpeedLabel);
            _hudRoot.Visibility = Visibility.Collapsed;
            _hudLayer.Children.Add(_hudRoot);
        }

        private static FrameworkElement BuildReadingHudVisual(
            out System.Windows.Shapes.Ellipse statusDot,
            out TextBlock statusLabel,
            out Border speedBadge,
            out TextBlock speedLabel)
        {
            var hudHost = new Grid
            {
                SnapsToDevicePixels = true,
                IsHitTestVisible = false
            };

            // Sibling shadow backdrop so Reading HUD typography stays crisp under SoftwareOnly
            var hudShadow = new Border
            {
                CornerRadius = new CornerRadius(18),
                Background = StudioTokens.Brush(StudioTokens.OverlayHudBg),
                SnapsToDevicePixels = true,
                IsHitTestVisible = false,
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 18.0,
                    ShadowDepth = 4.0,
                    Direction = 270.0,
                    Opacity = 0.50
                }
            };

            var outer = new Border
            {
                CornerRadius = new CornerRadius(18),
                Background = StudioTokens.Brush(StudioTokens.OverlayHudBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.OverlayCalloutBorder),
                BorderThickness = new Thickness(1.0),
                Padding = new Thickness(14, 8, 14, 8),
                SnapsToDevicePixels = true,
                IsHitTestVisible = false
            };

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            statusDot = new System.Windows.Shapes.Ellipse
            {
                Width = 8.0,
                Height = 8.0,
                Fill = StudioTokens.Brush(StudioTokens.EmeraldBright),
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(statusDot);

            statusLabel = new TextBlock
            {
                Text = "Плавная прокрутка",
                FontFamily = StudioTokens.UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                Foreground = StudioTokens.Brush(StudioTokens.InkPrimary),
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 280.0,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            row.Children.Add(statusLabel);

            speedLabel = new TextBlock
            {
                Text = string.Empty,
                FontFamily = StudioTokens.UiFont,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = StudioTokens.Brush(StudioTokens.EmeraldBright),
                VerticalAlignment = VerticalAlignment.Center
            };

            speedBadge = new Border
            {
                CornerRadius = new CornerRadius(9),
                Background = StudioTokens.Brush(StudioTokens.BadgeBg),
                BorderBrush = StudioTokens.Brush(StudioTokens.BadgeBorder),
                BorderThickness = new Thickness(1.0),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = speedLabel
            };
            row.Children.Add(speedBadge);

            outer.Child = row;
            hudHost.Children.Add(hudShadow);
            hudHost.Children.Add(outer);
            return hudHost;
        }

        private static void UpdateReadingHudElements(
            System.Windows.Shapes.Ellipse statusDot,
            TextBlock statusLabel,
            Border speedBadge,
            TextBlock speedLabel,
            string statusText,
            string speedText,
            bool paused)
        {
            Color accent = paused ? StudioTokens.AmberBright : StudioTokens.EmeraldBright;
            if (statusDot != null)
            {
                statusDot.Fill = StudioTokens.Brush(accent);
            }
            if (statusLabel != null)
            {
                statusLabel.Text = statusText;
            }
            if (speedLabel != null && speedBadge != null)
            {
                if (string.IsNullOrWhiteSpace(speedText))
                {
                    speedBadge.Visibility = Visibility.Collapsed;
                }
                else
                {
                    speedLabel.Text = speedText;
                    speedLabel.Foreground = StudioTokens.Brush(accent);
                    speedBadge.Visibility = Visibility.Visible;
                }
            }
        }

        private void PositionReadingHud()
        {
            if (_hudRoot == null) return;

            CaptureViewport vp = GetSafeCaptureViewport();
            int centerPx = vp.Left + (vp.Width / 2);
            int centerPy = vp.Top + (vp.Height / 2);
            Rect workArea = GetMonitorWorkAreaInCanvas(centerPx, centerPy);

            _hudRoot.Measure(new Size(460.0, 80.0));
            double pillW = Math.Ceiling(_hudRoot.DesiredSize.Width);
            double pillH = Math.Ceiling(_hudRoot.DesiredSize.Height);

            double x = ClampDouble(
                workArea.Right - pillW - 20.0,
                workArea.Left + 8.0,
                Math.Max(workArea.Left + 8.0, workArea.Right - pillW - 8.0));
            double y = ClampDouble(
                workArea.Bottom - pillH - 18.0,
                workArea.Top + 8.0,
                Math.Max(workArea.Top + 8.0, workArea.Bottom - pillH - 8.0));

            Canvas.SetLeft(_hudRoot, x);
            Canvas.SetTop(_hudRoot, y);
        }

        private void EvictOldestIfNeeded(OverlayItemKind kind, int maxCount)
        {
            int count = 0;
            int oldestIndex = -1;
            for (int i = 0; i < _activeItems.Count; i++)
            {
                if (_activeItems[i].Kind == kind)
                {
                    if (oldestIndex < 0) oldestIndex = i;
                    count++;
                }
            }

            if (count >= maxCount && oldestIndex >= 0)
            {
                RemoveActiveItemAt(oldestIndex);
            }
        }

        private void RemoveActiveItemAt(int index)
        {
            ActiveOverlayItem item = _activeItems[index];
            if (item.RootElement != null)
            {
                _annotationLayer.Children.Remove(item.RootElement);
            }
            item.RootElement = null;
            item.GlowElement = null;
            item.Scale = null;
            item.Translate = null;
            _activeItems.RemoveAt(index);
        }

        private void ClearAnnotationsInternal()
        {
            for (int i = _activeItems.Count - 1; i >= 0; i--)
            {
                RemoveActiveItemAt(i);
            }
            _annotationLayer.Children.Clear();
        }

        private void EnsureAnimTimerRunning()
        {
            if (_isClosed) return;
            if (!_animTimer.IsEnabled)
            {
                _animTimer.Start();
            }
        }

        private void StopAnimTimerIfIdle()
        {
            if (_activeItems.Count == 0 && (!_hudVisible || _hudPaused))
            {
                if (_animTimer.IsEnabled)
                {
                    _animTimer.Stop();
                }
            }
        }

        private void OnAnimTimerTick(object sender, EventArgs e)
        {
            if (_isClosed)
            {
                _animTimer.Stop();
                return;
            }

            ulong now = NativeMethods.GetTickCount64();

            for (int i = _activeItems.Count - 1; i >= 0; i--)
            {
                ActiveOverlayItem item = _activeItems[i];
                double ageMs = now >= item.CreatedTick ? (double)(now - item.CreatedTick) : 0.0;
                double durMs = Math.Max(1.0, (double)item.DurationMs);

                if (ageMs >= durMs)
                {
                    RemoveActiveItemAt(i);
                    continue;
                }

                if (item.Kind == OverlayItemKind.ClickPulse)
                {
                    double t = ClampDouble(ageMs / durMs, 0.0, 1.0);
                    double easeOut = 1.0 - Math.Pow(1.0 - t, 3.0);
                    if (item.Scale != null)
                    {
                        double s = 0.24 + (0.86 * easeOut);
                        item.Scale.ScaleX = s;
                        item.Scale.ScaleY = s;
                    }
                    if (item.RootElement != null)
                    {
                        item.RootElement.Opacity = (1.0 - t) * 0.90;
                    }
                }
                else if (item.Kind == OverlayItemKind.Highlight)
                {
                    const double fadeInMs = 180.0;
                    const double fadeOutMs = 320.0;
                    double opacity = 1.0;

                    if (ageMs < fadeInMs)
                    {
                        double t = ageMs / fadeInMs;
                        double ease = 1.0 - Math.Pow(1.0 - t, 3.0);
                        opacity = ease;
                        if (item.Scale != null)
                        {
                            double s = 0.96 + (0.04 * ease);
                            item.Scale.ScaleX = s;
                            item.Scale.ScaleY = s;
                        }
                    }
                    else
                    {
                        if (item.Scale != null && item.Scale.ScaleX != 1.0)
                        {
                            item.Scale.ScaleX = 1.0;
                            item.Scale.ScaleY = 1.0;
                        }

                        double remaining = durMs - ageMs;
                        if (remaining < fadeOutMs)
                        {
                            opacity = ClampDouble(remaining / fadeOutMs, 0.0, 1.0);
                        }
                    }

                    if (item.RootElement != null)
                    {
                        item.RootElement.Opacity = opacity;
                    }
                    if (item.GlowElement != null)
                    {
                        double pulse = 0.86 + (0.14 * Math.Sin((ageMs / 1000.0) * 3.6));
                        item.GlowElement.Opacity = pulse;
                    }
                }
                else if (item.Kind == OverlayItemKind.Callout)
                {
                    const double fadeInMs = 200.0;
                    const double fadeOutMs = 350.0;
                    double opacity = 1.0;

                    if (ageMs < fadeInMs)
                    {
                        double t = ageMs / fadeInMs;
                        double ease = 1.0 - Math.Pow(1.0 - t, 3.0);
                        opacity = ease;
                        if (item.Translate != null)
                        {
                            item.Translate.Y = item.EntryOffsetY * (1.0 - ease);
                        }
                    }
                    else
                    {
                        if (item.Translate != null && item.Translate.Y != 0.0)
                        {
                            item.Translate.Y = 0.0;
                        }

                        double remaining = durMs - ageMs;
                        if (remaining < fadeOutMs)
                        {
                            opacity = ClampDouble(remaining / fadeOutMs, 0.0, 1.0);
                        }
                    }

                    if (item.RootElement != null)
                    {
                        item.RootElement.Opacity = opacity;
                    }
                }
            }

            if (_hudVisible && !_hudPaused && _hudStatusDot != null)
            {
                double phase = (now % 1800UL) / 1800.0;
                _hudStatusDot.Opacity = 0.52 + (0.48 * (0.5 + (0.5 * Math.Sin(phase * Math.PI * 2.0))));
            }

            StopAnimTimerIfIdle();
        }

        private static StylePalette ResolveStylePalette(string style)
        {
            string key = string.IsNullOrWhiteSpace(style)
                ? "emerald"
                : style.Trim().ToLowerInvariant();

            if (key == "sky" || key == "info")
            {
                return new StylePalette
                {
                    Stroke = StudioTokens.OverlayHighlightSky,
                    Fill = StudioTokens.OverlayHighlightSkyFill,
                    AccentInk = StudioTokens.SkyBright
                };
            }

            if (key == "amber" || key == "warn" || key == "warning")
            {
                return new StylePalette
                {
                    Stroke = StudioTokens.OverlayHighlightAmber,
                    Fill = StudioTokens.OverlayHighlightAmberFill,
                    AccentInk = StudioTokens.AmberBright
                };
            }

            if (key == "coral" || key == "alert" || key == "error")
            {
                return new StylePalette
                {
                    Stroke = StudioTokens.OverlayHighlightCoral,
                    Fill = StudioTokens.OverlayHighlightCoralFill,
                    AccentInk = StudioTokens.CoralBright
                };
            }

            return new StylePalette
            {
                Stroke = StudioTokens.OverlayHighlightEmerald,
                Fill = StudioTokens.OverlayHighlightEmeraldFill,
                AccentInk = StudioTokens.EmeraldBright
            };
        }

        private static double ClampDouble(double value, double min, double max)
        {
            if (max < min) return min;
            if (double.IsNaN(value) || double.IsNegativeInfinity(value)) return min;
            if (double.IsPositiveInfinity(value)) return max;
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static int ClampInt(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
