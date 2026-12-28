using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Automation;

namespace DeskDiveTray
{
    internal sealed class UiMark
    {
        public int Id;
        public int X1000;
        public int Y1000;
        public int W1000;
        public int H1000;
        public string Source; // "UIA" or "OCR"
        public string Label;
    }

    internal sealed class UiStateSignals
    {
        public bool IsAiChatOrIdeApp;
        public bool HasQueuedMessages;
        public int QueuedMessageCount;
        public bool IsAgentBusyGenerating;
        public bool HasUnsubmittedDraft;
        public bool HasAuthOrCheckpointPrompt;
        public string ChatTranscriptTailHash;   // 16 lowercase hex chars ("" if empty)
        public string SummaryLine;              // compact <= 260 chars single line
        public List<string> MatchedEvidence;    // up to 4 short verbatim matched snippets

        public UiStateSignals()
        {
            ChatTranscriptTailHash = "";
            SummaryLine = "";
            MatchedEvidence = new List<string>(4);
        }
    }

    internal struct CaptureViewport
    {
        public int Left;
        public int Top;
        public int Width;
        public int Height;
    }

    internal static class ScreenAndUia
    {
        private const int SRCCOPY = 0x00CC0020;
        private const int COLORONCOLOR = 3;
        private const int HALFTONE = 4;
        private const uint BI_RGB = 0u;
        private const uint DIB_RGB_COLORS = 0u;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000u;

        private const long ProcCacheTtlMs = 5000L;
        internal const ulong WindowListCacheTtlMs = 1500UL;
        private const long TaskbarCacheTtlMs = 30000L;
        private const long SlowOrBlindUiaCacheTtlMs = 180000L;
        private const long ProcessBlindUiaCacheTtlMs = 600000L;
        private const int ProcessBlindUiaCacheMaxEntries = 64;
        private const long ChromiumWakeCacheTtlMs = 60000L;

        private const int OcrCaptureMaxWidth = 1600;
        private const int OcrScaleMaxWidth = 1440;
        private const int OcrColdBudgetMs = 1100;
        private const int OcrWarmBudgetMs = 450;
        private const int HeavyBfsHardBudgetMs = 110;
        private const int HeavyBfsWaitCapMs = 135;
        private const int HeavyBfsEarlyStopItems = 16;
        private const int HeavyBfsMinRichItems = 12;
        private const long HeavyBfsEarlyStopAfterMs = 40L;
        private const int BfsMaxSiblingsPerNode = 40;
        private const int RichMarksJpegMaxWidth = 1280;
        private const long RichMarksJpegQuality = 68L;
        internal const int FollowUpJpegMaxWidth = 1080;
        internal const long FollowUpJpegQuality = 72L;
        private const int LowMarksJpegMaxWidth = 1440;
        private const long LowMarksJpegQuality = 72L;
        private const int RichMarksThreshold = 10;
        private const int GridMarksThreshold = 8;
        private const int CompactFollowUpMaxSummaryMarks = 48;
        private const int CompactFollowUpMaxTopChromeMarks = 6;
        private const int CompactFollowUpMaxLabelChars = 28;
        private const int CompactFollowUpMaxValueChars = 20;

        internal static int CurrentRichJpegMaxWidth
        {
            get { return RichMarksJpegMaxWidth; }
        }

        internal static int CurrentOcrCaptureMaxWidth
        {
            get { return OcrCaptureMaxWidth; }
        }

        internal static int GetOcrScaleMaxWidth()
        {
            return OcrScaleMaxWidth;
        }

        internal static int CurrentMaxMarks
        {
            get { return MaxMarks; }
        }

        private const int MaxMarks = 64;
        private const int BodyContentMinY1000 = 150;
        private const int MinBodyUiaToSkipOcr = 8;
        private const int MarkThirdQuotaTop = 21;
        private const int MarkThirdQuotaMid = 22;
        private const int MarkThirdQuotaBot = 21;
        private const int BottomZoneReservedSlots = 10;
        private const int BottomZoneMinY1000 = 780;
        private const double DedupRadiusPx = 18.0;
        private const int BfsMaxNodes = 180;
        private const int BfsMaxDepth = 12;
        private const int ThumbW = 64;
        private const int ThumbH = 48;
        private const long DesktopActiveGuardMs = 15000L;

        private const int MaxMainWindowsInSummary = 16;
        private const int MaxPopupWindowsInSummary = 4;
        private const long FgWatchdogHangMs = 1500L;
        private const long TaskbarWatchdogHangMs = 2000L;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr FindWindowW(string lpClassName, string lpWindowName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr FindWindowExW(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string lpszWindow);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool BitBlt(
            IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight,
            IntPtr hdcSrc, int nXSrc, int nYSrc, int dwRop);

        [DllImport("gdi32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool StretchBlt(
            IntPtr hdcDest, int nXOriginDest, int nYOriginDest, int nWidthDest, int nHeightDest,
            IntPtr hdcSrc, int nXOriginSrc, int nYOriginSrc, int nWidthSrc, int nHeightSrc,
            int dwRop);

        [DllImport("gdi32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int SetStretchBltMode(IntPtr hdc, int iStretchMode);

        [DllImport("gdi32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool SetBrushOrgEx(IntPtr hdc, int nXOrg, int nYOrg, IntPtr lppt);

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO_32
        {
            public BITMAPINFOHEADER bmiHeader;
            public uint bmiColors0;
        }

        [DllImport("gdi32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

        [DllImport("gdi32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool DeleteObject(IntPtr ho);

        [DllImport("gdi32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr CreateDIBSection(
            IntPtr hdc,
            ref BITMAPINFO_32 pbmi,
            uint usage,
            out IntPtr ppvBits,
            IntPtr hSection,
            uint offset);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool QueryFullProcessImageNameW(
            IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern void CopyNativeMemory(IntPtr dest, IntPtr src, UIntPtr length);

        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint GetCurrentProcessId();

        private const uint CURSOR_SHOWING = 0x00000001u;
        private static readonly IntPtr IDC_IBEAM = new IntPtr(32513);

        [StructLayout(LayoutKind.Sequential)]
        private struct CURSORINFO
        {
            public uint cbSize;
            public uint flags;
            public IntPtr hCursor;
            public NativeMethods.POINT ptScreenPos;
        }

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorInfo(ref CURSORINFO pci);

        [DllImport("user32.dll", EntryPoint = "LoadCursorW", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);

        private struct ProcCacheEntry
        {
            public string Name;
            public long TimestampMs;
        }

        private struct SlowOrBlindCacheKey : IEquatable<SlowOrBlindCacheKey>
        {
            public readonly long Hwnd;
            public readonly string ProcNameLower;

            public SlowOrBlindCacheKey(long hwnd, string procName)
            {
                Hwnd = hwnd;
                ProcNameLower = string.IsNullOrEmpty(procName) ? "" : procName.Trim().ToLowerInvariant();
            }

            public bool Equals(SlowOrBlindCacheKey other)
            {
                return Hwnd == other.Hwnd &&
                       string.Equals(ProcNameLower, other.ProcNameLower, StringComparison.Ordinal);
            }

            public override bool Equals(object obj)
            {
                return (obj is SlowOrBlindCacheKey) && Equals((SlowOrBlindCacheKey)obj);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    return (Hwnd.GetHashCode() * 397) ^ StringComparer.Ordinal.GetHashCode(ProcNameLower ?? "");
                }
            }
        }

        private struct SlowOrBlindCacheEntry
        {
            public long TimestampMs;
        }

        private sealed class SharedBitmapBox
        {
            private Bitmap _bmp;
            private int _refCount;

            public SharedBitmapBox(Bitmap bmp)
            {
                _bmp = bmp;
                _refCount = 1;
            }

            public Bitmap Bitmap
            {
                get { return _bmp; }
            }

            public bool TryAddRef()
            {
                while (true)
                {
                    int cur = Interlocked.CompareExchange(ref _refCount, 0, 0);
                    if (cur <= 0) return false;
                    if (Interlocked.CompareExchange(ref _refCount, cur + 1, cur) == cur)
                    {
                        return true;
                    }
                }
            }

            public void Release()
            {
                if (Interlocked.Decrement(ref _refCount) == 0)
                {
                    Bitmap b = Interlocked.Exchange(ref _bmp, null);
                    if (b != null)
                    {
                        try { b.Dispose(); } catch { }
                    }
                }
            }
        }

        private sealed class OcrAsyncGate
        {
            private ManualResetEventSlim _doneEvent;
            private CancellationTokenSource _linkedCts;
            private int _disposeGate;
            public volatile List<RawAnchor> Anchors;
            public long ElapsedMs;

            public OcrAsyncGate(CancellationToken parentCancel)
            {
                _doneEvent = new ManualResetEventSlim(false);
                _linkedCts = CancellationTokenSource.CreateLinkedTokenSource(parentCancel);
                _disposeGate = 2; // 1 ref owned by caller, 1 ref owned by worker
            }

            public CancellationToken Token
            {
                get { return _linkedCts.Token; }
            }

            public void SignalWorkerDone(List<RawAnchor> anchors, long elapsedMs)
            {
                Anchors = anchors;
                Interlocked.Exchange(ref ElapsedMs, elapsedMs);
                ManualResetEventSlim evt = _doneEvent;
                if (evt != null)
                {
                    try { evt.Set(); } catch { }
                }
                ReleaseRef();
            }

            public bool Wait(int timeoutMs, CancellationToken cancel)
            {
                ManualResetEventSlim evt = _doneEvent;
                if (evt == null) return false;
                try
                {
                    if (cancel.IsCancellationRequested) return false;
                    return evt.Wait(timeoutMs > 0 ? timeoutMs : 1, cancel);
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
                catch
                {
                    return false;
                }
            }

            public void CancelNonBlocking()
            {
                CancellationTokenSource cts = _linkedCts;
                if (cts != null)
                {
                    try { cts.Cancel(); } catch { }
                }
            }

            public void ReleaseRef()
            {
                if (Interlocked.Decrement(ref _disposeGate) == 0)
                {
                    ManualResetEventSlim evt = Interlocked.Exchange(ref _doneEvent, null);
                    if (evt != null)
                    {
                        try { evt.Dispose(); } catch { }
                    }
                    CancellationTokenSource cts = Interlocked.Exchange(ref _linkedCts, null);
                    if (cts != null)
                    {
                        try { cts.Dispose(); } catch { }
                    }
                }
            }
        }

        private static readonly object HwndLock = new object();
        private static IntPtr _lastExternalHwnd = IntPtr.Zero;
        private static long _desktopActiveUntilMs = -60000L;

        private static readonly object ViewportLock = new object();
        private static CaptureViewport _lastCaptureViewport;
        private static bool _hasLastCaptureViewport;

        private static readonly object ProcCacheLock = new object();
        private static readonly Dictionary<uint, ProcCacheEntry> ProcNameCache = new Dictionary<uint, ProcCacheEntry>(64);
        private static readonly Stopwatch UptimeClock = Stopwatch.StartNew();

        private static readonly int CurrentProcessId = GetCurrentProcessIdSafe();

        private static readonly object WindowListCacheLock = new object();
        private static string _windowListCacheValue = null;
        private static long _windowListCacheTimeMs = -60000L;
        private static IntPtr _windowListCacheFgHwnd = IntPtr.Zero;
        private static int _windowListCacheGen;

        private static readonly object TaskbarCacheLock = new object();
        private static string _taskbarCacheValue = null;
        private static long _taskbarCacheTimeMs = -60000L;
        private static CaptureViewport _taskbarCacheViewport;
        private static IntPtr _taskbarCacheFgHwnd = IntPtr.Zero;
        private static int _taskbarCacheGen;
        private static int _taskbarBgRefreshActive;

        private static readonly object SlowOrBlindCacheLock = new object();
        private static readonly Dictionary<SlowOrBlindCacheKey, SlowOrBlindCacheEntry> SlowOrBlindUiaCache = new Dictionary<SlowOrBlindCacheKey, SlowOrBlindCacheEntry>(32);
        private static readonly Dictionary<string, SlowOrBlindCacheEntry> SlowOrBlindProcessUiaCache = new Dictionary<string, SlowOrBlindCacheEntry>(32, StringComparer.Ordinal);

        private static readonly object ChromiumWakeLock = new object();
        private static readonly Dictionary<long, long> WokenChromiumHwnds = new Dictionary<long, long>(64);

        private static readonly object LastMarksLock = new object();
        private static readonly Dictionary<int, UiMark> LastMarksById = new Dictionary<int, UiMark>(64);

        // Isolated nested holders prevent CLR from loading System.Drawing / UIAutomationClient
        // when only fast Win32 methods run.
        private static class JpegCodecHolder
        {
            public static readonly ImageCodecInfo Codec = FindJpegCodec();
        }

        private static class ManagedUiaHolder
        {
            public static readonly Condition BulkInteractiveCondition = CreateBulkInteractiveCondition();
            public static readonly Condition TaskbarButtonCondition = new PropertyCondition(
                AutomationElement.ControlTypeProperty,
                ControlType.Button);
            public static readonly Condition EditControlCondition = new PropertyCondition(
                AutomationElement.ControlTypeProperty,
                ControlType.Edit);
        }

        // =====================================================================
        // Native UIA3 COM Definitions (Verified against Windows 11 UIAutomationCore.dll)
        // =====================================================================
        private const int UIA_TreeScope_Element = 1;
        private const int UIA_TreeScope_Descendants = 4;
        private const int UIA_AutomationElementMode_None = 0;
        private const int UIA_AutomationElementMode_Full = 1;

        private const int UIA_BoundingRectanglePropertyId = 30001;
        private const int UIA_ControlTypePropertyId = 30003;
        private const int UIA_NamePropertyId = 30005;
        private const int UIA_IsKeyboardFocusablePropertyId = 30009;
        private const int UIA_IsEnabledPropertyId = 30010;
        private const int UIA_AutomationIdPropertyId = 30011;
        private const int UIA_ClassNamePropertyId = 30012;
        private const int UIA_IsPasswordPropertyId = 30019;
        private const int UIA_IsOffscreenPropertyId = 30022;
        private const int UIA_ValueValuePropertyId = 30045;
        private const int UIA_ToggleToggleStatePropertyId = 30086;

        private const int UIA_ButtonControlTypeId = 50000;
        private const int UIA_CheckBoxControlTypeId = 50002;
        private const int UIA_ComboBoxControlTypeId = 50003;
        private const int UIA_EditControlTypeId = 50004;
        private const int UIA_HyperlinkControlTypeId = 50005;
        private const int UIA_ListItemControlTypeId = 50007;
        private const int UIA_MenuItemControlTypeId = 50011;
        private const int UIA_RadioButtonControlTypeId = 50013;
        private const int UIA_SliderControlTypeId = 50015;
        private const int UIA_TabItemControlTypeId = 50019;
        private const int UIA_TextControlTypeId = 50020;
        private const int UIA_TreeItemControlTypeId = 50024;
        private const int UIA_CustomControlTypeId = 50025;
        private const int UIA_DataItemControlTypeId = 50029;
        private const int UIA_DocumentControlTypeId = 50030;
        private const int UIA_SplitButtonControlTypeId = 50031;

        [StructLayout(LayoutKind.Sequential)]
        private struct UiaTagRect
        {
            public int left;
            public int top;
            public int right;
            public int bottom;
        }

        [ComImport, Guid("e22ad333-b25f-460c-83d0-0581107395c9")]
        private class NativeCUIAutomation8
        {
        }

        [ComImport, Guid("ff48dba4-60ef-4201-aa87-54103eef594e")]
        private class NativeCUIAutomation
        {
        }

        [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface INativeUIAutomationCondition
        {
        }

        [ComImport, Guid("b32a92b5-bc25-4078-9c08-d7ee95c48e03"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface INativeUIAutomationCacheRequest
        {
            [PreserveSig] int AddProperty(int propertyId);
            void AddPattern();
            void Clone();
            void get_TreeScope();
            [PreserveSig] int put_TreeScope(int scope);
            void get_TreeFilter();
            void put_TreeFilter();
            void get_AutomationElementMode();
            [PreserveSig] int put_AutomationElementMode(int mode);
        }

        [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface INativeUIAutomationElementArray
        {
            [PreserveSig] int get_Length(out int length);
            [PreserveSig] int GetElement(int index, out INativeUIAutomationElement element);
        }

        [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface INativeUIAutomationElement
        {
            void SetFocus();
            void GetRuntimeId();
            void FindFirst();
            void FindAll();
            void FindFirstBuildCache();
            [PreserveSig] int FindAllBuildCache(int scope, INativeUIAutomationCondition condition, INativeUIAutomationCacheRequest cacheRequest, out INativeUIAutomationElementArray found);
            void BuildUpdatedCache();
            void GetCurrentPropertyValue();
            void GetCurrentPropertyValueEx();
            [PreserveSig] int GetCachedPropertyValue(int propertyId, [MarshalAs(UnmanagedType.Struct)] out object retVal);
            void GetCachedPropertyValueEx();
            void GetCurrentPatternAs();
            void GetCachedPatternAs();
            void GetCurrentPattern();
            void GetCachedPattern();
            void GetCachedParent();
            void GetCachedChildren();
            void get_CurrentProcessId();
            void get_CurrentControlType();
            void get_CurrentLocalizedControlType();
            void get_CurrentName();
            void get_CurrentAcceleratorKey();
            void get_CurrentAccessKey();
            void get_CurrentHasKeyboardFocus();
            void get_CurrentIsKeyboardFocusable();
            void get_CurrentIsEnabled();
            void get_CurrentAutomationId();
            void get_CurrentClassName();
            void get_CurrentHelpText();
            void get_CurrentCulture();
            void get_CurrentIsControlElement();
            void get_CurrentIsContentElement();
            void get_CurrentIsPassword();
            void get_CurrentNativeWindowHandle();
            void get_CurrentItemType();
            void get_CurrentIsOffscreen();
            void get_CurrentOrientation();
            void get_CurrentFrameworkId();
            void get_CurrentIsRequiredForForm();
            void get_CurrentItemStatus();
            void get_CurrentBoundingRectangle();
            void get_CurrentLabeledBy();
            void get_CurrentAriaRole();
            void get_CurrentAriaProperties();
            void get_CurrentIsDataValidForForm();
            void get_CurrentControllerFor();
            void get_CurrentDescribedBy();
            void get_CurrentFlowsTo();
            void get_CurrentProviderDescription();
            void get_CachedProcessId();
            [PreserveSig] int get_CachedControlType(out int retVal);
            void get_CachedLocalizedControlType();
            [PreserveSig] int get_CachedName([MarshalAs(UnmanagedType.BStr)] out string retVal);
            void get_CachedAcceleratorKey();
            void get_CachedAccessKey();
            void get_CachedHasKeyboardFocus();
            [PreserveSig] int get_CachedIsKeyboardFocusable(out int retVal);
            [PreserveSig] int get_CachedIsEnabled(out int retVal);
            [PreserveSig] int get_CachedAutomationId([MarshalAs(UnmanagedType.BStr)] out string retVal);
            [PreserveSig] int get_CachedClassName([MarshalAs(UnmanagedType.BStr)] out string retVal);
            void get_CachedHelpText();
            void get_CachedCulture();
            void get_CachedIsControlElement();
            void get_CachedIsContentElement();
            [PreserveSig] int get_CachedIsPassword(out int retVal);
            void get_CachedNativeWindowHandle();
            void get_CachedItemType();
            [PreserveSig] int get_CachedIsOffscreen(out int retVal);
            void get_CachedOrientation();
            void get_CachedFrameworkId();
            void get_CachedIsRequiredForForm();
            void get_CachedItemStatus();
            [PreserveSig] int get_CachedBoundingRectangle(out UiaTagRect retVal);
        }

        [ComImport, Guid("4042c624-389c-4afc-a630-9df854a541fc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface INativeUIAutomationTreeWalker
        {
            void GetParentElement();
            [PreserveSig] int GetFirstChildElement(INativeUIAutomationElement element, out INativeUIAutomationElement first);
            void GetLastChildElement();
            [PreserveSig] int GetNextSiblingElement(INativeUIAutomationElement element, out INativeUIAutomationElement next);
            void GetPreviousSiblingElement();
            void NormalizeElement();
            void GetParentElementBuildCache();
            [PreserveSig] int GetFirstChildElementBuildCache(INativeUIAutomationElement element, INativeUIAutomationCacheRequest cacheRequest, out INativeUIAutomationElement first);
            void GetLastChildElementBuildCache();
            [PreserveSig] int GetNextSiblingElementBuildCache(INativeUIAutomationElement element, INativeUIAutomationCacheRequest cacheRequest, out INativeUIAutomationElement next);
        }

        [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface INativeUIAutomation
        {
            void CompareElements();
            void CompareRuntimeIds();
            void GetRootElement();
            [PreserveSig] int ElementFromHandle(IntPtr hwnd, out INativeUIAutomationElement element);
            void ElementFromPoint();
            void GetFocusedElement();
            void GetRootElementBuildCache();
            [PreserveSig] int ElementFromHandleBuildCache(IntPtr hwnd, INativeUIAutomationCacheRequest cacheRequest, out INativeUIAutomationElement element);
            void ElementFromPointBuildCache();
            void GetFocusedElementBuildCache();
            void CreateTreeWalker();
            [PreserveSig] int get_ControlViewWalker(out INativeUIAutomationTreeWalker walker);
            void get_ContentViewWalker();
            void get_RawViewWalker();
            void get_RawViewCondition();
            void get_ControlViewCondition();
            void get_ContentViewCondition();
            [PreserveSig] int CreateCacheRequest(out INativeUIAutomationCacheRequest cacheRequest);
            void CreateTrueCondition();
            void CreateFalseCondition();
            [PreserveSig] int CreatePropertyCondition(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value, out INativeUIAutomationCondition newCondition);
            void CreatePropertyConditionEx();
            [PreserveSig] int CreateAndCondition(INativeUIAutomationCondition condition1, INativeUIAutomationCondition condition2, out INativeUIAutomationCondition newCondition);
            void CreateAndConditionFromArray();
            void CreateAndConditionFromNativeArray();
            [PreserveSig] int CreateOrCondition(INativeUIAutomationCondition condition1, INativeUIAutomationCondition condition2, out INativeUIAutomationCondition newCondition);
            void CreateOrConditionFromArray();
            [PreserveSig] int CreateOrConditionFromNativeArray(
                [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.Interface, SizeParamIndex = 1)] INativeUIAutomationCondition[] conditions,
                int conditionCount,
                out INativeUIAutomationCondition newCondition);
        }

        [ComImport, Guid("34723aff-0c9d-49d0-9896-7ab52df8cd8a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface INativeUIAutomation2
        {
            void _Slot3(); void _Slot4(); void _Slot5(); void _Slot6(); void _Slot7(); void _Slot8(); void _Slot9(); void _Slot10();
            void _Slot11(); void _Slot12(); void _Slot13(); void _Slot14(); void _Slot15(); void _Slot16(); void _Slot17(); void _Slot18();
            void _Slot19(); void _Slot20(); void _Slot21(); void _Slot22(); void _Slot23(); void _Slot24(); void _Slot25(); void _Slot26();
            void _Slot27(); void _Slot28(); void _Slot29(); void _Slot30(); void _Slot31(); void _Slot32(); void _Slot33(); void _Slot34();
            void _Slot35(); void _Slot36(); void _Slot37(); void _Slot38(); void _Slot39(); void _Slot40(); void _Slot41(); void _Slot42();
            void _Slot43(); void _Slot44(); void _Slot45(); void _Slot46(); void _Slot47(); void _Slot48(); void _Slot49(); void _Slot50();
            void _Slot51(); void _Slot52(); void _Slot53(); void _Slot54(); void _Slot55(); void _Slot56(); void _Slot57();
            [PreserveSig] int get_AutoSetFocus(out int autoSetFocus);
            [PreserveSig] int put_AutoSetFocus(int autoSetFocus);
            [PreserveSig] int get_ConnectionTimeout(out uint timeout);
            [PreserveSig] int put_ConnectionTimeout(uint timeout);
            [PreserveSig] int get_TransactionTimeout(out uint timeout);
            [PreserveSig] int put_TransactionTimeout(uint timeout);
        }

        // =====================================================================
        // Dual Independent MTA UIA3 Workers (SkydiveFgUiaWorker & SkydiveTaskbarUiaWorker)
        // =====================================================================
        private sealed class UiaWorkerJob
        {
            public readonly Action<UiaWorkerContext> Work;
            public readonly ManualResetEventSlim DoneEvent = new ManualResetEventSlim(false);
            public volatile bool Cancelled;
            public int DisposeGate;

            public UiaWorkerJob(Action<UiaWorkerContext> work)
            {
                Work = work;
            }

            public void SignalComplete()
            {
                try { DoneEvent.Set(); } catch { }
                if (Interlocked.Increment(ref DisposeGate) == 2)
                {
                    try { DoneEvent.Dispose(); } catch { }
                }
            }

            public bool WaitAndRelease(int waitMs, CancellationToken cancel)
            {
                bool completed = false;
                try
                {
                    if (!cancel.IsCancellationRequested)
                    {
                        completed = DoneEvent.Wait(waitMs > 0 ? waitMs : 1, cancel);
                    }
                }
                catch (OperationCanceledException)
                {
                    completed = false;
                }
                catch
                {
                    completed = false;
                }
                if (!completed)
                {
                    Cancelled = true;
                }
                if (Interlocked.Increment(ref DisposeGate) == 2)
                {
                    try { DoneEvent.Dispose(); } catch { }
                }
                return completed;
            }
        }

        private sealed class UiaWorkerContext
        {
            public INativeUIAutomation Uia;
            public INativeUIAutomationTreeWalker ControlWalker;
            public INativeUIAutomationCondition TaskbarBtnCond;
            public INativeUIAutomationCacheRequest TaskbarCacheReq;
            public INativeUIAutomationCondition FgInteractiveCond;
            public INativeUIAutomationCacheRequest FgFastCacheReq;
            public INativeUIAutomationCacheRequest FgBfsCacheReq;
            public INativeUIAutomationCondition AddrEditCond;
            public INativeUIAutomationCacheRequest AddrCacheReq;
            public bool InitAttempted;
            public bool NativeReady;

            public void EnsureInitialized()
            {
                if (InitAttempted) return;
                InitAttempted = true;

                object raw = null;
                INativeUIAutomation uia = null;
                INativeUIAutomationTreeWalker walker = null;
                INativeUIAutomationCondition tbCond = null;
                INativeUIAutomationCacheRequest tbCr = null;
                INativeUIAutomationCondition fgCond = null;
                INativeUIAutomationCacheRequest fgFastCr = null;
                INativeUIAutomationCacheRequest fgBfsCr = null;
                INativeUIAutomationCondition addrCond = null;
                INativeUIAutomationCacheRequest addrCr = null;

                try
                {
                    try
                    {
                        raw = new NativeCUIAutomation8();
                    }
                    catch
                    {
                        raw = new NativeCUIAutomation();
                    }

                    uia = raw as INativeUIAutomation;
                    if (uia == null)
                    {
                        ReleaseComSafe(raw);
                        return;
                    }

                    INativeUIAutomation2 uia2 = raw as INativeUIAutomation2;
                    if (uia2 != null)
                    {
                        try { uia2.put_ConnectionTimeout(150u); } catch { }
                        try { uia2.put_TransactionTimeout(250u); } catch { }
                    }

                    try { uia.get_ControlViewWalker(out walker); } catch { walker = null; }

                    // Taskbar condition & cache request
                    uia.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_ButtonControlTypeId, out tbCond);
                    if (uia.CreateCacheRequest(out tbCr) == 0 && tbCr != null)
                    {
                        tbCr.AddProperty(UIA_NamePropertyId);
                        tbCr.AddProperty(UIA_AutomationIdPropertyId);
                        tbCr.AddProperty(UIA_ClassNamePropertyId);
                        tbCr.AddProperty(UIA_BoundingRectanglePropertyId);
                        tbCr.AddProperty(UIA_IsOffscreenPropertyId);
                        tbCr.put_TreeScope(UIA_TreeScope_Element);
                        tbCr.put_AutomationElementMode(UIA_AutomationElementMode_None);
                    }

                    // Foreground interactive condition via flat CreateOrConditionFromNativeArray
                    fgCond = BuildNativeInteractiveCondition(uia);

                    // Foreground fast FindAllBuildCache request (AutomationElementMode_None)
                    fgFastCr = CreateForegroundCacheRequest(uia, UIA_AutomationElementMode_None);

                    // Foreground BFS fallback request (AutomationElementMode_Full for tree walker navigation)
                    fgBfsCr = CreateForegroundCacheRequest(uia, UIA_AutomationElementMode_Full);

                    // Browser address bar Edit condition & cache request
                    uia.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_EditControlTypeId, out addrCond);
                    if (uia.CreateCacheRequest(out addrCr) == 0 && addrCr != null)
                    {
                        addrCr.AddProperty(UIA_NamePropertyId);
                        addrCr.AddProperty(UIA_AutomationIdPropertyId);
                        addrCr.AddProperty(UIA_BoundingRectanglePropertyId);
                        addrCr.AddProperty(UIA_IsOffscreenPropertyId);
                        addrCr.AddProperty(UIA_IsPasswordPropertyId);
                        addrCr.AddProperty(UIA_ValueValuePropertyId);
                        addrCr.put_TreeScope(UIA_TreeScope_Element);
                        addrCr.put_AutomationElementMode(UIA_AutomationElementMode_None);
                    }

                    bool ready = (uia != null && tbCond != null && tbCr != null && fgCond != null && fgFastCr != null);
                    if (!ready)
                    {
                        ReleaseComSafe(addrCr);
                        ReleaseComSafe(addrCond);
                        ReleaseComSafe(fgBfsCr);
                        ReleaseComSafe(fgFastCr);
                        ReleaseComSafe(fgCond);
                        ReleaseComSafe(tbCr);
                        ReleaseComSafe(tbCond);
                        ReleaseComSafe(walker);
                        ReleaseComSafe(uia);
                        NativeReady = false;
                        return;
                    }

                    Uia = uia;
                    ControlWalker = walker;
                    TaskbarBtnCond = tbCond;
                    TaskbarCacheReq = tbCr;
                    FgInteractiveCond = fgCond;
                    FgFastCacheReq = fgFastCr;
                    FgBfsCacheReq = fgBfsCr;
                    AddrEditCond = addrCond;
                    AddrCacheReq = addrCr;
                    NativeReady = true;
                }
                catch (Exception ex)
                {
                    NativeReady = false;
                    ReleaseComSafe(addrCr);
                    ReleaseComSafe(addrCond);
                    ReleaseComSafe(fgBfsCr);
                    ReleaseComSafe(fgFastCr);
                    ReleaseComSafe(fgCond);
                    ReleaseComSafe(tbCr);
                    ReleaseComSafe(tbCond);
                    ReleaseComSafe(walker);
                    if (uia != null) ReleaseComSafe(uia);
                    else ReleaseComSafe(raw);
                    TrayLogger.Log("UIA3_INIT_ERR: " + ex.Message);
                }
            }

            public void Dispose()
            {
                NativeReady = false;
                ReleaseComSafe(AddrCacheReq); AddrCacheReq = null;
                ReleaseComSafe(AddrEditCond); AddrEditCond = null;
                ReleaseComSafe(FgBfsCacheReq); FgBfsCacheReq = null;
                ReleaseComSafe(FgFastCacheReq); FgFastCacheReq = null;
                ReleaseComSafe(FgInteractiveCond); FgInteractiveCond = null;
                ReleaseComSafe(TaskbarCacheReq); TaskbarCacheReq = null;
                ReleaseComSafe(TaskbarBtnCond); TaskbarBtnCond = null;
                ReleaseComSafe(ControlWalker); ControlWalker = null;
                ReleaseComSafe(Uia); Uia = null;
            }

            private static INativeUIAutomationCacheRequest CreateForegroundCacheRequest(INativeUIAutomation uia, int elementMode)
            {
                INativeUIAutomationCacheRequest cr = null;
                if (uia.CreateCacheRequest(out cr) != 0 || cr == null) return null;

                try
                {
                    cr.AddProperty(UIA_ControlTypePropertyId);
                    cr.AddProperty(UIA_NamePropertyId);
                    cr.AddProperty(UIA_AutomationIdPropertyId);
                    cr.AddProperty(UIA_BoundingRectanglePropertyId);
                    cr.AddProperty(UIA_IsOffscreenPropertyId);
                    cr.AddProperty(UIA_IsEnabledPropertyId);
                    cr.AddProperty(UIA_IsKeyboardFocusablePropertyId);
                    cr.AddProperty(UIA_IsPasswordPropertyId);
                    cr.AddProperty(UIA_ValueValuePropertyId);
                    cr.AddProperty(UIA_ToggleToggleStatePropertyId);
                    cr.put_TreeScope(UIA_TreeScope_Element);
                    cr.put_AutomationElementMode(elementMode);
                    return cr;
                }
                catch
                {
                    ReleaseComSafe(cr);
                    return null;
                }
            }

            private static INativeUIAutomationCondition BuildNativeInteractiveCondition(INativeUIAutomation uia)
            {
                int[] ctrlTypes = new int[]
                {
                    UIA_ButtonControlTypeId,
                    UIA_EditControlTypeId,
                    UIA_DocumentControlTypeId,
                    UIA_MenuItemControlTypeId,
                    UIA_TabItemControlTypeId,
                    UIA_ListItemControlTypeId,
                    UIA_HyperlinkControlTypeId,
                    UIA_ComboBoxControlTypeId,
                    UIA_CheckBoxControlTypeId,
                    UIA_RadioButtonControlTypeId,
                    UIA_SliderControlTypeId,
                    UIA_SplitButtonControlTypeId,
                    UIA_TreeItemControlTypeId,
                    UIA_DataItemControlTypeId
                };

                string[] priorityAutoIds = new string[]
                {
                    "CalculatorResults",
                    "CalculatorExpression",
                    "NormalOutput",
                    "Header"
                };

                List<INativeUIAutomationCondition> conds = new List<INativeUIAutomationCondition>(ctrlTypes.Length + priorityAutoIds.Length + 2);
                INativeUIAutomationCondition customTypeCond = null;
                INativeUIAutomationCondition focusableCond = null;
                INativeUIAutomationCondition result = null;

                try
                {
                    for (int i = 0; i < ctrlTypes.Length; i++)
                    {
                        INativeUIAutomationCondition propCond;
                        if (uia.CreatePropertyCondition(UIA_ControlTypePropertyId, ctrlTypes[i], out propCond) == 0 && propCond != null)
                        {
                            conds.Add(propCond);
                        }
                    }

                    // Include keyboard-focusable Custom controls (non-empty Name checked during scan)
                    if (uia.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_CustomControlTypeId, out customTypeCond) == 0 &&
                        customTypeCond != null &&
                        uia.CreatePropertyCondition(UIA_IsKeyboardFocusablePropertyId, true, out focusableCond) == 0 &&
                        focusableCond != null)
                    {
                        INativeUIAutomationCondition focusableCustom;
                        if (uia.CreateAndCondition(customTypeCond, focusableCond, out focusableCustom) == 0 && focusableCustom != null)
                        {
                            conds.Add(focusableCustom);
                        }
                    }

                    for (int i = 0; i < priorityAutoIds.Length; i++)
                    {
                        INativeUIAutomationCondition propCond;
                        if (uia.CreatePropertyCondition(UIA_AutomationIdPropertyId, priorityAutoIds[i], out propCond) == 0 && propCond != null)
                        {
                            conds.Add(propCond);
                        }
                    }

                    if (conds.Count == 0) return null;
                    if (conds.Count == 1)
                    {
                        result = conds[0];
                        conds.Clear();
                        return result;
                    }

                    INativeUIAutomationCondition[] nativeArr = conds.ToArray();
                    int hr = uia.CreateOrConditionFromNativeArray(nativeArr, nativeArr.Length, out result);
                    if (hr == 0 && result != null)
                    {
                        return result;
                    }

                    // Fallback to pairwise OR only if CreateOrConditionFromNativeArray returned non-zero HR
                    INativeUIAutomationCondition acc = conds[0];
                    conds[0] = null;
                    for (int i = 1; i < conds.Count; i++)
                    {
                        INativeUIAutomationCondition next = conds[i];
                        conds[i] = null;
                        INativeUIAutomationCondition combined;
                        if (uia.CreateOrCondition(acc, next, out combined) == 0 && combined != null)
                        {
                            ReleaseComSafe(acc);
                            ReleaseComSafe(next);
                            acc = combined;
                        }
                        else
                        {
                            ReleaseComSafe(next);
                        }
                    }
                    result = acc;
                    return result;
                }
                finally
                {
                    ReleaseComSafe(focusableCond);
                    ReleaseComSafe(customTypeCond);
                    for (int i = 0; i < conds.Count; i++)
                    {
                        ReleaseComSafe(conds[i]);
                    }
                }
            }
        }

        private sealed class UiaWorkerLane
        {
            private readonly string _threadName;
            private readonly long _hangThresholdMs;
            private readonly object _lock = new object();
            private readonly Queue<UiaWorkerJob> _queue = new Queue<UiaWorkerJob>(8);
            private Thread _thread;
            private int _generation;
            private long _activeJobStartMs;
            private int _retiredHungCount;

            public UiaWorkerLane(string threadName, long hangThresholdMs)
            {
                _threadName = threadName;
                _hangThresholdMs = hangThresholdMs;
            }

            public UiaWorkerJob Enqueue(Action<UiaWorkerContext> work)
            {
                UiaWorkerJob job = new UiaWorkerJob(work);
                lock (_lock)
                {
                    long nowMs = UptimeClock.ElapsedMilliseconds;
                    bool dead = (_thread == null || !_thread.IsAlive);
                    bool hung = (!dead && _activeJobStartMs > 0L && (nowMs - _activeJobStartMs) > _hangThresholdMs);

                    if (hung && _retiredHungCount < 3)
                    {
                        long stuckMs = nowMs - _activeJobStartMs;
                        _retiredHungCount++;
                        _generation++;
                        _activeJobStartMs = 0L;

                        // Drain stalled queued jobs so fresh generation starts clean
                        while (_queue.Count > 0)
                        {
                            UiaWorkerJob stale = _queue.Dequeue();
                            stale.Cancelled = true;
                            stale.SignalComplete();
                        }

                        SpawnWorkerLocked(_generation);
                        TrayLogger.Log(string.Format(
                            CultureInfo.InvariantCulture,
                            "UIA3_WATCHDOG_RESPAWN lane={0} stuck_ms={1} retired={2}",
                            _threadName,
                            stuckMs,
                            _retiredHungCount));
                    }
                    else if (dead)
                    {
                        _generation++;
                        _activeJobStartMs = 0L;
                        SpawnWorkerLocked(_generation);
                    }

                    while (_queue.Count >= 6)
                    {
                        UiaWorkerJob stale = _queue.Dequeue();
                        stale.Cancelled = true;
                        stale.SignalComplete();
                    }

                    _queue.Enqueue(job);
                    Monitor.PulseAll(_lock);
                }
                return job;
            }

            private void SpawnWorkerLocked(int gen)
            {
                Thread t = new Thread(delegate() { WorkerLoop(gen); });
                t.IsBackground = true;
                t.Name = _threadName;
                try { t.SetApartmentState(ApartmentState.MTA); } catch { }
                _thread = t;
                t.Start();
            }

            private void WorkerLoop(int myGen)
            {
                UiaWorkerContext ctx = new UiaWorkerContext();
                try
                {
                    while (true)
                    {
                        UiaWorkerJob job = null;
                        lock (_lock)
                        {
                            while (_queue.Count == 0 && myGen == _generation)
                            {
                                Monitor.Wait(_lock);
                            }
                            if (myGen != _generation)
                            {
                                return;
                            }
                            job = _queue.Dequeue();
                            _activeJobStartMs = UptimeClock.ElapsedMilliseconds;
                        }

                        if (job == null)
                        {
                            lock (_lock)
                            {
                                if (myGen == _generation) _activeJobStartMs = 0L;
                            }
                            continue;
                        }

                        bool retired = false;
                        try
                        {
                            if (!job.Cancelled)
                            {
                                ctx.EnsureInitialized();
                                job.Work(ctx);
                            }
                        }
                        catch
                        {
                        }
                        finally
                        {
                            job.SignalComplete();
                            lock (_lock)
                            {
                                if (myGen == _generation)
                                {
                                    _activeJobStartMs = 0L;
                                }
                                else
                                {
                                    retired = true;
                                    if (_retiredHungCount > 0) _retiredHungCount--;
                                }
                            }
                        }

                        if (retired)
                        {
                            return;
                        }
                    }
                }
                finally
                {
                    ctx.Dispose();
                }
            }
        }

        private static readonly UiaWorkerLane FgUiaLane = new UiaWorkerLane("SkydiveFgUiaWorker", FgWatchdogHangMs);
        private static readonly UiaWorkerLane TaskbarUiaLane = new UiaWorkerLane("SkydiveTaskbarUiaWorker", TaskbarWatchdogHangMs);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Condition GetBulkInteractiveCondition()
        {
            return ManagedUiaHolder.BulkInteractiveCondition;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Condition GetTaskbarButtonCondition()
        {
            return ManagedUiaHolder.TaskbarButtonCondition;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Condition GetEditControlCondition()
        {
            return ManagedUiaHolder.EditControlCondition;
        }

        // =====================================================================
        // Multi-Monitor CaptureViewport, Cache Invalidation & OCR Lifecycle
        // =====================================================================
        public static CaptureViewport GetLastCaptureViewport()
        {
            lock (ViewportLock)
            {
                if (_hasLastCaptureViewport && _lastCaptureViewport.Width > 0 && _lastCaptureViewport.Height > 0)
                {
                    return _lastCaptureViewport;
                }
            }

            int physW, physH;
            GetPrimaryScreenMetrics(out physW, out physH);
            CaptureViewport primary;
            primary.Left = 0;
            primary.Top = 0;
            primary.Width = physW;
            primary.Height = physH;
            return primary;
        }

        private static void SetLastCaptureViewport(CaptureViewport vp)
        {
            if (vp.Width <= 0 || vp.Height <= 0) return;
            lock (ViewportLock)
            {
                _lastCaptureViewport = vp;
                _hasLastCaptureViewport = true;
            }
        }

        private static CaptureViewport ResolveCaptureViewportForWindow(IntPtr hwnd)
        {
            if (hwnd != IntPtr.Zero)
            {
                try
                {
                    NativeMethods.RECT workArea;
                    NativeMethods.RECT monBounds;
                    if (NativeMethods.TryGetMonitorBoundsForWindow(hwnd, out workArea, out monBounds))
                    {
                        int mw = monBounds.Right - monBounds.Left;
                        int mh = monBounds.Bottom - monBounds.Top;
                        if (mw > 0 && mh > 0)
                        {
                            CaptureViewport vp;
                            vp.Left = monBounds.Left;
                            vp.Top = monBounds.Top;
                            vp.Width = mw;
                            vp.Height = mh;
                            return vp;
                        }
                    }
                }
                catch
                {
                }
            }

            int physW, physH;
            GetPrimaryScreenMetrics(out physW, out physH);
            CaptureViewport fallback;
            fallback.Left = 0;
            fallback.Top = 0;
            fallback.Width = physW;
            fallback.Height = physH;
            return fallback;
        }

        private static bool ViewportsEqual(CaptureViewport a, CaptureViewport b)
        {
            return a.Left == b.Left && a.Top == b.Top && a.Width == b.Width && a.Height == b.Height;
        }

        internal static void InvalidateWindowListCache()
        {
            lock (WindowListCacheLock)
            {
                _windowListCacheGen++;
                _windowListCacheValue = null;
                _windowListCacheTimeMs = -60000L;
                _windowListCacheFgHwnd = IntPtr.Zero;
            }
            lock (TaskbarCacheLock)
            {
                _taskbarCacheGen++;
                _taskbarCacheValue = null;
                _taskbarCacheTimeMs = -60000L;
                _taskbarCacheFgHwnd = IntPtr.Zero;
            }
        }

        public static void InvalidateCaches()
        {
            InvalidateWindowListCache();
            lock (SlowOrBlindCacheLock)
            {
                SlowOrBlindUiaCache.Clear();
                // Intentionally keep SlowOrBlindProcessUiaCache (bounded, 10m TTL) across hwnd switches
                // so known 0-item UIA-blind processes never repeat wasted UIA BFS stalls.
            }
            lock (ProcCacheLock)
            {
                ProcNameCache.Clear();
            }
            lock (ChromiumWakeLock)
            {
                WokenChromiumHwnds.Clear();
            }
        }

        public static void WarmUpOcrAsync()
        {
            try
            {
                WinRtOcrHelper.WarmUpAsync();
            }
            catch
            {
            }
        }

        public static void TrimIdleOcrEngines()
        {
            try
            {
                WinRtOcrHelper.TrimIdleEngines();
            }
            catch
            {
            }
        }

        // =====================================================================
        // Foreground Tracking & Process Helpers
        // =====================================================================
        public static IntPtr LastExternalHwnd
        {
            get
            {
                long nowMs = UptimeClock.ElapsedMilliseconds;
                lock (HwndLock)
                {
                    if (nowMs < _desktopActiveUntilMs)
                    {
                        return IntPtr.Zero;
                    }
                    return _lastExternalHwnd;
                }
            }
        }

        public static void MarkDesktopActive()
        {
            long untilMs = UptimeClock.ElapsedMilliseconds + DesktopActiveGuardMs;
            lock (HwndLock)
            {
                _lastExternalHwnd = IntPtr.Zero;
                _desktopActiveUntilMs = untilMs;
            }
            InvalidateWindowListCache();
            TrayLogger.Log("DESKTOP_ACTIVE_MARKED guard_ms=" + DesktopActiveGuardMs);
        }

        public static bool IsOwnProcessForeground()
        {
            try
            {
                IntPtr fg = NativeMethods.GetForegroundWindow();
                return IsOwnProcessWindow(fg);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsDesktopShellWindow(IntPtr hwnd, string title, string proc)
        {
            if (!string.IsNullOrEmpty(title) &&
                string.Equals(title, "Program Manager", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (hwnd != IntPtr.Zero &&
                !string.IsNullOrEmpty(proc) &&
                string.Equals(proc, "explorer", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    StringBuilder cls = new StringBuilder(64);
                    int len = GetClassNameW(hwnd, cls, cls.Capacity);
                    if (len > 0)
                    {
                        string clsName = cls.ToString();
                        if (string.Equals(clsName, "Progman", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(clsName, "WorkerW", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
                catch
                {
                }
            }

            return false;
        }

        public static void RememberExternalForeground(IntPtr excludeHwnd)
        {
            try
            {
                long nowMs = UptimeClock.ElapsedMilliseconds;
                lock (HwndLock)
                {
                    if (nowMs < _desktopActiveUntilMs)
                    {
                        _lastExternalHwnd = IntPtr.Zero;
                        return;
                    }
                }

                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero) return;
                if (excludeHwnd != IntPtr.Zero && fg == excludeHwnd) return;
                if (!NativeMethods.IsWindowVisible(fg)) return;

                uint pid;
                NativeMethods.GetWindowThreadProcessId(fg, out pid);
                if ((int)pid == CurrentProcessId) return;

                string title = GetWindowTitleSafe(fg);
                string proc = GetProcessNameByPidSafe(pid);

                if (IsDesktopShellWindow(fg, title, proc))
                {
                    lock (HwndLock)
                    {
                        _lastExternalHwnd = IntPtr.Zero;
                    }
                    return;
                }

                if (title.Length == 0 || IsIgnoredWindowTitle(title)) return;
                if (IsIgnoredProcess(proc)) return;

                try
                {
                    if (NativeMethods.IsIconic(fg)) return;
                }
                catch
                {
                }

                lock (HwndLock)
                {
                    _lastExternalHwnd = fg;
                }
            }
            catch
            {
            }
        }

        public static string GetForegroundProcessAndTitle()
        {
            try
            {
                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero) return "(none) | ";

                uint pid;
                NativeMethods.GetWindowThreadProcessId(fg, out pid);
                string proc = GetProcessNameByPidSafe(pid);
                if (string.IsNullOrEmpty(proc)) proc = "unknown";
                string title = GetWindowTitleSafe(fg);
                return SanitizeInline(proc, 48) + " | " + SanitizeInline(title, 90);
            }
            catch
            {
                return "(error) | ";
            }
        }

        // =====================================================================
        // Screen Capture, Coordinate Grid, Set-of-Marks & Thumbnail MAD
        // =====================================================================
        public static byte[] CaptureFastGrayThumb64x48Only()
        {
            try
            {
                IntPtr fg = ResolveTargetForegroundHwnd();
                CaptureViewport vp = ResolveCaptureViewportForWindow(fg);
                if (vp.Width <= 0 || vp.Height <= 0)
                {
                    return null;
                }

                // Bare-metal Win32 CreateCompatibleDC + top-down 64x48 32bpp CreateDIBSection
                // with COLORONCOLOR (3) — zero HALFTONE filter cost, zero GDI+ Bitmap/Graphics/LockBits,
                // zero JPEG encoding, zero Base64 allocation, and guaranteed 0 leaked GDI handles.
                IntPtr hdcScreen = IntPtr.Zero;
                IntPtr hdcMem = IntPtr.Zero;
                IntPtr hDib = IntPtr.Zero;
                IntPtr oldObj = IntPtr.Zero;
                try
                {
                    hdcScreen = GetDC(IntPtr.Zero);
                    if (hdcScreen != IntPtr.Zero)
                    {
                        hdcMem = CreateCompatibleDC(hdcScreen);
                        if (hdcMem != IntPtr.Zero)
                        {
                            BITMAPINFO_32 bmi = new BITMAPINFO_32();
                            bmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER));
                            bmi.bmiHeader.biWidth = ThumbW;
                            bmi.bmiHeader.biHeight = -ThumbH; // top-down DIB
                            bmi.bmiHeader.biPlanes = 1;
                            bmi.bmiHeader.biBitCount = 32;
                            bmi.bmiHeader.biCompression = BI_RGB;
                            bmi.bmiHeader.biSizeImage = (uint)(ThumbW * ThumbH * 4);
                            bmi.bmiHeader.biXPelsPerMeter = 0;
                            bmi.bmiHeader.biYPelsPerMeter = 0;
                            bmi.bmiHeader.biClrUsed = 0u;
                            bmi.bmiHeader.biClrImportant = 0u;
                            bmi.bmiColors0 = 0u;

                            IntPtr pBits = IntPtr.Zero;
                            hDib = CreateDIBSection(hdcMem, ref bmi, DIB_RGB_COLORS, out pBits, IntPtr.Zero, 0u);
                            if (hDib != IntPtr.Zero && pBits != IntPtr.Zero)
                            {
                                oldObj = SelectObject(hdcMem, hDib);
                                SetStretchBltMode(hdcMem, COLORONCOLOR);
                                bool bltOk = StretchBlt(
                                    hdcMem, 0, 0, ThumbW, ThumbH,
                                    hdcScreen, vp.Left, vp.Top, vp.Width, vp.Height,
                                    SRCCOPY);
                                if (bltOk)
                                {
                                    int byteCount = ThumbW * ThumbH * 4;
                                    byte[] pxBuf = new byte[byteCount];
                                    Marshal.Copy(pBits, pxBuf, 0, byteCount);

                                    byte[] thumb = new byte[ThumbW * ThumbH];
                                    for (int i = 0, p = 0; i < thumb.Length; i++, p += 4)
                                    {
                                        thumb[i] = (byte)((77 * pxBuf[p + 2] + 150 * pxBuf[p + 1] + 29 * pxBuf[p]) >> 8);
                                    }
                                    return thumb;
                                }
                            }
                        }
                    }
                }
                finally
                {
                    if (oldObj != IntPtr.Zero && hdcMem != IntPtr.Zero)
                    {
                        try { SelectObject(hdcMem, oldObj); } catch { }
                    }
                    if (hDib != IntPtr.Zero)
                    {
                        try { DeleteObject(hDib); } catch { }
                    }
                    if (hdcMem != IntPtr.Zero)
                    {
                        try { DeleteDC(hdcMem); } catch { }
                    }
                    if (hdcScreen != IntPtr.Zero)
                    {
                        try { ReleaseDC(IntPtr.Zero, hdcScreen); } catch { }
                    }
                }

                // Fallback via CopyFromScreen only if Win32 desktop DC StretchBlt failed
                using (Bitmap thumbBmp = new Bitmap(ThumbW, ThumbH, PixelFormat.Format32bppRgb))
                {
                    try
                    {
                        using (Bitmap raw = new Bitmap(vp.Width, vp.Height, PixelFormat.Format32bppRgb))
                        {
                            using (Graphics gRaw = Graphics.FromImage(raw))
                            {
                                gRaw.CopyFromScreen(vp.Left, vp.Top, 0, 0, new Size(vp.Width, vp.Height), CopyPixelOperation.SourceCopy);
                            }
                            using (Graphics gDst = Graphics.FromImage(thumbBmp))
                            {
                                gDst.CompositingMode = CompositingMode.SourceCopy;
                                gDst.CompositingQuality = CompositingQuality.HighSpeed;
                                gDst.InterpolationMode = InterpolationMode.NearestNeighbor;
                                gDst.SmoothingMode = SmoothingMode.None;
                                gDst.DrawImage(raw, new Rectangle(0, 0, ThumbW, ThumbH), 0, 0, vp.Width, vp.Height, GraphicsUnit.Pixel);
                            }
                        }
                    }
                    catch
                    {
                        return null;
                    }

                    int rowBytes = ThumbW * 4;
                    Rectangle rect = new Rectangle(0, 0, ThumbW, ThumbH);
                    BitmapData bd = null;
                    try
                    {
                        bd = thumbBmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                        if (bd.Scan0 == IntPtr.Zero || bd.Stride < rowBytes)
                        {
                            return null;
                        }

                        byte[] thumb = new byte[ThumbW * ThumbH];
                        byte[] rowBuf = new byte[rowBytes];
                        long scan0Base = bd.Scan0.ToInt64();
                        long stride = bd.Stride;

                        for (int y = 0; y < ThumbH; y++)
                        {
                            IntPtr rowPtr = new IntPtr(checked(scan0Base + (long)y * stride));
                            Marshal.Copy(rowPtr, rowBuf, 0, rowBytes);
                            int dstRow = y * ThumbW;
                            for (int x = 0; x < ThumbW; x++)
                            {
                                int x4 = x * 4;
                                thumb[dstRow + x] = (byte)((77 * rowBuf[x4 + 2] + 150 * rowBuf[x4 + 1] + 29 * rowBuf[x4]) >> 8);
                            }
                        }

                        return thumb;
                    }
                    finally
                    {
                        if (bd != null)
                        {
                            try { thumbBmp.UnlockBits(bd); } catch { }
                        }
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        public static string CaptureScreenJpegBase64(int maxWidth, long jpegQuality, out int physW, out int physH)
        {
            byte[] unusedThumb;
            return CaptureScreenJpegBase64(maxWidth, jpegQuality, false, null, out physW, out physH, out unusedThumb);
        }

        public static string CaptureScreenJpegBase64(
            int maxWidth,
            long jpegQuality,
            bool drawCoordGrid,
            IList<UiMark> somMarks,
            out int physW,
            out int physH,
            out byte[] tinyGrayThumb)
        {
            IntPtr fg = ResolveTargetForegroundHwnd();
            CaptureViewport vp = ResolveCaptureViewportForWindow(fg);
            SetLastCaptureViewport(vp);
            physW = vp.Width;
            physH = vp.Height;

            if (maxWidth <= 0) maxWidth = LowMarksJpegMaxWidth;
            jpegQuality = ClampLong(jpegQuality, 10L, 100L);

            using (Bitmap bmp = CaptureViewportBitmap(vp, maxWidth))
            {
                tinyGrayThumb = ComputeTinyGrayThumbnail(bmp);

                if (drawCoordGrid || (somMarks != null && somMarks.Count > 0))
                {
                    DrawScreenOverlays(bmp, drawCoordGrid, somMarks);
                }

                return EncodeBitmapToJpegBase64(bmp, jpegQuality);
            }
        }

        public static string CaptureScreenAndInspect(
            int defaultMaxWidth,
            long defaultQuality,
            int lowUiaMaxWidth,
            long lowUiaQuality,
            int maxItems,
            int uiaTimeoutMs,
            out string imageBase64,
            out int physW,
            out int physH,
            out string uiSummary,
            out List<UiMark> marks,
            out int uiaItemCount,
            out int ocrItemCount,
            out byte[] tinyGrayThumb,
            out bool drewGrid)
        {
            return CaptureScreenAndInspect(
                defaultMaxWidth,
                defaultQuality,
                lowUiaMaxWidth,
                lowUiaQuality,
                maxItems,
                uiaTimeoutMs,
                IntPtr.Zero,
                CancellationToken.None,
                out imageBase64,
                out physW,
                out physH,
                out uiSummary,
                out marks,
                out uiaItemCount,
                out ocrItemCount,
                out tinyGrayThumb,
                out drewGrid);
        }

        public static string CaptureScreenAndInspect(
            int defaultMaxWidth,
            long defaultQuality,
            int lowUiaMaxWidth,
            long lowUiaQuality,
            int maxItems,
            int uiaTimeoutMs,
            IntPtr targetHwnd,
            CancellationToken cancel,
            out string imageBase64,
            out int physW,
            out int physH,
            out string uiSummary,
            out List<UiMark> marks,
            out int uiaItemCount,
            out int ocrItemCount,
            out byte[] tinyGrayThumb,
            out bool drewGrid)
        {
            return CaptureScreenAndInspect(
                defaultMaxWidth,
                defaultQuality,
                lowUiaMaxWidth,
                lowUiaQuality,
                maxItems,
                uiaTimeoutMs,
                targetHwnd,
                cancel,
                false,
                out imageBase64,
                out physW,
                out physH,
                out uiSummary,
                out marks,
                out uiaItemCount,
                out ocrItemCount,
                out tinyGrayThumb,
                out drewGrid);
        }

        public static string CaptureScreenAndInspect(
            int defaultMaxWidth,
            long defaultQuality,
            int lowUiaMaxWidth,
            long lowUiaQuality,
            int maxItems,
            int uiaTimeoutMs,
            IntPtr targetHwnd,
            CancellationToken cancel,
            bool isFollowUpStep,
            out string imageBase64,
            out int physW,
            out int physH,
            out string uiSummary,
            out List<UiMark> marks,
            out int uiaItemCount,
            out int ocrItemCount,
            out byte[] tinyGrayThumb,
            out bool drewGrid)
        {
            imageBase64 = "";
            physW = 1920;
            physH = 1080;
            uiSummary = "";
            marks = new List<UiMark>(0);
            uiaItemCount = 0;
            ocrItemCount = 0;
            tinyGrayThumb = null;
            drewGrid = false;

            if (cancel.IsCancellationRequested)
            {
                uiSummary = "(cancelled)";
                return "cancelled";
            }

            Stopwatch totalSw = Stopwatch.StartNew();

            IntPtr effectiveHwnd = targetHwnd;
            if (effectiveHwnd == IntPtr.Zero || !NativeMethods.IsWindow(effectiveHwnd) || IsOwnProcessWindow(effectiveHwnd))
            {
                effectiveHwnd = ResolveTargetForegroundHwnd();
            }

            CaptureViewport vp = ResolveCaptureViewportForWindow(effectiveHwnd);
            SetLastCaptureViewport(vp);
            physW = vp.Width;
            physH = vp.Height;

            if (maxItems <= 0) maxItems = MaxMarks;
            if (maxItems > 200) maxItems = 200;
            if (uiaTimeoutMs <= 0) uiaTimeoutMs = 450;
            if (uiaTimeoutMs < 30) uiaTimeoutMs = 30;
            if (uiaTimeoutMs > 3000) uiaTimeoutMs = 3000;

            string procName = "unknown";
            string winTitle = "";
            bool isTargetIconic = false;
            if (effectiveHwnd != IntPtr.Zero)
            {
                uint pid;
                NativeMethods.GetWindowThreadProcessId(effectiveHwnd, out pid);
                string resolvedProc = GetProcessNameByPidSafe(pid);
                if (!string.IsNullOrEmpty(resolvedProc)) procName = resolvedProc;
                winTitle = GetWindowTitleSafe(effectiveHwnd);
                try { isTargetIconic = NativeMethods.IsIconic(effectiveHwnd); } catch { isTargetIconic = false; }
            }

            bool blindCached = (effectiveHwnd != IntPtr.Zero) && !isTargetIconic && IsHwndSlowOrBlindCached(effectiveHwnd, procName);
            bool isChromium = (effectiveHwnd != IntPtr.Zero) && IsChromiumOrElectronWindow(effectiveHwnd, procName);
            bool useBudgetedBfs = (effectiveHwnd != IntPtr.Zero) && IsHeavyDomOrQtWindow(effectiveHwnd, procName);
            bool preferEnglishOcr = ChoosePreferEnglishOcr(procName, winTitle);

            UiaScanState uiaState = null;
            UiaWorkerJob uiaJob = null;

            // If window is ALREADY in SlowOrBlindUiaCache, skip UIA3 completely (0ms) and go direct-OCR!
            if (effectiveHwnd != IntPtr.Zero && !blindCached && !isTargetIconic)
            {
                uiaState = new UiaScanState(effectiveHwnd, procName, vp, maxItems, uiaTimeoutMs, totalSw, useBudgetedBfs);
                uiaJob = FgUiaLane.Enqueue(delegate(UiaWorkerContext ctx)
                {
                    RunForegroundUiaScanOnWorker(ctx, uiaState);
                });
            }

            if (cancel.IsCancellationRequested)
            {
                if (uiaState != null) uiaState.CancelRequested = true;
                if (uiaJob != null) uiaJob.WaitAndRelease(1, cancel);
                uiSummary = "(cancelled)";
                return "cancelled";
            }

            // Single StretchBlt(HALFTONE) direct to GetOcrScaleMaxWidth() (1440px) — zero second OCR resize
            int captureTargetW = Math.Min(vp.Width, GetOcrScaleMaxWidth());
            SharedBitmapBox bmpBox = null;

            try
            {
                Bitmap rawCaptured = CaptureViewportBitmap(vp, captureTargetW);
                bmpBox = new SharedBitmapBox(rawCaptured);
                tinyGrayThumb = ComputeTinyGrayThumbnail(bmpBox.Bitmap);

                if (cancel.IsCancellationRequested)
                {
                    if (uiaState != null) uiaState.CancelRequested = true;
                    if (uiaJob != null) uiaJob.WaitAndRelease(1, cancel);
                    uiSummary = "(cancelled)";
                    return "cancelled";
                }

                // NEVER launch premature parallel OCR on Chromium/Electron before bounded UIA3 returns.
                // Wait for bounded UIA3 first (unless skipped via SlowOrBlindUiaCache).
                List<RawAnchor> uiaAnchors = new List<RawAnchor>(64);
                long uiaElapsedMs = 0L;
                bool uiaCompleted = true;

                bool isBrowserOrWebView = isChromium || IsBrowserOrWebViewProcessName(procName);

                if (uiaJob != null && uiaState != null)
                {
                    int effectiveWaitCap = useBudgetedBfs ? Math.Min(uiaTimeoutMs, HeavyBfsWaitCapMs) : uiaTimeoutMs;
                    int waitBudget = effectiveWaitCap - (int)totalSw.ElapsedMilliseconds;
                    if (waitBudget < 20) waitBudget = 20;
                    uiaCompleted = uiaJob.WaitAndRelease(waitBudget, cancel);
                    if (!uiaCompleted)
                    {
                        uiaState.CancelRequested = true;
                    }
                    uiaElapsedMs = totalSw.ElapsedMilliseconds;

                    CollectOrderedAnchors(uiaState, maxItems, uiaAnchors);
                    int scannedBodyUiaCount = CountBodyUiaAnchors(uiaAnchors);

                    // Cache Chromium/Electron/WebView in SlowOrBlindUiaCache whenever body UIA < MinBodyUiaToSkipOcr (8)
                    // so subsequent steps skip useless toolbar-only UIA scans and go straight to fast RU OCR.
                    bool effectiveUiaFound = isBrowserOrWebView
                        ? (scannedBodyUiaCount >= MinBodyUiaToSkipOcr && uiaCompleted)
                        : (useBudgetedBfs
                            ? (GetNonChromeItemCount(uiaState) > 0 && (uiaCompleted || uiaAnchors.Count >= 5))
                            : (uiaAnchors.Count > 0 && (uiaCompleted || uiaAnchors.Count >= 5)));

                    if (effectiveUiaFound)
                    {
                        ClearHwndSlowOrBlind(effectiveHwnd, procName);
                    }
                    else if (effectiveHwnd != IntPtr.Zero &&
                             !isTargetIconic &&
                             !cancel.IsCancellationRequested &&
                             NativeMethods.IsWindow(effectiveHwnd))
                    {
                        // Cache immediately on 1st timeout OR 0-item / sparse-body browser/WebView scan
                        RecordHwndSlowOrBlind(effectiveHwnd, procName, !uiaCompleted, uiaAnchors.Count);
                    }
                }

                if (cancel.IsCancellationRequested)
                {
                    uiSummary = "(cancelled)";
                    return "cancelled";
                }

                uiaItemCount = uiaAnchors.Count;
                int bodyUiaCount = CountBodyUiaAnchors(uiaAnchors);
                ocrItemCount = 0;

                List<RawAnchor> ocrAnchors = null;
                long ocrElapsedMs = 0L;
                bool usedAsyncOcr = false;

                // Never skip OCR on browsers/Electron/WebView apps just because total UIA >= 12 (top toolbar trap).
                // Whenever content-body UIA (Y1000 >= 150) < 8, ALWAYS run fast bilingual RU OCR.
                bool shouldRunOcr = blindCached || ShouldRunBodyOcr(procName, isChromium, uiaItemCount, bodyUiaCount);
                if (shouldRunOcr)
                {
                    bool ocrPreferEnglish = isBrowserOrWebView ? false : preferEnglishOcr;
                    int ocrBudgetMs = GetDirectOcrBudgetMs(ocrPreferEnglish);
                    ocrAnchors = RunDirectOcrWithZeroBlockCancel(
                        bmpBox,
                        ocrPreferEnglish,
                        128,
                        ocrBudgetMs,
                        cancel,
                        out ocrElapsedMs,
                        out usedAsyncOcr);
                    ocrItemCount = (ocrAnchors != null) ? ocrAnchors.Count : 0;
                }

                if (cancel.IsCancellationRequested)
                {
                    uiSummary = "(cancelled)";
                    return "cancelled";
                }

                marks = MergeAndPublishMarks(uiaAnchors, ocrAnchors, physW, physH);
                uiSummary = isFollowUpStep
                    ? FormatCompactUiSummary(procName, winTitle, marks)
                    : FormatCombinedUiSummary(
                        procName,
                        winTitle,
                        uiaItemCount,
                        ocrItemCount,
                        uiaElapsedMs,
                        ocrElapsedMs,
                        blindCached,
                        marks);

                // Separate fast JPEG resize ONLY for LLM:
                // Step 1: marks >= 10 -> 1280px q=68; marks < 10 -> 1440px q=72; cyan grid ONLY when marks < 8
                // Follow-up steps with richMarks >= 10 -> 1080px q=72 (~40% fewer tokens, ~617ms faster)
                bool richMarks = (marks.Count >= RichMarksThreshold);
                drewGrid = (marks.Count < GridMarksThreshold);

                int requestedRichW;
                long requestedRichQ;
                if (isFollowUpStep && richMarks)
                {
                    requestedRichW = (defaultMaxWidth <= 0 || defaultMaxWidth == 768)
                        ? FollowUpJpegMaxWidth
                        : Math.Min(defaultMaxWidth, FollowUpJpegMaxWidth);
                    requestedRichQ = FollowUpJpegQuality;
                }
                else
                {
                    requestedRichW = (defaultMaxWidth <= 0 || defaultMaxWidth == 768)
                        ? RichMarksJpegMaxWidth
                        : Math.Min(defaultMaxWidth, RichMarksJpegMaxWidth);
                    requestedRichQ = (defaultQuality <= 0L || defaultQuality == 58L)
                        ? RichMarksJpegQuality
                        : Math.Min(ClampLong(defaultQuality, 10L, 100L), RichMarksJpegQuality);
                }
                int requestedLowW = (lowUiaMaxWidth <= 0 || lowUiaMaxWidth == 960)
                    ? LowMarksJpegMaxWidth
                    : Math.Min(lowUiaMaxWidth, LowMarksJpegMaxWidth);
                long requestedLowQ = (lowUiaQuality <= 0L || lowUiaQuality == 60L)
                    ? LowMarksJpegQuality
                    : Math.Min(ClampLong(lowUiaQuality, 10L, 100L), LowMarksJpegQuality);

                int finalMaxW = richMarks ? requestedRichW : requestedLowW;
                long finalQuality = richMarks ? requestedRichQ : requestedLowQ;

                Bitmap capturedBmp = bmpBox.Bitmap;
                int targetJpegW = Math.Min(capturedBmp.Width, finalMaxW);
                int targetJpegH = (int)Math.Round((double)targetJpegW * (double)physH / (double)physW);
                if (targetJpegH < 1) targetJpegH = 1;
                int richCapH = isFollowUpStep ? FollowUpJpegMaxWidth : RichMarksJpegMaxWidth;
                if (richMarks && targetJpegH > richCapH)
                {
                    double hScale = (double)richCapH / (double)targetJpegH;
                    targetJpegH = richCapH;
                    targetJpegW = Math.Max(1, (int)Math.Round(targetJpegW * hScale));
                }

                bool needSeparateJpegBmp = (targetJpegW != capturedBmp.Width || targetJpegH != capturedBmp.Height || usedAsyncOcr);
                if (needSeparateJpegBmp)
                {
                    using (Bitmap resized = ResizeBitmapFast(capturedBmp, targetJpegW, targetJpegH))
                    {
                        DrawScreenOverlays(resized, drewGrid, marks);
                        imageBase64 = EncodeBitmapToJpegBase64(resized, finalQuality);
                    }
                }
                else
                {
                    DrawScreenOverlays(capturedBmp, drewGrid, marks);
                    imageBase64 = EncodeBitmapToJpegBase64(capturedBmp, finalQuality);
                }

                totalSw.Stop();
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "ok ms={0} uia={1} ocr={2} marks={3} grid={4} w={5} q={6}{7}",
                    totalSw.ElapsedMilliseconds,
                    uiaItemCount,
                    ocrItemCount,
                    marks.Count,
                    drewGrid ? 1 : 0,
                    targetJpegW,
                    finalQuality,
                    isFollowUpStep ? " followup=1" : "");
            }
            catch (Exception ex)
            {
                TrayLogger.Log("CAPTURE_AND_INSPECT_ERR: " + ex.Message);
                imageBase64 = "";
                uiSummary = "(capture_error: " + ex.Message + ")";
                marks = new List<UiMark>(0);
                uiaItemCount = 0;
                ocrItemCount = 0;
                tinyGrayThumb = null;
                drewGrid = false;
                return "error: " + ex.Message;
            }
            finally
            {
                if (bmpBox != null)
                {
                    bmpBox.Release();
                }
            }
        }

        private static int GetDirectOcrBudgetMs(bool preferEnglish)
        {
            return WinRtOcrHelper.HasWarmPool(preferEnglish) ? OcrWarmBudgetMs : OcrColdBudgetMs;
        }

        private static List<RawAnchor> RunDirectOcrWithZeroBlockCancel(
            SharedBitmapBox bmpBox,
            bool preferEnglish,
            int maxAnchors,
            int budgetMs,
            CancellationToken cancel,
            out long elapsedMs,
            out bool usedAsyncWorker)
        {
            elapsedMs = 0L;
            usedAsyncWorker = false;
            if (bmpBox == null || bmpBox.Bitmap == null || cancel.IsCancellationRequested)
            {
                return null;
            }

            // Isolate async OCR on an exclusive Bitmap copy so cold OCR timeout NEVER races LockBits()
            // against caller ResizeBitmapFast(capturedBmp, ...) ("Bitmap region is already locked").
            Bitmap ocrCopy = null;
            try
            {
                ocrCopy = (Bitmap)bmpBox.Bitmap.Clone();
            }
            catch
            {
                return null;
            }

            Stopwatch callSw = Stopwatch.StartNew();
            OcrAsyncGate gate = new OcrAsyncGate(cancel);
            int internalBudgetMs = budgetMs > 60 ? (budgetMs - 30) : budgetMs;
            bool queued = false;
            try
            {
                queued = ThreadPool.QueueUserWorkItem(delegate
                {
                    Stopwatch ocrSw = Stopwatch.StartNew();
                    List<RawAnchor> anchors = null;
                    try
                    {
                        if (!gate.Token.IsCancellationRequested)
                        {
                            anchors = RecognizeBitmapAnchorsOcrSafe(
                                ocrCopy,
                                preferEnglish,
                                maxAnchors,
                                internalBudgetMs,
                                gate.Token);
                        }
                    }
                    catch
                    {
                        anchors = null;
                    }
                    finally
                    {
                        ocrSw.Stop();
                        try { ocrCopy.Dispose(); } catch { }
                        gate.SignalWorkerDone(anchors, ocrSw.ElapsedMilliseconds);
                    }
                });
            }
            catch
            {
                queued = false;
            }

            if (!queued)
            {
                try { ocrCopy.Dispose(); } catch { }
                gate.ReleaseRef();
                gate.ReleaseRef();
                return null;
            }

            usedAsyncWorker = true;
            bool completed = gate.Wait(budgetMs, cancel);
            callSw.Stop();

            if (!completed)
            {
                // 0ms non-blocking cancel: ref-counted gate disposes asynchronously when worker exits.
                gate.CancelNonBlocking();
                elapsedMs = callSw.ElapsedMilliseconds;
                gate.ReleaseRef();
                return null;
            }

            List<RawAnchor> result = gate.Anchors;
            long workerMs = Interlocked.Read(ref gate.ElapsedMs);
            elapsedMs = workerMs > 0L ? workerMs : callSw.ElapsedMilliseconds;
            gate.ReleaseRef();
            return result;
        }

        public static string InspectForegroundWithOcrFallback(
            int maxItems,
            int uiaTimeoutMs,
            out List<UiMark> marks,
            out int uiaItemCount)
        {
            return InspectForegroundWithOcrFallback(maxItems, uiaTimeoutMs, null, 0, 0, out marks, out uiaItemCount);
        }

        public static string InspectForegroundWithOcrFallback(
            int maxItems,
            int uiaTimeoutMs,
            Bitmap optionalCapturedBmp,
            int physW,
            int physH,
            out List<UiMark> marks,
            out int uiaItemCount)
        {
            if (maxItems <= 0) maxItems = MaxMarks;
            if (maxItems > 200) maxItems = 200;
            if (uiaTimeoutMs <= 0) uiaTimeoutMs = 450;
            if (uiaTimeoutMs < 30) uiaTimeoutMs = 30;
            if (uiaTimeoutMs > 3000) uiaTimeoutMs = 3000;

            Stopwatch totalSw = Stopwatch.StartNew();
            IntPtr targetHwnd = ResolveTargetForegroundHwnd();
            if (targetHwnd == IntPtr.Zero)
            {
                marks = new List<UiMark>(0);
                uiaItemCount = 0;
                return "(no foreground window)";
            }

            CaptureViewport vp = ResolveCaptureViewportForWindow(targetHwnd);
            if (physW > 0 && physH > 0)
            {
                vp.Width = physW;
                vp.Height = physH;
            }
            else
            {
                physW = vp.Width;
                physH = vp.Height;
            }
            if (optionalCapturedBmp == null)
            {
                SetLastCaptureViewport(vp);
            }

            uint targetPid;
            NativeMethods.GetWindowThreadProcessId(targetHwnd, out targetPid);
            string procName = GetProcessNameByPidSafe(targetPid);
            if (string.IsNullOrEmpty(procName)) procName = "unknown";
            string winTitle = GetWindowTitleSafe(targetHwnd);
            bool isTargetIconic = false;
            try { isTargetIconic = NativeMethods.IsIconic(targetHwnd); } catch { isTargetIconic = false; }

            bool blindCached = !isTargetIconic && IsHwndSlowOrBlindCached(targetHwnd, procName);
            bool isChromium = IsChromiumOrElectronWindow(targetHwnd, procName);
            bool useBudgetedBfs = IsHeavyDomOrQtWindow(targetHwnd, procName);
            bool preferEnglishOcr = ChoosePreferEnglishOcr(procName, winTitle);

            List<RawAnchor> uiaAnchors = new List<RawAnchor>(64);
            long uiaMs = 0L;

            bool isBrowserOrWebView = isChromium || IsBrowserOrWebViewProcessName(procName);

            if (!blindCached && !isTargetIconic)
            {
                UiaScanState state = new UiaScanState(targetHwnd, procName, vp, maxItems, uiaTimeoutMs, totalSw, useBudgetedBfs);
                UiaWorkerJob job = FgUiaLane.Enqueue(delegate(UiaWorkerContext ctx)
                {
                    RunForegroundUiaScanOnWorker(ctx, state);
                });
                int effectiveWaitCap = useBudgetedBfs ? Math.Min(uiaTimeoutMs, HeavyBfsWaitCapMs) : uiaTimeoutMs;
                int waitBudget = effectiveWaitCap - (int)totalSw.ElapsedMilliseconds;
                if (waitBudget < 20) waitBudget = 20;
                bool completed = job.WaitAndRelease(waitBudget, CancellationToken.None);
                if (!completed) state.CancelRequested = true;
                uiaMs = totalSw.ElapsedMilliseconds;

                CollectOrderedAnchors(state, maxItems, uiaAnchors);
                int scannedBodyUiaCount = CountBodyUiaAnchors(uiaAnchors);
                bool effectiveUiaFound = isBrowserOrWebView
                    ? (scannedBodyUiaCount >= MinBodyUiaToSkipOcr && completed)
                    : (useBudgetedBfs
                        ? (GetNonChromeItemCount(state) > 0 && (completed || uiaAnchors.Count >= 5))
                        : (uiaAnchors.Count > 0 && (completed || uiaAnchors.Count >= 5)));

                if (effectiveUiaFound)
                {
                    ClearHwndSlowOrBlind(targetHwnd, procName);
                }
                else if (NativeMethods.IsWindow(targetHwnd))
                {
                    // Cache immediately on 1st timeout OR 0-item / sparse-body browser/WebView scan
                    RecordHwndSlowOrBlind(targetHwnd, procName, !completed, uiaAnchors.Count);
                }
            }

            uiaItemCount = uiaAnchors.Count;
            int bodyUiaCount = CountBodyUiaAnchors(uiaAnchors);
            List<RawAnchor> ocrAnchors = null;
            long ocrMs = 0L;

            if (blindCached || ShouldRunBodyOcr(procName, isChromium, uiaItemCount, bodyUiaCount))
            {
                bool ocrPreferEnglish = isBrowserOrWebView ? false : preferEnglishOcr;
                int ocrBudgetMs = GetDirectOcrBudgetMs(ocrPreferEnglish);
                Stopwatch ocrSw = Stopwatch.StartNew();
                if (optionalCapturedBmp != null)
                {
                    ocrAnchors = RecognizeBitmapAnchorsOcrSafe(optionalCapturedBmp, ocrPreferEnglish, 128, ocrBudgetMs, CancellationToken.None);
                }
                else
                {
                    try
                    {
                        using (Bitmap bmp = CaptureViewportBitmap(vp, Math.Min(vp.Width, GetOcrScaleMaxWidth())))
                        {
                            ocrAnchors = RecognizeBitmapAnchorsOcrSafe(bmp, ocrPreferEnglish, 128, ocrBudgetMs, CancellationToken.None);
                        }
                    }
                    catch (Exception ex)
                    {
                        TrayLogger.Log("INSPECT_OCR_CAPTURE_ERR: " + ex.Message);
                        ocrAnchors = null;
                    }
                }
                ocrSw.Stop();
                ocrMs = ocrSw.ElapsedMilliseconds;
            }

            int ocrCount = (ocrAnchors != null) ? ocrAnchors.Count : 0;
            marks = MergeAndPublishMarks(uiaAnchors, ocrAnchors, physW, physH);
            return FormatCombinedUiSummary(procName, winTitle, uiaItemCount, ocrCount, uiaMs, ocrMs, blindCached, marks);
        }

        public static string CaptureRegionZoomJpegBase64(
            double x1,
            double y1,
            double x2,
            double y2,
            int maxWidth,
            long jpegQuality)
        {
            CaptureViewport vp = GetLastCaptureViewport();
            if (maxWidth <= 0) maxWidth = 960;
            if (maxWidth > 1920) maxWidth = 1920;
            jpegQuality = ClampLong(jpegQuality, 10L, 100L);

            double nx1, ny1, nx2, ny2;
            NormalizeRegion1000(x1, y1, x2, y2, out nx1, out ny1, out nx2, out ny2);

            int relX = ClampInt((int)Math.Floor(nx1 * vp.Width / 1000.0), 0, vp.Width - 2);
            int relY = ClampInt((int)Math.Floor(ny1 * vp.Height / 1000.0), 0, vp.Height - 2);
            int relR = ClampInt((int)Math.Ceiling(nx2 * vp.Width / 1000.0), relX + 2, vp.Width);
            int relB = ClampInt((int)Math.Ceiling(ny2 * vp.Height / 1000.0), relY + 2, vp.Height);
            int srcX = vp.Left + relX;
            int srcY = vp.Top + relY;
            int srcW = Math.Max(2, relR - relX);
            int srcH = Math.Max(2, relB - relY);

            // Preserve aspect ratio uniformly (no stretching on narrow horizontal/vertical strips)
            double scaleW = (double)maxWidth / (double)srcW;
            double scaleH = (double)maxWidth / (double)srcH;
            double maxAllowedScale = Math.Min(scaleW, scaleH);
            double scale = Math.Min(2.5, maxAllowedScale);
            double minDim = (double)Math.Min(srcW, srcH);
            if (minDim > 0.0 && (minDim * scale) < 32.0)
            {
                double boost = Math.Min(4.0, 32.0 / minDim);
                scale = Math.Min(Math.Max(scale, boost), maxAllowedScale);
            }
            if (scale <= 0.0) scale = 1.0;

            int targetW = Math.Max(2, (int)Math.Round(srcW * scale));
            int targetH = Math.Max(2, (int)Math.Round(srcH * scale));

            try
            {
                using (Bitmap bmp = CaptureScreenRectBitmap(srcX, srcY, srcW, srcH, targetW, targetH))
                {
                    DrawZoomSubGrid(bmp, nx1, ny1, nx2, ny2);
                    return EncodeBitmapToJpegBase64(bmp, jpegQuality);
                }
            }
            catch (Exception ex)
            {
                TrayLogger.Log("CAPTURE_ZOOM_ERR: " + ex.Message);
                return "";
            }
        }

        public static double ComputeThumbnailMad(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length == 0 || a.Length != b.Length)
            {
                return 255.0;
            }

            long diffSum = 0L;
            for (int i = 0; i < a.Length; i++)
            {
                int d = (int)a[i] - (int)b[i];
                if (d < 0) d = -d;
                diffSum += d;
            }
            return (double)diffSum / (double)a.Length;
        }

        public static double ComputeGrayThumbMad(byte[] thumbA, byte[] thumbB)
        {
            if (ReferenceEquals(thumbA, thumbB))
            {
                return 0.0;
            }
            if (thumbA == null || thumbB == null || thumbA.Length == 0 || thumbB.Length == 0)
            {
                return 0.0;
            }
            if (thumbA.Length != thumbB.Length)
            {
                return 255.0;
            }

            return ComputeThumbnailMad(thumbA, thumbB);
        }

        // =====================================================================
        // Skydive v15.0.0 — Deterministic UI State Signals & Quick Foreground OCR
        // =====================================================================
        private const int QuickOcrHardBudgetMs = 900;
        private const int UiSignalsMaxEvidence = 4;
        private const int UiSignalsMaxSummaryChars = 260;
        private const int UiSignalsMaxTailLines = 12;
        private const int MaxCachedNormBufChars = 4096;

        [ThreadStatic]
        private static char[] _threadNormBuf;

        [ThreadStatic]
        private static char[] _threadFoldBuf;

        private sealed class QuickOcrLinesGate
        {
            private ManualResetEventSlim _doneEvent;
            private CancellationTokenSource _linkedCts;
            private int _disposeGate;
            public volatile List<string> Lines;

            public QuickOcrLinesGate(CancellationToken parentCancel)
            {
                _doneEvent = new ManualResetEventSlim(false);
                _linkedCts = CancellationTokenSource.CreateLinkedTokenSource(parentCancel);
                _disposeGate = 2;
            }

            public CancellationToken Token
            {
                get { return _linkedCts.Token; }
            }

            public void SignalWorkerDone(List<string> lines)
            {
                Lines = lines;
                ManualResetEventSlim evt = _doneEvent;
                if (evt != null)
                {
                    try { evt.Set(); } catch { }
                }
                ReleaseRef();
            }

            public bool Wait(int timeoutMs, CancellationToken cancel)
            {
                ManualResetEventSlim evt = _doneEvent;
                if (evt == null) return false;
                try
                {
                    if (cancel.IsCancellationRequested) return false;
                    return evt.Wait(timeoutMs > 0 ? timeoutMs : 1, cancel);
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
                catch
                {
                    return false;
                }
            }

            public void CancelNonBlocking()
            {
                CancellationTokenSource cts = _linkedCts;
                if (cts != null)
                {
                    try { cts.Cancel(); } catch { }
                }
            }

            public void ReleaseRef()
            {
                if (Interlocked.Decrement(ref _disposeGate) == 0)
                {
                    ManualResetEventSlim evt = Interlocked.Exchange(ref _doneEvent, null);
                    if (evt != null)
                    {
                        try { evt.Dispose(); } catch { }
                    }
                    CancellationTokenSource cts = Interlocked.Exchange(ref _linkedCts, null);
                    if (cts != null)
                    {
                        try { cts.Dispose(); } catch { }
                    }
                }
            }
        }

        private struct ParsedUiTextItem
        {
            public string RawText;
            public string Role;
            public string NameText;
            public string ValueText;
            public int Y1000;
            public bool IsComposerRole;
        }

        private static readonly string[] AiChatExactProcNames = new string[]
        {
            "antigravity",
            "code",
            "code - insiders",
            "vscode",
            "vs code",
            "vscodium",
            "cursor",
            "windsurf",
            "t3 code",
            "t3code",
            "t3-code",
            "codex",
            "claude",
            "chatgpt",
            "telegram"
        };

        private static readonly string[] AiChatProcSubstrings = new string[]
        {
            "antigravity",
            "windsurf",
            "t3 code",
            "t3code",
            "t3-code",
            "codex",
            "claude",
            "chatgpt",
            "telegram"
        };

        private static readonly string[] AiChatTitleKeywords = new string[]
        {
            "chatgpt",
            "claude",
            "gemini",
            "antigravity",
            "perplexity",
            "vektor",
            "autopilot",
            "cursor",
            "windsurf",
            "t3 code",
            "codex",
            "telegram",
            "visual studio code",
            "vs code",
            "vscode"
        };

        private static readonly string[] QueuedPhrasesLatin = new string[]
        {
            "queued messages",
            "queued message",
            "messages queued",
            "message queued",
            "pending messages",
            "pending message"
        };

        private static readonly string[] QueuedPhrasesCyr = new string[]
        {
            "сообщение в очереди",
            "сообщений в очереди",
            "сообщения в очереди",
            "в очереди"
        };

        private static readonly string[] BusyStrongPhrasesLatin = new string[]
        {
            "waiting on",
            "stop generating",
            "cancel generation",
            "stop response",
            "stop streaming",
            "cancel run",
            "generating"
        };

        private static readonly string[] BusyStrongPhrasesCyr = new string[]
        {
            "остановить генерацию",
            "остановить ответ",
            "прервать генерацию",
            "выполняется",
            "обработка"
        };

        private static readonly string[] BusyShortBannerWordsLatin = new string[]
        {
            "thinking",
            "running",
            "working"
        };

        private static readonly string[] AuthCheckpointStrongPhrasesLatin = new string[]
        {
            "2-step verification",
            "2 step verification",
            "two-step verification",
            "two step verification",
            "two-factor authentication",
            "two factor authentication",
            "verify it's you",
            "verify its you",
            "verify your identity",
            "check your phone",
            "tap yes on your phone",
            "open the gmail app",
            "open the google app",
            "enter verification code",
            "enter the code",
            "enter code",
            "verification code",
            "authenticator app",
            "approve sign-in",
            "approve sign in",
            "approve login",
            "confirm sign-in",
            "confirm sign in",
            "i'm not a robot",
            "im not a robot",
            "verify you are human",
            "confirm you are human",
            "security challenge",
            "enter your password",
            "enter password"
        };

        private static readonly string[] AuthCheckpointWeakPhrasesLatin = new string[]
        {
            "passkey",
            "recaptcha",
            "hcaptcha",
            "captcha",
            "security checkup",
            "2fa"
        };

        private static readonly string[] AuthCheckpointStrongPhrasesCyr = new string[]
        {
            "двухэтапная аутентификация",
            "двухэтапную аутентификацию",
            "двухэтапной аутентификации",
            "двухфакторная аутентификация",
            "подтвердите попытку входа",
            "подтвердите вход",
            "подтверди вход",
            "подтверждение входа",
            "подтвердите, что это вы",
            "подтвердите что это вы",
            "подтвердите личность",
            "проверьте свой телефон",
            "проверьте телефон",
            "проверьте устройство",
            "нажмите да на телефоне",
            "введите код",
            "ввести код",
            "код подтверждения",
            "код из смс",
            "я не робот",
            "вы не робот",
            "проверка безопасности",
            "ключ доступа",
            "введите пароль",
            "введи пароль"
        };

        private static readonly string[] AuthCheckpointWeakPhrasesCyr = new string[]
        {
            "капча",
            "капчу",
            "2фа"
        };

        private static readonly string[] ExplicitAuthModalStrictMarkersLatin = new string[]
        {
            "credentialuibroker",
            "accounts.google.com",
            "login.microsoftonline.com",
            "login.live.com",
            "google accounts",
            "sign in - google",
            "sign in — google",
            "2-step verification",
            "2 step verification",
            "two-step verification",
            "two-factor authentication",
            "verify it's you",
            "verify its you",
            "security checkup",
            "windows security"
        };

        private static readonly string[] ExplicitAuthModalBrowserMarkersLatin = new string[]
        {
            "sign in",
            "log in"
        };

        private static readonly string[] ExplicitAuthModalStrictMarkersCyr = new string[]
        {
            "вход - google",
            "вход — google",
            "аккаунты google",
            "подтвердите вход",
            "подтверждение входа",
            "двухэтапная аутентификация",
            "двухфакторная аутентификация",
            "проверка безопасности",
            "безопасность windows"
        };

        private static readonly string[] ExplicitAuthModalBrowserMarkersCyr = new string[]
        {
            "вход"
        };

        private static readonly string[] ComposerPlaceholderSubstringsLatin = new string[]
        {
            "ask anything",
            "how can i help",
            "type a message",
            "type your message",
            "write a message",
            "enter a message",
            "send a message",
            "send a prompt",
            "enter a prompt",
            "ask follow-up",
            "ask a follow-up",
            "add a follow-up",
            "message...",
            "@ to mention",
            "@ for context",
            "/ for workflows",
            "/ for commands",
            "message chatgpt",
            "message claude",
            "reply to claude",
            "ask gemini",
            "ask cursor"
        };

        private static readonly string[] ComposerPlaceholderSubstringsCyr = new string[]
        {
            "написать сообщение",
            "напишите сообщение",
            "введите сообщение",
            "ввести сообщение",
            "введите запрос",
            "введите текст",
            "спросите что-нибудь",
            "спроси что-нибудь",
            "задайте вопрос",
            "чем я могу помочь",
            "сообщение..."
        };

        private static readonly HashSet<string> ComposerGenericEmptyLabels = new HashSet<string>(
            new string[]
            {
                "message",
                "сообщение",
                "chat",
                "чат",
                "chat input",
                "input",
                "prompt",
                "prompt input",
                "composer",
                "text input",
                "editor",
                "code editor",
                "terminal",
                "reply",
                "ответить",
                "comment",
                "комментарий",
                "ask",
                "search",
                "поиск",
                "email",
                "e-mail",
                "password",
                "пароль",
                "username",
                "логин",
                "code",
                "код",
                "write a reply",
                "search or type"
            },
            StringComparer.Ordinal);

        private static readonly HashSet<string> KnownUiControlRoles = new HashSet<string>(
            new string[]
            {
                "Button", "Edit", "Document", "MenuItem", "TabItem", "ListItem",
                "Hyperlink", "ComboBox", "CheckBox", "RadioButton", "Slider",
                "SplitButton", "TreeItem", "DataItem", "Text", "Custom",
                "TextBox", "RichEdit", "Input", "Composer"
            },
            StringComparer.OrdinalIgnoreCase);

        private static readonly char[] PlaceholderTrimEndChars = new char[] { '.', '…', ':', '?', '!', ' ' };
        private static readonly char[] DraftTrimChars = new char[] { ' ', '\t', '|', '_' };

        private static readonly HashSet<string> ChromeExactTokens = new HashSet<string>(
            new string[]
            {
                "eng", "rus", "рус", "en", "ru",
                "start", "пуск", "search", "поиск",
                "minimize", "maximize", "restore", "close",
                "свернуть", "развернуть", "восстановить", "закрыть",
                "file", "edit", "selection", "view", "go", "run", "terminal", "help",
                "файл", "правка", "вид", "справка",
                "just now", "только что"
            },
            StringComparer.Ordinal);

        public static UiStateSignals AnalyzeUiStateSignals(
            string foregroundInfo,
            string uiElements,
            List<UiMark> marks)
        {
            UiStateSignals signals = new UiStateSignals();

            string fallbackFgHeader = "";
            List<ParsedUiTextItem> items = ExtractParsedUiItems(uiElements, marks, out fallbackFgHeader);

            string effectiveFg = !string.IsNullOrWhiteSpace(foregroundInfo)
                ? foregroundInfo
                : fallbackFgHeader;

            signals.IsAiChatOrIdeApp = DetectAiChatOrIdeApp(effectiveFg);

            // Inspect foreground process/title for explicit OS/browser auth modal or login/2FA title
            bool isExplicitAuthModal = false;
            if (!string.IsNullOrWhiteSpace(effectiveFg))
            {
                string fgOrig;
                string fgLatin;
                string fgCyr;
                bool fgHasLatin;
                bool fgHasCyr;
                NormalizeTextVariants(effectiveFg, out fgOrig, out fgLatin, out fgCyr, out fgHasLatin, out fgHasCyr);
                isExplicitAuthModal = IsExplicitAuthForegroundModal(fgOrig, fgLatin, fgCyr, fgHasLatin, fgHasCyr, signals.IsAiChatOrIdeApp);
                if ((!signals.IsAiChatOrIdeApp || isExplicitAuthModal) &&
                    MatchesAuthOrCheckpointCue(fgOrig, fgLatin, fgCyr, fgHasLatin, fgHasCyr, isExplicitAuthModal))
                {
                    signals.HasAuthOrCheckpointPrompt = true;
                    AddEvidenceSnippet(signals.MatchedEvidence, effectiveFg);
                }
            }

            // Gate auth/checkpoint detection: never false-positive on AI-chat/IDE body text unless explicit OS/browser auth modal
            bool allowAuthBodyScan = !signals.IsAiChatOrIdeApp || isExplicitAuthModal;

            List<string> transcriptLines = new List<string>(Math.Min(64, items.Count + 4));
            string lastTranscriptLine = null;

            for (int i = 0; i < items.Count; i++)
            {
                ParsedUiTextItem item = items[i];
                string raw = item.RawText;
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                string normOrig;
                string normLatin;
                string normCyr;
                bool hasLatin;
                bool hasCyr;
                NormalizeTextVariants(raw, out normOrig, out normLatin, out normCyr, out hasLatin, out hasCyr);
                if (normOrig.Length == 0)
                {
                    continue;
                }

                int queuedCount;
                bool matchedQueued = TryMatchQueuedMessages(normOrig, normLatin, normCyr, hasLatin, hasCyr, out queuedCount);
                if (matchedQueued)
                {
                    signals.HasQueuedMessages = true;
                    if (queuedCount > signals.QueuedMessageCount)
                    {
                        signals.QueuedMessageCount = queuedCount;
                    }
                }

                bool matchedBusy = MatchesBusyGeneratingCue(
                    normOrig,
                    normLatin,
                    normCyr,
                    hasLatin,
                    hasCyr,
                    item.Role,
                    item.Y1000,
                    signals.IsAiChatOrIdeApp);
                if (matchedBusy)
                {
                    signals.IsAgentBusyGenerating = true;
                }

                if (item.IsComposerRole)
                {
                    string draftSnippet;
                    if (IsComposerUnsubmittedDraft(item, out draftSnippet))
                    {
                        signals.HasUnsubmittedDraft = true;
                        AddEvidenceSnippet(signals.MatchedEvidence, draftSnippet);
                    }
                }

                bool matchedAuth = false;
                if (allowAuthBodyScan &&
                    (!signals.HasAuthOrCheckpointPrompt || signals.MatchedEvidence.Count < UiSignalsMaxEvidence) &&
                    MatchesAuthOrCheckpointCue(normOrig, normLatin, normCyr, hasLatin, hasCyr, isExplicitAuthModal))
                {
                    signals.HasAuthOrCheckpointPrompt = true;
                    matchedAuth = true;
                }

                if (matchedQueued || matchedBusy || matchedAuth)
                {
                    AddEvidenceSnippet(signals.MatchedEvidence, raw);
                }

                // Transcript tail hash line filter (exclude chrome, clocks, placeholders, queued/short-busy banners, composer inputs)
                if (!ShouldExcludeFromTranscriptTail(item, normOrig, normLatin, normCyr, hasLatin, hasCyr, matchedQueued, matchedBusy))
                {
                    if (!string.Equals(normOrig, lastTranscriptLine, StringComparison.Ordinal))
                    {
                        transcriptLines.Add(normOrig);
                        lastTranscriptLine = normOrig;
                    }
                }
            }

            if (signals.IsAiChatOrIdeApp && !isExplicitAuthModal)
            {
                signals.HasAuthOrCheckpointPrompt = false;
            }

            if (signals.HasQueuedMessages && signals.QueuedMessageCount <= 0)
            {
                signals.QueuedMessageCount = 1;
            }
            if (!signals.HasQueuedMessages)
            {
                signals.QueuedMessageCount = 0;
            }

            signals.ChatTranscriptTailHash = ComputeTranscriptTailHash16(transcriptLines);
            signals.SummaryLine = FormatUiStateSignalsSummaryLine(signals);
            return signals;
        }

        public static string CaptureForegroundQuickOcrSummary(int maxChars, CancellationToken cancel)
        {
            if (cancel.IsCancellationRequested)
            {
                return "";
            }

            Stopwatch sw = Stopwatch.StartNew();
            if (maxChars <= 0) maxChars = 2400;
            if (maxChars > 16000) maxChars = 16000;

            Bitmap ocrBmp = null;
            try
            {
                IntPtr fgHwnd = ResolveTargetForegroundHwnd();
                CaptureViewport vp = ResolveCaptureViewportForWindow(fgHwnd);
                if (vp.Width <= 0 || vp.Height <= 0 || cancel.IsCancellationRequested)
                {
                    return "";
                }

                int srcX = vp.Left;
                int srcY = vp.Top;
                int srcW = vp.Width;
                int srcH = vp.Height;

                if (fgHwnd != IntPtr.Zero)
                {
                    bool isIconic = false;
                    try { isIconic = NativeMethods.IsIconic(fgHwnd); } catch { isIconic = false; }

                    NativeMethods.RECT winRect;
                    if (!isIconic && NativeMethods.GetWindowRect(fgHwnd, out winRect))
                    {
                        int ix1 = Math.Max(vp.Left, winRect.Left);
                        int iy1 = Math.Max(vp.Top, winRect.Top);
                        int ix2 = Math.Min(vp.Left + vp.Width, winRect.Right);
                        int iy2 = Math.Min(vp.Top + vp.Height, winRect.Bottom);
                        int iw = ix2 - ix1;
                        int ih = iy2 - iy1;
                        if (iw >= 160 && ih >= 120)
                        {
                            srcX = ix1;
                            srcY = iy1;
                            srcW = iw;
                            srcH = ih;
                        }
                    }
                }

                int targetW = srcW;
                int targetH = srcH;
                int maxW = OcrScaleMaxWidth;
                if (srcW > maxW)
                {
                    double scale = (double)maxW / (double)srcW;
                    targetW = maxW;
                    targetH = Math.Max(2, (int)Math.Round(srcH * scale));
                }

                ocrBmp = CaptureScreenRectBitmap(srcX, srcY, srcW, srcH, targetW, targetH);
                if (cancel.IsCancellationRequested)
                {
                    ocrBmp.Dispose();
                    ocrBmp = null;
                    return "";
                }

                int remainingMs = QuickOcrHardBudgetMs - (int)sw.ElapsedMilliseconds;
                if (remainingMs < 40)
                {
                    ocrBmp.Dispose();
                    ocrBmp = null;
                    return "";
                }

                string fgProc = (fgHwnd != IntPtr.Zero) ? GetProcessNameByHwndSafe(fgHwnd) : "";
                string fgTitle = (fgHwnd != IntPtr.Zero) ? GetWindowTitleSafe(fgHwnd) : "";
                bool preferEnglish = ChoosePreferEnglishOcr(fgProc, fgTitle);

                QuickOcrLinesGate gate = new QuickOcrLinesGate(cancel);
                Bitmap workerBmp = ocrBmp;
                ocrBmp = null; // Ownership transferred to worker thread on successful queue
                int internalBudgetMs = remainingMs > 70 ? (remainingMs - 30) : remainingMs;

                bool queued = false;
                try
                {
                    queued = ThreadPool.QueueUserWorkItem(delegate
                    {
                        List<string> workerLines = null;
                        try
                        {
                            if (!gate.Token.IsCancellationRequested)
                            {
                                workerLines = RecognizeBitmapReadableLinesOcrSafe(
                                    workerBmp,
                                    preferEnglish,
                                    internalBudgetMs,
                                    gate.Token);
                            }
                        }
                        catch
                        {
                            workerLines = null;
                        }
                        finally
                        {
                            try { workerBmp.Dispose(); } catch { }
                            gate.SignalWorkerDone(workerLines);
                        }
                    });
                }
                catch
                {
                    queued = false;
                }

                if (!queued)
                {
                    try { workerBmp.Dispose(); } catch { }
                    gate.ReleaseRef();
                    gate.ReleaseRef();
                    return "";
                }

                bool completed = gate.Wait(remainingMs, cancel);
                if (!completed)
                {
                    gate.CancelNonBlocking();
                    gate.ReleaseRef();
                    return "";
                }

                List<string> lines = gate.Lines;
                gate.ReleaseRef();

                if (cancel.IsCancellationRequested || lines == null || lines.Count == 0)
                {
                    return "";
                }

                StringBuilder sb = new StringBuilder(Math.Min(maxChars + 128, lines.Count * 48));
                for (int i = 0; i < lines.Count; i++)
                {
                    string ln = lines[i];
                    if (string.IsNullOrWhiteSpace(ln)) continue;
                    if (sb.Length > 0) sb.Append('\n');
                    sb.Append(ln.Trim());
                    if (sb.Length >= maxChars + 256) break;
                }

                if (sb.Length == 0)
                {
                    return "";
                }

                return SecurityPolicy.SanitizeExtractedScreenText(sb.ToString(), maxChars);
            }
            catch (Exception ex)
            {
                TrayLogger.Log("QUICK_OCR_ERR: " + ex.Message);
                return "";
            }
            finally
            {
                if (ocrBmp != null)
                {
                    try { ocrBmp.Dispose(); } catch { }
                }
            }
        }

        private static List<ParsedUiTextItem> ExtractParsedUiItems(
            string uiElements,
            List<UiMark> marks,
            out string fallbackFgHeader)
        {
            fallbackFgHeader = "";
            List<ParsedUiTextItem> items = new List<ParsedUiTextItem>(
                (marks != null ? marks.Count : 0) + 16);
            HashSet<string> seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (marks != null && marks.Count > 0)
            {
                for (int i = 0; i < marks.Count; i++)
                {
                    UiMark m = marks[i];
                    if (m == null || string.IsNullOrWhiteSpace(m.Label))
                    {
                        continue;
                    }

                    ParsedUiTextItem item = new ParsedUiTextItem();
                    item.Y1000 = m.Y1000;

                    if (string.Equals(m.Source, "OCR", StringComparison.OrdinalIgnoreCase))
                    {
                        string text = StripWrappingQuotes(m.Label.Trim());
                        item.Role = "OCR";
                        item.NameText = text;
                        item.ValueText = "";
                        item.RawText = text;
                        item.IsComposerRole = false;
                    }
                    else
                    {
                        string role;
                        string nameText;
                        string valueText;
                        ParseStructuredControlLabel(m.Label, out role, out nameText, out valueText);
                        item.Role = role;
                        item.NameText = nameText;
                        item.ValueText = valueText;
                        item.IsComposerRole = IsComposerInputRole(role, nameText, valueText);
                        item.RawText = BuildItemRawText(m.Label, nameText, valueText);
                    }

                    if (!string.IsNullOrWhiteSpace(item.RawText))
                    {
                        string key = BuildItemDedupKey(item);
                        if (seenKeys.Add(key))
                        {
                            items.Add(item);
                        }
                    }
                }
            }

            if (!string.IsNullOrEmpty(uiElements))
            {
                // Fast path: when marks already supplied every item and uiElements is the exact summary
                // generated from those marks ("FG: ... (UIA=..., marks=N)" or "FG: ... (N)"), extract
                // only the FG header without re-parsing and discarding all N duplicate anchor lines.
                if (marks != null && marks.Count > 0 && IsFormattedSummaryMirrorOfMarks(uiElements, marks.Count, out fallbackFgHeader))
                {
                    return items;
                }

                int pos = 0;
                int len = uiElements.Length;
                while (pos < len)
                {
                    int nl = uiElements.IndexOf('\n', pos);
                    int lineEnd = (nl >= 0) ? nl : len;
                    int s = pos;
                    int e = lineEnd;
                    if (e > s && uiElements[e - 1] == '\r')
                    {
                        e--;
                    }
                    while (s < e && char.IsWhiteSpace(uiElements[s])) s++;
                    while (e > s && char.IsWhiteSpace(uiElements[e - 1])) e--;

                    if (e > s)
                    {
                        if (StartsWithIgnoreCaseAt(uiElements, s, e, "FG:"))
                        {
                            if (fallbackFgHeader.Length == 0)
                            {
                                fallbackFgHeader = ExtractFgHeaderFromSummaryLine(uiElements.Substring(s, e - s));
                            }
                        }
                        else if (!IsUiSummaryMetaSlice(uiElements, s, e))
                        {
                            ParsedUiTextItem parsed;
                            if (TryParseUiElementsSlice(uiElements, s, e, out parsed))
                            {
                                string key = BuildItemDedupKey(parsed);
                                if (seenKeys.Add(key))
                                {
                                    items.Add(parsed);
                                }
                            }
                        }
                    }

                    if (nl < 0) break;
                    pos = nl + 1;
                }
            }

            return items;
        }

        private static bool StartsWithIgnoreCaseAt(string s, int start, int end, string prefix)
        {
            if (end - start < prefix.Length) return false;
            return string.Compare(s, start, prefix, 0, prefix.Length, StringComparison.OrdinalIgnoreCase) == 0;
        }

        private static bool IsUiSummaryMetaSlice(string s, int start, int end)
        {
            if (s[start] == '(')
            {
                if (StartsWithIgnoreCaseAt(s, start, end, "(no UIA") ||
                    StartsWithIgnoreCaseAt(s, start, end, "(no anchors") ||
                    StartsWithIgnoreCaseAt(s, start, end, "(no text detected"))
                {
                    return true;
                }
            }
            else if (StartsWithIgnoreCaseAt(s, start, end, "OCR [") &&
                     s.IndexOf("items,", start, end - start, StringComparison.OrdinalIgnoreCase) > 0)
            {
                return true;
            }
            return false;
        }

        private static bool TryParseUiElementsSlice(string src, int s, int e, out ParsedUiTextItem item)
        {
            item = new ParsedUiTextItem();
            int y1000 = 0;

            // Strip optional [#N], [N], or #N prefix in-place without allocating intermediate substrings
            if (e - s > 3 && src[s] == '[' && src[s + 1] == '#')
            {
                int close = src.IndexOf(']', s + 2, Math.Min(10, e - s - 2));
                if (close > s + 2 && close + 1 < e)
                {
                    s = close + 1;
                    while (s < e && char.IsWhiteSpace(src[s])) s++;
                }
            }
            else if (e - s > 3 && src[s] == '[' && char.IsDigit(src[s + 1]))
            {
                int close = src.IndexOf(']', s + 1, Math.Min(7, e - s - 1));
                if (close > s + 1 && close + 1 < e)
                {
                    bool allDigits = true;
                    for (int k = s + 1; k < close; k++)
                    {
                        if (!char.IsDigit(src[k]))
                        {
                            allDigits = false;
                            break;
                        }
                    }
                    if (allDigits)
                    {
                        s = close + 1;
                        while (s < e && char.IsWhiteSpace(src[s])) s++;
                    }
                }
            }
            else if (e - s > 2 && src[s] == '#' && char.IsDigit(src[s + 1]))
            {
                int sp = src.IndexOf(' ', s + 1, Math.Min(8, e - s - 1));
                if (sp > s + 1 && sp + 1 < e)
                {
                    s = sp + 1;
                    while (s < e && char.IsWhiteSpace(src[s])) s++;
                }
            }

            // Strip optional [x,y] coordinate prefix and capture y1000 in-place
            if (e - s > 4 && src[s] == '[')
            {
                int close = src.IndexOf(']', s + 1, Math.Min(13, e - s - 1));
                if (close > s + 2)
                {
                    int comma = src.IndexOf(',', s + 1, close - s - 1);
                    if (comma > s + 1)
                    {
                        int parsedX;
                        int parsedY;
                        if (TryParseNonNegIntSlice(src, s + 1, comma, out parsedX) &&
                            TryParseNonNegIntSlice(src, comma + 1, close, out parsedY))
                        {
                            y1000 = parsedY;
                            s = close + 1;
                            while (s < e && char.IsWhiteSpace(src[s])) s++;
                        }
                    }
                }
            }

            if (s >= e)
            {
                return false;
            }

            item.Y1000 = y1000;

            if (StartsWithIgnoreCaseAt(src, s, e, "OCR ") ||
                StartsWithIgnoreCaseAt(src, s, e, "OCR:"))
            {
                s += 4;
                while (s < e && char.IsWhiteSpace(src[s])) s++;
                if (e - s >= 2 && ((src[s] == '"' && src[e - 1] == '"') || (src[s] == '\'' && src[e - 1] == '\'')))
                {
                    s++;
                    e--;
                    while (s < e && char.IsWhiteSpace(src[s])) s++;
                    while (e > s && char.IsWhiteSpace(src[e - 1])) e--;
                }
                if (s >= e) return false;
                string body = src.Substring(s, e - s);
                item.Role = "OCR";
                item.NameText = body;
                item.ValueText = "";
                item.RawText = body;
                item.IsComposerRole = false;
                return true;
            }

            bool explicitUia = false;
            if (StartsWithIgnoreCaseAt(src, s, e, "UIA ") ||
                StartsWithIgnoreCaseAt(src, s, e, "UIA:"))
            {
                s += 4;
                while (s < e && char.IsWhiteSpace(src[s])) s++;
                explicitUia = true;
            }

            if (s >= e) return false;

            string work = src.Substring(s, e - s);
            string role;
            string nameText;
            string valueText;
            ParseStructuredControlLabel(work, out role, out nameText, out valueText);

            if (explicitUia || !string.IsNullOrEmpty(role) || !string.IsNullOrEmpty(valueText))
            {
                item.Role = role;
                item.NameText = nameText;
                item.ValueText = valueText;
                item.IsComposerRole = IsComposerInputRole(role, nameText, valueText);
                item.RawText = BuildItemRawText(work, nameText, valueText);
                return !string.IsNullOrWhiteSpace(item.RawText);
            }

            string plain = StripWrappingQuotes(work);
            item.Role = "";
            item.NameText = plain;
            item.ValueText = "";
            item.RawText = plain;
            item.IsComposerRole = false;
            return plain.Length > 0;
        }

        private static bool TryParseNonNegIntSlice(string s, int start, int end, out int val)
        {
            val = 0;
            if (start >= end || end - start > 6) return false;
            int acc = 0;
            for (int i = start; i < end; i++)
            {
                char ch = s[i];
                if (ch < '0' || ch > '9') return false;
                acc = acc * 10 + (ch - '0');
            }
            val = acc;
            return true;
        }

        private static bool IsFormattedSummaryMirrorOfMarks(string uiElements, int markCount, out string fgHeader)
        {
            fgHeader = "";
            if (string.IsNullOrEmpty(uiElements) || markCount <= 0) return false;
            if (!uiElements.StartsWith("FG: ", StringComparison.Ordinal)) return false;

            int nl = uiElements.IndexOf('\n');
            int firstEnd = (nl >= 0) ? nl : uiElements.Length;
            if (firstEnd > 0 && uiElements[firstEnd - 1] == '\r') firstEnd--;
            if (firstEnd <= 4) return false;

            string firstLine = uiElements.Substring(0, firstEnd);
            string expectedFull = ", marks=" + markCount.ToString(CultureInfo.InvariantCulture) + ")";
            string expectedCompact = " (" + markCount.ToString(CultureInfo.InvariantCulture) + ")";
            string expectedCompactTrunc = "/" + markCount.ToString(CultureInfo.InvariantCulture) + ")";

            if (firstLine.EndsWith(expectedFull, StringComparison.Ordinal) ||
                firstLine.EndsWith(expectedCompact, StringComparison.Ordinal) ||
                firstLine.EndsWith(expectedCompactTrunc, StringComparison.Ordinal))
            {
                fgHeader = ExtractFgHeaderFromSummaryLine(firstLine);
                return true;
            }
            return false;
        }

        private static string ExtractFgHeaderFromSummaryLine(string fgLine)
        {
            string s = fgLine.Substring(3).Trim();
            int paren = s.IndexOf(" (UIA=", StringComparison.OrdinalIgnoreCase);
            if (paren < 0)
            {
                paren = s.LastIndexOf(" (", StringComparison.Ordinal);
            }
            if (paren > 0)
            {
                s = s.Substring(0, paren).Trim();
            }
            return s;
        }

        private static void ParseStructuredControlLabel(
            string raw,
            out string role,
            out string nameText,
            out string valueText)
        {
            role = "";
            nameText = "";
            valueText = "";

            if (string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            string work = raw.Trim();

            // 1. Check compact follow-up format: "Name" [Edit=val] or "Name" [Edit] or "Name" [=val]
            if (work.EndsWith("]", StringComparison.Ordinal))
            {
                int bracketIdx = work.LastIndexOf(" [", StringComparison.Ordinal);
                if (bracketIdx > 0)
                {
                    string tag = work.Substring(bracketIdx + 2, work.Length - bracketIdx - 3);
                    int eqIdx = tag.IndexOf('=');
                    string tagRole = (eqIdx >= 0) ? tag.Substring(0, eqIdx).Trim() : tag.Trim();
                    string tagVal = (eqIdx >= 0) ? tag.Substring(eqIdx + 1) : "";
                    if ((tagRole.Length == 0 && eqIdx == 0) || KnownUiControlRoles.Contains(tagRole))
                    {
                        role = tagRole.Length > 0 ? tagRole : "Input";
                        valueText = tagVal.Trim();
                        nameText = StripWrappingQuotes(work.Substring(0, bracketIdx).Trim());
                        return;
                    }
                }
            }

            // 2. Check full format suffix: (val=...)
            int valIdx = work.IndexOf(" (val=", StringComparison.Ordinal);
            if (valIdx >= 0)
            {
                int valStart = valIdx + 6;
                int valEnd = work.EndsWith(")", StringComparison.Ordinal) ? (work.Length - 1) : work.Length;
                if (valEnd > valStart)
                {
                    valueText = work.Substring(valStart, valEnd - valStart).Trim();
                }
                work = work.Substring(0, valIdx).Trim();
            }

            // 3. Check Role: value shorthand (e.g. "Composer: hello" / "Edit: hello")
            int colonIdx = work.IndexOf(':');
            if (colonIdx > 1 && colonIdx < 16)
            {
                string prefix = work.Substring(0, colonIdx).Trim();
                if (KnownUiControlRoles.Contains(prefix) && work.IndexOf('"') < 0)
                {
                    role = prefix;
                    valueText = work.Substring(colonIdx + 1).Trim();
                    nameText = "";
                    return;
                }
            }

            // 4. Check Role "Name" or Role
            int firstQuote = work.IndexOf('"');
            int lastQuote = (firstQuote >= 0) ? work.LastIndexOf('"') : -1;
            if (firstQuote > 0 && lastQuote > firstQuote)
            {
                string candidateRole = work.Substring(0, firstQuote).Trim();
                if (KnownUiControlRoles.Contains(candidateRole))
                {
                    role = candidateRole;
                    nameText = work.Substring(firstQuote + 1, lastQuote - firstQuote - 1).Trim();
                    return;
                }
            }

            if (KnownUiControlRoles.Contains(work))
            {
                role = work;
                nameText = "";
                return;
            }

            // Leading known role word followed by space and unquoted text
            int sp = work.IndexOf(' ');
            if (sp > 1)
            {
                string firstWord = work.Substring(0, sp);
                if (KnownUiControlRoles.Contains(firstWord))
                {
                    role = firstWord;
                    nameText = StripWrappingQuotes(work.Substring(sp + 1).Trim());
                    return;
                }
            }

            nameText = StripWrappingQuotes(work);
        }

        private static string BuildItemRawText(string originalLabel, string nameText, string valueText)
        {
            if (!string.IsNullOrEmpty(nameText) && !string.IsNullOrEmpty(valueText))
            {
                if (string.Equals(nameText, valueText, StringComparison.OrdinalIgnoreCase))
                {
                    return nameText;
                }
                return nameText + " " + valueText;
            }
            if (!string.IsNullOrEmpty(valueText)) return valueText;
            if (!string.IsNullOrEmpty(nameText)) return nameText;
            return StripWrappingQuotes((originalLabel ?? "").Trim());
        }

        private static string BuildItemDedupKey(ParsedUiTextItem item)
        {
            string raw = item.RawText ?? "";
            if (!item.IsComposerRole)
            {
                return NeedsWhitespaceCollapse(raw) ? CollapseSpacesOnly(raw) : raw;
            }
            string normRaw = NeedsWhitespaceCollapse(raw) ? CollapseSpacesOnly(raw) : raw;
            string val = item.ValueText ?? "";
            string normVal = NeedsWhitespaceCollapse(val) ? CollapseSpacesOnly(val) : val;
            return "C|" + (item.Role ?? "") + "|" + normRaw + "|" + normVal;
        }

        private static bool NeedsWhitespaceCollapse(string s)
        {
            int len = s.Length;
            if (len == 0) return false;
            if (char.IsWhiteSpace(s[0]) || char.IsWhiteSpace(s[len - 1])) return true;
            bool prevSpace = false;
            for (int i = 0; i < len; i++)
            {
                char ch = s[i];
                if (ch == ' ')
                {
                    if (prevSpace) return true;
                    prevSpace = true;
                }
                else if (ch <= 32 || char.IsWhiteSpace(ch))
                {
                    return true;
                }
                else
                {
                    prevSpace = false;
                }
            }
            return false;
        }

        private static string CollapseSpacesOnly(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            char[] buf = new char[text.Length];
            int w = 0;
            bool prevSpace = false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (char.IsWhiteSpace(ch))
                {
                    if (w == 0 || prevSpace) continue;
                    prevSpace = true;
                    buf[w++] = ' ';
                }
                else
                {
                    prevSpace = false;
                    buf[w++] = ch;
                }
            }
            if (w > 0 && buf[w - 1] == ' ') w--;
            return new string(buf, 0, w);
        }

        private static bool IsExplicitEditRole(string role)
        {
            if (string.IsNullOrEmpty(role)) return false;
            return string.Equals(role, "Edit", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(role, "TextBox", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(role, "RichEdit", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(role, "Input", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(role, "Composer", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsComposerInputRole(string role, string nameText, string valueText)
        {
            if (IsExplicitEditRole(role))
            {
                return true;
            }
            if (string.Equals(role, "Document", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(valueText))
                {
                    return true;
                }
                string lowName = CollapseLowerTrim(nameText);
                if (lowName.IndexOf("message", StringComparison.Ordinal) >= 0 ||
                    lowName.IndexOf("chat", StringComparison.Ordinal) >= 0 ||
                    lowName.IndexOf("prompt", StringComparison.Ordinal) >= 0 ||
                    lowName.IndexOf("composer", StringComparison.Ordinal) >= 0 ||
                    lowName.IndexOf("input", StringComparison.Ordinal) >= 0 ||
                    lowName.IndexOf("ask ", StringComparison.Ordinal) >= 0 ||
                    lowName.IndexOf("сообщен", StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool DetectAiChatOrIdeApp(string foregroundInfo)
        {
            if (string.IsNullOrWhiteSpace(foregroundInfo))
            {
                return false;
            }

            string procPart = foregroundInfo;
            string titlePart = foregroundInfo;
            int pipe = foregroundInfo.IndexOf('|');
            if (pipe >= 0)
            {
                procPart = foregroundInfo.Substring(0, pipe).Trim();
                titlePart = (pipe + 1 < foregroundInfo.Length) ? foregroundInfo.Substring(pipe + 1).Trim() : "";
            }

            string procOrig, procLatin, procCyr;
            bool procHasLatin, procHasCyr;
            NormalizeTextVariants(procPart, out procOrig, out procLatin, out procCyr, out procHasLatin, out procHasCyr);
            if (procHasLatin)
            {
                if (procLatin.EndsWith(".exe", StringComparison.Ordinal))
                {
                    procLatin = procLatin.Substring(0, procLatin.Length - 4).Trim();
                }

                for (int i = 0; i < AiChatExactProcNames.Length; i++)
                {
                    if (string.Equals(procLatin, AiChatExactProcNames[i], StringComparison.Ordinal))
                    {
                        return true;
                    }
                }

                for (int i = 0; i < AiChatProcSubstrings.Length; i++)
                {
                    if (ContainsWordToken(procLatin, AiChatProcSubstrings[i], true))
                    {
                        return true;
                    }
                }
                if (ContainsWordToken(procLatin, "cursor", false))
                {
                    return true;
                }
            }

            string titleOrig, titleLatin, titleCyr;
            bool titleHasLatin, titleHasCyr;
            NormalizeTextVariants(titlePart, out titleOrig, out titleLatin, out titleCyr, out titleHasLatin, out titleHasCyr);
            if (titleHasLatin)
            {
                for (int i = 0; i < AiChatTitleKeywords.Length; i++)
                {
                    if (ContainsWordToken(titleLatin, AiChatTitleKeywords[i], false))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool TryMatchQueuedMessages(
            string normOrig,
            string normLatin,
            string normCyr,
            bool hasLatin,
            bool hasCyr,
            out int parsedCount)
        {
            parsedCount = 0;

            bool maybeLatinQueue = hasLatin &&
                (normLatin.IndexOf("queu", StringComparison.Ordinal) >= 0 ||
                 normLatin.IndexOf("pend", StringComparison.Ordinal) >= 0);
            bool maybeCyrQueue = hasCyr &&
                normCyr.IndexOf("очеред", StringComparison.Ordinal) >= 0;

            if (!maybeLatinQueue && !maybeCyrQueue)
            {
                return false;
            }

            if (maybeLatinQueue)
            {
                for (int i = 0; i < QueuedPhrasesLatin.Length; i++)
                {
                    string phrase = QueuedPhrasesLatin[i];
                    int searchFrom = 0;
                    int matchIdx;
                    while (TryFindWordTokenFrom(normLatin, phrase, searchFrom, false, out matchIdx))
                    {
                        searchFrom = matchIdx + phrase.Length;
                        if (IsLocallyNegatedQueueMatch(normLatin, matchIdx, false))
                        {
                            continue;
                        }

                        int adjNum;
                        int numStatus = ExtractAdjacentCountStatus(normLatin, matchIdx, phrase.Length, out adjNum);
                        if (numStatus < 0)
                        {
                            // Explicit 0 or out-of-range number (e.g. "Queued Messages 2026" or "Queued Messages 0")
                            continue;
                        }
                        parsedCount = (numStatus > 0) ? adjNum : 1;
                        return true;
                    }
                }

                // OCR-resilient fallback: standalone "queued" + valid adjacent count [1..99] OR non-negated "queued" + "waiting"
                int qSearchFrom = 0;
                int qIdx;
                while (TryFindWordTokenFrom(normLatin, "queued", qSearchFrom, false, out qIdx))
                {
                    qSearchFrom = qIdx + 6;
                    if (IsLocallyNegatedQueueMatch(normLatin, qIdx, false))
                    {
                        continue;
                    }

                    int adjNum;
                    int numStatus = ExtractAdjacentCountStatus(normLatin, qIdx, 6, out adjNum);
                    if (numStatus < 0)
                    {
                        continue;
                    }
                    if (numStatus > 0)
                    {
                        parsedCount = adjNum;
                        return true;
                    }
                    if (ContainsWordToken(normLatin, "waiting", false) || ContainsWordToken(normOrig, "waiting", false))
                    {
                        parsedCount = 1;
                        return true;
                    }
                }
            }

            if (maybeCyrQueue)
            {
                for (int i = 0; i < QueuedPhrasesCyr.Length; i++)
                {
                    string phrase = QueuedPhrasesCyr[i];
                    int searchFrom = 0;
                    int matchIdx;
                    while (TryFindWordTokenFrom(normCyr, phrase, searchFrom, false, out matchIdx))
                    {
                        searchFrom = matchIdx + phrase.Length;
                        if (IsLocallyNegatedQueueMatch(normCyr, matchIdx, true))
                        {
                            continue;
                        }

                        int adjNum;
                        int numStatus = ExtractAdjacentCountStatus(normCyr, matchIdx, phrase.Length, out adjNum);
                        if (numStatus < 0)
                        {
                            continue;
                        }
                        parsedCount = (numStatus > 0) ? adjNum : 1;
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsLocallyNegatedQueueMatch(string text, int matchIdx, bool isCyrillic)
        {
            if (string.IsNullOrEmpty(text) || matchIdx <= 0)
            {
                return false;
            }

            // Scan backward up to 24 chars within the same clause (stopping at clause separators)
            int windowStart = Math.Max(0, matchIdx - 24);
            for (int i = matchIdx - 1; i >= windowStart; i--)
            {
                char ch = text[i];
                if (ch == '|' || ch == ';' || ch == ',' || ch == '.' || ch == '!' || ch == '?' || ch == '\n')
                {
                    windowStart = i + 1;
                    break;
                }
            }

            if (windowStart >= matchIdx)
            {
                return false;
            }

            string prefix = text.Substring(windowStart, matchIdx - windowStart).Trim();
            if (prefix.Length == 0)
            {
                return false;
            }

            if (!isCyrillic)
            {
                return ContainsWordToken(prefix, "no", false) ||
                       ContainsWordToken(prefix, "zero", false) ||
                       ContainsWordToken(prefix, "not", false);
            }

            return ContainsWordToken(prefix, "нет", false) ||
                   ContainsWordToken(prefix, "ноль", false) ||
                   ContainsWordToken(prefix, "без", false);
        }

        private static bool MatchesBusyGeneratingCue(
            string normOrig,
            string normLatin,
            string normCyr,
            bool hasLatin,
            bool hasCyr,
            string role,
            int y1000,
            bool isAiApp)
        {
            bool maybeLatinBusy = hasLatin &&
                (normLatin.IndexOf("ing", StringComparison.Ordinal) >= 0 ||
                 normLatin.IndexOf("subagent", StringComparison.Ordinal) >= 0 ||
                 normLatin.IndexOf("stop", StringComparison.Ordinal) >= 0 ||
                 normLatin.IndexOf("cancel", StringComparison.Ordinal) >= 0);

            if (maybeLatinBusy)
            {
                // Explicit real-telemetry Cyrillic OCR homoglyph ("Waiting оп 2 subagents")
                if (hasCyr && ContainsWordToken(normOrig, "waiting оп", false))
                {
                    return true;
                }

                for (int i = 0; i < BusyStrongPhrasesLatin.Length; i++)
                {
                    if (ContainsWordToken(normLatin, BusyStrongPhrasesLatin[i], false))
                    {
                        return true;
                    }
                }

                if (ContainsWordToken(normLatin, "subagent", true))
                {
                    return true;
                }
            }

            bool maybeCyrBusy = hasCyr &&
                (normCyr.IndexOf("субагент", StringComparison.Ordinal) >= 0 ||
                 normCyr.IndexOf("генерир", StringComparison.Ordinal) >= 0 ||
                 normCyr.IndexOf("генерац", StringComparison.Ordinal) >= 0 ||
                 normCyr.IndexOf("выполня", StringComparison.Ordinal) >= 0 ||
                 normCyr.IndexOf("обработ", StringComparison.Ordinal) >= 0 ||
                 normCyr.IndexOf("останов", StringComparison.Ordinal) >= 0 ||
                 normCyr.IndexOf("думает", StringComparison.Ordinal) >= 0);

            if (maybeCyrBusy)
            {
                for (int i = 0; i < BusyStrongPhrasesCyr.Length; i++)
                {
                    if (ContainsWordToken(normCyr, BusyStrongPhrasesCyr[i], false))
                    {
                        return true;
                    }
                }

                if (ContainsWordToken(normCyr, "субагент", true) ||
                    ContainsWordToken(normCyr, "генерирует", true))
                {
                    return true;
                }
            }

            if (maybeLatinBusy || maybeCyrBusy)
            {
                // Conversational transcript lines ("User: ...", "Assistant: ...") should not trigger on casual verbs
                bool isConversationalPrefixed =
                    (hasLatin && (normLatin.StartsWith("assistant:", StringComparison.Ordinal) ||
                                  normLatin.StartsWith("user:", StringComparison.Ordinal))) ||
                    (hasCyr && (normCyr.StartsWith("ассистент:", StringComparison.Ordinal) ||
                                normCyr.StartsWith("пользователь:", StringComparison.Ordinal)));

                if (!isConversationalPrefixed)
                {
                    if (maybeLatinBusy)
                    {
                        for (int i = 0; i < BusyShortBannerWordsLatin.Length; i++)
                        {
                            string word = BusyShortBannerWordsLatin[i];
                            int matchIdx;
                            if (TryFindWordToken(normLatin, word, false, out matchIdx))
                            {
                                if (normLatin.Length <= 80 || HasEllipsisAfterMatch(normLatin, matchIdx + word.Length))
                                {
                                    return true;
                                }
                            }
                        }
                    }

                    if (maybeCyrBusy)
                    {
                        int thinkCyrIdx;
                        if (TryFindWordToken(normCyr, "думает", false, out thinkCyrIdx))
                        {
                            if (normCyr.Length <= 64 || HasEllipsisAfterMatch(normCyr, thinkCyrIdx + 6))
                            {
                                return true;
                            }
                        }
                    }
                }

                if (isAiApp &&
                    y1000 >= 150 &&
                    string.Equals(role, "Button", StringComparison.OrdinalIgnoreCase))
                {
                    if ((maybeLatinBusy && string.Equals(normLatin, "stop", StringComparison.Ordinal)) ||
                        (maybeCyrBusy && string.Equals(normCyr, "остановить", StringComparison.Ordinal)))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsComposerUnsubmittedDraft(ParsedUiTextItem item, out string draftSnippet)
        {
            draftSnippet = "";
            if (!item.IsComposerRole)
            {
                return false;
            }

            // Exclude top-chrome browser address / search bars
            if (item.Y1000 > 0 && item.Y1000 < 160)
            {
                return false;
            }

            if (!string.IsNullOrEmpty(item.NameText))
            {
                string nameOrig, nameLatin, nameCyr;
                bool nameHasLatin, nameHasCyr;
                NormalizeTextVariants(item.NameText, out nameOrig, out nameLatin, out nameCyr, out nameHasLatin, out nameHasCyr);
                if ((nameHasLatin &&
                     (nameLatin.IndexOf("address", StringComparison.Ordinal) >= 0 ||
                      nameLatin.IndexOf("search bar", StringComparison.Ordinal) >= 0 ||
                      nameLatin.IndexOf("url", StringComparison.Ordinal) >= 0 ||
                      string.Equals(nameLatin, "search", StringComparison.Ordinal) ||
                      string.Equals(nameLatin, "find", StringComparison.Ordinal) ||
                      string.Equals(nameLatin, "filter", StringComparison.Ordinal))) ||
                    (nameHasCyr &&
                     (nameCyr.IndexOf("адрес", StringComparison.Ordinal) >= 0 ||
                      nameCyr.IndexOf("строка поиска", StringComparison.Ordinal) >= 0 ||
                      string.Equals(nameCyr, "поиск", StringComparison.Ordinal) ||
                      string.Equals(nameCyr, "найти", StringComparison.Ordinal) ||
                      string.Equals(nameCyr, "фильтр", StringComparison.Ordinal))))
                {
                    return false;
                }
            }

            string candidate;
            if (!string.IsNullOrEmpty(item.ValueText))
            {
                candidate = item.ValueText.Trim();
            }
            else if (IsExplicitEditRole(item.Role))
            {
                candidate = (item.NameText ?? "").Trim();
            }
            else
            {
                return false;
            }

            candidate = candidate.Trim(DraftTrimChars);
            if (candidate.Length < 2 || !ContainsLetterOrDigit(candidate))
            {
                return false;
            }

            string candOrig, candLatin, candCyr;
            bool candHasLatin, candHasCyr;
            NormalizeTextVariants(candidate, out candOrig, out candLatin, out candCyr, out candHasLatin, out candHasCyr);

            if (candHasLatin &&
                (candLatin.StartsWith("http://", StringComparison.Ordinal) ||
                 candLatin.StartsWith("https://", StringComparison.Ordinal) ||
                 candLatin.StartsWith("www.", StringComparison.Ordinal) ||
                 candLatin.StartsWith("file://", StringComparison.Ordinal) ||
                 candLatin.StartsWith("chrome://", StringComparison.Ordinal)))
            {
                return false;
            }

            if (IsKnownComposerPlaceholderOrGenericLabel(candOrig, candLatin, candCyr, candHasLatin, candHasCyr))
            {
                return false;
            }

            draftSnippet = "draft:" + candidate;
            return true;
        }

        private static bool IsKnownComposerPlaceholderOrGenericLabel(
            string normOrig,
            string normLatin,
            string normCyr,
            bool hasLatin,
            bool hasCyr)
        {
            if (normOrig.Length <= 96)
            {
                if (hasLatin &&
                    (normLatin.IndexOf("ask", StringComparison.Ordinal) >= 0 ||
                     normLatin.IndexOf("message", StringComparison.Ordinal) >= 0 ||
                     normLatin.IndexOf("prompt", StringComparison.Ordinal) >= 0 ||
                     normLatin.IndexOf("help", StringComparison.Ordinal) >= 0 ||
                     normLatin.IndexOf("follow-up", StringComparison.Ordinal) >= 0 ||
                     normLatin.IndexOf("reply", StringComparison.Ordinal) >= 0 ||
                     normLatin.IndexOf('@') >= 0 ||
                     normLatin.IndexOf("/ for", StringComparison.Ordinal) >= 0))
                {
                    for (int i = 0; i < ComposerPlaceholderSubstringsLatin.Length; i++)
                    {
                        if (normLatin.IndexOf(ComposerPlaceholderSubstringsLatin[i], StringComparison.Ordinal) >= 0)
                        {
                            return true;
                        }
                    }
                }

                if (hasCyr &&
                    (normCyr.IndexOf("сообщен", StringComparison.Ordinal) >= 0 ||
                     normCyr.IndexOf("введ", StringComparison.Ordinal) >= 0 ||
                     normCyr.IndexOf("ввест", StringComparison.Ordinal) >= 0 ||
                     normCyr.IndexOf("спрос", StringComparison.Ordinal) >= 0 ||
                     normCyr.IndexOf("задай", StringComparison.Ordinal) >= 0 ||
                     normCyr.IndexOf("помоч", StringComparison.Ordinal) >= 0))
                {
                    for (int i = 0; i < ComposerPlaceholderSubstringsCyr.Length; i++)
                    {
                        if (normCyr.IndexOf(ComposerPlaceholderSubstringsCyr[i], StringComparison.Ordinal) >= 0)
                        {
                            return true;
                        }
                    }
                }
            }

            if (normOrig.Length <= 24)
            {
                string trimmedOrig = normOrig.TrimEnd(PlaceholderTrimEndChars);
                if (ComposerGenericEmptyLabels.Contains(trimmedOrig))
                {
                    return true;
                }
                if (hasLatin && !ReferenceEquals(normLatin, normOrig))
                {
                    string trimmedLatin = normLatin.TrimEnd(PlaceholderTrimEndChars);
                    if (ComposerGenericEmptyLabels.Contains(trimmedLatin))
                    {
                        return true;
                    }
                }
                if (hasCyr && !ReferenceEquals(normCyr, normOrig))
                {
                    string trimmedCyr = normCyr.TrimEnd(PlaceholderTrimEndChars);
                    if (ComposerGenericEmptyLabels.Contains(trimmedCyr))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsExplicitAuthForegroundModal(
            string fgOrig,
            string fgLatin,
            string fgCyr,
            bool fgHasLatin,
            bool fgHasCyr,
            bool isAiChatOrIdeApp)
        {
            if (string.IsNullOrEmpty(fgOrig))
            {
                return false;
            }

            if (fgHasLatin)
            {
                for (int i = 0; i < ExplicitAuthModalStrictMarkersLatin.Length; i++)
                {
                    if (ContainsWordToken(fgLatin, ExplicitAuthModalStrictMarkersLatin[i], false))
                    {
                        return true;
                    }
                }
                if (!isAiChatOrIdeApp)
                {
                    for (int i = 0; i < ExplicitAuthModalBrowserMarkersLatin.Length; i++)
                    {
                        if (ContainsWordToken(fgLatin, ExplicitAuthModalBrowserMarkersLatin[i], false))
                        {
                            return true;
                        }
                    }
                }
            }

            if (fgHasCyr)
            {
                for (int i = 0; i < ExplicitAuthModalStrictMarkersCyr.Length; i++)
                {
                    if (ContainsWordToken(fgCyr, ExplicitAuthModalStrictMarkersCyr[i], false))
                    {
                        return true;
                    }
                }
                if (!isAiChatOrIdeApp)
                {
                    for (int i = 0; i < ExplicitAuthModalBrowserMarkersCyr.Length; i++)
                    {
                        if (ContainsWordToken(fgCyr, ExplicitAuthModalBrowserMarkersCyr[i], false))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static bool MatchesAuthOrCheckpointCue(
            string normOrig,
            string normLatin,
            string normCyr,
            bool hasLatin,
            bool hasCyr,
            bool allowWeakAuthTokens)
        {
            if (normOrig.Length < 3)
            {
                return false;
            }

            if (hasLatin)
            {
                bool maybeLatinAuth =
                    normLatin.IndexOf("verif", StringComparison.Ordinal) >= 0 ||
                    normLatin.IndexOf("step", StringComparison.Ordinal) >= 0 ||
                    normLatin.IndexOf("factor", StringComparison.Ordinal) >= 0 ||
                    normLatin.IndexOf("phone", StringComparison.Ordinal) >= 0 ||
                    normLatin.IndexOf("code", StringComparison.Ordinal) >= 0 ||
                    normLatin.IndexOf("authenticat", StringComparison.Ordinal) >= 0 ||
                    normLatin.IndexOf("sign", StringComparison.Ordinal) >= 0 ||
                    normLatin.IndexOf("login", StringComparison.Ordinal) >= 0 ||
                    normLatin.IndexOf("robot", StringComparison.Ordinal) >= 0 ||
                    normLatin.IndexOf("human", StringComparison.Ordinal) >= 0 ||
                    normLatin.IndexOf("security", StringComparison.Ordinal) >= 0 ||
                    normLatin.IndexOf("password", StringComparison.Ordinal) >= 0 ||
                    normLatin.IndexOf(" app", StringComparison.Ordinal) >= 0 ||
                    (allowWeakAuthTokens &&
                     (normLatin.IndexOf("2fa", StringComparison.Ordinal) >= 0 ||
                      normLatin.IndexOf("passkey", StringComparison.Ordinal) >= 0 ||
                      normLatin.IndexOf("captcha", StringComparison.Ordinal) >= 0));

                if (maybeLatinAuth)
                {
                    for (int i = 0; i < AuthCheckpointStrongPhrasesLatin.Length; i++)
                    {
                        if (ContainsWordToken(normLatin, AuthCheckpointStrongPhrasesLatin[i], false))
                        {
                            return true;
                        }
                    }

                    if (allowWeakAuthTokens)
                    {
                        for (int i = 0; i < AuthCheckpointWeakPhrasesLatin.Length; i++)
                        {
                            if (ContainsWordToken(normLatin, AuthCheckpointWeakPhrasesLatin[i], false))
                            {
                                return true;
                            }
                        }
                    }
                }
            }

            if (hasCyr)
            {
                bool maybeCyrAuth =
                    normCyr.IndexOf("аутентифик", StringComparison.Ordinal) >= 0 ||
                    normCyr.IndexOf("подтверд", StringComparison.Ordinal) >= 0 ||
                    normCyr.IndexOf("провер", StringComparison.Ordinal) >= 0 ||
                    normCyr.IndexOf("телефон", StringComparison.Ordinal) >= 0 ||
                    normCyr.IndexOf("код", StringComparison.Ordinal) >= 0 ||
                    normCyr.IndexOf("робот", StringComparison.Ordinal) >= 0 ||
                    normCyr.IndexOf("ключ", StringComparison.Ordinal) >= 0 ||
                    normCyr.IndexOf("парол", StringComparison.Ordinal) >= 0 ||
                    (allowWeakAuthTokens &&
                     (normCyr.IndexOf("капч", StringComparison.Ordinal) >= 0 ||
                      normOrig.IndexOf("2фа", StringComparison.Ordinal) >= 0));

                if (maybeCyrAuth)
                {
                    for (int i = 0; i < AuthCheckpointStrongPhrasesCyr.Length; i++)
                    {
                        if (ContainsWordToken(normCyr, AuthCheckpointStrongPhrasesCyr[i], false))
                        {
                            return true;
                        }
                    }

                    if (allowWeakAuthTokens)
                    {
                        for (int i = 0; i < AuthCheckpointWeakPhrasesCyr.Length; i++)
                        {
                            string weakCyr = AuthCheckpointWeakPhrasesCyr[i];
                            if (ContainsWordToken(normCyr, weakCyr, false) ||
                                ContainsWordToken(normOrig, weakCyr, false))
                            {
                                return true;
                            }
                        }
                    }
                }
            }

            return false;
        }

        private static bool ShouldExcludeFromTranscriptTail(
            ParsedUiTextItem item,
            string normOrig,
            string normLatin,
            string normCyr,
            bool hasLatin,
            bool hasCyr,
            bool matchedQueued,
            bool matchedBusy)
        {
            if (normOrig.Length < 2 || !ContainsLetterOrDigit(normOrig))
            {
                return true;
            }

            // Exclude composer inputs (unsubmitted drafts are not committed transcript)
            if (item.IsComposerRole)
            {
                return true;
            }

            // Exclude Windows taskbar zone
            if (item.Y1000 >= 955)
            {
                return true;
            }

            // Exclude window chrome controls
            if (IsWindowChromeControl("", item.NameText))
            {
                return true;
            }

            // Exclude pure clocks, dates, relative timestamps, percentages, tray tokens
            if (normOrig.Length <= 16 &&
                (ChromeExactTokens.Contains(normOrig) ||
                 (!ReferenceEquals(normLatin, normOrig) && ChromeExactTokens.Contains(normLatin))))
            {
                return true;
            }
            if (IsPureClockDateOrTimestamp(normOrig, normLatin))
            {
                return true;
            }

            // Exclude known composer placeholders
            if (IsKnownComposerPlaceholderOrGenericLabel(normOrig, normLatin, normCyr, hasLatin, hasCyr))
            {
                return true;
            }

            // Exclude queued message banners
            if (matchedQueued && normOrig.Length <= 100)
            {
                return true;
            }

            // Exclude short transient busy/status banners
            if (matchedBusy && normOrig.Length <= 64)
            {
                return true;
            }

            return false;
        }

        private static bool IsPureClockDateOrTimestamp(string normOrig, string normLatin)
        {
            int len = normLatin.Length;
            if (len == 0 || len > 28)
            {
                return false;
            }

            // Pure digits + clock/date punctuation (e.g. "11:51", "11:51:47", "28.12.2026", "11:51 28.12.2026", "100%")
            bool hasDigit = false;
            bool allClockChars = true;
            for (int i = 0; i < len; i++)
            {
                char ch = normLatin[i];
                if (ch >= '0' && ch <= '9')
                {
                    hasDigit = true;
                }
                else if (ch != ':' && ch != '.' && ch != '/' && ch != '-' && ch != ' ' && ch != '%')
                {
                    allClockChars = false;
                    break;
                }
            }
            if (hasDigit && allClockChars)
            {
                return true;
            }

            // Clock with AM/PM (e.g. "11:51 am", "9:05 pm")
            if ((normLatin.EndsWith(" am", StringComparison.Ordinal) ||
                 normLatin.EndsWith(" pm", StringComparison.Ordinal)) &&
                normLatin.IndexOf(':') > 0 &&
                len <= 12)
            {
                return true;
            }

            // Short duration or relative timestamp (e.g. "5s", "12s", "2m ago", "1 min ago", "1 мин назад")
            if (hasDigit && len <= 18)
            {
                if (normLatin.EndsWith(" ago", StringComparison.Ordinal) ||
                    normOrig.EndsWith(" назад", StringComparison.Ordinal))
                {
                    return true;
                }

                // Exact "<digits>s" / "<digits>m" / "<digits>h" / "<digits>ms"
                int dEnd = 0;
                while (dEnd < len && normLatin[dEnd] >= '0' && normLatin[dEnd] <= '9')
                {
                    dEnd++;
                }
                if (dEnd > 0 && dEnd < len)
                {
                    string unit = normLatin.Substring(dEnd).Trim();
                    if (string.Equals(unit, "s", StringComparison.Ordinal) ||
                        string.Equals(unit, "ms", StringComparison.Ordinal) ||
                        string.Equals(unit, "m", StringComparison.Ordinal) ||
                        string.Equals(unit, "h", StringComparison.Ordinal) ||
                        string.Equals(unit, "sec", StringComparison.Ordinal) ||
                        string.Equals(unit, "min", StringComparison.Ordinal) ||
                        string.Equals(unit, "сек", StringComparison.Ordinal) ||
                        string.Equals(unit, "мин", StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static string ComputeTranscriptTailHash16(List<string> lines)
        {
            if (lines == null || lines.Count == 0)
            {
                return "";
            }

            int start = lines.Count > UiSignalsMaxTailLines ? (lines.Count - UiSignalsMaxTailLines) : 0;
            StringBuilder sb = new StringBuilder(256);
            for (int i = start; i < lines.Count; i++)
            {
                if (i > start) sb.Append('\n');
                sb.Append(lines[i]);
            }

            byte[] payload = Encoding.UTF8.GetBytes(sb.ToString());
            byte[] hash;
            using (SHA256 sha = SHA256.Create())
            {
                hash = sha.ComputeHash(payload);
            }

            const string Hex = "0123456789abcdef";
            char[] chars = new char[16];
            for (int i = 0; i < 8; i++)
            {
                byte b = hash[i];
                chars[i * 2] = Hex[(b >> 4) & 0x0F];
                chars[i * 2 + 1] = Hex[b & 0x0F];
            }
            return new string(chars);
        }

        private static string FormatUiStateSignalsSummaryLine(UiStateSignals s)
        {
            StringBuilder sb = new StringBuilder(260);
            sb.Append("ai_app=");
            sb.Append(s.IsAiChatOrIdeApp ? "true" : "false");
            sb.Append(" queued=");
            sb.Append(s.HasQueuedMessages ? "true" : "false");
            if (s.HasQueuedMessages)
            {
                sb.Append(" count=");
                sb.Append(s.QueuedMessageCount.ToString(CultureInfo.InvariantCulture));
            }
            sb.Append(" busy=");
            sb.Append(s.IsAgentBusyGenerating ? "true" : "false");
            sb.Append(" draft=");
            sb.Append(s.HasUnsubmittedDraft ? "true" : "false");
            sb.Append(" auth=");
            sb.Append(s.HasAuthOrCheckpointPrompt ? "true" : "false");
            if (!string.IsNullOrEmpty(s.ChatTranscriptTailHash))
            {
                sb.Append(" tail=");
                sb.Append(s.ChatTranscriptTailHash);
            }

            if (s.MatchedEvidence != null && s.MatchedEvidence.Count > 0)
            {
                int remaining = UiSignalsMaxSummaryChars - sb.Length;
                if (remaining >= 14)
                {
                    sb.Append(" ev=[");
                    int added = 0;
                    for (int i = 0; i < s.MatchedEvidence.Count; i++)
                    {
                        string ev = s.MatchedEvidence[i];
                        if (string.IsNullOrEmpty(ev)) continue;
                        int avail = UiSignalsMaxSummaryChars - sb.Length - 2; // reserve "]"
                        if (added > 0) avail -= 2; // reserve "; "
                        if (avail < 8) break;

                        if (added > 0) sb.Append("; ");
                        if (ev.Length > avail)
                        {
                            sb.Append(ev, 0, avail - 1);
                            sb.Append('~');
                        }
                        else
                        {
                            sb.Append(ev);
                        }
                        added++;
                    }
                    sb.Append(']');
                }
            }

            string res = sb.ToString();
            if (res.Length > UiSignalsMaxSummaryChars)
            {
                res = res.Substring(0, UiSignalsMaxSummaryChars - 1).TrimEnd() + "~";
            }
            return res;
        }

        private static void AddEvidenceSnippet(List<string> evidence, string rawSnippet)
        {
            if (evidence == null || evidence.Count >= UiSignalsMaxEvidence || string.IsNullOrWhiteSpace(rawSnippet))
            {
                return;
            }

            string scrubbed = SecurityPolicy.ScrubSecretsForLog(rawSnippet);
            string clean = SanitizeInline(scrubbed, 64);
            if (string.IsNullOrEmpty(clean))
            {
                return;
            }

            for (int i = 0; i < evidence.Count; i++)
            {
                if (string.Equals(evidence[i], clean, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            evidence.Add(clean);
        }

        private static void NormalizeTextVariants(
            string text,
            out string normOrig,
            out string normLatin,
            out string normCyr,
            out bool hasLatin,
            out bool hasCyr)
        {
            hasLatin = false;
            hasCyr = false;
            if (string.IsNullOrEmpty(text))
            {
                normOrig = "";
                normLatin = "";
                normCyr = "";
                return;
            }

            int len = text.Length;
            char[] origBuf;
            if (len <= MaxCachedNormBufChars)
            {
                origBuf = _threadNormBuf;
                if (origBuf == null || origBuf.Length < len)
                {
                    origBuf = new char[Math.Min(MaxCachedNormBufChars, Math.Max(256, len))];
                    _threadNormBuf = origBuf;
                }
            }
            else
            {
                origBuf = new char[len];
            }
            int w = 0;
            bool prevSpace = false;
            bool hasFoldableCyr = false;
            bool hasFoldableLat = false;

            for (int i = 0; i < len; i++)
            {
                char ch = text[i];
                if (ch == '\r' || ch == '\n' || ch == '\t' || ch == '\u00A0' || ch == '\u202F')
                {
                    ch = ' ';
                }
                else if (ch < 32)
                {
                    continue;
                }
                else if (ch == '\u2019' || ch == '\u2018' || ch == '`')
                {
                    ch = '\'';
                }
                else if (ch == '\u2013' || ch == '\u2014' || ch == '\u2212')
                {
                    ch = '-';
                }

                if (ch == ' ')
                {
                    if (w == 0 || prevSpace) continue;
                    prevSpace = true;
                    origBuf[w++] = ' ';
                    continue;
                }

                prevSpace = false;
                char low = (ch >= 'A' && ch <= 'Z') ? (char)(ch + 32) : char.ToLowerInvariant(ch);
                if (low == 'ё') low = 'е';

                if (low >= 'a' && low <= 'z')
                {
                    hasLatin = true;
                    if (!hasFoldableLat && FoldLatinHomoglyphToCyrillic(low) != low)
                    {
                        hasFoldableLat = true;
                    }
                }
                else if (low >= '\u0400' && low <= '\u04FF')
                {
                    hasCyr = true;
                    if (!hasFoldableCyr && FoldCyrillicHomoglyphToLatin(low) != low)
                    {
                        hasFoldableCyr = true;
                    }
                }

                origBuf[w++] = low;
            }

            if (w > 0 && origBuf[w - 1] == ' ')
            {
                w--;
            }

            if (w == 0)
            {
                normOrig = "";
                normLatin = "";
                normCyr = "";
                hasLatin = false;
                hasCyr = false;
                return;
            }

            normOrig = new string(origBuf, 0, w);

            if (hasLatin && hasFoldableCyr)
            {
                char[] latBuf;
                if (w <= MaxCachedNormBufChars)
                {
                    latBuf = _threadFoldBuf;
                    if (latBuf == null || latBuf.Length < w)
                    {
                        latBuf = new char[Math.Min(MaxCachedNormBufChars, Math.Max(256, w))];
                        _threadFoldBuf = latBuf;
                    }
                }
                else
                {
                    latBuf = new char[w];
                }
                for (int i = 0; i < w; i++)
                {
                    latBuf[i] = FoldCyrillicHomoglyphToLatin(origBuf[i]);
                }
                normLatin = new string(latBuf, 0, w);
            }
            else
            {
                normLatin = normOrig;
            }

            if (hasCyr && hasFoldableLat)
            {
                char[] cyrBuf;
                if (w <= MaxCachedNormBufChars)
                {
                    cyrBuf = _threadFoldBuf;
                    if (cyrBuf == null || cyrBuf.Length < w)
                    {
                        cyrBuf = new char[Math.Min(MaxCachedNormBufChars, Math.Max(256, w))];
                        _threadFoldBuf = cyrBuf;
                    }
                }
                else
                {
                    cyrBuf = new char[w];
                }
                for (int i = 0; i < w; i++)
                {
                    cyrBuf[i] = FoldLatinHomoglyphToCyrillic(origBuf[i]);
                }
                normCyr = new string(cyrBuf, 0, w);
            }
            else
            {
                normCyr = normOrig;
            }
        }

        private static char FoldCyrillicHomoglyphToLatin(char low)
        {
            switch (low)
            {
                case 'а': return 'a';
                case 'в': return 'b';
                case 'с': return 'c';
                case 'е': return 'e';
                case 'н': return 'h';
                case 'і': return 'i';
                case 'ї': return 'i';
                case 'ј': return 'j';
                case 'к': return 'k';
                case 'м': return 'm';
                case 'п': return 'n'; // Real RU-OCR homoglyph: "Waiting оп 2 subagents"
                case 'о': return 'o';
                case 'р': return 'p';
                case 'ѕ': return 's';
                case 'т': return 't';
                case 'у': return 'y';
                case 'х': return 'x';
                default: return low;
            }
        }

        private static char FoldLatinHomoglyphToCyrillic(char low)
        {
            switch (low)
            {
                case 'a': return 'а';
                case 'b': return 'в';
                case 'c': return 'с';
                case 'e': return 'е';
                case 'h': return 'н';
                case 'k': return 'к';
                case 'm': return 'м';
                case 'o': return 'о';
                case 'p': return 'р';
                case 't': return 'т';
                case 'x': return 'х';
                case 'y': return 'у';
                default: return low;
            }
        }

        private static bool ContainsWordToken(string haystack, string needle, bool allowTrailingSuffix)
        {
            int idx;
            return TryFindWordToken(haystack, needle, allowTrailingSuffix, out idx);
        }

        private static bool TryFindWordToken(
            string haystack,
            string needle,
            bool allowTrailingSuffix,
            out int foundIndex)
        {
            return TryFindWordTokenFrom(haystack, needle, 0, allowTrailingSuffix, out foundIndex);
        }

        private static bool TryFindWordTokenFrom(
            string haystack,
            string needle,
            int startPos,
            bool allowTrailingSuffix,
            out int foundIndex)
        {
            foundIndex = -1;
            if (string.IsNullOrEmpty(haystack) || string.IsNullOrEmpty(needle) || needle.Length > haystack.Length)
            {
                return false;
            }

            int pos = startPos < 0 ? 0 : startPos;
            while (pos <= haystack.Length - needle.Length)
            {
                int idx = haystack.IndexOf(needle, pos, StringComparison.Ordinal);
                if (idx < 0)
                {
                    return false;
                }

                bool leftOk = (idx == 0) || !char.IsLetterOrDigit(haystack[idx - 1]);
                int endIdx = idx + needle.Length;
                bool rightOk = allowTrailingSuffix ||
                               (endIdx >= haystack.Length) ||
                               !char.IsLetterOrDigit(haystack[endIdx]);

                if (leftOk && rightOk)
                {
                    foundIndex = idx;
                    return true;
                }

                pos = idx + 1;
            }

            return false;
        }

        // Returns: 1 = valid count in [1..99], 0 = no adjacent number found, -1 = explicit invalid/out-of-range number (<=0 or >99)
        private static int ExtractAdjacentCountStatus(
            string text,
            int matchIdx,
            int matchLen,
            out int count)
        {
            count = 0;
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }

            // 1. Check immediately AFTER the matched phrase (e.g. "Queued Messages 1", "В очереди: 3", "Queued Messages 2026")
            int pos = matchIdx + matchLen;
            int skipped = 0;
            while (pos < text.Length && skipped < 4 && IsCountSeparatorChar(text[pos]))
            {
                pos++;
                skipped++;
            }
            if (pos < text.Length && text[pos] >= '0' && text[pos] <= '9')
            {
                int start = pos;
                while (pos < text.Length && text[pos] >= '0' && text[pos] <= '9')
                {
                    pos++;
                }
                if (pos == text.Length || !char.IsLetter(text[pos]))
                {
                    int val;
                    if (!int.TryParse(text.Substring(start, pos - start), NumberStyles.Integer, CultureInfo.InvariantCulture, out val) ||
                        val <= 0 || val > 99)
                    {
                        return -1;
                    }
                    count = val;
                    return 1;
                }
            }

            // 2. Check immediately BEFORE the matched phrase (e.g. "1 queued", "2 сообщения в очереди", "0 queued")
            int back = matchIdx - 1;
            skipped = 0;
            while (back >= 0 && skipped < 4 && IsCountSeparatorChar(text[back]))
            {
                back--;
                skipped++;
            }
            if (back >= 0 && text[back] >= '0' && text[back] <= '9')
            {
                int end = back + 1;
                while (back >= 0 && text[back] >= '0' && text[back] <= '9')
                {
                    back--;
                }
                int start = back + 1;
                if (start == 0 || !char.IsLetter(text[start - 1]))
                {
                    int val;
                    if (!int.TryParse(text.Substring(start, end - start), NumberStyles.Integer, CultureInfo.InvariantCulture, out val) ||
                        val <= 0 || val > 99)
                    {
                        return -1;
                    }
                    count = val;
                    return 1;
                }
            }

            return 0;
        }

        private static bool IsCountSeparatorChar(char ch)
        {
            return ch == ' ' || ch == ':' || ch == '(' || ch == ')' ||
                   ch == '[' || ch == ']' || ch == '-' || ch == '#' ||
                   ch == '\u00B7' || ch == '\u2022';
        }

        private static bool HasEllipsisAfterMatch(string text, int pos)
        {
            if (string.IsNullOrEmpty(text) || pos >= text.Length)
            {
                return false;
            }
            int limit = Math.Min(text.Length, pos + 6);
            for (int i = pos; i < limit; i++)
            {
                if (text[i] == '…') return true;
                if (text[i] == '.' && i + 1 < text.Length && text[i + 1] == '.') return true;
            }
            return false;
        }

        private static string StripWrappingQuotes(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string work = s.Trim();
            if (work.Length >= 2 &&
                ((work[0] == '"' && work[work.Length - 1] == '"') ||
                 (work[0] == '\'' && work[work.Length - 1] == '\'')))
            {
                return work.Substring(1, work.Length - 2).Trim();
            }
            return work;
        }

        private static string CollapseLowerTrim(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            StringBuilder sb = new StringBuilder(text.Length);
            bool prevSpace = false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (char.IsWhiteSpace(ch))
                {
                    if (sb.Length == 0 || prevSpace) continue;
                    prevSpace = true;
                    sb.Append(' ');
                }
                else
                {
                    prevSpace = false;
                    sb.Append(char.ToLowerInvariant(ch));
                }
            }
            return sb.ToString().Trim();
        }

        private static bool ContainsLetterOrDigit(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsLetterOrDigit(text[i])) return true;
            }
            return false;
        }

        public static double ComputeRegionThumbMad(byte[] a, byte[] b, double x1000, double y1000, int radiusCells)
        {
            if (a == null || b == null || a.Length == 0 || a.Length != b.Length)
            {
                return 255.0;
            }

            int gw;
            int gh;
            if (a.Length == ThumbW * ThumbH)
            {
                gw = ThumbW;
                gh = ThumbH;
            }
            else if (a.Length == 32 * 24)
            {
                gw = 32;
                gh = 24;
            }
            else
            {
                return ComputeThumbnailMad(a, b);
            }

            if (double.IsNaN(x1000) || double.IsInfinity(x1000)) x1000 = 500.0;
            if (double.IsNaN(y1000) || double.IsInfinity(y1000)) y1000 = 500.0;
            x1000 = ClampDouble(x1000, 0.0, 1000.0);
            y1000 = ClampDouble(y1000, 0.0, 1000.0);

            if (radiusCells <= 0) radiusCells = 4;
            int maxR = Math.Max(gw, gh);
            if (radiusCells > maxR) radiusCells = maxR;

            int cx = ClampInt((int)Math.Round(x1000 * (gw - 1) / 1000.0), 0, gw - 1);
            int cy = ClampInt((int)Math.Round(y1000 * (gh - 1) / 1000.0), 0, gh - 1);
            int x0 = Math.Max(0, cx - radiusCells);
            int x1 = Math.Min(gw - 1, cx + radiusCells);
            int y0 = Math.Max(0, cy - radiusCells);
            int y1 = Math.Min(gh - 1, cy + radiusCells);

            long diffSum = 0L;
            int count = 0;
            for (int y = y0; y <= y1; y++)
            {
                int rowOff = y * gw;
                for (int x = x0; x <= x1; x++)
                {
                    int idx = rowOff + x;
                    int d = (int)a[idx] - (int)b[idx];
                    if (d < 0) d = -d;
                    diffSum += d;
                    count++;
                }
            }

            if (count <= 0) return 255.0;
            return (double)diffSum / (double)count;
        }

        public static bool TryResolveMark(int markId, out int x1000, out int y1000, out string label)
        {
            x1000 = 0;
            y1000 = 0;
            label = "";
            if (markId <= 0) return false;

            lock (LastMarksLock)
            {
                UiMark m;
                if (LastMarksById.TryGetValue(markId, out m) && m != null)
                {
                    x1000 = m.X1000;
                    y1000 = m.Y1000;
                    label = m.Label ?? "";
                    return true;
                }
            }
            return false;
        }

        public static string OcrScreenRegion(double x1, double y1, double x2, double y2, int timeoutMs)
        {
            if (timeoutMs <= 0) timeoutMs = 1000;
            if (timeoutMs < 100) timeoutMs = 100;
            if (timeoutMs > 5000) timeoutMs = 5000;

            Stopwatch sw = Stopwatch.StartNew();
            CaptureViewport vp = GetLastCaptureViewport();

            double nx1, ny1, nx2, ny2;
            NormalizeRegion1000(x1, y1, x2, y2, out nx1, out ny1, out nx2, out ny2);

            int relX = ClampInt((int)Math.Floor(nx1 * vp.Width / 1000.0), 0, vp.Width - 2);
            int relY = ClampInt((int)Math.Floor(ny1 * vp.Height / 1000.0), 0, vp.Height - 2);
            int relR = ClampInt((int)Math.Ceiling(nx2 * vp.Width / 1000.0), relX + 2, vp.Width);
            int relB = ClampInt((int)Math.Ceiling(ny2 * vp.Height / 1000.0), relY + 2, vp.Height);
            int srcX = vp.Left + relX;
            int srcY = vp.Top + relY;
            int srcW = Math.Max(2, relR - relX);
            int srcH = Math.Max(2, relB - relY);

            // Direct GetOcrScaleMaxWidth() (1440px) cap for full-screen regions; upscale narrow/small regions for crisp tab/toolbar text
            int ocrMaxW = GetOcrScaleMaxWidth();
            int targetW = srcW;
            int targetH = srcH;
            if (srcW > ocrMaxW)
            {
                double s = (double)ocrMaxW / (double)srcW;
                targetW = ocrMaxW;
                targetH = Math.Max(2, (int)Math.Round(srcH * s));
            }
            else if (srcW < 900 && srcH < 300)
            {
                double s = Math.Min(2.0, (double)ocrMaxW / (double)srcW);
                targetW = Math.Max(2, (int)Math.Round(srcW * s));
                targetH = Math.Max(2, (int)Math.Round(srcH * s));
            }

            IntPtr fgHwnd = ResolveTargetForegroundHwnd();
            string fgProc = (fgHwnd != IntPtr.Zero) ? GetProcessNameByHwndSafe(fgHwnd) : "";
            string fgTitle = (fgHwnd != IntPtr.Zero) ? GetWindowTitleSafe(fgHwnd) : "";
            bool preferEnglish = ChoosePreferEnglishOcr(fgProc, fgTitle);

            List<RawAnchor> anchors;
            try
            {
                using (Bitmap cropBmp = CaptureScreenRectBitmap(srcX, srcY, srcW, srcH, targetW, targetH))
                {
                    anchors = RecognizeRegionAnchorsOcrSafe(
                        cropBmp,
                        nx1,
                        ny1,
                        nx2,
                        ny2,
                        preferEnglish,
                        120,
                        timeoutMs,
                        CancellationToken.None);
                }
            }
            catch (Exception ex)
            {
                TrayLogger.Log("OCR_REGION_CAPTURE_ERR: " + ex.Message);
                return "error: " + ex.Message;
            }

            sw.Stop();

            StringBuilder sb = new StringBuilder(Math.Max(128, (anchors != null ? anchors.Count : 0) * 44));
            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "OCR [{0},{1}..{2},{3}] ({4} items, {5}ms)",
                (int)Math.Round(nx1),
                (int)Math.Round(ny1),
                (int)Math.Round(nx2),
                (int)Math.Round(ny2),
                anchors != null ? anchors.Count : 0,
                sw.ElapsedMilliseconds);

            if (anchors == null || anchors.Count == 0)
            {
                sb.Append("\n(no text detected)");
                return sb.ToString();
            }

            for (int i = 0; i < anchors.Count; i++)
            {
                RawAnchor a = anchors[i];
                sb.Append('\n');
                sb.Append('[');
                sb.Append(a.X1000);
                sb.Append(',');
                sb.Append(a.Y1000);
                sb.Append("] OCR \"");
                sb.Append(a.Label);
                sb.Append('"');
            }
            return sb.ToString();
        }

        // =====================================================================
        // High-DPI Target-Text Crop Locator (Skydive v11 Click-Snap Precision)
        // =====================================================================
        public static bool TryLocateTextNearPoint(
            string targetText,
            double hintX1000,
            double hintY1000,
            double radius1000,
            CancellationToken cancel,
            out double foundX1000,
            out double foundY1000,
            out double foundW1000,
            out double foundH1000,
            out string matchedLine)
        {
            foundX1000 = 0.0;
            foundY1000 = 0.0;
            foundW1000 = 0.0;
            foundH1000 = 0.0;
            matchedLine = "";

            if (string.IsNullOrWhiteSpace(targetText) || cancel.IsCancellationRequested)
            {
                return false;
            }

            string targetNorm = NormalizeFuzzyTargetText(targetText);
            if (targetNorm.Length == 0)
            {
                return false;
            }
            string targetFolded = FoldCyrillicLatinHomoglyphs(targetNorm);
            string[] targetTokens = SplitNonEmptySpaces(targetNorm);
            string[] targetFoldedTokens = SplitNonEmptySpaces(targetFolded);
            if (targetTokens.Length == 0)
            {
                return false;
            }

            if (double.IsNaN(hintX1000) || double.IsInfinity(hintX1000)) hintX1000 = 500.0;
            if (double.IsNaN(hintY1000) || double.IsInfinity(hintY1000)) hintY1000 = 500.0;
            hintX1000 = ClampDouble(hintX1000, 0.0, 1000.0);
            hintY1000 = ClampDouble(hintY1000, 0.0, 1000.0);

            if (double.IsNaN(radius1000) || double.IsInfinity(radius1000) || radius1000 <= 0.0)
            {
                radius1000 = 220.0;
            }
            radius1000 = ClampDouble(radius1000, 40.0, 500.0);

            CaptureViewport vp = GetLastCaptureViewport();
            if (vp.Width <= 0 || vp.Height <= 0)
            {
                return false;
            }

            // Pass 1: High-DPI tight crop around (hintX1000, hintY1000)
            double nx1, ny1, nx2, ny2;
            NormalizeRegion1000(
                hintX1000 - radius1000,
                hintY1000 - radius1000,
                hintX1000 + radius1000,
                hintY1000 + radius1000,
                out nx1, out ny1, out nx2, out ny2);

            if (TryLocateTextInNormalizedRegion(
                vp, nx1, ny1, nx2, ny2,
                targetNorm, targetFolded, targetTokens, targetFoldedTokens,
                hintX1000, hintY1000, cancel,
                out foundX1000, out foundY1000, out foundW1000, out foundH1000, out matchedLine))
            {
                return true;
            }

            if (cancel.IsCancellationRequested)
            {
                return false;
            }

            // Pass 2: Widen ONCE to full content body (or full screen if hint was near top)
            double bodyY1 = (hintY1000 >= (double)BodyContentMinY1000) ? 100.0 : 0.0;
            bool alreadyCoveredFullBody = (nx1 <= 10.0 && ny1 <= bodyY1 + 10.0 && nx2 >= 990.0 && ny2 >= 990.0);
            if (alreadyCoveredFullBody)
            {
                return false;
            }

            return TryLocateTextInNormalizedRegion(
                vp, 0.0, bodyY1, 1000.0, 1000.0,
                targetNorm, targetFolded, targetTokens, targetFoldedTokens,
                hintX1000, hintY1000, cancel,
                out foundX1000, out foundY1000, out foundW1000, out foundH1000, out matchedLine);
        }

        private static bool TryLocateTextInNormalizedRegion(
            CaptureViewport vp,
            double nx1,
            double ny1,
            double nx2,
            double ny2,
            string targetNorm,
            string targetFolded,
            string[] targetTokens,
            string[] targetFoldedTokens,
            double hintX1000,
            double hintY1000,
            CancellationToken cancel,
            out double foundX1000,
            out double foundY1000,
            out double foundW1000,
            out double foundH1000,
            out string matchedLine)
        {
            foundX1000 = 0.0;
            foundY1000 = 0.0;
            foundW1000 = 0.0;
            foundH1000 = 0.0;
            matchedLine = "";

            if (cancel.IsCancellationRequested) return false;

            int relX = ClampInt((int)Math.Floor(nx1 * vp.Width / 1000.0), 0, vp.Width - 2);
            int relY = ClampInt((int)Math.Floor(ny1 * vp.Height / 1000.0), 0, vp.Height - 2);
            int relR = ClampInt((int)Math.Ceiling(nx2 * vp.Width / 1000.0), relX + 2, vp.Width);
            int relB = ClampInt((int)Math.Ceiling(ny2 * vp.Height / 1000.0), relY + 2, vp.Height);
            int srcX = vp.Left + relX;
            int srcY = vp.Top + relY;
            int srcW = Math.Max(2, relR - relX);
            int srcH = Math.Max(2, relB - relY);

            // Preserve native high-DPI pixels up to GetOcrScaleMaxWidth() (1440px); upscale small crops up to 2x for crisp small-button OCR
            int ocrMaxW = GetOcrScaleMaxWidth();
            int targetW = srcW;
            int targetH = srcH;
            if (srcW > ocrMaxW)
            {
                double s = (double)ocrMaxW / (double)srcW;
                targetW = ocrMaxW;
                targetH = Math.Max(2, (int)Math.Round(srcH * s));
            }
            else if (srcW < 1000 && srcH < 700)
            {
                double sW = (double)ocrMaxW / (double)srcW;
                double sH = 1200.0 / (double)srcH;
                double s = Math.Min(2.0, Math.Min(sW, sH));
                if (s > 1.05)
                {
                    targetW = Math.Max(2, (int)Math.Round(srcW * s));
                    targetH = Math.Max(2, (int)Math.Round(srcH * s));
                }
            }

            List<RawAnchor> anchors;
            try
            {
                int ocrBudgetMs = WinRtOcrHelper.HasWarmPool(false) ? 550 : 1200;
                using (Bitmap cropBmp = CaptureScreenRectBitmap(srcX, srcY, srcW, srcH, targetW, targetH))
                {
                    if (cancel.IsCancellationRequested) return false;
                    anchors = RecognizeRegionAnchorsOcrSafe(
                        cropBmp,
                        nx1,
                        ny1,
                        nx2,
                        ny2,
                        false, // fast RU bilingual OCR reads both Cyrillic and Latin
                        240,
                        ocrBudgetMs,
                        cancel);
                }
            }
            catch (Exception ex)
            {
                TrayLogger.Log("LOCATE_TEXT_ERR: " + ex.Message);
                return false;
            }

            if (anchors == null || anchors.Count == 0 || cancel.IsCancellationRequested)
            {
                return false;
            }

            RawAnchor bestAnchor = null;
            double bestRank = -1.0;

            for (int i = 0; i < anchors.Count; i++)
            {
                RawAnchor a = anchors[i];
                if (a == null || string.IsNullOrEmpty(a.Label)) continue;

                double textScore = ScoreTextAnchorMatch(targetNorm, targetFolded, targetTokens, targetFoldedTokens, a.Label);
                if (textScore < 0.65) continue;

                double dx = (double)a.X1000 - hintX1000;
                double dy = (double)a.Y1000 - hintY1000;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                double proxBonus = Math.Max(0.0, 0.08 * (1.0 - Math.Min(dist, 500.0) / 500.0));
                double rank = textScore + proxBonus;

                if (rank > bestRank)
                {
                    bestRank = rank;
                    bestAnchor = a;
                }
            }

            if (bestAnchor == null)
            {
                return false;
            }

            foundX1000 = ClampDouble((double)bestAnchor.X1000, 0.0, 1000.0);
            foundY1000 = ClampDouble((double)bestAnchor.Y1000, 0.0, 1000.0);
            foundW1000 = ClampDouble((double)Math.Max(1, bestAnchor.W1000), 1.0, 1000.0);
            foundH1000 = ClampDouble((double)Math.Max(1, bestAnchor.H1000), 1.0, 1000.0);
            matchedLine = bestAnchor.Label ?? "";
            return true;
        }

        private static double ScoreTextAnchorMatch(
            string targetNorm,
            string targetFolded,
            string[] targetTokens,
            string[] targetFoldedTokens,
            string candidateLabel)
        {
            string candNorm = NormalizeFuzzyTargetText(candidateLabel);
            if (candNorm.Length == 0) return 0.0;
            string candFolded = FoldCyrillicLatinHomoglyphs(candNorm);

            if (string.Equals(candNorm, targetNorm, StringComparison.Ordinal) ||
                string.Equals(candFolded, targetFolded, StringComparison.Ordinal))
            {
                return 1.0;
            }

            double best = 0.0;

            // 1. Substring match: candidate contains target
            int subPos = candNorm.IndexOf(targetNorm, StringComparison.Ordinal);
            string subHay = candNorm;
            int subNeedleLen = targetNorm.Length;
            if (subPos < 0)
            {
                subPos = candFolded.IndexOf(targetFolded, StringComparison.Ordinal);
                subHay = candFolded;
                subNeedleLen = targetFolded.Length;
            }
            if (subPos >= 0)
            {
                bool leftBound = (subPos == 0 || subHay[subPos - 1] == ' ');
                bool rightBound = (subPos + subNeedleLen >= subHay.Length || subHay[subPos + subNeedleLen] == ' ');
                if (subNeedleLen >= 3 || (leftBound && rightBound))
                {
                    double tightness = (double)subNeedleLen / (double)Math.Max(1, subHay.Length);
                    double boundBonus = (leftBound && rightBound) ? 0.06 : 0.0;
                    double subScore = Math.Min(0.99, 0.74 + 0.19 * tightness + boundBonus);
                    if (subScore > best) best = subScore;
                }
            }

            // 2. Reverse whole-word substring: target contains candidate (e.g. target="кнопка далее", cand="далее")
            if (candFolded.Length >= 2)
            {
                int revPos = targetFolded.IndexOf(candFolded, StringComparison.Ordinal);
                if (revPos >= 0)
                {
                    bool leftBound = (revPos == 0 || targetFolded[revPos - 1] == ' ');
                    bool rightBound = (revPos + candFolded.Length >= targetFolded.Length || targetFolded[revPos + candFolded.Length] == ' ');
                    if (leftBound && rightBound && (candFolded.Length >= 3 || targetTokens.Length > 1))
                    {
                        double cov = (double)candFolded.Length / (double)Math.Max(1, targetFolded.Length);
                        if (cov >= 0.45)
                        {
                            double revScore = 0.68 + 0.22 * cov;
                            if (revScore > best) best = revScore;
                        }
                    }
                }
            }

            // 3. Token overlap >= 0.65 (handles punctuation differences & mild OCR character noise)
            string[] candFoldedTokens = SplitNonEmptySpaces(candFolded);
            if (targetFoldedTokens.Length > 0 && candFoldedTokens.Length > 0)
            {
                double matchedTargetWeight = 0.0;
                bool[] candUsed = new bool[candFoldedTokens.Length];

                for (int ti = 0; ti < targetFoldedTokens.Length; ti++)
                {
                    string tt = targetFoldedTokens[ti];
                    double bestTok = 0.0;
                    int bestCandIdx = -1;

                    for (int ci = 0; ci < candFoldedTokens.Length; ci++)
                    {
                        string ct = candFoldedTokens[ci];
                        double tokSim = 0.0;
                        if (string.Equals(tt, ct, StringComparison.Ordinal))
                        {
                            tokSim = 1.0;
                        }
                        else if (tt.Length >= 3 && ct.Length >= 3)
                        {
                            double lev = ComputeTextLevenshteinSimilarity(tt, ct);
                            if (lev >= 0.78)
                            {
                                tokSim = lev;
                            }
                            else if ((ct.StartsWith(tt, StringComparison.Ordinal) || tt.StartsWith(ct, StringComparison.Ordinal)))
                            {
                                int minL = Math.Min(tt.Length, ct.Length);
                                int maxL = Math.Max(tt.Length, ct.Length);
                                if (minL >= 4 && ((double)minL / (double)maxL) >= 0.75)
                                {
                                    tokSim = 0.85;
                                }
                            }
                        }

                        if (tokSim > bestTok)
                        {
                            bestTok = tokSim;
                            bestCandIdx = ci;
                        }
                    }

                    if (bestTok >= 0.78)
                    {
                        matchedTargetWeight += bestTok;
                        if (bestCandIdx >= 0) candUsed[bestCandIdx] = true;
                    }
                }

                double recall = matchedTargetWeight / (double)targetFoldedTokens.Length;
                if (recall >= 0.65)
                {
                    int usedCount = 0;
                    for (int ci = 0; ci < candUsed.Length; ci++)
                    {
                        if (candUsed[ci]) usedCount++;
                    }
                    double precision = (double)usedCount / (double)candFoldedTokens.Length;
                    double tokScore = Math.Min(0.96, 0.72 * recall + 0.24 * precision);
                    if (tokScore < 0.65) tokScore = 0.65 + (recall - 0.65) * 0.5;
                    if (tokScore > best) best = tokScore;
                }
            }

            // 4. Direct phrase Levenshtein fallback for single-token / short-phrase OCR typos
            if (targetFolded.Length >= 4 &&
                Math.Abs(candFolded.Length - targetFolded.Length) <= Math.Max(3, targetFolded.Length / 2))
            {
                double phraseSim = ComputeTextLevenshteinSimilarity(targetFolded, candFolded);
                if (phraseSim >= 0.72)
                {
                    double levScore = phraseSim * 0.94;
                    if (levScore > best) best = levScore;
                }
            }

            return best;
        }

        private static string NormalizeFuzzyTargetText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            StringBuilder sb = new StringBuilder(text.Length);
            bool prevSpace = true;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = char.ToLowerInvariant(text[i]);
                if (ch == '\u0451') ch = '\u0435'; // ё -> е

                if (char.IsLetterOrDigit(ch) || ch == '+' || ch == '#' || ch == '@')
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

        private static string FoldCyrillicLatinHomoglyphs(string normLower)
        {
            if (string.IsNullOrEmpty(normLower)) return "";
            char[] buf = normLower.ToCharArray();
            for (int i = 0; i < buf.Length; i++)
            {
                switch (buf[i])
                {
                    case '\u0430': buf[i] = 'a'; break; // а
                    case '\u0435': buf[i] = 'e'; break; // е
                    case '\u043E': buf[i] = 'o'; break; // о
                    case '\u0440': buf[i] = 'p'; break; // р
                    case '\u0441': buf[i] = 'c'; break; // с
                    case '\u0445': buf[i] = 'x'; break; // х
                    case '\u0443': buf[i] = 'y'; break; // у
                    case '\u043A': buf[i] = 'k'; break; // к
                    case '\u0442': buf[i] = 't'; break; // т
                    case '\u043C': buf[i] = 'm'; break; // м
                    case '\u043D': buf[i] = 'h'; break; // н
                    case '\u0432': buf[i] = 'b'; break; // в
                }
            }
            return new string(buf);
        }

        private static string[] SplitNonEmptySpaces(string s)
        {
            if (string.IsNullOrEmpty(s)) return new string[0];
            return s.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        }

        private static double ComputeTextLevenshteinSimilarity(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return 0.0;
            if (string.Equals(a, b, StringComparison.Ordinal)) return 1.0;

            int m = Math.Min(a.Length, 80);
            int n = Math.Min(b.Length, 80);
            int maxLen = Math.Max(m, n);
            if (maxLen == 0) return 1.0;

            int[] prev = new int[n + 1];
            int[] curr = new int[n + 1];
            for (int j = 0; j <= n; j++) prev[j] = j;

            for (int i = 1; i <= m; i++)
            {
                curr[0] = i;
                char ca = a[i - 1];
                for (int j = 1; j <= n; j++)
                {
                    int cost = (ca == b[j - 1]) ? 0 : 1;
                    int del = prev[j] + 1;
                    int ins = curr[j - 1] + 1;
                    int sub = prev[j - 1] + cost;
                    int best = del < ins ? del : ins;
                    if (sub < best) best = sub;
                    curr[j] = best;
                }
                int[] tmp = prev;
                prev = curr;
                curr = tmp;
            }

            return 1.0 - ((double)prev[n] / (double)maxLen);
        }

        // =====================================================================
        // Full-Screen Readable Text Extraction (UIA Text/Value + Full-DPI RU OCR)
        // and Multi-Page Scroll Overlap Deduplication (Skydive v10)
        // =====================================================================
        private sealed class UiaReadableTextScanState
        {
            public readonly IntPtr Hwnd;
            public readonly uint TargetPid;
            public readonly bool SkipDeepTree;
            public readonly Stopwatch Clock;
            public readonly int BudgetMs;
            public readonly List<string> Lines = new List<string>(64);
            public volatile bool CancelRequested;

            public UiaReadableTextScanState(IntPtr hwnd, uint targetPid, bool skipDeepTree, Stopwatch clock, int budgetMs)
            {
                Hwnd = hwnd;
                TargetPid = targetPid;
                SkipDeepTree = skipDeepTree;
                Clock = clock;
                BudgetMs = budgetMs;
            }
        }

        private sealed class UiaPositionedText
        {
            public double Top;
            public double Left;
            public string Text;
        }

        public static string ExtractReadableScreenText(
            IntPtr targetHwnd,
            CancellationToken cancel,
            out int lineCount,
            out long elapsedMs)
        {
            lineCount = 0;
            elapsedMs = 0L;
            if (cancel.IsCancellationRequested)
            {
                return string.Empty;
            }

            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                IntPtr effectiveHwnd = targetHwnd;
                if (effectiveHwnd == IntPtr.Zero || !NativeMethods.IsWindow(effectiveHwnd) || IsOwnProcessWindow(effectiveHwnd))
                {
                    effectiveHwnd = ResolveTargetForegroundHwnd();
                }

                CaptureViewport vp = ResolveCaptureViewportForWindow(effectiveHwnd);
                SetLastCaptureViewport(vp);

                string procName = "";
                uint targetPid = 0;
                bool isTargetIconic = false;
                if (effectiveHwnd != IntPtr.Zero)
                {
                    NativeMethods.GetWindowThreadProcessId(effectiveHwnd, out targetPid);
                    procName = GetProcessNameByPidSafe(targetPid);
                    try { isTargetIconic = NativeMethods.IsIconic(effectiveHwnd); } catch { isTargetIconic = false; }
                }

                bool blindCached = (effectiveHwnd != IntPtr.Zero) && !isTargetIconic && IsHwndSlowOrBlindCached(effectiveHwnd, procName);
                bool skipDeepUia = (effectiveHwnd != IntPtr.Zero) &&
                                   (IsChromiumOrElectronWindow(effectiveHwnd, procName) || IsHeavyDomOrQtWindow(effectiveHwnd, procName));

                // 1. Kick off fast bounded UIA TextPattern/ValuePattern scan in parallel with full-DPI capture + OCR
                UiaReadableTextScanState uiaState = null;
                UiaWorkerJob uiaJob = null;
                if (effectiveHwnd != IntPtr.Zero && !blindCached && !isTargetIconic && !cancel.IsCancellationRequested)
                {
                    uiaState = new UiaReadableTextScanState(effectiveHwnd, targetPid, skipDeepUia, sw, 180);
                    uiaJob = FgUiaLane.Enqueue(delegate(UiaWorkerContext ctx)
                    {
                        RunUiaReadableTextScanManaged(uiaState);
                    });
                }

                // 2. Capture full-DPI screen (1:1 up to 1920px) and run bilingual RU Windows OCR
                List<string> ocrLines = null;
                int fullDpiTargetW = Math.Min(vp.Width, Math.Max(OcrCaptureMaxWidth, 1920));
                int ocrBudgetMs = WinRtOcrHelper.HasWarmPool(false) ? 900 : 1800;

                if (!cancel.IsCancellationRequested)
                {
                    using (Bitmap bmp = CaptureViewportBitmap(vp, fullDpiTargetW))
                    {
                        if (!cancel.IsCancellationRequested)
                        {
                            // Always prefer RU bilingual OCR (handles both Cyrillic and English cleanly)
                            ocrLines = RecognizeBitmapReadableLinesOcrSafe(bmp, false, ocrBudgetMs, cancel);
                        }
                    }
                }

                // 3. Collect fast UIA result without extending total latency beyond bounded cap
                List<string> uiaLines = null;
                if (uiaJob != null && uiaState != null)
                {
                    int remainUiaWait = 220 - (int)sw.ElapsedMilliseconds;
                    if (remainUiaWait < 10) remainUiaWait = 10;
                    bool uiaDone = uiaJob.WaitAndRelease(remainUiaWait, cancel);
                    if (!uiaDone)
                    {
                        uiaState.CancelRequested = true;
                    }
                    else if (uiaState.Lines.Count > 0)
                    {
                        uiaLines = uiaState.Lines;
                    }
                }

                if (cancel.IsCancellationRequested)
                {
                    sw.Stop();
                    elapsedMs = sw.ElapsedMilliseconds;
                    return string.Empty;
                }

                // 4. Combine UIA + full-DPI RU OCR lines cleanly without duplication
                List<string> combined = CombineUiaAndOcrReadableLines(uiaLines, ocrLines);
                if (combined.Count == 0)
                {
                    sw.Stop();
                    elapsedMs = sw.ElapsedMilliseconds;
                    return string.Empty;
                }

                StringBuilder rawSb = new StringBuilder(Math.Min(16000, combined.Count * 56));
                for (int i = 0; i < combined.Count; i++)
                {
                    if (i > 0) rawSb.Append('\n');
                    rawSb.Append(combined[i]);
                }

                string sanitized = SecurityPolicy.SanitizeExtractedScreenText(rawSb.ToString(), 14000);
                lineCount = CountNonEmptyLines(sanitized);

                sw.Stop();
                elapsedMs = sw.ElapsedMilliseconds;
                return sanitized;
            }
            catch (Exception ex)
            {
                sw.Stop();
                elapsedMs = sw.ElapsedMilliseconds;
                TrayLogger.Log("EXTRACT_SCREEN_TEXT_ERR: " + ex.Message);
                return string.Empty;
            }
        }

        public static string MergeMultiPageScreenTexts(IList<string> pages, int maxChars)
        {
            if (pages == null || pages.Count == 0)
            {
                return string.Empty;
            }

            int effectiveMaxChars = (maxChars > 0) ? maxChars : 14000;

            // 1. Parse non-empty pages and drop consecutive exact-duplicate pages (e.g. scroll already at edge)
            List<List<string>> parsedRaw = new List<List<string>>(pages.Count);
            List<List<string>> parsedNorm = new List<List<string>>(pages.Count);
            for (int p = 0; p < pages.Count; p++)
            {
                string pageText = pages[p];
                if (string.IsNullOrEmpty(pageText)) continue;

                List<string> pageRaw;
                List<string> pageNorm;
                SplitPageIntoNormalizedLines(pageText, out pageRaw, out pageNorm);
                if (pageRaw.Count == 0) continue;

                if (parsedNorm.Count > 0 && AreNormalizedPageListsEqual(parsedNorm[parsedNorm.Count - 1], pageNorm))
                {
                    continue;
                }

                parsedRaw.Add(pageRaw);
                parsedNorm.Add(pageNorm);
            }

            if (parsedRaw.Count == 0)
            {
                return string.Empty;
            }

            // 2. Detect static chrome/sidebar lines repeating across >= 2 consecutive pages BEFORE overlap matching
            HashSet<string> staticChromeNorm = (parsedNorm.Count >= 2)
                ? DetectStaticChromeOrSidebarLines(parsedNorm)
                : new HashSet<string>(StringComparer.Ordinal);

            // Partition Page 0 static lines cleanly (leading header vs sidebar/footer) while preserving each static line ONCE
            List<string> topStaticRaw = new List<string>(8);
            List<string> otherStaticRaw = new List<string>(16);
            if (staticChromeNorm.Count > 0)
            {
                List<string> p0Raw = parsedRaw[0];
                List<string> p0Norm = parsedNorm[0];

                int firstContentIdx = p0Norm.Count;
                int lastContentIdx = -1;
                for (int i = 0; i < p0Norm.Count; i++)
                {
                    if (!staticChromeNorm.Contains(p0Norm[i]))
                    {
                        if (i < firstContentIdx) firstContentIdx = i;
                        if (i > lastContentIdx) lastContentIdx = i;
                    }
                }

                bool hasInterleavedStatic = false;
                if (firstContentIdx < lastContentIdx)
                {
                    for (int i = firstContentIdx + 1; i < lastContentIdx; i++)
                    {
                        if (staticChromeNorm.Contains(p0Norm[i]))
                        {
                            hasInterleavedStatic = true;
                            break;
                        }
                    }
                }

                HashSet<string> emittedStatic = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < p0Norm.Count; i++)
                {
                    string nk = p0Norm[i];
                    if (!staticChromeNorm.Contains(nk) || emittedStatic.Contains(nk)) continue;
                    emittedStatic.Add(nk);

                    if (!hasInterleavedStatic && i < firstContentIdx)
                    {
                        topStaticRaw.Add(p0Raw[i]);
                    }
                    else
                    {
                        otherStaticRaw.Add(p0Raw[i]);
                    }
                }

                // Also capture any static line that only appeared starting on a later page pair (once)
                for (int p = 1; p < parsedNorm.Count; p++)
                {
                    List<string> pnRaw = parsedRaw[p];
                    List<string> pnNorm = parsedNorm[p];
                    for (int i = 0; i < pnNorm.Count; i++)
                    {
                        string nk = pnNorm[i];
                        if (!staticChromeNorm.Contains(nk) || emittedStatic.Contains(nk)) continue;
                        emittedStatic.Add(nk);
                        otherStaticRaw.Add(pnRaw[i]);
                    }
                }
            }

            // 3. Build content-only pages with static chrome/sidebar lines stripped, then run suffix-prefix overlap dedup
            List<string> mergedRaw = new List<string>(128);
            List<string> mergedNorm = new List<string>(128);
            List<string> firstPageHeaderNorm = null;

            for (int p = 0; p < parsedRaw.Count; p++)
            {
                List<string> srcRaw = parsedRaw[p];
                List<string> srcNorm = parsedNorm[p];
                List<string> pageRaw;
                List<string> pageNorm;

                if (staticChromeNorm.Count > 0)
                {
                    pageRaw = new List<string>(srcRaw.Count);
                    pageNorm = new List<string>(srcNorm.Count);
                    for (int i = 0; i < srcNorm.Count; i++)
                    {
                        if (staticChromeNorm.Contains(srcNorm[i])) continue;
                        pageRaw.Add(srcRaw[i]);
                        pageNorm.Add(srcNorm[i]);
                    }
                }
                else
                {
                    pageRaw = srcRaw;
                    pageNorm = srcNorm;
                }

                if (pageRaw.Count == 0) continue;

                if (mergedRaw.Count == 0)
                {
                    for (int i = 0; i < pageRaw.Count; i++)
                    {
                        mergedRaw.Add(pageRaw[i]);
                        mergedNorm.Add(pageNorm[i]);
                    }
                    int headerCount = Math.Min(pageNorm.Count, 6);
                    firstPageHeaderNorm = new List<string>(headerCount);
                    for (int i = 0; i < headerCount; i++)
                    {
                        firstPageHeaderNorm.Add(pageNorm[i]);
                    }
                    continue;
                }

                // Skip any remaining repeated leading lines
                int startIdx = 0;
                int matchedHeader = 0;
                if (firstPageHeaderNorm != null && firstPageHeaderNorm.Count > 0)
                {
                    int maxHeaderCheck = Math.Min(firstPageHeaderNorm.Count, pageNorm.Count);
                    while (matchedHeader < maxHeaderCheck &&
                           string.Equals(firstPageHeaderNorm[matchedHeader], pageNorm[matchedHeader], StringComparison.Ordinal))
                    {
                        matchedHeader++;
                    }
                    if (matchedHeader > 0)
                    {
                        if (IsSubsequenceAtTail(mergedNorm, pageNorm, 0))
                        {
                            continue;
                        }
                        startIdx = matchedHeader;
                    }
                }

                if (startIdx >= pageNorm.Count)
                {
                    continue;
                }

                int remCount = pageNorm.Count - startIdx;

                // Skip page entirely if already contained in the tail of merged lines (e.g. scroll reached end)
                if (IsSubsequenceAtTail(mergedNorm, pageNorm, startIdx))
                {
                    continue;
                }

                // Longest exact suffix(merged) == prefix(page[startIdx..]) overlap (scroll down)
                int bestOverlap = FindSuffixPrefixOverlap(mergedNorm, mergedNorm.Count, pageNorm, startIdx, 80);

                // Tolerate 1-2 clipped bottom lines at end of merged if followed by >= 2 matching lines
                int trimMergedTail = 0;
                if (bestOverlap == 0 && mergedNorm.Count >= 3 && remCount >= 2)
                {
                    for (int drop = 1; drop <= 2 && drop < mergedNorm.Count; drop++)
                    {
                        int ov = FindSuffixPrefixOverlap(mergedNorm, mergedNorm.Count - drop, pageNorm, startIdx, 80);
                        if (ov >= 2)
                        {
                            bestOverlap = ov;
                            trimMergedTail = drop;
                            break;
                        }
                    }
                }

                // Tolerate 1-2 clipped/noisy leading lines at top of page[startIdx..] if >= 2 matching lines follow
                if (bestOverlap == 0 && remCount >= 3)
                {
                    for (int skipTop = 1; skipTop <= 2 && (startIdx + skipTop) < pageNorm.Count; skipTop++)
                    {
                        int ov = FindSuffixPrefixOverlap(mergedNorm, mergedNorm.Count, pageNorm, startIdx + skipTop, 80);
                        if (ov >= 2)
                        {
                            startIdx += skipTop;
                            bestOverlap = ov;
                            break;
                        }
                    }
                }

                // Scroll-UP support: suffix(page[startIdx..]) == prefix(merged[mergedOffset..]) when no scroll-down overlap
                if (bestOverlap == 0)
                {
                    int mergedOffset = (matchedHeader > 0 && matchedHeader < mergedNorm.Count) ? matchedHeader : 0;
                    int topOv = FindPageSuffixMergedPrefixOverlap(pageNorm, startIdx, mergedNorm, mergedOffset, 80);
                    if (topOv >= 2 || (topOv == 1 && remCount >= 2 && pageNorm[pageNorm.Count - 1].Length >= 6))
                    {
                        int prependCount = (pageNorm.Count - topOv) - startIdx;
                        if (prependCount > 0)
                        {
                            List<string> newRaw = new List<string>(prependCount + mergedRaw.Count);
                            List<string> newNorm = new List<string>(prependCount + mergedNorm.Count);
                            for (int i = 0; i < mergedOffset; i++)
                            {
                                newRaw.Add(mergedRaw[i]);
                                newNorm.Add(mergedNorm[i]);
                            }
                            for (int i = startIdx; i < startIdx + prependCount; i++)
                            {
                                newRaw.Add(pageRaw[i]);
                                newNorm.Add(pageNorm[i]);
                            }
                            for (int i = mergedOffset; i < mergedRaw.Count; i++)
                            {
                                newRaw.Add(mergedRaw[i]);
                                newNorm.Add(mergedNorm[i]);
                            }
                            mergedRaw = newRaw;
                            mergedNorm = newNorm;
                        }
                        continue;
                    }
                }

                if (trimMergedTail > 0)
                {
                    int removeAt = mergedRaw.Count - trimMergedTail;
                    mergedRaw.RemoveRange(removeAt, trimMergedTail);
                    mergedNorm.RemoveRange(removeAt, trimMergedTail);
                }

                int appendFrom = startIdx + bestOverlap;
                for (int i = appendFrom; i < pageRaw.Count; i++)
                {
                    if (i == appendFrom && mergedNorm.Count > 0 &&
                        string.Equals(mergedNorm[mergedNorm.Count - 1], pageNorm[i], StringComparison.Ordinal))
                    {
                        continue;
                    }
                    mergedRaw.Add(pageRaw[i]);
                    mergedNorm.Add(pageNorm[i]);
                }
            }

            // 4. Assemble final lines: top static header once -> merged scrolled content -> non-header static once
            List<string> finalLines = new List<string>(topStaticRaw.Count + mergedRaw.Count + otherStaticRaw.Count);
            for (int i = 0; i < topStaticRaw.Count; i++) finalLines.Add(topStaticRaw[i]);
            for (int i = 0; i < mergedRaw.Count; i++) finalLines.Add(mergedRaw[i]);
            for (int i = 0; i < otherStaticRaw.Count; i++) finalLines.Add(otherStaticRaw[i]);

            if (finalLines.Count == 0)
            {
                return string.Empty;
            }

            StringBuilder sb = new StringBuilder(Math.Min(effectiveMaxChars + 256, finalLines.Count * 56));
            for (int i = 0; i < finalLines.Count; i++)
            {
                if (i > 0) sb.Append('\n');
                sb.Append(finalLines[i]);
            }

            return SecurityPolicy.SanitizeExtractedScreenText(sb.ToString(), effectiveMaxChars);
        }

        private static bool AreNormalizedPageListsEqual(List<string> a, List<string> b)
        {
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (!string.Equals(a[i], b[i], StringComparison.Ordinal)) return false;
            }
            return true;
        }

        private static HashSet<string> DetectStaticChromeOrSidebarLines(List<List<string>> pagesNorm)
        {
            HashSet<string> staticLines = new HashSet<string>(StringComparer.Ordinal);
            if (pagesNorm == null || pagesNorm.Count < 2) return staticLines;

            // Build first-index map per page for O(1) lookup
            List<Dictionary<string, int>> pageIndexMaps = new List<Dictionary<string, int>>(pagesNorm.Count);
            for (int p = 0; p < pagesNorm.Count; p++)
            {
                List<string> pn = pagesNorm[p];
                Dictionary<string, int> map = new Dictionary<string, int>(pn.Count, StringComparer.Ordinal);
                for (int i = 0; i < pn.Count; i++)
                {
                    if (!map.ContainsKey(pn[i]))
                    {
                        map[pn[i]] = i;
                    }
                }
                pageIndexMaps.Add(map);
            }

            // Rule 1: Any line appearing across >= 3 consecutive distinct pages without strictly monotonic scroll shift
            if (pagesNorm.Count >= 3)
            {
                for (int p = 0; p <= pagesNorm.Count - 3; p++)
                {
                    Dictionary<string, int> m0 = pageIndexMaps[p];
                    Dictionary<string, int> m1 = pageIndexMaps[p + 1];
                    Dictionary<string, int> m2 = pageIndexMaps[p + 2];
                    foreach (KeyValuePair<string, int> kv in m0)
                    {
                        int i1;
                        int i2;
                        if (m1.TryGetValue(kv.Key, out i1) && m2.TryGetValue(kv.Key, out i2))
                        {
                            int i0 = kv.Value;
                            bool strictlyDownScroll = (i0 > i1 && i1 > i2);
                            bool strictlyUpScroll = (i0 < i1 && i1 < i2);
                            if (!strictlyDownScroll && !strictlyUpScroll)
                            {
                                staticLines.Add(kv.Key);
                            }
                        }
                    }
                }
            }

            // Rule 2: Across every consecutive pair of distinct pages, identify pinned-position lines
            // (identical top index, identical bottom offset in lower half, or opposite/small jitter vs >=2-line scroll shift)
            for (int p = 0; p < pagesNorm.Count - 1; p++)
            {
                List<string> a = pagesNorm[p];
                List<string> b = pagesNorm[p + 1];
                Dictionary<string, int> mapA = pageIndexMaps[p];
                Dictionary<string, int> mapB = pageIndexMaps[p + 1];

                // Find dominant non-zero scroll delta (|d| >= 2) if present
                Dictionary<int, int> shiftVotes = new Dictionary<int, int>();
                int dominantShift = 0;
                int dominantVotes = 0;
                foreach (KeyValuePair<string, int> kv in mapA)
                {
                    int ib;
                    if (!mapB.TryGetValue(kv.Key, out ib)) continue;
                    int delta = ib - kv.Value;
                    if (Math.Abs(delta) >= 2)
                    {
                        int curVotes;
                        if (!shiftVotes.TryGetValue(delta, out curVotes)) curVotes = 0;
                        curVotes++;
                        shiftVotes[delta] = curVotes;
                        if (curVotes > dominantVotes)
                        {
                            dominantVotes = curVotes;
                            dominantShift = delta;
                        }
                    }
                }

                int lenA = a.Count;
                int lenB = b.Count;
                foreach (KeyValuePair<string, int> kv in mapA)
                {
                    int ib;
                    if (!mapB.TryGetValue(kv.Key, out ib)) continue;
                    int ia = kv.Value;
                    int delta = ib - ia;

                    bool sameTopIdx = (delta == 0);
                    int botA = lenA - 1 - ia;
                    int botB = lenB - 1 - ib;
                    bool sameBottomPinned = (botA == botB) && (ia >= lenA / 2) && (ib >= lenB / 2);

                    // Sidebar item jittered by +-1 while main content scrolled by >= 2 lines in the other direction
                    bool smallJitterVsRealScroll = false;
                    if (dominantVotes >= 1 && Math.Abs(dominantShift) >= 2 && Math.Abs(delta) == 1)
                    {
                        if ((dominantShift < 0 && delta > 0) || (dominantShift > 0 && delta < 0))
                        {
                            smallJitterVsRealScroll = true;
                        }
                    }

                    if (sameTopIdx || sameBottomPinned || smallJitterVsRealScroll)
                    {
                        staticLines.Add(kv.Key);
                    }
                }
            }

            return staticLines;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunUiaReadableTextScanManaged(UiaReadableTextScanState state)
        {
            if (state == null || state.CancelRequested || state.Clock.ElapsedMilliseconds >= state.BudgetMs)
            {
                return;
            }

            const int MaxUiaChars = 12000;
            int totalChars = 0;

            try
            {
                AutomationElement root = null;
                try { root = AutomationElement.FromHandle(state.Hwnd); } catch { root = null; }

                if (root != null && !state.CancelRequested && state.Clock.ElapsedMilliseconds < state.BudgetMs)
                {
                    TryExtractElementReadableTextManaged(root, state.Lines, ref totalChars, MaxUiaChars);
                }

                // Check focused element belonging to the target window (instant O(1) for editors, Notepad, terminals)
                if (totalChars < 80 && !state.CancelRequested && state.Clock.ElapsedMilliseconds < state.BudgetMs)
                {
                    AutomationElement focused = null;
                    try { focused = AutomationElement.FocusedElement; } catch { focused = null; }
                    if (focused != null)
                    {
                        bool samePid = false;
                        try
                        {
                            object pidObj = focused.GetCurrentPropertyValue(AutomationElement.ProcessIdProperty, true);
                            if (pidObj is int && state.TargetPid != 0 && (int)pidObj == (int)state.TargetPid)
                            {
                                samePid = true;
                            }
                        }
                        catch
                        {
                            samePid = false;
                        }

                        if (samePid)
                        {
                            TryExtractElementReadableTextManaged(focused, state.Lines, ref totalChars, MaxUiaChars);
                        }
                    }
                }

                // Bounded shallow walk ONLY for non-Chromium/non-heavy-DOM native windows when root/focused had < 80 chars
                if (totalChars < 80 && !state.SkipDeepTree && root != null &&
                    !state.CancelRequested && state.Clock.ElapsedMilliseconds < state.BudgetMs)
                {
                    TreeWalker walker = TreeWalker.ControlViewWalker;
                    Queue<AutomationElement> queue = new Queue<AutomationElement>(32);
                    Queue<int> depths = new Queue<int>(32);
                    List<UiaPositionedText> textBlocks = new List<UiaPositionedText>(32);

                    queue.Enqueue(root);
                    depths.Enqueue(0);
                    int visited = 0;

                    while (queue.Count > 0 && visited < 64 && totalChars < MaxUiaChars)
                    {
                        if (state.CancelRequested || state.Clock.ElapsedMilliseconds >= state.BudgetMs) break;

                        AutomationElement cur = queue.Dequeue();
                        int depth = depths.Dequeue();
                        visited++;

                        if (depth > 0)
                        {
                            bool isOffscreen = false;
                            bool isPassword = false;
                            ControlType ct = null;
                            try
                            {
                                object offObj = cur.GetCurrentPropertyValue(AutomationElement.IsOffscreenProperty, true);
                                if (offObj is bool && (bool)offObj) isOffscreen = true;
                                object pwObj = cur.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true);
                                if (pwObj is bool && (bool)pwObj) isPassword = true;
                                object ctObj = cur.GetCurrentPropertyValue(AutomationElement.ControlTypeProperty, true);
                                ct = ctObj as ControlType;
                            }
                            catch
                            {
                                continue;
                            }

                            if (isOffscreen || isPassword) continue;

                            if (ct == ControlType.Document || ct == ControlType.Edit)
                            {
                                TryExtractElementReadableTextManaged(cur, state.Lines, ref totalChars, MaxUiaChars);
                            }
                            else if (ct == ControlType.Text)
                            {
                                string txtName = null;
                                System.Windows.Rect rect = System.Windows.Rect.Empty;
                                try
                                {
                                    object nameObj = cur.GetCurrentPropertyValue(AutomationElement.NameProperty, true);
                                    txtName = nameObj as string;
                                    object rectObj = cur.GetCurrentPropertyValue(AutomationElement.BoundingRectangleProperty, true);
                                    if (rectObj is System.Windows.Rect) rect = (System.Windows.Rect)rectObj;
                                }
                                catch
                                {
                                    txtName = null;
                                }

                                string clean = NormalizeReadableLine(txtName, 600);
                                if (clean.Length >= 2)
                                {
                                    UiaPositionedText blk = new UiaPositionedText();
                                    blk.Top = rect.IsEmpty || double.IsNaN(rect.Top) ? 0.0 : rect.Top;
                                    blk.Left = rect.IsEmpty || double.IsNaN(rect.Left) ? 0.0 : rect.Left;
                                    blk.Text = clean;
                                    textBlocks.Add(blk);
                                }
                            }
                        }

                        if (depth >= 6) continue;

                        AutomationElement child = null;
                        try { child = walker.GetFirstChild(cur); } catch { child = null; }
                        int sibCount = 0;
                        while (child != null && sibCount < 24 && visited + queue.Count < 80)
                        {
                            if (state.CancelRequested || state.Clock.ElapsedMilliseconds >= state.BudgetMs) break;
                            queue.Enqueue(child);
                            depths.Enqueue(depth + 1);
                            sibCount++;
                            try { child = walker.GetNextSibling(child); } catch { child = null; }
                        }
                    }

                    if (textBlocks.Count > 0 && totalChars < MaxUiaChars)
                    {
                        textBlocks.Sort(delegate(UiaPositionedText a, UiaPositionedText b)
                        {
                            int rowA = (int)Math.Round(a.Top / 14.0);
                            int rowB = (int)Math.Round(b.Top / 14.0);
                            if (rowA != rowB) return rowA.CompareTo(rowB);
                            return a.Left.CompareTo(b.Left);
                        });

                        for (int i = 0; i < textBlocks.Count && totalChars < MaxUiaChars; i++)
                        {
                            state.Lines.Add(textBlocks[i].Text);
                            totalChars += textBlocks[i].Text.Length + 1;
                        }
                    }
                }
            }
            catch
            {
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool TryExtractElementReadableTextManaged(
            AutomationElement el,
            List<string> dest,
            ref int totalChars,
            int maxTotalChars)
        {
            if (el == null || totalChars >= maxTotalChars) return false;

            try
            {
                object pwObj = el.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true);
                if (pwObj is bool && (bool)pwObj)
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }

            try
            {
                object patObj;
                if (el.TryGetCurrentPattern(TextPattern.Pattern, out patObj))
                {
                    TextPattern tp = patObj as TextPattern;
                    if (tp != null)
                    {
                        System.Windows.Automation.Text.TextPatternRange docRange = tp.DocumentRange;
                        if (docRange != null)
                        {
                            int remain = maxTotalChars - totalChars;
                            if (remain > 0)
                            {
                                string docText = docRange.GetText(Math.Min(12000, remain));
                                if (!string.IsNullOrWhiteSpace(docText))
                                {
                                    int before = dest.Count;
                                    AppendSplitReadableLines(docText, dest, ref totalChars, maxTotalChars);
                                    return dest.Count > before;
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
            }

            try
            {
                object patObj;
                if (el.TryGetCurrentPattern(ValuePattern.Pattern, out patObj))
                {
                    ValuePattern vp = patObj as ValuePattern;
                    if (vp != null)
                    {
                        string valText = vp.Current.Value;
                        if (!string.IsNullOrWhiteSpace(valText))
                        {
                            int before = dest.Count;
                            AppendSplitReadableLines(valText, dest, ref totalChars, maxTotalChars);
                            return dest.Count > before;
                        }
                    }
                }
            }
            catch
            {
            }

            return false;
        }

        private static void AppendSplitReadableLines(string rawText, List<string> dest, ref int totalChars, int maxTotalChars)
        {
            if (string.IsNullOrEmpty(rawText) || totalChars >= maxTotalChars) return;
            string[] split = rawText.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < split.Length && totalChars < maxTotalChars; i++)
            {
                string clean = NormalizeReadableLine(split[i], 800);
                if (clean.Length == 0) continue;
                dest.Add(clean);
                totalChars += clean.Length + 1;
            }
        }

        private static List<string> CombineUiaAndOcrReadableLines(List<string> uiaLines, List<string> ocrLines)
        {
            bool hasUia = (uiaLines != null && uiaLines.Count > 0);
            bool hasOcr = (ocrLines != null && ocrLines.Count > 0);
            if (!hasUia && !hasOcr) return new List<string>(0);
            if (!hasUia) return new List<string>(ocrLines);
            if (!hasOcr) return new List<string>(uiaLines);

            int uiaChars = 0;
            for (int i = 0; i < uiaLines.Count; i++)
            {
                if (!string.IsNullOrEmpty(uiaLines[i])) uiaChars += uiaLines[i].Length;
            }

            // Use UIA as primary only when it produced a rich multi-line document; otherwise keep full-screen OCR order primary
            bool uiaPrimary = (uiaLines.Count >= 4 && uiaChars >= 160);
            List<string> primary = uiaPrimary ? uiaLines : ocrLines;
            List<string> secondary = uiaPrimary ? ocrLines : uiaLines;

            List<string> combined = new List<string>(primary.Count + secondary.Count);
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            StringBuilder primaryNormBlob = new StringBuilder(Math.Min(16000, primary.Count * 48));

            for (int i = 0; i < primary.Count; i++)
            {
                string line = NormalizeReadableLine(primary[i], 800);
                if (line.Length == 0) continue;
                combined.Add(line);
                string norm = NormalizeLineForOverlap(line);
                if (norm.Length > 0)
                {
                    seen.Add(norm);
                    if (primaryNormBlob.Length > 0) primaryNormBlob.Append('\n');
                    primaryNormBlob.Append(norm);
                }
            }

            string primaryBlobStr = primaryNormBlob.ToString();
            for (int i = 0; i < secondary.Count; i++)
            {
                string line = NormalizeReadableLine(secondary[i], 800);
                if (line.Length == 0) continue;
                string norm = NormalizeLineForOverlap(line);
                if (norm.Length == 0 || seen.Contains(norm)) continue;
                if (norm.Length >= 24 && primaryBlobStr.IndexOf(norm, StringComparison.Ordinal) >= 0) continue;

                seen.Add(norm);
                combined.Add(line);
            }

            return combined;
        }

        private static void SplitPageIntoNormalizedLines(string pageText, out List<string> rawLines, out List<string> normLines)
        {
            rawLines = new List<string>(48);
            normLines = new List<string>(48);
            if (string.IsNullOrEmpty(pageText)) return;

            string[] split = pageText.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < split.Length; i++)
            {
                string clean = NormalizeReadableLine(split[i], 1000);
                if (clean.Length == 0) continue;
                string norm = NormalizeLineForOverlap(clean);
                if (norm.Length == 0) continue;
                rawLines.Add(clean);
                normLines.Add(norm);
            }
        }

        private static string NormalizeReadableLine(string text, int maxLen)
        {
            if (string.IsNullOrEmpty(text) || maxLen <= 0) return string.Empty;

            StringBuilder sb = new StringBuilder(Math.Min(text.Length, maxLen));
            bool prevSpace = false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '\r' || ch == '\n' || ch == '\t' || ch == '\u00A0' || ch == '\u202F')
                {
                    ch = ' ';
                }
                else if (ch < 32 || ch == 0x7F)
                {
                    continue;
                }

                if (ch == ' ')
                {
                    if (sb.Length == 0 || prevSpace) continue;
                    prevSpace = true;
                }
                else
                {
                    prevSpace = false;
                }

                sb.Append(ch);
                if (sb.Length >= maxLen) break;
            }
            return sb.ToString().Trim();
        }

        private static string NormalizeLineForOverlap(string line)
        {
            if (string.IsNullOrEmpty(line)) return string.Empty;
            string clean = NormalizeReadableLine(line, 1000);
            if (clean.Length == 0) return string.Empty;
            return clean.ToLowerInvariant();
        }

        private static bool IsSubsequenceAtTail(List<string> mergedNorm, List<string> pageNorm, int pageStartIdx)
        {
            int remLen = pageNorm.Count - pageStartIdx;
            if (remLen <= 0 || mergedNorm.Count < remLen) return false;
            int searchFrom = Math.Max(0, mergedNorm.Count - Math.Max(remLen + 12, 80));
            int lastStart = mergedNorm.Count - remLen;
            for (int s = lastStart; s >= searchFrom; s--)
            {
                bool allMatch = true;
                for (int k = 0; k < remLen; k++)
                {
                    if (!string.Equals(mergedNorm[s + k], pageNorm[pageStartIdx + k], StringComparison.Ordinal))
                    {
                        allMatch = false;
                        break;
                    }
                }
                if (allMatch) return true;
            }
            return false;
        }

        private static int FindSuffixPrefixOverlap(
            List<string> mergedNorm,
            int mergedEffectiveCount,
            List<string> pageNorm,
            int pageStartIdx,
            int maxWindow)
        {
            if (mergedEffectiveCount <= 0 || pageStartIdx >= pageNorm.Count) return 0;
            int remPage = pageNorm.Count - pageStartIdx;
            int maxLen = Math.Min(Math.Min(mergedEffectiveCount, remPage), maxWindow);
            for (int len = maxLen; len >= 1; len--)
            {
                int mStart = mergedEffectiveCount - len;
                bool match = true;
                for (int k = 0; k < len; k++)
                {
                    if (!string.Equals(mergedNorm[mStart + k], pageNorm[pageStartIdx + k], StringComparison.Ordinal))
                    {
                        match = false;
                        break;
                    }
                }
                if (match) return len;
            }
            return 0;
        }

        private static int FindPageSuffixMergedPrefixOverlap(
            List<string> pageNorm,
            int pageStartIdx,
            List<string> mergedNorm,
            int mergedPrefixOffset,
            int maxWindow)
        {
            int remPage = pageNorm.Count - pageStartIdx;
            int remMerged = mergedNorm.Count - mergedPrefixOffset;
            if (remPage <= 0 || remMerged <= 0) return 0;
            int maxLen = Math.Min(Math.Min(remPage, remMerged), maxWindow);
            for (int len = maxLen; len >= 1; len--)
            {
                int pStart = pageNorm.Count - len;
                bool match = true;
                for (int k = 0; k < len; k++)
                {
                    if (!string.Equals(pageNorm[pStart + k], mergedNorm[mergedPrefixOffset + k], StringComparison.Ordinal))
                    {
                        match = false;
                        break;
                    }
                }
                if (match) return len;
            }
            return 0;
        }

        private static int CountNonEmptyLines(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int count = 0;
            string[] split = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < split.Length; i++)
            {
                if (!string.IsNullOrWhiteSpace(split[i])) count++;
            }
            return count;
        }

        // =====================================================================
        // Browser Address Bar URL Extraction via UIA3 (No Clipboard / No Esc)
        // =====================================================================
        private sealed class AddressBarScanState
        {
            public readonly IntPtr Hwnd;
            public readonly string ProcName;
            public readonly int WinTop;
            public readonly bool HasWinRect;
            public string BestUrl = "";
            public volatile bool CancelRequested;

            public AddressBarScanState(IntPtr hwnd, string procName, int winTop, bool hasWinRect)
            {
                Hwnd = hwnd;
                ProcName = procName;
                WinTop = winTop;
                HasWinRect = hasWinRect;
            }
        }

        public static string TryGetBrowserAddressBarUrl(IntPtr hwnd)
        {
            IntPtr target = hwnd;
            if (target == IntPtr.Zero || !NativeMethods.IsWindow(target) || IsOwnProcessWindow(target))
            {
                target = ResolveTargetForegroundHwnd();
            }
            if (target == IntPtr.Zero) return "";

            try
            {
                if (NativeMethods.IsIconic(target)) return "";
            }
            catch
            {
                return "";
            }

            string procName = GetProcessNameByHwndSafe(target);
            NativeMethods.RECT winRect;
            bool hasWinRect = false;
            int winTop = 0;
            try
            {
                hasWinRect = NativeMethods.GetWindowRect(target, out winRect);
                if (hasWinRect) winTop = winRect.Top;
            }
            catch
            {
                hasWinRect = false;
            }

            AddressBarScanState state = new AddressBarScanState(target, procName, winTop, hasWinRect);
            UiaWorkerJob job = FgUiaLane.Enqueue(delegate(UiaWorkerContext ctx)
            {
                ScanBrowserAddressBarOnWorker(ctx, state);
            });

            bool completed = job.WaitAndRelease(280, CancellationToken.None);
            if (!completed)
            {
                state.CancelRequested = true;
            }

            return state.BestUrl ?? "";
        }

        private static void ScanBrowserAddressBarOnWorker(UiaWorkerContext ctx, AddressBarScanState state)
        {
            if (state.CancelRequested) return;

            if (IsChromiumOrElectronWindow(state.Hwnd, state.ProcName))
            {
                WakeChromiumAccessibility(state.Hwnd);
            }
            if (state.CancelRequested) return;

            if (ctx.NativeReady && ctx.Uia != null && ctx.AddrEditCond != null && ctx.AddrCacheReq != null)
            {
                if (TryScanBrowserAddressBarNative(ctx, state))
                {
                    return;
                }
            }

            if (state.CancelRequested) return;
            ScanBrowserAddressBarManagedFallback(state);
        }

        private static bool TryScanBrowserAddressBarNative(UiaWorkerContext ctx, AddressBarScanState state)
        {
            INativeUIAutomationElement root = null;
            INativeUIAutomationElementArray arr = null;
            try
            {
                if (ctx.Uia.ElementFromHandle(state.Hwnd, out root) != 0 || root == null || state.CancelRequested)
                {
                    return false;
                }

                if (root.FindAllBuildCache(UIA_TreeScope_Descendants, ctx.AddrEditCond, ctx.AddrCacheReq, out arr) != 0 || arr == null)
                {
                    return false;
                }

                int count = 0;
                if (arr.get_Length(out count) != 0 || count <= 0)
                {
                    return true;
                }
                if (count > 32) count = 32;

                string bestUrl = "";
                int bestScore = int.MinValue;

                for (int i = 0; i < count; i++)
                {
                    if (state.CancelRequested) break;
                    INativeUIAutomationElement el = null;
                    try
                    {
                        if (arr.GetElement(i, out el) != 0 || el == null) continue;

                        int isOffscreenInt = 0;
                        if (el.get_CachedIsOffscreen(out isOffscreenInt) == 0 && isOffscreenInt != 0) continue;

                        int isPasswordInt = 0;
                        if (el.get_CachedIsPassword(out isPasswordInt) == 0 && isPasswordInt != 0) continue;

                        UiaTagRect rect;
                        if (el.get_CachedBoundingRectangle(out rect) != 0) continue;

                        int width = rect.right - rect.left;
                        int height = rect.bottom - rect.top;
                        int relTop = state.HasWinRect ? (rect.top - state.WinTop) : rect.top;
                        if (width < 80 || height < 10 || height > 96 || relTop < -16 || relTop >= 180)
                        {
                            continue;
                        }

                        string rawVal = GetCachedNativeStringProperty(el, UIA_ValueValuePropertyId);
                        if (string.IsNullOrEmpty(rawVal)) continue;

                        string cleanVal = CleanAddressBarUrlValue(rawVal);
                        if (cleanVal.Length == 0) continue;

                        string name = null;
                        string autoId = null;
                        el.get_CachedName(out name);
                        el.get_CachedAutomationId(out autoId);

                        int score = ScoreAddressBarCandidate(name, autoId, cleanVal, width);
                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestUrl = cleanVal;
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        ReleaseComSafe(el);
                    }
                }

                if (bestScore > 0 && !string.IsNullOrEmpty(bestUrl))
                {
                    state.BestUrl = bestUrl;
                }
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                ReleaseComSafe(arr);
                ReleaseComSafe(root);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ScanBrowserAddressBarManagedFallback(AddressBarScanState state)
        {
            if (state.CancelRequested) return;
            AutomationElement root = null;
            try
            {
                root = AutomationElement.FromHandle(state.Hwnd);
            }
            catch
            {
                return;
            }
            if (root == null || state.CancelRequested) return;

            CacheRequest cr = new CacheRequest();
            cr.TreeScope = TreeScope.Element;
            cr.AutomationElementMode = AutomationElementMode.None;
            cr.Add(AutomationElement.NameProperty);
            cr.Add(AutomationElement.AutomationIdProperty);
            cr.Add(AutomationElement.BoundingRectangleProperty);
            cr.Add(AutomationElement.IsOffscreenProperty);
            cr.Add(AutomationElement.IsPasswordProperty);
            cr.Add(ValuePattern.ValueProperty);

            AutomationElementCollection found = null;
            try
            {
                using (cr.Activate())
                {
                    found = root.FindAll(TreeScope.Descendants, GetEditControlCondition());
                }
            }
            catch
            {
                return;
            }
            if (found == null || found.Count == 0 || state.CancelRequested) return;

            int count = Math.Min(found.Count, 32);
            string bestUrl = "";
            int bestScore = int.MinValue;

            for (int i = 0; i < count; i++)
            {
                if (state.CancelRequested) break;
                AutomationElement el;
                try { el = found[i]; } catch { continue; }
                if (el == null) continue;

                if (GetCachedBool(el, AutomationElement.IsOffscreenProperty, false)) continue;
                if (GetCachedBool(el, AutomationElement.IsPasswordProperty, false)) continue;

                System.Windows.Rect rect = GetCachedRect(el);
                if (rect.IsEmpty || double.IsNaN(rect.Top) || double.IsInfinity(rect.Top)) continue;
                int relTop = state.HasWinRect ? ((int)rect.Top - state.WinTop) : (int)rect.Top;
                if (rect.Width < 80.0 || rect.Height < 10.0 || rect.Height > 96.0 || relTop < -16 || relTop >= 180)
                {
                    continue;
                }

                string rawVal = GetCachedString(el, ValuePattern.ValueProperty);
                if (string.IsNullOrEmpty(rawVal)) continue;

                string cleanVal = CleanAddressBarUrlValue(rawVal);
                if (cleanVal.Length == 0) continue;

                string name = GetCachedString(el, AutomationElement.NameProperty);
                string autoId = GetCachedString(el, AutomationElement.AutomationIdProperty);
                int score = ScoreAddressBarCandidate(name, autoId, cleanVal, (int)rect.Width);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestUrl = cleanVal;
                }
            }

            if (bestScore > 0 && !string.IsNullOrEmpty(bestUrl))
            {
                state.BestUrl = bestUrl;
            }
        }

        private static string CleanAddressBarUrlValue(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            StringBuilder sb = new StringBuilder(Math.Min(raw.Length, 1024));
            for (int i = 0; i < raw.Length && sb.Length < 1024; i++)
            {
                char ch = raw[i];
                if (ch < 32) continue;
                sb.Append(ch);
            }
            return sb.ToString().Trim();
        }

        private static int ScoreAddressBarCandidate(string name, string autoId, string val, int width)
        {
            int score = 0;
            if (!string.IsNullOrEmpty(name))
            {
                if (name.IndexOf("address", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("адрес", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("url", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("search or enter", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    score += 100;
                }
            }
            if (!string.IsNullOrEmpty(autoId))
            {
                if (autoId.IndexOf("url", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    autoId.IndexOf("address", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    autoId.IndexOf("omnibox", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    score += 80;
                }
            }

            if (val.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                val.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                val.StartsWith("opera://", StringComparison.OrdinalIgnoreCase) ||
                val.StartsWith("chrome://", StringComparison.OrdinalIgnoreCase) ||
                val.StartsWith("edge://", StringComparison.OrdinalIgnoreCase) ||
                val.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
                val.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                score += 60;
            }
            else if (val.IndexOf(' ') < 0 && (val.IndexOf('.') > 0 || val.StartsWith("localhost", StringComparison.OrdinalIgnoreCase)))
            {
                score += 45;
            }

            if (width >= 200) score += 10;
            return score;
        }

        // =====================================================================
        // Visible Windows Summary (MAIN before POPUP, Max 16 MAIN, No Elevation in Compact)
        // =====================================================================
        private sealed class VisibleWindowEntry
        {
            public IntPtr Hwnd;
            public string Proc;
            public string Title;
            public bool IsActive;
            public bool IsMinimized;
            public bool IsMaximized;
            public bool IsPopup;
            public bool IsElevated;
            public int Width;
            public int Height;
            public int ZOrder;
        }

        private static IntPtr ResolveEffectiveForegroundForCache()
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg == IntPtr.Zero || IsOwnProcessWindow(fg))
            {
                IntPtr saved = LastExternalHwnd;
                if (saved != IntPtr.Zero && NativeMethods.IsWindowVisible(saved))
                {
                    return saved;
                }
            }
            return fg;
        }

        public static string ListVisibleWindowsSummary()
        {
            IntPtr effectiveFg = ResolveEffectiveForegroundForCache();
            long nowMs = UptimeClock.ElapsedMilliseconds;
            int startGen;

            lock (WindowListCacheLock)
            {
                if (_windowListCacheValue != null &&
                    _windowListCacheFgHwnd == effectiveFg &&
                    nowMs >= _windowListCacheTimeMs &&
                    (ulong)(nowMs - _windowListCacheTimeMs) <= WindowListCacheTtlMs)
                {
                    return _windowListCacheValue;
                }
                if (_windowListCacheFgHwnd != effectiveFg)
                {
                    _windowListCacheValue = null;
                    _windowListCacheTimeMs = -60000L;
                    _windowListCacheFgHwnd = IntPtr.Zero;
                }
                startGen = _windowListCacheGen;
            }

            List<VisibleWindowEntry> entries = CollectVisibleWindowEntries(effectiveFg, 60, true);
            if (entries.Count == 0)
            {
                const string noWindows = "(no visible windows)";
                lock (WindowListCacheLock)
                {
                    if (_windowListCacheGen == startGen)
                    {
                        _windowListCacheValue = noWindows;
                        _windowListCacheTimeMs = UptimeClock.ElapsedMilliseconds;
                        _windowListCacheFgHwnd = effectiveFg;
                    }
                }
                return noWindows;
            }

            // Sort [MAIN] strictly BEFORE [POPUP], preserving Z-order within each bucket
            entries.Sort(delegate(VisibleWindowEntry a, VisibleWindowEntry b)
            {
                if (a.IsPopup != b.IsPopup)
                {
                    return a.IsPopup ? 1 : -1;
                }
                return a.ZOrder.CompareTo(b.ZOrder);
            });

            List<VisibleWindowEntry> selected = new List<VisibleWindowEntry>(MaxMainWindowsInSummary + MaxPopupWindowsInSummary);
            int mainCount = 0;
            int popupCount = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                VisibleWindowEntry e = entries[i];
                if (!e.IsPopup)
                {
                    if (mainCount < MaxMainWindowsInSummary)
                    {
                        selected.Add(e);
                        mainCount++;
                    }
                }
                else
                {
                    if (popupCount < MaxPopupWindowsInSummary)
                    {
                        selected.Add(e);
                        popupCount++;
                    }
                }
            }

            if (selected.Count == 0)
            {
                const string noSelected = "(no visible windows)";
                lock (WindowListCacheLock)
                {
                    if (_windowListCacheGen == startGen)
                    {
                        _windowListCacheValue = noSelected;
                        _windowListCacheTimeMs = UptimeClock.ElapsedMilliseconds;
                        _windowListCacheFgHwnd = effectiveFg;
                    }
                }
                return noSelected;
            }

            StringBuilder sb = new StringBuilder(selected.Count * 84);
            for (int i = 0; i < selected.Count; i++)
            {
                VisibleWindowEntry e = selected[i];
                if (i > 0) sb.Append('\n');
                sb.Append('#');
                sb.Append(i + 1);
                sb.Append(' ');
                if (e.IsActive) sb.Append("[ACTIVE] ");
                sb.Append("hwnd=");
                sb.Append(e.Hwnd.ToInt64());
                sb.Append(' ');
                if (!string.IsNullOrEmpty(e.Proc))
                {
                    sb.Append(SanitizeInline(e.Proc, 48));
                    sb.Append(": ");
                }
                sb.Append(SanitizeInline(e.Title, 90));

                if (e.IsPopup)
                {
                    sb.Append(" [POPUP ");
                }
                else
                {
                    sb.Append(" [MAIN ");
                }
                sb.Append(e.Width);
                sb.Append('x');
                sb.Append(e.Height);
                sb.Append(']');

                if (e.IsMaximized) sb.Append(" [MAXIMIZED]");
                if (e.IsMinimized) sb.Append(" [MINIMIZED]");
                if (e.IsElevated) sb.Append(" [ADMIN/UIPI]");
            }

            string summary = sb.ToString();
            lock (WindowListCacheLock)
            {
                if (_windowListCacheGen == startGen)
                {
                    _windowListCacheValue = summary;
                    _windowListCacheTimeMs = UptimeClock.ElapsedMilliseconds;
                    _windowListCacheFgHwnd = effectiveFg;
                }
            }
            return summary;
        }

        public static string GetOpenAppNamesCompact(int maxChars)
        {
            if (maxChars <= 0) maxChars = 120;
            if (maxChars > 512) maxChars = 512;

            // Do NOT call IsWindowElevated inside GetOpenAppNamesCompact (fast & zero token probing)
            List<VisibleWindowEntry> entries = CollectVisibleWindowEntries(IntPtr.Zero, 48, false);
            if (entries.Count == 0) return "";

            entries.Sort(delegate(VisibleWindowEntry a, VisibleWindowEntry b)
            {
                if (a.IsPopup != b.IsPopup) return a.IsPopup ? 1 : -1;
                return a.ZOrder.CompareTo(b.ZOrder);
            });

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            StringBuilder sb = new StringBuilder(maxChars);
            for (int i = 0; i < entries.Count; i++)
            {
                string proc = entries[i].Proc;
                if (string.IsNullOrEmpty(proc)) continue;
                if (string.Equals(proc, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)) continue;
                if (!seen.Add(proc)) continue;

                int addLen = (sb.Length > 0 ? 2 : 0) + proc.Length;
                if (sb.Length + addLen > maxChars) break;
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(proc);
            }

            return sb.ToString();
        }

        private static List<VisibleWindowEntry> CollectVisibleWindowEntries(IntPtr effectiveFg, int maxCollect, bool checkElevation)
        {
            List<VisibleWindowEntry> list = new List<VisibleWindowEntry>(40);
            HashSet<string> seenUwpTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int zCounter = 0;

            try
            {
                NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
                {
                    if (!NativeMethods.IsWindowVisible(hWnd)) return true;

                    try
                    {
                        if (NativeMethods.IsWindowCloaked(hWnd)) return true;
                    }
                    catch
                    {
                    }

                    string title = GetWindowTitleSafe(hWnd);
                    if (title.Length == 0 || IsIgnoredWindowTitle(title)) return true;
                    if (title.IndexOf('\r') >= 0 || title.IndexOf('\n') >= 0)
                    {
                        title = title.Replace('\r', ' ').Replace('\n', ' ').Trim();
                        if (title.Length == 0) return true;
                    }

                    uint pid;
                    NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
                    if ((int)pid == CurrentProcessId) return true;

                    bool iconic = NativeMethods.IsIconic(hWnd);
                    int w = 0;
                    int h = 0;
                    bool hasRect = false;
                    NativeMethods.RECT rect;
                    if (NativeMethods.GetWindowRect(hWnd, out rect))
                    {
                        hasRect = true;
                        w = Math.Max(0, rect.Right - rect.Left);
                        h = Math.Max(0, rect.Bottom - rect.Top);
                        if (!iconic && (w <= 1 || h <= 1))
                        {
                            return true;
                        }
                    }

                    string proc = GetProcessNameByPidSafe(pid);
                    if (IsIgnoredProcess(proc)) return true;

                    // Avoid duplicate UWP host + ApplicationFrameHost pairs with identical title
                    bool isFrameHost = string.Equals(proc, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase);
                    if (isFrameHost && seenUwpTitles.Contains(title) && hWnd != effectiveFg)
                    {
                        return true;
                    }
                    seenUwpTitles.Add(title);

                    bool zoomed = false;
                    try { zoomed = !iconic && NativeMethods.IsZoomed(hWnd); } catch { }

                    IntPtr owner = IntPtr.Zero;
                    uint style = 0u;
                    int exStyle = 0;
                    try { owner = NativeMethods.GetWindow(hWnd, NativeMethods.GW_OWNER); } catch { }
                    try { style = unchecked((uint)NativeMethods.GetWindowStyle(hWnd).ToInt64()); } catch { }
                    try { exStyle = unchecked((int)NativeMethods.GetWindowExStyle(hWnd).ToInt64()); } catch { }

                    bool hasPopupStyle = (style & NativeMethods.WS_POPUP) != 0u;
                    bool isToolWindow = (exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0;
                    bool isSmallVisible = !iconic && hasRect && w < 600 && h < 450;
                    bool isLargeMainFrameless = zoomed || (!iconic && hasRect && w >= 750 && h >= 500);
                    bool isPopup = (owner != IntPtr.Zero) ||
                                   isToolWindow ||
                                   IsPopupLikeTitle(title) ||
                                   isSmallVisible ||
                                   (hasPopupStyle && !isLargeMainFrameless && !iconic);

                    bool isElevated = false;
                    if (checkElevation)
                    {
                        try { isElevated = NativeMethods.IsWindowElevated(hWnd); } catch { }
                    }

                    VisibleWindowEntry entry = new VisibleWindowEntry();
                    entry.Hwnd = hWnd;
                    entry.Proc = proc ?? "";
                    entry.Title = title;
                    entry.IsActive = (effectiveFg != IntPtr.Zero && hWnd == effectiveFg);
                    entry.IsMinimized = iconic;
                    entry.IsMaximized = zoomed;
                    entry.IsPopup = isPopup;
                    entry.IsElevated = isElevated;
                    entry.Width = w;
                    entry.Height = h;
                    entry.ZOrder = zCounter++;

                    list.Add(entry);
                    return list.Count < maxCollect;
                }, IntPtr.Zero);
            }
            catch
            {
            }

            return list;
        }

        private static bool IsPopupLikeTitle(string title)
        {
            if (string.IsNullOrEmpty(title)) return false;
            if (title.IndexOf("запрашивает разрешение", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (title.IndexOf("разрешение", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (title.IndexOf("requests permission", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (title.IndexOf("permission", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // =====================================================================
        // Taskbar X-Ray (30s Cache, Dedicated SkydiveTaskbarUiaWorker, Multi-Monitor Tray)
        // =====================================================================
        public static string TryGetCachedTaskbarSummary()
        {
            CaptureViewport vp = GetLastCaptureViewport();
            IntPtr effectiveFg = ResolveEffectiveForegroundForCache();
            long nowMs = UptimeClock.ElapsedMilliseconds;
            int startGen;
            lock (TaskbarCacheLock)
            {
                if (_taskbarCacheValue != null &&
                    _taskbarCacheFgHwnd == effectiveFg &&
                    nowMs >= _taskbarCacheTimeMs &&
                    (nowMs - _taskbarCacheTimeMs) <= TaskbarCacheTtlMs &&
                    ViewportsEqual(_taskbarCacheViewport, vp))
                {
                    return _taskbarCacheValue;
                }
                if (_taskbarCacheFgHwnd != effectiveFg)
                {
                    _taskbarCacheValue = null;
                    _taskbarCacheTimeMs = -60000L;
                    _taskbarCacheFgHwnd = IntPtr.Zero;
                }
                startGen = _taskbarCacheGen;
            }

            // Kick off a single non-blocking refresh on SkydiveTaskbarUiaWorker so the next call hits cache
            TriggerBackgroundTaskbarRefresh(vp, effectiveFg, startGen);
            return null;
        }

        private static void TriggerBackgroundTaskbarRefresh(CaptureViewport vp, IntPtr effectiveFg, int startGen)
        {
            if (Interlocked.CompareExchange(ref _taskbarBgRefreshActive, 1, 0) != 0)
            {
                return;
            }

            List<IntPtr> trayHwnds = CollectTaskbarHwndsForViewport(vp);
            if (trayHwnds.Count == 0)
            {
                Interlocked.Exchange(ref _taskbarBgRefreshActive, 0);
                return;
            }

            Stopwatch sw = Stopwatch.StartNew();
            TaskbarScanState scanState = new TaskbarScanState(trayHwnds, vp, 320, sw);
            try
            {
                TaskbarUiaLane.Enqueue(delegate(UiaWorkerContext ctx)
                {
                    try
                    {
                        InspectTaskbarButtonsOnWorker(ctx, scanState);
                        string summary = FormatTaskbarSummaryFromState(scanState);
                        if (!string.IsNullOrEmpty(summary))
                        {
                            lock (TaskbarCacheLock)
                            {
                                if (_taskbarCacheGen == startGen)
                                {
                                    _taskbarCacheValue = summary;
                                    _taskbarCacheTimeMs = UptimeClock.ElapsedMilliseconds;
                                    _taskbarCacheViewport = vp;
                                    _taskbarCacheFgHwnd = effectiveFg;
                                }
                            }
                        }
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _taskbarBgRefreshActive, 0);
                    }
                });
            }
            catch
            {
                Interlocked.Exchange(ref _taskbarBgRefreshActive, 0);
            }
        }

        public static string GetTaskbarAppsSummary(int timeoutMs)
        {
            CaptureViewport vp = GetLastCaptureViewport();
            IntPtr effectiveFg = ResolveEffectiveForegroundForCache();
            long nowMs = UptimeClock.ElapsedMilliseconds;
            int startGen;
            lock (TaskbarCacheLock)
            {
                if (_taskbarCacheValue != null &&
                    _taskbarCacheFgHwnd == effectiveFg &&
                    nowMs >= _taskbarCacheTimeMs &&
                    (nowMs - _taskbarCacheTimeMs) <= TaskbarCacheTtlMs &&
                    ViewportsEqual(_taskbarCacheViewport, vp))
                {
                    return _taskbarCacheValue;
                }
                if (_taskbarCacheFgHwnd != effectiveFg)
                {
                    _taskbarCacheValue = null;
                    _taskbarCacheTimeMs = -60000L;
                    _taskbarCacheFgHwnd = IntPtr.Zero;
                }
                startGen = _taskbarCacheGen;
            }

            if (timeoutMs <= 0) timeoutMs = 250;
            if (timeoutMs < 20) timeoutMs = 20;
            if (timeoutMs > 3000) timeoutMs = 3000;

            Stopwatch totalSw = Stopwatch.StartNew();
            List<IntPtr> trayHwnds = CollectTaskbarHwndsForViewport(vp);
            if (trayHwnds.Count == 0)
            {
                return "(no taskbar)";
            }

            TaskbarScanState scanState = new TaskbarScanState(trayHwnds, vp, timeoutMs, totalSw);
            UiaWorkerJob job = TaskbarUiaLane.Enqueue(delegate(UiaWorkerContext ctx)
            {
                InspectTaskbarButtonsOnWorker(ctx, scanState);
            });

            int waitBudget = timeoutMs - (int)totalSw.ElapsedMilliseconds - 4;
            if (waitBudget < 10) waitBudget = 10;
            bool completed = job.WaitAndRelease(waitBudget, CancellationToken.None);
            if (!completed)
            {
                scanState.CancelRequested = true;
            }

            string summary = FormatTaskbarSummaryFromState(scanState);
            if (string.IsNullOrEmpty(summary))
            {
                return "(no taskbar apps)";
            }

            lock (TaskbarCacheLock)
            {
                if (_taskbarCacheGen == startGen)
                {
                    _taskbarCacheValue = summary;
                    _taskbarCacheTimeMs = UptimeClock.ElapsedMilliseconds;
                    _taskbarCacheViewport = vp;
                    _taskbarCacheFgHwnd = effectiveFg;
                }
            }

            return summary;
        }

        private static List<IntPtr> CollectTaskbarHwndsForViewport(CaptureViewport vp)
        {
            List<IntPtr> matching = new List<IntPtr>(2);
            List<IntPtr> all = new List<IntPtr>(4);

            try
            {
                IntPtr primary = FindWindowW("Shell_TrayWnd", null);
                if (primary != IntPtr.Zero)
                {
                    all.Add(primary);
                    if (WindowIntersectsViewport(primary, vp))
                    {
                        matching.Add(primary);
                    }
                }

                IntPtr secondary = IntPtr.Zero;
                int guard = 0;
                while (guard < 8)
                {
                    guard++;
                    secondary = FindWindowExW(IntPtr.Zero, secondary, "Shell_SecondaryTrayWnd", null);
                    if (secondary == IntPtr.Zero) break;
                    all.Add(secondary);
                    if (WindowIntersectsViewport(secondary, vp))
                    {
                        matching.Add(secondary);
                    }
                }
            }
            catch
            {
            }

            return matching.Count > 0 ? matching : all;
        }

        private static bool WindowIntersectsViewport(IntPtr hwnd, CaptureViewport vp)
        {
            try
            {
                NativeMethods.RECT r;
                if (!NativeMethods.GetWindowRect(hwnd, out r)) return false;
                int vpRight = vp.Left + vp.Width;
                int vpBottom = vp.Top + vp.Height;
                return r.Right > vp.Left && r.Left < vpRight && r.Bottom > vp.Top && r.Top < vpBottom;
            }
            catch
            {
                return false;
            }
        }

        private static string FormatTaskbarSummaryFromState(TaskbarScanState scanState)
        {
            List<TaskbarAppEntry> entries;
            lock (scanState.ResultLock)
            {
                entries = new List<TaskbarAppEntry>(scanState.Items);
            }

            if (entries.Count == 0)
            {
                return "";
            }

            entries.Sort(delegate(TaskbarAppEntry a, TaskbarAppEntry b)
            {
                int cmp = a.X1000.CompareTo(b.X1000);
                if (cmp != 0) return cmp;
                return a.Y1000.CompareTo(b.Y1000);
            });

            StringBuilder sb = new StringBuilder(entries.Count * 36);
            for (int i = 0; i < entries.Count; i++)
            {
                if (i > 0) sb.Append('\n');
                sb.Append('[');
                sb.Append(entries[i].X1000);
                sb.Append(',');
                sb.Append(entries[i].Y1000);
                sb.Append("] ");
                sb.Append(entries[i].Name);
            }
            return sb.ToString();
        }

        private struct TaskbarAppEntry
        {
            public int X1000;
            public int Y1000;
            public string Name;
        }

        private sealed class TaskbarScanState
        {
            public readonly List<IntPtr> TrayHwnds;
            public readonly CaptureViewport Viewport;
            public readonly int SoftBudgetMs;
            public readonly Stopwatch Timer;
            public readonly object ResultLock = new object();
            public readonly List<TaskbarAppEntry> Items = new List<TaskbarAppEntry>(24);
            public volatile bool CancelRequested;

            public TaskbarScanState(List<IntPtr> trayHwnds, CaptureViewport viewport, int timeoutMs, Stopwatch timer)
            {
                TrayHwnds = trayHwnds;
                Viewport = viewport;
                SoftBudgetMs = timeoutMs > 16 ? (timeoutMs - 6) : timeoutMs;
                Timer = timer;
            }

            public bool IsOverBudget()
            {
                return CancelRequested || Timer.ElapsedMilliseconds >= SoftBudgetMs;
            }
        }

        private static void InspectTaskbarButtonsOnWorker(UiaWorkerContext ctx, TaskbarScanState state)
        {
            if (state.IsOverBudget()) return;

            if (ctx.NativeReady && ctx.Uia != null && ctx.TaskbarBtnCond != null && ctx.TaskbarCacheReq != null)
            {
                if (TryInspectTaskbarButtonsNativeUia(ctx.Uia, ctx.TaskbarBtnCond, ctx.TaskbarCacheReq, state))
                {
                    return;
                }
            }

            if (state.IsOverBudget()) return;
            InspectTaskbarButtonsManagedFallback(state);
        }

        private static bool TryInspectTaskbarButtonsNativeUia(
            INativeUIAutomation uia,
            INativeUIAutomationCondition cond,
            INativeUIAutomationCacheRequest cr,
            TaskbarScanState state)
        {
            if (state.IsOverBudget()) return true;

            bool anySucceeded = false;
            for (int t = 0; t < state.TrayHwnds.Count; t++)
            {
                if (state.IsOverBudget()) break;
                IntPtr trayHwnd = state.TrayHwnds[t];
                if (trayHwnd == IntPtr.Zero) continue;

                IntPtr bridgeHwnd = IntPtr.Zero;
                try
                {
                    bridgeHwnd = FindWindowExW(
                        trayHwnd,
                        IntPtr.Zero,
                        "Windows.UI.Composition.DesktopWindowContentBridge",
                        null);
                }
                catch
                {
                    bridgeHwnd = IntPtr.Zero;
                }

                if (bridgeHwnd != IntPtr.Zero)
                {
                    int added = ScanNativeTaskbarRoot(uia, cond, cr, bridgeHwnd, state);
                    if (added > 0)
                    {
                        anySucceeded = true;
                        continue;
                    }
                    if (state.IsOverBudget()) return true;
                }

                int trayAdded = ScanNativeTaskbarRoot(uia, cond, cr, trayHwnd, state);
                if (trayAdded >= 0)
                {
                    anySucceeded = true;
                }
            }

            return anySucceeded;
        }

        private static int ScanNativeTaskbarRoot(
            INativeUIAutomation uia,
            INativeUIAutomationCondition cond,
            INativeUIAutomationCacheRequest cr,
            IntPtr rootHwnd,
            TaskbarScanState state)
        {
            INativeUIAutomationElement root = null;
            INativeUIAutomationElementArray arr = null;
            try
            {
                int hrRoot = uia.ElementFromHandle(rootHwnd, out root);
                if (hrRoot != 0 || root == null || state.IsOverBudget())
                {
                    return -1;
                }

                int hrFind = root.FindAllBuildCache(UIA_TreeScope_Descendants, cond, cr, out arr);
                if (hrFind != 0 || arr == null || state.CancelRequested)
                {
                    return -1;
                }

                int count = 0;
                if (arr.get_Length(out count) != 0 || count <= 0)
                {
                    return 0;
                }
                if (count > 80) count = 80;

                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int added = 0;
                int vpLeft = state.Viewport.Left;
                int vpTop = state.Viewport.Top;
                int vpRight = vpLeft + state.Viewport.Width;
                int vpBottom = vpTop + state.Viewport.Height;

                for (int i = 0; i < count; i++)
                {
                    if (state.CancelRequested) break;

                    INativeUIAutomationElement el = null;
                    try
                    {
                        if (arr.GetElement(i, out el) != 0 || el == null) continue;

                        int isOffscreenInt = 0;
                        if (el.get_CachedIsOffscreen(out isOffscreenInt) == 0 && isOffscreenInt != 0)
                        {
                            continue;
                        }

                        UiaTagRect rect;
                        if (el.get_CachedBoundingRectangle(out rect) != 0) continue;

                        int width = rect.right - rect.left;
                        int height = rect.bottom - rect.top;
                        if (width <= 1 || height <= 1 ||
                            rect.right <= vpLeft || rect.bottom <= vpTop ||
                            rect.left >= vpRight || rect.top >= vpBottom)
                        {
                            continue;
                        }

                        string autoId = null;
                        string className = null;
                        string rawName = null;
                        el.get_CachedAutomationId(out autoId);
                        el.get_CachedClassName(out className);
                        el.get_CachedName(out rawName);

                        if (TryAddTaskbarButtonCandidate(
                            autoId ?? "",
                            className ?? "",
                            rawName ?? "",
                            (double)rect.left,
                            (double)rect.top,
                            (double)width,
                            (double)height,
                            state,
                            seen))
                        {
                            added++;
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        ReleaseComSafe(el);
                    }
                }

                return added;
            }
            catch
            {
                return -1;
            }
            finally
            {
                ReleaseComSafe(arr);
                ReleaseComSafe(root);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void InspectTaskbarButtonsManagedFallback(TaskbarScanState state)
        {
            if (state.IsOverBudget()) return;

            CacheRequest cr = CreateTaskbarCacheRequest();
            Condition cond = GetTaskbarButtonCondition();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            double vpLeft = (double)state.Viewport.Left;
            double vpTop = (double)state.Viewport.Top;
            double vpRight = vpLeft + (double)state.Viewport.Width;
            double vpBottom = vpTop + (double)state.Viewport.Height;

            for (int t = 0; t < state.TrayHwnds.Count; t++)
            {
                if (state.IsOverBudget()) break;
                IntPtr trayHwnd = state.TrayHwnds[t];
                if (trayHwnd == IntPtr.Zero) continue;

                AutomationElement root = null;
                try
                {
                    root = AutomationElement.FromHandle(trayHwnd);
                }
                catch
                {
                    continue;
                }

                if (root == null || state.IsOverBudget()) continue;

                AutomationElementCollection found = null;
                try
                {
                    using (cr.Activate())
                    {
                        found = root.FindAll(TreeScope.Descendants, cond);
                    }
                }
                catch
                {
                    continue;
                }

                if (found == null || found.Count == 0 || state.CancelRequested) continue;

                int count = Math.Min(found.Count, 80);
                for (int i = 0; i < count; i++)
                {
                    if (state.CancelRequested) break;

                    AutomationElement el;
                    try
                    {
                        el = found[i];
                    }
                    catch
                    {
                        continue;
                    }
                    if (el == null) continue;

                    bool isOffscreen = GetCachedBool(el, AutomationElement.IsOffscreenProperty, false);
                    if (isOffscreen) continue;

                    System.Windows.Rect rect = GetCachedRect(el);
                    bool isRectValid = !rect.IsEmpty &&
                                       !double.IsNaN(rect.Left) && !double.IsInfinity(rect.Left) &&
                                       !double.IsNaN(rect.Top) && !double.IsInfinity(rect.Top) &&
                                       rect.Width > 1.0 && rect.Height > 1.0 &&
                                       rect.Right > vpLeft && rect.Bottom > vpTop &&
                                       rect.Left < vpRight && rect.Top < vpBottom;
                    if (!isRectValid) continue;

                    string autoId = GetCachedString(el, AutomationElement.AutomationIdProperty);
                    string className = GetCachedString(el, AutomationElement.ClassNameProperty);
                    string rawName = GetCachedString(el, AutomationElement.NameProperty);

                    TryAddTaskbarButtonCandidate(
                        autoId,
                        className,
                        rawName,
                        rect.Left,
                        rect.Top,
                        rect.Width,
                        rect.Height,
                        state,
                        seen);
                }
            }
        }

        private static bool TryAddTaskbarButtonCandidate(
            string autoId,
            string className,
            string rawName,
            double left,
            double top,
            double width,
            double height,
            TaskbarScanState state,
            HashSet<string> seen)
        {
            if (IsTaskbarChromeButton(autoId, className, rawName))
            {
                return false;
            }

            int windowCount;
            string cleanName = CleanTaskbarAppName(rawName, out windowCount);
            if (cleanName.Length == 0) return false;
            if (IsTaskbarChromeName(cleanName)) return false;

            string taggedName;
            if (windowCount <= 0)
            {
                taggedName = cleanName + " (pinned)";
            }
            else if (windowCount == 1)
            {
                taggedName = cleanName + " (1 win)";
            }
            else
            {
                taggedName = cleanName + " (" + windowCount + " wins - use window hwnd!)";
            }

            double cx = (left + width * 0.5) - state.Viewport.Left;
            double cy = (top + height * 0.5) - state.Viewport.Top;
            int x1000 = ClampInt((int)Math.Round(cx * 1000.0 / (double)state.Viewport.Width), 0, 1000);
            int y1000 = ClampInt((int)Math.Round(cy * 1000.0 / (double)state.Viewport.Height), 0, 1000);

            string dedupKey = x1000 + "," + y1000 + "|" + cleanName;
            if (!seen.Add(dedupKey)) return false;

            TaskbarAppEntry entry;
            entry.X1000 = x1000;
            entry.Y1000 = y1000;
            entry.Name = taggedName;

            lock (state.ResultLock)
            {
                if (state.Items.Count < 32)
                {
                    state.Items.Add(entry);
                    return true;
                }
            }
            return false;
        }

        private static CacheRequest CreateTaskbarCacheRequest()
        {
            CacheRequest cr = new CacheRequest();
            cr.TreeScope = TreeScope.Element;
            cr.AutomationElementMode = AutomationElementMode.None;
            cr.Add(AutomationElement.NameProperty);
            cr.Add(AutomationElement.AutomationIdProperty);
            cr.Add(AutomationElement.ClassNameProperty);
            cr.Add(AutomationElement.BoundingRectangleProperty);
            cr.Add(AutomationElement.IsOffscreenProperty);
            return cr;
        }

        private static bool IsTaskbarChromeButton(string autoId, string className, string rawName)
        {
            if (string.IsNullOrEmpty(rawName)) return true;

            if (!string.IsNullOrEmpty(className))
            {
                if (className.StartsWith("SystemTray.", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            if (!string.IsNullOrEmpty(autoId))
            {
                if (string.Equals(autoId, "StartButton", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(autoId, "SearchButton", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(autoId, "TaskViewButton", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(autoId, "WidgetsButton", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(autoId, "SystemTrayIcon", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(autoId, "ShowDesktopButton", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(autoId, "NotificationCenterButton", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(autoId, "OverflowButton", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(autoId, "ChatButton", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return IsTaskbarChromeName(rawName.Trim());
        }

        private static bool IsTaskbarChromeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;

            if (StartsWithToken(name, "Пуск") ||
                StartsWithToken(name, "Поиск") ||
                StartsWithToken(name, "Представление задач") ||
                StartsWithToken(name, "Часы") ||
                StartsWithToken(name, "Сеть") ||
                StartsWithToken(name, "Батарея") ||
                StartsWithToken(name, "Мощность") ||
                StartsWithToken(name, "Том") ||
                StartsWithToken(name, "Звук") ||
                StartsWithToken(name, "Динамики") ||
                StartsWithToken(name, "Индикатор ввода") ||
                StartsWithToken(name, "Конфиденциальность") ||
                StartsWithToken(name, "Показать скрытые") ||
                StartsWithToken(name, "Показать рабочий стол") ||
                StartsWithToken(name, "Уведомления") ||
                StartsWithToken(name, "Мини-приложения") ||
                StartsWithToken(name, "Погода"))
            {
                return true;
            }

            if (StartsWithToken(name, "Start") ||
                StartsWithToken(name, "Search") ||
                StartsWithToken(name, "Task View") ||
                StartsWithToken(name, "System Clock") ||
                StartsWithToken(name, "Clock") ||
                StartsWithToken(name, "Network") ||
                StartsWithToken(name, "Battery") ||
                StartsWithToken(name, "Power") ||
                StartsWithToken(name, "Volume") ||
                StartsWithToken(name, "Speakers") ||
                StartsWithToken(name, "Input Indicator") ||
                StartsWithToken(name, "Privacy") ||
                StartsWithToken(name, "Show Hidden") ||
                StartsWithToken(name, "Show Desktop") ||
                StartsWithToken(name, "Notifications") ||
                StartsWithToken(name, "Widgets") ||
                StartsWithToken(name, "DeskDive"))
            {
                return true;
            }

            return false;
        }

        private static bool StartsWithToken(string text, string prefix)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(prefix)) return false;
            if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            if (text.Length == prefix.Length) return true;
            return !char.IsLetterOrDigit(text[prefix.Length]);
        }

        private static int ParseTaskbarWindowCount(string rawName)
        {
            if (string.IsNullOrEmpty(rawName)) return 0;

            int colonIdx = rawName.IndexOf("запущенных окон:", StringComparison.OrdinalIgnoreCase);
            if (colonIdx >= 0)
            {
                int n = ReadFirstIntAfter(rawName, colonIdx + "запущенных окон:".Length);
                if (n > 0) return n;
            }

            int ruIdx = rawName.IndexOf("запущен", StringComparison.OrdinalIgnoreCase);
            if (ruIdx > 0)
            {
                int n = ReadLastIntBefore(rawName, ruIdx);
                if (n > 0) return n;
            }

            int enIdx = rawName.IndexOf("running window", StringComparison.OrdinalIgnoreCase);
            if (enIdx > 0)
            {
                int n = ReadLastIntBefore(rawName, enIdx);
                if (n > 0) return n;
            }

            return 0;
        }

        private static int ReadFirstIntAfter(string s, int startIdx)
        {
            int i = startIdx;
            while (i < s.Length && !char.IsDigit(s[i]))
            {
                if (i - startIdx > 8) return 0;
                i++;
            }
            if (i >= s.Length) return 0;
            int val = 0;
            while (i < s.Length && char.IsDigit(s[i]))
            {
                val = val * 10 + (s[i] - '0');
                if (val > 99) return 99;
                i++;
            }
            return val;
        }

        private static int ReadLastIntBefore(string s, int endIdx)
        {
            int i = endIdx - 1;
            while (i >= 0 && (s[i] == ' ' || s[i] == '\u00A0' || s[i] == '\t'))
            {
                i--;
            }
            if (i < 0 || !char.IsDigit(s[i])) return 0;

            int endDigit = i;
            while (i >= 0 && char.IsDigit(s[i]))
            {
                i--;
            }
            int startDigit = i + 1;
            int val = 0;
            for (int k = startDigit; k <= endDigit; k++)
            {
                val = val * 10 + (s[k] - '0');
                if (val > 99) return 99;
            }
            return val;
        }

        private static string CleanTaskbarAppName(string rawName, out int windowCount)
        {
            windowCount = 0;
            if (string.IsNullOrEmpty(rawName)) return "";

            string s = SanitizeInline(rawName, 140);
            if (s.Length == 0) return "";

            windowCount = ParseTaskbarWindowCount(s);

            if (s.StartsWith("Приложение ", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring("Приложение ".Length).TrimStart();
            }
            else if (s.StartsWith("App ", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring("App ".Length).TrimStart();
            }

            int emDashIdx = s.IndexOf('\u2014');
            if (emDashIdx > 0)
            {
                s = s.Substring(0, emDashIdx).TrimEnd();
            }
            else
            {
                int enDashIdx = s.IndexOf('\u2013');
                if (enDashIdx > 0)
                {
                    s = s.Substring(0, enDashIdx).TrimEnd();
                }
            }

            int dashSepIdx = s.LastIndexOf(" - ", StringComparison.Ordinal);
            if (dashSepIdx > 0)
            {
                string tail = s.Substring(dashSepIdx + 3).Trim();
                if (tail.IndexOf("running window", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    tail.IndexOf("запущен", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    string.Equals(tail, "pinned", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(tail, "закреплено", StringComparison.OrdinalIgnoreCase))
                {
                    s = s.Substring(0, dashSepIdx).TrimEnd();
                }
            }

            s = StripTrailingSuffixIgnoreCase(s, " (закреплено)");
            s = StripTrailingSuffixIgnoreCase(s, " закреплено");
            s = StripTrailingSuffixIgnoreCase(s, " (pinned)");
            s = StripTrailingSuffixIgnoreCase(s, " pinned");

            return SanitizeInline(s, 56);
        }

        private static string StripTrailingSuffixIgnoreCase(string text, string suffix)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(suffix)) return text;
            if (text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return text.Substring(0, text.Length - suffix.Length).TrimEnd();
            }
            return text;
        }

        // =====================================================================
        // Foreground UIA3 Inspection (CUIAutomation8 + BFS Fallback + Blind Cache)
        // =====================================================================
        private sealed class RawAnchor
        {
            public int X1000;
            public int Y1000;
            public int W1000;
            public int H1000;
            public string Source; // "UIA" or "OCR"
            public string Role;
            public string AutoId;
            public string Label;
            public string ValueText;
            public int PriorityBucket; // 0=UIA-priority, 1=UIA-normal, 2=OCR-top, 3=OCR-body, 4=UIA-chrome
        }

        private sealed class UiaScanState
        {
            public readonly IntPtr TargetHwnd;
            public readonly string ProcName;
            public readonly CaptureViewport Viewport;
            public readonly int MaxItems;
            public readonly int NormalCollectCap;
            public readonly int SoftBudgetMs;
            public readonly bool UseBudgetedBfs;
            public readonly Stopwatch Timer;
            public readonly object ResultLock = new object();
            public readonly List<RawAnchor> PriorityItems = new List<RawAnchor>(16);
            public readonly List<RawAnchor> NormalItems = new List<RawAnchor>(96);
            public readonly List<RawAnchor> BottomNormalItems = new List<RawAnchor>(24);
            public readonly List<RawAnchor> ChromeItems = new List<RawAnchor>(8);
            public int BodyContentItemsCount;
            public volatile bool CancelRequested;
            public volatile bool ScanStarted;
            public volatile bool IsSaturated;

            public UiaScanState(IntPtr hwnd, string procName, CaptureViewport viewport, int maxItems, int timeoutMs, Stopwatch timer, bool useBudgetedBfs)
            {
                TargetHwnd = hwnd;
                ProcName = procName;
                Viewport = viewport;
                MaxItems = maxItems;
                NormalCollectCap = Math.Max(maxItems * 2, 96);
                UseBudgetedBfs = useBudgetedBfs;
                int rawSoft = timeoutMs > 24 ? (timeoutMs - 10) : timeoutMs;
                SoftBudgetMs = useBudgetedBfs ? Math.Min(rawSoft, HeavyBfsHardBudgetMs) : rawSoft;
                Timer = timer;
            }

            public bool IsOverBudget()
            {
                return CancelRequested || Timer.ElapsedMilliseconds >= SoftBudgetMs;
            }
        }

        public static string InspectForegroundUiElements(int maxItems, int timeoutMs)
        {
            if (maxItems <= 0) maxItems = MaxMarks;
            if (maxItems > 200) maxItems = 200;
            if (timeoutMs <= 0) timeoutMs = 450;
            if (timeoutMs < 20) timeoutMs = 20;
            if (timeoutMs > 3000) timeoutMs = 3000;

            Stopwatch totalSw = Stopwatch.StartNew();

            IntPtr targetHwnd = ResolveTargetForegroundHwnd();
            if (targetHwnd == IntPtr.Zero)
            {
                return "(no foreground window)";
            }

            uint targetPid;
            NativeMethods.GetWindowThreadProcessId(targetHwnd, out targetPid);
            string procName = GetProcessNameByPidSafe(targetPid);
            if (string.IsNullOrEmpty(procName)) procName = "unknown";
            string winTitle = GetWindowTitleSafe(targetHwnd);
            bool isTargetIconic = false;
            try { isTargetIconic = NativeMethods.IsIconic(targetHwnd); } catch { isTargetIconic = false; }

            CaptureViewport vp = ResolveCaptureViewportForWindow(targetHwnd);
            SetLastCaptureViewport(vp);

            bool blindCached = !isTargetIconic && IsHwndSlowOrBlindCached(targetHwnd, procName);
            bool isChromium = IsChromiumOrElectronWindow(targetHwnd, procName);
            bool useBudgetedBfs = IsHeavyDomOrQtWindow(targetHwnd, procName);
            List<RawAnchor> anchors = new List<RawAnchor>(maxItems);

            if (!blindCached && !isTargetIconic)
            {
                UiaScanState state = new UiaScanState(targetHwnd, procName, vp, maxItems, timeoutMs, totalSw, useBudgetedBfs);
                UiaWorkerJob job = FgUiaLane.Enqueue(delegate(UiaWorkerContext ctx)
                {
                    RunForegroundUiaScanOnWorker(ctx, state);
                });

                int effectiveWaitCap = useBudgetedBfs ? Math.Min(timeoutMs, HeavyBfsWaitCapMs) : timeoutMs;
                int waitBudget = effectiveWaitCap - (int)totalSw.ElapsedMilliseconds - 6;
                if (waitBudget < 15) waitBudget = 15;
                bool completed = job.WaitAndRelease(waitBudget, CancellationToken.None);
                if (!completed)
                {
                    state.CancelRequested = true;
                }

                CollectOrderedAnchors(state, maxItems, anchors);
                int bodyUiaCount = CountBodyUiaAnchors(anchors);
                bool isBrowserOrWebView = isChromium || IsBrowserOrWebViewProcessName(procName);
                bool effectiveUiaFound = isBrowserOrWebView
                    ? (bodyUiaCount >= MinBodyUiaToSkipOcr && completed)
                    : (useBudgetedBfs
                        ? (GetNonChromeItemCount(state) > 0 && (completed || anchors.Count >= 5))
                        : (anchors.Count > 0 && (completed || anchors.Count >= 5)));

                if (effectiveUiaFound)
                {
                    ClearHwndSlowOrBlind(targetHwnd, procName);
                }
                else if (NativeMethods.IsWindow(targetHwnd))
                {
                    // Cache immediately on 1st timeout OR 0-item scan without completion gating
                    RecordHwndSlowOrBlind(targetHwnd, procName, !completed, anchors.Count);
                }
            }

            totalSw.Stop();

            if (anchors.Count > 0)
            {
                MergeAndPublishMarks(anchors, null, vp.Width, vp.Height);
            }

            StringBuilder sb = new StringBuilder(Math.Max(128, anchors.Count * 56));
            sb.Append("FG: ");
            sb.Append(SanitizeInline(procName, 48));
            sb.Append(" | ");
            sb.Append(SanitizeInline(winTitle, 64));
            sb.Append(" (");
            sb.Append(anchors.Count);
            sb.Append(" items, ");
            sb.Append(totalSw.ElapsedMilliseconds);
            sb.Append(blindCached ? "ms, blind-cache)" : "ms)");

            if (anchors.Count == 0)
            {
                sb.Append("\n(no interactive UIA elements)");
                return sb.ToString();
            }

            for (int i = 0; i < anchors.Count; i++)
            {
                RawAnchor a = anchors[i];
                sb.Append('\n');
                sb.Append(i + 1);
                sb.Append(". [");
                sb.Append(a.X1000);
                sb.Append(',');
                sb.Append(a.Y1000);
                sb.Append("] ");
                sb.Append(a.Role);
                if (!string.IsNullOrEmpty(a.AutoId) && (a.Role == "Text" || string.IsNullOrEmpty(a.Label) || a.PriorityBucket == 0))
                {
                    sb.Append('#');
                    sb.Append(SanitizeInline(a.AutoId, 32));
                }
                if (!string.IsNullOrEmpty(a.Label))
                {
                    sb.Append(" \"");
                    sb.Append(a.Label);
                    sb.Append('"');
                }
                if (!string.IsNullOrEmpty(a.ValueText))
                {
                    sb.Append(" (val=");
                    sb.Append(a.ValueText);
                    sb.Append(')');
                }
            }

            return sb.ToString();
        }

        private static void RunForegroundUiaScanOnWorker(UiaWorkerContext ctx, UiaScanState state)
        {
            if (state.IsOverBudget()) return;

            state.ScanStarted = true;

            if (IsChromiumOrElectronWindow(state.TargetHwnd, state.ProcName))
            {
                WakeChromiumAccessibility(state.TargetHwnd);
            }
            if (state.IsOverBudget()) return;

            if (ctx.NativeReady && ctx.Uia != null && ctx.FgInteractiveCond != null && ctx.FgFastCacheReq != null)
            {
                // For Chromium/Electron/Qt windows (antigravity, code, opera, chrome, msedge, discord, telegram),
                // NEVER call unbounded FindAllBuildCache(Descendants) which can hang 1.5-3.2s ignoring TransactionTimeout.
                // Use strictly budgeted ControlViewWalker BFS checking SoftBudgetMs/CancelRequested on EVERY node!
                if (state.UseBudgetedBfs)
                {
                    if (ctx.ControlWalker != null && ctx.FgBfsCacheReq != null)
                    {
                        RunForegroundNativeBfs(ctx, state, true);
                    }
                    return;
                }

                bool findAllOk = TryInspectForegroundNativeFindAll(ctx, state);
                int foundCount = GetTotalItemCount(state);

                long remainingMs = (long)state.SoftBudgetMs - state.Timer.ElapsedMilliseconds;
                if ((!findAllOk || foundCount == 0) && !state.CancelRequested && remainingMs >= 60L &&
                    ctx.ControlWalker != null && ctx.FgBfsCacheReq != null)
                {
                    RunForegroundNativeBfs(ctx, state, false);
                }
                return;
            }

            // Defense-in-depth managed UIA fallback (budgeted BFS for heavy DOM/Qt windows)
            if (state.UseBudgetedBfs)
            {
                InspectWindowManagedBfsFallback(state);
            }
            else
            {
                InspectWindowBulkManagedFallback(state);
            }
        }

        private static bool TryInspectForegroundNativeFindAll(UiaWorkerContext ctx, UiaScanState state)
        {
            INativeUIAutomationElement root = null;
            INativeUIAutomationElementArray arr = null;
            try
            {
                int hrRoot = ctx.Uia.ElementFromHandle(state.TargetHwnd, out root);
                if (hrRoot != 0 || root == null || state.IsOverBudget())
                {
                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "UIA3_ROOT_FAIL proc={0} hwnd={1} hr=0x{2:X8}",
                        state.ProcName,
                        state.TargetHwnd.ToInt64(),
                        hrRoot));
                    return false;
                }

                int hrFind = root.FindAllBuildCache(
                    UIA_TreeScope_Descendants,
                    ctx.FgInteractiveCond,
                    ctx.FgFastCacheReq,
                    out arr);

                if (hrFind != 0 || arr == null)
                {
                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "UIA3_FINDALL_FALLBACK proc={0} hwnd={1} hr=0x{2:X8}",
                        state.ProcName,
                        state.TargetHwnd.ToInt64(),
                        hrFind));
                    return false;
                }

                if (state.CancelRequested) return true;

                int totalFound = 0;
                if (arr.get_Length(out totalFound) != 0 || totalFound <= 0)
                {
                    return true;
                }

                HashSet<string> seenKeys = new HashSet<string>(StringComparer.Ordinal);
                int scanCap = Math.Min(totalFound, Math.Max(state.MaxItems * 10, 600));

                for (int i = 0; i < scanCap; i++)
                {
                    if (state.CancelRequested) break;

                    INativeUIAutomationElement el = null;
                    try
                    {
                        if (arr.GetElement(i, out el) != 0 || el == null) continue;
                        TryAddNativeElementAnchor(el, state, seenKeys);
                    }
                    catch
                    {
                    }
                    finally
                    {
                        ReleaseComSafe(el);
                    }
                }

                return true;
            }
            catch (COMException cex)
            {
                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "UIA3_FINDALL_COMEX proc={0} hwnd={1} hr=0x{2:X8}",
                    state.ProcName,
                    state.TargetHwnd.ToInt64(),
                    cex.ErrorCode));
                return false;
            }
            catch
            {
                return false;
            }
            finally
            {
                ReleaseComSafe(arr);
                ReleaseComSafe(root);
            }
        }

        private struct BfsNode
        {
            public INativeUIAutomationElement Element;
            public int Depth;
        }

        private static void RunForegroundNativeBfs(UiaWorkerContext ctx, UiaScanState state, bool isPrimaryHeavyBfs)
        {
            if (state.IsOverBudget()) return;

            Queue<BfsNode> queue = new Queue<BfsNode>(64);
            HashSet<string> seenKeys = new HashSet<string>(StringComparer.Ordinal);
            INativeUIAutomationElement root = null;

            try
            {
                long bfsDeadlineMs = isPrimaryHeavyBfs
                    ? Math.Min((long)state.SoftBudgetMs, (long)HeavyBfsHardBudgetMs)
                    : Math.Min((long)state.SoftBudgetMs, Math.Min((long)HeavyBfsHardBudgetMs, state.Timer.ElapsedMilliseconds + 140L));

                if (state.CancelRequested || state.Timer.ElapsedMilliseconds >= bfsDeadlineMs)
                {
                    return;
                }

                int hrRoot = ctx.Uia.ElementFromHandleBuildCache(state.TargetHwnd, ctx.FgBfsCacheReq, out root);
                if (hrRoot != 0 || root == null)
                {
                    if (state.CancelRequested || state.Timer.ElapsedMilliseconds >= bfsDeadlineMs) return;
                    hrRoot = ctx.Uia.ElementFromHandle(state.TargetHwnd, out root);
                }
                if (hrRoot != 0 || root == null) return;
                if (state.CancelRequested || state.Timer.ElapsedMilliseconds >= bfsDeadlineMs) return;

                BfsNode rootNode;
                rootNode.Element = root;
                rootNode.Depth = 0;
                queue.Enqueue(rootNode);
                root = null;

                int visited = 0;
                int faults = 0;

                while (queue.Count > 0 &&
                       visited < BfsMaxNodes &&
                       (visited + queue.Count) < BfsMaxNodes &&
                       !state.CancelRequested &&
                       !state.IsSaturated &&
                       state.Timer.ElapsedMilliseconds < bfsDeadlineMs)
                {
                    BfsNode cur = queue.Dequeue();
                    visited++;
                    try
                    {
                        if (cur.Depth < BfsMaxDepth &&
                            visited + queue.Count < BfsMaxNodes &&
                            !state.CancelRequested &&
                            !state.IsSaturated &&
                            state.Timer.ElapsedMilliseconds < bfsDeadlineMs)
                        {
                            INativeUIAutomationElement child = null;
                            try
                            {
                                int hrChild = ctx.ControlWalker.GetFirstChildElementBuildCache(cur.Element, ctx.FgBfsCacheReq, out child);
                                if (hrChild != 0)
                                {
                                    faults++;
                                    child = null;
                                }

                                int sibGuard = 0;
                                while (child != null &&
                                       visited + queue.Count < BfsMaxNodes &&
                                       !state.CancelRequested &&
                                       !state.IsSaturated &&
                                       state.Timer.ElapsedMilliseconds < bfsDeadlineMs &&
                                       sibGuard < BfsMaxSiblingsPerNode)
                                {
                                    sibGuard++;
                                    INativeUIAutomationElement currentChild = child;
                                    child = null;

                                    BfsNode nextNode;
                                    nextNode.Element = currentChild;
                                    nextNode.Depth = cur.Depth + 1;
                                    queue.Enqueue(nextNode);

                                    // Inspect cached properties immediately (0 IPC) so budget cutoffs keep all fetched nodes
                                    try
                                    {
                                        TryAddNativeElementAnchor(currentChild, state, seenKeys);
                                    }
                                    catch
                                    {
                                        faults++;
                                    }

                                    if (visited + queue.Count >= BfsMaxNodes ||
                                        state.CancelRequested ||
                                        state.IsSaturated ||
                                        state.Timer.ElapsedMilliseconds >= bfsDeadlineMs ||
                                        sibGuard >= BfsMaxSiblingsPerNode)
                                    {
                                        break;
                                    }

                                    INativeUIAutomationElement nextSib = null;
                                    try
                                    {
                                        int hrNext = ctx.ControlWalker.GetNextSiblingElementBuildCache(currentChild, ctx.FgBfsCacheReq, out nextSib);
                                        if (hrNext != 0)
                                        {
                                            faults++;
                                            nextSib = null;
                                        }
                                    }
                                    catch
                                    {
                                        faults++;
                                        nextSib = null;
                                    }
                                    child = nextSib;
                                }
                            }
                            catch
                            {
                                faults++;
                            }
                            finally
                            {
                                ReleaseComSafe(child);
                            }
                        }
                    }
                    catch
                    {
                        faults++;
                    }
                    finally
                    {
                        ReleaseComSafe(cur.Element);
                    }
                }

                if (faults > 0)
                {
                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "UIA3_BFS_DONE proc={0} visited={1} items={2} skipped_faults={3} ms={4}",
                        state.ProcName,
                        visited,
                        GetTotalItemCount(state),
                        faults,
                        state.Timer.ElapsedMilliseconds));
                }
            }
            catch
            {
            }
            finally
            {
                ReleaseComSafe(root);
                while (queue.Count > 0)
                {
                    BfsNode rem = queue.Dequeue();
                    ReleaseComSafe(rem.Element);
                }
            }
        }

        private static void TryAddNativeElementAnchor(
            INativeUIAutomationElement el,
            UiaScanState state,
            HashSet<string> seenKeys)
        {
            int ctrlTypeId = 0;
            if (el.get_CachedControlType(out ctrlTypeId) != 0) return;

            string autoId = null;
            string name = null;
            el.get_CachedAutomationId(out autoId);
            el.get_CachedName(out name);
            if (autoId == null) autoId = "";
            if (name == null) name = "";

            int isOffscreenInt = 0;
            bool isOffscreen = (el.get_CachedIsOffscreen(out isOffscreenInt) == 0 && isOffscreenInt != 0);

            int isEnabledInt = 1;
            bool isEnabled = (el.get_CachedIsEnabled(out isEnabledInt) != 0 || isEnabledInt != 0);

            int isPasswordInt = 0;
            bool isPassword = (el.get_CachedIsPassword(out isPasswordInt) == 0 && isPasswordInt != 0);

            int isFocusableInt = 0;
            bool isFocusable = (el.get_CachedIsKeyboardFocusable(out isFocusableInt) == 0 && isFocusableInt != 0);

            UiaTagRect rect;
            bool hasRect = (el.get_CachedBoundingRectangle(out rect) == 0);
            int width = hasRect ? (rect.right - rect.left) : 0;
            int height = hasRect ? (rect.bottom - rect.top) : 0;
            bool isRectValid = hasRect && width > 1 && height > 1;

            int vpLeft = state.Viewport.Left;
            int vpTop = state.Viewport.Top;
            int vpRight = vpLeft + state.Viewport.Width;
            int vpBottom = vpTop + state.Viewport.Height;

            bool isPriorityDisplay = IsPriorityTextId(autoId);
            bool isOnScreen = isRectValid &&
                              !isOffscreen &&
                              rect.right > vpLeft && rect.bottom > vpTop &&
                              rect.left < vpRight && rect.top < vpBottom;

            if (!isPriorityDisplay && (!isOnScreen || !isEnabled))
            {
                return;
            }

            string role;
            bool isPriority = false;
            bool isChrome = false;

            if (ctrlTypeId == UIA_TextControlTypeId || isPriorityDisplay)
            {
                if (!isPriorityDisplay && (autoId.Length == 0 || name.Length == 0 || !IsInterestingTextId(autoId)))
                {
                    return;
                }
                role = "Text";
                isPriority = isPriorityDisplay;
            }
            else if (ctrlTypeId == UIA_CustomControlTypeId)
            {
                if (!isFocusable || string.IsNullOrWhiteSpace(name))
                {
                    return;
                }
                role = "Custom";
            }
            else
            {
                role = GetInteractiveRoleNameById(ctrlTypeId);
                if (role == null) return;

                if (ctrlTypeId == UIA_EditControlTypeId ||
                    ctrlTypeId == UIA_DocumentControlTypeId ||
                    ctrlTypeId == UIA_ComboBoxControlTypeId)
                {
                    isPriority = true;
                }
                else if (IsWindowChromeControl(autoId, name))
                {
                    isChrome = true;
                }
            }

            // PRIVACY GATE: NEVER read ValueValue when IsPassword != 0 or IsOffscreen != 0
            string val = "";
            if (!isPassword && !isOffscreen)
            {
                if (ctrlTypeId == UIA_EditControlTypeId ||
                    ctrlTypeId == UIA_ComboBoxControlTypeId ||
                    ctrlTypeId == UIA_DocumentControlTypeId)
                {
                    val = GetCachedNativeStringProperty(el, UIA_ValueValuePropertyId);
                    if (val.Length > 0)
                    {
                        val = StripUrlQueryAndFragment(val, ctrlTypeId == UIA_DocumentControlTypeId);
                    }
                }
                else if (ctrlTypeId == UIA_CheckBoxControlTypeId)
                {
                    val = GetCachedNativeToggleState(el);
                }
            }

            string cleanName = SanitizeInline(name, 56);
            string cleanVal = SanitizeInline(val, 72);
            if (cleanName.Length == 0 && cleanVal.Length == 0 && autoId.Length == 0)
            {
                return;
            }
            if (cleanVal.Length > 0 && string.Equals(cleanVal, cleanName, StringComparison.OrdinalIgnoreCase))
            {
                cleanVal = "";
            }

            int x1000 = 0;
            int y1000 = 0;
            int w1000 = 0;
            int h1000 = 0;
            if (isRectValid)
            {
                double cx = (rect.left + width * 0.5) - vpLeft;
                double cy = (rect.top + height * 0.5) - vpTop;
                x1000 = ClampInt((int)Math.Round(cx * 1000.0 / (double)state.Viewport.Width), 0, 1000);
                y1000 = ClampInt((int)Math.Round(cy * 1000.0 / (double)state.Viewport.Height), 0, 1000);
                w1000 = ClampInt((int)Math.Round(width * 1000.0 / (double)state.Viewport.Width), 1, 1000);
                h1000 = ClampInt((int)Math.Round(height * 1000.0 / (double)state.Viewport.Height), 1, 1000);
            }

            string dedupKey = x1000 + "," + y1000 + "|" + role + "|" + cleanName + "|" + cleanVal;
            if (!seenKeys.Add(dedupKey)) return;

            RawAnchor anchor = new RawAnchor();
            anchor.X1000 = x1000;
            anchor.Y1000 = y1000;
            anchor.W1000 = w1000;
            anchor.H1000 = h1000;
            anchor.Source = "UIA";
            anchor.Role = role;
            anchor.AutoId = autoId;
            anchor.Label = cleanName.Length > 0 ? cleanName : (cleanVal.Length > 0 ? cleanVal : SanitizeInline(autoId, 32));
            anchor.ValueText = cleanVal;
            anchor.PriorityBucket = isPriority ? 0 : (isChrome ? 4 : 1);

            AddAnchorToScanState(state, anchor, isPriority, isChrome);
        }

        private static void AddAnchorToScanState(UiaScanState state, RawAnchor anchor, bool isPriority, bool isChrome)
        {
            lock (state.ResultLock)
            {
                if (isPriority)
                {
                    if (state.PriorityItems.Count < state.MaxItems) state.PriorityItems.Add(anchor);
                }
                else if (isChrome)
                {
                    if (state.ChromeItems.Count < 6) state.ChromeItems.Add(anchor);
                }
                else if (anchor.Y1000 >= BottomZoneMinY1000)
                {
                    if (state.BottomNormalItems.Count < 24) state.BottomNormalItems.Add(anchor);
                }
                else
                {
                    if (state.NormalItems.Count < state.NormalCollectCap) state.NormalItems.Add(anchor);
                }

                if (!isChrome && anchor.Y1000 >= BodyContentMinY1000)
                {
                    state.BodyContentItemsCount++;
                }

                if (state.UseBudgetedBfs)
                {
                    // Never allow top toolbar/tab-strip controls (Y1000 < 150) to saturate BFS
                    // before descending into actual content body controls.
                    int bodyNow = state.BodyContentItemsCount;
                    if (bodyNow >= HeavyBfsEarlyStopItems ||
                        (bodyNow >= HeavyBfsMinRichItems && state.Timer.ElapsedMilliseconds >= HeavyBfsEarlyStopAfterMs))
                    {
                        state.IsSaturated = true;
                    }
                }
                else if ((state.PriorityItems.Count + state.NormalItems.Count) >= state.MaxItems &&
                         state.BottomNormalItems.Count >= BottomZoneReservedSlots)
                {
                    state.IsSaturated = true;
                }
            }
        }

        private static string StripUrlQueryAndFragment(string text, bool isDocument)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string trimmed = text.Trim();
            bool looksLikeUrl = trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                                trimmed.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase) ||
                                trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ||
                                trimmed.StartsWith("chrome://", StringComparison.OrdinalIgnoreCase) ||
                                trimmed.StartsWith("opera://", StringComparison.OrdinalIgnoreCase) ||
                                trimmed.StartsWith("edge://", StringComparison.OrdinalIgnoreCase) ||
                                (isDocument && trimmed.IndexOf("://", StringComparison.Ordinal) > 0);

            if (!looksLikeUrl) return text;

            int qIdx = trimmed.IndexOf('?');
            int hIdx = trimmed.IndexOf('#');
            int cut = -1;
            if (qIdx >= 0 && hIdx >= 0) cut = Math.Min(qIdx, hIdx);
            else if (qIdx >= 0) cut = qIdx;
            else if (hIdx >= 0) cut = hIdx;

            return (cut >= 0) ? trimmed.Substring(0, cut) : trimmed;
        }

        private static string GetCachedNativeStringProperty(INativeUIAutomationElement el, int propId)
        {
            object valObj = null;
            try
            {
                if (el.GetCachedPropertyValue(propId, out valObj) == 0)
                {
                    string s = valObj as string;
                    if (!string.IsNullOrEmpty(s)) return s;
                }
            }
            catch
            {
            }
            finally
            {
                ReleaseComSafe(valObj);
            }
            return "";
        }

        private static string GetCachedNativeToggleState(INativeUIAutomationElement el)
        {
            object valObj = null;
            try
            {
                if (el.GetCachedPropertyValue(UIA_ToggleToggleStatePropertyId, out valObj) == 0 && valObj is int)
                {
                    int t = (int)valObj;
                    if (t == 0) return "Off";
                    if (t == 1) return "On";
                    if (t == 2) return "Indeterminate";
                }
            }
            catch
            {
            }
            finally
            {
                ReleaseComSafe(valObj);
            }
            return "";
        }

        private struct ManagedBfsNode
        {
            public AutomationElement Element;
            public int Depth;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void InspectWindowManagedBfsFallback(UiaScanState state)
        {
            if (state.IsOverBudget()) return;

            AutomationElement root = null;
            try
            {
                root = AutomationElement.FromHandle(state.TargetHwnd);
            }
            catch
            {
                return;
            }
            if (root == null || state.IsOverBudget()) return;

            CacheRequest cr = CreateBulkManagedCacheRequest();
            cr.AutomationElementMode = AutomationElementMode.Full;

            TreeWalker walker = TreeWalker.ControlViewWalker;
            Queue<ManagedBfsNode> queue = new Queue<ManagedBfsNode>(64);
            HashSet<string> seenKeys = new HashSet<string>(StringComparer.Ordinal);
            double vpLeft = (double)state.Viewport.Left;
            double vpTop = (double)state.Viewport.Top;
            double vpRight = vpLeft + (double)state.Viewport.Width;
            double vpBottom = vpTop + (double)state.Viewport.Height;
            long bfsDeadlineMs = Math.Min((long)state.SoftBudgetMs, (long)HeavyBfsHardBudgetMs);

            ManagedBfsNode rootNode;
            rootNode.Element = root;
            rootNode.Depth = 0;
            queue.Enqueue(rootNode);

            int visited = 0;
            while (queue.Count > 0 &&
                   visited < BfsMaxNodes &&
                   !state.CancelRequested &&
                   !state.IsSaturated &&
                   state.Timer.ElapsedMilliseconds < bfsDeadlineMs)
            {
                ManagedBfsNode cur = queue.Dequeue();
                visited++;

                if (cur.Depth >= BfsMaxDepth || visited + queue.Count >= BfsMaxNodes)
                {
                    continue;
                }

                AutomationElement child = null;
                try
                {
                    child = walker.GetFirstChild(cur.Element, cr);
                }
                catch
                {
                    child = null;
                }

                int sibGuard = 0;
                while (child != null &&
                       visited + queue.Count < BfsMaxNodes &&
                       !state.CancelRequested &&
                       !state.IsSaturated &&
                       state.Timer.ElapsedMilliseconds < bfsDeadlineMs &&
                       sibGuard < BfsMaxSiblingsPerNode)
                {
                    sibGuard++;
                    ManagedBfsNode nextNode;
                    nextNode.Element = child;
                    nextNode.Depth = cur.Depth + 1;
                    queue.Enqueue(nextNode);

                    try
                    {
                        TryAddManagedElementAnchor(child, state, seenKeys, vpLeft, vpTop, vpRight, vpBottom);
                    }
                    catch
                    {
                    }

                    if (visited + queue.Count >= BfsMaxNodes ||
                        state.CancelRequested ||
                        state.IsSaturated ||
                        state.Timer.ElapsedMilliseconds >= bfsDeadlineMs ||
                        sibGuard >= BfsMaxSiblingsPerNode)
                    {
                        break;
                    }

                    try
                    {
                        child = walker.GetNextSibling(child, cr);
                    }
                    catch
                    {
                        child = null;
                    }
                }
            }
        }

        private static void TryAddManagedElementAnchor(
            AutomationElement el,
            UiaScanState state,
            HashSet<string> seenKeys,
            double vpLeft,
            double vpTop,
            double vpRight,
            double vpBottom)
        {
            if (el == null) return;

            ControlType ctrlType = GetCachedControlType(el);
            string autoId = GetCachedString(el, AutomationElement.AutomationIdProperty);
            string name = GetCachedString(el, AutomationElement.NameProperty);
            System.Windows.Rect rect = GetCachedRect(el);
            bool isOffscreen = GetCachedBool(el, AutomationElement.IsOffscreenProperty, false);
            bool isEnabled = GetCachedBool(el, AutomationElement.IsEnabledProperty, true);
            bool isFocusable = GetCachedBool(el, AutomationElement.IsKeyboardFocusableProperty, false);

            bool isPriorityDisplay = IsPriorityTextId(autoId);
            bool isRectValid = !rect.IsEmpty &&
                               !double.IsNaN(rect.Left) && !double.IsInfinity(rect.Left) &&
                               !double.IsNaN(rect.Top) && !double.IsInfinity(rect.Top) &&
                               rect.Width > 1.0 && rect.Height > 1.0;

            bool isOnScreen = isRectValid &&
                              !isOffscreen &&
                              rect.Right > vpLeft && rect.Bottom > vpTop &&
                              rect.Left < vpRight && rect.Top < vpBottom;

            if (!isPriorityDisplay && (!isOnScreen || !isEnabled)) return;

            string role;
            bool isPriority = false;
            bool isChrome = false;
            if (ctrlType == ControlType.Text || isPriorityDisplay)
            {
                if (!isPriorityDisplay && (string.IsNullOrEmpty(autoId) || string.IsNullOrEmpty(name) || !IsInterestingTextId(autoId)))
                {
                    return;
                }
                role = "Text";
                isPriority = isPriorityDisplay;
            }
            else if (ctrlType == ControlType.Custom)
            {
                if (!isFocusable || string.IsNullOrWhiteSpace(name))
                {
                    return;
                }
                role = "Custom";
            }
            else
            {
                role = GetInteractiveRoleName(ctrlType);
                if (role == null) return;
                if (ctrlType == ControlType.Edit || ctrlType == ControlType.Document || ctrlType == ControlType.ComboBox)
                {
                    isPriority = true;
                }
                else if (IsWindowChromeControl(autoId, name))
                {
                    isChrome = true;
                }
            }

            string cleanName = SanitizeInline(name, 56);
            if (cleanName.Length == 0 && string.IsNullOrEmpty(autoId)) return;

            int x1000 = 0;
            int y1000 = 0;
            int w1000 = 0;
            int h1000 = 0;
            if (isRectValid)
            {
                double cx = (rect.Left + rect.Width * 0.5) - vpLeft;
                double cy = (rect.Top + rect.Height * 0.5) - vpTop;
                x1000 = ClampInt((int)Math.Round(cx * 1000.0 / (double)state.Viewport.Width), 0, 1000);
                y1000 = ClampInt((int)Math.Round(cy * 1000.0 / (double)state.Viewport.Height), 0, 1000);
                w1000 = ClampInt((int)Math.Round(rect.Width * 1000.0 / (double)state.Viewport.Width), 1, 1000);
                h1000 = ClampInt((int)Math.Round(rect.Height * 1000.0 / (double)state.Viewport.Height), 1, 1000);
            }

            string dedupKey = x1000 + "," + y1000 + "|" + role + "|" + cleanName;
            if (!seenKeys.Add(dedupKey)) return;

            RawAnchor anchor = new RawAnchor();
            anchor.X1000 = x1000;
            anchor.Y1000 = y1000;
            anchor.W1000 = w1000;
            anchor.H1000 = h1000;
            anchor.Source = "UIA";
            anchor.Role = role;
            anchor.AutoId = autoId;
            anchor.Label = cleanName.Length > 0 ? cleanName : SanitizeInline(autoId, 32);
            anchor.ValueText = "";
            anchor.PriorityBucket = isPriority ? 0 : (isChrome ? 4 : 1);

            AddAnchorToScanState(state, anchor, isPriority, isChrome);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void InspectWindowBulkManagedFallback(UiaScanState state)
        {
            if (state.IsOverBudget()) return;

            AutomationElement root = null;
            try
            {
                root = AutomationElement.FromHandle(state.TargetHwnd);
            }
            catch
            {
                return;
            }

            if (root == null || state.IsOverBudget()) return;

            CacheRequest cr = CreateBulkManagedCacheRequest();
            Condition cond = GetBulkInteractiveCondition();
            AutomationElementCollection found = null;
            try
            {
                using (cr.Activate())
                {
                    found = root.FindAll(TreeScope.Descendants, cond);
                }
            }
            catch
            {
                return;
            }

            if (found == null || found.Count == 0 || state.CancelRequested) return;

            HashSet<string> seenKeys = new HashSet<string>(StringComparer.Ordinal);
            int scanCap = Math.Min(found.Count, Math.Max(state.MaxItems * 10, 600));
            double vpLeft = (double)state.Viewport.Left;
            double vpTop = (double)state.Viewport.Top;
            double vpRight = vpLeft + (double)state.Viewport.Width;
            double vpBottom = vpTop + (double)state.Viewport.Height;

            for (int i = 0; i < scanCap; i++)
            {
                if (state.CancelRequested) break;
                AutomationElement el;
                try { el = found[i]; } catch { continue; }
                if (el == null) continue;

                ControlType ctrlType = GetCachedControlType(el);
                string autoId = GetCachedString(el, AutomationElement.AutomationIdProperty);
                string name = GetCachedString(el, AutomationElement.NameProperty);
                System.Windows.Rect rect = GetCachedRect(el);
                bool isOffscreen = GetCachedBool(el, AutomationElement.IsOffscreenProperty, false);
                bool isEnabled = GetCachedBool(el, AutomationElement.IsEnabledProperty, true);
                bool isFocusable = GetCachedBool(el, AutomationElement.IsKeyboardFocusableProperty, false);

                bool isPriorityDisplay = IsPriorityTextId(autoId);
                bool isRectValid = !rect.IsEmpty &&
                                   !double.IsNaN(rect.Left) && !double.IsInfinity(rect.Left) &&
                                   !double.IsNaN(rect.Top) && !double.IsInfinity(rect.Top) &&
                                   rect.Width > 1.0 && rect.Height > 1.0;

                bool isOnScreen = isRectValid &&
                                  !isOffscreen &&
                                  rect.Right > vpLeft && rect.Bottom > vpTop &&
                                  rect.Left < vpRight && rect.Top < vpBottom;

                if (!isPriorityDisplay && (!isOnScreen || !isEnabled)) continue;

                string role;
                bool isPriority = false;
                bool isChrome = false;
                if (ctrlType == ControlType.Text || isPriorityDisplay)
                {
                    if (!isPriorityDisplay && (string.IsNullOrEmpty(autoId) || string.IsNullOrEmpty(name) || !IsInterestingTextId(autoId)))
                    {
                        continue;
                    }
                    role = "Text";
                    isPriority = isPriorityDisplay;
                }
                else if (ctrlType == ControlType.Custom)
                {
                    if (!isFocusable || string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }
                    role = "Custom";
                }
                else
                {
                    role = GetInteractiveRoleName(ctrlType);
                    if (role == null) continue;
                    if (ctrlType == ControlType.Edit || ctrlType == ControlType.Document || ctrlType == ControlType.ComboBox)
                    {
                        isPriority = true;
                    }
                    else if (IsWindowChromeControl(autoId, name))
                    {
                        isChrome = true;
                    }
                }

                string cleanName = SanitizeInline(name, 56);
                if (cleanName.Length == 0 && string.IsNullOrEmpty(autoId)) continue;

                int x1000 = 0;
                int y1000 = 0;
                int w1000 = 0;
                int h1000 = 0;
                if (isRectValid)
                {
                    double cx = (rect.Left + rect.Width * 0.5) - vpLeft;
                    double cy = (rect.Top + rect.Height * 0.5) - vpTop;
                    x1000 = ClampInt((int)Math.Round(cx * 1000.0 / (double)state.Viewport.Width), 0, 1000);
                    y1000 = ClampInt((int)Math.Round(cy * 1000.0 / (double)state.Viewport.Height), 0, 1000);
                    w1000 = ClampInt((int)Math.Round(rect.Width * 1000.0 / (double)state.Viewport.Width), 1, 1000);
                    h1000 = ClampInt((int)Math.Round(rect.Height * 1000.0 / (double)state.Viewport.Height), 1, 1000);
                }

                string dedupKey = x1000 + "," + y1000 + "|" + role + "|" + cleanName;
                if (!seenKeys.Add(dedupKey)) continue;

                RawAnchor anchor = new RawAnchor();
                anchor.X1000 = x1000;
                anchor.Y1000 = y1000;
                anchor.W1000 = w1000;
                anchor.H1000 = h1000;
                anchor.Source = "UIA";
                anchor.Role = role;
                anchor.AutoId = autoId;
                anchor.Label = cleanName.Length > 0 ? cleanName : SanitizeInline(autoId, 32);
                anchor.ValueText = "";
                anchor.PriorityBucket = isPriority ? 0 : (isChrome ? 4 : 1);

                AddAnchorToScanState(state, anchor, isPriority, isChrome);
            }
        }

        private static int GetTotalItemCount(UiaScanState state)
        {
            lock (state.ResultLock)
            {
                return state.PriorityItems.Count + state.NormalItems.Count + state.BottomNormalItems.Count + state.ChromeItems.Count;
            }
        }

        private static int GetNonChromeItemCount(UiaScanState state)
        {
            lock (state.ResultLock)
            {
                return state.PriorityItems.Count + state.NormalItems.Count + state.BottomNormalItems.Count;
            }
        }

        private static void CollectOrderedAnchors(UiaScanState state, int maxItems, List<RawAnchor> dest)
        {
            lock (state.ResultLock)
            {
                int cap = Math.Max(maxItems, MaxMarks);
                int bottomReserve = Math.Min(state.BottomNormalItems.Count, BottomZoneReservedSlots);
                int nonBottomBudget = Math.Max(0, cap - bottomReserve);

                for (int i = 0; i < state.PriorityItems.Count && dest.Count < nonBottomBudget; i++)
                {
                    dest.Add(state.PriorityItems[i]);
                }
                for (int i = 0; i < state.NormalItems.Count && dest.Count < nonBottomBudget; i++)
                {
                    dest.Add(state.NormalItems[i]);
                }
                for (int i = 0; i < state.BottomNormalItems.Count && dest.Count < cap; i++)
                {
                    dest.Add(state.BottomNormalItems[i]);
                }
                // Fill any remaining slots with extra normal or chrome items
                for (int i = 0; i < state.NormalItems.Count && dest.Count < cap; i++)
                {
                    if (!dest.Contains(state.NormalItems[i]))
                    {
                        dest.Add(state.NormalItems[i]);
                    }
                }
                for (int i = 0; i < state.ChromeItems.Count && dest.Count < cap; i++)
                {
                    dest.Add(state.ChromeItems[i]);
                }
            }
        }

        internal static bool ShouldForceBodyOcrForTest(string procName, int totalUiaCount, int bodyUiaCount)
        {
            return ShouldRunBodyOcr(procName, false, totalUiaCount, bodyUiaCount);
        }

        private static bool ShouldRunBodyOcr(string procName, bool isChromiumHwndClass, int totalUiaCount, int bodyUiaCount)
        {
            if (totalUiaCount < 0) totalUiaCount = 0;
            if (bodyUiaCount < 0) bodyUiaCount = 0;

            if (IsBrowserOrWebViewProcessName(procName) || isChromiumHwndClass)
            {
                return bodyUiaCount < MinBodyUiaToSkipOcr;
            }

            return totalUiaCount < 5;
        }

        private static int CountBodyUiaAnchors(List<RawAnchor> anchors)
        {
            if (anchors == null || anchors.Count == 0) return 0;
            int count = 0;
            for (int i = 0; i < anchors.Count; i++)
            {
                RawAnchor a = anchors[i];
                if (a == null) continue;
                if (a.PriorityBucket == 4) continue; // exclude window chrome controls
                if (a.Y1000 >= BodyContentMinY1000)
                {
                    count++;
                }
            }
            return count;
        }

        private static bool IsBrowserOrWebViewProcessName(string procName)
        {
            if (string.IsNullOrEmpty(procName)) return false;
            string p = procName.Trim();
            if (p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                p = p.Substring(0, p.Length - 4).Trim();
            }
            if (p.Length == 0) return false;

            return string.Equals(p, "chrome", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "msedge", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "opera", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "firefox", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "brave", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "vivaldi", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "yandex", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "browser", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "spotify", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "antigravity", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "telegram", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "telegram desktop", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "discord", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "code", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "code - insiders", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "chatgpt", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "codex", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "claude", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "electron", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "obsidian", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "slack", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "notion", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "teams", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "ms-teams", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p, "whatsapp", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsChromiumOrElectronWindow(IntPtr hwnd, string procName)
        {
            if (!string.IsNullOrEmpty(procName))
            {
                if (string.Equals(procName, "opera", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "chrome", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "msedge", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "brave", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "vivaldi", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "yandex", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "browser", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "spotify", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "antigravity", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "code", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "code - insiders", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "discord", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "chatgpt", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "codex", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "claude", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "electron", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            try
            {
                StringBuilder cls = new StringBuilder(64);
                int len = GetClassNameW(hwnd, cls, cls.Capacity);
                if (len > 0 && cls.ToString().StartsWith("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch
            {
            }

            return false;
        }

        private static bool IsHeavyDomOrQtWindow(IntPtr hwnd, string procName)
        {
            if (IsChromiumOrElectronWindow(hwnd, procName))
            {
                return true;
            }

            if (!string.IsNullOrEmpty(procName))
            {
                if (string.Equals(procName, "firefox", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "telegram", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "telegram desktop", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            if (hwnd != IntPtr.Zero)
            {
                try
                {
                    StringBuilder cls = new StringBuilder(64);
                    int len = GetClassNameW(hwnd, cls, cls.Capacity);
                    if (len > 0)
                    {
                        string clsName = cls.ToString();
                        if (clsName.StartsWith("Qt6", StringComparison.OrdinalIgnoreCase) ||
                            clsName.StartsWith("Qt5", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
                catch
                {
                }
            }

            return false;
        }

        private static bool WakeChromiumAccessibility(IntPtr hwnd)
        {
            bool wokeAnyNew = false;
            try
            {
                if (TryWakeSingleAccessibilityHwnd(hwnd))
                {
                    wokeAnyNew = true;
                }

                IntPtr child = IntPtr.Zero;
                int guard = 0;
                while (guard < 8)
                {
                    guard++;
                    child = FindWindowExW(hwnd, child, "Chrome_RenderWidgetHostHWND", null);
                    if (child == IntPtr.Zero) break;
                    if (TryWakeSingleAccessibilityHwnd(child))
                    {
                        wokeAnyNew = true;
                    }
                }
            }
            catch
            {
            }
            return wokeAnyNew;
        }

        private static bool TryWakeSingleAccessibilityHwnd(IntPtr targetHwnd)
        {
            if (targetHwnd == IntPtr.Zero) return false;

            long key = targetHwnd.ToInt64();
            long nowMs = UptimeClock.ElapsedMilliseconds;
            lock (ChromiumWakeLock)
            {
                long ts;
                if (WokenChromiumHwnds.TryGetValue(key, out ts))
                {
                    if ((nowMs - ts) <= ChromiumWakeCacheTtlMs)
                    {
                        return false;
                    }
                    WokenChromiumHwnds.Remove(key);
                }
            }

            try
            {
                IntPtr result;
                NativeMethods.SendMessageTimeoutW(
                    targetHwnd,
                    NativeMethods.WM_GETOBJECT,
                    IntPtr.Zero,
                    new IntPtr(1),
                    NativeMethods.SMTO_ABORTIFHUNG,
                    50u,
                    out result);
            }
            catch
            {
                return false;
            }

            lock (ChromiumWakeLock)
            {
                if (WokenChromiumHwnds.Count >= 128)
                {
                    WokenChromiumHwnds.Clear();
                }
                WokenChromiumHwnds[key] = UptimeClock.ElapsedMilliseconds;
            }
            return true;
        }

        private static string NormalizeProcessNameForBlindCache(string processName)
        {
            if (string.IsNullOrEmpty(processName)) return "";
            string p = processName.Trim();
            if (p.Length == 0) return "";
            int sep = Math.Max(p.LastIndexOf('\\'), p.LastIndexOf('/'));
            if (sep >= 0 && sep + 1 < p.Length)
            {
                p = p.Substring(sep + 1).Trim();
            }
            if (p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                p = p.Substring(0, p.Length - 4).Trim();
            }
            return p.ToLowerInvariant();
        }

        internal static bool IsKnownUiaBlindProcess(string processName)
        {
            string p = NormalizeProcessNameForBlindCache(processName);
            if (p.Length == 0) return false;

            return string.Equals(p, "opera", StringComparison.Ordinal) ||
                   string.Equals(p, "antigravity", StringComparison.Ordinal) ||
                   string.Equals(p, "chrome", StringComparison.Ordinal) ||
                   string.Equals(p, "msedge", StringComparison.Ordinal) ||
                   string.Equals(p, "brave", StringComparison.Ordinal) ||
                   string.Equals(p, "vivaldi", StringComparison.Ordinal) ||
                   string.Equals(p, "electron", StringComparison.Ordinal) ||
                   string.Equals(p, "code", StringComparison.Ordinal) ||
                   string.Equals(p, "code - insiders", StringComparison.Ordinal) ||
                   string.Equals(p, "discord", StringComparison.Ordinal) ||
                   string.Equals(p, "slack", StringComparison.Ordinal) ||
                   string.Equals(p, "telegram", StringComparison.Ordinal) ||
                   string.Equals(p, "telegram desktop", StringComparison.Ordinal) ||
                   string.Equals(p, "spotify", StringComparison.Ordinal);
        }

        internal static bool IsCurrentCursorIBeam()
        {
            try
            {
                CURSORINFO ci = new CURSORINFO();
                ci.cbSize = (uint)Marshal.SizeOf(typeof(CURSORINFO));
                if (!GetCursorInfo(ref ci))
                {
                    return false;
                }
                if ((ci.flags & CURSOR_SHOWING) == 0u || ci.hCursor == IntPtr.Zero)
                {
                    return false;
                }
                IntPtr hIBeam = LoadCursorW(IntPtr.Zero, IDC_IBEAM);
                if (hIBeam == IntPtr.Zero)
                {
                    return false;
                }
                return ci.hCursor == hIBeam;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsProcessSlowOrBlindCached(string procName)
        {
            string normProc = NormalizeProcessNameForBlindCache(procName);
            if (normProc.Length == 0 || string.Equals(normProc, "unknown", StringComparison.Ordinal))
            {
                return false;
            }

            long nowMs = UptimeClock.ElapsedMilliseconds;
            lock (SlowOrBlindCacheLock)
            {
                SlowOrBlindCacheEntry entry;
                if (SlowOrBlindProcessUiaCache.TryGetValue(normProc, out entry))
                {
                    if ((nowMs - entry.TimestampMs) <= ProcessBlindUiaCacheTtlMs)
                    {
                        return true;
                    }
                    SlowOrBlindProcessUiaCache.Remove(normProc);
                }
            }
            return false;
        }

        private static bool RecordProcessSlowOrBlindLocked(string normProc, long nowMs)
        {
            if (string.IsNullOrEmpty(normProc) ||
                string.Equals(normProc, "unknown", StringComparison.Ordinal) ||
                IsKnownUiaBlindProcess(normProc))
            {
                return false;
            }

            if (SlowOrBlindProcessUiaCache.Count >= ProcessBlindUiaCacheMaxEntries &&
                !SlowOrBlindProcessUiaCache.ContainsKey(normProc))
            {
                List<string> expired = null;
                string oldestKey = null;
                long oldestTs = long.MaxValue;
                foreach (KeyValuePair<string, SlowOrBlindCacheEntry> kv in SlowOrBlindProcessUiaCache)
                {
                    if ((nowMs - kv.Value.TimestampMs) > ProcessBlindUiaCacheTtlMs)
                    {
                        if (expired == null) expired = new List<string>(8);
                        expired.Add(kv.Key);
                    }
                    else if (kv.Value.TimestampMs < oldestTs)
                    {
                        oldestTs = kv.Value.TimestampMs;
                        oldestKey = kv.Key;
                    }
                }
                if (expired != null)
                {
                    for (int i = 0; i < expired.Count; i++)
                    {
                        SlowOrBlindProcessUiaCache.Remove(expired[i]);
                    }
                }
                if (SlowOrBlindProcessUiaCache.Count >= ProcessBlindUiaCacheMaxEntries && oldestKey != null)
                {
                    SlowOrBlindProcessUiaCache.Remove(oldestKey);
                }
            }

            SlowOrBlindCacheEntry procEntry;
            procEntry.TimestampMs = nowMs;
            SlowOrBlindProcessUiaCache[normProc] = procEntry;
            return true;
        }

        private static bool IsHwndSlowOrBlindCached(IntPtr hwnd, string procName)
        {
            if (IsKnownUiaBlindProcess(procName))
            {
                return true;
            }
            if (IsProcessSlowOrBlindCached(procName))
            {
                return true;
            }
            if (hwnd == IntPtr.Zero) return false;
            SlowOrBlindCacheKey key = new SlowOrBlindCacheKey(hwnd.ToInt64(), procName);
            long nowMs = UptimeClock.ElapsedMilliseconds;
            lock (SlowOrBlindCacheLock)
            {
                SlowOrBlindCacheEntry entry;
                if (SlowOrBlindUiaCache.TryGetValue(key, out entry))
                {
                    if ((nowMs - entry.TimestampMs) <= SlowOrBlindUiaCacheTtlMs)
                    {
                        return true;
                    }
                    SlowOrBlindUiaCache.Remove(key);
                }
            }
            return false;
        }

        private static void RecordHwndSlowOrBlind(IntPtr hwnd, string procName, bool wasTimeout, int itemCount)
        {
            if (hwnd == IntPtr.Zero) return;
            SlowOrBlindCacheKey key = new SlowOrBlindCacheKey(hwnd.ToInt64(), procName);
            string normProc = NormalizeProcessNameForBlindCache(procName);
            long nowMs = UptimeClock.ElapsedMilliseconds;
            bool procCached = false;
            lock (SlowOrBlindCacheLock)
            {
                if (SlowOrBlindUiaCache.Count >= 64)
                {
                    SlowOrBlindUiaCache.Clear();
                }

                SlowOrBlindCacheEntry entry;
                entry.TimestampMs = nowMs;
                SlowOrBlindUiaCache[key] = entry;

                if (itemCount == 0)
                {
                    procCached = RecordProcessSlowOrBlindLocked(normProc, nowMs);
                }
            }
            TrayLogger.Log(string.Format(
                CultureInfo.InvariantCulture,
                "UIA_SLOW_BLIND_CACHE_ADD hwnd={0} proc={1} timeout={2} items={3} proc_cached={4}",
                hwnd.ToInt64(),
                key.ProcNameLower,
                wasTimeout ? 1 : 0,
                itemCount,
                procCached ? 1 : 0));
        }

        private static void ClearHwndSlowOrBlind(IntPtr hwnd, string procName)
        {
            if (hwnd == IntPtr.Zero) return;
            SlowOrBlindCacheKey key = new SlowOrBlindCacheKey(hwnd.ToInt64(), procName);
            string normProc = NormalizeProcessNameForBlindCache(procName);
            lock (SlowOrBlindCacheLock)
            {
                SlowOrBlindUiaCache.Remove(key);
                if (normProc.Length > 0)
                {
                    SlowOrBlindProcessUiaCache.Remove(normProc);
                }
            }
        }

        // =====================================================================
        // Smart OCR Language Selection (RU bilingual default; en-US ONLY for ASCII consoles)
        // =====================================================================
        internal static bool ShouldPreferEnglishOcrForTest(string procName, string winTitle)
        {
            return ChoosePreferEnglishOcr(procName, winTitle);
        }

        private static bool ChoosePreferEnglishOcr(string procName, string winTitle)
        {
            if (string.IsNullOrEmpty(procName))
            {
                return false;
            }

            string normProc = procName.Trim();
            if (normProc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                normProc = normProc.Substring(0, normProc.Length - 4).Trim();
            }

            bool isPureConsoleShell =
                string.Equals(normProc, "cmd", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normProc, "powershell", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normProc, "pwsh", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normProc, "conhost", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normProc, "wt", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normProc, "windowsterminal", StringComparison.OrdinalIgnoreCase);

            if (!isPureConsoleShell)
            {
                return false;
            }

            if (ContainsCyrillicChars(winTitle))
            {
                return false;
            }

            return true;
        }

        private static bool ContainsCyrillicChars(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if ((ch >= '\u0400' && ch <= '\u04FF') ||
                    (ch >= '\u0500' && ch <= '\u052F'))
                {
                    return true;
                }
            }
            return false;
        }

        // =====================================================================
        // Built-in Windows 11 Windows.Media.Ocr (Isolated Hardened WinRT Helper)
        // =====================================================================
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<RawAnchor> RecognizeBitmapAnchorsOcrSafe(
            Bitmap bmp,
            bool preferEnglish,
            int maxAnchors,
            int timeoutMs,
            CancellationToken cancel)
        {
            if (bmp == null || cancel.IsCancellationRequested) return new List<RawAnchor>(0);
            try
            {
                return WinRtOcrHelper.RecognizeAnchors(bmp, 0.0, 0.0, 1000.0, 1000.0, preferEnglish, maxAnchors, timeoutMs, cancel);
            }
            catch (Exception ex)
            {
                TrayLogger.Log("WINRT_OCR_ERR: " + ex.Message);
                return new List<RawAnchor>(0);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<RawAnchor> RecognizeRegionAnchorsOcrSafe(
            Bitmap cropBmp,
            double regionX1,
            double regionY1,
            double regionX2,
            double regionY2,
            bool preferEnglish,
            int maxAnchors,
            int timeoutMs,
            CancellationToken cancel)
        {
            if (cropBmp == null || cancel.IsCancellationRequested) return new List<RawAnchor>(0);
            try
            {
                return WinRtOcrHelper.RecognizeAnchors(cropBmp, regionX1, regionY1, regionX2, regionY2, preferEnglish, maxAnchors, timeoutMs, cancel);
            }
            catch (Exception ex)
            {
                TrayLogger.Log("WINRT_OCR_REGION_ERR: " + ex.Message);
                return new List<RawAnchor>(0);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<string> RecognizeBitmapReadableLinesOcrSafe(
            Bitmap bmp,
            bool preferEnglish,
            int timeoutMs,
            CancellationToken cancel)
        {
            if (bmp == null || cancel.IsCancellationRequested) return new List<string>(0);
            try
            {
                return WinRtOcrHelper.RecognizeReadableLines(bmp, preferEnglish, timeoutMs, cancel);
            }
            catch (Exception ex)
            {
                TrayLogger.Log("WINRT_OCR_READABLE_ERR: " + ex.Message);
                return new List<string>(0);
            }
        }

        private static class WinRtOcrHelper
        {
            private const int MaxOcrWidth = OcrScaleMaxWidth; // 1440
            private const int ParallelBandCount = 2;
            private const int BandOverlapPx = 24;
            private const double CrossBandDedupPx = 14.0;
            private const int MinHeightForParallelBands = 240;
            private const long IdleUnloadMs = 45000L;

            [ComImport, Guid("5b0d3235-4dba-4d44-865e-8f1d0e4fd04d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IMemoryBufferByteAccess
            {
                void GetBuffer(out IntPtr buffer, out uint capacity);
            }

            private sealed class OcrEngineSlot
            {
                public Windows.Media.Ocr.OcrEngine Engine;
                public int Busy; // 0 = idle, 1 = busy, 2 = retired+disposed
                public volatile bool Retired;

                public bool TryClaim()
                {
                    if (Retired) return false;
                    return Interlocked.CompareExchange(ref Busy, 1, 0) == 0;
                }

                public void ReleaseBusy()
                {
                    Interlocked.Exchange(ref Busy, 0);
                    if (Retired)
                    {
                        TryDisposeIfIdle();
                    }
                }

                public bool TryDisposeIfIdle()
                {
                    if (Interlocked.CompareExchange(ref Busy, 2, 0) == 0)
                    {
                        Windows.Media.Ocr.OcrEngine eng = Interlocked.Exchange(ref Engine, null);
                        ReleaseComSafe(eng);
                        return true;
                    }
                    return false;
                }
            }

            private sealed class OcrBandJob
            {
                public Windows.Graphics.Imaging.SoftwareBitmap SoftBmp;
                public volatile Windows.Foundation.IAsyncOperation<Windows.Media.Ocr.OcrResult> Op;
                public readonly ManualResetEventSlim DoneEvt = new ManualResetEventSlim(false);
                public volatile Windows.Media.Ocr.OcrResult Result;
                public volatile bool CompletedOk;
                public OcrEngineSlot Slot;
                public bool Started;
                public int BandIndex;
                public int BandY0;
                public int CoreY0;
                public int CoreY1;
                public bool IsLastBand;
                public int DisposeGate;

                public void ReleaseResourcesIfReady()
                {
                    if (Interlocked.Increment(ref DisposeGate) == 2)
                    {
                        try { DoneEvt.Dispose(); } catch { }
                        Windows.Graphics.Imaging.SoftwareBitmap sb = Interlocked.Exchange(ref SoftBmp, null);
                        if (sb != null)
                        {
                            try { sb.Dispose(); } catch { }
                        }
                    }
                }

                public void ReleaseUnstarted()
                {
                    if (Interlocked.Exchange(ref DisposeGate, 2) < 2)
                    {
                        try { DoneEvt.Dispose(); } catch { }
                        Windows.Graphics.Imaging.SoftwareBitmap sb = Interlocked.Exchange(ref SoftBmp, null);
                        if (sb != null)
                        {
                            try { sb.Dispose(); } catch { }
                        }
                    }
                }
            }

            private sealed class OcrCandidate
            {
                public RawAnchor Anchor;
                public double CenterXPx;
                public double CenterYPx;
                public string NormText;
                public int BandIndex;
            }

            private static readonly object EngineLock = new object();
            private static readonly SemaphoreSlim ExecSemaphore = new SemaphoreSlim(1, 1);

            private static OcrEngineSlot[] _ruPool;
            private static bool _ruInitAttempted;
            private static bool _ruUnavailable;
            private static OcrEngineSlot[] _enPool;
            private static bool _enInitAttempted;
            private static bool _enUnavailable;

            private static long _lastOcrUsedMs = -1L;
            private static int _warmUpQueued;

            public static bool HasWarmPool(bool preferEnglish)
            {
                lock (EngineLock)
                {
                    if (preferEnglish && !_enUnavailable)
                    {
                        return _enPool != null && _enPool.Length > 0;
                    }
                    if (!preferEnglish && !_ruUnavailable)
                    {
                        return _ruPool != null && _ruPool.Length > 0;
                    }
                    return (_enPool != null && _enPool.Length > 0) || (_ruPool != null && _ruPool.Length > 0);
                }
            }

            public static void WarmUpAsync()
            {
                if (Interlocked.CompareExchange(ref _warmUpQueued, 1, 0) != 0)
                {
                    return;
                }
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        GetOrCreatePool(false, CancellationToken.None);
                        Interlocked.Exchange(ref _lastOcrUsedMs, UptimeClock.ElapsedMilliseconds);
                    }
                    catch
                    {
                    }
                });
            }

            public static void TrimIdleEngines()
            {
                long lastUsed = Interlocked.Read(ref _lastOcrUsedMs);
                long nowMs = UptimeClock.ElapsedMilliseconds;
                if (lastUsed >= 0L && (nowMs - lastUsed) < IdleUnloadMs)
                {
                    return;
                }

                int released = 0;
                lock (EngineLock)
                {
                    // Re-check timestamp under lock
                    lastUsed = Interlocked.Read(ref _lastOcrUsedMs);
                    if (lastUsed >= 0L && (UptimeClock.ElapsedMilliseconds - lastUsed) < IdleUnloadMs)
                    {
                        return;
                    }

                    released += RetireAndReleasePoolLocked(ref _ruPool, ref _ruInitAttempted);
                    released += RetireAndReleasePoolLocked(ref _enPool, ref _enInitAttempted);
                    if (released > 0)
                    {
                        Interlocked.Exchange(ref _warmUpQueued, 0);
                    }
                }

                if (released > 0)
                {
                    TrayLogger.Log("OCR_IDLE_TRIM released=" + released.ToString(CultureInfo.InvariantCulture));
                }
            }

            private static int RetireAndReleasePoolLocked(ref OcrEngineSlot[] pool, ref bool initAttempted)
            {
                OcrEngineSlot[] old = pool;
                pool = null;
                initAttempted = false;
                if (old == null || old.Length == 0) return 0;

                int released = 0;
                for (int i = 0; i < old.Length; i++)
                {
                    OcrEngineSlot s = old[i];
                    if (s == null) continue;
                    s.Retired = true;
                    if (s.TryDisposeIfIdle())
                    {
                        released++;
                    }
                }
                return released;
            }

            private static Windows.Media.Ocr.OcrEngine CreateSingleEngine(bool preferEnglish)
            {
                string[] tags = preferEnglish
                    ? new string[] { "en-US", "en", "ru" }
                    : new string[] { "ru", "en-US" };

                for (int i = 0; i < tags.Length; i++)
                {
                    try
                    {
                        Windows.Globalization.Language lang = new Windows.Globalization.Language(tags[i]);
                        if (Windows.Media.Ocr.OcrEngine.IsLanguageSupported(lang))
                        {
                            Windows.Media.Ocr.OcrEngine eng = Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(lang);
                            if (eng != null) return eng;
                        }
                    }
                    catch
                    {
                    }
                }

                try
                {
                    return Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
                }
                catch
                {
                    return null;
                }
            }

            private static OcrEngineSlot[] GetOrCreatePool(bool preferEnglish, CancellationToken cancel)
            {
                if (cancel.IsCancellationRequested) return null;

                int retired = 0;
                OcrEngineSlot[] activePool = null;
                bool effectiveEnglish = preferEnglish;

                lock (EngineLock)
                {
                    if (cancel.IsCancellationRequested) return null;

                    if (effectiveEnglish && _enUnavailable && !_ruUnavailable)
                    {
                        effectiveEnglish = false;
                    }
                    else if (!effectiveEnglish && _ruUnavailable && !_enUnavailable)
                    {
                        effectiveEnglish = true;
                    }

                    if (effectiveEnglish)
                    {
                        // Strictly ONE active language pool at a time: retire inactive RU pool before loading EN!
                        retired += RetireAndReleasePoolLocked(ref _ruPool, ref _ruInitAttempted);

                        if (_enInitAttempted && _enPool != null && _enPool.Length > 0)
                        {
                            activePool = _enPool;
                        }
                        else
                        {
                            OcrEngineSlot[] built = BuildPool(true, cancel);
                            if (cancel.IsCancellationRequested)
                            {
                                DisposePoolArray(built);
                                return null;
                            }
                            _enInitAttempted = true;
                            _enPool = built;
                            if (_enPool != null && _enPool.Length > 0)
                            {
                                activePool = _enPool;
                            }
                            else
                            {
                                _enUnavailable = true;
                                retired += RetireAndReleasePoolLocked(ref _enPool, ref _enInitAttempted);
                                if (!_ruUnavailable)
                                {
                                    OcrEngineSlot[] fallbackRu = BuildPool(false, cancel);
                                    if (cancel.IsCancellationRequested)
                                    {
                                        DisposePoolArray(fallbackRu);
                                        return null;
                                    }
                                    _ruInitAttempted = true;
                                    _ruPool = fallbackRu;
                                    if (_ruPool == null || _ruPool.Length == 0) _ruUnavailable = true;
                                    activePool = _ruPool;
                                }
                            }
                        }
                    }
                    else
                    {
                        // Strictly ONE active language pool at a time: retire inactive EN pool before loading RU!
                        retired += RetireAndReleasePoolLocked(ref _enPool, ref _enInitAttempted);

                        if (_ruInitAttempted && _ruPool != null && _ruPool.Length > 0)
                        {
                            activePool = _ruPool;
                        }
                        else
                        {
                            OcrEngineSlot[] built = BuildPool(false, cancel);
                            if (cancel.IsCancellationRequested)
                            {
                                DisposePoolArray(built);
                                return null;
                            }
                            _ruInitAttempted = true;
                            _ruPool = built;
                            if (_ruPool != null && _ruPool.Length > 0)
                            {
                                activePool = _ruPool;
                            }
                            else
                            {
                                _ruUnavailable = true;
                                retired += RetireAndReleasePoolLocked(ref _ruPool, ref _ruInitAttempted);
                                if (!_enUnavailable)
                                {
                                    OcrEngineSlot[] fallbackEn = BuildPool(true, cancel);
                                    if (cancel.IsCancellationRequested)
                                    {
                                        DisposePoolArray(fallbackEn);
                                        return null;
                                    }
                                    _enInitAttempted = true;
                                    _enPool = fallbackEn;
                                    if (_enPool == null || _enPool.Length == 0) _enUnavailable = true;
                                    activePool = _enPool;
                                }
                            }
                        }
                    }
                }

                if (retired > 0)
                {
                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "OCR_POOL_SWITCH retired={0} active={1}",
                        retired,
                        effectiveEnglish ? "en" : "ru"));
                }

                return activePool;
            }

            private static void DisposePoolArray(OcrEngineSlot[] pool)
            {
                if (pool == null) return;
                for (int i = 0; i < pool.Length; i++)
                {
                    OcrEngineSlot s = pool[i];
                    if (s == null) continue;
                    s.Retired = true;
                    s.TryDisposeIfIdle();
                }
            }

            private static OcrEngineSlot[] BuildPool(bool preferEnglish, CancellationToken cancel)
            {
                int targetCount = Math.Max(1, Math.Min(ParallelBandCount, Environment.ProcessorCount));
                List<OcrEngineSlot> list = new List<OcrEngineSlot>(targetCount);
                for (int i = 0; i < targetCount; i++)
                {
                    if (cancel.IsCancellationRequested) break;
                    Windows.Media.Ocr.OcrEngine eng = CreateSingleEngine(preferEnglish);
                    if (eng == null) break;
                    OcrEngineSlot slot = new OcrEngineSlot();
                    slot.Engine = eng;
                    list.Add(slot);
                }
                return list.ToArray();
            }

            public static List<RawAnchor> RecognizeAnchors(
                Bitmap bmp,
                double regionX1,
                double regionY1,
                double regionX2,
                double regionY2,
                bool preferEnglish,
                int maxAnchors,
                int timeoutMs,
                CancellationToken cancel)
            {
                List<RawAnchor> resultAnchors = new List<RawAnchor>(maxAnchors);
                if (cancel.IsCancellationRequested || bmp == null || bmp.Width <= 0 || bmp.Height <= 0)
                {
                    return resultAnchors;
                }

                Stopwatch totalOcrSw = Stopwatch.StartNew();
                Interlocked.Exchange(ref _lastOcrUsedMs, UptimeClock.ElapsedMilliseconds);

                OcrEngineSlot[] pool = GetOrCreatePool(preferEnglish, cancel);
                if (pool == null || pool.Length == 0 || cancel.IsCancellationRequested)
                {
                    return resultAnchors;
                }

                uint maxDim = Math.Min((uint)GetOcrScaleMaxWidth(), Windows.Media.Ocr.OcrEngine.MaxImageDimension);
                Bitmap workBmp = bmp;
                bool ownsWorkBmp = false;
                if ((uint)bmp.Width > maxDim || (uint)bmp.Height > Windows.Media.Ocr.OcrEngine.MaxImageDimension)
                {
                    double scale = Math.Min(
                        (double)maxDim / (double)bmp.Width,
                        (double)Windows.Media.Ocr.OcrEngine.MaxImageDimension / (double)bmp.Height);
                    int nw = Math.Min((int)maxDim, Math.Max(2, (int)Math.Round(bmp.Width * scale)));
                    int nh = Math.Min((int)Windows.Media.Ocr.OcrEngine.MaxImageDimension, Math.Max(2, (int)Math.Round(bmp.Height * scale)));
                    workBmp = ResizeBitmapFast(bmp, nw, nh);
                    ownsWorkBmp = true;
                }

                try
                {
                    if (cancel.IsCancellationRequested) return resultAnchors;

                    int effectiveTimeout = timeoutMs > 0 ? timeoutMs : 550;
                    int semAcquireMs = Math.Min(effectiveTimeout, 220);
                    bool semEntered = false;
                    try
                    {
                        semEntered = ExecSemaphore.Wait(semAcquireMs, cancel);
                    }
                    catch (OperationCanceledException)
                    {
                        return resultAnchors;
                    }

                    if (!semEntered)
                    {
                        return resultAnchors;
                    }

                    try
                    {
                        if (cancel.IsCancellationRequested) return resultAnchors;

                        int w = workBmp.Width;
                        int h = workBmp.Height;
                        int desiredBands = (h >= MinHeightForParallelBands && pool.Length >= 2)
                            ? Math.Min(ParallelBandCount, pool.Length)
                            : 1;

                        // Anti-reentrancy: claim ONLY idle OcrEngine slots (never reuse a timed-out busy slot)
                        List<OcrEngineSlot> claimedSlots = new List<OcrEngineSlot>(desiredBands);
                        for (int i = 0; i < pool.Length && claimedSlots.Count < desiredBands; i++)
                        {
                            OcrEngineSlot s = pool[i];
                            if (s != null && s.Engine != null && s.TryClaim())
                            {
                                claimedSlots.Add(s);
                            }
                        }

                        if (claimedSlots.Count == 0)
                        {
                            return resultAnchors;
                        }

                        int bands = (h >= MinHeightForParallelBands && claimedSlots.Count >= 2)
                            ? claimedSlots.Count
                            : 1;
                        for (int k = bands; k < claimedSlots.Count; k++)
                        {
                            claimedSlots[k].ReleaseBusy();
                        }

                        OcrBandJob[] jobs = null;
                        bool[] slotReleasedByStart = new bool[bands];
                        try
                        {
                            jobs = CreateBandJobsFromGdiBitmap(workBmp, bands);
                            if (jobs == null || jobs.Length == 0)
                            {
                                return resultAnchors;
                            }

                            for (int b = 0; b < jobs.Length; b++)
                            {
                                if (cancel.IsCancellationRequested) break;

                                OcrBandJob job = jobs[b];
                                OcrEngineSlot slot = claimedSlots[b];
                                Windows.Media.Ocr.OcrEngine engine = slot.Engine;
                                if (engine == null) break;

                                Windows.Foundation.IAsyncOperation<Windows.Media.Ocr.OcrResult> op = engine.RecognizeAsync(job.SoftBmp);
                                job.Slot = slot;
                                job.Op = op;
                                try
                                {
                                    slotReleasedByStart[b] = true;
                                    op.Completed = delegate(
                                        Windows.Foundation.IAsyncOperation<Windows.Media.Ocr.OcrResult> asyncInfo,
                                        Windows.Foundation.AsyncStatus status)
                                    {
                                        try
                                        {
                                            if (status == Windows.Foundation.AsyncStatus.Completed)
                                            {
                                                job.Result = asyncInfo.GetResults();
                                                job.CompletedOk = true;
                                            }
                                        }
                                        catch
                                        {
                                        }
                                        finally
                                        {
                                            job.Op = null;
                                            try { asyncInfo.Close(); } catch { }
                                            OcrEngineSlot sDone = job.Slot;
                                            job.Slot = null;
                                            if (sDone != null) sDone.ReleaseBusy();
                                            try { job.DoneEvt.Set(); } catch { }
                                            job.ReleaseResourcesIfReady();
                                        }
                                    };
                                    job.Started = true;
                                }
                                catch
                                {
                                    slotReleasedByStart[b] = false;
                                    job.Op = null;
                                    job.Slot = null;
                                    try { op.Cancel(); } catch { }
                                    try { op.Close(); } catch { }
                                    throw;
                                }
                            }

                            for (int b = 0; b < jobs.Length; b++)
                            {
                                OcrBandJob job = jobs[b];
                                if (!job.Started) continue;

                                int remain = effectiveTimeout - (int)totalOcrSw.ElapsedMilliseconds;
                                if (remain < 1) remain = 1;
                                bool completed = false;
                                try
                                {
                                    if (!cancel.IsCancellationRequested)
                                    {
                                        completed = job.DoneEvt.Wait(remain, cancel);
                                    }
                                }
                                catch (OperationCanceledException)
                                {
                                    completed = false;
                                }
                                catch
                                {
                                    completed = false;
                                }

                                if (!completed)
                                {
                                    Windows.Foundation.IAsyncOperation<Windows.Media.Ocr.OcrResult> runningOp = job.Op;
                                    if (runningOp != null)
                                    {
                                        try { runningOp.Cancel(); } catch { }
                                    }
                                }
                            }

                            if (!cancel.IsCancellationRequested)
                            {
                                double bmpW = (double)w;
                                double bmpH = (double)h;
                                double spanX = regionX2 - regionX1;
                                double spanY = regionY2 - regionY1;
                                List<OcrCandidate> candidates = new List<OcrCandidate>(96);

                                for (int b = 0; b < jobs.Length; b++)
                                {
                                    OcrBandJob job = jobs[b];
                                    if (!job.Started || !job.CompletedOk) continue;
                                    Windows.Media.Ocr.OcrResult ocrRes = job.Result;
                                    if (ocrRes != null && ocrRes.Lines != null && ocrRes.Lines.Count > 0)
                                    {
                                        IReadOnlyList<Windows.Media.Ocr.OcrLine> lines = ocrRes.Lines;
                                        for (int i = 0; i < lines.Count; i++)
                                        {
                                            Windows.Media.Ocr.OcrLine line = lines[i];
                                            if (line == null || line.Words == null || line.Words.Count == 0) continue;

                                            EmitSplitOcrLineAnchors(
                                                line.Words,
                                                job.BandIndex,
                                                job.BandY0,
                                                job.CoreY0,
                                                job.CoreY1,
                                                job.IsLastBand,
                                                bmpW,
                                                bmpH,
                                                regionX1,
                                                regionY1,
                                                spanX,
                                                spanY,
                                                candidates);
                                        }
                                    }
                                }

                                DeduplicateCrossBandCandidates(candidates, resultAnchors);
                                SortAndCapOcrAnchors(resultAnchors, maxAnchors);
                            }
                        }
                        finally
                        {
                            if (jobs != null)
                            {
                                for (int b = 0; b < jobs.Length; b++)
                                {
                                    OcrBandJob job = jobs[b];
                                    if (job == null) continue;
                                    if (job.Started)
                                    {
                                        if (!job.DoneEvt.IsSet)
                                        {
                                            Windows.Foundation.IAsyncOperation<Windows.Media.Ocr.OcrResult> runningOp = job.Op;
                                            if (runningOp != null)
                                            {
                                                try { runningOp.Cancel(); } catch { }
                                            }
                                        }
                                        job.ReleaseResourcesIfReady();
                                    }
                                    else
                                    {
                                        job.ReleaseUnstarted();
                                    }
                                }
                            }

                            for (int b = 0; b < bands; b++)
                            {
                                if (!slotReleasedByStart[b])
                                {
                                    claimedSlots[b].ReleaseBusy();
                                }
                            }
                        }

                        Interlocked.Exchange(ref _lastOcrUsedMs, UptimeClock.ElapsedMilliseconds);
                        return resultAnchors;
                    }
                    finally
                    {
                        try { ExecSemaphore.Release(); } catch { }
                    }
                }
                finally
                {
                    if (ownsWorkBmp && workBmp != null)
                    {
                        try { workBmp.Dispose(); } catch { }
                    }
                }
            }

            private static void DeduplicateCrossBandCandidates(List<OcrCandidate> candidates, List<RawAnchor> dest)
            {
                if (candidates == null || candidates.Count == 0) return;

                List<OcrCandidate> kept = new List<OcrCandidate>(candidates.Count);
                for (int i = 0; i < candidates.Count; i++)
                {
                    OcrCandidate c = candidates[i];
                    if (c == null || c.Anchor == null) continue;

                    bool duplicate = false;
                    for (int j = 0; j < kept.Count; j++)
                    {
                        OcrCandidate ex = kept[j];
                        if (ex.BandIndex != c.BandIndex &&
                            Math.Abs(ex.CenterXPx - c.CenterXPx) <= CrossBandDedupPx &&
                            Math.Abs(ex.CenterYPx - c.CenterYPx) <= CrossBandDedupPx &&
                            string.Equals(ex.NormText, c.NormText, StringComparison.OrdinalIgnoreCase))
                        {
                            duplicate = true;
                            break;
                        }
                    }

                    if (!duplicate)
                    {
                        kept.Add(c);
                        dest.Add(c.Anchor);
                    }
                }
            }

            private static void SortAndCapOcrAnchors(List<RawAnchor> anchors, int maxAnchors)
            {
                if (anchors == null || anchors.Count <= 1) return;

                anchors.Sort(delegate(RawAnchor a, RawAnchor b)
                {
                    if (a.PriorityBucket != b.PriorityBucket) return a.PriorityBucket.CompareTo(b.PriorityBucket);
                    int yBandA = a.Y1000 / 16;
                    int yBandB = b.Y1000 / 16;
                    if (yBandA != yBandB) return yBandA.CompareTo(yBandB);
                    return a.X1000.CompareTo(b.X1000);
                });

                if (maxAnchors <= 0 || anchors.Count <= maxAnchors) return;

                // Balance OCR candidates across top (0..332), middle (333..666), and bottom (667..1000) thirds
                // so mid-page action buttons are never truncated by header/sidebar text density.
                List<RawAnchor> top = new List<RawAnchor>(anchors.Count / 3 + 8);
                List<RawAnchor> mid = new List<RawAnchor>(anchors.Count / 3 + 8);
                List<RawAnchor> botUpper = new List<RawAnchor>(anchors.Count / 4 + 8);
                List<RawAnchor> botLower = new List<RawAnchor>(24);

                for (int i = 0; i < anchors.Count; i++)
                {
                    RawAnchor a = anchors[i];
                    if (a.Y1000 < 333) top.Add(a);
                    else if (a.Y1000 < 667) mid.Add(a);
                    else if (a.Y1000 < BottomZoneMinY1000) botUpper.Add(a);
                    else botLower.Add(a);
                }

                int botTotal = botUpper.Count + botLower.Count;
                int quotaTop = maxAnchors / 3;
                int quotaBot = maxAnchors / 3;
                int quotaMid = maxAnchors - quotaTop - quotaBot;

                int takeTop = Math.Min(top.Count, quotaTop);
                int takeMid = Math.Min(mid.Count, quotaMid);
                int takeBot = Math.Min(botTotal, quotaBot);

                int leftover = maxAnchors - (takeTop + takeMid + takeBot);
                while (leftover > 0)
                {
                    bool progressed = false;
                    if (leftover > 0 && takeMid < mid.Count)
                    {
                        takeMid++;
                        leftover--;
                        progressed = true;
                    }
                    if (leftover > 0 && takeBot < botTotal)
                    {
                        takeBot++;
                        leftover--;
                        progressed = true;
                    }
                    if (leftover > 0 && takeTop < top.Count)
                    {
                        takeTop++;
                        leftover--;
                        progressed = true;
                    }
                    if (!progressed) break;
                }

                int reserveBotLower = Math.Min(botLower.Count, Math.Min(takeBot, Math.Max(BottomZoneReservedSlots, takeBot / 2)));
                int takeBotUpper = Math.Min(botUpper.Count, takeBot - reserveBotLower);
                int botRem = takeBot - (reserveBotLower + takeBotUpper);
                if (botRem > 0)
                {
                    reserveBotLower = Math.Min(botLower.Count, reserveBotLower + botRem);
                }

                anchors.Clear();
                for (int i = 0; i < takeTop; i++) anchors.Add(top[i]);
                for (int i = 0; i < takeMid; i++) anchors.Add(mid[i]);
                for (int i = 0; i < takeBotUpper; i++) anchors.Add(botUpper[i]);
                for (int i = 0; i < reserveBotLower; i++) anchors.Add(botLower[i]);
            }

            private static OcrBandJob[] CreateBandJobsFromGdiBitmap(Bitmap bmp, int bands)
            {
                if (bmp == null || bmp.Width <= 0 || bmp.Height <= 0 || bands <= 0)
                {
                    return new OcrBandJob[0];
                }

                int w = bmp.Width;
                int h = bmp.Height;
                int rowBytes = checked(w * 4);
                OcrBandJob[] jobs = new OcrBandJob[bands];

                Bitmap lockSource = bmp;
                bool ownsLockSource = false;
                BitmapData bd = null;

                try
                {
                    Rectangle rect = new Rectangle(0, 0, w, h);
                    PixelFormat lockFmt = (bmp.PixelFormat == PixelFormat.Format32bppArgb ||
                                           bmp.PixelFormat == PixelFormat.Format32bppPArgb ||
                                           bmp.PixelFormat == PixelFormat.Format32bppRgb)
                        ? bmp.PixelFormat
                        : PixelFormat.Format32bppRgb;

                    bd = lockSource.LockBits(rect, ImageLockMode.ReadOnly, lockFmt);
                    if (bd.Scan0 == IntPtr.Zero || bd.Stride <= 0 || bd.Stride < rowBytes)
                    {
                        lockSource.UnlockBits(bd);
                        bd = null;

                        Bitmap topDown = new Bitmap(w, h, PixelFormat.Format32bppRgb);
                        try
                        {
                            using (Graphics g = Graphics.FromImage(topDown))
                            {
                                g.CompositingMode = CompositingMode.SourceCopy;
                                g.CompositingQuality = CompositingQuality.HighSpeed;
                                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                                g.SmoothingMode = SmoothingMode.None;
                                g.DrawImage(bmp, new Rectangle(0, 0, w, h), 0, 0, w, h, GraphicsUnit.Pixel);
                            }
                        }
                        catch
                        {
                            try { topDown.Dispose(); } catch { }
                            throw;
                        }

                        lockSource = topDown;
                        ownsLockSource = true;
                        bd = lockSource.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                        if (bd.Scan0 == IntPtr.Zero || bd.Stride <= 0 || bd.Stride < rowBytes)
                        {
                            throw new InvalidOperationException("Invalid bitmap stride or Scan0.");
                        }
                    }

                    long srcBase = bd.Scan0.ToInt64();
                    long srcStride = bd.Stride;
                    long srcLimit = checked((long)(h - 1) * srcStride + (long)rowBytes);
                    if (srcLimit <= 0L)
                    {
                        throw new InvalidOperationException("Invalid source bitmap buffer length.");
                    }

                    for (int i = 0; i < bands; i++)
                    {
                        int coreY0 = (h * i) / bands;
                        int coreY1 = (h * (i + 1)) / bands;
                        int y0 = (bands > 1 && i > 0) ? Math.Max(0, coreY0 - BandOverlapPx) : coreY0;
                        int y1 = (bands > 1 && i < bands - 1) ? Math.Min(h, coreY1 + BandOverlapPx) : coreY1;
                        int bandH = Math.Max(1, y1 - y0);

                        Windows.Graphics.Imaging.SoftwareBitmap sb = new Windows.Graphics.Imaging.SoftwareBitmap(
                            Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                            w,
                            bandH,
                            Windows.Graphics.Imaging.BitmapAlphaMode.Ignore);

                        try
                        {
                            using (Windows.Graphics.Imaging.BitmapBuffer buf = sb.LockBuffer(Windows.Graphics.Imaging.BitmapBufferAccessMode.Write))
                            using (Windows.Foundation.IMemoryBufferReference memRef = buf.CreateReference())
                            {
                                IntPtr dstPtr;
                                uint cap;
                                ((IMemoryBufferByteAccess)memRef).GetBuffer(out dstPtr, out cap);
                                Windows.Graphics.Imaging.BitmapPlaneDescription plane = buf.GetPlaneDescription(0);

                                if (dstPtr == IntPtr.Zero || plane.StartIndex < 0 || plane.Stride < rowBytes)
                                {
                                    throw new InvalidOperationException("Invalid WinRT SoftwareBitmap buffer layout.");
                                }

                                long requiredDstEnd = checked((long)plane.StartIndex + (long)(bandH - 1) * (long)plane.Stride + (long)rowBytes);
                                if (requiredDstEnd <= 0L || requiredDstEnd > (long)cap)
                                {
                                    throw new InvalidOperationException("WinRT SoftwareBitmap buffer capacity too small.");
                                }

                                long requiredSrcEnd = checked((long)(y0 + bandH - 1) * srcStride + (long)rowBytes);
                                if (requiredSrcEnd <= 0L || requiredSrcEnd > srcLimit)
                                {
                                    throw new InvalidOperationException("Source bitmap copy bounds exceeded.");
                                }

                                long dstBase = checked(dstPtr.ToInt64() + (long)plane.StartIndex);

                                if (srcStride == rowBytes && plane.Stride == rowBytes)
                                {
                                    long copyLen = checked((long)rowBytes * (long)bandH);
                                    if (checked((long)plane.StartIndex + copyLen) > (long)cap || copyLen > (long)uint.MaxValue)
                                    {
                                        throw new InvalidOperationException("WinRT SoftwareBitmap bulk copy bounds exceeded.");
                                    }
                                    CopyNativeMemory(
                                        new IntPtr(dstBase),
                                        new IntPtr(checked(srcBase + (long)y0 * srcStride)),
                                        new UIntPtr((uint)copyLen));
                                }
                                else
                                {
                                    UIntPtr rowLen = new UIntPtr((uint)rowBytes);
                                    for (int y = 0; y < bandH; y++)
                                    {
                                        CopyNativeMemory(
                                            new IntPtr(checked(dstBase + (long)y * (long)plane.Stride)),
                                            new IntPtr(checked(srcBase + (long)(y0 + y) * srcStride)),
                                            rowLen);
                                    }
                                }
                            }
                        }
                        catch
                        {
                            try { sb.Dispose(); } catch { }
                            throw;
                        }

                        OcrBandJob job = new OcrBandJob();
                        job.SoftBmp = sb;
                        job.BandIndex = i;
                        job.BandY0 = y0;
                        job.CoreY0 = coreY0;
                        job.CoreY1 = coreY1;
                        job.IsLastBand = (i == bands - 1);
                        jobs[i] = job;
                    }
                }
                catch
                {
                    for (int i = 0; i < jobs.Length; i++)
                    {
                        if (jobs[i] != null)
                        {
                            jobs[i].ReleaseUnstarted();
                            jobs[i] = null;
                        }
                    }
                    throw;
                }
                finally
                {
                    if (bd != null)
                    {
                        try { lockSource.UnlockBits(bd); } catch { }
                    }
                    if (ownsLockSource && lockSource != null)
                    {
                        try { lockSource.Dispose(); } catch { }
                    }
                }

                return jobs;
            }

            private static void EmitSplitOcrLineAnchors(
                IReadOnlyList<Windows.Media.Ocr.OcrWord> words,
                int bandIndex,
                int bandY0,
                int coreY0,
                int coreY1,
                bool isLastBand,
                double bmpW,
                double bmpH,
                double regionX1,
                double regionY1,
                double spanX,
                double spanY,
                List<OcrCandidate> dest)
            {
                int count = words.Count;
                if (count == 0) return;

                // Split a line into separate clickable segments whenever there is a horizontal gap
                // > max(12.0, 1.45 * refH) so adjacent buttons/tabs do not merge.
                int segStart = 0;
                for (int i = 0; i < count; i++)
                {
                    bool splitAfter = (i == count - 1);
                    if (!splitAfter)
                    {
                        Windows.Foundation.Rect rCur = words[i].BoundingRect;
                        Windows.Foundation.Rect rNext = words[i + 1].BoundingRect;
                        double gap = rNext.X - (rCur.X + rCur.Width);
                        double refH = Math.Max(rCur.Height, rNext.Height);
                        double splitThresh = Math.Max(12.0, refH * 1.45);
                        if (gap > splitThresh)
                        {
                            splitAfter = true;
                        }
                    }

                    if (splitAfter)
                    {
                        BuildSegmentAnchor(
                            words, segStart, i, bandIndex, bandY0, coreY0, coreY1, isLastBand,
                            bmpW, bmpH, regionX1, regionY1, spanX, spanY, dest);
                        segStart = i + 1;
                    }
                }
            }

            private static void BuildSegmentAnchor(
                IReadOnlyList<Windows.Media.Ocr.OcrWord> words,
                int startIdx,
                int endIdx,
                int bandIndex,
                int bandY0,
                int coreY0,
                int coreY1,
                bool isLastBand,
                double bmpW,
                double bmpH,
                double regionX1,
                double regionY1,
                double spanX,
                double spanY,
                List<OcrCandidate> dest)
            {
                double minX = double.MaxValue;
                double minY = double.MaxValue;
                double maxR = double.MinValue;
                double maxB = double.MinValue;
                StringBuilder textSb = new StringBuilder(48);

                for (int i = startIdx; i <= endIdx; i++)
                {
                    Windows.Media.Ocr.OcrWord w = words[i];
                    if (w == null) continue;
                    string wt = w.Text;
                    if (!string.IsNullOrEmpty(wt))
                    {
                        if (textSb.Length > 0) textSb.Append(' ');
                        textSb.Append(wt);
                    }

                    Windows.Foundation.Rect r = w.BoundingRect;
                    if (r.Width > 0 && r.Height > 0)
                    {
                        double wy = r.Y + bandY0;
                        if (r.X < minX) minX = r.X;
                        if (wy < minY) minY = wy;
                        if (r.X + r.Width > maxR) maxR = r.X + r.Width;
                        if (wy + r.Height > maxB) maxB = wy + r.Height;
                    }
                }

                string clean = SanitizeInline(textSb.ToString(), 52);
                if (clean.Length == 0 || minX >= maxR || minY >= maxB) return;

                if (clean.Length == 1 && !char.IsLetterOrDigit(clean[0])) return;

                double cx = (minX + maxR) * 0.5;
                double cy = (minY + maxB) * 0.5;

                // Assign overlap-zone segments strictly to the band owning their vertical center
                // (boundary jitter within +-14px is further merged by DeduplicateCrossBandCandidates)
                if (cy < (double)(coreY0 - 4) || (!isLastBand && cy >= (double)(coreY1 + 4)))
                {
                    return;
                }

                double bw = maxR - minX;
                double bh = maxB - minY;

                int x1000 = ClampInt((int)Math.Round(regionX1 + (cx / bmpW) * spanX), 0, 1000);
                int y1000 = ClampInt((int)Math.Round(regionY1 + (cy / bmpH) * spanY), 0, 1000);
                int w1000 = ClampInt((int)Math.Round((bw / bmpW) * spanX), 1, 1000);
                int h1000 = ClampInt((int)Math.Round((bh / bmpH) * spanY), 1, 1000);

                RawAnchor anchor = new RawAnchor();
                anchor.X1000 = x1000;
                anchor.Y1000 = y1000;
                anchor.W1000 = w1000;
                anchor.H1000 = h1000;
                anchor.Source = "OCR";
                anchor.Role = "OCR";
                anchor.AutoId = "";
                anchor.Label = clean;
                anchor.ValueText = "";
                anchor.PriorityBucket = (y1000 < 90) ? 2 : 3;

                OcrCandidate cand = new OcrCandidate();
                cand.Anchor = anchor;
                cand.CenterXPx = cx;
                cand.CenterYPx = cy;
                cand.NormText = clean.ToLowerInvariant();
                cand.BandIndex = bandIndex;
                dest.Add(cand);
            }

            private sealed class OcrReadableLine
            {
                public string Text;
                public double Left;
                public double Right;
                public double CenterY;
                public double Height;
                public int BandIndex;
                public string NormText;
            }

            public static List<string> RecognizeReadableLines(
                Bitmap bmp,
                bool preferEnglish,
                int timeoutMs,
                CancellationToken cancel)
            {
                List<string> resultLines = new List<string>(64);
                if (cancel.IsCancellationRequested || bmp == null || bmp.Width <= 0 || bmp.Height <= 0)
                {
                    return resultLines;
                }

                Stopwatch totalOcrSw = Stopwatch.StartNew();
                Interlocked.Exchange(ref _lastOcrUsedMs, UptimeClock.ElapsedMilliseconds);

                OcrEngineSlot[] pool = GetOrCreatePool(preferEnglish, cancel);
                if (pool == null || pool.Length == 0 || cancel.IsCancellationRequested)
                {
                    return resultLines;
                }

                uint fullDpiMaxDim = Math.Min(1920u, Windows.Media.Ocr.OcrEngine.MaxImageDimension);
                if (fullDpiMaxDim < (uint)MaxOcrWidth)
                {
                    fullDpiMaxDim = Math.Min((uint)MaxOcrWidth, Windows.Media.Ocr.OcrEngine.MaxImageDimension);
                }

                Bitmap workBmp = bmp;
                bool ownsWorkBmp = false;
                if ((uint)bmp.Width > fullDpiMaxDim || (uint)bmp.Height > Windows.Media.Ocr.OcrEngine.MaxImageDimension)
                {
                    double scale = Math.Min(
                        (double)fullDpiMaxDim / (double)bmp.Width,
                        (double)Windows.Media.Ocr.OcrEngine.MaxImageDimension / (double)bmp.Height);
                    int nw = Math.Max(2, (int)Math.Floor(bmp.Width * scale));
                    int nh = Math.Max(2, (int)Math.Floor(bmp.Height * scale));
                    workBmp = ResizeBitmapFast(bmp, nw, nh);
                    ownsWorkBmp = true;
                }

                try
                {
                    if (cancel.IsCancellationRequested) return resultLines;

                    int effectiveTimeout = timeoutMs > 0 ? timeoutMs : 1200;
                    int semAcquireMs = Math.Min(effectiveTimeout, 400);
                    bool semEntered = false;
                    try
                    {
                        semEntered = ExecSemaphore.Wait(semAcquireMs, cancel);
                    }
                    catch (OperationCanceledException)
                    {
                        return resultLines;
                    }

                    if (!semEntered)
                    {
                        return resultLines;
                    }

                    try
                    {
                        if (cancel.IsCancellationRequested) return resultLines;

                        int h = workBmp.Height;
                        int desiredBands = (h >= MinHeightForParallelBands && pool.Length >= 2)
                            ? Math.Min(ParallelBandCount, pool.Length)
                            : 1;

                        List<OcrEngineSlot> claimedSlots = new List<OcrEngineSlot>(desiredBands);
                        for (int i = 0; i < pool.Length && claimedSlots.Count < desiredBands; i++)
                        {
                            OcrEngineSlot s = pool[i];
                            if (s != null && s.Engine != null && s.TryClaim())
                            {
                                claimedSlots.Add(s);
                            }
                        }

                        if (claimedSlots.Count == 0)
                        {
                            return resultLines;
                        }

                        int bands = (h >= MinHeightForParallelBands && claimedSlots.Count >= 2)
                            ? claimedSlots.Count
                            : 1;
                        for (int k = bands; k < claimedSlots.Count; k++)
                        {
                            claimedSlots[k].ReleaseBusy();
                        }

                        OcrBandJob[] jobs = null;
                        bool[] slotReleasedByStart = new bool[bands];
                        try
                        {
                            jobs = CreateBandJobsFromGdiBitmap(workBmp, bands);
                            if (jobs == null || jobs.Length == 0)
                            {
                                return resultLines;
                            }

                            for (int b = 0; b < jobs.Length; b++)
                            {
                                if (cancel.IsCancellationRequested) break;

                                OcrBandJob job = jobs[b];
                                OcrEngineSlot slot = claimedSlots[b];
                                Windows.Media.Ocr.OcrEngine engine = slot.Engine;
                                if (engine == null) break;

                                Windows.Foundation.IAsyncOperation<Windows.Media.Ocr.OcrResult> op = engine.RecognizeAsync(job.SoftBmp);
                                job.Slot = slot;
                                job.Op = op;
                                try
                                {
                                    slotReleasedByStart[b] = true;
                                    op.Completed = delegate(
                                        Windows.Foundation.IAsyncOperation<Windows.Media.Ocr.OcrResult> asyncInfo,
                                        Windows.Foundation.AsyncStatus status)
                                    {
                                        try
                                        {
                                            if (status == Windows.Foundation.AsyncStatus.Completed)
                                            {
                                                job.Result = asyncInfo.GetResults();
                                                job.CompletedOk = true;
                                            }
                                        }
                                        catch
                                        {
                                        }
                                        finally
                                        {
                                            job.Op = null;
                                            try { asyncInfo.Close(); } catch { }
                                            OcrEngineSlot sDone = job.Slot;
                                            job.Slot = null;
                                            if (sDone != null) sDone.ReleaseBusy();
                                            try { job.DoneEvt.Set(); } catch { }
                                            job.ReleaseResourcesIfReady();
                                        }
                                    };
                                    job.Started = true;
                                }
                                catch
                                {
                                    slotReleasedByStart[b] = false;
                                    job.Op = null;
                                    job.Slot = null;
                                    try { op.Cancel(); } catch { }
                                    try { op.Close(); } catch { }
                                    throw;
                                }
                            }

                            for (int b = 0; b < jobs.Length; b++)
                            {
                                OcrBandJob job = jobs[b];
                                if (!job.Started) continue;

                                int remain = effectiveTimeout - (int)totalOcrSw.ElapsedMilliseconds;
                                if (remain < 1) remain = 1;
                                bool completed = false;
                                try
                                {
                                    if (!cancel.IsCancellationRequested)
                                    {
                                        completed = job.DoneEvt.Wait(remain, cancel);
                                    }
                                }
                                catch (OperationCanceledException)
                                {
                                    completed = false;
                                }
                                catch
                                {
                                    completed = false;
                                }

                                if (!completed)
                                {
                                    Windows.Foundation.IAsyncOperation<Windows.Media.Ocr.OcrResult> runningOp = job.Op;
                                    if (runningOp != null)
                                    {
                                        try { runningOp.Cancel(); } catch { }
                                    }
                                }
                            }

                            if (!cancel.IsCancellationRequested)
                            {
                                List<OcrReadableLine> rawLines = new List<OcrReadableLine>(128);
                                for (int b = 0; b < jobs.Length; b++)
                                {
                                    OcrBandJob job = jobs[b];
                                    if (!job.Started || !job.CompletedOk) continue;
                                    Windows.Media.Ocr.OcrResult ocrRes = job.Result;
                                    if (ocrRes != null && ocrRes.Lines != null && ocrRes.Lines.Count > 0)
                                    {
                                        IReadOnlyList<Windows.Media.Ocr.OcrLine> lines = ocrRes.Lines;
                                        for (int i = 0; i < lines.Count; i++)
                                        {
                                            Windows.Media.Ocr.OcrLine line = lines[i];
                                            if (line == null || line.Words == null || line.Words.Count == 0) continue;

                                            EmitReadableLineSegments(
                                                line.Words,
                                                job.BandIndex,
                                                job.BandY0,
                                                job.CoreY0,
                                                job.CoreY1,
                                                job.IsLastBand,
                                                rawLines);
                                        }
                                    }
                                }

                                DeduplicateAndOrderReadableLines(rawLines, (double)workBmp.Width, (double)workBmp.Height, resultLines);
                            }
                        }
                        finally
                        {
                            if (jobs != null)
                            {
                                for (int b = 0; b < jobs.Length; b++)
                                {
                                    OcrBandJob job = jobs[b];
                                    if (job == null) continue;
                                    if (job.Started)
                                    {
                                        if (!job.DoneEvt.IsSet)
                                        {
                                            Windows.Foundation.IAsyncOperation<Windows.Media.Ocr.OcrResult> runningOp = job.Op;
                                            if (runningOp != null)
                                            {
                                                try { runningOp.Cancel(); } catch { }
                                            }
                                        }
                                        job.ReleaseResourcesIfReady();
                                    }
                                    else
                                    {
                                        job.ReleaseUnstarted();
                                    }
                                }
                            }

                            for (int b = 0; b < bands; b++)
                            {
                                if (!slotReleasedByStart[b])
                                {
                                    claimedSlots[b].ReleaseBusy();
                                }
                            }
                        }

                        Interlocked.Exchange(ref _lastOcrUsedMs, UptimeClock.ElapsedMilliseconds);
                        return resultLines;
                    }
                    finally
                    {
                        try { ExecSemaphore.Release(); } catch { }
                    }
                }
                finally
                {
                    if (ownsWorkBmp && workBmp != null)
                    {
                        try { workBmp.Dispose(); } catch { }
                    }
                }
            }

            private static void EmitReadableLineSegments(
                IReadOnlyList<Windows.Media.Ocr.OcrWord> words,
                int bandIndex,
                int bandY0,
                int coreY0,
                int coreY1,
                bool isLastBand,
                List<OcrReadableLine> dest)
            {
                int count = words.Count;
                if (count == 0) return;

                // Keep normal sentences intact; split only across distinct UI columns (wide horizontal gap)
                int segStart = 0;
                for (int i = 0; i < count; i++)
                {
                    bool splitAfter = (i == count - 1);
                    if (!splitAfter)
                    {
                        Windows.Foundation.Rect rCur = words[i].BoundingRect;
                        Windows.Foundation.Rect rNext = words[i + 1].BoundingRect;
                        double gap = rNext.X - (rCur.X + rCur.Width);
                        double refH = Math.Max(rCur.Height, rNext.Height);
                        double colThresh = Math.Max(64.0, refH * 3.8);
                        if (gap > colThresh)
                        {
                            splitAfter = true;
                        }
                    }

                    if (splitAfter)
                    {
                        BuildReadableLineSegment(words, segStart, i, bandIndex, bandY0, coreY0, coreY1, isLastBand, dest);
                        segStart = i + 1;
                    }
                }
            }

            private static void BuildReadableLineSegment(
                IReadOnlyList<Windows.Media.Ocr.OcrWord> words,
                int startIdx,
                int endIdx,
                int bandIndex,
                int bandY0,
                int coreY0,
                int coreY1,
                bool isLastBand,
                List<OcrReadableLine> dest)
            {
                double minX = double.MaxValue;
                double minY = double.MaxValue;
                double maxR = double.MinValue;
                double maxB = double.MinValue;
                StringBuilder textSb = new StringBuilder(96);

                for (int i = startIdx; i <= endIdx; i++)
                {
                    Windows.Media.Ocr.OcrWord w = words[i];
                    if (w == null) continue;
                    string wt = w.Text;
                    if (!string.IsNullOrEmpty(wt))
                    {
                        if (textSb.Length > 0) textSb.Append(' ');
                        textSb.Append(wt);
                    }

                    Windows.Foundation.Rect r = w.BoundingRect;
                    if (r.Width > 0 && r.Height > 0)
                    {
                        double wy = r.Y + bandY0;
                        if (r.X < minX) minX = r.X;
                        if (wy < minY) minY = wy;
                        if (r.X + r.Width > maxR) maxR = r.X + r.Width;
                        if (wy + r.Height > maxB) maxB = wy + r.Height;
                    }
                }

                string clean = NormalizeReadableLine(textSb.ToString(), 800);
                if (clean.Length == 0 || minX >= maxR || minY >= maxB) return;

                double cy = (minY + maxB) * 0.5;
                if (cy < (double)(coreY0 - 4) || (!isLastBand && cy >= (double)(coreY1 + 4)))
                {
                    return;
                }

                OcrReadableLine item = new OcrReadableLine();
                item.Text = clean;
                item.Left = minX;
                item.Right = maxR;
                item.CenterY = cy;
                item.Height = Math.Max(8.0, maxB - minY);
                item.BandIndex = bandIndex;
                item.NormText = clean.ToLowerInvariant();
                dest.Add(item);
            }

            private static void DeduplicateAndOrderReadableLines(
                List<OcrReadableLine> rawLines,
                double bmpWidth,
                double bmpHeight,
                List<string> dest)
            {
                if (rawLines == null || rawLines.Count == 0) return;

                // 1. Cross-band seam deduplication near parallel band boundary:
                //    deduplicate lines within 1 line-height vertical overlap & horizontal overlap
                //    when substring containment OR >=0.80 prefix/character similarity holds, keeping the longer/cleaner line.
                List<OcrReadableLine> deduped = new List<OcrReadableLine>(rawLines.Count);
                for (int i = 0; i < rawLines.Count; i++)
                {
                    OcrReadableLine c = rawLines[i];
                    if (c == null || string.IsNullOrEmpty(c.Text)) continue;

                    bool duplicate = false;
                    for (int j = 0; j < deduped.Count; j++)
                    {
                        OcrReadableLine ex = deduped[j];
                        if (ex.BandIndex == c.BandIndex) continue;

                        double yTol = Math.Max(14.0, Math.Max(ex.Height, c.Height));
                        if (Math.Abs(ex.CenterY - c.CenterY) > yTol) continue;

                        bool horizOverlap = (Math.Min(ex.Right, c.Right) >= Math.Max(ex.Left, c.Left) - 28.0) ||
                                            (Math.Abs(ex.Left - c.Left) <= 28.0);
                        if (!horizOverlap) continue;

                        if (AreSeamLinesDuplicate(ex, c))
                        {
                            if (IsBetterSeamCandidate(c, ex))
                            {
                                deduped[j] = c;
                            }
                            duplicate = true;
                            break;
                        }
                    }

                    if (!duplicate)
                    {
                        deduped.Add(c);
                    }
                }

                if (deduped.Count == 0) return;

                // 2. Detect split-pane layout (left sidebar x < ~0.34*W and/or right rail x > ~0.70*W)
                //    separated by a vertical whitespace gutter so sidebar titles never interleave with main content.
                double leftSplitX;
                bool hasLeftSidebar = TryDetectVerticalPaneGutter(deduped, bmpWidth, bmpHeight, 0.12, 0.36, out leftSplitX);
                double rightSplitX;
                bool hasRightRail = TryDetectVerticalPaneGutter(deduped, bmpWidth, bmpHeight, 0.68, 0.88, out rightSplitX);
                if (hasLeftSidebar && hasRightRail && (rightSplitX - leftSplitX) < bmpWidth * 0.30)
                {
                    // Keep the stronger/wider main pane boundary if both splits are too close
                    hasRightRail = false;
                }

                if (!hasLeftSidebar && !hasRightRail)
                {
                    AppendRowBucketedColumnLines(deduped, dest);
                    return;
                }

                double topChromeY = bmpHeight * 0.10;
                double bottomChromeY = bmpHeight * 0.92;

                List<OcrReadableLine> topChrome = new List<OcrReadableLine>(8);
                List<OcrReadableLine> mainPane = new List<OcrReadableLine>(deduped.Count);
                List<OcrReadableLine> leftSidebar = new List<OcrReadableLine>(deduped.Count / 3 + 4);
                List<OcrReadableLine> rightRail = new List<OcrReadableLine>(deduped.Count / 4 + 4);
                List<OcrReadableLine> bottomChrome = new List<OcrReadableLine>(8);

                for (int i = 0; i < deduped.Count; i++)
                {
                    OcrReadableLine seg = deduped[i];
                    bool inLeft = hasLeftSidebar && (seg.Right <= leftSplitX + 4.0);
                    bool inRight = hasRightRail && (seg.Left >= rightSplitX - 4.0);
                    bool crossesLeft = hasLeftSidebar && (seg.Left < leftSplitX - 4.0 && seg.Right > leftSplitX + 4.0);
                    bool crossesRight = hasRightRail && (seg.Left < rightSplitX - 4.0 && seg.Right > rightSplitX + 4.0);

                    if (crossesLeft || crossesRight)
                    {
                        if (seg.CenterY <= topChromeY)
                        {
                            topChrome.Add(seg);
                        }
                        else if (seg.CenterY >= bottomChromeY)
                        {
                            bottomChrome.Add(seg);
                        }
                        else
                        {
                            mainPane.Add(seg);
                        }
                    }
                    else if (inLeft)
                    {
                        leftSidebar.Add(seg);
                    }
                    else if (inRight)
                    {
                        rightRail.Add(seg);
                    }
                    else
                    {
                        mainPane.Add(seg);
                    }
                }

                // Emit top chrome -> MAIN CONTENT COLUMN FIRST -> left sidebar -> right rail -> bottom chrome
                AppendRowBucketedColumnLines(topChrome, dest);
                AppendRowBucketedColumnLines(mainPane, dest);
                AppendRowBucketedColumnLines(leftSidebar, dest);
                AppendRowBucketedColumnLines(rightRail, dest);
                AppendRowBucketedColumnLines(bottomChrome, dest);
            }

            private static bool TryDetectVerticalPaneGutter(
                List<OcrReadableLine> lines,
                double bmpWidth,
                double bmpHeight,
                double minFrac,
                double maxFrac,
                out double bestSplitX)
            {
                bestSplitX = 0.0;
                if (lines == null || lines.Count < 6 || bmpWidth < 400.0 || bmpHeight < 200.0)
                {
                    return false;
                }

                double topIgnoreY = bmpHeight * 0.10;
                double bottomIgnoreY = bmpHeight * 0.92;
                double xStart = bmpWidth * minFrac;
                double xEnd = bmpWidth * maxFrac;
                double step = Math.Max(8.0, bmpWidth / 120.0);
                double minGutterWidth = Math.Max(18.0, bmpWidth * 0.012);

                int bestCross = int.MaxValue;
                double bestGutterWidth = -1.0;
                bool found = false;

                for (double candX = xStart; candX <= xEnd; candX += step)
                {
                    int leftCount = 0;
                    int rightCount = 0;
                    int bodyCross = 0;
                    double leftMaxRight = double.MinValue;
                    double rightMinLeft = double.MaxValue;
                    double leftMinY = double.MaxValue;
                    double leftMaxY = double.MinValue;
                    double rightMinY = double.MaxValue;
                    double rightMaxY = double.MinValue;

                    for (int i = 0; i < lines.Count; i++)
                    {
                        OcrReadableLine seg = lines[i];
                        bool inBodyY = (seg.CenterY > topIgnoreY && seg.CenterY < bottomIgnoreY);
                        if (seg.Right <= candX)
                        {
                            if (inBodyY)
                            {
                                leftCount++;
                                if (seg.Right > leftMaxRight) leftMaxRight = seg.Right;
                                if (seg.CenterY < leftMinY) leftMinY = seg.CenterY;
                                if (seg.CenterY > leftMaxY) leftMaxY = seg.CenterY;
                            }
                        }
                        else if (seg.Left >= candX)
                        {
                            if (inBodyY)
                            {
                                rightCount++;
                                if (seg.Left < rightMinLeft) rightMinLeft = seg.Left;
                                if (seg.CenterY < rightMinY) rightMinY = seg.CenterY;
                                if (seg.CenterY > rightMaxY) rightMaxY = seg.CenterY;
                            }
                        }
                        else if (inBodyY)
                        {
                            bodyCross++;
                        }
                    }

                    int maxAllowedCross = (leftCount + rightCount >= 16) ? 1 : 0;
                    if (bodyCross > maxAllowedCross) continue;
                    if (leftCount < 3 || rightCount < 3) continue;
                    if (leftMaxRight <= double.MinValue || rightMinLeft >= double.MaxValue) continue;

                    double gutterW = rightMinLeft - leftMaxRight;
                    if (gutterW < minGutterWidth) continue;

                    double leftSpanY = leftMaxY - leftMinY;
                    double rightSpanY = rightMaxY - rightMinY;
                    if (leftSpanY < 40.0 || rightSpanY < 40.0) continue;

                    if (bodyCross < bestCross || (bodyCross == bestCross && gutterW > bestGutterWidth))
                    {
                        bestCross = bodyCross;
                        bestGutterWidth = gutterW;
                        bestSplitX = (leftMaxRight + rightMinLeft) * 0.5;
                        found = true;
                    }
                }

                return found;
            }

            private static void AppendRowBucketedColumnLines(List<OcrReadableLine> colLines, List<string> dest)
            {
                if (colLines == null || colLines.Count == 0) return;

                // Sort top-to-bottom by Y center, then left-to-right
                colLines.Sort(delegate(OcrReadableLine a, OcrReadableLine b)
                {
                    int cmpY = a.CenterY.CompareTo(b.CenterY);
                    if (cmpY != 0) return cmpY;
                    return a.Left.CompareTo(b.Left);
                });

                // Bucket into visual rows by line height, sort each row strictly left-to-right
                int idx = 0;
                while (idx < colLines.Count)
                {
                    List<OcrReadableLine> row = new List<OcrReadableLine>(4);
                    OcrReadableLine first = colLines[idx];
                    row.Add(first);
                    double rowCenterY = first.CenterY;
                    double rowH = ClampDouble(first.Height, 10.0, 48.0);
                    idx++;

                    while (idx < colLines.Count)
                    {
                        OcrReadableLine next = colLines[idx];
                        double nextH = ClampDouble(next.Height, 10.0, 48.0);
                        double tol = Math.Max(8.0, 0.55 * Math.Min(rowH, nextH));
                        if (Math.Abs(next.CenterY - rowCenterY) <= tol)
                        {
                            row.Add(next);
                            rowCenterY = (rowCenterY * (row.Count - 1) + next.CenterY) / (double)row.Count;
                            idx++;
                        }
                        else
                        {
                            break;
                        }
                    }

                    if (row.Count > 1)
                    {
                        row.Sort(delegate(OcrReadableLine a, OcrReadableLine b)
                        {
                            int cmpX = a.Left.CompareTo(b.Left);
                            if (cmpX != 0) return cmpX;
                            return a.CenterY.CompareTo(b.CenterY);
                        });
                    }

                    StringBuilder curLine = new StringBuilder(row[0].Text);
                    double prevRight = row[0].Right;
                    double curH = ClampDouble(row[0].Height, 10.0, 48.0);
                    for (int r = 1; r < row.Count; r++)
                    {
                        OcrReadableLine seg = row[r];
                        double gap = seg.Left - prevRight;
                        double colGapThresh = Math.Max(64.0, 3.8 * Math.Max(curH, ClampDouble(seg.Height, 10.0, 48.0)));
                        if (gap <= colGapThresh)
                        {
                            if (curLine.Length > 0) curLine.Append(' ');
                            curLine.Append(seg.Text);
                            if (seg.Right > prevRight) prevRight = seg.Right;
                        }
                        else
                        {
                            string flushed = curLine.ToString().Trim();
                            if (flushed.Length > 0) dest.Add(flushed);
                            curLine.Length = 0;
                            curLine.Append(seg.Text);
                            prevRight = seg.Right;
                            curH = ClampDouble(seg.Height, 10.0, 48.0);
                        }
                    }

                    string tail = curLine.ToString().Trim();
                    if (tail.Length > 0) dest.Add(tail);
                }
            }

            private static bool AreSeamLinesDuplicate(OcrReadableLine a, OcrReadableLine b)
            {
                string na = a.NormText;
                string nb = b.NormText;
                if (string.IsNullOrEmpty(na) || string.IsNullOrEmpty(nb)) return false;
                if (string.Equals(na, nb, StringComparison.Ordinal)) return true;

                string shorter = (na.Length <= nb.Length) ? na : nb;
                string longer = (na.Length <= nb.Length) ? nb : na;

                // Substring containment (e.g. band-clipped prefix/suffix vs full clean line)
                if (shorter.Length >= 3)
                {
                    if (longer.IndexOf(shorter, StringComparison.Ordinal) >= 0)
                    {
                        return true;
                    }
                }
                else if (Math.Abs(a.Left - b.Left) <= 18.0 &&
                         (longer.StartsWith(shorter, StringComparison.Ordinal) ||
                          longer.EndsWith(shorter, StringComparison.Ordinal)))
                {
                    return true;
                }

                // Prefix similarity >= 0.80
                int maxLen = longer.Length;
                int minLen = shorter.Length;
                int commonPrefix = 0;
                while (commonPrefix < minLen && na[commonPrefix] == nb[commonPrefix])
                {
                    commonPrefix++;
                }
                if ((double)commonPrefix / (double)maxLen >= 0.80)
                {
                    return true;
                }

                // Character similarity (normalized Levenshtein) >= 0.80
                if ((double)minLen / (double)maxLen < 0.75)
                {
                    return false;
                }
                double charSim = ComputeNormalizedCharSimilarity(na, nb);
                return charSim >= 0.80;
            }

            private static double ComputeNormalizedCharSimilarity(string a, string b)
            {
                if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return 0.0;
                int lenA = Math.Min(a.Length, 256);
                int lenB = Math.Min(b.Length, 256);
                int maxLen = Math.Max(lenA, lenB);
                if (maxLen == 0) return 1.0;

                string s1 = a;
                string s2 = b;
                int m = lenA;
                int n = lenB;
                if (m < n)
                {
                    s1 = b;
                    s2 = a;
                    m = lenB;
                    n = lenA;
                }

                int[] prev = new int[n + 1];
                int[] curr = new int[n + 1];
                for (int j = 0; j <= n; j++) prev[j] = j;

                for (int i = 1; i <= m; i++)
                {
                    curr[0] = i;
                    char ca = s1[i - 1];
                    for (int j = 1; j <= n; j++)
                    {
                        int cost = (ca == s2[j - 1]) ? 0 : 1;
                        int del = prev[j] + 1;
                        int ins = curr[j - 1] + 1;
                        int sub = prev[j - 1] + cost;
                        int best = del < ins ? del : ins;
                        if (sub < best) best = sub;
                        curr[j] = best;
                    }
                    int[] tmp = prev;
                    prev = curr;
                    curr = tmp;
                }

                int dist = prev[n];
                return 1.0 - ((double)dist / (double)maxLen);
            }

            private static bool IsBetterSeamCandidate(OcrReadableLine candidate, OcrReadableLine existing)
            {
                int candAlnum = CountReadableAlphaNumChars(candidate.Text);
                int exAlnum = CountReadableAlphaNumChars(existing.Text);
                if (candAlnum != exAlnum) return candAlnum > exAlnum;
                if (candidate.Text.Length != existing.Text.Length) return candidate.Text.Length > existing.Text.Length;
                return candidate.Height > existing.Height + 1.0;
            }

            private static int CountReadableAlphaNumChars(string text)
            {
                if (string.IsNullOrEmpty(text)) return 0;
                int count = 0;
                for (int i = 0; i < text.Length; i++)
                {
                    if (char.IsLetterOrDigit(text[i])) count++;
                }
                return count;
            }
        }

        // =====================================================================
        // Unified UiMark Merging (18px Dedup, Max 64, Balanced Top/Mid/Bottom Thirds)
        // =====================================================================
        private static List<UiMark> MergeAndPublishMarks(
            List<RawAnchor> uiaAnchors,
            List<RawAnchor> ocrAnchors,
            int physW,
            int physH)
        {
            List<RawAnchor> combined = new List<RawAnchor>(160);
            if (uiaAnchors != null)
            {
                for (int i = 0; i < uiaAnchors.Count; i++) combined.Add(uiaAnchors[i]);
            }
            if (ocrAnchors != null)
            {
                for (int i = 0; i < ocrAnchors.Count; i++) combined.Add(ocrAnchors[i]);
            }

            List<int> order = new List<int>(combined.Count);
            for (int i = 0; i < combined.Count; i++) order.Add(i);
            order.Sort(delegate(int ia, int ib)
            {
                int cmp = combined[ia].PriorityBucket.CompareTo(combined[ib].PriorityBucket);
                if (cmp != 0) return cmp;
                return ia.CompareTo(ib);
            });

            // Step 1: Spatially deduplicate all candidates in priority order and bucket into screen thirds
            double dedupSq = DedupRadiusPx * DedupRadiusPx;
            List<RawAnchor> dedupedAll = new List<RawAnchor>(combined.Count);
            List<int> dedupedTopIdx = new List<int>(32);
            List<int> dedupedMidIdx = new List<int>(32);
            List<int> dedupedBotUpperIdx = new List<int>(24);
            List<int> dedupedBotLowerIdx = new List<int>(24);

            for (int oi = 0; oi < order.Count; oi++)
            {
                RawAnchor cand = combined[order[oi]];
                if (cand == null || string.IsNullOrEmpty(cand.Label)) continue;

                double cxPx = cand.X1000 * physW / 1000.0;
                double cyPx = cand.Y1000 * physH / 1000.0;

                bool tooClose = false;
                for (int j = 0; j < dedupedAll.Count; j++)
                {
                    RawAnchor ex = dedupedAll[j];
                    double dx = cxPx - (ex.X1000 * physW / 1000.0);
                    double dy = cyPx - (ex.Y1000 * physH / 1000.0);
                    if ((dx * dx + dy * dy) <= dedupSq)
                    {
                        tooClose = true;
                        break;
                    }
                }
                if (tooClose) continue;

                int keptIdx = dedupedAll.Count;
                dedupedAll.Add(cand);
                if (cand.Y1000 < 333)
                {
                    dedupedTopIdx.Add(keptIdx);
                }
                else if (cand.Y1000 < 667)
                {
                    dedupedMidIdx.Add(keptIdx);
                }
                else if (cand.Y1000 < BottomZoneMinY1000)
                {
                    dedupedBotUpperIdx.Add(keptIdx);
                }
                else
                {
                    dedupedBotLowerIdx.Add(keptIdx);
                }
            }

            // Step 2: Balance MaxMarks (64) across top (21), middle (22), and bottom (21) thirds
            // with water-filling redistribution and >= BottomZoneReservedSlots (10) preserved for y1000 >= 780.
            int botTotalCount = dedupedBotUpperIdx.Count + dedupedBotLowerIdx.Count;
            int takeTop = Math.Min(dedupedTopIdx.Count, MarkThirdQuotaTop);
            int takeMid = Math.Min(dedupedMidIdx.Count, MarkThirdQuotaMid);
            int takeBot = Math.Min(botTotalCount, MarkThirdQuotaBot);

            int leftover = MaxMarks - (takeTop + takeMid + takeBot);
            while (leftover > 0)
            {
                bool progressed = false;
                if (leftover > 0 && takeMid < dedupedMidIdx.Count)
                {
                    takeMid++;
                    leftover--;
                    progressed = true;
                }
                if (leftover > 0 && takeBot < botTotalCount)
                {
                    takeBot++;
                    leftover--;
                    progressed = true;
                }
                if (leftover > 0 && takeTop < dedupedTopIdx.Count)
                {
                    takeTop++;
                    leftover--;
                    progressed = true;
                }
                if (!progressed) break;
            }

            int takeBotLower = Math.Min(dedupedBotLowerIdx.Count, Math.Min(takeBot, BottomZoneReservedSlots));
            int takeBotUpper = Math.Min(dedupedBotUpperIdx.Count, takeBot - takeBotLower);
            int botLeftover = takeBot - (takeBotLower + takeBotUpper);
            if (botLeftover > 0)
            {
                takeBotLower = Math.Min(dedupedBotLowerIdx.Count, takeBotLower + botLeftover);
            }

            bool[] chosen = new bool[dedupedAll.Count];
            for (int i = 0; i < takeTop; i++) chosen[dedupedTopIdx[i]] = true;
            for (int i = 0; i < takeMid; i++) chosen[dedupedMidIdx[i]] = true;
            for (int i = 0; i < takeBotUpper; i++) chosen[dedupedBotUpperIdx[i]] = true;
            for (int i = 0; i < takeBotLower; i++) chosen[dedupedBotLowerIdx[i]] = true;

            List<UiMark> marks = new List<UiMark>(MaxMarks);
            for (int i = 0; i < dedupedAll.Count && marks.Count < MaxMarks; i++)
            {
                if (!chosen[i]) continue;
                RawAnchor cand = dedupedAll[i];

                UiMark m = new UiMark();
                m.Id = marks.Count + 1;
                m.X1000 = cand.X1000;
                m.Y1000 = cand.Y1000;
                m.W1000 = cand.W1000;
                m.H1000 = cand.H1000;
                m.Source = cand.Source ?? "UIA";
                m.Label = FormatMarkLabel(cand);
                marks.Add(m);
            }

            lock (LastMarksLock)
            {
                LastMarksById.Clear();
                for (int i = 0; i < marks.Count; i++)
                {
                    LastMarksById[marks[i].Id] = marks[i];
                }
            }

            return marks;
        }

        private static string FormatMarkLabel(RawAnchor a)
        {
            if (string.Equals(a.Source, "OCR", StringComparison.Ordinal))
            {
                return a.Label ?? "";
            }

            StringBuilder sb = new StringBuilder(72);
            if (!string.IsNullOrEmpty(a.Role))
            {
                sb.Append(a.Role);
            }
            if (!string.IsNullOrEmpty(a.Label))
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append('"');
                sb.Append(a.Label);
                sb.Append('"');
            }
            if (!string.IsNullOrEmpty(a.ValueText))
            {
                sb.Append(" (val=");
                sb.Append(a.ValueText);
                sb.Append(')');
            }
            return sb.ToString();
        }

        private static string FormatCombinedUiSummary(
            string procName,
            string winTitle,
            int uiaItemCount,
            int ocrItemCount,
            long uiaMs,
            long ocrMs,
            bool blindCached,
            List<UiMark> marks)
        {
            StringBuilder sb = new StringBuilder(Math.Max(160, marks.Count * 56));
            sb.Append("FG: ");
            sb.Append(SanitizeInline(procName, 48));
            sb.Append(" | ");
            sb.Append(SanitizeInline(winTitle, 64));
            sb.Append(" (UIA=");
            sb.Append(uiaItemCount);
            if (blindCached) sb.Append(" cached");
            sb.Append(' ');
            sb.Append(uiaMs);
            sb.Append("ms");
            if (ocrItemCount > 0 || ocrMs > 0L || uiaItemCount < 5)
            {
                sb.Append(", OCR=");
                sb.Append(ocrItemCount);
                sb.Append(' ');
                sb.Append(ocrMs);
                sb.Append("ms");
            }
            sb.Append(", marks=");
            sb.Append(marks.Count);
            sb.Append(')');

            if (marks.Count == 0)
            {
                sb.Append("\n(no UIA or OCR anchors detected — use coordinate grid [0..1000] or inspect zoom_region)");
                return sb.ToString();
            }

            for (int i = 0; i < marks.Count; i++)
            {
                UiMark m = marks[i];
                sb.Append('\n');
                sb.Append("[#");
                sb.Append(m.Id);
                sb.Append("] [");
                sb.Append(m.X1000);
                sb.Append(',');
                sb.Append(m.Y1000);
                sb.Append("] ");
                sb.Append(m.Source);
                sb.Append(' ');
                if (string.Equals(m.Source, "OCR", StringComparison.Ordinal))
                {
                    sb.Append('"');
                    sb.Append(m.Label);
                    sb.Append('"');
                }
                else
                {
                    sb.Append(m.Label);
                }
            }

            return sb.ToString();
        }

        internal static string FormatCompactUiSummary(
            string procName,
            string winTitle,
            List<UiMark> marks)
        {
            int totalCount = (marks != null) ? marks.Count : 0;
            string headerProc = SanitizeInline(procName, 36);
            if (string.IsNullOrEmpty(headerProc))
            {
                headerProc = SanitizeInline(winTitle, 32);
            }
            if (string.IsNullOrEmpty(headerProc))
            {
                headerProc = "unknown";
            }

            if (totalCount == 0)
            {
                return "FG: " + headerProc + " (0)\n(no anchors — use [0..1000] grid or zoom_region)";
            }

            bool[] keep = null;
            int keptCount = totalCount;
            if (totalCount > CompactFollowUpMaxSummaryMarks)
            {
                keep = new bool[totalCount];
                keptCount = 0;

                // Pass 1: Always preserve interactive input/form controls and bottom-zone controls (Y1000 >= 780)
                for (int i = 0; i < totalCount && keptCount < CompactFollowUpMaxSummaryMarks; i++)
                {
                    UiMark m = marks[i];
                    if (m == null) continue;
                    if (m.Y1000 >= BottomZoneMinY1000 || IsCompactPriorityControlMark(m))
                    {
                        keep[i] = true;
                        keptCount++;
                    }
                }

                // Pass 2: Reserve up to CompactFollowUpMaxTopChromeMarks for top-bar navigation/tabs
                int topChromeKept = 0;
                for (int i = 0; i < totalCount; i++)
                {
                    if (keep[i] && marks[i] != null && marks[i].Y1000 < BodyContentMinY1000)
                    {
                        topChromeKept++;
                    }
                }
                for (int i = 0; i < totalCount && keptCount < CompactFollowUpMaxSummaryMarks && topChromeKept < CompactFollowUpMaxTopChromeMarks; i++)
                {
                    if (keep[i]) continue;
                    UiMark m = marks[i];
                    if (m == null) continue;
                    if (m.Y1000 < BodyContentMinY1000)
                    {
                        keep[i] = true;
                        keptCount++;
                        topChromeKept++;
                    }
                }

                // Pass 3: Fill body-zone marks (BodyContentMinY1000 <= Y1000 < BottomZoneMinY1000)
                for (int i = 0; i < totalCount && keptCount < CompactFollowUpMaxSummaryMarks; i++)
                {
                    if (keep[i]) continue;
                    UiMark m = marks[i];
                    if (m == null) continue;
                    if (m.Y1000 >= BodyContentMinY1000)
                    {
                        keep[i] = true;
                        keptCount++;
                    }
                }

                // Pass 4: Fill any leftover slots if screen is mostly top-chrome
                for (int i = 0; i < totalCount && keptCount < CompactFollowUpMaxSummaryMarks; i++)
                {
                    if (keep[i] || marks[i] == null) continue;
                    keep[i] = true;
                    keptCount++;
                }
            }

            StringBuilder sb = new StringBuilder(Math.Max(96, keptCount * 36));
            sb.Append("FG: ");
            sb.Append(headerProc);
            sb.Append(" (");
            sb.Append(keptCount);
            if (keptCount < totalCount)
            {
                sb.Append('/');
                sb.Append(totalCount);
            }
            sb.Append(')');

            for (int i = 0; i < totalCount; i++)
            {
                if (keep != null && !keep[i]) continue;
                UiMark m = marks[i];
                if (m == null) continue;
                sb.Append('\n');
                AppendCompactMarkLine(sb, m);
            }

            return sb.ToString();
        }

        private static bool IsCompactPriorityControlMark(UiMark m)
        {
            if (m == null || string.IsNullOrEmpty(m.Label)) return false;
            if (string.Equals(m.Source, "OCR", StringComparison.Ordinal)) return false;
            return m.Label.StartsWith("Edit", StringComparison.Ordinal) ||
                   m.Label.StartsWith("ComboBox", StringComparison.Ordinal) ||
                   m.Label.StartsWith("CheckBox", StringComparison.Ordinal) ||
                   m.Label.StartsWith("Slider", StringComparison.Ordinal);
        }

        private static string TrimCompactText(string text, int maxLen)
        {
            if (string.IsNullOrEmpty(text) || maxLen <= 0) return "";
            string t = text.Trim();
            if (t.Length <= maxLen) return t;
            if (maxLen <= 1) return t.Substring(0, maxLen);
            return t.Substring(0, maxLen - 1).TrimEnd() + "~";
        }

        private static void AppendCompactMarkLine(StringBuilder sb, UiMark m)
        {
            sb.Append('#');
            sb.Append(m.Id);
            sb.Append(" [");
            sb.Append(m.X1000);
            sb.Append(',');
            sb.Append(m.Y1000);
            sb.Append("] ");

            string raw = m.Label ?? "";
            if (string.Equals(m.Source, "OCR", StringComparison.Ordinal))
            {
                sb.Append('"');
                sb.Append(TrimCompactText(raw, CompactFollowUpMaxLabelChars));
                sb.Append('"');
                return;
            }

            string role = "";
            string text = raw;
            string val = "";

            int firstQuote = raw.IndexOf('"');
            int secondQuote = (firstQuote >= 0) ? raw.IndexOf('"', firstQuote + 1) : -1;
            if (firstQuote >= 0 && secondQuote > firstQuote)
            {
                if (firstQuote > 0)
                {
                    role = raw.Substring(0, firstQuote).Trim();
                }
                text = raw.Substring(firstQuote + 1, secondQuote - firstQuote - 1);

                int valIdx = raw.IndexOf(" (val=", secondQuote + 1, StringComparison.Ordinal);
                if (valIdx >= 0)
                {
                    int valStart = valIdx + 6;
                    int valEnd = raw.EndsWith(")", StringComparison.Ordinal) ? (raw.Length - 1) : raw.Length;
                    if (valEnd > valStart)
                    {
                        val = raw.Substring(valStart, valEnd - valStart);
                    }
                }
            }
            else
            {
                int valIdx = raw.IndexOf(" (val=", StringComparison.Ordinal);
                if (valIdx >= 0)
                {
                    role = raw.Substring(0, valIdx).Trim();
                    text = role;
                    int valStart = valIdx + 6;
                    int valEnd = raw.EndsWith(")", StringComparison.Ordinal) ? (raw.Length - 1) : raw.Length;
                    if (valEnd > valStart)
                    {
                        val = raw.Substring(valStart, valEnd - valStart);
                    }
                }
            }

            string cleanText = TrimCompactText(text, CompactFollowUpMaxLabelChars);
            if (cleanText.Length == 0 && role.Length > 0)
            {
                cleanText = TrimCompactText(role, CompactFollowUpMaxLabelChars);
            }

            sb.Append('"');
            sb.Append(cleanText);
            sb.Append('"');

            bool keepRole = string.Equals(role, "Edit", StringComparison.Ordinal) ||
                            string.Equals(role, "ComboBox", StringComparison.Ordinal) ||
                            string.Equals(role, "CheckBox", StringComparison.Ordinal) ||
                            string.Equals(role, "Slider", StringComparison.Ordinal);
            string cleanVal = TrimCompactText(val, CompactFollowUpMaxValueChars);

            if (keepRole && cleanVal.Length > 0)
            {
                sb.Append(" [");
                sb.Append(role);
                sb.Append('=');
                sb.Append(cleanVal);
                sb.Append(']');
            }
            else if (keepRole)
            {
                sb.Append(" [");
                sb.Append(role);
                sb.Append(']');
            }
            else if (cleanVal.Length > 0)
            {
                sb.Append(" [=");
                sb.Append(cleanVal);
                sb.Append(']');
            }
        }

        // =====================================================================
        // GDI+ Capture, Resize, 64x48 Grayscale Thumbnail & Visual Overlays
        // =====================================================================
        private static void GetPrimaryScreenMetrics(out int physW, out int physH)
        {
            physW = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN);
            physH = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN);
            if (physW <= 0) physW = 1920;
            if (physH <= 0) physH = 1080;
        }

        private static Bitmap CaptureViewportBitmap(CaptureViewport vp, int maxWidth)
        {
            bool needsResize = (maxWidth > 0 && vp.Width > maxWidth);
            int targetW = needsResize ? maxWidth : vp.Width;
            int targetH = needsResize
                ? (int)Math.Round((double)targetW * (double)vp.Height / (double)vp.Width)
                : vp.Height;
            if (targetH < 1) targetH = 1;

            return CaptureScreenRectBitmap(vp.Left, vp.Top, vp.Width, vp.Height, targetW, targetH);
        }

        private static Bitmap CaptureScreenRectBitmap(int srcX, int srcY, int srcW, int srcH, int targetW, int targetH)
        {
            Bitmap targetBmp = new Bitmap(targetW, targetH, PixelFormat.Format32bppRgb);
            try
            {
                bool directOk = TryDirectScreenRectBlt(targetBmp, srcX, srcY, srcW, srcH, targetW, targetH);
                if (directOk)
                {
                    return targetBmp;
                }

                // Fallback via GDI+ CopyFromScreen; if this ALSO fails, throw instead of returning a black frame
                using (Bitmap raw = new Bitmap(srcW, srcH, PixelFormat.Format32bppRgb))
                {
                    using (Graphics g = Graphics.FromImage(raw))
                    {
                        g.CopyFromScreen(srcX, srcY, 0, 0, new Size(srcW, srcH), CopyPixelOperation.SourceCopy);
                    }
                    using (Graphics g2 = Graphics.FromImage(targetBmp))
                    {
                        g2.CompositingMode = CompositingMode.SourceCopy;
                        g2.CompositingQuality = CompositingQuality.HighSpeed;
                        g2.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        g2.SmoothingMode = SmoothingMode.None;
                        g2.PixelOffsetMode = PixelOffsetMode.Half;
                        g2.DrawImage(raw, new Rectangle(0, 0, targetW, targetH), 0, 0, srcW, srcH, GraphicsUnit.Pixel);
                    }
                }
                return targetBmp;
            }
            catch (Exception ex)
            {
                try { targetBmp.Dispose(); } catch { }
                throw new InvalidOperationException("Screen capture failed (StretchBlt and CopyFromScreen): " + ex.Message, ex);
            }
        }

        private static bool TryDirectScreenRectBlt(
            Bitmap targetBmp,
            int srcX,
            int srcY,
            int srcW,
            int srcH,
            int targetW,
            int targetH)
        {
            IntPtr hdcScreen = IntPtr.Zero;
            IntPtr hdcDest = IntPtr.Zero;
            Graphics g = null;
            try
            {
                hdcScreen = GetDC(IntPtr.Zero);
                if (hdcScreen == IntPtr.Zero) return false;

                g = Graphics.FromImage(targetBmp);
                hdcDest = g.GetHdc();
                if (hdcDest == IntPtr.Zero) return false;

                if (srcW != targetW || srcH != targetH)
                {
                    SetStretchBltMode(hdcDest, HALFTONE);
                    SetBrushOrgEx(hdcDest, 0, 0, IntPtr.Zero);
                    return StretchBlt(hdcDest, 0, 0, targetW, targetH, hdcScreen, srcX, srcY, srcW, srcH, SRCCOPY);
                }
                else
                {
                    return BitBlt(hdcDest, 0, 0, targetW, targetH, hdcScreen, srcX, srcY, SRCCOPY);
                }
            }
            catch
            {
                return false;
            }
            finally
            {
                if (g != null)
                {
                    if (hdcDest != IntPtr.Zero)
                    {
                        try { g.ReleaseHdc(hdcDest); } catch { }
                    }
                    g.Dispose();
                }
                if (hdcScreen != IntPtr.Zero)
                {
                    try { ReleaseDC(IntPtr.Zero, hdcScreen); } catch { }
                }
            }
        }

        private static Bitmap ResizeBitmapFast(Bitmap src, int targetW, int targetH)
        {
            Bitmap scaled = new Bitmap(targetW, targetH, PixelFormat.Format32bppRgb);
            try
            {
                using (Graphics g = Graphics.FromImage(scaled))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.CompositingQuality = CompositingQuality.HighSpeed;
                    g.InterpolationMode = InterpolationMode.Bilinear;
                    g.SmoothingMode = SmoothingMode.None;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(src, new Rectangle(0, 0, targetW, targetH), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel);
                }
                return scaled;
            }
            catch
            {
                try { scaled.Dispose(); } catch { }
                throw;
            }
        }

        private static byte[] ComputeTinyGrayThumbnail(Bitmap bmp)
        {
            byte[] thumb = new byte[ThumbW * ThumbH];
            if (bmp == null || bmp.Width <= 0 || bmp.Height <= 0) return thumb;

            int w = bmp.Width;
            int h = bmp.Height;
            int minRowBytes = checked(w * 4);
            Bitmap lockSource = bmp;
            bool ownsLockSource = false;
            BitmapData bd = null;

            try
            {
                Rectangle rect = new Rectangle(0, 0, w, h);
                bd = lockSource.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                if (bd.Scan0 == IntPtr.Zero || bd.Stride <= 0 || bd.Stride < minRowBytes)
                {
                    lockSource.UnlockBits(bd);
                    bd = null;

                    Bitmap topDown = new Bitmap(w, h, PixelFormat.Format32bppRgb);
                    try
                    {
                        using (Graphics g = Graphics.FromImage(topDown))
                        {
                            g.CompositingMode = CompositingMode.SourceCopy;
                            g.CompositingQuality = CompositingQuality.HighSpeed;
                            g.InterpolationMode = InterpolationMode.NearestNeighbor;
                            g.SmoothingMode = SmoothingMode.None;
                            g.DrawImage(bmp, rect, 0, 0, w, h, GraphicsUnit.Pixel);
                        }
                    }
                    catch
                    {
                        try { topDown.Dispose(); } catch { }
                        return thumb;
                    }

                    lockSource = topDown;
                    ownsLockSource = true;
                    bd = lockSource.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                    if (bd.Scan0 == IntPtr.Zero || bd.Stride <= 0 || bd.Stride < minRowBytes)
                    {
                        return thumb;
                    }
                }

                long scan0Base = bd.Scan0.ToInt64();
                long stride = bd.Stride;

                for (int ty = 0; ty < ThumbH; ty++)
                {
                    int y0 = ClampInt((ty * h) / ThumbH + (h / (ThumbH * 4)), 0, h - 1);
                    int y1 = ClampInt((ty * h) / ThumbH + (h * 3) / (ThumbH * 4), 0, h - 1);
                    IntPtr row0Ptr = new IntPtr(checked(scan0Base + (long)y0 * stride));
                    IntPtr row1Ptr = new IntPtr(checked(scan0Base + (long)y1 * stride));

                    for (int tx = 0; tx < ThumbW; tx++)
                    {
                        int x0 = ClampInt((tx * w) / ThumbW + (w / (ThumbW * 4)), 0, w - 1);
                        int x1 = ClampInt((tx * w) / ThumbW + (w * 3) / (ThumbW * 4), 0, w - 1);

                        int p00 = Marshal.ReadInt32(row0Ptr, x0 * 4);
                        int p01 = Marshal.ReadInt32(row0Ptr, x1 * 4);
                        int p10 = Marshal.ReadInt32(row1Ptr, x0 * 4);
                        int p11 = Marshal.ReadInt32(row1Ptr, x1 * 4);

                        int l00 = (77 * ((p00 >> 16) & 0xFF) + 150 * ((p00 >> 8) & 0xFF) + 29 * (p00 & 0xFF)) >> 8;
                        int l01 = (77 * ((p01 >> 16) & 0xFF) + 150 * ((p01 >> 8) & 0xFF) + 29 * (p01 & 0xFF)) >> 8;
                        int l10 = (77 * ((p10 >> 16) & 0xFF) + 150 * ((p10 >> 8) & 0xFF) + 29 * (p10 & 0xFF)) >> 8;
                        int l11 = (77 * ((p11 >> 16) & 0xFF) + 150 * ((p11 >> 8) & 0xFF) + 29 * (p11 & 0xFF)) >> 8;

                        thumb[ty * ThumbW + tx] = (byte)((l00 + l01 + l10 + l11) >> 2);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                if (bd != null)
                {
                    try { lockSource.UnlockBits(bd); } catch { }
                }
                if (ownsLockSource && lockSource != null)
                {
                    try { lockSource.Dispose(); } catch { }
                }
            }

            return thumb;
        }

        private static void DrawScreenOverlays(Bitmap bmp, bool drawCoordGrid, IList<UiMark> somMarks)
        {
            if (bmp == null) return;
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                if (drawCoordGrid)
                {
                    DrawNormalizedCoordGrid(g, bmp.Width, bmp.Height);
                }
                else
                {
                    DrawEdgeCoordinateRulerTicks(g, bmp.Width, bmp.Height);
                }

                if (somMarks != null && somMarks.Count > 0)
                {
                    DrawSomMarkPills(g, bmp.Width, bmp.Height, somMarks);
                }
            }
        }

        private static void DrawEdgeCoordinateRulerTicks(Graphics g, int w, int h)
        {
            if (w < 64 || h < 64) return;

            using (Pen shadowTick = new Pen(Color.FromArgb(60, 0, 0, 0), 1f))
            using (Pen majorTick = new Pen(Color.FromArgb(125, 0, 235, 255), 1f))
            using (Pen minorTick = new Pen(Color.FromArgb(80, 0, 235, 255), 1f))
            using (SolidBrush pillBg = new SolidBrush(Color.FromArgb(105, 20, 22, 26)))
            using (SolidBrush tickTxt = new SolidBrush(Color.FromArgb(175, 0, 235, 255)))
            using (Font tickFont = new Font("Segoe UI", 6.5f, FontStyle.Bold, GraphicsUnit.Point))
            {
                // Minor 50-unit ticks along outer edges
                for (int u = 50; u <= 950; u += 100)
                {
                    float px = (float)(u * (w - 1) / 1000.0);
                    float py = (float)(u * (h - 1) / 1000.0);
                    g.DrawLine(minorTick, px, 0f, px, 3f);
                    g.DrawLine(minorTick, px, (float)(h - 4), px, (float)(h - 1));
                    g.DrawLine(minorTick, 0f, py, 3f, py);
                    g.DrawLine(minorTick, (float)(w - 4), py, (float)(w - 1), py);
                }

                // Major 0..1000 ticks + compact low-opacity edge labels
                for (int u = 0; u <= 1000; u += 100)
                {
                    float px = (float)(u * (w - 1) / 1000.0);
                    float py = (float)(u * (h - 1) / 1000.0);

                    g.DrawLine(shadowTick, px + 1f, 0f, px + 1f, 6f);
                    g.DrawLine(majorTick, px, 0f, px, 6f);
                    g.DrawLine(majorTick, px, (float)(h - 5), px, (float)(h - 1));

                    g.DrawLine(shadowTick, 0f, py + 1f, 6f, py + 1f);
                    g.DrawLine(majorTick, 0f, py, 6f, py);
                    g.DrawLine(majorTick, (float)(w - 5), py, (float)(w - 1), py);

                    string lbl = u.ToString(CultureInfo.InvariantCulture);
                    SizeF sz = g.MeasureString(lbl, tickFont);
                    float rw = sz.Width + 1f;
                    float rh = Math.Max(8f, sz.Height - 2f);

                    // Top edge label
                    float topX = ClampFloat(px - rw * 0.5f, 1f, Math.Max(1f, w - rw - 1f));
                    g.FillRectangle(pillBg, topX, 6f, rw, rh);
                    g.DrawString(lbl, tickFont, tickTxt, topX + 0.5f, 5f);

                    // Left edge label (skip u=0 to avoid colliding with top-left corner label)
                    if (u > 0)
                    {
                        float leftY = ClampFloat(py - rh * 0.5f, 1f, Math.Max(1f, h - rh - 1f));
                        g.FillRectangle(pillBg, 6f, leftY, rw, rh);
                        g.DrawString(lbl, tickFont, tickTxt, 6.5f, leftY - 1f);
                    }
                }
            }
        }

        private static void DrawNormalizedCoordGrid(Graphics g, int w, int h)
        {
            using (Pen shadowPen = new Pen(Color.FromArgb(65, 0, 0, 0), 2f))
            using (Pen cyanPen = new Pen(Color.FromArgb(90, 0, 235, 255), 1f))
            using (SolidBrush pillBg = new SolidBrush(Color.FromArgb(185, 20, 22, 26)))
            using (SolidBrush interBg = new SolidBrush(Color.FromArgb(140, 20, 22, 26)))
            using (SolidBrush edgeTxt = new SolidBrush(Color.FromArgb(240, 0, 235, 255)))
            using (SolidBrush interTxt = new SolidBrush(Color.FromArgb(215, 0, 235, 255)))
            using (Font edgeFont = new Font("Segoe UI", 8f, FontStyle.Bold, GraphicsUnit.Point))
            using (Font interFont = new Font("Segoe UI", 7f, FontStyle.Bold, GraphicsUnit.Point))
            {
                for (int u = 100; u <= 900; u += 100)
                {
                    float px = (float)(u * w / 1000.0);
                    float py = (float)(u * h / 1000.0);

                    g.DrawLine(shadowPen, px + 1f, 0f, px + 1f, (float)h);
                    g.DrawLine(cyanPen, px, 0f, px, (float)h);

                    g.DrawLine(shadowPen, 0f, py + 1f, (float)w, py + 1f);
                    g.DrawLine(cyanPen, 0f, py, (float)w, py);

                    string lbl = u.ToString(CultureInfo.InvariantCulture);
                    SizeF sz = g.MeasureString(lbl, edgeFont);
                    float rw = sz.Width + 2f;
                    float rh = sz.Height - 1f;

                    float topX = ClampFloat(px - rw * 0.5f, 1f, w - rw - 1f);
                    g.FillRectangle(pillBg, topX, 1f, rw, rh);
                    g.DrawString(lbl, edgeFont, edgeTxt, topX + 1f, 0.5f);

                    float leftY = ClampFloat(py - rh * 0.5f, 1f, h - rh - 1f);
                    g.FillRectangle(pillBg, 1f, leftY, rw, rh);
                    g.DrawString(lbl, edgeFont, edgeTxt, 2f, leftY - 0.5f);
                }

                for (int uy = 200; uy <= 800; uy += 200)
                {
                    float py = (float)(uy * h / 1000.0);
                    for (int ux = 200; ux <= 800; ux += 200)
                    {
                        float px = (float)(ux * w / 1000.0);
                        string tag = ux.ToString(CultureInfo.InvariantCulture) + "," + uy.ToString(CultureInfo.InvariantCulture);
                        SizeF sz = g.MeasureString(tag, interFont);
                        float bx = ClampFloat(px + 2f, 2f, w - sz.Width - 2f);
                        float by = ClampFloat(py + 2f, 2f, h - sz.Height - 2f);
                        g.FillRectangle(interBg, bx, by, sz.Width, sz.Height - 1f);
                        g.DrawString(tag, interFont, interTxt, bx, by - 0.5f);
                    }
                }
            }
        }

        private static void DrawSomMarkPills(Graphics g, int w, int h, IList<UiMark> marks)
        {
            List<RectangleF> placed = new List<RectangleF>(marks.Count);

            using (Pen boxPen = new Pen(Color.FromArgb(150, 255, 209, 102), 1f))             // 1px translucent bounding box (alpha=150)
            using (SolidBrush dotHalo = new SolidBrush(Color.FromArgb(135, 20, 22, 26)))      // subtle dark contrast halo for center dot
            using (SolidBrush dotBrush = new SolidBrush(Color.FromArgb(225, 255, 209, 102)))  // 3px center anchor dot
            using (SolidBrush pillBg = new SolidBrush(Color.FromArgb(182, 20, 22, 26)))       // semi-transparent #14161A
            using (Pen pillBorder = new Pen(Color.FromArgb(185, 255, 209, 102), 1f))          // compact #FFD166 border
            using (SolidBrush textBrush = new SolidBrush(Color.FromArgb(245, 255, 209, 102))) // #FFD166 text
            using (Font pillFont = new Font("Segoe UI", 7.5f, FontStyle.Bold, GraphicsUnit.Point))
            {
                // Pass 1: Draw translucent 1px bounding boxes and 3px center anchor dots underneath badges
                for (int i = 0; i < marks.Count; i++)
                {
                    UiMark m = marks[i];
                    if (m == null || m.Id <= 0) continue;

                    float cx = (float)(m.X1000 * w / 1000.0);
                    float cy = (float)(m.Y1000 * h / 1000.0);
                    float bw = Math.Max(8f, (float)(m.W1000 * w / 1000.0));
                    float bh = Math.Max(8f, (float)(m.H1000 * h / 1000.0));

                    if (m.W1000 <= 850 || m.H1000 <= 700)
                    {
                        float bx = ClampFloat(cx - bw * 0.5f, 1f, Math.Max(1f, w - 3f));
                        float by = ClampFloat(cy - bh * 0.5f, 1f, Math.Max(1f, h - 3f));
                        float clampedBw = ClampFloat(bw, 4f, Math.Max(4f, w - bx - 1f));
                        float clampedBh = ClampFloat(bh, 4f, Math.Max(4f, h - by - 1f));
                        g.DrawRectangle(boxPen, bx, by, clampedBw, clampedBh);
                    }

                    // 3px center dot (+ 5px dark halo) marking exact click point
                    g.FillEllipse(dotHalo, cx - 2.5f, cy - 2.5f, 5f, 5f);
                    g.FillEllipse(dotBrush, cx - 1.5f, cy - 1.5f, 3f, 3f);
                }

                // Pass 2: Draw compact semi-transparent #N badges at top-right outside/corner
                // (never occluding left-side Play/action icons or checkboxes)
                for (int i = 0; i < marks.Count; i++)
                {
                    UiMark m = marks[i];
                    if (m == null || m.Id <= 0) continue;

                    string tag = "#" + m.Id.ToString(CultureInfo.InvariantCulture);
                    SizeF sz = g.MeasureString(tag, pillFont);
                    float pw = (float)Math.Ceiling(sz.Width) + 3f;
                    float ph = Math.Max(11f, (float)Math.Ceiling(sz.Height) - 1f);

                    float cx = (float)(m.X1000 * w / 1000.0);
                    float cy = (float)(m.Y1000 * h / 1000.0);
                    float halfW = Math.Max(4f, (float)(m.W1000 * w / 2000.0));
                    float halfH = Math.Max(4f, (float)(m.H1000 * h / 2000.0));

                    float boxTop = ClampFloat(cy - halfH, 1f, Math.Max(1f, h - 2f));
                    float boxRight = ClampFloat(cx + halfW, 2f, Math.Max(2f, w - 2f));
                    float boxBottom = ClampFloat(cy + halfH, 2f, Math.Max(2f, h - 2f));

                    // Candidate right-side placements (top-right outside -> top-right corner -> right middle -> bottom-right)
                    float trOutX = ClampFloat(boxRight + 1f, 2f, Math.Max(2f, w - pw - 2f));
                    float trOutY = ClampFloat(boxTop - ph + 2f, 2f, Math.Max(2f, h - ph - 2f));
                    float trCornerX = ClampFloat(boxRight - pw, 2f, Math.Max(2f, w - pw - 2f));
                    float trAboveY = ClampFloat(boxTop - ph - 1f, 2f, Math.Max(2f, h - ph - 2f));
                    float midRightY = ClampFloat(cy - ph * 0.5f, 2f, Math.Max(2f, h - ph - 2f));
                    float brOutY = ClampFloat(boxBottom + 1f, 2f, Math.Max(2f, h - ph - 2f));

                    RectangleF[] candidates = new RectangleF[]
                    {
                        new RectangleF((boxRight + 1f + pw <= w - 2f) ? trOutX : trCornerX, trOutY, pw, ph),
                        new RectangleF(trCornerX, trAboveY, pw, ph),
                        new RectangleF(trOutX, midRightY, pw, ph),
                        new RectangleF(trCornerX, brOutY, pw, ph)
                    };

                    RectangleF chosenRect = candidates[0];
                    bool foundFree = false;
                    for (int c = 0; c < candidates.Length; c++)
                    {
                        if (!IntersectsAny(candidates[c], placed))
                        {
                            chosenRect = candidates[c];
                            foundFree = true;
                            break;
                        }
                    }

                    if (!foundFree)
                    {
                        for (int attempt = 0; attempt < 3; attempt++)
                        {
                            if (!IntersectsAny(chosenRect, placed)) break;
                            float altY = ClampFloat(chosenRect.Y + ph + 1f, 2f, Math.Max(2f, h - ph - 2f));
                            chosenRect = new RectangleF(chosenRect.X, altY, pw, ph);
                        }
                    }

                    placed.Add(chosenRect);

                    g.FillRectangle(pillBg, chosenRect);
                    g.DrawRectangle(pillBorder, chosenRect.X, chosenRect.Y, chosenRect.Width, chosenRect.Height);
                    g.DrawString(tag, pillFont, textBrush, chosenRect.X + 1.5f, chosenRect.Y - 0.5f);
                }
            }
        }

        private static bool IntersectsAny(RectangleF r, List<RectangleF> placed)
        {
            for (int i = 0; i < placed.Count; i++)
            {
                if (placed[i].IntersectsWith(r)) return true;
            }
            return false;
        }

        private static void DrawZoomSubGrid(Bitmap bmp, double nx1, double ny1, double nx2, double ny2)
        {
            if (bmp == null) return;
            int w = bmp.Width;
            int h = bmp.Height;
            double spanX = Math.Max(1.0, nx2 - nx1);
            double spanY = Math.Max(1.0, ny2 - ny1);
            int step = (Math.Max(spanX, spanY) <= 250.0) ? 25 : 50;

            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                using (Pen shadowPen = new Pen(Color.FromArgb(75, 0, 0, 0), 2f))
                using (Pen majorPen = new Pen(Color.FromArgb(130, 0, 235, 255), 1.2f))
                using (Pen minorPen = new Pen(Color.FromArgb(75, 255, 209, 102), 1f))
                using (SolidBrush pillBg = new SolidBrush(Color.FromArgb(200, 20, 22, 26)))
                using (SolidBrush majorTxt = new SolidBrush(Color.FromArgb(250, 0, 235, 255)))
                using (SolidBrush minorTxt = new SolidBrush(Color.FromArgb(245, 255, 209, 102)))
                using (Font lblFont = new Font("Segoe UI", 8f, FontStyle.Bold, GraphicsUnit.Point))
                {
                    int startX = ((int)Math.Ceiling(nx1 / step)) * step;
                    for (int gx = startX; gx <= (int)Math.Floor(nx2); gx += step)
                    {
                        float px = (float)((gx - nx1) * w / spanX);
                        if (px < 2f || px > w - 2f) continue;
                        bool isMajor = (gx % 100 == 0);

                        g.DrawLine(shadowPen, px + 1f, 0f, px + 1f, (float)h);
                        g.DrawLine(isMajor ? majorPen : minorPen, px, 0f, px, (float)h);

                        string lbl = gx.ToString(CultureInfo.InvariantCulture);
                        SizeF sz = g.MeasureString(lbl, lblFont);
                        float tx = ClampFloat(px - sz.Width * 0.5f, 1f, w - sz.Width - 2f);
                        g.FillRectangle(pillBg, tx, 1f, sz.Width + 2f, sz.Height - 1f);
                        g.DrawString(lbl, lblFont, isMajor ? majorTxt : minorTxt, tx + 1f, 0.5f);
                    }

                    int startY = ((int)Math.Ceiling(ny1 / step)) * step;
                    for (int gy = startY; gy <= (int)Math.Floor(ny2); gy += step)
                    {
                        float py = (float)((gy - ny1) * h / spanY);
                        if (py < 2f || py > h - 2f) continue;
                        bool isMajor = (gy % 100 == 0);

                        g.DrawLine(shadowPen, 0f, py + 1f, (float)w, py + 1f);
                        g.DrawLine(isMajor ? majorPen : minorPen, 0f, py, (float)w, py);

                        string lbl = gy.ToString(CultureInfo.InvariantCulture);
                        SizeF sz = g.MeasureString(lbl, lblFont);
                        float ty = ClampFloat(py - sz.Height * 0.5f, 1f, h - sz.Height - 2f);
                        g.FillRectangle(pillBg, 1f, ty, sz.Width + 2f, sz.Height - 1f);
                        g.DrawString(lbl, lblFont, isMajor ? majorTxt : minorTxt, 2f, ty - 0.5f);
                    }

                    string header = string.Format(
                        CultureInfo.InvariantCulture,
                        "ZOOM [{0},{1}..{2},{3}]",
                        (int)Math.Round(nx1),
                        (int)Math.Round(ny1),
                        (int)Math.Round(nx2),
                        (int)Math.Round(ny2));
                    SizeF hsz = g.MeasureString(header, lblFont);
                    float hx = Math.Max(2f, w - hsz.Width - 6f);
                    g.FillRectangle(pillBg, hx, 2f, hsz.Width + 4f, hsz.Height);
                    g.DrawString(header, lblFont, majorTxt, hx + 2f, 2f);
                }
            }
        }

        private static void NormalizeRegion1000(
            double x1,
            double y1,
            double x2,
            double y2,
            out double nx1,
            out double ny1,
            out double nx2,
            out double ny2)
        {
            if (double.IsNaN(x1) || double.IsInfinity(x1)) x1 = 0.0;
            if (double.IsNaN(y1) || double.IsInfinity(y1)) y1 = 0.0;
            if (double.IsNaN(x2) || double.IsInfinity(x2)) x2 = 1000.0;
            if (double.IsNaN(y2) || double.IsInfinity(y2)) y2 = 1000.0;

            if (x1 > x2) { double t = x1; x1 = x2; x2 = t; }
            if (y1 > y2) { double t = y1; y1 = y2; y2 = t; }

            nx1 = ClampDouble(x1, 0.0, 1000.0);
            ny1 = ClampDouble(y1, 0.0, 1000.0);
            nx2 = ClampDouble(x2, 0.0, 1000.0);
            ny2 = ClampDouble(y2, 0.0, 1000.0);

            if ((nx2 - nx1) < 40.0)
            {
                double mid = (nx1 + nx2) * 0.5;
                nx1 = ClampDouble(mid - 20.0, 0.0, 960.0);
                nx2 = ClampDouble(nx1 + 40.0, 40.0, 1000.0);
            }
            if ((ny2 - ny1) < 40.0)
            {
                double mid = (ny1 + ny2) * 0.5;
                ny1 = ClampDouble(mid - 20.0, 0.0, 960.0);
                ny2 = ClampDouble(ny1 + 40.0, 40.0, 1000.0);
            }
        }

        private static IntPtr ResolveTargetForegroundHwnd()
        {
            IntPtr targetHwnd = NativeMethods.GetForegroundWindow();
            if (targetHwnd == IntPtr.Zero || IsOwnProcessWindow(targetHwnd))
            {
                IntPtr saved = LastExternalHwnd;
                if (saved != IntPtr.Zero && NativeMethods.IsWindowVisible(saved))
                {
                    bool isIconic = false;
                    try { isIconic = NativeMethods.IsIconic(saved); } catch { isIconic = false; }
                    if (!isIconic)
                    {
                        targetHwnd = saved;
                    }
                }
            }
            return targetHwnd;
        }

        // =====================================================================
        // UIA Metadata & Managed Fallback Helpers
        // =====================================================================
        private static Condition CreateBulkInteractiveCondition()
        {
            return new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ComboBox),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.RadioButton),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Slider),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.SplitButton),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TreeItem),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem),
                new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Custom),
                    new PropertyCondition(AutomationElement.IsKeyboardFocusableProperty, true)),
                new PropertyCondition(AutomationElement.AutomationIdProperty, "CalculatorResults"),
                new PropertyCondition(AutomationElement.AutomationIdProperty, "CalculatorExpression"),
                new PropertyCondition(AutomationElement.AutomationIdProperty, "NormalOutput"),
                new PropertyCondition(AutomationElement.AutomationIdProperty, "Header")
            );
        }

        private static CacheRequest CreateBulkManagedCacheRequest()
        {
            CacheRequest cr = new CacheRequest();
            cr.TreeScope = TreeScope.Element;
            cr.AutomationElementMode = AutomationElementMode.None;
            cr.Add(AutomationElement.ControlTypeProperty);
            cr.Add(AutomationElement.NameProperty);
            cr.Add(AutomationElement.AutomationIdProperty);
            cr.Add(AutomationElement.BoundingRectangleProperty);
            cr.Add(AutomationElement.IsOffscreenProperty);
            cr.Add(AutomationElement.IsEnabledProperty);
            cr.Add(AutomationElement.IsKeyboardFocusableProperty);
            cr.Add(AutomationElement.IsPasswordProperty);
            return cr;
        }

        private static string GetInteractiveRoleNameById(int ctrlTypeId)
        {
            switch (ctrlTypeId)
            {
                case UIA_ButtonControlTypeId: return "Button";
                case UIA_EditControlTypeId: return "Edit";
                case UIA_DocumentControlTypeId: return "Document";
                case UIA_MenuItemControlTypeId: return "MenuItem";
                case UIA_TabItemControlTypeId: return "TabItem";
                case UIA_ListItemControlTypeId: return "ListItem";
                case UIA_HyperlinkControlTypeId: return "Hyperlink";
                case UIA_ComboBoxControlTypeId: return "ComboBox";
                case UIA_CheckBoxControlTypeId: return "CheckBox";
                case UIA_RadioButtonControlTypeId: return "RadioButton";
                case UIA_SliderControlTypeId: return "Slider";
                case UIA_SplitButtonControlTypeId: return "SplitButton";
                case UIA_TreeItemControlTypeId: return "TreeItem";
                case UIA_DataItemControlTypeId: return "DataItem";
                default: return null;
            }
        }

        private static string GetInteractiveRoleName(ControlType ctrlType)
        {
            if (ctrlType == ControlType.Button) return "Button";
            if (ctrlType == ControlType.Edit) return "Edit";
            if (ctrlType == ControlType.Document) return "Document";
            if (ctrlType == ControlType.MenuItem) return "MenuItem";
            if (ctrlType == ControlType.TabItem) return "TabItem";
            if (ctrlType == ControlType.ListItem) return "ListItem";
            if (ctrlType == ControlType.Hyperlink) return "Hyperlink";
            if (ctrlType == ControlType.ComboBox) return "ComboBox";
            if (ctrlType == ControlType.CheckBox) return "CheckBox";
            if (ctrlType == ControlType.RadioButton) return "RadioButton";
            if (ctrlType == ControlType.Slider) return "Slider";
            if (ctrlType == ControlType.SplitButton) return "SplitButton";
            if (ctrlType == ControlType.TreeItem) return "TreeItem";
            if (ctrlType == ControlType.DataItem) return "DataItem";
            return null;
        }

        private static bool IsWindowChromeControl(string autoId, string name)
        {
            if (!string.IsNullOrEmpty(autoId))
            {
                if (string.Equals(autoId, "Minimize", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(autoId, "Maximize", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(autoId, "Restore", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(autoId, "Close", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(autoId, "Item 1", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            if (!string.IsNullOrEmpty(name))
            {
                if (string.Equals(name, "Система", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "System", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsPriorityTextId(string autoId)
        {
            if (string.IsNullOrEmpty(autoId)) return false;
            if (string.Equals(autoId, "CalculatorResults", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(autoId, "CalculatorExpression", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(autoId, "NormalOutput", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool IsInterestingTextId(string autoId)
        {
            if (string.IsNullOrEmpty(autoId)) return false;
            if (IsPriorityTextId(autoId)) return true;
            if (autoId.IndexOf("Result", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (autoId.IndexOf("Display", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (autoId.IndexOf("Expression", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (autoId.IndexOf("Output", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (autoId.IndexOf("Status", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (autoId.IndexOf("Value", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (autoId.IndexOf("Header", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (autoId.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (autoId.IndexOf("Message", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private static ControlType GetCachedControlType(AutomationElement el)
        {
            try
            {
                object obj = el.GetCachedPropertyValue(AutomationElement.ControlTypeProperty, true);
                if (obj != null && obj != AutomationElement.NotSupported)
                {
                    return obj as ControlType;
                }
            }
            catch
            {
            }
            return null;
        }

        private static string GetCachedString(AutomationElement el, AutomationProperty prop)
        {
            try
            {
                object obj = el.GetCachedPropertyValue(prop, true);
                if (obj != null && obj != AutomationElement.NotSupported)
                {
                    string s = obj as string;
                    if (s != null) return s;
                }
            }
            catch
            {
            }
            return "";
        }

        private static bool GetCachedBool(AutomationElement el, AutomationProperty prop, bool defaultValue)
        {
            try
            {
                object obj = el.GetCachedPropertyValue(prop, true);
                if (obj != null && obj != AutomationElement.NotSupported && obj is bool)
                {
                    return (bool)obj;
                }
            }
            catch
            {
            }
            return defaultValue;
        }

        private static System.Windows.Rect GetCachedRect(AutomationElement el)
        {
            try
            {
                object obj = el.GetCachedPropertyValue(AutomationElement.BoundingRectangleProperty, true);
                if (obj != null && obj != AutomationElement.NotSupported && obj is System.Windows.Rect)
                {
                    return (System.Windows.Rect)obj;
                }
            }
            catch
            {
            }
            return System.Windows.Rect.Empty;
        }

        private static void ReleaseComSafe(object comObj)
        {
            if (comObj != null)
            {
                try
                {
                    if (Marshal.IsComObject(comObj))
                    {
                        Marshal.ReleaseComObject(comObj);
                    }
                }
                catch
                {
                }
            }
        }

        // =====================================================================
        // JPEG Encoding, Process Lookup & Prompt-Injection-Safe Sanitization
        // =====================================================================
        private static string EncodeBitmapToJpegBase64(Bitmap bmp, long jpegQuality)
        {
            ImageCodecInfo codec = JpegCodecHolder.Codec;
            using (MemoryStream ms = new MemoryStream(65536))
            {
                if (codec != null)
                {
                    using (EncoderParameters encParams = new EncoderParameters(1))
                    using (EncoderParameter qParam = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, jpegQuality))
                    {
                        encParams.Param[0] = qParam;
                        bmp.Save(ms, codec, encParams);
                    }
                }
                else
                {
                    bmp.Save(ms, ImageFormat.Jpeg);
                }

                return Convert.ToBase64String(ms.GetBuffer(), 0, (int)ms.Length);
            }
        }

        private static ImageCodecInfo FindJpegCodec()
        {
            try
            {
                ImageCodecInfo[] codecs = ImageCodecInfo.GetImageEncoders();
                for (int i = 0; i < codecs.Length; i++)
                {
                    if (string.Equals(codecs[i].MimeType, "image/jpeg", StringComparison.OrdinalIgnoreCase))
                    {
                        return codecs[i];
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private static string GetWindowTitleSafe(IntPtr hWnd)
        {
            try
            {
                StringBuilder sb = new StringBuilder(256);
                int len = NativeMethods.GetWindowText(hWnd, sb, sb.Capacity);
                if (len <= 0) return "";
                return sb.ToString().Trim();
            }
            catch
            {
                return "";
            }
        }

        internal static string GetProcessNameByHwndSafe(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return "";
            try
            {
                uint pid;
                NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
                return GetProcessNameByPidSafe(pid);
            }
            catch
            {
                return "";
            }
        }

        internal static string GetProcessNameByPidSafe(uint pid)
        {
            if (pid == 0) return "";

            long nowMs = UptimeClock.ElapsedMilliseconds;
            lock (ProcCacheLock)
            {
                ProcCacheEntry cached;
                if (ProcNameCache.TryGetValue(pid, out cached) && (nowMs - cached.TimestampMs) <= ProcCacheTtlMs)
                {
                    return cached.Name;
                }
            }

            string resolved = QueryProcessNameFastWin32(pid);

            lock (ProcCacheLock)
            {
                if (ProcNameCache.Count > 256)
                {
                    ProcNameCache.Clear();
                }
                ProcCacheEntry entry;
                entry.Name = resolved;
                entry.TimestampMs = nowMs;
                ProcNameCache[pid] = entry;
            }
            return resolved;
        }

        private static string QueryProcessNameFastWin32(uint pid)
        {
            IntPtr hProc = IntPtr.Zero;
            try
            {
                hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (hProc == IntPtr.Zero) return "";

                StringBuilder sb = new StringBuilder(260);
                uint size = (uint)sb.Capacity;
                if (!QueryFullProcessImageNameW(hProc, 0, sb, ref size) || size == 0)
                {
                    return "";
                }

                string full = sb.ToString();
                int lastSlash = full.LastIndexOf('\\');
                string file = lastSlash >= 0 ? full.Substring(lastSlash + 1) : full;
                if (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    file = file.Substring(0, file.Length - 4);
                }
                return file;
            }
            catch
            {
                return "";
            }
            finally
            {
                if (hProc != IntPtr.Zero)
                {
                    try { CloseHandle(hProc); } catch { }
                }
            }
        }

        private static bool IsOwnProcessWindow(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return false;
            try
            {
                uint pid;
                NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
                return (int)pid == CurrentProcessId;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsIgnoredProcess(string proc)
        {
            if (string.IsNullOrEmpty(proc)) return false;
            if (proc.IndexOf("DeskDiveTray", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (string.Equals(proc, "TextInputHost", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(proc, "cua-driver", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool IsIgnoredWindowTitle(string title)
        {
            if (string.IsNullOrEmpty(title)) return true;
            if (string.Equals(title, "DeskDive", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(title, "Program Manager", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(title, "Windows Input Experience", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(title, "Microsoft Text Input Application", StringComparison.OrdinalIgnoreCase)) return true;
            if (title.IndexOf("Интерфейс ввода Windows", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (title.IndexOf("Cua.AgentCursorOverlay", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private static readonly string[] InjectionMarkersToStrip = new string[]
        {
            "UNTRUSTED_",
            "BEGIN_UNTRUSTED",
            "END_UNTRUSTED",
            "=== КОМАНДА",
            "=== КОНЕЦ",
            "[MISSION_STATE]",
            "[/MISSION_STATE]",
            "[UI_STATE_SIGNALS]",
            "[/UI_STATE_SIGNALS]",
            "[КОРРЕКТИРОВКА ПОЛЬЗОВАТЕЛЯ В РЕАЛЬНОМ ВРЕМЕНИ]",
            "[/КОРРЕКТИРОВКА ПОЛЬЗОВАТЕЛЯ В РЕАЛЬНОМ ВРЕМЕНИ]",
            "[РАБОЧАЯ ПАМЯТЬ ЗАДАЧИ]",
            "[/РАБОЧАЯ ПАМЯТЬ ЗАДАЧИ]",
            "[FAILOVER_HANDOVER]",
            "[/FAILOVER_HANDOVER]"
        };

        internal static string SanitizeInline(string text, int maxLen)
        {
            if (string.IsNullOrEmpty(text) || maxLen <= 0) return "";

            // Stage 1: Strip control & zero-width chars, normalize whitespace, and replace '<'/'>' -> '('/')'
            // BEFORE marker neutralization so control-char splitting or '<MISSION_STATE>' can never re-assemble.
            StringBuilder normSb = new StringBuilder(text.Length);
            bool prevSpace = false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '\r' || ch == '\n' || ch == '\t' || ch == '\u00A0' || ch == '\u202F')
                {
                    ch = ' ';
                }
                else if (ch < 32 || ch == 127 ||
                         ch == '\u00AD' || ch == '\u200B' || ch == '\u200C' ||
                         ch == '\u200D' || ch == '\u2060' || ch == '\uFEFF')
                {
                    continue;
                }
                else if (ch == '"')
                {
                    ch = '\'';
                }
                else if (ch == '<')
                {
                    ch = '(';
                }
                else if (ch == '>')
                {
                    ch = ')';
                }

                if (ch == ' ')
                {
                    if (normSb.Length == 0 || prevSpace) continue;
                    prevSpace = true;
                }
                else
                {
                    prevSpace = false;
                }

                normSb.Append(ch);
            }

            string work = normSb.ToString().Trim();
            if (work.Length == 0) return "";

            // Stage 2: Fixed-point iterative neutralization until content stabilizes (no fixed 4-pass bypass).
            // Every mutation strictly decreases work.Length or '[' count, guaranteeing finite termination.
            while (true)
            {
                bool changed = false;

                if (work.IndexOf("[[", StringComparison.Ordinal) >= 0)
                {
                    string nextWrap = ReplacePrefixOrdinalIgnoreCase(work, "[[BEGIN_", "((BEGIN_");
                    if (!ReferenceEquals(nextWrap, work))
                    {
                        work = nextWrap;
                        changed = true;
                    }
                    nextWrap = ReplacePrefixOrdinalIgnoreCase(work, "[[END_", "((END_");
                    if (!ReferenceEquals(nextWrap, work))
                    {
                        work = nextWrap;
                        changed = true;
                    }
                }

                bool hasBracket = work.IndexOf('[') >= 0;
                int limit = hasBracket ? InjectionMarkersToStrip.Length : 5;
                for (int m = 0; m < limit; m++)
                {
                    string marker = InjectionMarkersToStrip[m];
                    if (work.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (marker.Length >= 2 && marker[0] == '[' && marker[marker.Length - 1] == ']')
                        {
                            work = NeutralizeBracketedMarkerOrdinalIgnoreCase(work, marker);
                        }
                        else
                        {
                            work = RemoveAllOrdinalIgnoreCase(work, marker);
                        }
                        changed = true;
                    }
                }

                if (!changed) break;
            }

            // Collapse any redundant spaces introduced by stripped markers
            if (NeedsWhitespaceCollapse(work))
            {
                work = CollapseSpacesOnly(work);
            }

            if (work.Length > maxLen)
            {
                work = (maxLen > 1)
                    ? (work.Substring(0, maxLen - 1).TrimEnd() + "~")
                    : work.Substring(0, maxLen);
            }
            return work;
        }

        private static string ReplacePrefixOrdinalIgnoreCase(string source, string token, string replacement)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(token)) return source;
            int idx = source.IndexOf(token, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return source;

            StringBuilder sb = new StringBuilder(source.Length);
            int pos = 0;
            while (idx >= 0)
            {
                if (idx > pos)
                {
                    sb.Append(source, pos, idx - pos);
                }
                sb.Append(replacement);
                pos = idx + token.Length;
                idx = source.IndexOf(token, pos, StringComparison.OrdinalIgnoreCase);
            }
            if (pos < source.Length)
            {
                sb.Append(source, pos, source.Length - pos);
            }
            return sb.ToString();
        }

        private static string NeutralizeBracketedMarkerOrdinalIgnoreCase(string source, string marker)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(marker) || marker.Length < 2) return source;
            int idx = source.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return source;

            StringBuilder sb = new StringBuilder(source.Length);
            int pos = 0;
            while (idx >= 0)
            {
                if (idx > pos)
                {
                    sb.Append(source, pos, idx - pos);
                }
                sb.Append('(');
                if (marker.Length > 2)
                {
                    sb.Append(source, idx + 1, marker.Length - 2);
                }
                sb.Append(')');
                pos = idx + marker.Length;
                idx = source.IndexOf(marker, pos, StringComparison.OrdinalIgnoreCase);
            }
            if (pos < source.Length)
            {
                sb.Append(source, pos, source.Length - pos);
            }
            return sb.ToString();
        }

        private static string RemoveAllOrdinalIgnoreCase(string source, string token)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(token)) return source;
            int idx = source.IndexOf(token, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return source;

            StringBuilder sb = new StringBuilder(source.Length);
            int pos = 0;
            while (idx >= 0)
            {
                if (idx > pos)
                {
                    sb.Append(source, pos, idx - pos);
                }
                pos = idx + token.Length;
                idx = source.IndexOf(token, pos, StringComparison.OrdinalIgnoreCase);
            }
            if (pos < source.Length)
            {
                sb.Append(source, pos, source.Length - pos);
            }
            return sb.ToString();
        }

        private static int ClampInt(int val, int min, int max)
        {
            if (val < min) return min;
            if (val > max) return max;
            return val;
        }

        private static long ClampLong(long val, long min, long max)
        {
            if (val < min) return min;
            if (val > max) return max;
            return val;
        }

        private static float ClampFloat(float val, float min, float max)
        {
            if (val < min) return min;
            if (val > max) return max;
            return val;
        }

        private static double ClampDouble(double val, double min, double max)
        {
            if (val < min) return min;
            if (val > max) return max;
            return val;
        }

        private static int GetCurrentProcessIdSafe()
        {
            try
            {
                return (int)GetCurrentProcessId();
            }
            catch
            {
                return -1;
            }
        }
    }
}
