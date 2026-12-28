using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace DeskDiveTray
{
    // Full-access Hardened Windows 11 Desktop Motor Primitives (Skydive v7)
    internal static class DesktopOps
    {
        private const int WebFetchTimeoutMs = 6000;
        private const int WebFetchMaxDownloadBytes = 256 * 1024;
        private const int WebFetchMaxOutputChars = 6000;
        private const int WebFetchMaxRedirects = 5;

        private const int ShellTimeoutMs = 20000;
        private const int ShellMaxOutputChars = 6000;

        private const int DirectUnicodeMaxChars = 120;
        private const int FileReadMaxChars = 12000;
        private const int FileReadMaxBytes = 128 * 1024;
        private const int FileFindBudgetMs = 2000;
        private const long MaxAgentCatalogBytes = 512L * 1024L;

        private const uint MouseEventfHWheel = 0x01000u;
        private const uint SwpNoZOrder = 0x0004u;
        private const uint SwpShowWindow = 0x0040u;

        private const string UipiBlockedMessage = "uipi_blocked_elevated_window: окно запущено от имени Администратора";

        private static readonly Guid KnownFolderDownloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        private static readonly Guid KnownFolderDesktop = new Guid("B4BFCC3A-DB2C-424C-B029-7FE99A87C641");
        private static readonly Guid KnownFolderDocuments = new Guid("FDD39AD0-238F-46AF-ADB4-6C85480369C7");

        // 1-click inline HUD confirmation callback for high-risk RunShell commands
        public static Func<string, string, bool> ConfirmHighRiskAction = null;

        private static int _webFetchHttpInit = 0;

        private static readonly uint CurrentPid = GetCurrentPidSafe();
        private static readonly object ClipboardLock = new object();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly UTF8Encoding Utf8Strict = new UTF8Encoding(false, true);

        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(500);
        private static readonly Regex HtmlScriptRegex = new Regex(
            @"<script\b[^>]*>[\s\S]*?</script>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled,
            RegexTimeout);
        private static readonly Regex HtmlStyleRegex = new Regex(
            @"<style\b[^>]*>[\s\S]*?</style>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled,
            RegexTimeout);
        private static readonly Regex HtmlHiddenBlockRegex = new Regex(
            @"<(?:noscript|svg)\b[^>]*>[\s\S]*?</(?:noscript|svg)>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled,
            RegexTimeout);
        private static readonly Regex HtmlCommentRegex = new Regex(
            @"<!--[\s\S]*?-->",
            RegexOptions.Compiled,
            RegexTimeout);
        private static readonly Regex HtmlBlockTagRegex = new Regex(
            @"</?(?:p|div|br|li|tr|h[1-6]|section|article|header|footer|blockquote|pre)\b[^>]*>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled,
            RegexTimeout);
        private static readonly Regex HtmlAnyTagRegex = new Regex(
            @"<[^>]+>",
            RegexOptions.Compiled,
            RegexTimeout);
        private static readonly Regex ContentTypeCharsetRegex = new Regex(
            @"charset\s*=\s*[""']?([A-Za-z0-9._-]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled,
            RegexTimeout);
        private static readonly Regex MetaCharsetRegex = new Regex(
            @"<meta\b[^>]*charset\s*=\s*[""']?([A-Za-z0-9._-]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled,
            RegexTimeout);
        private static readonly Regex CodexCloneNumberRegex = new Regex(
            @"\b(?:codex|кодекс)(?:\s*(?:clone|клон|copy|копия))?\s*[#(\-_]?\s*(\d{1,2})\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled,
            RegexTimeout);

        // Private Win32 helpers (System32-pinned) for window geometry & multi-monitor enumeration
        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref NativeMethods.RECT lprcMonitor, IntPtr dwData);

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public uint cbSize;
            public NativeMethods.RECT rcMonitor;
            public NativeMethods.RECT rcWork;
            public uint dwFlags;
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(
            IntPtr hWnd,
            IntPtr hWndInsertAfter,
            int x,
            int y,
            int cx,
            int cy,
            uint uFlags);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetClientRect(IntPtr hWnd, out NativeMethods.RECT lpRect);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool ClientToScreen(IntPtr hWnd, ref NativeMethods.POINT lpPoint);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(
            IntPtr hdc,
            IntPtr lprcClip,
            MonitorEnumProc lpfnEnum,
            IntPtr dwData);

        private const uint IoReparseTagMountPoint = 0xA0000003u;
        private const uint IoReparseTagSymlink = 0xA000000Cu;
        private static readonly IntPtr InvalidFindHandle = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WIN32_FIND_DATAW
        {
            public uint dwFileAttributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
            public uint dwReserved0;
            public uint dwReserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string cFileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
            public string cAlternateFileName;
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("kernel32.dll", EntryPoint = "FindFirstFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindFirstFileW(string lpFileName, out WIN32_FIND_DATAW lpFindFileData);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FindClose(IntPtr hFindFile);

        private const uint Th32csSnapProcess = 0x00000002u;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32W
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("kernel32.dll", EntryPoint = "CloseHandle", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseToolhelpHandle(IntPtr hObject);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

        private const int DwmwaExtendedFrameBounds = 9;
        private const int MaxSavedCaptures = 20;
        private const long MaxClipboardPromoteImageBytes = 25L * 1024L * 1024L;
        private const int MaxClipboardPromoteMaxDim = 4096;
        private const long MaxClipboardPromoteMaxPixels = 16L * 1024L * 1024L;
        private const int ClipboardImagePasteSettleMs = 180;
        private const uint CfBitmap = 2u;
        private const uint CfDib = 8u;

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
        private static extern int DwmGetWindowRectAttribute(
            IntPtr hwnd,
            int dwAttribute,
            out NativeMethods.RECT pvAttribute,
            int cbAttribute);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsClipboardFormatAvailable(uint format);

        private const uint EmGetPasswordChar = 0x00D2u;
        private const uint SmtoAbortIfHung = 0x0002u;
        private const long EsPasswordStyle = 0x0020L;

        private delegate bool ChildEnumProc(IntPtr hwnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct GUITHREADINFO
        {
            public int cbSize;
            public int flags;
            public IntPtr hwndActive;
            public IntPtr hwndFocus;
            public IntPtr hwndCapture;
            public IntPtr hwndMenuOwner;
            public IntPtr hwndMoveSize;
            public IntPtr hwndCaret;
            public NativeMethods.RECT rcCaret;
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeoutW(
            IntPtr hWnd,
            uint msg,
            IntPtr wParam,
            IntPtr lParam,
            uint fuFlags,
            uint uTimeout,
            out IntPtr lpdwResult);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumChildWindows(IntPtr hWndParent, ChildEnumProc lpEnumFunc, IntPtr lParam);

        private static int _uiaPasswordProbeWarmed = 0;

        private sealed class DiscoveredApp
        {
            public string DisplayNameLower;
            public string NormalizedAlnum;
            public string LaunchPath;
            public string DefaultArgs;
            public string WorkingDirectory;
            public string WindowAppName;
            public int Priority;
        }

        private sealed class ResolvedLaunch
        {
            public string LaunchPath;
            public string DefaultArgs;
            public string WorkingDirectory;
            public string WindowAppName;
            public bool IsUrl;
        }

        private sealed class WindowCandidate
        {
            public IntPtr Hwnd;
            public string Desc;
            public int Score;
            public int ZIndex;
        }

        private sealed class ProcessAggregate
        {
            public string Name;
            public int Count;
            public long WorkingSetBytes;
            public int PrimaryPid;
            public long PrimaryPidBytes;
        }

        // Ref-counted signal gate preventing ObjectDisposedException on RunShell / WinRT / STA timeout races
        private sealed class TwoPartySignalGate
        {
            private readonly ManualResetEventSlim _ev = new ManualResetEventSlim(false);
            private int _refs = 2;
            private int _workerReleased = 0;
            private int _callerReleased = 0;

            public void SignalAndReleaseWorker()
            {
                if (Interlocked.Exchange(ref _workerReleased, 1) != 0) return;
                try { _ev.Set(); } catch { }
                ReleaseOne();
            }

            public bool Wait(int timeoutMs)
            {
                try { return _ev.Wait(timeoutMs); }
                catch { return false; }
            }

            public void ReleaseCaller()
            {
                if (Interlocked.Exchange(ref _callerReleased, 1) != 0) return;
                ReleaseOne();
            }

            private void ReleaseOne()
            {
                if (Interlocked.Decrement(ref _refs) == 0)
                {
                    try { _ev.Dispose(); } catch { }
                }
            }
        }

        internal const int MaxStaQueueDepth = 32;

        private sealed class StaWorkItem
        {
            public Action Work;
            public TwoPartySignalGate Gate;
            public Exception Error;
            public int Cancelled;
        }

        private sealed class ScreenshotFileCandidate
        {
            public FileInfo Info;
            public string CanonicalDir;
        }

        private sealed class WinRtOpHolder<T>
        {
            public T Value;
            public volatile bool Succeeded;
        }

        private sealed class ClipboardMemoryPayload
        {
            public byte[] Bytes;
        }

        private sealed class LnkStartBox
        {
            public volatile Exception Error;
        }

        private sealed class UiaFocusPasswordProbeBox
        {
            public volatile bool ProbeSucceeded;
            public volatile bool IsPassword;
            public volatile bool IsPlainTextControl;
            public volatile int ProcessId;
        }

        private sealed class UiaWindowPasswordSearchBox
        {
            public volatile bool Found;
        }

        // Single lazy persistent STA worker thread for all clipboard operations
        private static readonly object StaWorkerLock = new object();
        private static readonly Queue<StaWorkItem> StaQueue = new Queue<StaWorkItem>();
        private static readonly AutoResetEvent StaWakeEvent = new AutoResetEvent(false);
        private static Thread _staWorkerThread = null;

        private static readonly object AppIndexLock = new object();
        private static List<DiscoveredApp> _cachedApps = null;
        private static DateTime _cachedAppsUtc = DateTime.MinValue;
        private static readonly TimeSpan AppCacheTtl = TimeSpan.FromSeconds(60);

        private static readonly HashSet<string> SingleInstanceBrands = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "opera",
            "chrome",
            "msedge",
            "edge",
            "telegram",
            "spotify",
            "discord",
            "vscode",
            "code",
            "yandex",
            "antigravity",
            "chatgpt",
            "codex",
            "claude",
            "whatsapp",
            "t3 code",
            "obsidian",
            "cursor",
            "windsurf",
            "notion",
            "slack",
            "firefox",
            "brave",
            "vivaldi",
            "obs",
            "steam",
            "figma"
        };

        private static readonly HashSet<string> ShellOrTerminalProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer",
            "windowsterminal",
            "powershell",
            "pwsh",
            "cmd",
            "conhost"
        };

        private static readonly HashSet<string> MultiInstanceShellTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "cmd",
            "powershell",
            "pwsh",
            "командная строка",
            "консоль",
            "пауэршелл",
            "explorer",
            "проводник",
            "файлы"
        };

        private static readonly HashSet<string> GenericLauncherTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "launcher",
            "update",
            "setup",
            "install",
            "installer",
            "uninstall",
            "start",
            "run",
            "app",
            "main",
            "client",
            "bootstrapper",
            "stub",
            "helper",
            "runner",
            "bin",
            "exe"
        };

        // R2: Plaintext editors, messengers, terminals & Office apps where password typing MUST be blocked unless focused UIA control has IsPassword==true
        private static readonly HashSet<string> UnsafePasswordTargetProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "notepad",
            "notepad++",
            "wordpad",
            "telegram",
            "whatsapp",
            "whatsapp.root",
            "discord",
            "slack",
            "skype",
            "viber",
            "teams",
            "ms-teams",
            "cmd",
            "powershell",
            "pwsh",
            "windowsterminal",
            "conhost",
            "code",
            "cursor",
            "antigravity",
            "windsurf",
            "zed",
            "codex",
            "claude",
            "obsidian",
            "notion",
            "devenv",
            "winword",
            "excel",
            "powerpnt",
            "mspaint"
        };

        private static readonly HashSet<string> GenericQueryStopTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "окно", "окна", "окну", "окном", "приложение", "программа", "браузер",
            "window", "browser", "desktop", "app", "application", "program",
            "разрешение", "разрешения", "permission", "permissions", "requests",
            "microsoft", "google", "openai", "global", "edition", "home", "standard"
        };

        private static readonly HashSet<string> SkippedFindDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".git",
            "node_modules",
            "windows",
            "temp",
            "tmp",
            "$recycle.bin",
            "system volume information",
            "winsxs",
            "code cache",
            "gpucache"
        };

        private static readonly HashSet<string> BrowserProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "opera",
            "chrome",
            "msedge",
            "firefox",
            "browser",
            "brave",
            "vivaldi",
            "arc",
            "waterfox",
            "librewolf",
            "thorium",
            "chromium",
            "adspower global",
            "dolphin anty"
        };

        private static readonly HashSet<string> ChatProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "telegram",
            "whatsapp",
            "whatsapp.root",
            "discord",
            "chatgpt",
            "codex",
            "claude",
            "slack",
            "teams",
            "ms-teams",
            "viber",
            "skype",
            "signal",
            "element",
            "mattermost",
            "opera",
            "chrome",
            "msedge",
            "firefox",
            "browser",
            "brave",
            "vivaldi"
        };

        private static readonly HashSet<string> SplitPaneContentApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "antigravity",
            "code",
            "cursor",
            "windsurf",
            "telegram",
            "discord",
            "slack",
            "obsidian",
            "opera",
            "chrome",
            "msedge",
            "brave",
            "vivaldi",
            "teams",
            "ms-teams"
        };

        private static readonly HashSet<string> ElectronOrChromiumExactNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "antigravity",
            "chrome",
            "chromium",
            "opera",
            "msedge",
            "edge",
            "code",
            "vscode",
            "t3",
            "electron",
            "discord",
            "slack",
            "telegram",
            "spotify",
            "brave",
            "vivaldi",
            "arc",
            "cursor",
            "windsurf",
            "obsidian",
            "claude",
            "chatgpt",
            "codex",
            "teams",
            "ms-teams",
            "notion",
            "yandex",
            "browser"
        };

        private static readonly string[] TrappedSpecialBrowserTabMarkers = new string[]
        {
            "gx corner",
            "speed dial",
            "экспресс-панель",
            "экспресс панель",
            "новая вкладка",
            "new tab",
            "start page",
            "стартовая страница"
        };

        private static readonly HashSet<string> TransientClipboardFormats = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ExcludeClipboardContentFromMonitorProcessing",
            "CanIncludeInClipboardHistory",
            "CanUploadToCloudClipboard"
        };

        private static uint GetCurrentPidSafe()
        {
            try
            {
                using (Process p = Process.GetCurrentProcess())
                {
                    return (uint)p.Id;
                }
            }
            catch
            {
                return 0;
            }
        }

        // ==================== App Launching & Focus-First Activation ====================

        public static string OpenApp(string target, string args)
        {
            return OpenApp(target, args, CancellationToken.None);
        }

        public static string OpenApp(string target, string args, CancellationToken cancel)
        {
            if (cancel.IsCancellationRequested) return "open_app_cancelled";
            if (string.IsNullOrEmpty(target)) return "error: empty target";

            string raw = target.Trim().Trim('"');
            if (raw.Length == 0) return "error: empty target";

            string cleanArgs = args != null ? args.Trim() : "";

            // Hard UNC check BEFORE any filesystem probe (prevents Net-NTLMv2 leak / SMB execution)
            if (IsUncPath(raw))
            {
                string uncDeny;
                SecurityPolicy.ValidateOpenAppTarget(raw, raw, cleanArgs, out uncDeny);
                return "error: open_app_blocked: " + (string.IsNullOrEmpty(uncDeny) ? "unc_path_not_allowed" : uncDeny);
            }

            bool argsEmpty = cleanArgs.Length == 0;
            IntPtr failedExistingHwnd = IntPtr.Zero;
            string failedExistingDesc = "";

            string preFocusQuery = "";
            bool isExplicitAppFile = false;
            bool isExplicitNonAppPath = LooksLikeExplicitNonAppPath(raw);

            // v14: Ultra-fast focus-before-launch (<50ms) for already-running GUI apps and .lnk/.exe shortcuts
            if (argsEmpty && TryExtractFastFocusQuery(raw, out preFocusQuery, out isExplicitAppFile))
            {
                bool allowPreFocus = true;
                if (isExplicitAppFile)
                {
                    if (!File.Exists(raw))
                    {
                        allowPreFocus = false;
                    }
                    else
                    {
                        string preDeny;
                        if (!SecurityPolicy.ValidateOpenAppTarget(raw, raw, cleanArgs, out preDeny))
                        {
                            return "error: open_app_blocked: " + (string.IsNullOrEmpty(preDeny) ? "policy_denied" : preDeny);
                        }
                    }
                }

                if (allowPreFocus)
                {
                    string fastFocusRet;
                    if (TryFastFocusRunningWindowForOpenApp(
                        preFocusQuery,
                        raw,
                        out fastFocusRet,
                        out failedExistingHwnd,
                        out failedExistingDesc))
                    {
                        return fastFocusRet;
                    }
                }
            }

            if (cancel.IsCancellationRequested) return "open_app_cancelled";

            ResolvedLaunch launch = ResolveAppTarget(raw);
            string resolved = launch.LaunchPath;
            bool isUrl = launch.IsUrl;
            string effectiveArgs = argsEmpty ? (launch.DefaultArgs ?? "") : cleanArgs;
            string effectiveCwd = launch.WorkingDirectory ?? "";
            string windowAppToken = NormalizeWindowAppToken(launch.WindowAppName);
            string resolvedBase = GetMatchTokenFromPath(resolved);

            // If falling back from a running single-instance app whose executable wasn't resolved by catalog,
            // query the running process image path directly so IPC launch still works for portable installs.
            if (failedExistingHwnd != IntPtr.Zero &&
                !isUrl &&
                !resolved.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) &&
                !resolved.StartsWith("ms-", StringComparison.OrdinalIgnoreCase) &&
                !File.Exists(resolved))
            {
                string runningExe = NativeMethods.TryGetProcessExecutablePathByHwnd(failedExistingHwnd);
                if (!string.IsNullOrEmpty(runningExe) && !IsUncPath(runningExe) && File.Exists(runningExe))
                {
                    resolved = runningExe;
                    resolvedBase = GetMatchTokenFromPath(resolved);
                }
            }

            if (cancel.IsCancellationRequested) return "open_app_cancelled";

            string launchFile;
            string launchArgs;
            PrepareLaunchExecutable(resolved, effectiveArgs, out launchFile, out launchArgs);

            string denyReason;
            if (!SecurityPolicy.ValidateOpenAppTarget(raw, launchFile, launchArgs, out denyReason))
            {
                if (failedExistingHwnd != IntPtr.Zero)
                {
                    string fgUipiDeny = GetForegroundUipiErrorOrNull();
                    if (fgUipiDeny != null) return fgUipiDeny;
                    return "verify_failed: focus_existing " + SecurityPolicy.SanitizeWindowDescForLog(failedExistingDesc);
                }
                return "error: open_app_blocked: " + (string.IsNullOrEmpty(denyReason) ? "policy_denied" : denyReason);
            }

            // Second-chance focus-before-launch (<50ms) AFTER ResolveAppTarget (e.g. alias -> .lnk/exe or windowAppToken)
            // Runs AFTER SecurityPolicy validation so blocked targets never bypass policy.
            if (failedExistingHwnd == IntPtr.Zero &&
                argsEmpty &&
                !isUrl &&
                !isExplicitNonAppPath &&
                !IsMultiInstanceShellToolQuery(raw, resolvedBase))
            {
                string[] secondaryQueries = new string[] { windowAppToken, resolvedBase };
                for (int sq = 0; sq < secondaryQueries.Length; sq++)
                {
                    string candQ = secondaryQueries[sq];
                    if (string.IsNullOrEmpty(candQ) || candQ.Length < 2) continue;
                    if (string.Equals(candQ, preFocusQuery, StringComparison.OrdinalIgnoreCase)) continue;
                    if (IsGenericLauncherToken(candQ) || IsMultiInstanceShellToken(candQ)) continue;
                    if (string.Equals(candQ, "browser", StringComparison.OrdinalIgnoreCase) && !IsBrowserBrandQuery(raw)) continue;

                    string fastFocusRet2;
                    if (TryFastFocusRunningWindowForOpenApp(
                        candQ,
                        raw,
                        out fastFocusRet2,
                        out failedExistingHwnd,
                        out failedExistingDesc))
                    {
                        return fastFocusRet2;
                    }
                    if (failedExistingHwnd != IntPtr.Zero) break;
                }
            }

            if (cancel.IsCancellationRequested) return "open_app_cancelled";

            Dictionary<IntPtr, string> beforeWindows = SnapshotVisibleWindows();
            IntPtr fgBefore = NativeMethods.GetForegroundWindow();

            // Permit launched helper/single-instance process to transfer foreground right
            NativeMethods.TryAllowSetForegroundWindow(NativeMethods.ASFW_ANY);

            bool isLnkLaunch = launchFile.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);

            try
            {
                if (isLnkLaunch)
                {
                    Exception lnkErr;
                    if (!StartLnkProcessAsyncSafe(launchFile, launchArgs, effectiveCwd, cancel, out lnkErr))
                    {
                        if (cancel.IsCancellationRequested) return "open_app_cancelled";
                        if (lnkErr != null) throw lnkErr;
                    }
                }
                else
                {
                    StartProcessSafe(launchFile, launchArgs, effectiveCwd);
                }
            }
            catch (Exception ex)
            {
                // Last-chance retry via universal discovery (including UWP shell:AppsFolder) if direct launch failed
                DiscoveredApp discovered = DiscoverInstalledAppEntry(raw);
                if (discovered != null && !string.IsNullOrEmpty(discovered.LaunchPath) &&
                    !string.Equals(discovered.LaunchPath, resolved, StringComparison.OrdinalIgnoreCase))
                {
                    string retryArgs = argsEmpty ? (discovered.DefaultArgs ?? "") : cleanArgs;
                    string retryCwd = discovered.WorkingDirectory ?? "";
                    string retryFile;
                    string retryFinalArgs;
                    PrepareLaunchExecutable(discovered.LaunchPath, retryArgs, out retryFile, out retryFinalArgs);

                    string retryDeny;
                    if (!SecurityPolicy.ValidateOpenAppTarget(raw, retryFile, retryFinalArgs, out retryDeny))
                    {
                        if (failedExistingHwnd != IntPtr.Zero)
                        {
                            string fgUipiRetryDeny = GetForegroundUipiErrorOrNull();
                            if (fgUipiRetryDeny != null) return fgUipiRetryDeny;
                            return "verify_failed: focus_existing " + SecurityPolicy.SanitizeWindowDescForLog(failedExistingDesc);
                        }
                        return "error: open_app_blocked: " + (string.IsNullOrEmpty(retryDeny) ? "policy_denied" : retryDeny);
                    }

                    try
                    {
                        NativeMethods.TryAllowSetForegroundWindow(NativeMethods.ASFW_ANY);
                        bool retryIsLnk = retryFile.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
                        if (retryIsLnk)
                        {
                            Exception retryLnkErr;
                            if (!StartLnkProcessAsyncSafe(retryFile, retryFinalArgs, retryCwd, cancel, out retryLnkErr))
                            {
                                if (cancel.IsCancellationRequested) return "open_app_cancelled";
                                if (retryLnkErr != null) throw retryLnkErr;
                            }
                            isLnkLaunch = true;
                        }
                        else
                        {
                            StartProcessSafe(retryFile, retryFinalArgs, retryCwd);
                            isLnkLaunch = false;
                        }
                        resolved = discovered.LaunchPath;
                        resolvedBase = GetMatchTokenFromPath(resolved);
                        if (string.IsNullOrEmpty(windowAppToken))
                        {
                            windowAppToken = NormalizeWindowAppToken(discovered.WindowAppName);
                        }
                    }
                    catch (Exception ex2)
                    {
                        if (failedExistingHwnd != IntPtr.Zero)
                        {
                            string fgUipiErr2 = GetForegroundUipiErrorOrNull();
                            if (fgUipiErr2 != null) return fgUipiErr2;
                            return "verify_failed: focus_existing " + SecurityPolicy.SanitizeWindowDescForLog(failedExistingDesc);
                        }
                        return "launch_error: " + ex2.Message;
                    }
                }
                else
                {
                    if (failedExistingHwnd != IntPtr.Zero)
                    {
                        string fgUipiErr = GetForegroundUipiErrorOrNull();
                        if (fgUipiErr != null) return fgUipiErr;
                        return "verify_failed: focus_existing " + SecurityPolicy.SanitizeWindowDescForLog(failedExistingDesc);
                    }
                    return "launch_error: " + ex.Message;
                }
            }

            // Active cancelable window-arrival polling loop: poll every 35ms (capped tighter for .lnk; NEVER WaitForInputIdle 5s)
            // NEVER grab unrelated newAny on 35ms — wait >= 900ms for matching windows first
            string matchQuery = !string.IsNullOrEmpty(preFocusQuery) ? preFocusQuery : raw;
            int pollBudgetMs = isLnkLaunch ? 1200 : 2400;
            int alreadyFgThresholdMs = isLnkLaunch ? 350 : 490;
            IntPtr arrivedHwnd = IntPtr.Zero;
            bool arrivedIsNew = false;
            var sw = Stopwatch.StartNew();

            while (sw.ElapsedMilliseconds < pollBudgetMs)
            {
                if (SleepCancellable(35, cancel))
                {
                    return "open_app_cancelled";
                }

                IntPtr newMainMatch = IntPtr.Zero;
                IntPtr newPopupMatch = IntPtr.Zero;
                IntPtr newAny = IntPtr.Zero;
                IntPtr changedMatch = IntPtr.Zero;
                IntPtr fgNow = NativeMethods.GetForegroundWindow();

                // Fast exit when single-instance IPC brought the existing window directly to foreground
                if (failedExistingHwnd != IntPtr.Zero && fgNow == failedExistingHwnd)
                {
                    arrivedHwnd = failedExistingHwnd;
                    arrivedIsNew = false;
                    break;
                }

                NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
                {
                    if (!IsEligibleExternalWindow(hWnd)) return true;

                    string title = GetWindowTitleSafe(hWnd);
                    if (IsIgnoredWindowTitle(title)) return true;

                    NativeMethods.RECT rect;
                    if (!NativeMethods.IsIconic(hWnd) && NativeMethods.GetWindowRect(hWnd, out rect))
                    {
                        int w = rect.Right - rect.Left;
                        int h = rect.Bottom - rect.Top;
                        if (w < 90 || h < 50) return true;
                    }

                    string proc = GetProcessNameSafe(hWnd);
                    bool matches = WindowMatchesTarget(proc, title, matchQuery, resolvedBase, windowAppToken, isUrl);
                    bool isPopup = IsPopupOrOwnedWindow(hWnd);

                    string prevTitle;
                    bool existedBefore = beforeWindows.TryGetValue(hWnd, out prevTitle);

                    if (!existedBefore)
                    {
                        if (matches)
                        {
                            if (!isPopup && newMainMatch == IntPtr.Zero)
                            {
                                newMainMatch = hWnd;
                                return false;
                            }
                            if (newPopupMatch == IntPtr.Zero)
                            {
                                newPopupMatch = hWnd;
                            }
                        }
                        if (!isPopup && newAny == IntPtr.Zero)
                        {
                            newAny = hWnd;
                        }
                    }
                    else if (matches && !isPopup)
                    {
                        bool titleChanged = !string.Equals(prevTitle, title, StringComparison.Ordinal);
                        bool becameFg = (hWnd == fgNow && fgNow != fgBefore);
                        if ((titleChanged || becameFg) && changedMatch == IntPtr.Zero)
                        {
                            changedMatch = hWnd;
                        }
                    }
                    return true;
                }, IntPtr.Zero);

                if (newMainMatch != IntPtr.Zero)
                {
                    arrivedHwnd = newMainMatch;
                    arrivedIsNew = true;
                    break;
                }
                if (changedMatch != IntPtr.Zero)
                {
                    arrivedHwnd = changedMatch;
                    arrivedIsNew = false;
                    break;
                }
                if (newPopupMatch != IntPtr.Zero && sw.ElapsedMilliseconds >= 420)
                {
                    arrivedHwnd = newPopupMatch;
                    arrivedIsNew = true;
                    break;
                }
                if (newAny != IntPtr.Zero && sw.ElapsedMilliseconds >= 900)
                {
                    arrivedHwnd = newAny;
                    arrivedIsNew = true;
                    break;
                }

                // If a single-instance app was already foreground before launch, avoid burning full poll budget
                if (sw.ElapsedMilliseconds >= alreadyFgThresholdMs && fgNow != IntPtr.Zero && IsEligibleExternalWindow(fgNow))
                {
                    string fgTitle = GetWindowTitleSafe(fgNow);
                    string fgProc = GetProcessNameSafe(fgNow);
                    if (!IsIgnoredWindowTitle(fgTitle) && WindowMatchesTarget(fgProc, fgTitle, matchQuery, resolvedBase, windowAppToken, isUrl))
                    {
                        arrivedHwnd = fgNow;
                        arrivedIsNew = false;
                        break;
                    }
                }
            }

            ScreenAndUia.InvalidateCaches();

            if (arrivedHwnd != IntPtr.Zero)
            {
                bool focused = (NativeMethods.GetForegroundWindow() == arrivedHwnd) || FocusHwnd(arrivedHwnd);
                if (arrivedIsNew)
                {
                    string proc = GetProcessNameSafe(arrivedHwnd).ToLowerInvariant();
                    int settleMs = (proc == "applicationframehost" || proc.IndexOf("calc", StringComparison.Ordinal) >= 0 || proc.IndexOf("notepad", StringComparison.Ordinal) >= 0)
                        ? 120
                        : 50;
                    if (SleepCancellable(settleMs, cancel))
                    {
                        return "open_app_cancelled";
                    }
                }

                string finalTitle = GetWindowTitleSafe(arrivedHwnd);

                // For URL launches, wait up to 900ms if tab title is still "Loading..." / "Загрузка..."
                if (isUrl && IsLoadingPageTitle(finalTitle))
                {
                    var loadSw = Stopwatch.StartNew();
                    while (loadSw.ElapsedMilliseconds < 900)
                    {
                        if (SleepCancellable(45, cancel))
                        {
                            return "open_app_cancelled";
                        }
                        string updatedTitle = GetWindowTitleSafe(arrivedHwnd);
                        if (!string.IsNullOrEmpty(updatedTitle) && !IsLoadingPageTitle(updatedTitle))
                        {
                            finalTitle = updatedTitle;
                            break;
                        }
                    }
                }

                string finalProc = GetProcessNameSafe(arrivedHwnd);
                if (!focused)
                {
                    if (NativeMethods.IsWindowElevated(arrivedHwnd) && !NativeMethods.IsCurrentProcessElevated())
                    {
                        return UipiBlockedMessage;
                    }
                    string fgUipiArrived = GetForegroundUipiErrorOrNull();
                    if (fgUipiArrived != null)
                    {
                        return fgUipiArrived;
                    }
                    string retryFocusRes = FocusWindow(matchQuery);
                    if (failedExistingHwnd != IntPtr.Zero && !retryFocusRes.StartsWith("focused:", StringComparison.Ordinal))
                    {
                        if (retryFocusRes.StartsWith("uipi_blocked_", StringComparison.Ordinal))
                        {
                            return retryFocusRes;
                        }
                        return "verify_failed: focus_existing " + SecurityPolicy.SanitizeWindowDescForLog(failedExistingDesc);
                    }
                }
                if (!string.IsNullOrEmpty(finalTitle))
                {
                    return "launched: " + resolved + " | focused: " + finalProc + " (" + finalTitle + ")";
                }
                return "launched: " + resolved;
            }

            // Fallback focus attempt if window appeared silently or already existed
            string focusRes = FocusWindow(matchQuery);
            if (focusRes.StartsWith("window_not_found", StringComparison.Ordinal) && !string.IsNullOrEmpty(windowAppToken))
            {
                focusRes = FocusWindow(windowAppToken);
            }
            if (focusRes.StartsWith("window_not_found", StringComparison.Ordinal) &&
                !string.IsNullOrEmpty(resolvedBase) &&
                !string.Equals(resolvedBase, matchQuery, StringComparison.OrdinalIgnoreCase))
            {
                focusRes = FocusWindow(resolvedBase);
            }
            if (focusRes.StartsWith("focused:", StringComparison.Ordinal))
            {
                return "launched: " + resolved + " | " + focusRes;
            }
            if (failedExistingHwnd != IntPtr.Zero)
            {
                if (focusRes.StartsWith("uipi_blocked_", StringComparison.Ordinal))
                {
                    return focusRes;
                }
                string fgUipiFinal = GetForegroundUipiErrorOrNull();
                if (fgUipiFinal != null)
                {
                    return fgUipiFinal;
                }
                if (NativeMethods.IsWindow(failedExistingHwnd) &&
                    NativeMethods.IsWindowElevated(failedExistingHwnd) &&
                    !NativeMethods.IsCurrentProcessElevated())
                {
                    return UipiBlockedMessage;
                }
                return "verify_failed: focus_existing " + SecurityPolicy.SanitizeWindowDescForLog(failedExistingDesc);
            }
            return "launched: " + resolved;
        }

        private static bool IsUncPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            return path.StartsWith(@"\\", StringComparison.Ordinal) ||
                   path.StartsWith("//", StringComparison.Ordinal) ||
                   path.StartsWith(@"\??\", StringComparison.Ordinal);
        }

        private static void PrepareLaunchExecutable(string resolved, string effectiveArgs, out string launchFile, out string launchArgs)
        {
            launchFile = resolved;
            launchArgs = effectiveArgs ?? "";

            if (!string.IsNullOrEmpty(resolved) &&
                resolved.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase))
            {
                string aumid = resolved.Substring(@"shell:AppsFolder\".Length).Trim();
                if (IsValidUwpAumid(aumid))
                {
                    string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                    launchFile = Path.Combine(winDir, "explorer.exe");
                    launchArgs = @"shell:AppsFolder\" + aumid;
                }
            }
        }

        private static bool IsValidUwpAumid(string aumid)
        {
            if (string.IsNullOrEmpty(aumid) || aumid.Length > 200) return false;
            for (int i = 0; i < aumid.Length; i++)
            {
                char c = aumid[i];
                bool ok = (c >= 'A' && c <= 'Z') ||
                          (c >= 'a' && c <= 'z') ||
                          (c >= '0' && c <= '9') ||
                          c == '.' || c == '_' || c == '-' || c == '!';
                if (!ok) return false;
            }
            return aumid.IndexOf('!') > 0;
        }

        private static void StartProcessSafe(string fileName, string arguments, string workingDir)
        {
            var psi = new ProcessStartInfo();
            psi.FileName = fileName;
            psi.Arguments = arguments ?? "";
            psi.UseShellExecute = true;
            if (!string.IsNullOrEmpty(workingDir) && Directory.Exists(workingDir))
            {
                psi.WorkingDirectory = workingDir;
            }
            using (Process proc = Process.Start(psi))
            {
                // Disposed immediately to avoid kernel handle leaks; NEVER call WaitForInputIdle
            }
        }

        // Launch .lnk shortcut on a background STA thread so ShellExecuteExW / Explorer activation NEVER blocks 5s
        private static bool StartLnkProcessAsyncSafe(
            string fileName,
            string arguments,
            string workingDir,
            CancellationToken cancel,
            out Exception startError)
        {
            startError = null;
            if (cancel.IsCancellationRequested) return false;

            var box = new LnkStartBox();
            var gate = new TwoPartySignalGate();
            var worker = new Thread(delegate()
            {
                try
                {
                    StartProcessSafe(fileName, arguments, workingDir);
                }
                catch (Exception ex)
                {
                    box.Error = ex;
                }
                finally
                {
                    gate.SignalAndReleaseWorker();
                }
            });
            worker.Name = "SkydiveLnkLaunch";
            worker.SetApartmentState(ApartmentState.STA);
            worker.IsBackground = true;
            worker.Start();

            try
            {
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 200)
                {
                    if (cancel.IsCancellationRequested)
                    {
                        return false;
                    }
                    if (gate.Wait(25))
                    {
                        startError = box.Error;
                        return startError == null;
                    }
                }
                startError = box.Error;
                return startError == null;
            }
            finally
            {
                gate.ReleaseCaller();
            }
        }

        private static bool LooksLikeUrlOrUriScheme(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return false;
            string low = raw.Trim().ToLowerInvariant();
            return low.StartsWith("http://", StringComparison.Ordinal) ||
                   low.StartsWith("https://", StringComparison.Ordinal) ||
                   low.StartsWith("www.", StringComparison.Ordinal) ||
                   low.StartsWith("ms-", StringComparison.Ordinal) ||
                   low.StartsWith("shell:", StringComparison.Ordinal) ||
                   low.IndexOf("://", StringComparison.Ordinal) > 0 ||
                   low == "youtube" ||
                   low == "ютуб";
        }

        private static bool LooksLikeExplicitNonAppPath(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return false;
            if (LooksLikeUrlOrUriScheme(raw)) return false;
            if (raw.IndexOf('\\') < 0 && raw.IndexOf('/') < 0) return false;
            if (raw.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
                raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return true;
        }

        private static bool IsShellOrTerminalProcessName(string proc)
        {
            if (string.IsNullOrEmpty(proc)) return false;
            string p = proc.Trim().ToLowerInvariant();
            if (p.EndsWith(".exe", StringComparison.Ordinal)) p = p.Substring(0, p.Length - 4);
            return ShellOrTerminalProcessNames.Contains(p);
        }

        private static bool IsMultiInstanceShellToken(string token)
        {
            if (string.IsNullOrEmpty(token)) return false;
            string t = token.Trim().ToLowerInvariant();
            if (t.EndsWith(".exe", StringComparison.Ordinal) || t.EndsWith(".lnk", StringComparison.Ordinal))
            {
                t = t.Substring(0, t.Length - 4).Trim();
            }
            return MultiInstanceShellTokens.Contains(t);
        }

        private static bool IsMultiInstanceShellToolQuery(string raw, string resolvedBase)
        {
            if (IsMultiInstanceShellToken(raw)) return true;
            if (!string.IsNullOrEmpty(resolvedBase) && IsMultiInstanceShellToken(resolvedBase)) return true;
            return false;
        }

        private static bool IsGenericLauncherToken(string token)
        {
            if (string.IsNullOrEmpty(token)) return true;
            string t = token.Trim().ToLowerInvariant();
            return GenericLauncherTokens.Contains(t);
        }

        private static bool IsBrowserBrandQuery(string query)
        {
            if (string.IsNullOrEmpty(query)) return false;
            string low = query.Trim().ToLowerInvariant();
            string norm = NormalizeBrandQuery(low);
            if (BrowserProcessNames.Contains(norm) || BrowserProcessNames.Contains(low)) return true;
            return norm == "opera" ||
                   norm == "chrome" ||
                   norm == "msedge" ||
                   norm == "yandex" ||
                   low.IndexOf("opera", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("опер", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("chrome", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("хром", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("edge", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("эдж", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("эйдж", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("firefox", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("файрфокс", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("мозилл", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("yandex", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("яндекс", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("brave", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("vivaldi", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("браузер", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("browser", StringComparison.Ordinal) >= 0;
        }

        private static bool IsShellOrTerminalQuery(string query)
        {
            if (string.IsNullOrEmpty(query)) return false;
            string low = query.Trim().ToLowerInvariant();
            if (IsMultiInstanceShellToken(low)) return true;
            return low == "terminal" ||
                   low == "windows terminal" ||
                   low == "терминал" ||
                   low == "wt" ||
                   low == "windowsterminal" ||
                   low.IndexOf("command prompt", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("powershell", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("terminal", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("терминал", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("проводник", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("explorer", StringComparison.Ordinal) >= 0;
        }

        private static bool TryExtractFastFocusQuery(string raw, out string focusQuery, out bool isExplicitAppFile)
        {
            focusQuery = "";
            isExplicitAppFile = false;
            if (string.IsNullOrEmpty(raw)) return false;
            if (LooksLikeUrlOrUriScheme(raw)) return false;

            bool hasPathSep = (raw.IndexOf('\\') >= 0 || raw.IndexOf('/') >= 0);
            if (hasPathSep)
            {
                bool isLnkOrExe = raw.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
                                  raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                if (!isLnkOrExe) return false;
                isExplicitAppFile = true;
                string stem = "";
                try { stem = (Path.GetFileNameWithoutExtension(raw) ?? "").Trim(); } catch { stem = ""; }
                if (stem.Length < 2) return false;
                if (IsGenericLauncherToken(stem) || IsMultiInstanceShellToken(stem)) return false;
                focusQuery = stem;
                return true;
            }

            string clean = raw.Trim();
            if (clean.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
                clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                clean = clean.Substring(0, clean.Length - 4).Trim();
            }
            if (clean.Length < 2) return false;
            if (IsMultiInstanceShellToken(clean)) return false;
            if (IsSingleInstanceAppQuery(clean, ""))
            {
                focusQuery = clean;
                return true;
            }
            if (IsGenericLauncherToken(clean)) return false;
            focusQuery = clean;
            return true;
        }

        private static bool TryFastFocusRunningWindowForOpenApp(
            string query,
            string policyRaw,
            out string immediateReturn,
            out IntPtr failedHwnd,
            out string failedDesc)
        {
            immediateReturn = null;
            failedHwnd = IntPtr.Zero;
            failedDesc = "";

            if (string.IsNullOrEmpty(query)) return false;

            bool skipBrowsers = !IsBrowserBrandQuery(query);
            bool skipShellWindows = !IsShellOrTerminalQuery(query);
            int existingTotal;
            WindowCandidate existing = FindBestWindowCandidateInternal(
                query,
                1,
                true,
                skipBrowsers,
                skipShellWindows,
                out existingTotal);

            if (existing != null &&
                (ShouldSkipCloneCandidateForPlainCodex(policyRaw, existing) ||
                 ShouldSkipCloneCandidateForPlainCodex(query, existing)))
            {
                existing = null;
            }

            if (existing == null || existing.Hwnd == IntPtr.Zero || !NativeMethods.IsWindow(existing.Hwnd))
            {
                return false;
            }

            string focusRes = FocusWindow(string.Empty, 1, existing.Hwnd.ToInt64());
            if (focusRes.StartsWith("focused:", StringComparison.Ordinal))
            {
                ScreenAndUia.InvalidateCaches();
                TrayLogger.Log(
                    "OPEN_APP_FAST_FOCUS query=" + query +
                    " target=" + SecurityPolicy.SanitizeWindowDescForLog(existing.Desc));
                immediateReturn = "focused_existing: " + existing.Desc;
                return true;
            }

            if (focusRes.StartsWith("uipi_blocked_", StringComparison.Ordinal))
            {
                immediateReturn = focusRes;
                return true;
            }

            if (NativeMethods.IsWindow(existing.Hwnd))
            {
                if (NativeMethods.IsWindowElevated(existing.Hwnd) && !NativeMethods.IsCurrentProcessElevated())
                {
                    immediateReturn = UipiBlockedMessage;
                    return true;
                }
                failedHwnd = existing.Hwnd;
                failedDesc = existing.Desc;
                TrayLogger.Log(
                    "FOCUS_EXISTING_FALLBACK target=" + SecurityPolicy.SanitizeWindowDescForLog(existing.Desc) +
                    " fg_elev=" + IsForegroundUipiBlocked());
            }

            return false;
        }

        private static bool IsSingleInstanceAppQuery(string raw, string resolvedBase)
        {
            string normRaw = NormalizeBrandQuery(raw);
            if (SingleInstanceBrands.Contains(normRaw)) return true;

            string normBase = NormalizeBrandQuery(resolvedBase);
            if (!string.IsNullOrEmpty(normBase) && SingleInstanceBrands.Contains(normBase)) return true;

            return false;
        }

        private static bool IsLoadingPageTitle(string title)
        {
            if (string.IsNullOrEmpty(title)) return true;
            string low = title.Trim().ToLowerInvariant();
            if (low.Length == 0) return true;
            return low.IndexOf("загрузка", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("loading", StringComparison.Ordinal) >= 0 ||
                   low.StartsWith("новая вкладка", StringComparison.Ordinal) ||
                   low.StartsWith("new tab", StringComparison.Ordinal) ||
                   low.StartsWith("about:blank", StringComparison.Ordinal) ||
                   low.StartsWith("untitled", StringComparison.Ordinal);
        }

        // ==================== Window Focus & Verified WindowControl ====================

        public static string FocusWindow(string query)
        {
            return FocusWindow(query, 1, 0);
        }

        public static string FocusWindow(string query, int index, long hwnd)
        {
            if (hwnd != 0)
            {
                IntPtr directHwnd;
                try
                {
                    directHwnd = new IntPtr(hwnd);
                }
                catch
                {
                    return "window_not_found: hwnd=" + hwnd;
                }

                uint pid;
                if (!NativeMethods.IsWindow(directHwnd) || NativeMethods.GetWindowThreadProcessId(directHwnd, out pid) == 0)
                {
                    return "window_not_found: hwnd=" + hwnd;
                }

                string title = GetWindowTitleSafe(directHwnd);
                string proc = GetProcessNameSafe(directHwnd);
                string desc = !string.IsNullOrEmpty(proc)
                    ? (proc + " (" + title + ") [hwnd=" + hwnd + "]")
                    : ("hwnd=" + hwnd + (string.IsNullOrEmpty(title) ? "" : (" (" + title + ")")));

                bool okDirect = FocusHwnd(directHwnd);
                if (okDirect) return "focused: " + desc;
                if (NativeMethods.IsWindowElevated(directHwnd) && !NativeMethods.IsCurrentProcessElevated())
                {
                    return UipiBlockedMessage;
                }
                string fgUipiDirect = GetForegroundUipiErrorOrNull();
                if (fgUipiDirect != null) return fgUipiDirect;
                return "verify_failed: focus " + SecurityPolicy.SanitizeWindowDescForLog(desc);
            }

            if (string.IsNullOrEmpty(query)) return "error: empty title";

            int targetIndex = index > 0 ? index : 1;
            string matchedName;
            int totalMatches;
            IntPtr match = FindWindowByQuery(query, targetIndex, out matchedName, out totalMatches);
            if (match == IntPtr.Zero)
            {
                if (totalMatches > 0)
                {
                    return "window_not_found: " + query + " (index=" + targetIndex + ", matches=" + totalMatches + ")";
                }
                return "window_not_found: " + query;
            }

            bool ok = FocusHwnd(match);
            if (ok) return "focused: " + matchedName;
            if (NativeMethods.IsWindowElevated(match) && !NativeMethods.IsCurrentProcessElevated())
            {
                return UipiBlockedMessage;
            }
            string fgUipiQuery = GetForegroundUipiErrorOrNull();
            if (fgUipiQuery != null) return fgUipiQuery;
            return "verify_failed: focus " + SecurityPolicy.SanitizeWindowDescForLog(matchedName);
        }

        public static bool FocusHwnd(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return false;
            try
            {
                NativeMethods.FocusAttemptDiagnostics diag;
                if (NativeMethods.TryActivateWindowReliableCore(hwnd, out diag))
                {
                    return true;
                }

                IntPtr fgNow = NativeMethods.GetForegroundWindow();
                IntPtr fgDiag = fgNow != IntPtr.Zero ? fgNow : diag.ForegroundHwndBefore;
                bool fgElev = (fgDiag != IntPtr.Zero) && NativeMethods.IsWindowElevated(fgDiag);
                string targetProc = GetProcessNameSafe(hwnd);
                string fgProc = fgDiag != IntPtr.Zero ? GetProcessNameSafe(fgDiag) : "";
                TrayLogger.Log(string.Format(
                    "FOCUS_FAIL target={0}({1}) fg={2}({3},elev={4}) attFg={5}(err={6}) attTarget={7}(err={8}) sfw1={9}(err={10}) stage={11}",
                    hwnd.ToInt64(),
                    string.IsNullOrEmpty(targetProc) ? "?" : targetProc,
                    fgDiag.ToInt64(),
                    string.IsNullOrEmpty(fgProc) ? "?" : fgProc,
                    fgElev,
                    diag.AttachedFg,
                    diag.AttachFgError,
                    diag.AttachedTarget,
                    diag.AttachTargetError,
                    diag.SfwStage1Result,
                    diag.SfwStage1Error,
                    diag.StageReached));
                return false;
            }
            catch (Exception ex)
            {
                TrayLogger.Log("FocusHwnd error: " + ex.Message);
                return false;
            }
        }

        private static string GetForegroundUipiErrorOrNull()
        {
            try
            {
                if (NativeMethods.IsCurrentProcessElevated()) return null;
                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero) return null;
                if (NativeMethods.IsWindowElevated(fg))
                {
                    string fgProc = GetProcessNameSafe(fg);
                    return "uipi_blocked_elevated_fg:" + (string.IsNullOrEmpty(fgProc) ? "elevated_window" : fgProc);
                }
            }
            catch { }
            return null;
        }

        public static string WindowControl(string titleContains, string action)
        {
            return WindowControl(titleContains, action, 1, 0, int.MinValue, int.MinValue, int.MinValue, int.MinValue);
        }

        public static string WindowControl(string titleContains, string action, int index, long hwnd)
        {
            return WindowControl(titleContains, action, index, hwnd, int.MinValue, int.MinValue, int.MinValue, int.MinValue);
        }

        public static string WindowControl(string titleContains, string action, int index, long hwnd, int x, int y, int w, int h)
        {
            if (string.IsNullOrEmpty(action)) return "error: empty action";
            string act = action.Trim().ToLowerInvariant();

            IntPtr match = IntPtr.Zero;
            string matchedName = "";

            if (hwnd != 0)
            {
                try
                {
                    IntPtr directHwnd = new IntPtr(hwnd);
                    uint pid;
                    if (!NativeMethods.IsWindow(directHwnd) || NativeMethods.GetWindowThreadProcessId(directHwnd, out pid) == 0)
                    {
                        return "window_not_found: hwnd=" + hwnd;
                    }
                    match = directHwnd;
                    string t = GetWindowTitleSafe(directHwnd);
                    string p = GetProcessNameSafe(directHwnd);
                    matchedName = !string.IsNullOrEmpty(p)
                        ? (p + " (" + t + ") [hwnd=" + hwnd + "]")
                        : ("hwnd=" + hwnd + (string.IsNullOrEmpty(t) ? "" : (" (" + t + ")")));
                }
                catch
                {
                    return "window_not_found: hwnd=" + hwnd;
                }
            }
            else
            {
                string q = (titleContains ?? "").Trim();
                string qLow = q.ToLowerInvariant();
                if (q.Length == 0 || qLow == "active" || qLow == "current" || qLow == "foreground" || qLow == "активное" || qLow == "текущее")
                {
                    IntPtr fg = GetEffectiveExternalForegroundHwnd();
                    if (fg != IntPtr.Zero && NativeMethods.IsWindow(fg) && !IsOwnProcessWindow(fg))
                    {
                        string t = GetWindowTitleSafe(fg);
                        if (!IsIgnoredWindowTitle(t))
                        {
                            match = fg;
                            matchedName = GetProcessNameSafe(fg) + " (" + t + ") [hwnd=" + fg.ToInt64() + "]";
                        }
                    }
                }
                else
                {
                    int targetIndex = index > 0 ? index : 1;
                    int totalMatches;
                    match = FindWindowByQuery(q, targetIndex, out matchedName, out totalMatches);
                    if (match == IntPtr.Zero && totalMatches > 0)
                    {
                        return "window_not_found: " + titleContains + " (index=" + targetIndex + ", matches=" + totalMatches + ")";
                    }
                }
            }

            if (match == IntPtr.Zero) return "window_not_found: " + (titleContains ?? "");

            try
            {
                // STRICT HARD INVARIANT: ONLY ShowWindowAsync is allowed here (NEVER synchronous ShowWindow)
                if (act == "focus" || act == "activate" || act == "фокус" || act == "активировать")
                {
                    if (FocusHwnd(match))
                    {
                        ScreenAndUia.InvalidateCaches();
                        return "focused: " + matchedName;
                    }
                    if (NativeMethods.IsWindowElevated(match) && !NativeMethods.IsCurrentProcessElevated())
                    {
                        return UipiBlockedMessage;
                    }
                    string fgUipiWin = GetForegroundUipiErrorOrNull();
                    if (fgUipiWin != null) return fgUipiWin;
                    return "verify_failed: focus " + SecurityPolicy.SanitizeWindowDescForLog(matchedName);
                }

                if (act == "minimize" || act == "min" || act == "свернуть")
                {
                    if (NativeMethods.IsIconic(match))
                    {
                        return "already_minimized: " + matchedName;
                    }
                    NativeMethods.ShowWindowAsync(match, NativeMethods.SW_MINIMIZE);
                    for (int k = 0; k < 12; k++)
                    {
                        if (NativeMethods.IsIconic(match))
                        {
                            ScreenAndUia.InvalidateCaches();
                            return "minimized: " + matchedName;
                        }
                        Thread.Sleep(20);
                    }
                    if (NativeMethods.IsWindowElevated(match) && !NativeMethods.IsCurrentProcessElevated())
                    {
                        return UipiBlockedMessage;
                    }
                    return "verify_failed: minimize " + SecurityPolicy.SanitizeWindowDescForLog(matchedName);
                }

                if (act == "maximize" || act == "max" || act == "развернуть")
                {
                    if (NativeMethods.IsIconic(match))
                    {
                        NativeMethods.ShowWindowAsync(match, NativeMethods.SW_RESTORE);
                        for (int r = 0; r < 6; r++)
                        {
                            if (!NativeMethods.IsIconic(match)) break;
                            Thread.Sleep(15);
                        }
                    }

                    NativeMethods.ShowWindowAsync(match, NativeMethods.SW_MAXIMIZE);
                    FocusHwnd(match);

                    for (int k = 0; k < 12; k++)
                    {
                        if (NativeMethods.IsZoomed(match))
                        {
                            ScreenAndUia.InvalidateCaches();
                            return "maximized: " + matchedName;
                        }
                        if (k == 5)
                        {
                            NativeMethods.ShowWindowAsync(match, NativeMethods.SW_MAXIMIZE);
                        }
                        Thread.Sleep(20);
                    }

                    if (NativeMethods.IsWindowElevated(match) && !NativeMethods.IsCurrentProcessElevated())
                    {
                        return UipiBlockedMessage;
                    }
                    return "verify_failed: maximize " + SecurityPolicy.SanitizeWindowDescForLog(matchedName);
                }

                if (act == "restore" || act == "восстановить")
                {
                    bool wasIconic = NativeMethods.IsIconic(match);
                    bool wasZoomed = NativeMethods.IsZoomed(match);

                    NativeMethods.ShowWindowAsync(match, NativeMethods.SW_RESTORE);
                    FocusHwnd(match);

                    for (int k = 0; k < 12; k++)
                    {
                        bool restored = wasIconic
                            ? !NativeMethods.IsIconic(match)
                            : (wasZoomed ? !NativeMethods.IsZoomed(match) : (NativeMethods.IsWindow(match) && !NativeMethods.IsIconic(match)));
                        if (restored)
                        {
                            ScreenAndUia.InvalidateCaches();
                            return "restored: " + matchedName;
                        }
                        Thread.Sleep(20);
                    }

                    if (NativeMethods.IsWindowElevated(match) && !NativeMethods.IsCurrentProcessElevated())
                    {
                        return UipiBlockedMessage;
                    }
                    return "verify_failed: restore " + SecurityPolicy.SanitizeWindowDescForLog(matchedName);
                }

                if (act == "snap_left" || act == "влево" || act == "половина_влево")
                {
                    RestoreForPositioningAsync(match);
                    NativeMethods.RECT workArea = GetWorkAreaForWindowSafe(match);
                    int workW = Math.Max(200, workArea.Right - workArea.Left);
                    int workH = Math.Max(200, workArea.Bottom - workArea.Top);
                    int halfW = workW / 2;

                    if (!SetWindowPos(match, IntPtr.Zero, workArea.Left, workArea.Top, halfW, workH, SwpNoZOrder | SwpShowWindow))
                    {
                        if (NativeMethods.IsWindowElevated(match) && !NativeMethods.IsCurrentProcessElevated())
                        {
                            return UipiBlockedMessage;
                        }
                        return "verify_failed: snap_left " + SecurityPolicy.SanitizeWindowDescForLog(matchedName);
                    }
                    FocusHwnd(match);
                    ScreenAndUia.InvalidateCaches();
                    return "snapped_left: " + matchedName;
                }

                if (act == "snap_right" || act == "вправо" || act == "половина_вправо")
                {
                    RestoreForPositioningAsync(match);
                    NativeMethods.RECT workArea = GetWorkAreaForWindowSafe(match);
                    int workW = Math.Max(200, workArea.Right - workArea.Left);
                    int workH = Math.Max(200, workArea.Bottom - workArea.Top);
                    int halfW = workW / 2;
                    int rightW = workW - halfW;

                    if (!SetWindowPos(match, IntPtr.Zero, workArea.Left + halfW, workArea.Top, rightW, workH, SwpNoZOrder | SwpShowWindow))
                    {
                        if (NativeMethods.IsWindowElevated(match) && !NativeMethods.IsCurrentProcessElevated())
                        {
                            return UipiBlockedMessage;
                        }
                        return "verify_failed: snap_right " + SecurityPolicy.SanitizeWindowDescForLog(matchedName);
                    }
                    FocusHwnd(match);
                    ScreenAndUia.InvalidateCaches();
                    return "snapped_right: " + matchedName;
                }

                if (act == "move" || act == "переместить")
                {
                    RestoreForPositioningAsync(match);
                    NativeMethods.RECT workArea = GetWorkAreaForWindowSafe(match);
                    NativeMethods.RECT curRect;
                    if (!NativeMethods.GetWindowRect(match, out curRect))
                    {
                        curRect = workArea;
                    }
                    int curW = Math.Max(200, curRect.Right - curRect.Left);
                    int curH = Math.Max(150, curRect.Bottom - curRect.Top);
                    int workW = Math.Max(200, workArea.Right - workArea.Left);
                    int workH = Math.Max(150, workArea.Bottom - workArea.Top);

                    int tw = (w != int.MinValue && w >= 120) ? w : curW;
                    int th = (h != int.MinValue && h >= 100) ? h : curH;
                    int tx = (x != int.MinValue) ? x : (workArea.Left + Math.Max(0, (workW - tw) / 2));
                    int ty = (y != int.MinValue) ? y : (workArea.Top + Math.Max(0, (workH - th) / 2));

                    if (!SetWindowPos(match, IntPtr.Zero, tx, ty, tw, th, SwpNoZOrder | SwpShowWindow))
                    {
                        if (NativeMethods.IsWindowElevated(match) && !NativeMethods.IsCurrentProcessElevated())
                        {
                            return UipiBlockedMessage;
                        }
                        return "verify_failed: move " + SecurityPolicy.SanitizeWindowDescForLog(matchedName);
                    }
                    FocusHwnd(match);
                    ScreenAndUia.InvalidateCaches();
                    return string.Format("moved: {0} ({1},{2} {3}x{4})", matchedName, tx, ty, tw, th);
                }

                if (act == "resize" || act == "размер")
                {
                    RestoreForPositioningAsync(match);
                    NativeMethods.RECT workArea = GetWorkAreaForWindowSafe(match);
                    NativeMethods.RECT curRect;
                    if (!NativeMethods.GetWindowRect(match, out curRect))
                    {
                        curRect = workArea;
                    }
                    int workW = Math.Max(300, workArea.Right - workArea.Left);
                    int workH = Math.Max(240, workArea.Bottom - workArea.Top);

                    int tx = (x != int.MinValue) ? x : curRect.Left;
                    int ty = (y != int.MinValue) ? y : curRect.Top;
                    int tw = (w != int.MinValue && w >= 120) ? w : Math.Max(300, (workW * 2) / 3);
                    int th = (h != int.MinValue && h >= 100) ? h : Math.Max(240, (workH * 2) / 3);

                    if (!SetWindowPos(match, IntPtr.Zero, tx, ty, tw, th, SwpNoZOrder | SwpShowWindow))
                    {
                        if (NativeMethods.IsWindowElevated(match) && !NativeMethods.IsCurrentProcessElevated())
                        {
                            return UipiBlockedMessage;
                        }
                        return "verify_failed: resize " + SecurityPolicy.SanitizeWindowDescForLog(matchedName);
                    }
                    FocusHwnd(match);
                    ScreenAndUia.InvalidateCaches();
                    return string.Format("resized: {0} ({1}x{2})", matchedName, tw, th);
                }

                if (act == "move_monitor" || act == "next_monitor" || act == "другой_монитор")
                {
                    List<NativeMethods.RECT> monitors = EnumerateMonitorWorkAreas();
                    if (monitors.Count <= 1)
                    {
                        return "error: single_monitor_only";
                    }

                    NativeMethods.RECT curWork = GetWorkAreaForWindowSafe(match);
                    int curIdx = FindClosestMonitorIndex(monitors, curWork);
                    int nextIdx = (x != int.MinValue && x >= 1 && x <= monitors.Count)
                        ? (x - 1)
                        : ((curIdx + 1) % monitors.Count);
                    NativeMethods.RECT dstWork = monitors[nextIdx];

                    bool wasZoomed = NativeMethods.IsZoomed(match);
                    RestoreForPositioningAsync(match);

                    NativeMethods.RECT curRect;
                    if (!NativeMethods.GetWindowRect(match, out curRect))
                    {
                        curRect = curWork;
                    }
                    int curW = Math.Max(200, curRect.Right - curRect.Left);
                    int curH = Math.Max(150, curRect.Bottom - curRect.Top);
                    int dstW = Math.Max(200, dstWork.Right - dstWork.Left);
                    int dstH = Math.Max(150, dstWork.Bottom - dstWork.Top);

                    int tw = Math.Min(curW, dstW);
                    int th = Math.Min(curH, dstH);
                    int tx = dstWork.Left + Math.Max(0, (dstW - tw) / 2);
                    int ty = dstWork.Top + Math.Max(0, (dstH - th) / 2);

                    if (!SetWindowPos(match, IntPtr.Zero, tx, ty, tw, th, SwpNoZOrder | SwpShowWindow))
                    {
                        if (NativeMethods.IsWindowElevated(match) && !NativeMethods.IsCurrentProcessElevated())
                        {
                            return UipiBlockedMessage;
                        }
                        return "verify_failed: move_monitor " + SecurityPolicy.SanitizeWindowDescForLog(matchedName);
                    }

                    if (wasZoomed)
                    {
                        NativeMethods.ShowWindowAsync(match, NativeMethods.SW_MAXIMIZE);
                    }
                    FocusHwnd(match);
                    ScreenAndUia.InvalidateCaches();
                    return "moved_monitor: " + matchedName + " -> monitor " + (nextIdx + 1);
                }

                if (act == "close" || act == "закрыть")
                {
                    bool posted = NativeMethods.PostMessage(match, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    if (!posted && NativeMethods.IsWindowElevated(match) && !NativeMethods.IsCurrentProcessElevated())
                    {
                        return UipiBlockedMessage;
                    }

                    for (int k = 0; k < 16; k++)
                    {
                        if (!NativeMethods.IsWindow(match) || !NativeMethods.IsWindowVisible(match))
                        {
                            ScreenAndUia.InvalidateCaches();
                            return "closed: " + matchedName;
                        }
                        Thread.Sleep(25);
                    }
                    return "verify_failed: close " + SecurityPolicy.SanitizeWindowDescForLog(matchedName);
                }

                return "error: unknown_action: " + action;
            }
            catch (Exception ex)
            {
                return "error: window_control: " + ex.Message;
            }
        }

        private static void RestoreForPositioningAsync(IntPtr hwnd)
        {
            if (NativeMethods.IsIconic(hwnd) || NativeMethods.IsZoomed(hwnd))
            {
                NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_RESTORE);
                for (int r = 0; r < 8; r++)
                {
                    if (!NativeMethods.IsIconic(hwnd) && !NativeMethods.IsZoomed(hwnd)) break;
                    Thread.Sleep(15);
                }
            }
        }

        private static NativeMethods.RECT GetWorkAreaForWindowSafe(IntPtr hwnd)
        {
            NativeMethods.RECT workArea;
            NativeMethods.RECT monBounds;
            if (NativeMethods.TryGetMonitorBoundsForWindow(hwnd, out workArea, out monBounds) &&
                workArea.Right > workArea.Left && workArea.Bottom > workArea.Top)
            {
                return workArea;
            }

            NativeMethods.RECT fallback = new NativeMethods.RECT();
            fallback.Left = 0;
            fallback.Top = 0;
            int w = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN);
            int h = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN);
            fallback.Right = w > 0 ? w : 1920;
            fallback.Bottom = h > 0 ? h : 1080;
            return fallback;
        }

        private static List<NativeMethods.RECT> EnumerateMonitorWorkAreas()
        {
            var list = new List<NativeMethods.RECT>(4);
            try
            {
                EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr hMon, IntPtr hdc, ref NativeMethods.RECT r, IntPtr data)
                {
                    var mi = new MONITORINFO();
                    mi.cbSize = (uint)Marshal.SizeOf(typeof(MONITORINFO));
                    if (GetMonitorInfoW(hMon, ref mi) &&
                        mi.rcWork.Right > mi.rcWork.Left && mi.rcWork.Bottom > mi.rcWork.Top)
                    {
                        list.Add(mi.rcWork);
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }

            list.Sort(delegate(NativeMethods.RECT a, NativeMethods.RECT b)
            {
                int cmp = a.Left.CompareTo(b.Left);
                if (cmp != 0) return cmp;
                return a.Top.CompareTo(b.Top);
            });
            return list;
        }

        private static int FindClosestMonitorIndex(List<NativeMethods.RECT> monitors, NativeMethods.RECT target)
        {
            int cx = (target.Left + target.Right) / 2;
            int cy = (target.Top + target.Bottom) / 2;
            int bestIdx = 0;
            long bestDist = long.MaxValue;

            for (int i = 0; i < monitors.Count; i++)
            {
                NativeMethods.RECT m = monitors[i];
                if (m.Left == target.Left && m.Top == target.Top && m.Right == target.Right && m.Bottom == target.Bottom)
                {
                    return i;
                }
                long mx = (m.Left + m.Right) / 2;
                long my = (m.Top + m.Bottom) / 2;
                long dx = mx - cx;
                long dy = my - cy;
                long d2 = dx * dx + dy * dy;
                if (d2 < bestDist)
                {
                    bestDist = d2;
                    bestIdx = i;
                }
            }
            return bestIdx;
        }

        // ==================== Mouse Input Primitives (Multi-Monitor + UIPI-Aware) ====================

        private static double SanitizeNormCoord(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return 0.0;
            if (v < 0.0) return 0.0;
            if (v > 1000.0) return 1000.0;
            return v;
        }

        private static bool MoveCursorSmoothToPhysical(int physX, int physY, bool gentleApproach, out bool uipiBlocked)
        {
            uipiBlocked = false;
            uint absFlags = NativeMethods.MOUSEEVENTF_ABSOLUTE | NativeMethods.MOUSEEVENTF_VIRTUALDESK;

            int absX;
            int absY;
            PhysicalToAbsoluteVirtualCoords(physX, physY, out absX, out absY);

            if (gentleApproach)
            {
                NativeMethods.POINT curPt;
                bool hasCur = NativeMethods.GetCursorPos(out curPt);
                if (hasCur)
                {
                    int dx = physX - curPt.X;
                    int dy = physY - curPt.Y;
                    if (Math.Abs(dx) <= 3 && Math.Abs(dy) <= 3)
                    {
                        // Small entry nudge so hover-only Electron/WebView buttons reliably fire mouseenter
                        int nudgeX = physX >= 4 ? (physX - 4) : (physX + 4);
                        int nudgeAbsX;
                        int nudgeAbsY;
                        PhysicalToAbsoluteVirtualCoords(nudgeX, physY, out nudgeAbsX, out nudgeAbsY);
                        var nudge = new NativeMethods.INPUT[1];
                        nudge[0].type = NativeMethods.INPUT_MOUSE;
                        nudge[0].U.mi.dx = nudgeAbsX;
                        nudge[0].U.mi.dy = nudgeAbsY;
                        nudge[0].U.mi.dwFlags = NativeMethods.MOUSEEVENTF_MOVE | absFlags;
                        if (!TrySendInputWithUipiCheck(nudge, physX, physY, out uipiBlocked) && uipiBlocked)
                        {
                            return false;
                        }
                        Thread.Sleep(6);
                    }
                    else
                    {
                        const int ApproachSteps = 3;
                        for (int s = 1; s < ApproachSteps; s++)
                        {
                            double t = (double)s / (double)ApproachSteps;
                            int stepPhysX = (int)Math.Round(curPt.X + dx * t);
                            int stepPhysY = (int)Math.Round(curPt.Y + dy * t);
                            int stepAbsX;
                            int stepAbsY;
                            PhysicalToAbsoluteVirtualCoords(stepPhysX, stepPhysY, out stepAbsX, out stepAbsY);
                            var stepMove = new NativeMethods.INPUT[1];
                            stepMove[0].type = NativeMethods.INPUT_MOUSE;
                            stepMove[0].U.mi.dx = stepAbsX;
                            stepMove[0].U.mi.dy = stepAbsY;
                            stepMove[0].U.mi.dwFlags = NativeMethods.MOUSEEVENTF_MOVE | absFlags;
                            if (!TrySendInputWithUipiCheck(stepMove, physX, physY, out uipiBlocked) && uipiBlocked)
                            {
                                return false;
                            }
                            Thread.Sleep(6);
                        }
                    }
                }
            }

            var finalMove = new NativeMethods.INPUT[1];
            finalMove[0].type = NativeMethods.INPUT_MOUSE;
            finalMove[0].U.mi.dx = absX;
            finalMove[0].U.mi.dy = absY;
            finalMove[0].U.mi.dwFlags = NativeMethods.MOUSEEVENTF_MOVE | absFlags;
            if (!TrySendInputWithUipiCheck(finalMove, physX, physY, out uipiBlocked) && uipiBlocked)
            {
                return false;
            }
            return true;
        }

        public static string HoverAt(double x1000, double y1000)
        {
            double cx = SanitizeNormCoord(x1000);
            double cy = SanitizeNormCoord(y1000);

            int physX;
            int physY;
            ToPhysicalCoords(cx, cy, out physX, out physY);

            if (IsPointUipiBlocked(physX, physY))
            {
                return UipiBlockedMessage;
            }

            bool uipiBlocked;
            if (!MoveCursorSmoothToPhysical(physX, physY, true, out uipiBlocked) && uipiBlocked)
            {
                return UipiBlockedMessage;
            }

            Thread.Sleep(35);
            return string.Format(CultureInfo.InvariantCulture, "hovered ({0:0},{1:0})", cx, cy);
        }

        internal static bool IsElectronOrChromiumProcessName(string procName)
        {
            if (string.IsNullOrWhiteSpace(procName)) return false;
            string p = procName.Trim().ToLowerInvariant();
            int slash = p.LastIndexOf('\\');
            int fslash = p.LastIndexOf('/');
            int sep = slash > fslash ? slash : fslash;
            if (sep >= 0 && sep + 1 < p.Length)
            {
                p = p.Substring(sep + 1).Trim();
            }
            if (p.EndsWith(".exe", StringComparison.Ordinal))
            {
                p = p.Substring(0, p.Length - 4).Trim();
            }
            if (p.Length == 0) return false;

            if (ElectronOrChromiumExactNames.Contains(p))
            {
                return true;
            }

            if (p.StartsWith("antigravity", StringComparison.Ordinal) ||
                p.StartsWith("chrome", StringComparison.Ordinal) ||
                p.StartsWith("chromium", StringComparison.Ordinal) ||
                p.StartsWith("opera", StringComparison.Ordinal) ||
                p.StartsWith("msedge", StringComparison.Ordinal) ||
                p.StartsWith("electron", StringComparison.Ordinal) ||
                p.StartsWith("discord", StringComparison.Ordinal) ||
                p.StartsWith("slack", StringComparison.Ordinal) ||
                p.StartsWith("telegram", StringComparison.Ordinal) ||
                p.StartsWith("spotify", StringComparison.Ordinal) ||
                p.StartsWith("cursor", StringComparison.Ordinal) ||
                p.StartsWith("windsurf", StringComparison.Ordinal) ||
                p.StartsWith("notion", StringComparison.Ordinal) ||
                p.StartsWith("yandex", StringComparison.Ordinal) ||
                p.StartsWith("code ", StringComparison.Ordinal) ||
                p.StartsWith("code-", StringComparison.Ordinal) ||
                p.StartsWith("code_", StringComparison.Ordinal) ||
                p.StartsWith("t3 ", StringComparison.Ordinal) ||
                p.StartsWith("t3-", StringComparison.Ordinal) ||
                p.StartsWith("t3_", StringComparison.Ordinal) ||
                p.IndexOf("t3 code", StringComparison.Ordinal) >= 0 ||
                p.IndexOf("electron", StringComparison.Ordinal) >= 0 ||
                p.IndexOf("chromium", StringComparison.Ordinal) >= 0)
            {
                return true;
            }

            return false;
        }

        private static bool ShouldAutoFocusWindowBeforeClick(IntPtr rootHwnd, IntPtr fgHwnd)
        {
            if (rootHwnd == IntPtr.Zero || rootHwnd == fgHwnd) return false;
            if (!NativeMethods.IsWindow(rootHwnd) || !NativeMethods.IsWindowVisible(rootHwnd)) return false;
            if (IsOwnProcessWindow(rootHwnd)) return false;
            if (NativeMethods.IsWindowHung(rootHwnd)) return false;

            try
            {
                // Do not steal focus onto a dropdown/popup owned by the already-active foreground window
                if (fgHwnd != IntPtr.Zero && NativeMethods.GetWindow(rootHwnd, NativeMethods.GW_OWNER) == fgHwnd)
                {
                    return false;
                }

                long exStyle = NativeMethods.GetWindowExStyle(rootHwnd).ToInt64();
                if ((exStyle & (long)NativeMethods.WS_EX_NOACTIVATE) != 0L) return false;
                if ((exStyle & (long)NativeMethods.WS_EX_TOOLWINDOW) != 0L) return false;
            }
            catch
            {
                return false;
            }

            string title = GetWindowTitleSafe(rootHwnd);
            if (IsIgnoredWindowTitle(title)) return false;

            return true;
        }

        private static bool TryFocusRootWindowFast(IntPtr rootHwnd)
        {
            if (rootHwnd == IntPtr.Zero || !NativeMethods.IsWindow(rootHwnd)) return false;
            if (NativeMethods.GetForegroundWindow() == rootHwnd) return true;
            if (NativeMethods.IsWindowHung(rootHwnd)) return false;

            var sw = Stopwatch.StartNew();
            try
            {
                NativeMethods.TryAllowSetForegroundWindow(NativeMethods.ASFW_ANY);
                NativeMethods.BringWindowToTop(rootHwnd);
                bool sfw = NativeMethods.SetForegroundWindow(rootHwnd);

                if (!sfw && NativeMethods.GetForegroundWindow() != rootHwnd)
                {
                    IntPtr fgNow = NativeMethods.GetForegroundWindow();
                    uint curTid = NativeMethods.GetCurrentThreadId();
                    uint fgTid = 0u;
                    if (fgNow != IntPtr.Zero && !NativeMethods.IsWindowHung(fgNow))
                    {
                        uint fgPid;
                        fgTid = NativeMethods.GetWindowThreadProcessId(fgNow, out fgPid);
                    }

                    bool attachedFg = false;
                    try
                    {
                        if (fgTid != 0u && fgTid != curTid)
                        {
                            attachedFg = NativeMethods.AttachThreadInput(curTid, fgTid, true);
                        }
                        NativeMethods.BringWindowToTop(rootHwnd);
                        sfw = NativeMethods.SetForegroundWindow(rootHwnd);
                    }
                    finally
                    {
                        if (attachedFg)
                        {
                            try { NativeMethods.AttachThreadInput(curTid, fgTid, false); } catch { }
                        }
                    }
                }

                if (!sfw && NativeMethods.GetForegroundWindow() != rootHwnd && !IsForegroundUipiBlocked())
                {
                    NativeMethods.ActivateWithAltBypass(rootHwnd);
                }

                while (sw.ElapsedMilliseconds < 45)
                {
                    if (NativeMethods.GetForegroundWindow() == rootHwnd)
                    {
                        long rem = 45 - sw.ElapsedMilliseconds;
                        if (rem >= 10)
                        {
                            Thread.Sleep(10);
                        }
                        return true;
                    }
                    Thread.Sleep(5);
                }

                return NativeMethods.GetForegroundWindow() == rootHwnd;
            }
            catch
            {
                return false;
            }
        }

        public static string Click(double x1000, double y1000, string button, bool doubleClick)
        {
            return Click(x1000, y1000, button, doubleClick, 0);
        }

        public static string Click(double x1000, double y1000, string button, bool doubleClick, int hoverBeforeClickMs)
        {
            double cx = SanitizeNormCoord(x1000);
            double cy = SanitizeNormCoord(y1000);

            int physX;
            int physY;
            ToPhysicalCoords(cx, cy, out physX, out physY);

            // Detect UIPI on inactive elevated windows under target point BEFORE sending input
            if (IsPointUipiBlocked(physX, physY))
            {
                return UipiBlockedMessage;
            }

            int absX;
            int absY;
            PhysicalToAbsoluteVirtualCoords(physX, physY, out absX, out absY);

            string btn = (button ?? "left").Trim().ToLowerInvariant();
            uint downFlag = NativeMethods.MOUSEEVENTF_LEFTDOWN;
            uint upFlag = NativeMethods.MOUSEEVENTF_LEFTUP;
            if (btn == "right")
            {
                downFlag = NativeMethods.MOUSEEVENTF_RIGHTDOWN;
                upFlag = NativeMethods.MOUSEEVENTF_RIGHTUP;
            }
            else if (btn == "middle")
            {
                downFlag = NativeMethods.MOUSEEVENTF_MIDDLEDOWN;
                upFlag = NativeMethods.MOUSEEVENTF_MIDDLEUP;
            }

            IntPtr rootHwnd = NativeMethods.GetRootWindowAtPoint(physX, physY);
            string targetProc = rootHwnd != IntPtr.Zero ? GetProcessNameSafe(rootHwnd) : "";
            bool isElectronOrChromium = IsElectronOrChromiumProcessName(targetProc);

            // v12: Fast auto-focus unfocused top-level window before left-click so Click #1 activates UI instead of WM_MOUSEACTIVATE
            bool autoFocused = false;
            if (btn == "left")
            {
                IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
                if (ShouldAutoFocusWindowBeforeClick(rootHwnd, fgHwnd))
                {
                    autoFocused = TryFocusRootWindowFast(rootHwnd);
                    TrayLogger.Log(
                        "CLICK_AUTO_FOCUS proc=" + (string.IsNullOrEmpty(targetProc) ? "?" : targetProc) +
                        " ok=" + autoFocused);
                }
            }

            uint absFlags = NativeMethods.MOUSEEVENTF_ABSOLUTE | NativeMethods.MOUSEEVENTF_VIRTUALDESK;

            // v12: Automatically apply 25ms hover-settle on Chromium/Electron windows when hoverBeforeClickMs <= 0
            int effectiveHoverMs = hoverBeforeClickMs > 0
                ? Math.Min(hoverBeforeClickMs, 350)
                : (isElectronOrChromium ? 25 : 0);

            bool uipiBlocked;
            if (!MoveCursorSmoothToPhysical(physX, physY, effectiveHoverMs > 0, out uipiBlocked) && uipiBlocked)
            {
                return UipiBlockedMessage;
            }
            Thread.Sleep(effectiveHoverMs > 0 ? effectiveHoverMs : 25);

            int clicks = doubleClick ? 2 : 1;
            for (int i = 0; i < clicks; i++)
            {
                var clk = new NativeMethods.INPUT[2];
                clk[0].type = NativeMethods.INPUT_MOUSE;
                clk[0].U.mi.dx = absX;
                clk[0].U.mi.dy = absY;
                clk[0].U.mi.dwFlags = downFlag | absFlags;
                clk[1].type = NativeMethods.INPUT_MOUSE;
                clk[1].U.mi.dx = absX;
                clk[1].U.mi.dy = absY;
                clk[1].U.mi.dwFlags = upFlag | absFlags;
                if (!TrySendInputWithUipiCheck(clk, physX, physY, out uipiBlocked) && uipiBlocked)
                {
                    return UipiBlockedMessage;
                }
                if (doubleClick && i == 0) Thread.Sleep(40);
            }

            return string.Format(
                CultureInfo.InvariantCulture,
                "clicked ({0:0},{1:0}) {2}{3}{4}{5}",
                cx,
                cy,
                btn,
                doubleClick ? " double" : "",
                effectiveHoverMs > 0 ? (" hover=" + effectiveHoverMs + "ms") : "",
                autoFocused ? " autofocus=1" : "");
        }

        public static string Drag(double x1, double y1, double x2, double y2)
        {
            double cx1 = Math.Max(0.0, Math.Min(1000.0, x1));
            double cy1 = Math.Max(0.0, Math.Min(1000.0, y1));
            double cx2 = Math.Max(0.0, Math.Min(1000.0, x2));
            double cy2 = Math.Max(0.0, Math.Min(1000.0, y2));

            int physX1;
            int physY1;
            int physX2;
            int physY2;
            ToPhysicalCoords(cx1, cy1, out physX1, out physY1);
            ToPhysicalCoords(cx2, cy2, out physX2, out physY2);

            if (IsPointUipiBlocked(physX1, physY1) || IsPointUipiBlocked(physX2, physY2))
            {
                return UipiBlockedMessage;
            }

            int startX;
            int startY;
            int endX;
            int endY;
            PhysicalToAbsoluteVirtualCoords(physX1, physY1, out startX, out startY);
            PhysicalToAbsoluteVirtualCoords(physX2, physY2, out endX, out endY);

            uint absFlags = NativeMethods.MOUSEEVENTF_ABSOLUTE | NativeMethods.MOUSEEVENTF_VIRTUALDESK;
            bool uipiBlocked;

            // Move to start position
            var moveStart = new NativeMethods.INPUT[1];
            moveStart[0].type = NativeMethods.INPUT_MOUSE;
            moveStart[0].U.mi.dx = startX;
            moveStart[0].U.mi.dy = startY;
            moveStart[0].U.mi.dwFlags = NativeMethods.MOUSEEVENTF_MOVE | absFlags;
            if (!TrySendInputWithUipiCheck(moveStart, physX1, physY1, out uipiBlocked) && uipiBlocked)
            {
                return UipiBlockedMessage;
            }
            Thread.Sleep(20);

            // Press left button down
            var down = new NativeMethods.INPUT[1];
            down[0].type = NativeMethods.INPUT_MOUSE;
            down[0].U.mi.dx = startX;
            down[0].U.mi.dy = startY;
            down[0].U.mi.dwFlags = NativeMethods.MOUSEEVENTF_LEFTDOWN | absFlags;
            if (!TrySendInputWithUipiCheck(down, physX1, physY1, out uipiBlocked) && uipiBlocked)
            {
                return UipiBlockedMessage;
            }
            Thread.Sleep(25);

            // Smooth 8-step interpolation
            const int Steps = 8;
            for (int i = 1; i <= Steps; i++)
            {
                double t = (double)i / (double)Steps;
                int curX = (int)Math.Round(startX + (endX - startX) * t);
                int curY = (int)Math.Round(startY + (endY - startY) * t);

                var stepMove = new NativeMethods.INPUT[1];
                stepMove[0].type = NativeMethods.INPUT_MOUSE;
                stepMove[0].U.mi.dx = curX;
                stepMove[0].U.mi.dy = curY;
                stepMove[0].U.mi.dwFlags = NativeMethods.MOUSEEVENTF_MOVE | absFlags;
                if (!TrySendInputWithUipiCheck(stepMove, physX2, physY2, out uipiBlocked) && uipiBlocked)
                {
                    var emergencyUp = new NativeMethods.INPUT[1];
                    emergencyUp[0].type = NativeMethods.INPUT_MOUSE;
                    emergencyUp[0].U.mi.dx = curX;
                    emergencyUp[0].U.mi.dy = curY;
                    emergencyUp[0].U.mi.dwFlags = NativeMethods.MOUSEEVENTF_LEFTUP | absFlags;
                    NativeMethods.SendInput(1, emergencyUp, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
                    return UipiBlockedMessage;
                }
                Thread.Sleep(16);
            }

            Thread.Sleep(20);

            // Release left button at destination
            var up = new NativeMethods.INPUT[1];
            up[0].type = NativeMethods.INPUT_MOUSE;
            up[0].U.mi.dx = endX;
            up[0].U.mi.dy = endY;
            up[0].U.mi.dwFlags = NativeMethods.MOUSEEVENTF_LEFTUP | absFlags;
            if (!TrySendInputWithUipiCheck(up, physX2, physY2, out uipiBlocked) && uipiBlocked)
            {
                return UipiBlockedMessage;
            }

            return string.Format("dragged ({0:0},{1:0})->({2:0},{3:0})", cx1, cy1, cx2, cy2);
        }

        public static void AdjustScrollTargetForContentPane(IntPtr fgHwnd, ref double x1000, ref double y1000)
        {
            try
            {
                if (double.IsNaN(x1000) || double.IsInfinity(x1000) ||
                    double.IsNaN(y1000) || double.IsInfinity(y1000))
                {
                    return;
                }
                if (x1000 < 0.0 || x1000 > 1000.0 || y1000 < 0.0 || y1000 > 1000.0)
                {
                    return;
                }

                // Keep top/bottom bar coordinates untouched; only adjust middle vertical band
                if (y1000 < 300.0 || y1000 > 700.0)
                {
                    return;
                }

                IntPtr targetHwnd = fgHwnd;
                if (targetHwnd == IntPtr.Zero)
                {
                    targetHwnd = GetEffectiveExternalForegroundHwnd();
                }
                if (targetHwnd == IntPtr.Zero || !NativeMethods.IsWindow(targetHwnd) || IsOwnProcessWindow(targetHwnd))
                {
                    return;
                }
                if (!NativeMethods.IsWindowVisible(targetHwnd) || NativeMethods.IsIconic(targetHwnd))
                {
                    return;
                }

                string proc = GetProcessNameSafe(targetHwnd).Trim().ToLowerInvariant();
                if (proc.EndsWith(".exe", StringComparison.Ordinal))
                {
                    proc = proc.Substring(0, proc.Length - 4);
                }
                if (!SplitPaneContentApps.Contains(proc))
                {
                    return;
                }

                NativeMethods.RECT winRect;
                if (!NativeMethods.GetWindowRect(targetHwnd, out winRect))
                {
                    return;
                }
                int winW = winRect.Right - winRect.Left;
                int winH = winRect.Bottom - winRect.Top;
                if (winW < 850 || winH < 400)
                {
                    return;
                }

                int physX;
                int physY;
                ToPhysicalCoords(x1000, y1000, out physX, out physY);

                bool outsideWindow = (physX < winRect.Left || physX >= winRect.Right ||
                                      physY < winRect.Top || physY >= winRect.Bottom);
                double relX = (double)(physX - winRect.Left) / (double)winW;

                // Keep callers that already target the right-half content pane cleanly intact inside the window
                if (!outsideWindow && relX >= 0.38 && relX <= 0.92)
                {
                    return;
                }

                // Nudge when point is outside the foreground window, inside the left sidebar band, or on far-right chrome
                bool inLeftSidebarBand = (relX >= 0.0 && relX < 0.38);
                bool inRightChromeEdge = (relX > 0.92 && relX <= 1.0);
                if (!outsideWindow && !inLeftSidebarBand && !inRightChromeEdge)
                {
                    return;
                }

                int contentLeft = winRect.Left;
                int contentTop = winRect.Top;
                int contentW = winW;
                int contentH = winH;

                NativeMethods.RECT clientRect;
                if (GetClientRect(targetHwnd, out clientRect) &&
                    (clientRect.Right - clientRect.Left) >= 400 &&
                    (clientRect.Bottom - clientRect.Top) >= 200)
                {
                    NativeMethods.POINT tl = new NativeMethods.POINT();
                    tl.X = clientRect.Left;
                    tl.Y = clientRect.Top;
                    if (ClientToScreen(targetHwnd, ref tl))
                    {
                        contentLeft = tl.X;
                        contentTop = tl.Y;
                        contentW = clientRect.Right - clientRect.Left;
                        contentH = clientRect.Bottom - clientRect.Top;
                    }
                }

                int targetPhysX = contentLeft + (int)Math.Round(contentW * 0.62);
                int targetPhysY = physY;
                int minClientY = contentTop + 40;
                int maxClientY = contentTop + contentH - 40;
                if (minClientY < maxClientY && (targetPhysY < minClientY || targetPhysY > maxClientY))
                {
                    targetPhysY = contentTop + contentH / 2;
                }

                double newX1000;
                double newY1000;
                FromPhysicalCoords(targetPhysX, targetPhysY, out newX1000, out newY1000);
                if (Math.Abs(newX1000 - x1000) > 8.0 || Math.Abs(newY1000 - y1000) > 8.0)
                {
                    double origX = x1000;
                    double origY = y1000;
                    x1000 = newX1000;
                    y1000 = newY1000;
                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "SCROLL_PANE_ADJUST proc={0} from=({1:0},{2:0}) to=({3:0},{4:0}) relX={5:0.00} winW={6}",
                        proc, origX, origY, x1000, y1000, relX, winW));
                }
            }
            catch { }
        }

        public static void MoveCursorForScrollBaseline(double x1000, double y1000)
        {
            try
            {
                if (double.IsNaN(x1000) || double.IsInfinity(x1000) ||
                    double.IsNaN(y1000) || double.IsInfinity(y1000))
                {
                    return;
                }

                double cx = Math.Max(0.0, Math.Min(1000.0, x1000));
                double cy = Math.Max(0.0, Math.Min(1000.0, y1000));

                int physX;
                int physY;
                ToPhysicalCoords(cx, cy, out physX, out physY);

                // Keep cursor snapping 100% consistent with ScrollSmoothInternal
                SnapPointIntoForegroundClientIfOutside(ref physX, ref physY);

                if (IsPointUipiBlocked(physX, physY))
                {
                    return;
                }

                NativeMethods.POINT curPt;
                if (NativeMethods.GetCursorPos(out curPt))
                {
                    int dx = curPt.X - physX;
                    int dy = curPt.Y - physY;
                    if (dx >= -8 && dx <= 8 && dy >= -8 && dy <= 8)
                    {
                        return;
                    }
                }

                int absX;
                int absY;
                PhysicalToAbsoluteVirtualCoords(physX, physY, out absX, out absY);

                uint absFlags = NativeMethods.MOUSEEVENTF_ABSOLUTE | NativeMethods.MOUSEEVENTF_VIRTUALDESK;
                var move = new NativeMethods.INPUT[1];
                move[0].type = NativeMethods.INPUT_MOUSE;
                move[0].U.mi.dx = absX;
                move[0].U.mi.dy = absY;
                move[0].U.mi.dwFlags = NativeMethods.MOUSEEVENTF_MOVE | absFlags;

                bool uipiBlocked;
                if (TrySendInputWithUipiCheck(move, physX, physY, out uipiBlocked) && !uipiBlocked)
                {
                    // Allow Electron/Chromium hover highlights to settle before caller captures beforeThumb
                    Thread.Sleep(35);
                }
            }
            catch { }
        }

        public static string Scroll(double x1000, double y1000, int delta)
        {
            return ScrollSmoothInternal(x1000, y1000, delta, 0, false, false, CancellationToken.None);
        }

        public static string ScrollSmooth(double x1000, double y1000, int delta, int durationMs, CancellationToken cancel)
        {
            return ScrollSmoothInternal(x1000, y1000, delta, durationMs, false, true, cancel);
        }

        public static string ScrollSmooth(double x1000, double y1000, int delta, int durationMs, bool horizontal, CancellationToken cancel)
        {
            return ScrollSmoothInternal(x1000, y1000, delta, durationMs, horizontal, false, cancel);
        }

        private static string ScrollSmoothInternal(
            double x1000,
            double y1000,
            int delta,
            int durationMs,
            bool horizontal,
            bool preserveExactDuration,
            CancellationToken cancel)
        {
            if (cancel.IsCancellationRequested) return "scroll_cancelled";

            double cx = Math.Max(0.0, Math.Min(1000.0, x1000));
            double cy = Math.Max(0.0, Math.Min(1000.0, y1000));

            int physX;
            int physY;
            ToPhysicalCoords(cx, cy, out physX, out physY);

            // If target point lies outside the active foreground window, snap to its client-area center
            SnapPointIntoForegroundClientIfOutside(ref physX, ref physY);

            if (IsPointUipiBlocked(physX, physY))
            {
                return UipiBlockedMessage;
            }

            int absX;
            int absY;
            PhysicalToAbsoluteVirtualCoords(physX, physY, out absX, out absY);

            uint absFlags = NativeMethods.MOUSEEVENTF_ABSOLUTE | NativeMethods.MOUSEEVENTF_VIRTUALDESK;
            bool uipiBlocked;

            // Avoid redundant cursor move + hover sleep when pointer is already at scroll target
            NativeMethods.POINT curPt;
            bool needMove = true;
            if (NativeMethods.GetCursorPos(out curPt))
            {
                int dx = curPt.X - physX;
                int dy = curPt.Y - physY;
                if (dx >= -8 && dx <= 8 && dy >= -8 && dy <= 8)
                {
                    needMove = false;
                }
            }

            if (needMove)
            {
                var move = new NativeMethods.INPUT[1];
                move[0].type = NativeMethods.INPUT_MOUSE;
                move[0].U.mi.dx = absX;
                move[0].U.mi.dy = absY;
                move[0].U.mi.dwFlags = NativeMethods.MOUSEEVENTF_MOVE | absFlags;
                if (!TrySendInputWithUipiCheck(move, physX, physY, out uipiBlocked) && uipiBlocked)
                {
                    return UipiBlockedMessage;
                }

                if (SleepCancellable(10, cancel))
                {
                    return "scroll_cancelled";
                }
            }

            if (delta == 0)
            {
                return horizontal ? "scrolled horizontal delta=0" : "scrolled delta=0";
            }

            if (delta > 100) delta = 100;
            else if (delta < -100) delta = -100;

            uint wheelFlag = horizontal ? MouseEventfHWheel : NativeMethods.MOUSEEVENTF_WHEEL;
            int sign = delta > 0 ? 1 : -1;
            int absDelta = Math.Abs(delta);
            int totalWheelUnits = delta * 120;

            var wheel = new NativeMethods.INPUT[1];
            wheel[0].type = NativeMethods.INPUT_MOUSE;
            wheel[0].U.mi.dwFlags = wheelFlag;

            // Instant mode: split |delta| into discrete +/-120 notches with crisp minimal pause
            if (durationMs <= 0)
            {
                int singleNotch = sign * 120;
                for (int i = 0; i < absDelta; i++)
                {
                    if (cancel.IsCancellationRequested)
                    {
                        return "scroll_cancelled";
                    }
                    wheel[0].U.mi.mouseData = unchecked((uint)singleNotch);
                    if (!TrySendInputWithUipiCheck(wheel, physX, physY, out uipiBlocked) && uipiBlocked)
                    {
                        return UipiBlockedMessage;
                    }
                    if (i + 1 < absDelta)
                    {
                        if (SleepCancellable(4, cancel))
                        {
                            return "scroll_cancelled";
                        }
                    }
                }
                return horizontal ? ("scrolled horizontal delta=" + delta) : ("scrolled delta=" + delta);
            }

            // Smooth discrete-notch mode: every notch has magnitude strictly in [60, 120] (NEVER < 60!)
            // Keep default <=450ms fast-path scrolls crisp (<=120ms) while supporting silky continuous scrolls up to 8000ms
            int rawDur = durationMs > 8000 ? 8000 : durationMs;
            int dur = (!preserveExactDuration && rawDur <= 450) ? Math.Min(rawDur, 120) : rawDur;
            int totalAbsUnits = absDelta * 120;
            int minNotches = Math.Max(1, (totalAbsUnits + 119) / 120);
            int maxNotches = Math.Max(1, totalAbsUnits / 60);

            // 24ms frame target (~41.7Hz, inside 16-32ms silky window) with Bresenham remainder spread
            const double TargetFrameMs = 24.0;
            int desiredNotches = Math.Max(1, (int)Math.Round((double)dur / TargetFrameMs) + 1);
            if (dur >= 100 && maxNotches >= 2 && desiredNotches < 2)
            {
                desiredNotches = 2;
            }
            int notches = Math.Max(minNotches, Math.Min(maxNotches, desiredNotches));

            int baseMag = totalAbsUnits / notches;
            int remainder = totalAbsUnits % notches;
            int remAcc = 0;
            int emittedUnits = 0;

            var sw = Stopwatch.StartNew();
            for (int i = 0; i < notches; i++)
            {
                if (cancel.IsCancellationRequested)
                {
                    sw.Stop();
                    return string.Format(
                        "scroll_cancelled delta={0} emitted={1}/{2} elapsed={3}ms",
                        delta, emittedUnits, totalWheelUnits, sw.ElapsedMilliseconds);
                }

                int mag = baseMag;
                remAcc += remainder;
                if (remAcc >= notches)
                {
                    mag++;
                    remAcc -= notches;
                }
                int stepUnits = sign * mag;

                wheel[0].U.mi.mouseData = unchecked((uint)stepUnits);
                if (!TrySendInputWithUipiCheck(wheel, physX, physY, out uipiBlocked) && uipiBlocked)
                {
                    sw.Stop();
                    return UipiBlockedMessage;
                }
                emittedUnits += stepUnits;

                if (i + 1 < notches)
                {
                    double targetMs = (double)dur * (double)(i + 1) / (double)(notches - 1);
                    if (WaitUntilElapsedMsCancellable(sw, targetMs, cancel))
                    {
                        sw.Stop();
                        return string.Format(
                            "scroll_cancelled delta={0} emitted={1}/{2} elapsed={3}ms",
                            delta, emittedUnits, totalWheelUnits, sw.ElapsedMilliseconds);
                    }
                }
            }
            sw.Stop();

            return string.Format(
                "scrolled{0} delta={1} duration={2}ms steps={3} elapsed={4}ms",
                horizontal ? " horizontal" : "", delta, dur, notches, sw.ElapsedMilliseconds);
        }

        private static bool WaitUntilElapsedMsCancellable(Stopwatch sw, double targetMs, CancellationToken cancel)
        {
            if (cancel.IsCancellationRequested) return true;
            double freqMs = (double)Stopwatch.Frequency / 1000.0;
            if (freqMs <= 0.0) freqMs = 1.0;

            while (true)
            {
                if (cancel.IsCancellationRequested) return true;
                double elapsedMs = (double)sw.ElapsedTicks / freqMs;
                double remainingMs = targetMs - elapsedMs;
                if (remainingMs <= 0.0) return false;

                if (remainingMs > 2.5)
                {
                    int sleepMs = (int)Math.Floor(remainingMs - 2.0);
                    if (sleepMs < 1) sleepMs = 1;
                    if (SleepCancellable(sleepMs, cancel)) return true;
                }
                else if (remainingMs > 1.0)
                {
                    Thread.Yield();
                }
                else
                {
                    Thread.SpinWait(64);
                }
            }
        }

        private static void SnapPointIntoForegroundClientIfOutside(ref int physX, ref int physY)
        {
            try
            {
                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero || IsOwnProcessWindow(fg)) return;
                if (!NativeMethods.IsWindowVisible(fg) || NativeMethods.IsIconic(fg)) return;

                string title = GetWindowTitleSafe(fg);
                if (IsIgnoredWindowTitle(title)) return;

                NativeMethods.RECT fgRect;
                if (!NativeMethods.GetWindowRect(fg, out fgRect)) return;
                int fw = fgRect.Right - fgRect.Left;
                int fh = fgRect.Bottom - fgRect.Top;
                if (fw < 40 || fh < 40) return;

                if (physX >= fgRect.Left && physX < fgRect.Right && physY >= fgRect.Top && physY < fgRect.Bottom)
                {
                    return;
                }

                NativeMethods.RECT clientRect;
                if (GetClientRect(fg, out clientRect) &&
                    (clientRect.Right - clientRect.Left) >= 20 &&
                    (clientRect.Bottom - clientRect.Top) >= 20)
                {
                    NativeMethods.POINT pt = new NativeMethods.POINT();
                    pt.X = clientRect.Left + (clientRect.Right - clientRect.Left) / 2;
                    pt.Y = clientRect.Top + (clientRect.Bottom - clientRect.Top) / 2;
                    if (ClientToScreen(fg, ref pt))
                    {
                        physX = pt.X;
                        physY = pt.Y;
                        return;
                    }
                }

                physX = fgRect.Left + fw / 2;
                physY = fgRect.Top + fh / 2;
            }
            catch { }
        }

        private static bool SleepCancellable(int ms, CancellationToken cancel)
        {
            if (cancel.IsCancellationRequested) return true;
            if (ms <= 0) return false;
            if (cancel.CanBeCanceled)
            {
                try
                {
                    if (cancel.WaitHandle.WaitOne(ms)) return true;
                }
                catch (ObjectDisposedException)
                {
                    return true;
                }
                return cancel.IsCancellationRequested;
            }
            Thread.Sleep(ms);
            return false;
        }

        // ==================== Per-HWND Working Scroll-Pane Coordinate Cache (v10) ====================

        private sealed class ScrollAnchorEntry
        {
            public double X1000;
            public double Y1000;
            public long StoredTicks;
            public long LastUsedSeq;
        }

        private const int ScrollAnchorCacheMaxEntries = 64;
        private const double ScrollAnchorCacheTtlSeconds = 120.0;
        private static readonly object ScrollAnchorCacheLock = new object();
        private static readonly Dictionary<string, ScrollAnchorEntry> ScrollAnchorCache =
            new Dictionary<string, ScrollAnchorEntry>(StringComparer.Ordinal);
        private static long _scrollAnchorUseSeq = 0L;

        private static string BuildScrollAnchorKey(IntPtr hwnd, string procName)
        {
            string normProc = (procName ?? "").Trim().ToLowerInvariant();
            if (normProc.EndsWith(".exe", StringComparison.Ordinal))
            {
                normProc = normProc.Substring(0, normProc.Length - 4);
            }
            return hwnd.ToInt64().ToString(CultureInfo.InvariantCulture) + "|" + normProc;
        }

        private static bool IsScrollAnchorExpired(long storedTicks, long nowTicks)
        {
            long freq = Stopwatch.Frequency;
            if (freq <= 0L) return false;
            long delta = nowTicks - storedTicks;
            if (delta < 0L) return true;
            double ageSec = (double)delta / (double)freq;
            return ageSec > ScrollAnchorCacheTtlSeconds;
        }

        public static void RememberWorkingScrollAnchor(IntPtr hwnd, string procName, double x1000, double y1000)
        {
            if (hwnd == IntPtr.Zero) return;
            if (double.IsNaN(x1000) || double.IsInfinity(x1000) ||
                double.IsNaN(y1000) || double.IsInfinity(y1000))
            {
                return;
            }

            double cx = Math.Max(0.0, Math.Min(1000.0, x1000));
            double cy = Math.Max(0.0, Math.Min(1000.0, y1000));
            string key = BuildScrollAnchorKey(hwnd, procName);
            long nowTicks = Stopwatch.GetTimestamp();

            lock (ScrollAnchorCacheLock)
            {
                List<string> expiredKeys = null;
                foreach (KeyValuePair<string, ScrollAnchorEntry> kv in ScrollAnchorCache)
                {
                    if (kv.Value == null || IsScrollAnchorExpired(kv.Value.StoredTicks, nowTicks))
                    {
                        if (expiredKeys == null) expiredKeys = new List<string>();
                        expiredKeys.Add(kv.Key);
                    }
                }
                if (expiredKeys != null)
                {
                    for (int i = 0; i < expiredKeys.Count; i++)
                    {
                        ScrollAnchorCache.Remove(expiredKeys[i]);
                    }
                }

                ScrollAnchorEntry existing;
                if (ScrollAnchorCache.TryGetValue(key, out existing) && existing != null)
                {
                    existing.X1000 = cx;
                    existing.Y1000 = cy;
                    existing.StoredTicks = nowTicks;
                    existing.LastUsedSeq = ++_scrollAnchorUseSeq;
                    return;
                }

                if (ScrollAnchorCache.Count >= ScrollAnchorCacheMaxEntries)
                {
                    string lruKey = null;
                    long minSeq = long.MaxValue;
                    foreach (KeyValuePair<string, ScrollAnchorEntry> kv in ScrollAnchorCache)
                    {
                        long seq = (kv.Value != null) ? kv.Value.LastUsedSeq : 0L;
                        if (lruKey == null || seq < minSeq)
                        {
                            minSeq = seq;
                            lruKey = kv.Key;
                        }
                    }
                    if (lruKey != null)
                    {
                        ScrollAnchorCache.Remove(lruKey);
                    }
                }

                ScrollAnchorEntry entry = new ScrollAnchorEntry();
                entry.X1000 = cx;
                entry.Y1000 = cy;
                entry.StoredTicks = nowTicks;
                entry.LastUsedSeq = ++_scrollAnchorUseSeq;
                ScrollAnchorCache[key] = entry;
            }
        }

        public static bool TryGetWorkingScrollAnchor(IntPtr hwnd, string procName, out double x1000, out double y1000)
        {
            x1000 = 0.0;
            y1000 = 0.0;
            if (hwnd == IntPtr.Zero) return false;

            string key = BuildScrollAnchorKey(hwnd, procName);
            long nowTicks = Stopwatch.GetTimestamp();

            lock (ScrollAnchorCacheLock)
            {
                ScrollAnchorEntry entry;
                if (!ScrollAnchorCache.TryGetValue(key, out entry) || entry == null)
                {
                    return false;
                }

                if (IsScrollAnchorExpired(entry.StoredTicks, nowTicks))
                {
                    ScrollAnchorCache.Remove(key);
                    return false;
                }

                entry.LastUsedSeq = ++_scrollAnchorUseSeq;
                x1000 = entry.X1000;
                y1000 = entry.Y1000;
                return true;
            }
        }

        public static void ClearWorkingScrollAnchors()
        {
            lock (ScrollAnchorCacheLock)
            {
                ScrollAnchorCache.Clear();
            }
        }

        // ==================== Continuous Voice-Steerable Reading Scroll (v10) ====================

        private struct ReadingScrollControlState
        {
            public bool ScrollDown;
            public float SpeedMultiplier;
            public bool Paused;
            public bool StopRequested;
        }

        private sealed class UiaScrollPercentHolder
        {
            public double Percent;
            public UiaScrollPercentHolder()
            {
                Percent = -1.0;
            }
        }

        private sealed class ReadingEdgeProbeResult
        {
            public int Generation;
            public byte[] CurThumb;
            public double CurUiaPct;
            public bool Moved;
            public int ShiftRows;
            public double Mad0;
            public bool FgChanged;
        }

        private sealed class ReadingAsyncProbeSlot
        {
            public int InFlight; // Interlocked-only single-flight guard per session
            public volatile ReadingEdgeProbeResult Result;
        }

        private sealed class UiaBreakerEntry
        {
            public int ConsecutiveTimeouts;
            public long OpenUntilTicks;
            public long LastUpdatedTicks;
        }

        private const float ReadingMinSpeedMult = 0.45f;
        private const float ReadingMaxSpeedMult = 2.20f;
        private const int ReadingFrameMs = 24; // ~41.7 Hz silky glide control loop (resolves 11..28 Hz sub-detents)
        private const long ReadingVisualProbeIntervalMs = 1200L;
        private const int UiaBreakerTimeoutThreshold = 2;
        private const double UiaBreakerTtlSeconds = 120.0;
        private const int UiaBreakerMaxEntries = 64;

        private static readonly object ReadingScrollStateLock = new object();
        private static int _readingScrollActiveFlag = 0; // Interlocked-only (never volatile -> zero CS0420)
        private static int _uiaScrollProbeInFlight = 0;  // Interlocked single-flight guard (max 1 concurrent UIA FromPoint)
        private static readonly object UiaBreakerLock = new object();
        private static readonly Dictionary<long, UiaBreakerEntry> UiaScrollBreakerByHwnd =
            new Dictionary<long, UiaBreakerEntry>();
        private static ReadingScrollControlState _liveReadingState = CreateDefaultReadingState(true);
        private static volatile bool _liveReadingStopRequested = false;
        private static volatile bool _liveReadingPaused = false;
        private static volatile bool _liveReadingDown = true;
        private static volatile float _liveReadingSpeedMult = 1.0f;
        private static volatile int _liveReadingControlSeq = 0;

        public static bool IsReadingScrollActive
        {
            get { return Interlocked.CompareExchange(ref _readingScrollActiveFlag, 0, 0) != 0; }
        }

        private static ReadingScrollControlState CreateDefaultReadingState(bool scrollDown)
        {
            ReadingScrollControlState s = new ReadingScrollControlState();
            s.ScrollDown = scrollDown;
            s.SpeedMultiplier = 1.0f;
            s.Paused = false;
            s.StopRequested = false;
            return s;
        }

        private static string NormalizeReadingSpeedPreset(string speedPreset)
        {
            string s = (speedPreset ?? "").Trim().ToLowerInvariant();
            if (s == "slow" || s == "медленно" || s == "тихо" || s == "low") return "slow";
            if (s == "fast" || s == "быстро" || s == "high") return "fast";
            return "medium";
        }

        private static float ClampReadingMult(float v)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) return 1.0f;
            if (v < ReadingMinSpeedMult) return ReadingMinSpeedMult;
            if (v > ReadingMaxSpeedMult) return ReadingMaxSpeedMult;
            return v;
        }

        private static string NormalizeReadingControlAction(string action)
        {
            string a = (action ?? "").Trim().ToLowerInvariant();
            if (a == "slower" || a == "slow" || a == "медленнее" || a == "помедленнее" || a == "тише") return "slower";
            if (a == "faster" || a == "fast" || a == "быстрее" || a == "побыстрее" || a == "ускорь") return "faster";
            if (a == "pause" || a == "пауза" || a == "подожди") return "pause";
            if (a == "resume" || a == "continue" || a == "продолжай" || a == "дальше") return "resume";
            if (a == "reverse_up" || a == "up" || a == "вверх") return "reverse_up";
            if (a == "reverse_down" || a == "down" || a == "вниз") return "reverse_down";
            if (a == "stop" || a == "стоп" || a == "стой" || a == "хватит") return "stop";
            return "";
        }

        private static bool ApplyReadingScrollAction(
            ref ReadingScrollControlState state,
            string rawAction,
            out string normAction,
            out string transitionTag)
        {
            normAction = NormalizeReadingControlAction(rawAction);
            transitionTag = "";
            if (normAction.Length == 0) return false;

            if (normAction == "slower")
            {
                state.SpeedMultiplier = ClampReadingMult(state.SpeedMultiplier * 0.75f);
                transitionTag = string.Format(CultureInfo.InvariantCulture, "slower:{0:0.00}", state.SpeedMultiplier);
                return true;
            }
            if (normAction == "faster")
            {
                state.SpeedMultiplier = ClampReadingMult(state.SpeedMultiplier * 1.34f);
                transitionTag = string.Format(CultureInfo.InvariantCulture, "faster:{0:0.00}", state.SpeedMultiplier);
                return true;
            }
            if (normAction == "pause")
            {
                state.Paused = true;
                transitionTag = "pause:true";
                return true;
            }
            if (normAction == "resume")
            {
                state.Paused = false;
                transitionTag = "resume:false";
                return true;
            }
            if (normAction == "reverse_up")
            {
                state.ScrollDown = false;
                state.Paused = false;
                transitionTag = "reverse_up:up";
                return true;
            }
            if (normAction == "reverse_down")
            {
                state.ScrollDown = true;
                state.Paused = false;
                transitionTag = "reverse_down:down";
                return true;
            }
            if (normAction == "stop")
            {
                state.StopRequested = true;
                transitionTag = "stop:true";
                return true;
            }
            return false;
        }

        public static string ControlReadingScroll(string action)
        {
            if (!IsReadingScrollActive)
            {
                return "reading_scroll_inactive";
            }

            string normAction;
            string tag;
            bool applied;
            float multAfter;
            bool downAfter;
            bool pausedAfter;
            bool stopAfter;

            lock (ReadingScrollStateLock)
            {
                applied = ApplyReadingScrollAction(ref _liveReadingState, action, out normAction, out tag);
                if (applied)
                {
                    _liveReadingSpeedMult = _liveReadingState.SpeedMultiplier;
                    _liveReadingDown = _liveReadingState.ScrollDown;
                    _liveReadingPaused = _liveReadingState.Paused;
                    _liveReadingStopRequested = _liveReadingState.StopRequested;
                    _liveReadingControlSeq = _liveReadingControlSeq + 1;
                }
                multAfter = _liveReadingState.SpeedMultiplier;
                downAfter = _liveReadingState.ScrollDown;
                pausedAfter = _liveReadingState.Paused;
                stopAfter = _liveReadingState.StopRequested;
            }

            if (!applied)
            {
                return "reading_scroll: unknown_action";
            }

            TrayLogger.Log(string.Format(
                CultureInfo.InvariantCulture,
                "READING_SCROLL_CONTROL action={0} dir={1} mult={2:0.00} paused={3} stop={4}",
                normAction,
                downAfter ? "down" : "up",
                multAfter,
                pausedAfter ? "true" : "false",
                stopAfter ? "true" : "false"));

            return "reading_scroll: " + tag;
        }

        internal static string SimulateReadingScrollControlStateForTest(string[] actions)
        {
            ReadingScrollControlState sim = CreateDefaultReadingState(true);
            StringBuilder trace = new StringBuilder();
            int appliedSteps = 0;

            if (actions != null)
            {
                for (int i = 0; i < actions.Length; i++)
                {
                    string norm;
                    string tag;
                    if (ApplyReadingScrollAction(ref sim, actions[i], out norm, out tag))
                    {
                        if (trace.Length > 0) trace.Append('|');
                        trace.Append(tag);
                        appliedSteps++;
                    }
                }
            }

            return string.Format(
                CultureInfo.InvariantCulture,
                "dir={0} mult={1:0.00} paused={2} stopped={3} steps={4} trace={5}",
                sim.ScrollDown ? "down" : "up",
                sim.SpeedMultiplier,
                sim.Paused ? "true" : "false",
                sim.StopRequested ? "true" : "false",
                appliedSteps,
                trace.ToString());
        }

        public static string RunReadingScroll(
            double x1000,
            double y1000,
            bool scrollDown,
            string speedPreset,
            bool untilEnd,
            int maxDurationSec,
            Action<string, string, bool> hudCallback,
            CancellationToken cancel,
            out bool reachedEnd,
            out int pagesMoved,
            out long elapsedMs)
        {
            reachedEnd = false;
            pagesMoved = 0;
            elapsedMs = 0L;

            if (cancel.IsCancellationRequested)
            {
                return "reading_scroll_cancelled";
            }

            int clampedSec = maxDurationSec;
            if (clampedSec < 3) clampedSec = 3;
            else if (clampedSec > 45) clampedSec = 45;
            long maxDurMs = (long)clampedSec * 1000L;
            long hardWallCapMs = maxDurMs + 15000L;
            string preset = NormalizeReadingSpeedPreset(speedPreset);

            // Ensure single active reading scroll instance; stop any lingering prior session gracefully
            bool acquired = (Interlocked.CompareExchange(ref _readingScrollActiveFlag, 1, 0) == 0);
            if (!acquired)
            {
                _liveReadingStopRequested = true;
                _liveReadingControlSeq = _liveReadingControlSeq + 1;
                int waited = 0;
                while (waited < 400)
                {
                    if (SleepCancellable(20, cancel))
                    {
                        return "reading_scroll_cancelled";
                    }
                    waited += 20;
                    if (Interlocked.CompareExchange(ref _readingScrollActiveFlag, 1, 0) == 0)
                    {
                        acquired = true;
                        break;
                    }
                }
                if (!acquired)
                {
                    return "reading_scroll_busy";
                }
            }

            Stopwatch totalSw = Stopwatch.StartNew();
            try
            {
                lock (ReadingScrollStateLock)
                {
                    _liveReadingState = CreateDefaultReadingState(scrollDown);
                    _liveReadingDown = scrollDown;
                    _liveReadingSpeedMult = 1.0f;
                    _liveReadingPaused = false;
                    _liveReadingStopRequested = false;
                    _liveReadingControlSeq = _liveReadingControlSeq + 1;
                }

                IntPtr fgHwnd = GetEffectiveExternalForegroundHwnd();
                if (fgHwnd == IntPtr.Zero)
                {
                    IntPtr rawFg = NativeMethods.GetForegroundWindow();
                    if (rawFg != IntPtr.Zero && !IsOwnProcessWindow(rawFg))
                    {
                        fgHwnd = rawFg;
                    }
                }
                string fgProc = GetProcessNameSafe(fgHwnd);

                // Build ordered deduplicated candidate list (cached anchor first when generic/unset, then fallback panes)
                List<double> candXs = new List<double>();
                List<double> candYs = new List<double>();

                bool hasCallerCoord = !double.IsNaN(x1000) && !double.IsInfinity(x1000) &&
                                      !double.IsNaN(y1000) && !double.IsInfinity(y1000) &&
                                      x1000 > 0.0 && y1000 > 0.0 &&
                                      x1000 <= 1000.0 && y1000 <= 1000.0;
                bool callerIsGenericCenter = !hasCallerCoord ||
                    (Math.Abs(x1000 - 500.0) <= 120.0 && Math.Abs(y1000 - 500.0) <= 100.0);

                double cachedX;
                double cachedY;
                bool hasCached = TryGetWorkingScrollAnchor(fgHwnd, fgProc, out cachedX, out cachedY);

                if (hasCached && callerIsGenericCenter)
                {
                    AddUniqueReadingAnchor(candXs, candYs, cachedX, cachedY);
                }
                if (hasCallerCoord)
                {
                    AddUniqueReadingAnchor(candXs, candYs, x1000, y1000);
                }
                if (hasCached && !callerIsGenericCenter)
                {
                    AddUniqueReadingAnchor(candXs, candYs, cachedX, cachedY);
                }
                AddUniqueReadingAnchor(candXs, candYs, 600.0, 500.0);
                AddUniqueReadingAnchor(candXs, candYs, 760.0, 520.0);
                AddUniqueReadingAnchor(candXs, candYs, 380.0, 520.0);
                AddUniqueReadingAnchor(candXs, candYs, 500.0, 500.0);

                bool curDown = _liveReadingDown;
                float curMult = _liveReadingSpeedMult;
                bool curPaused = _liveReadingPaused;
                int lastControlSeq = _liveReadingControlSeq;

                NotifyReadingHud(hudCallback, curDown, preset, curMult, curPaused);

                double activeX = candXs[0];
                double activeY = candYs[0];
                bool anchorFound = false;
                byte[] probeBaseThumb = null;
                double probeBaseUiaPct = -1.0;
                int totalShiftRows = 0;
                bool uipiHit = false;
                string stopReason = "";

                // Phase 1: Auto-discover working scroll pane smoothly
                for (int cIdx = 0; cIdx < candXs.Count; cIdx++)
                {
                    if (cancel.IsCancellationRequested)
                    {
                        stopReason = "cancelled";
                        break;
                    }
                    if (_liveReadingStopRequested)
                    {
                        stopReason = "stopped";
                        break;
                    }
                    if (totalSw.ElapsedMilliseconds >= maxDurMs)
                    {
                        stopReason = "timeout";
                        break;
                    }

                    curDown = _liveReadingDown;
                    curMult = _liveReadingSpeedMult;
                    curPaused = _liveReadingPaused;
                    if (_liveReadingControlSeq != lastControlSeq)
                    {
                        lastControlSeq = _liveReadingControlSeq;
                        NotifyReadingHud(hudCallback, curDown, preset, curMult, curPaused);
                    }

                    while (curPaused && !cancel.IsCancellationRequested && !_liveReadingStopRequested && totalSw.ElapsedMilliseconds < hardWallCapMs)
                    {
                        if (SleepCancellable(ReadingFrameMs, cancel))
                        {
                            stopReason = "cancelled";
                            break;
                        }
                        if (_liveReadingControlSeq != lastControlSeq)
                        {
                            lastControlSeq = _liveReadingControlSeq;
                            curDown = _liveReadingDown;
                            curMult = ClampReadingMult(_liveReadingSpeedMult);
                            curPaused = _liveReadingPaused;
                            NotifyReadingHud(hudCallback, curDown, preset, curMult, curPaused);
                        }
                    }
                    if (!string.IsNullOrEmpty(stopReason) || cancel.IsCancellationRequested || _liveReadingStopRequested)
                    {
                        if (string.IsNullOrEmpty(stopReason))
                        {
                            stopReason = cancel.IsCancellationRequested ? "cancelled" : "stopped";
                        }
                        break;
                    }

                    double cx = candXs[cIdx];
                    double cy = candYs[cIdx];
                    byte[] afterProbeThumb;
                    double afterProbeUia;
                    int probeShiftRows;
                    double probeMad0;
                    bool probeMoved;
                    string probeAbortReason;

                    probeMoved = ExecuteReadingDiscoveryProbe(
                        fgHwnd,
                        cx,
                        cy,
                        curDown,
                        cancel,
                        out afterProbeThumb,
                        out afterProbeUia,
                        out probeShiftRows,
                        out probeMad0,
                        out uipiHit,
                        out probeAbortReason);

                    if (uipiHit)
                    {
                        elapsedMs = totalSw.ElapsedMilliseconds;
                        return UipiBlockedMessage;
                    }
                    if (!string.IsNullOrEmpty(probeAbortReason))
                    {
                        stopReason = probeAbortReason;
                        break;
                    }

                    if (probeMoved)
                    {
                        activeX = cx;
                        activeY = cy;
                        anchorFound = true;
                        probeBaseThumb = afterProbeThumb;
                        probeBaseUiaPct = afterProbeUia;
                        totalShiftRows += Math.Max(2, probeShiftRows);
                        pagesMoved = Math.Max(1, (int)Math.Round((double)totalShiftRows / 28.0));
                        RememberWorkingScrollAnchor(fgHwnd, fgProc, activeX, activeY);
                        TrayLogger.Log(string.Format(
                            CultureInfo.InvariantCulture,
                            "READING_SCROLL_ANCHOR_LOCKED proc={0} xy=({1:0},{2:0}) idx={3} shiftRows={4} mad={5:0.00} uia={6:0.0}",
                            fgProc, activeX, activeY, cIdx, probeShiftRows, probeMad0, afterProbeUia));
                        break;
                    }

                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "READING_SCROLL_PROBE_MISS proc={0} xy=({1:0},{2:0}) idx={3} mad={4:0.00} uia={5:0.0}",
                        fgProc, cx, cy, cIdx, probeMad0, afterProbeUia));
                }

                // If all candidates returned 0 shift on probe #1, run a 2nd confirmation probe on primary anchor
                // so reachedEnd=true is declared ONLY after 2 consecutive confirmed zero-translation probes!
                if (!anchorFound && string.IsNullOrEmpty(stopReason))
                {
                    if (!cancel.IsCancellationRequested && !_liveReadingStopRequested && totalSw.ElapsedMilliseconds < maxDurMs)
                    {
                        curDown = _liveReadingDown;
                        byte[] confirmThumb;
                        double confirmUia;
                        int confirmShiftRows;
                        double confirmMad0;
                        string confirmAbort;
                        bool confirmMoved = ExecuteReadingDiscoveryProbe(
                            fgHwnd,
                            candXs[0],
                            candYs[0],
                            curDown,
                            cancel,
                            out confirmThumb,
                            out confirmUia,
                            out confirmShiftRows,
                            out confirmMad0,
                            out uipiHit,
                            out confirmAbort);

                        if (uipiHit)
                        {
                            elapsedMs = totalSw.ElapsedMilliseconds;
                            return UipiBlockedMessage;
                        }
                        if (!string.IsNullOrEmpty(confirmAbort))
                        {
                            stopReason = confirmAbort;
                        }
                        else if (confirmMoved)
                        {
                            activeX = candXs[0];
                            activeY = candYs[0];
                            anchorFound = true;
                            probeBaseThumb = confirmThumb;
                            probeBaseUiaPct = confirmUia;
                            totalShiftRows += Math.Max(2, confirmShiftRows);
                            pagesMoved = Math.Max(1, (int)Math.Round((double)totalShiftRows / 28.0));
                            RememberWorkingScrollAnchor(fgHwnd, fgProc, activeX, activeY);
                        }
                        else
                        {
                            reachedEnd = true;
                            stopReason = "reached_end";
                            TrayLogger.Log(string.Format(
                                CultureInfo.InvariantCulture,
                                "READING_SCROLL_EDGE_CONFIRMED proc={0} xy=({1:0},{2:0}) probes=2 mad={3:0.00} uia={4:0.0}",
                                fgProc, candXs[0], candYs[0], confirmMad0, confirmUia));
                        }
                    }
                    else if (cancel.IsCancellationRequested)
                    {
                        stopReason = "cancelled";
                    }
                    else if (_liveReadingStopRequested)
                    {
                        stopReason = "stopped";
                    }
                    else
                    {
                        stopReason = "timeout";
                    }
                }

                // Phase 2: Silky 35 Hz continuous reading glide with ~1.2s visual + UIA edge verification
                if (anchorFound && string.IsNullOrEmpty(stopReason))
                {
                    double baseUnitsPerSec;
                    int baseStepUnits;
                    GetReadingSpeedParams(preset, out baseUnitsPerSec, out baseStepUnits);

                    int activePhysX;
                    int activePhysY;
                    ToPhysicalCoords(activeX, activeY, out activePhysX, out activePhysY);
                    SnapPointIntoForegroundClientIfOutside(ref activePhysX, ref activePhysY);

                    var wheelInput = new NativeMethods.INPUT[1];
                    wheelInput[0].type = NativeMethods.INPUT_MOUSE;
                    wheelInput[0].U.mi.dwFlags = NativeMethods.MOUSEEVENTF_WHEEL;

                    int consecutiveZeroProbes = 0;
                    long activeScrollMs = 0L;
                    long lastProbeActiveMs = 0L;
                    long prevTickMs = totalSw.ElapsedMilliseconds;
                    double accumUnits = 0.0;
                    bool lastObservedDown = curDown;
                    bool lastObservedPaused = curPaused;
                    int probeGeneration = 0;
                    ReadingAsyncProbeSlot probeSlot = new ReadingAsyncProbeSlot();

                    if (probeBaseThumb == null)
                    {
                        probeBaseThumb = CaptureReadingScrollThumb64x48();
                        probeBaseUiaPct = -1.0;
                    }

                    while (activeScrollMs < maxDurMs && totalSw.ElapsedMilliseconds < hardWallCapMs)
                    {
                        if (cancel.IsCancellationRequested)
                        {
                            stopReason = "cancelled";
                            break;
                        }
                        if (_liveReadingStopRequested)
                        {
                            stopReason = "stopped";
                            break;
                        }

                        long nowMs = totalSw.ElapsedMilliseconds;
                        long frameDtMs = nowMs - prevTickMs;
                        if (frameDtMs < 0L) frameDtMs = 0L;
                        prevTickMs = nowMs;

                        int seqNow = _liveReadingControlSeq;
                        if (seqNow != lastControlSeq)
                        {
                            lastControlSeq = seqNow;
                            curDown = _liveReadingDown;
                            curMult = ClampReadingMult(_liveReadingSpeedMult);
                            curPaused = _liveReadingPaused;

                            if (curDown != lastObservedDown)
                            {
                                lastObservedDown = curDown;
                                consecutiveZeroProbes = 0;
                                accumUnits = 0.0;
                                probeGeneration++;
                                probeSlot.Result = null;
                                probeBaseThumb = CaptureReadingScrollThumb64x48();
                                probeBaseUiaPct = -1.0;
                                lastProbeActiveMs = activeScrollMs;
                            }
                            if (curPaused != lastObservedPaused)
                            {
                                lastObservedPaused = curPaused;
                                if (!curPaused)
                                {
                                    accumUnits = 0.0;
                                    probeGeneration++;
                                    probeSlot.Result = null;
                                    probeBaseThumb = CaptureReadingScrollThumb64x48();
                                    probeBaseUiaPct = -1.0;
                                    lastProbeActiveMs = activeScrollMs;
                                }
                            }
                            NotifyReadingHud(hudCallback, curDown, preset, curMult, curPaused);
                        }

                        if (curPaused)
                        {
                            if (SleepCancellable(ReadingFrameMs, cancel))
                            {
                                stopReason = "cancelled";
                                break;
                            }
                            continue;
                        }

                        // Consume completed async 1.2s edge-probe result without stalling wheel ticks
                        ReadingEdgeProbeResult completedProbe = probeSlot.Result;
                        if (completedProbe != null)
                        {
                            probeSlot.Result = null;
                            if (completedProbe.Generation == probeGeneration)
                            {
                                if (completedProbe.FgChanged)
                                {
                                    stopReason = "fg_changed";
                                    break;
                                }

                                probeBaseThumb = completedProbe.CurThumb;
                                probeBaseUiaPct = completedProbe.CurUiaPct;

                                if (completedProbe.Moved)
                                {
                                    consecutiveZeroProbes = 0;
                                    totalShiftRows += Math.Max(2, completedProbe.ShiftRows);
                                    pagesMoved = Math.Max(1, (int)Math.Round((double)totalShiftRows / 28.0));
                                    RememberWorkingScrollAnchor(fgHwnd, fgProc, activeX, activeY);

                                    if (!untilEnd && pagesMoved >= 2 && activeScrollMs >= 3000L)
                                    {
                                        stopReason = "completed";
                                        break;
                                    }
                                }
                                else
                                {
                                    consecutiveZeroProbes++;
                                    TrayLogger.Log(string.Format(
                                        CultureInfo.InvariantCulture,
                                        "READING_SCROLL_ZERO_PROBE count={0} proc={1} xy=({2:0},{3:0}) dir={4} mad={5:0.00} uia={6:0.0}",
                                        consecutiveZeroProbes,
                                        fgProc,
                                        activeX,
                                        activeY,
                                        curDown ? "down" : "up",
                                        completedProbe.Mad0,
                                        completedProbe.CurUiaPct));

                                    if (consecutiveZeroProbes >= 2)
                                    {
                                        reachedEnd = true;
                                        stopReason = "reached_end";
                                        break;
                                    }
                                }
                            }
                        }

                        // Clamp single-frame dt so scheduling jitter never creates a jump burst
                        double dtSec = Math.Min(0.08, (double)frameDtMs / 1000.0);
                        activeScrollMs += Math.Min(80L, frameDtMs);

                        double effectiveUnitsPerSec = baseUnitsPerSec * (double)curMult;
                        int stepUnits = ComputeReadingStepUnitsFromBase(baseStepUnits, curMult);

                        accumUnits += effectiveUnitsPerSec * dtSec;
                        if (accumUnits > (double)(stepUnits * 2))
                        {
                            accumUnits = (double)(stepUnits * 2);
                        }

                        if (accumUnits >= (double)stepUnits)
                        {
                            int signedUnits = curDown ? -stepUnits : stepUnits;
                            wheelInput[0].U.mi.mouseData = unchecked((uint)signedUnits);
                            bool uipiBlocked;
                            if (!TrySendInputWithUipiCheck(wheelInput, activePhysX, activePhysY, out uipiBlocked) && uipiBlocked)
                            {
                                elapsedMs = totalSw.ElapsedMilliseconds;
                                return UipiBlockedMessage;
                            }
                            accumUnits -= (double)stepUnits;
                        }

                        // Launch async visual + UIA edge probe (~1.2s) on background worker (zero main-loop stall!)
                        if ((activeScrollMs - lastProbeActiveMs) >= ReadingVisualProbeIntervalMs &&
                            Interlocked.CompareExchange(ref probeSlot.InFlight, 1, 0) == 0)
                        {
                            lastProbeActiveMs = activeScrollMs;
                            int snapGen = probeGeneration;
                            byte[] snapBaseThumb = probeBaseThumb;
                            double snapBaseUia = probeBaseUiaPct;
                            bool snapDown = curDown;
                            double snapX = activeX;
                            double snapY = activeY;
                            IntPtr snapFg = fgHwnd;

                            bool queued = false;
                            try
                            {
                                queued = ThreadPool.QueueUserWorkItem(delegate(object state)
                                {
                                    ReadingEdgeProbeResult res = new ReadingEdgeProbeResult();
                                    res.Generation = snapGen;
                                    res.CurThumb = snapBaseThumb;
                                    res.CurUiaPct = snapBaseUia;
                                    try
                                    {
                                        if (snapFg != IntPtr.Zero)
                                        {
                                            IntPtr fgNow = NativeMethods.GetForegroundWindow();
                                            if (fgNow != IntPtr.Zero && fgNow != snapFg && !IsOwnProcessWindow(fgNow))
                                            {
                                                res.FgChanged = true;
                                                probeSlot.Result = res;
                                                return;
                                            }
                                        }

                                        byte[] curThumb = CaptureReadingScrollThumb64x48();
                                        double curUiaPct = TryGetScrollPercentFast(snapFg, snapX, snapY);
                                        int shiftRows;
                                        double probeMad0;
                                        bool moved = VerifyReadingScrollMoved(
                                            snapBaseThumb,
                                            curThumb,
                                            snapDown,
                                            snapX,
                                            snapBaseUia,
                                            curUiaPct,
                                            out shiftRows,
                                            out probeMad0);

                                        res.CurThumb = curThumb;
                                        res.CurUiaPct = curUiaPct;
                                        res.Moved = moved;
                                        res.ShiftRows = shiftRows;
                                        res.Mad0 = probeMad0;
                                        probeSlot.Result = res;
                                    }
                                    catch
                                    {
                                        // Treat transient capture error cleanly without falsely tripping edge
                                        res.Moved = true;
                                        res.ShiftRows = 2;
                                        probeSlot.Result = res;
                                    }
                                    finally
                                    {
                                        Interlocked.Exchange(ref probeSlot.InFlight, 0);
                                    }
                                });
                            }
                            catch
                            {
                                queued = false;
                            }
                            if (!queued)
                            {
                                Interlocked.Exchange(ref probeSlot.InFlight, 0);
                            }
                        }

                        long afterFrameMs = totalSw.ElapsedMilliseconds;
                        int sleepMs = ReadingFrameMs - (int)(afterFrameMs - nowMs);
                        if (sleepMs < 4) sleepMs = 4;
                        else if (sleepMs > ReadingFrameMs) sleepMs = ReadingFrameMs;
                        if (SleepCancellable(sleepMs, cancel))
                        {
                            stopReason = "cancelled";
                            break;
                        }
                    }

                    if (string.IsNullOrEmpty(stopReason))
                    {
                        stopReason = untilEnd ? "timeout" : "completed";
                    }
                }

                if (string.IsNullOrEmpty(stopReason))
                {
                    stopReason = "completed";
                }

                elapsedMs = totalSw.ElapsedMilliseconds;
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "reading_scroll_{0}: dir={1} speed={2} mult={3:0.00} reached_end={4} pages_moved={5} elapsed_ms={6} anchor=({7:0},{8:0})",
                    stopReason,
                    _liveReadingDown ? "down" : "up",
                    preset,
                    _liveReadingSpeedMult,
                    reachedEnd ? "true" : "false",
                    pagesMoved,
                    elapsedMs,
                    activeX,
                    activeY);
            }
            finally
            {
                totalSw.Stop();
                elapsedMs = totalSw.ElapsedMilliseconds;
                Interlocked.Exchange(ref _readingScrollActiveFlag, 0);
            }
        }

        private static void GetReadingSpeedParams(string preset, out double baseUnitsPerSec, out int baseStepUnits)
        {
            // High-resolution Win11 sub-detent smooth wheel cadence (11..18 Hz at 1.0x):
            // "slow"   ~110 px/s -> 132 u/s (12u @ 11 Hz)
            // "medium" ~185 px/s -> 224 u/s (16u @ 14 Hz)
            // "fast"   ~300 px/s -> 360 u/s (20u @ 18 Hz)
            if (preset == "slow")
            {
                baseUnitsPerSec = 132.0;
                baseStepUnits = 12;
            }
            else if (preset == "fast")
            {
                baseUnitsPerSec = 360.0;
                baseStepUnits = 20;
            }
            else
            {
                baseUnitsPerSec = 224.0;
                baseStepUnits = 16;
            }
        }

        internal static int ComputeReadingStepUnits(string speedPreset, float speedMult)
        {
            double unusedUnitsPerSec;
            int baseStepUnits;
            GetReadingSpeedParams(NormalizeReadingSpeedPreset(speedPreset), out unusedUnitsPerSec, out baseStepUnits);
            return ComputeReadingStepUnitsFromBase(baseStepUnits, speedMult);
        }

        private static int ComputeReadingStepUnitsFromBase(int baseStepUnits, float speedMult)
        {
            float mult = ClampReadingMult(speedMult);
            int stepUnits = (int)Math.Round((double)baseStepUnits * Math.Sqrt((double)mult));
            if (stepUnits < 8) stepUnits = 8;
            else if (stepUnits > 28) stepUnits = 28;
            return stepUnits;
        }

        private static void NotifyReadingHud(
            Action<string, string, bool> hudCallback,
            bool scrollDown,
            string preset,
            float mult,
            bool paused)
        {
            if (hudCallback == null) return;
            try
            {
                string statusText = paused
                    ? "Пауза прокрутки"
                    : (scrollDown ? "Плавно листаю вниз" : "Плавно листаю вверх");
                string baseLabel = (preset == "slow")
                    ? "Медленно"
                    : ((preset == "fast") ? "Быстро" : "Средне");
                string speedLabel = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} · {1:0.0}\u00D7",
                    baseLabel,
                    mult);
                hudCallback(statusText, speedLabel, paused);
            }
            catch { }
        }

        private static void AddUniqueReadingAnchor(List<double> xs, List<double> ys, double x1000, double y1000)
        {
            double cx = Math.Max(0.0, Math.Min(1000.0, x1000));
            double cy = Math.Max(0.0, Math.Min(1000.0, y1000));
            for (int i = 0; i < xs.Count; i++)
            {
                if (Math.Abs(xs[i] - cx) <= 28.0 && Math.Abs(ys[i] - cy) <= 28.0)
                {
                    return;
                }
            }
            xs.Add(cx);
            ys.Add(cy);
        }

        private static bool ExecuteReadingDiscoveryProbe(
            IntPtr fgHwnd,
            double x1000,
            double y1000,
            bool scrollDown,
            CancellationToken cancel,
            out byte[] afterThumb,
            out double afterUiaPct,
            out int shiftRows,
            out double mad0,
            out bool uipiBlocked,
            out string abortReason)
        {
            afterThumb = null;
            afterUiaPct = -1.0;
            shiftRows = 0;
            mad0 = 0.0;
            uipiBlocked = false;
            abortReason = "";

            int physX;
            int physY;
            ToPhysicalCoords(x1000, y1000, out physX, out physY);
            SnapPointIntoForegroundClientIfOutside(ref physX, ref physY);

            if (IsPointUipiBlocked(physX, physY))
            {
                uipiBlocked = true;
                return false;
            }

            MoveCursorForScrollBaseline(x1000, y1000);
            if (SleepCancellable(80, cancel))
            {
                abortReason = "cancelled";
                return false;
            }
            if (_liveReadingStopRequested)
            {
                abortReason = "stopped";
                return false;
            }

            byte[] beforeThumb = CaptureReadingScrollThumb64x48();
            double beforeUiaPct = TryGetScrollPercentFast(fgHwnd, x1000, y1000);

            // Smooth high-res sub-detent discovery glide: 12 fine ticks of 20u (~240u ~= 200px over ~288ms)
            int tickUnits = scrollDown ? -20 : 20;
            var wheel = new NativeMethods.INPUT[1];
            wheel[0].type = NativeMethods.INPUT_MOUSE;
            wheel[0].U.mi.dwFlags = NativeMethods.MOUSEEVENTF_WHEEL;
            wheel[0].U.mi.mouseData = unchecked((uint)tickUnits);

            for (int i = 0; i < 12; i++)
            {
                if (cancel.IsCancellationRequested)
                {
                    abortReason = "cancelled";
                    return false;
                }
                if (_liveReadingStopRequested)
                {
                    abortReason = "stopped";
                    return false;
                }
                if (!TrySendInputWithUipiCheck(wheel, physX, physY, out uipiBlocked) && uipiBlocked)
                {
                    return false;
                }
                if (i < 11)
                {
                    if (SleepCancellable(24, cancel))
                    {
                        abortReason = "cancelled";
                        return false;
                    }
                }
            }

            if (SleepCancellable(40, cancel))
            {
                abortReason = "cancelled";
                return false;
            }

            afterThumb = CaptureReadingScrollThumb64x48();
            afterUiaPct = TryGetScrollPercentFast(fgHwnd, x1000, y1000);

            return VerifyReadingScrollMoved(
                beforeThumb,
                afterThumb,
                scrollDown,
                x1000,
                beforeUiaPct,
                afterUiaPct,
                out shiftRows,
                out mad0);
        }

        private static byte[] CaptureReadingScrollThumb64x48()
        {
            try
            {
                return ScreenAndUia.CaptureFastGrayThumb64x48Only();
            }
            catch
            {
                return null;
            }
        }

        private static bool IsUiaScrollBreakerOpen(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            long key = hwnd.ToInt64();
            long nowTicks = Stopwatch.GetTimestamp();
            long freq = Stopwatch.Frequency;
            long ttlTicks = (freq > 0L) ? (long)(UiaBreakerTtlSeconds * (double)freq) : 0L;

            lock (UiaBreakerLock)
            {
                UiaBreakerEntry entry;
                if (!UiaScrollBreakerByHwnd.TryGetValue(key, out entry) || entry == null)
                {
                    return false;
                }
                if (entry.OpenUntilTicks > 0L)
                {
                    if (nowTicks < entry.OpenUntilTicks)
                    {
                        return true;
                    }
                    UiaScrollBreakerByHwnd.Remove(key);
                    return false;
                }
                if (ttlTicks > 0L && (nowTicks - entry.LastUpdatedTicks) > ttlTicks)
                {
                    UiaScrollBreakerByHwnd.Remove(key);
                }
                return false;
            }
        }

        private static void RecordUiaScrollProbeOutcome(IntPtr hwnd, bool timedOut)
        {
            if (hwnd == IntPtr.Zero) return;
            long key = hwnd.ToInt64();
            long nowTicks = Stopwatch.GetTimestamp();
            long freq = Stopwatch.Frequency;
            long ttlTicks = (freq > 0L) ? (long)(UiaBreakerTtlSeconds * (double)freq) : 0L;

            lock (UiaBreakerLock)
            {
                if (!timedOut)
                {
                    UiaScrollBreakerByHwnd.Remove(key);
                    return;
                }

                if (UiaScrollBreakerByHwnd.Count >= UiaBreakerMaxEntries)
                {
                    List<long> expired = null;
                    foreach (KeyValuePair<long, UiaBreakerEntry> kv in UiaScrollBreakerByHwnd)
                    {
                        UiaBreakerEntry e = kv.Value;
                        bool stale = (e == null) ||
                            (e.OpenUntilTicks > 0L && nowTicks >= e.OpenUntilTicks) ||
                            (e.OpenUntilTicks <= 0L && ttlTicks > 0L && (nowTicks - e.LastUpdatedTicks) > ttlTicks);
                        if (stale)
                        {
                            if (expired == null) expired = new List<long>();
                            expired.Add(kv.Key);
                        }
                    }
                    if (expired != null)
                    {
                        for (int i = 0; i < expired.Count; i++)
                        {
                            UiaScrollBreakerByHwnd.Remove(expired[i]);
                        }
                    }
                    if (UiaScrollBreakerByHwnd.Count >= UiaBreakerMaxEntries)
                    {
                        UiaScrollBreakerByHwnd.Clear();
                    }
                }

                UiaBreakerEntry entry;
                if (!UiaScrollBreakerByHwnd.TryGetValue(key, out entry) || entry == null)
                {
                    entry = new UiaBreakerEntry();
                    UiaScrollBreakerByHwnd[key] = entry;
                }
                entry.ConsecutiveTimeouts++;
                entry.LastUpdatedTicks = nowTicks;
                if (entry.ConsecutiveTimeouts >= UiaBreakerTimeoutThreshold && ttlTicks > 0L)
                {
                    entry.OpenUntilTicks = nowTicks + ttlTicks;
                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "UIA_SCROLL_BREAKER_OPEN hwnd=0x{0:X} timeouts={1} ttl=120s",
                        key,
                        entry.ConsecutiveTimeouts));
                }
            }
        }

        private static double TryGetScrollPercentFast(IntPtr fgHwnd, double x1000, double y1000)
        {
            if (fgHwnd == IntPtr.Zero) return -1.0;
            if (IsUiaScrollBreakerOpen(fgHwnd)) return -1.0;

            // Strict single-flight gate: max 1 UIA FromPoint worker in flight at any time
            if (Interlocked.CompareExchange(ref _uiaScrollProbeInFlight, 1, 0) != 0)
            {
                return -1.0;
            }

            int physX;
            int physY;
            ToPhysicalCoords(x1000, y1000, out physX, out physY);
            SnapPointIntoForegroundClientIfOutside(ref physX, ref physY);

            TwoPartySignalGate gate = new TwoPartySignalGate();
            UiaScrollPercentHolder holder = new UiaScrollPercentHolder();
            bool queued = false;

            try
            {
                queued = ThreadPool.QueueUserWorkItem(delegate(object state)
                {
                    try
                    {
                        System.Windows.Automation.AutomationElement el =
                            System.Windows.Automation.AutomationElement.FromPoint(new System.Windows.Point(physX, physY));
                        System.Windows.Automation.AutomationElement cur = el;
                        for (int depth = 0; depth < 6 && cur != null; depth++)
                        {
                            object patObj;
                            if (cur.TryGetCurrentPattern(System.Windows.Automation.ScrollPattern.Pattern, out patObj))
                            {
                                System.Windows.Automation.ScrollPattern sp = patObj as System.Windows.Automation.ScrollPattern;
                                if (sp != null && sp.Current.VerticallyScrollable)
                                {
                                    double pct = sp.Current.VerticalScrollPercent;
                                    if (!double.IsNaN(pct) && pct >= 0.0 && pct <= 100.0)
                                    {
                                        holder.Percent = pct;
                                        break;
                                    }
                                }
                            }
                            cur = System.Windows.Automation.TreeWalker.ControlViewWalker.GetParent(cur);
                        }
                    }
                    catch { }
                    finally
                    {
                        Interlocked.Exchange(ref _uiaScrollProbeInFlight, 0);
                        gate.SignalAndReleaseWorker();
                    }
                });

                if (!queued)
                {
                    Interlocked.Exchange(ref _uiaScrollProbeInFlight, 0);
                    gate.SignalAndReleaseWorker();
                    return -1.0;
                }

                if (gate.Wait(70))
                {
                    RecordUiaScrollProbeOutcome(fgHwnd, false);
                    return holder.Percent;
                }

                RecordUiaScrollProbeOutcome(fgHwnd, true);
                return -1.0;
            }
            catch
            {
                if (!queued)
                {
                    Interlocked.Exchange(ref _uiaScrollProbeInFlight, 0);
                    gate.SignalAndReleaseWorker();
                }
                return -1.0;
            }
            finally
            {
                gate.ReleaseCaller();
            }
        }

        private static bool VerifyReadingScrollMoved(
            byte[] beforeThumb,
            byte[] afterThumb,
            bool scrollDown,
            double anchorX1000,
            double uiaBeforePct,
            double uiaAfterPct,
            out int shiftRows,
            out double mad0)
        {
            shiftRows = 0;
            mad0 = 0.0;

            // 1. UIA ScrollPattern delta check (positive directional movement even on low-texture pages)
            if (uiaBeforePct >= 0.0 && uiaAfterPct >= 0.0)
            {
                double pctDelta = scrollDown ? (uiaAfterPct - uiaBeforePct) : (uiaBeforePct - uiaAfterPct);
                if (pctDelta >= 0.35)
                {
                    shiftRows = Math.Max(2, (int)Math.Round(pctDelta * 0.5));
                    if (beforeThumb != null && afterThumb != null)
                    {
                        mad0 = ScreenAndUia.ComputeThumbnailMad(beforeThumb, afterThumb);
                    }
                    return true;
                }
            }

            if (beforeThumb == null || afterThumb == null ||
                beforeThumb.Length == 0 || beforeThumb.Length != afterThumb.Length)
            {
                return false;
            }

            // 2. Battle-tested pane-scoped 1D vertical translation check (k=1..12 rows, rejects CSS hover zooms)
            int dirDelta = scrollDown ? -5 : 5;
            double bestShiftMad;
            int bestDy;
            int changedRows;
            if (SkydiveEngine.DidVerticalScrollTranslate(
                beforeThumb,
                afterThumb,
                dirDelta,
                anchorX1000,
                out mad0,
                out bestShiftMad,
                out bestDy,
                out changedRows))
            {
                shiftRows = Math.Max(2, bestDy);
                return true;
            }

            // 3. Extended 1D shift check (k=13..24 rows) for fast / 2.2x reading speeds (~300..550px per 1.2s)
            int extDy;
            if (TryMatchExtendedVerticalShift(beforeThumb, afterThumb, scrollDown, anchorX1000, out extDy))
            {
                shiftRows = extDy;
                return true;
            }

            return false;
        }

        private static bool TryMatchExtendedVerticalShift(
            byte[] beforeThumb,
            byte[] afterThumb,
            bool scrollDown,
            double anchorX1000,
            out int matchedDy)
        {
            matchedDy = 0;
            if (beforeThumb == null || afterThumb == null || beforeThumb.Length != 64 * 48 || afterThumb.Length != 64 * 48)
            {
                return false;
            }

            const int gw = 64;
            const int yTop = 6;
            const int yBot = 42;
            const int fullLeft = 4;
            const int fullRight = 60;

            double clampedX = double.IsNaN(anchorX1000) || double.IsInfinity(anchorX1000)
                ? 500.0
                : Math.Max(0.0, Math.Min(1000.0, anchorX1000));
            int cx = (int)Math.Round((clampedX / 1000.0) * (gw - 1));
            int halfStrip = Math.Max(4, gw / 7);
            int paneLeft = Math.Max(fullLeft, cx - halfStrip);
            int paneRight = Math.Min(fullRight, cx + halfStrip + 1);
            if (paneRight - paneLeft < 6)
            {
                paneLeft = fullLeft;
                paneRight = fullRight;
            }

            int sign = scrollDown ? 1 : -1;
            int paneDy;
            if (TryMatchExtendedBand(beforeThumb, afterThumb, gw, yTop, yBot, paneLeft, paneRight, sign, out paneDy))
            {
                matchedDy = paneDy;
                return true;
            }
            int fullDy;
            if (TryMatchExtendedBand(beforeThumb, afterThumb, gw, yTop, yBot, fullLeft, fullRight, sign, out fullDy))
            {
                matchedDy = fullDy;
                return true;
            }
            return false;
        }

        private static bool TryMatchExtendedBand(
            byte[] beforeThumb,
            byte[] afterThumb,
            int gw,
            int yTop,
            int yBot,
            int xLeft,
            int xRight,
            int sign,
            out int chosenDy)
        {
            chosenDy = 0;
            int bandCols = xRight - xLeft;
            if (bandCols <= 0) return false;

            double bestShiftMad = double.MaxValue;
            double matchedZeroOv = 0.0;
            int bestK = 0;

            for (int k = 13; k <= 24; k++)
            {
                int yStart = (sign > 0) ? yTop : (yTop + k);
                int yEnd = (sign > 0) ? (yBot - k) : yBot;
                int ovRows = yEnd - yStart;
                if (ovRows < 12) break;

                long shiftSum = 0L;
                long zeroSum = 0L;
                long samples = (long)ovRows * (long)bandCols;

                for (int y = yStart; y < yEnd; y++)
                {
                    int bRowShift = (y + (sign * k)) * gw;
                    int aRow = y * gw;
                    for (int x = xLeft; x < xRight; x++)
                    {
                        int ds = (int)beforeThumb[bRowShift + x] - (int)afterThumb[aRow + x];
                        if (ds < 0) ds = -ds;
                        shiftSum += ds;

                        int dz = (int)beforeThumb[aRow + x] - (int)afterThumb[aRow + x];
                        if (dz < 0) dz = -dz;
                        zeroSum += dz;
                    }
                }

                double sMad = (double)shiftSum / (double)samples;
                double zMad = (double)zeroSum / (double)samples;
                if (sMad < bestShiftMad)
                {
                    bestShiftMad = sMad;
                    matchedZeroOv = zMad;
                    bestK = k;
                }
            }

            if (bestK >= 13 &&
                matchedZeroOv >= 0.55 &&
                (matchedZeroOv - bestShiftMad) >= 0.40 &&
                bestShiftMad <= (matchedZeroOv * 0.84))
            {
                chosenDy = bestK;
                return true;
            }
            return false;
        }

        // ==================== SSRF-Proof WebFetch ====================

        public static string WebFetch(string url, CancellationToken cancel)
        {
            if (string.IsNullOrEmpty(url)) return "error: empty url";
            if (cancel.IsCancellationRequested) return "web_fetch_cancelled";

            string cleanUrl = url.Trim();
            if (cleanUrl.Length == 0) return "error: empty url";
            if (cleanUrl.IndexOf("://", StringComparison.Ordinal) < 0)
            {
                cleanUrl = "https://" + cleanUrl;
            }

            Uri currentUri;
            if (!Uri.TryCreate(cleanUrl, UriKind.Absolute, out currentUri) ||
                (currentUri.Scheme != Uri.UriSchemeHttp && currentUri.Scheme != Uri.UriSchemeHttps))
            {
                return "error: invalid url: " + url;
            }

            string unsafeReason;
            if (!SecurityPolicy.IsSafePublicWebUri(currentUri, out unsafeReason))
            {
                return "error: web_fetch_blocked: " + (string.IsNullOrEmpty(unsafeReason) ? "unsafe_uri" : unsafeReason);
            }

            EnsureWebFetchHttpConfig();

            Stopwatch totalSw = Stopwatch.StartNew();

            for (int hop = 0; hop <= WebFetchMaxRedirects; hop++)
            {
                if (cancel.IsCancellationRequested) return "web_fetch_cancelled";

                int remainingMs = WebFetchTimeoutMs - (int)totalSw.ElapsedMilliseconds;
                if (remainingMs <= 0)
                {
                    return "web_fetch_timeout: " + currentUri.Host;
                }

                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(currentUri);
                req.Method = "GET";
                req.Timeout = remainingMs;
                req.ReadWriteTimeout = remainingMs;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                req.UserAgent = "Skydive/7.0 (Windows NT 10.0; Win64; x64)";
                req.Accept = "text/html,application/json,text/plain,*/*;q=0.8";
                req.Headers["Accept-Language"] = "ru-RU,ru;q=0.9,en-US;q=0.8,en;q=0.7";
                // CRITICAL: Manual redirect check on EVERY hop (preserve system proxy!)
                req.AllowAutoRedirect = false;
                req.KeepAlive = true;

                ServicePoint sp = req.ServicePoint;
                if (sp != null)
                {
                    sp.UseNagleAlgorithm = false;
                    sp.Expect100Continue = false;
                }

                int reqDone = 0;
                int timedOut = 0;
                HttpWebRequest localReq = req;
                Uri nextRedirectUri = null;

                using (var hardDeadlineTimer = new Timer(delegate(object state)
                {
                    if (Interlocked.CompareExchange(ref reqDone, 1, 0) == 0)
                    {
                        Interlocked.Exchange(ref timedOut, 1);
                        try { localReq.Abort(); } catch { }
                    }
                }, null, remainingMs, Timeout.Infinite))
                using (CancellationTokenRegistration ctr = cancel.Register(delegate
                {
                    if (Interlocked.CompareExchange(ref reqDone, 1, 0) == 0)
                    {
                        try { localReq.Abort(); } catch { }
                    }
                }))
                {
                    try
                    {
                        using (var resp = (HttpWebResponse)req.GetResponse())
                        {
                            int statusCode = (int)resp.StatusCode;
                            if (statusCode == 301 || statusCode == 302 || statusCode == 303 || statusCode == 307 || statusCode == 308)
                            {
                                string loc = resp.Headers["Location"];
                                if (string.IsNullOrEmpty(loc))
                                {
                                    return "web_fetch_http_error: " + statusCode + " (empty redirect Location)";
                                }
                                if (hop >= WebFetchMaxRedirects)
                                {
                                    return "web_fetch_error: too_many_redirects";
                                }
                                Uri candidate;
                                if (!Uri.TryCreate(currentUri, loc.Trim(), out candidate) ||
                                    (candidate.Scheme != Uri.UriSchemeHttp && candidate.Scheme != Uri.UriSchemeHttps))
                                {
                                    return "error: web_fetch_blocked: invalid_redirect_uri";
                                }
                                string redirReason;
                                if (!SecurityPolicy.IsSafePublicWebUri(candidate, out redirReason))
                                {
                                    return "error: web_fetch_blocked: redirect_" + (string.IsNullOrEmpty(redirReason) ? "unsafe_uri" : redirReason);
                                }
                                nextRedirectUri = candidate;
                            }
                            else
                            {
                                string contentType = resp.ContentType ?? "";
                                Stream respStream = resp.GetResponseStream();
                                if (respStream == null) return "";

                                byte[] rawBytes;
                                using (respStream)
                                using (var ms = new MemoryStream(16384))
                                {
                                    byte[] buf = new byte[8192];
                                    int totalRead = 0;
                                    while (totalRead < WebFetchMaxDownloadBytes)
                                    {
                                        if (cancel.IsCancellationRequested)
                                        {
                                            return "web_fetch_cancelled";
                                        }
                                        if (Interlocked.CompareExchange(ref timedOut, 0, 0) != 0)
                                        {
                                            return "web_fetch_timeout: " + currentUri.Host;
                                        }
                                        int toRead = Math.Min(buf.Length, WebFetchMaxDownloadBytes - totalRead);
                                        int n = respStream.Read(buf, 0, toRead);
                                        if (n <= 0) break;
                                        ms.Write(buf, 0, n);
                                        totalRead += n;
                                    }
                                    rawBytes = ms.ToArray();
                                }

                                if (rawBytes.Length == 0) return "";

                                string body = DecodeWebResponseBytes(rawBytes, contentType);
                                if (body.Length > 0 && body[0] == '\uFEFF')
                                {
                                    body = body.Substring(1);
                                }

                                bool isHtml = IsHtmlPayload(body, contentType);
                                string cleaned = CleanWebResponseText(body, contentType);

                                if (isHtml && IsAntiBotHtmlPage(body, cleaned))
                                {
                                    return "web_fetch_antibot: " + currentUri.Host + " требует браузер/JS — используй JSON API или open_app";
                                }

                                if (cleaned.Length > WebFetchMaxOutputChars)
                                {
                                    cleaned = cleaned.Substring(0, WebFetchMaxOutputChars);
                                }
                                return cleaned;
                            }
                        }
                    }
                    catch (WebException wex)
                    {
                        using (WebResponse errResp = wex.Response)
                        {
                            if (cancel.IsCancellationRequested) return "web_fetch_cancelled";
                            if (Interlocked.CompareExchange(ref timedOut, 0, 0) != 0 ||
                                wex.Status == WebExceptionStatus.Timeout)
                            {
                                return "web_fetch_timeout: " + currentUri.Host;
                            }

                            var httpErr = errResp as HttpWebResponse;
                            if (httpErr != null)
                            {
                                int code = (int)httpErr.StatusCode;
                                return "web_fetch_http_error: " + code + " (" + wex.Message + ")";
                            }
                            return "web_fetch_error: " + wex.Message;
                        }
                    }
                    catch (Exception ex)
                    {
                        if (cancel.IsCancellationRequested) return "web_fetch_cancelled";
                        if (Interlocked.CompareExchange(ref timedOut, 0, 0) != 0)
                        {
                            return "web_fetch_timeout: " + currentUri.Host;
                        }
                        return "web_fetch_error: " + ex.Message;
                    }
                    finally
                    {
                        Interlocked.Exchange(ref reqDone, 1);
                    }
                }

                if (nextRedirectUri != null)
                {
                    currentUri = nextRedirectUri;
                    continue;
                }
                break;
            }

            return "web_fetch_error: too_many_redirects";
        }

        private static void EnsureWebFetchHttpConfig()
        {
            if (Interlocked.CompareExchange(ref _webFetchHttpInit, 1, 0) != 0) return;
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288; } catch { }
            try
            {
                ServicePointManager.Expect100Continue = false;
                ServicePointManager.UseNagleAlgorithm = false;
                if (ServicePointManager.DefaultConnectionLimit < 16)
                {
                    ServicePointManager.DefaultConnectionLimit = 16;
                }
            }
            catch { }
        }

        private static string DecodeWebResponseBytes(byte[] rawBytes, string contentType)
        {
            if (rawBytes == null || rawBytes.Length == 0) return "";

            // 1. Honor explicit BOM if present
            if (rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF)
            {
                return Encoding.UTF8.GetString(rawBytes, 3, rawBytes.Length - 3);
            }
            if (rawBytes.Length >= 2 && rawBytes[0] == 0xFF && rawBytes[1] == 0xFE)
            {
                return Encoding.Unicode.GetString(rawBytes, 2, rawBytes.Length - 2);
            }
            if (rawBytes.Length >= 2 && rawBytes[0] == 0xFE && rawBytes[1] == 0xFF)
            {
                return Encoding.BigEndianUnicode.GetString(rawBytes, 2, rawBytes.Length - 2);
            }

            // 2. Parse explicit charset= directly from Content-Type header (ignore .NET's ISO-8859-1 default)
            string declaredCharset = ExtractCharsetFromContentType(contentType);

            // 3. If no header charset and payload looks like HTML, inspect <meta charset=...> in first 4KB
            if (string.IsNullOrEmpty(declaredCharset))
            {
                string ctLow = (contentType ?? "").ToLowerInvariant();
                if (ctLow.IndexOf("html", StringComparison.Ordinal) >= 0 ||
                    ctLow.Length == 0 ||
                    LooksLikeAsciiHtmlStart(rawBytes))
                {
                    int headLen = Math.Min(rawBytes.Length, 4096);
                    string asciiHead = Encoding.ASCII.GetString(rawBytes, 0, headLen);
                    declaredCharset = ExtractCharsetFromHtmlMeta(asciiHead);
                }
            }

            if (!string.IsNullOrEmpty(declaredCharset))
            {
                string cs = declaredCharset.Trim().Trim('"', '\'').ToLowerInvariant();
                if (cs == "utf-8" || cs == "utf8")
                {
                    return DecodeStrictUtf8WithCp1251Fallback(rawBytes);
                }
                try
                {
                    Encoding enc = (cs == "cp1251" || cs == "win-1251" || cs == "windows-1251")
                        ? Encoding.GetEncoding(1251)
                        : Encoding.GetEncoding(cs);
                    return enc.GetString(rawBytes);
                }
                catch { }
            }

            // 4. Default: strict UTF-8 with automatic CP1251 fallback
            return DecodeStrictUtf8WithCp1251Fallback(rawBytes);
        }

        private static string DecodeStrictUtf8WithCp1251Fallback(byte[] rawBytes)
        {
            try
            {
                return Utf8Strict.GetString(rawBytes);
            }
            catch (DecoderFallbackException)
            {
                try
                {
                    return Encoding.GetEncoding(1251).GetString(rawBytes);
                }
                catch
                {
                    return Encoding.UTF8.GetString(rawBytes);
                }
            }
        }

        private static string ExtractCharsetFromContentType(string contentType)
        {
            if (string.IsNullOrEmpty(contentType)) return "";
            try
            {
                Match m = ContentTypeCharsetRegex.Match(contentType);
                if (m.Success && m.Groups.Count > 1)
                {
                    return m.Groups[1].Value.Trim();
                }
            }
            catch { }
            return "";
        }

        private static string ExtractCharsetFromHtmlMeta(string asciiHead)
        {
            if (string.IsNullOrEmpty(asciiHead)) return "";
            try
            {
                Match m = MetaCharsetRegex.Match(asciiHead);
                if (m.Success && m.Groups.Count > 1)
                {
                    return m.Groups[1].Value.Trim();
                }
            }
            catch { }
            return "";
        }

        private static bool LooksLikeAsciiHtmlStart(byte[] bytes)
        {
            int i = 0;
            while (i < bytes.Length && i < 64 && (bytes[i] == 0x20 || bytes[i] == 0x09 || bytes[i] == 0x0A || bytes[i] == 0x0D))
            {
                i++;
            }
            return i < bytes.Length && bytes[i] == (byte)'<';
        }

        private static bool IsHtmlPayload(string raw, string contentType)
        {
            string ct = (contentType ?? "").ToLowerInvariant();
            if (ct.IndexOf("html", StringComparison.Ordinal) >= 0) return true;
            if (string.IsNullOrEmpty(raw)) return false;
            string trimmed = raw.TrimStart();
            return trimmed.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("<html", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsAntiBotHtmlPage(string rawHtml, string cleanedText)
        {
            string rawLow = (rawHtml ?? "").ToLowerInvariant();
            string cleanLow = (cleanedText ?? "").ToLowerInvariant();

            if (rawLow.IndexOf("if you're having trouble accessing google search", StringComparison.Ordinal) >= 0 ||
                cleanLow.IndexOf("if you're having trouble accessing google search", StringComparison.Ordinal) >= 0)
            {
                return true;
            }

            if (rawLow.IndexOf("please enable javascript", StringComparison.Ordinal) >= 0 ||
                cleanLow.IndexOf("please enable javascript", StringComparison.Ordinal) >= 0)
            {
                if (cleanLow.Length < 2500) return true;
            }

            if (rawLow.IndexOf("unusual traffic", StringComparison.Ordinal) >= 0 ||
                cleanLow.IndexOf("unusual traffic", StringComparison.Ordinal) >= 0)
            {
                if (cleanLow.Length < 2500) return true;
            }

            if (rawLow.IndexOf("<title>just a moment", StringComparison.Ordinal) >= 0 ||
                cleanLow.IndexOf("just a moment...", StringComparison.Ordinal) >= 0)
            {
                if (cleanLow.Length < 1500 ||
                    rawLow.IndexOf("cloudflare", StringComparison.Ordinal) >= 0 ||
                    rawLow.IndexOf("challenge-platform", StringComparison.Ordinal) >= 0 ||
                    rawLow.IndexOf("cf-browser-verification", StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }

            if ((rawLow.IndexOf("checking your browser before accessing", StringComparison.Ordinal) >= 0 ||
                 cleanLow.IndexOf("checking your browser before accessing", StringComparison.Ordinal) >= 0) &&
                cleanLow.Length < 1500)
            {
                return true;
            }

            return false;
        }

        private static string CleanWebResponseText(string raw, string contentType)
        {
            if (string.IsNullOrEmpty(raw)) return "";

            string trimmed = raw.Trim();
            if (!IsHtmlPayload(trimmed, contentType))
            {
                return trimmed;
            }

            string text = trimmed;
            try { text = HtmlScriptRegex.Replace(text, " "); } catch { }
            try { text = HtmlStyleRegex.Replace(text, " "); } catch { }
            try { text = HtmlHiddenBlockRegex.Replace(text, " "); } catch { }
            try { text = HtmlCommentRegex.Replace(text, " "); } catch { }
            try { text = HtmlBlockTagRegex.Replace(text, "\n"); } catch { }
            try { text = HtmlAnyTagRegex.Replace(text, " "); } catch { }

            text = WebUtility.HtmlDecode(text);
            return NormalizePlainTextWhitespace(text);
        }

        private static string NormalizePlainTextWhitespace(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";

            var sb = new StringBuilder(Math.Min(text.Length, WebFetchMaxOutputChars + 256));
            bool lastWasSpace = false;
            bool lastWasNewline = true;

            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '\r') continue;
                if (ch == '\n')
                {
                    if (!lastWasNewline)
                    {
                        if (sb.Length > 0 && sb[sb.Length - 1] == ' ')
                        {
                            sb.Length--;
                        }
                        sb.Append('\n');
                        lastWasNewline = true;
                        lastWasSpace = false;
                    }
                    continue;
                }
                if (ch == ' ' || ch == '\t' || ch == '\u00A0' || ch == '\u200B')
                {
                    if (!lastWasSpace && !lastWasNewline)
                    {
                        sb.Append(' ');
                        lastWasSpace = true;
                    }
                    continue;
                }
                if (char.IsControl(ch)) continue;

                sb.Append(ch);
                lastWasSpace = false;
                lastWasNewline = false;

                if (sb.Length >= WebFetchMaxOutputChars + 128)
                {
                    break;
                }
            }

            return sb.ToString().Trim();
        }

        // ==================== Keyboard, Clipboard-Safe TypeText & Hotkeys ====================

        public static string TypeText(string text, bool pressEnter)
        {
            if (text == null) text = "";
            bool endedWithEquals = false;
            bool uipiBlocked = false;

            if (text.Length > 0)
            {
                bool isChatApp = IsChatAppForeground();
                if (IsCalculatorForeground())
                {
                    string calcNorm = NormalizeCalcOperators(text);
                    if (calcNorm.Length <= 48 && IsPureAscii(calcNorm))
                    {
                        // UWP Calculator requires real hardware scan codes (wVk + wScan)
                        SendCalcKeys(calcNorm, out endedWithEquals, out uipiBlocked);
                    }
                    else if (text.Length <= DirectUnicodeMaxChars)
                    {
                        SendUnicodeChars(text, false, out uipiBlocked);
                    }
                    else
                    {
                        if (!PasteViaStaClipboard(text, out uipiBlocked) && !uipiBlocked)
                        {
                            SendUnicodeChars(text, false, out uipiBlocked);
                        }
                    }
                }
                else if (text.Length <= DirectUnicodeMaxChars)
                {
                    // Direct KEYEVENTF_UNICODE for <= 120 chars: Shift+Enter for \n in chat apps, 0 clipboard touch!
                    SendUnicodeChars(text, isChatApp, out uipiBlocked);
                }
                else
                {
                    // Long text (> 120 chars): clipboard paste preserving ALL IDataObject formats + Win+V/Cloud exclusion
                    if (!PasteViaStaClipboard(text, out uipiBlocked) && !uipiBlocked)
                    {
                        SendUnicodeChars(text, isChatApp, out uipiBlocked);
                    }
                }

                if (uipiBlocked)
                {
                    return UipiBlockedMessage;
                }
            }

            // Avoid sending a second Enter to Calculator when text already ended with '=' (prevents 500 -> 2500 repeat bug)
            if (pressEnter && !endedWithEquals)
            {
                string enterRes = SendHotkey("enter");
                if (enterRes.StartsWith("uipi_blocked_", StringComparison.Ordinal))
                {
                    return enterRes;
                }
            }
            return "typed_chars=" + text.Length + ((pressEnter && !endedWithEquals) ? " + enter" : "");
        }

        // Local-only DPAPI credential typing via SendUnicodeChars (ZERO Clipboard touch, ZERO plaintext secret in logs/return)
        public static string FillVaultCredential(string accountIdOrAlias, string field, bool pressEnter, CancellationToken cancel)
        {
            if (cancel.IsCancellationRequested)
            {
                return "fill_vault_credential_cancelled";
            }
            if (string.IsNullOrWhiteSpace(accountIdOrAlias))
            {
                return "error: fill_vault_credential: empty_account_id";
            }

            string rawField = (field ?? string.Empty).Trim().ToLowerInvariant();
            string normField;
            if (rawField.Length == 0 || rawField == "password" || rawField == "pass" || rawField == "pwd" || rawField == "пароль")
            {
                normField = "password";
            }
            else if (rawField == "login" || rawField == "username" || rawField == "user" || rawField == "email" || rawField == "логин")
            {
                normField = "login";
            }
            else if (rawField == "login_and_password" || rawField == "both" || rawField == "all" || rawField == "login+password" || rawField == "логин_и_пароль")
            {
                normField = "login_and_password";
            }
            else
            {
                return "error: fill_vault_credential: invalid_field";
            }

            string resolvedAccountId = null;
            string resolvedAlias = null;
            string login = null;
            string plainPassword = null;
            string credError = null;

            try
            {
                bool found = PersonalKnowledgeBase.TryGetCredentialForLocalFill(
                    accountIdOrAlias.Trim(),
                    out resolvedAccountId,
                    out resolvedAlias,
                    out login,
                    out plainPassword,
                    out credError);

                if (!found)
                {
                    string safeErr = string.IsNullOrWhiteSpace(credError) ? "account_not_found" : credError.Trim();
                    TrayLogger.Log("FILL_VAULT_MISS field=" + normField + " err=" + safeErr);
                    return "error: fill_vault_credential: " + safeErr;
                }

                string safeAccountId = !string.IsNullOrWhiteSpace(resolvedAccountId)
                    ? resolvedAccountId.Trim()
                    : (!string.IsNullOrWhiteSpace(resolvedAlias) ? resolvedAlias.Trim() : accountIdOrAlias.Trim());

                bool needLogin = (normField == "login" || normField == "login_and_password");
                bool needPassword = (normField == "password" || normField == "login_and_password");

                if (needLogin && string.IsNullOrEmpty(login))
                {
                    TrayLogger.Log("FILL_VAULT_EMPTY field=login account_id=" + safeAccountId);
                    return "error: fill_vault_credential: empty_login account_id=" + safeAccountId;
                }
                if (needPassword && string.IsNullOrEmpty(plainPassword))
                {
                    TrayLogger.Log("FILL_VAULT_EMPTY field=password account_id=" + safeAccountId);
                    return "error: fill_vault_credential: empty_password account_id=" + safeAccountId;
                }

                // Safety guard: NEVER type vault credentials into our own DeskDiveTray process!
                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero || IsOwnProcessWindow(fg))
                {
                    IntPtr lastExt = ScreenAndUia.LastExternalHwnd;
                    if (lastExt != IntPtr.Zero &&
                        NativeMethods.IsWindow(lastExt) &&
                        NativeMethods.IsWindowVisible(lastExt) &&
                        !NativeMethods.IsIconic(lastExt) &&
                        !IsOwnProcessWindow(lastExt))
                    {
                        // R2: Never silently refocus an unsafe non-password editor/messenger/terminal for password typing
                        if (needPassword)
                        {
                            string extProc = NormalizeProcessNameForPasswordGuard(GetProcessNameSafe(lastExt));
                            if (IsUnsafePasswordTargetProcess(extProc) && !TryWindowHasPasswordFieldFast(lastExt, 180))
                            {
                                TrayLogger.Log(
                                    "FILL_VAULT_BLOCKED reason=unsafe_last_external_target proc=" + extProc +
                                    " account_id=" + safeAccountId);
                                return "error: fill_vault_credential_blocked: unsafe_password_target_window proc=" + extProc;
                            }
                        }

                        TrayLogger.Log("FILL_VAULT_OWN_FG_REFOCUS account_id=" + safeAccountId + " ext_hwnd=" + lastExt.ToInt64());
                        if (FocusHwnd(lastExt))
                        {
                            if (SleepCancellable(35, cancel))
                            {
                                return "fill_vault_credential_cancelled";
                            }
                            fg = NativeMethods.GetForegroundWindow();
                        }
                    }
                }

                if (fg == IntPtr.Zero || IsOwnProcessWindow(fg))
                {
                    TrayLogger.Log("FILL_VAULT_BLOCKED reason=own_process_foreground account_id=" + safeAccountId);
                    return "error: fill_vault_credential_blocked: own_process_foreground";
                }

                if (IsForegroundUipiBlocked())
                {
                    TrayLogger.Log("FILL_VAULT_BLOCKED reason=uipi_elevated account_id=" + safeAccountId);
                    return UipiBlockedMessage;
                }

                if (cancel.IsCancellationRequested)
                {
                    return "fill_vault_credential_cancelled";
                }

                bool uipiBlocked = false;

                if (normField == "login")
                {
                    SendUnicodeChars(login, false, out uipiBlocked);
                    if (uipiBlocked)
                    {
                        return UipiBlockedMessage;
                    }
                }
                else if (normField == "password")
                {
                    string pwGuardErr = VerifyPasswordFieldSafetyBeforeTyping(fg, safeAccountId, normField, false, cancel);
                    if (pwGuardErr != null)
                    {
                        return pwGuardErr;
                    }

                    SendUnicodeChars(plainPassword, false, out uipiBlocked);
                    if (uipiBlocked)
                    {
                        return UipiBlockedMessage;
                    }
                }
                else
                {
                    // R2: For login_and_password on unsafe target processes (notepad/telegram/cmd/powershell/etc.),
                    // verify the window actually contains a masked UIA password control BEFORE typing even login!
                    string preProc = NormalizeProcessNameForPasswordGuard(GetProcessNameSafe(fg));
                    if (IsUnsafePasswordTargetProcess(preProc))
                    {
                        bool preProbeOk;
                        bool preIsPw;
                        bool prePlainText;
                        TryProbeFocusedElementForPasswordFast(fg, 180, out preProbeOk, out preIsPw, out prePlainText);
                        bool hasPwControl = preIsPw || TryWindowHasPasswordFieldFast(fg, 220);
                        if (!hasPwControl)
                        {
                            TrayLogger.Log(
                                "FILL_VAULT_BLOCKED reason=unsafe_password_target_pre proc=" + preProc +
                                " uia_ok=" + preProbeOk +
                                " uia_plain=" + prePlainText +
                                " account_id=" + safeAccountId);
                            return "error: fill_vault_credential_blocked: unsafe_password_target_window proc=" + preProc;
                        }
                    }

                    SendUnicodeChars(login, false, out uipiBlocked);
                    if (uipiBlocked)
                    {
                        return UipiBlockedMessage;
                    }

                    if (cancel.IsCancellationRequested)
                    {
                        return "fill_vault_credential_cancelled";
                    }

                    string tabRes = SendHotkey("tab");
                    if (tabRes.StartsWith("uipi_blocked_", StringComparison.Ordinal))
                    {
                        return tabRes;
                    }

                    if (SleepCancellable(45, cancel))
                    {
                        return "fill_vault_credential_cancelled";
                    }

                    IntPtr fgMid = NativeMethods.GetForegroundWindow();
                    if (fgMid == IntPtr.Zero || IsOwnProcessWindow(fgMid))
                    {
                        TrayLogger.Log("FILL_VAULT_BLOCKED reason=own_process_foreground_mid account_id=" + safeAccountId);
                        return "error: fill_vault_credential_blocked: own_process_foreground";
                    }

                    // R2: Re-verify focused control AFTER Tab right before typing plainPassword (e.g. PowerShell WinForms PasswordChar='*')
                    string midPwGuardErr = VerifyPasswordFieldSafetyBeforeTyping(fgMid, safeAccountId, normField, true, cancel);
                    if (midPwGuardErr != null)
                    {
                        return midPwGuardErr;
                    }

                    SendUnicodeChars(plainPassword, false, out uipiBlocked);
                    if (uipiBlocked)
                    {
                        return UipiBlockedMessage;
                    }
                }

                if (pressEnter)
                {
                    if (SleepCancellable(25, cancel))
                    {
                        return "fill_vault_credential_cancelled";
                    }
                    string enterRes = SendHotkey("enter");
                    if (enterRes.StartsWith("uipi_blocked_", StringComparison.Ordinal))
                    {
                        return enterRes;
                    }
                }

                TrayLogger.Log(
                    "FILL_VAULT_OK account_id=" + safeAccountId +
                    " field=" + normField +
                    " enter=" + (pressEnter ? "true" : "false") +
                    " (secret_redacted)");
                return "fill_vault_credential: ok account_id=" + safeAccountId + " field=" + normField + " (secret_redacted)";
            }
            catch (Exception ex)
            {
                TrayLogger.Log("FILL_VAULT_ERROR type=" + ex.GetType().Name);
                return "error: fill_vault_credential: " + ex.GetType().Name;
            }
            finally
            {
                login = null;
                plainPassword = null;
            }
        }

        internal static string NormalizeProcessNameForPasswordGuard(string procName)
        {
            if (string.IsNullOrWhiteSpace(procName)) return "unknown";
            string p = procName.Trim().ToLowerInvariant();
            int slash = p.LastIndexOf('\\');
            int fslash = p.LastIndexOf('/');
            int sep = slash > fslash ? slash : fslash;
            if (sep >= 0 && sep + 1 < p.Length)
            {
                p = p.Substring(sep + 1).Trim();
            }
            if (p.EndsWith(".exe", StringComparison.Ordinal))
            {
                p = p.Substring(0, p.Length - 4).Trim();
            }
            return p.Length > 0 ? p : "unknown";
        }

        internal static bool IsUnsafePasswordTargetProcess(string procName)
        {
            string norm = NormalizeProcessNameForPasswordGuard(procName);
            return UnsafePasswordTargetProcesses.Contains(norm);
        }

        internal static bool IsSafeBrowserPasswordTargetProcess(string procName)
        {
            string norm = NormalizeProcessNameForPasswordGuard(procName);
            return BrowserProcessNames.Contains(norm) || string.Equals(norm, "yandex", StringComparison.Ordinal);
        }

        // Pure deterministic R2 safety evaluator (shared by FillVaultCredential and --test-v14)
        internal static string EvaluatePasswordTargetSafetyForTest(
            string procName,
            bool uiaProbeSucceeded,
            bool uiaIsPassword,
            bool uiaIsPlainTextControl,
            string field)
        {
            string f = (field ?? string.Empty).Trim().ToLowerInvariant();
            if (f == "login" || f == "username" || f == "user" || f == "email" || f == "логин")
            {
                return null;
            }

            string normProc = NormalizeProcessNameForPasswordGuard(procName);

            // Allow any WinForms/WPF/browser/desktop dialog whose focused control has IsPassword==true
            if (uiaIsPassword)
            {
                return null;
            }

            // Hard-block unsafe plaintext editors / messengers / terminals when focused control is NOT IsPassword==true
            if (IsUnsafePasswordTargetProcess(normProc))
            {
                return "error: fill_vault_credential_blocked: unsafe_password_target_window proc=" + normProc;
            }

            // If UIA explicitly confirmed an unmasked Edit/plain-text control (including browser omnibox/search/input[type=text]),
            // require explicit user confirmation (or fail closed when headless) rather than blindly typing a secret.
            if (uiaProbeSucceeded && uiaIsPlainTextControl)
            {
                return "__CONFIRM_UNMASKED__";
            }

            // Allow browser login pages when UIA returned Document/unavailable (web renderer without active accessibility)
            if (IsSafeBrowserPasswordTargetProcess(normProc))
            {
                return null;
            }

            // SEC-R3-02: Non-browser processes whose focused control could NOT be verified as IsPassword==true
            // must require explicit user confirmation (fail-closed when headless) rather than blindly typing secrets.
            return "__CONFIRM_UNMASKED__";
        }

        private static string VerifyPasswordFieldSafetyBeforeTyping(
            IntPtr fgHwnd,
            string safeAccountId,
            string normField,
            bool allowOneRetryAfterTab,
            CancellationToken cancel)
        {
            string procName = NormalizeProcessNameForPasswordGuard(GetProcessNameSafe(fgHwnd));
            bool probeOk;
            bool isPw;
            bool isPlainText;
            TryProbeFocusedElementForPasswordFast(fgHwnd, 250, out probeOk, out isPw, out isPlainText);

            // After Tab, give slow WinForms/WPF/browser focus transfer one brief retry before blocking
            if (allowOneRetryAfterTab &&
                !isPw &&
                (IsUnsafePasswordTargetProcess(procName) || (probeOk && isPlainText)))
            {
                if (SleepCancellable(50, cancel))
                {
                    return "fill_vault_credential_cancelled";
                }
                IntPtr fgRetry = NativeMethods.GetForegroundWindow();
                if (fgRetry == IntPtr.Zero || IsOwnProcessWindow(fgRetry))
                {
                    TrayLogger.Log("FILL_VAULT_BLOCKED reason=own_process_foreground_retry account_id=" + safeAccountId);
                    return "error: fill_vault_credential_blocked: own_process_foreground";
                }
                fgHwnd = fgRetry;
                procName = NormalizeProcessNameForPasswordGuard(GetProcessNameSafe(fgHwnd));
                TryProbeFocusedElementForPasswordFast(fgHwnd, 250, out probeOk, out isPw, out isPlainText);
            }

            string decision = EvaluatePasswordTargetSafetyForTest(procName, probeOk, isPw, isPlainText, normField);
            if (decision == null)
            {
                return null;
            }

            if (string.Equals(decision, "__CONFIRM_UNMASKED__", StringComparison.Ordinal))
            {
                Func<string, string, bool> confirmCb = ConfirmHighRiskAction;
                if (confirmCb != null)
                {
                    bool approved = false;
                    try
                    {
                        approved = confirmCb(
                            "Подтверждение ввода пароля",
                            "Незамаскированное поле в окне " + procName + " (аккаунт: " + safeAccountId + ")");
                    }
                    catch
                    {
                        approved = false;
                    }
                    if (approved)
                    {
                        return null;
                    }
                    TrayLogger.Log(
                        "FILL_VAULT_BLOCKED reason=user_denied_unmasked_password_field proc=" + procName +
                        " account_id=" + safeAccountId);
                    return "error: fill_vault_credential_blocked: user_denied_unmasked_password_field proc=" + procName;
                }

                TrayLogger.Log(
                    "FILL_VAULT_BLOCKED reason=unmasked_non_password_field proc=" + procName +
                    " account_id=" + safeAccountId);
                return "error: fill_vault_credential_blocked: unmasked_non_password_field proc=" + procName;
            }

            TrayLogger.Log(
                "FILL_VAULT_BLOCKED reason=unsafe_password_target_window proc=" + procName +
                " uia_ok=" + probeOk +
                " uia_pw=" + isPw +
                " uia_plain=" + isPlainText +
                " account_id=" + safeAccountId);
            return decision;
        }

        private static bool IsWin32EditClassName(string cls)
        {
            if (string.IsNullOrEmpty(cls)) return false;
            string low = cls.Trim().ToLowerInvariant();
            return low == "edit" ||
                   low.IndexOf(".edit.", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("richedit", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("scintilla", StringComparison.Ordinal) >= 0;
        }

        private static bool IsWin32EditHwndMaskedPassword(IntPtr editHwnd)
        {
            if (editHwnd == IntPtr.Zero) return false;
            try
            {
                long style = NativeMethods.GetWindowStyle(editHwnd).ToInt64();
                if ((style & EsPasswordStyle) != 0L)
                {
                    return true;
                }
                IntPtr pwCharRes;
                if (SendMessageTimeoutW(
                    editHwnd,
                    EmGetPasswordChar,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    SmtoAbortIfHung,
                    80u,
                    out pwCharRes) != IntPtr.Zero &&
                    pwCharRes != IntPtr.Zero)
                {
                    return true;
                }
            }
            catch { }
            return false;
        }

        // Sub-millisecond Win32 focus inspection for native Edit / WinForms TextBox controls (zero cold COM latency)
        private static bool TryProbeWin32FocusedEditFast(IntPtr fgHwnd, out bool isWin32Edit, out bool isPassword)
        {
            isWin32Edit = false;
            isPassword = false;
            if (fgHwnd == IntPtr.Zero) return false;

            try
            {
                uint pid;
                uint tid = NativeMethods.GetWindowThreadProcessId(fgHwnd, out pid);
                if (tid == 0u) return false;

                var gti = new GUITHREADINFO();
                gti.cbSize = Marshal.SizeOf(typeof(GUITHREADINFO));
                if (!GetGUIThreadInfo(tid, ref gti) || gti.hwndFocus == IntPtr.Zero)
                {
                    return false;
                }

                var clsSb = new StringBuilder(128);
                if (GetClassNameW(gti.hwndFocus, clsSb, clsSb.Capacity) <= 0)
                {
                    return false;
                }

                if (!IsWin32EditClassName(clsSb.ToString()))
                {
                    return false;
                }

                isWin32Edit = true;
                isPassword = IsWin32EditHwndMaskedPassword(gti.hwndFocus);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryWin32WindowHasPasswordEditFast(IntPtr fgHwnd)
        {
            if (fgHwnd == IntPtr.Zero) return false;
            bool found = false;
            try
            {
                EnumChildWindows(fgHwnd, delegate(IntPtr childHwnd, IntPtr lParam)
                {
                    if (!NativeMethods.IsWindowVisible(childHwnd)) return true;
                    var clsSb = new StringBuilder(128);
                    if (GetClassNameW(childHwnd, clsSb, clsSb.Capacity) > 0 &&
                        IsWin32EditClassName(clsSb.ToString()) &&
                        IsWin32EditHwndMaskedPassword(childHwnd))
                    {
                        found = true;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            return found;
        }

        private static void TryProbeFocusedElementForPasswordFast(
            IntPtr expectedFgHwnd,
            int timeoutMs,
            out bool probeSucceeded,
            out bool isPassword,
            out bool isPlainTextControl)
        {
            probeSucceeded = false;
            isPassword = false;
            isPlainTextControl = false;

            if (expectedFgHwnd == IntPtr.Zero) return;

            // Fast <1ms Win32 Edit/WinForms TextBox path (zero cold COM init delay)
            bool isWin32Edit;
            bool win32Pw;
            if (TryProbeWin32FocusedEditFast(expectedFgHwnd, out isWin32Edit, out win32Pw) && isWin32Edit)
            {
                probeSucceeded = true;
                isPassword = win32Pw;
                isPlainTextControl = true;
                return;
            }

            uint expectedPid = 0u;
            try { NativeMethods.GetWindowThreadProcessId(expectedFgHwnd, out expectedPid); }
            catch { expectedPid = 0u; }
            bool targetIsBrowser = IsSafeBrowserPasswordTargetProcess(GetProcessNameSafe(expectedFgHwnd));

            var gate = new TwoPartySignalGate();
            var box = new UiaFocusPasswordProbeBox();
            bool queued = false;

            try
            {
                queued = ThreadPool.QueueUserWorkItem(delegate(object state)
                {
                    try
                    {
                        System.Windows.Automation.AutomationElement focused =
                            System.Windows.Automation.AutomationElement.FocusedElement;
                        if (focused != null)
                        {
                            Interlocked.Exchange(ref _uiaPasswordProbeWarmed, 1);
                            bool pw = focused.Current.IsPassword;
                            int elPid = focused.Current.ProcessId;
                            System.Windows.Automation.ControlType ct = focused.Current.ControlType;
                            // In browsers, ControlType.Document often represents a web canvas without active accessibility;
                            // ControlType.Edit with IsPassword==false reliably identifies omnibox/search/unmasked text inputs.
                            bool isText = targetIsBrowser
                                ? (ct == System.Windows.Automation.ControlType.Edit)
                                : (ct == System.Windows.Automation.ControlType.Edit ||
                                   ct == System.Windows.Automation.ControlType.Document);
                            box.IsPassword = pw;
                            box.IsPlainTextControl = isText;
                            box.ProcessId = elPid;
                            box.ProbeSucceeded = true;
                        }
                    }
                    catch { }
                    finally
                    {
                        gate.SignalAndReleaseWorker();
                    }
                });

                if (!queued)
                {
                    gate.SignalAndReleaseWorker();
                    return;
                }

                int baseTimeout = timeoutMs > 0 ? timeoutMs : 250;
                int effectiveTimeout = (Interlocked.CompareExchange(ref _uiaPasswordProbeWarmed, 0, 0) == 0)
                    ? Math.Max(baseTimeout, 900)
                    : baseTimeout;

                if (gate.Wait(effectiveTimeout) && box.ProbeSucceeded)
                {
                    if (expectedPid != 0u && box.ProcessId > 0 && (uint)box.ProcessId != expectedPid)
                    {
                        // Focused UIA element belongs to a different process than foreground HWND -> fail closed
                        probeSucceeded = false;
                        isPassword = false;
                        isPlainTextControl = false;
                        return;
                    }
                    probeSucceeded = true;
                    isPassword = box.IsPassword;
                    isPlainTextControl = box.IsPlainTextControl;
                }
            }
            catch
            {
                if (!queued)
                {
                    gate.SignalAndReleaseWorker();
                }
            }
            finally
            {
                gate.ReleaseCaller();
            }
        }

        private static bool TryWindowHasPasswordFieldFast(IntPtr fgHwnd, int timeoutMs)
        {
            if (fgHwnd == IntPtr.Zero) return false;

            // Fast <1ms Win32 child Edit scan (immediately detects WinForms PasswordChar='*' dialogs)
            if (TryWin32WindowHasPasswordEditFast(fgHwnd))
            {
                return true;
            }

            var gate = new TwoPartySignalGate();
            var box = new UiaWindowPasswordSearchBox();
            bool queued = false;

            try
            {
                queued = ThreadPool.QueueUserWorkItem(delegate(object state)
                {
                    try
                    {
                        System.Windows.Automation.AutomationElement root =
                            System.Windows.Automation.AutomationElement.FromHandle(fgHwnd);
                        if (root != null)
                        {
                            Interlocked.Exchange(ref _uiaPasswordProbeWarmed, 1);
                            var cond = new System.Windows.Automation.PropertyCondition(
                                System.Windows.Automation.AutomationElement.IsPasswordProperty,
                                true);
                            System.Windows.Automation.AutomationElement pwEl =
                                root.FindFirst(System.Windows.Automation.TreeScope.Descendants, cond);
                            box.Found = (pwEl != null);
                        }
                    }
                    catch { }
                    finally
                    {
                        gate.SignalAndReleaseWorker();
                    }
                });

                if (!queued)
                {
                    gate.SignalAndReleaseWorker();
                    return false;
                }

                int baseTimeout = timeoutMs > 0 ? timeoutMs : 220;
                int effectiveTimeout = (Interlocked.CompareExchange(ref _uiaPasswordProbeWarmed, 0, 0) == 0)
                    ? Math.Max(baseTimeout, 750)
                    : baseTimeout;

                return gate.Wait(effectiveTimeout) && box.Found;
            }
            catch
            {
                if (!queued)
                {
                    gate.SignalAndReleaseWorker();
                }
                return false;
            }
            finally
            {
                gate.ReleaseCaller();
            }
        }

        public static string SendHotkey(string combo)
        {
            if (string.IsNullOrEmpty(combo)) return "error: empty combo";

            string normalized = combo.Trim();
            if (normalized == "+")
            {
                normalized = "plus";
            }
            else if (normalized.EndsWith("++", StringComparison.Ordinal))
            {
                normalized = normalized.Substring(0, normalized.Length - 1) + "plus";
            }

            string[] parts = normalized.Split(new char[] { '+', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var vks = new List<ushort>();
            for (int i = 0; i < parts.Length; i++)
            {
                ushort vk = ParseVk(parts[i]);
                if (vk != 0) vks.Add(vk);
            }
            if (vks.Count == 0) return "error: unknown_hotkey: " + combo;

            int cbSize = Marshal.SizeOf(typeof(NativeMethods.INPUT));

            // Press keys down sequentially with real hardware scan codes
            for (int i = 0; i < vks.Count; i++)
            {
                var down = new NativeMethods.INPUT[1];
                down[0] = MakeKey(vks[i], false);
                bool uipiBlocked;
                if (!TrySendInputWithUipiCheck(down, out uipiBlocked) && uipiBlocked)
                {
                    for (int r = i - 1; r >= 0; r--)
                    {
                        var rel = new NativeMethods.INPUT[1];
                        rel[0] = MakeKey(vks[r], true);
                        NativeMethods.SendInput(1, rel, cbSize);
                    }
                    return UipiBlockedMessage;
                }
                if (vks.Count > 1 && i < vks.Count - 1) Thread.Sleep(12);
            }

            Thread.Sleep(16);

            // Release in reverse order
            for (int i = vks.Count - 1; i >= 0; i--)
            {
                var up = new NativeMethods.INPUT[1];
                up[0] = MakeKey(vks[i], true);
                NativeMethods.SendInput(1, up, cbSize);
                if (vks.Count > 1 && i > 0) Thread.Sleep(10);
            }

            return "pressed: " + combo;
        }

        public static string GetClipboardText()
        {
            lock (ClipboardLock)
            {
                string result = "";
                Exception err;
                bool completed = RunOnStaWorker(delegate()
                {
                    for (int attempt = 0; attempt < 4; attempt++)
                    {
                        try
                        {
                            result = System.Windows.Clipboard.ContainsText()
                                ? (System.Windows.Clipboard.GetText() ?? "")
                                : "";
                            return;
                        }
                        catch
                        {
                            if (attempt == 3) throw;
                            Thread.Sleep(25);
                        }
                    }
                }, 1200, out err);

                if (!completed) return "error: clipboard: timeout";
                if (err != null) return "error: clipboard: " + err.Message;
                return result;
            }
        }

        public static string SetClipboardText(string text)
        {
            lock (ClipboardLock)
            {
                string val = text ?? "";
                Exception err;
                bool completed = RunOnStaWorker(delegate()
                {
                    for (int attempt = 0; attempt < 4; attempt++)
                    {
                        try
                        {
                            if (val.Length == 0)
                            {
                                System.Windows.Clipboard.Clear();
                            }
                            else
                            {
                                System.Windows.Clipboard.SetText(val);
                            }
                            return;
                        }
                        catch
                        {
                            if (attempt == 3) throw;
                            Thread.Sleep(25);
                        }
                    }
                }, 1200, out err);

                if (!completed) return "error: clipboard: timeout";
                if (err != null) return "error: clipboard: " + err.Message;
                return "clipboard_set: " + val.Length + " chars";
            }
        }

        // ==================== Interruptible UI Wait & Pure-Sleep Detection (v15) ====================

        private const int WaitDefaultTimeoutSec = 8;
        private const int WaitMinTimeoutSec = 1;
        private const int WaitMaxTimeoutSec = 25;
        private const int WaitPollIntervalMs = 50;
        private const int WaitMadIntervalMs = 450;
        private const int WaitOcrIntervalMs = 1350;
        private const int WaitOcrHardBudgetMs = 1100;
        private const int WaitOcrMaxChars = 2400;
        private const double WaitScreenChangeMadThreshold = 0.85;
        private const int PureSleepMaxClampedSec = 60;
        private const int ShellRedirectMaxWaitSec = 15;

        private static readonly string[] PureSleepStatementSplitters = new string[] { "&&", ";", "\n" };

        private static readonly Regex TrailingNullSinkRegex = new Regex(
            @"(?:\s*\|\s*Out-Null|\s*2>&1|\s*[12*]?>\s*(?:\$null|nul))\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            RegexTimeout);

        private static readonly Regex PureStartSleepRegex = new Regex(
            @"^(?:Microsoft\.PowerShell\.Utility\\)?(?:Start-Sleep|sleep)\s+(?:-(?:s|sec|second|seconds)(?:\s+|:)(?<sec>\d+(?:\.\d+)?)|-(?:m|ms|millisecond|milliseconds)(?:\s+|:)(?<ms>\d+)|(?<pos>\d+(?:\.\d+)?))$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            RegexTimeout);

        private static readonly Regex PureTimeoutRegex = new Regex(
            @"^timeout(?:\.exe)?\s+(?:(?:/nobreak\s+)?/t\s+(?<sec>\d+)(?:\s+/nobreak)?|(?<sec2>\d+)(?:\s+/nobreak)?)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            RegexTimeout);

        private static readonly Regex PureThreadSleepRegex = new Regex(
            @"^\[(?:System\.Threading\.Thread|Threading\.Thread|Thread)\]::Sleep\(\s*(?<ms>\d+)\s*\)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            RegexTimeout);

        private static readonly Regex PurePingLocalhostRegex = new Regex(
            @"^ping(?:\.exe)?\s+(?:(?:-4\s+|-6\s+)?-n\s+(?<cnt1>\d+)(?:\s+-w\s+\d+)?\s+(?:127\.0\.0\.1|localhost|::1)|(?:127\.0\.0\.1|localhost|::1)\s+(?:-4\s+|-6\s+)?-n\s+(?<cnt2>\d+)(?:\s+-w\s+\d+)?)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            RegexTimeout);

        private static readonly Regex ContainsSleepDirectiveRegex = new Regex(
            @"(?:\bStart-Sleep\b|(?:^|[;&\r\n|])\s*sleep\s+(?:\d|-[sm])|\btimeout(?:\.exe)?\s+(?:/nobreak\s+)?/t\b|Thread\]::Sleep\s*\(|\bping(?:\.exe)?\s+(?:(?:-4\s+|-6\s+)?-n\s+\d+(?:\s+-w\s+\d+)?\s+(?:127\.0\.0\.1|localhost|::1)|(?:127\.0\.0\.1|localhost|::1)\s+(?:-4\s+|-6\s+)?-n\s+\d+))",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            RegexTimeout);

        private sealed class QuickOcrResultBox
        {
            public volatile string Text;
        }

        private sealed class InterruptibleOcrGate
        {
            private readonly ManualResetEventSlim _ev = new ManualResetEventSlim(false);
            private readonly CancellationTokenSource _cts;
            private int _refs = 2;
            private int _workerReleased = 0;
            private int _callerReleased = 0;

            public InterruptibleOcrGate(CancellationToken outerCancel)
            {
                _cts = CancellationTokenSource.CreateLinkedTokenSource(outerCancel);
            }

            public CancellationToken Token
            {
                get { return _cts.Token; }
            }

            public void CancelWork()
            {
                try { _cts.Cancel(); } catch { }
            }

            public void SignalAndReleaseWorker()
            {
                if (Interlocked.Exchange(ref _workerReleased, 1) != 0) return;
                try { _ev.Set(); } catch { }
                ReleaseOne();
            }

            public bool Wait(
                int timeoutMs,
                Func<bool> hasSteeringCallback,
                CancellationToken cancel,
                out bool wokeBySteering,
                out bool cancelled)
            {
                wokeBySteering = false;
                cancelled = false;

                if (cancel.IsCancellationRequested)
                {
                    cancelled = true;
                    CancelWork();
                    return false;
                }
                if (SafeCheckSteering(hasSteeringCallback))
                {
                    wokeBySteering = true;
                    CancelWork();
                    return false;
                }
                if (timeoutMs <= 0)
                {
                    try { return _ev.IsSet; }
                    catch { return false; }
                }

                Stopwatch waitSw = Stopwatch.StartNew();
                while (true)
                {
                    if (cancel.IsCancellationRequested)
                    {
                        cancelled = true;
                        CancelWork();
                        return false;
                    }
                    if (SafeCheckSteering(hasSteeringCallback))
                    {
                        wokeBySteering = true;
                        CancelWork();
                        return false;
                    }

                    long remainingMs = (long)timeoutMs - waitSw.ElapsedMilliseconds;
                    if (remainingMs <= 0L)
                    {
                        try { return _ev.IsSet; }
                        catch { return false; }
                    }

                    int chunkMs = remainingMs < (long)WaitPollIntervalMs ? (int)remainingMs : WaitPollIntervalMs;
                    try
                    {
                        if (_ev.Wait(chunkMs, cancel))
                        {
                            return true;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        cancelled = true;
                        CancelWork();
                        return false;
                    }
                    catch (ObjectDisposedException)
                    {
                        cancelled = cancel.IsCancellationRequested;
                        return false;
                    }
                }
            }

            public void ReleaseCaller()
            {
                if (Interlocked.Exchange(ref _callerReleased, 1) != 0) return;
                ReleaseOne();
            }

            private void ReleaseOne()
            {
                if (Interlocked.Decrement(ref _refs) == 0)
                {
                    try { _ev.Dispose(); } catch { }
                    try { _cts.Dispose(); } catch { }
                }
            }
        }

        private static bool ContainsSleepDirective(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return false;
            try
            {
                return ContainsSleepDirectiveRegex.IsMatch(command);
            }
            catch
            {
                return false;
            }
        }

        public static bool TryExtractPureSleepDelaySeconds(string shellCommand, out int sleepSeconds)
        {
            sleepSeconds = 0;
            if (string.IsNullOrWhiteSpace(shellCommand)) return false;

            string trimmedAll = shellCommand.Trim();
            if (trimmedAll.Length == 0 || trimmedAll.Length > 512) return false;

            // Reject PowerShell backtick obfuscation and invalid leading/trailing/empty && chaining
            if (trimmedAll.IndexOf('`') >= 0) return false;
            if (trimmedAll.StartsWith("&&", StringComparison.Ordinal) ||
                trimmedAll.EndsWith("&&", StringComparison.Ordinal) ||
                trimmedAll.IndexOf("&&&&", StringComparison.Ordinal) >= 0)
            {
                return false;
            }

            try
            {
                string normalized = trimmedAll.Replace("\r\n", "\n").Replace("\r", "\n");
                string[] parts = normalized.Split(PureSleepStatementSplitters, StringSplitOptions.None);
                double totalMs = 0.0;
                int matchedSegments = 0;

                for (int i = 0; i < parts.Length; i++)
                {
                    string stmt = parts[i].Trim();
                    if (stmt.Length == 0) continue;

                    string core = StripTrailingNullSinks(stmt);
                    if (core.Length == 0) return false;

                    double segMs;
                    if (!TryParseSinglePureSleepMs(core, out segMs) || segMs <= 0.0)
                    {
                        return false;
                    }

                    totalMs += segMs;
                    if (totalMs > (double)PureSleepMaxClampedSec * 1000.0)
                    {
                        totalMs = (double)PureSleepMaxClampedSec * 1000.0;
                    }
                    matchedSegments++;
                }

                if (matchedSegments == 0 || totalMs <= 0.0) return false;

                int totalSec = (int)Math.Ceiling(totalMs / 1000.0);
                if (totalSec < 1) totalSec = 1;
                if (totalSec > PureSleepMaxClampedSec) totalSec = PureSleepMaxClampedSec;
                sleepSeconds = totalSec;
                return true;
            }
            catch
            {
                sleepSeconds = 0;
                return false;
            }
        }

        private static string StripTrailingNullSinks(string stmt)
        {
            string cur = stmt != null ? stmt.Trim() : "";
            for (int iter = 0; iter < 4 && cur.Length > 0; iter++)
            {
                Match m = TrailingNullSinkRegex.Match(cur);
                if (!m.Success) break;
                // Do not match append redirection (">>") as a null sink
                if (m.Index > 0 && cur[m.Index] == '>' && cur[m.Index - 1] == '>') break;
                cur = cur.Substring(0, m.Index).Trim();
            }
            return cur;
        }

        private static bool TryParseSinglePureSleepMs(string core, out double segmentMs)
        {
            segmentMs = 0.0;
            if (string.IsNullOrEmpty(core)) return false;

            Match mStart = PureStartSleepRegex.Match(core);
            if (mStart.Success)
            {
                Group gSec = mStart.Groups["sec"];
                if (!gSec.Success) gSec = mStart.Groups["pos"];
                if (gSec.Success)
                {
                    double secs;
                    if (!double.TryParse(gSec.Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out secs) ||
                        double.IsNaN(secs) || double.IsInfinity(secs) || secs <= 0.0)
                    {
                        return false;
                    }
                    if (secs > (double)PureSleepMaxClampedSec) secs = (double)PureSleepMaxClampedSec;
                    segmentMs = secs * 1000.0;
                    return true;
                }

                Group gMs = mStart.Groups["ms"];
                if (gMs.Success)
                {
                    double msVal;
                    if (!double.TryParse(gMs.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out msVal) ||
                        double.IsNaN(msVal) || double.IsInfinity(msVal) || msVal <= 0.0)
                    {
                        return false;
                    }
                    if (msVal > (double)PureSleepMaxClampedSec * 1000.0) msVal = (double)PureSleepMaxClampedSec * 1000.0;
                    segmentMs = msVal;
                    return true;
                }

                return false;
            }

            Match mTimeout = PureTimeoutRegex.Match(core);
            if (mTimeout.Success)
            {
                Group gSec = mTimeout.Groups["sec"];
                if (!gSec.Success) gSec = mTimeout.Groups["sec2"];
                double secs;
                if (!gSec.Success ||
                    !double.TryParse(gSec.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out secs) ||
                    double.IsNaN(secs) || double.IsInfinity(secs) || secs <= 0.0)
                {
                    return false;
                }
                if (secs > (double)PureSleepMaxClampedSec) secs = (double)PureSleepMaxClampedSec;
                segmentMs = secs * 1000.0;
                return true;
            }

            Match mThread = PureThreadSleepRegex.Match(core);
            if (mThread.Success)
            {
                double msVal;
                if (!double.TryParse(mThread.Groups["ms"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out msVal) ||
                    double.IsNaN(msVal) || double.IsInfinity(msVal) || msVal <= 0.0)
                {
                    return false;
                }
                if (msVal > (double)PureSleepMaxClampedSec * 1000.0) msVal = (double)PureSleepMaxClampedSec * 1000.0;
                segmentMs = msVal;
                return true;
            }

            Match mPing = PurePingLocalhostRegex.Match(core);
            if (mPing.Success)
            {
                Group gCnt = mPing.Groups["cnt1"];
                if (!gCnt.Success) gCnt = mPing.Groups["cnt2"];
                double cnt;
                if (!gCnt.Success ||
                    !double.TryParse(gCnt.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out cnt) ||
                    double.IsNaN(cnt) || double.IsInfinity(cnt) || cnt <= 0.0)
                {
                    return false;
                }
                double pingSecs = cnt > 1.0 ? (cnt - 1.0) : 1.0;
                if (pingSecs > (double)PureSleepMaxClampedSec) pingSecs = (double)PureSleepMaxClampedSec;
                segmentMs = pingSecs * 1000.0;
                return true;
            }

            return false;
        }

        private static bool SafeCheckSteering(Func<bool> hasSteeringCallback)
        {
            if (hasSteeringCallback == null) return false;
            try
            {
                return hasSteeringCallback();
            }
            catch
            {
                return false;
            }
        }

        private static string SafeGetForegroundProcessAndTitle()
        {
            try
            {
                return ScreenAndUia.GetForegroundProcessAndTitle() ?? "";
            }
            catch
            {
                return "";
            }
        }

        private static double SafeComputeGrayThumbMad(byte[] thumbA, byte[] thumbB)
        {
            if (thumbA == null || thumbB == null || thumbA.Length == 0 || thumbA.Length != thumbB.Length)
            {
                return 0.0;
            }
            try
            {
                double mad = ScreenAndUia.ComputeGrayThumbMad(thumbA, thumbB);
                if (double.IsNaN(mad) || double.IsInfinity(mad) || mad < 0.0) return 0.0;
                return mad;
            }
            catch
            {
                return 0.0;
            }
        }

        private static void LogWaitForUiDone(
            string normCond,
            bool conditionMet,
            bool wokeBySteering,
            long elapsedMs,
            double maxMad)
        {
            TrayLogger.Log(string.Format(
                CultureInfo.InvariantCulture,
                "WAIT_FOR_UI_DONE cond={0} met={1} steered={2} elapsed_ms={3} max_mad={4:0.00}",
                normCond,
                conditionMet,
                wokeBySteering,
                elapsedMs,
                maxMad));
        }

        private static bool TryRunInterruptibleQuickOcr(
            int maxChars,
            int ocrHardBudgetMs,
            Func<bool> hasSteeringCallback,
            CancellationToken cancel,
            out string ocrText,
            out bool wokeBySteering,
            out bool cancelled)
        {
            ocrText = "";
            wokeBySteering = false;
            cancelled = false;

            if (cancel.IsCancellationRequested)
            {
                cancelled = true;
                return false;
            }
            if (SafeCheckSteering(hasSteeringCallback))
            {
                wokeBySteering = true;
                return false;
            }

            int effectiveBudgetMs = ocrHardBudgetMs;
            if (effectiveBudgetMs < 120) effectiveBudgetMs = 120;
            if (effectiveBudgetMs > WaitOcrHardBudgetMs) effectiveBudgetMs = WaitOcrHardBudgetMs;

            var box = new QuickOcrResultBox();
            InterruptibleOcrGate gate = null;
            bool workerQueued = false;
            try
            {
                gate = new InterruptibleOcrGate(cancel);
                CancellationToken ocrToken = gate.Token;
                InterruptibleOcrGate localGate = gate;

                ThreadPool.QueueUserWorkItem(delegate(object state)
                {
                    try
                    {
                        box.Text = ScreenAndUia.CaptureForegroundQuickOcrSummary(maxChars, ocrToken) ?? "";
                    }
                    catch
                    {
                        box.Text = "";
                    }
                    finally
                    {
                        localGate.SignalAndReleaseWorker();
                    }
                });
                workerQueued = true;

                bool completed = gate.Wait(
                    effectiveBudgetMs,
                    hasSteeringCallback,
                    cancel,
                    out wokeBySteering,
                    out cancelled);

                if (cancelled || wokeBySteering)
                {
                    gate.CancelWork();
                    return false;
                }

                if (completed)
                {
                    ocrText = box.Text ?? "";
                    return true;
                }

                gate.CancelWork();
                ocrText = box.Text ?? "";
                return !string.IsNullOrEmpty(ocrText);
            }
            catch
            {
                ocrText = "";
                return false;
            }
            finally
            {
                if (gate != null)
                {
                    if (!workerQueued) gate.SignalAndReleaseWorker();
                    gate.ReleaseCaller();
                }
            }
        }

        public static string WaitForUiChange(
            int timeoutSec,
            string expectCondition,
            string expectText,
            Func<bool> hasSteeringCallback,
            CancellationToken cancel,
            out bool wokeBySteering,
            out bool conditionMet,
            out long elapsedMs)
        {
            wokeBySteering = false;
            conditionMet = false;
            elapsedMs = 0L;

            int clampedSec = timeoutSec <= 0 ? WaitDefaultTimeoutSec : timeoutSec;
            if (clampedSec < WaitMinTimeoutSec) clampedSec = WaitMinTimeoutSec;
            if (clampedSec > WaitMaxTimeoutSec) clampedSec = WaitMaxTimeoutSec;

            string needle = expectText != null ? expectText.Trim() : "";
            string rawCond = expectCondition != null ? expectCondition.Trim().ToLowerInvariant() : "";
            string normCond;
            if (rawCond == "queue_cleared" || rawCond == "stop_gone")
            {
                normCond = rawCond;
            }
            else if (rawCond == "text_appeared" && needle.Length > 0)
            {
                normCond = "text_appeared";
            }
            else
            {
                normCond = "screen_change";
            }

            Stopwatch sw = Stopwatch.StartNew();
            double maxMad = 0.0;

            if (cancel.IsCancellationRequested)
            {
                elapsedMs = sw.ElapsedMilliseconds;
                LogWaitForUiDone(normCond, false, false, elapsedMs, maxMad);
                return "wait_cancelled: elapsed_ms=" + elapsedMs;
            }
            if (SafeCheckSteering(hasSteeringCallback))
            {
                wokeBySteering = true;
                elapsedMs = sw.ElapsedMilliseconds;
                LogWaitForUiDone(normCond, false, true, elapsedMs, maxMad);
                return "wait_preempted_by_user_steering: elapsed_ms=" + elapsedMs;
            }

            string baseFg = SafeGetForegroundProcessAndTitle();
            byte[] baseThumb = CaptureReadingScrollThumb64x48();

            if (cancel.IsCancellationRequested)
            {
                elapsedMs = sw.ElapsedMilliseconds;
                LogWaitForUiDone(normCond, false, false, elapsedMs, maxMad);
                return "wait_cancelled: elapsed_ms=" + elapsedMs;
            }
            if (SafeCheckSteering(hasSteeringCallback))
            {
                wokeBySteering = true;
                elapsedMs = sw.ElapsedMilliseconds;
                LogWaitForUiDone(normCond, false, true, elapsedMs, maxMad);
                return "wait_preempted_by_user_steering: elapsed_ms=" + elapsedMs;
            }

            long timeoutMs = (long)clampedSec * 1000L;
            long effectiveOcrIntervalMs = timeoutMs < (long)WaitOcrIntervalMs
                ? Math.Max(450L, timeoutMs / 2L)
                : (long)WaitOcrIntervalMs;
            long lastMadCheckMs = 0L;
            long lastOcrCheckMs = 0L;
            bool needOcrCondition = normCond != "screen_change";
            string extraDetail = "";
            string lastSignalSummary = "";

            while (true)
            {
                if (cancel.IsCancellationRequested)
                {
                    elapsedMs = sw.ElapsedMilliseconds;
                    LogWaitForUiDone(normCond, false, false, elapsedMs, maxMad);
                    return "wait_cancelled: elapsed_ms=" + elapsedMs;
                }
                if (SafeCheckSteering(hasSteeringCallback))
                {
                    wokeBySteering = true;
                    elapsedMs = sw.ElapsedMilliseconds;
                    LogWaitForUiDone(normCond, false, true, elapsedMs, maxMad);
                    return "wait_preempted_by_user_steering: elapsed_ms=" + elapsedMs;
                }

                long nowMs = sw.ElapsedMilliseconds;
                if (nowMs >= timeoutMs)
                {
                    break;
                }

                bool triggerOcrNow = false;
                string curFg = baseFg;
                byte[] curThumb = null;
                double currentMad = 0.0;
                bool fgChanged = false;

                if (nowMs - lastMadCheckMs >= (long)WaitMadIntervalMs)
                {
                    lastMadCheckMs = nowMs;
                    curFg = SafeGetForegroundProcessAndTitle();
                    fgChanged = !string.IsNullOrEmpty(curFg) &&
                        !string.IsNullOrEmpty(baseFg) &&
                        !string.Equals(curFg, baseFg, StringComparison.Ordinal);

                    curThumb = CaptureReadingScrollThumb64x48();
                    if (baseThumb != null && curThumb != null && baseThumb.Length == curThumb.Length)
                    {
                        currentMad = SafeComputeGrayThumbMad(baseThumb, curThumb);
                        if (currentMad > maxMad) maxMad = currentMad;
                    }
                    else if (baseThumb == null && curThumb != null)
                    {
                        baseThumb = curThumb;
                    }

                    if (!needOcrCondition)
                    {
                        if (fgChanged || currentMad >= WaitScreenChangeMadThreshold)
                        {
                            conditionMet = true;
                            extraDetail = fgChanged
                                ? (" fg=" + SecurityPolicy.SanitizeWindowDescForLog(curFg))
                                : string.Format(CultureInfo.InvariantCulture, " mad={0:0.00}", currentMad);
                            break;
                        }
                    }
                    else if ((currentMad >= WaitScreenChangeMadThreshold || fgChanged) &&
                             (nowMs - lastOcrCheckMs >= 400L))
                    {
                        triggerOcrNow = true;
                    }
                }

                if (needOcrCondition && !triggerOcrNow && (nowMs - lastOcrCheckMs >= effectiveOcrIntervalMs))
                {
                    triggerOcrNow = true;
                }

                if (triggerOcrNow)
                {
                    long remainingBeforeOcrMs = timeoutMs - sw.ElapsedMilliseconds;
                    if (remainingBeforeOcrMs < 120L)
                    {
                        triggerOcrNow = false;
                    }
                }

                if (triggerOcrNow)
                {
                    long remainingForOcrMs = timeoutMs - sw.ElapsedMilliseconds;
                    int dynamicOcrBudgetMs = Math.Min(
                        WaitOcrHardBudgetMs,
                        Math.Max(120, (int)Math.Min((long)int.MaxValue, remainingForOcrMs)));

                    string ocrText;
                    bool ocrSteered;
                    bool ocrCancelled;
                    TryRunInterruptibleQuickOcr(
                        WaitOcrMaxChars,
                        dynamicOcrBudgetMs,
                        hasSteeringCallback,
                        cancel,
                        out ocrText,
                        out ocrSteered,
                        out ocrCancelled);

                    if (ocrCancelled)
                    {
                        elapsedMs = sw.ElapsedMilliseconds;
                        LogWaitForUiDone(normCond, false, false, elapsedMs, maxMad);
                        return "wait_cancelled: elapsed_ms=" + elapsedMs;
                    }
                    if (ocrSteered)
                    {
                        wokeBySteering = true;
                        elapsedMs = sw.ElapsedMilliseconds;
                        LogWaitForUiDone(normCond, false, true, elapsedMs, maxMad);
                        return "wait_preempted_by_user_steering: elapsed_ms=" + elapsedMs;
                    }

                    lastOcrCheckMs = sw.ElapsedMilliseconds;
                    string fgForSignals = !string.IsNullOrEmpty(curFg) ? curFg : SafeGetForegroundProcessAndTitle();

                    UiStateSignals signals = null;
                    try
                    {
                        signals = ScreenAndUia.AnalyzeUiStateSignals(
                            fgForSignals ?? "",
                            ocrText ?? "",
                            new List<UiMark>());
                    }
                    catch
                    {
                        signals = null;
                    }

                    if (signals != null && !string.IsNullOrEmpty(signals.SummaryLine))
                    {
                        lastSignalSummary = SecurityPolicy.ScrubSecretsForLog(signals.SummaryLine);
                    }

                    bool metNow = false;
                    if (normCond == "queue_cleared")
                    {
                        if (signals != null && !string.IsNullOrWhiteSpace(ocrText) && !signals.HasQueuedMessages)
                        {
                            metNow = true;
                        }
                    }
                    else if (normCond == "stop_gone")
                    {
                        if (signals != null && !string.IsNullOrWhiteSpace(ocrText) && !signals.IsAgentBusyGenerating)
                        {
                            metNow = true;
                        }
                    }
                    else if (normCond == "text_appeared")
                    {
                        if ((!string.IsNullOrEmpty(ocrText) &&
                             ocrText.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0) ||
                            (!string.IsNullOrEmpty(fgForSignals) &&
                             fgForSignals.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            metNow = true;
                        }
                    }

                    if (metNow)
                    {
                        conditionMet = true;
                        extraDetail = " ocr_verified=True";
                        break;
                    }

                    // Advance baseline after visual change so subsequent MAD detects incremental progress
                    if (currentMad >= WaitScreenChangeMadThreshold && curThumb != null)
                    {
                        baseThumb = curThumb;
                    }
                    if (fgChanged && !string.IsNullOrEmpty(curFg))
                    {
                        baseFg = curFg;
                    }
                }

                long remainingMs = timeoutMs - sw.ElapsedMilliseconds;
                if (remainingMs <= 0L)
                {
                    break;
                }
                int sleepMs = remainingMs < (long)WaitPollIntervalMs ? (int)remainingMs : WaitPollIntervalMs;
                if (SleepCancellable(sleepMs, cancel))
                {
                    elapsedMs = sw.ElapsedMilliseconds;
                    LogWaitForUiDone(normCond, false, false, elapsedMs, maxMad);
                    return "wait_cancelled: elapsed_ms=" + elapsedMs;
                }
            }

            elapsedMs = sw.ElapsedMilliseconds;
            LogWaitForUiDone(normCond, conditionMet, wokeBySteering, elapsedMs, maxMad);

            string signalSuffix = string.IsNullOrEmpty(lastSignalSummary) ? "" : (" signals=" + lastSignalSummary);
            if (conditionMet)
            {
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "wait_for_ui_ok: cond={0} elapsed_ms={1} max_mad={2:0.00}{3}{4}",
                    normCond,
                    elapsedMs,
                    maxMad,
                    extraDetail,
                    signalSuffix);
            }

            return string.Format(
                CultureInfo.InvariantCulture,
                "wait_for_ui_timeout: cond={0} elapsed_ms={1} max_mad={2:0.00}{3}",
                normCond,
                elapsedMs,
                maxMad,
                signalSuffix);
        }

        // ==================== Hardened Cancelable RunShell ====================

        public static string RunShell(string command)
        {
            return RunShell(command, CancellationToken.None, null);
        }

        public static string RunShell(string command, CancellationToken cancel)
        {
            return RunShell(command, cancel, null);
        }

        public static string RunShell(
            string command,
            CancellationToken cancel,
            Func<bool> hasSteeringCallback)
        {
            if (string.IsNullOrEmpty(command)) return "error: empty command";
            if (cancel.IsCancellationRequested) return "shell_cancelled";

            // Pure sleep allowlist runs BEFORE SecurityPolicy.CheckShellCommandPolicy so pure wait
            // commands never spawn powershell.exe and never pay cold RegexOptions.Compiled JIT cost.
            int pureSleepSec;
            if (TryExtractPureSleepDelaySeconds(command, out pureSleepSec) && pureSleepSec >= 2)
            {
                int waitSec = pureSleepSec > ShellRedirectMaxWaitSec ? ShellRedirectMaxWaitSec : pureSleepSec;
                bool wokeBySteering;
                bool conditionMet;
                long waitElapsedMs;
                string waitRes = WaitForUiChange(
                    waitSec,
                    "screen_change",
                    null,
                    hasSteeringCallback,
                    cancel,
                    out wokeBySteering,
                    out conditionMet,
                    out waitElapsedMs);
                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "SHELL_SLEEP_REDIRECTED_TO_WAIT_FOR_UI requested_s={0} clamped_s={1} steered={2} met={3} elapsed_ms={4}",
                    pureSleepSec,
                    waitSec,
                    wokeBySteering,
                    conditionMet,
                    waitElapsedMs));
                return "shell_sleep_redirected_to_wait_for_ui: " + waitRes;
            }

            bool needsConfirm;
            string denyReason;
            bool allowed = SecurityPolicy.CheckShellCommandPolicy(command, out needsConfirm, out denyReason);
            if (!allowed)
            {
                if (!needsConfirm)
                {
                    return "error: " + (string.IsNullOrEmpty(denyReason) ? "shell_policy_denied" : denyReason);
                }

                Func<string, string, bool> confirmCb = ConfirmHighRiskAction;
                string title = string.IsNullOrEmpty(denyReason)
                    ? "Подтверждение команды PowerShell"
                    : ("Опасная команда: " + denyReason);
                string preview = command.Length > 320 ? (command.Substring(0, 320) + "...") : command;
                bool approved = false;
                if (confirmCb != null)
                {
                    try { approved = confirmCb(title, preview); }
                    catch { approved = false; }
                }
                if (!approved)
                {
                    return "error: user_denied_high_risk_shell";
                }
            }

            if (cancel.IsCancellationRequested) return "shell_cancelled";

            bool preemptOnSteering = hasSteeringCallback != null && ContainsSleepDirective(command);
            if (preemptOnSteering && SafeCheckSteering(hasSteeringCallback))
            {
                TrayLogger.Log("SHELL_PREEMPTED_BY_USER_STEERING elapsed_ms=0");
                return "shell_preempted_by_user_steering";
            }

            try
            {
                string psExe = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
                string wrapped =
                    "chcp 65001 > $null; $ProgressPreference='SilentlyContinue'; " +
                    "[Console]::InputEncoding = [System.Text.Encoding]::UTF8; " +
                    "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; " +
                    "$OutputEncoding = [System.Text.Encoding]::UTF8;\n" + command;
                string b64 = Convert.ToBase64String(Encoding.Unicode.GetBytes(wrapped));

                var psi = new ProcessStartInfo();
                psi.FileName = psExe;
                psi.Arguments = "-NoProfile -NonInteractive -OutputFormat Text -ExecutionPolicy Bypass -EncodedCommand " + b64;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;

                StripSensitiveEnvVars(psi);

                using (var p = Process.Start(psi))
                {
                    if (p == null) return "error: shell failed to start powershell";

                    var outLock = new object();
                    var errLock = new object();
                    var outSb = new StringBuilder();
                    var errSb = new StringBuilder();
                    var outGate = new TwoPartySignalGate();
                    var errGate = new TwoPartySignalGate();
                    bool outStarted = false;
                    bool errStarted = false;

                    try
                    {
                        p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                        {
                            if (e.Data == null)
                            {
                                outGate.SignalAndReleaseWorker();
                                return;
                            }
                            lock (outLock)
                            {
                                if (outSb.Length < ShellMaxOutputChars + 1024) outSb.AppendLine(e.Data);
                            }
                        };
                        p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                        {
                            if (e.Data == null)
                            {
                                errGate.SignalAndReleaseWorker();
                                return;
                            }
                            lock (errLock)
                            {
                                if (errSb.Length < 2400) errSb.AppendLine(e.Data);
                            }
                        };

                        p.BeginOutputReadLine();
                        outStarted = true;
                        p.BeginErrorReadLine();
                        errStarted = true;

                        bool exited = false;
                        bool cancelled = false;
                        bool steered = false;
                        int waitSliceMs = preemptOnSteering ? WaitPollIntervalMs : 100;
                        var sw = Stopwatch.StartNew();

                        while (true)
                        {
                            if (cancel.IsCancellationRequested)
                            {
                                cancelled = true;
                                break;
                            }
                            if (preemptOnSteering && SafeCheckSteering(hasSteeringCallback))
                            {
                                steered = true;
                                break;
                            }
                            if (p.WaitForExit(waitSliceMs))
                            {
                                exited = true;
                                break;
                            }
                            if (sw.ElapsedMilliseconds >= ShellTimeoutMs)
                            {
                                break;
                            }
                        }

                        if (!exited)
                        {
                            KillProcessTree(p);
                            try { p.CancelOutputRead(); } catch { }
                            try { p.CancelErrorRead(); } catch { }
                            if (cancelled) return "shell_cancelled";
                            if (steered)
                            {
                                TrayLogger.Log("SHELL_PREEMPTED_BY_USER_STEERING elapsed_ms=" + sw.ElapsedMilliseconds);
                                return "shell_preempted_by_user_steering";
                            }
                            return "error: shell_timeout";
                        }

                        outGate.Wait(400);
                        errGate.Wait(400);
                        try { p.CancelOutputRead(); } catch { }
                        try { p.CancelErrorRead(); } catch { }

                        string stdout;
                        string stderr;
                        lock (outLock) { stdout = outSb.ToString().Trim(); }
                        lock (errLock) { stderr = errSb.ToString().Trim(); }

                        stdout = ScrubSecretsPreservingNewlines(stdout);
                        stderr = ScrubSecretsPreservingNewlines(stderr);

                        string combined = ("rc=" + p.ExitCode + "\n" + stdout + (string.IsNullOrEmpty(stderr) ? "" : "\nERR: " + stderr)).Trim();
                        return combined.Length > ShellMaxOutputChars ? combined.Substring(0, ShellMaxOutputChars) : combined;
                    }
                    finally
                    {
                        if (!outStarted) outGate.SignalAndReleaseWorker();
                        if (!errStarted) errGate.SignalAndReleaseWorker();
                        outGate.ReleaseCaller();
                        errGate.ReleaseCaller();
                    }
                }
            }
            catch (Exception ex)
            {
                if (cancel.IsCancellationRequested) return "shell_cancelled";
                return "error: shell: " + ex.Message;
            }
        }

        private static readonly string[] SensitiveEnvKeySubstrings = new string[]
        {
            "API_KEY",
            "APIKEY",
            "SECRET",
            "TOKEN",
            "PASSWORD",
            "PASSWD",
            "CREDENTIAL",
            "AUTH",
            "BEARER",
            "PRIVATE",
            "COOKIE",
            "SESSION",
            "JWT",
            "HF_TOKEN"
        };

        private static readonly string[] SensitiveEnvKeyPrefixes = new string[]
        {
            "AWS_",
            "ANTHROPIC_",
            "OPENAI_",
            "OPENROUTER_",
            "DEEPSEEK_",
            "GH_",
            "GITHUB_",
            "TELEGRAM_",
            "DISCORD_"
        };

        internal static void StripSensitiveEnvVars(ProcessStartInfo psi)
        {
            if (psi == null) return;
            try
            {
                var toRemove = new List<string>(24);
                foreach (DictionaryEntry de in psi.EnvironmentVariables)
                {
                    string key = de.Key as string;
                    if (string.IsNullOrEmpty(key)) continue;
                    if (IsSensitiveEnvKey(key))
                    {
                        toRemove.Add(key);
                    }
                }
                for (int i = 0; i < toRemove.Count; i++)
                {
                    try { psi.EnvironmentVariables.Remove(toRemove[i]); } catch { }
                }
            }
            catch { }
        }

        private static bool IsSensitiveEnvKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            if (string.Equals(key, "SESSIONNAME", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(key, "GEMINI_API_KEY", StringComparison.OrdinalIgnoreCase)) return true;

            for (int i = 0; i < SensitiveEnvKeySubstrings.Length; i++)
            {
                if (key.IndexOf(SensitiveEnvKeySubstrings[i], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            for (int i = 0; i < SensitiveEnvKeyPrefixes.Length; i++)
            {
                if (key.StartsWith(SensitiveEnvKeyPrefixes[i], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static string ScrubSecretsPreservingNewlines(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string normalized = text.Replace("\r\n", "\n").Replace("\r", "\n");
            if (normalized.IndexOf('\n') < 0)
            {
                return SecurityPolicy.ScrubSecretsForLog(normalized);
            }

            string[] lines = normalized.Split('\n');
            var sb = new StringBuilder(normalized.Length);
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) sb.Append('\n');
                if (lines[i].Length > 0)
                {
                    sb.Append(SecurityPolicy.ScrubSecretsForLog(lines[i]));
                }
            }
            return sb.ToString();
        }

        private static void KillProcessTree(Process p)
        {
            if (p == null) return;
            int pid = 0;
            try { pid = p.Id; } catch { }

            if (pid > 0 && (uint)pid != CurrentPid)
            {
                KillDescendantProcessesNative((uint)pid);
            }

            try
            {
                if (!p.HasExited) p.Kill();
            }
            catch { }
        }

        private static void KillDescendantProcessesNative(uint rootPid)
        {
            IntPtr snap = IntPtr.Zero;
            try
            {
                snap = CreateToolhelp32Snapshot(Th32csSnapProcess, 0u);
                if (snap == IntPtr.Zero || snap == InvalidFindHandle) return;

                var childrenByParent = new Dictionary<uint, List<uint>>(64);
                PROCESSENTRY32W pe = new PROCESSENTRY32W();
                pe.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W));

                if (Process32FirstW(snap, ref pe))
                {
                    do
                    {
                        uint procId = pe.th32ProcessID;
                        uint parentId = pe.th32ParentProcessID;
                        if (procId != 0u && procId != 4u && procId != parentId)
                        {
                            List<uint> list;
                            if (!childrenByParent.TryGetValue(parentId, out list))
                            {
                                list = new List<uint>(4);
                                childrenByParent[parentId] = list;
                            }
                            list.Add(procId);
                        }
                    }
                    while (Process32NextW(snap, ref pe));
                }

                var descendants = new List<uint>(8);
                var visited = new HashSet<uint>();
                var queue = new Queue<uint>();
                visited.Add(rootPid);
                queue.Enqueue(rootPid);

                while (queue.Count > 0)
                {
                    uint cur = queue.Dequeue();
                    List<uint> kids;
                    if (!childrenByParent.TryGetValue(cur, out kids)) continue;
                    for (int i = 0; i < kids.Count; i++)
                    {
                        uint kid = kids[i];
                        if (kid == CurrentPid || !visited.Add(kid)) continue;
                        descendants.Add(kid);
                        queue.Enqueue(kid);
                    }
                }

                for (int i = descendants.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        using (Process child = Process.GetProcessById((int)descendants[i]))
                        {
                            if (!child.HasExited) child.Kill();
                        }
                    }
                    catch { }
                }
            }
            catch { }
            finally
            {
                if (snap != IntPtr.Zero && snap != InvalidFindHandle)
                {
                    try { CloseToolhelpHandle(snap); } catch { }
                }
            }
        }

        // ==================== Native Power Tools: BrowserControl, FileOps, SystemControl ====================

        public static bool IsTrappedSpecialBrowserTabTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return false;
            string trimmed = title.Trim();
            for (int i = 0; i < TrappedSpecialBrowserTabMarkers.Length; i++)
            {
                if (trimmed.IndexOf(TrappedSpecialBrowserTabMarkers[i], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        public static bool PasteTextPreserveClipboard(string text, bool pressEnter, out bool uipiBlocked)
        {
            uipiBlocked = false;
            string payload = text ?? "";
            bool delivered = true;

            if (payload.Length > 0)
            {
                delivered = PasteViaStaClipboard(payload, out uipiBlocked);
                if (uipiBlocked || !delivered)
                {
                    return false;
                }
            }

            if (pressEnter)
            {
                string enterRes = SendHotkey("enter");
                if (enterRes.StartsWith("uipi_blocked_", StringComparison.Ordinal))
                {
                    uipiBlocked = true;
                    return false;
                }
            }

            return delivered;
        }

        public static string BrowserControl(string action, int tabIndex, string urlOrText, long hwnd, CancellationToken cancel)
        {
            if (cancel.IsCancellationRequested) return "browser_cancelled";
            if (string.IsNullOrEmpty(action)) return "error: empty browser action";

            string act = action.Trim().ToLowerInvariant();
            string argText = urlOrText != null ? urlOrText.Trim() : "";

            // Validate navigation inputs BEFORE touching focus or sending any keys
            if ((act == "navigate" || act == "open_url" || act == "goto" || act == "url") ||
                ((act == "new_tab" || act == "новая_вкладка") && argText.Length > 0))
            {
                if (argText.Length == 0) return "error: empty url";
                string navDeny;
                if (!SecurityPolicy.ValidateBrowserNavigationInput(argText, out navDeny))
                {
                    return "error: browser_nav_blocked: " + (string.IsNullOrEmpty(navDeny) ? "unsafe_input" : navDeny);
                }
            }

            if ((act == "close_tab" || act == "закрыть_вкладку") && tabIndex >= 9)
            {
                return "error: tab_index_gt_8_requires_click";
            }

            IntPtr browserHwnd = IntPtr.Zero;
            if (hwnd != 0)
            {
                string focusRes = FocusWindow("", 1, hwnd);
                if (focusRes.StartsWith("window_not_found", StringComparison.Ordinal) ||
                    focusRes.StartsWith("verify_failed", StringComparison.Ordinal) ||
                    focusRes.StartsWith("uipi_blocked_", StringComparison.Ordinal) ||
                    focusRes.StartsWith("error:", StringComparison.Ordinal))
                {
                    return focusRes;
                }
                try { browserHwnd = new IntPtr(hwnd); } catch { }
                if (SleepCancellable(35, cancel)) return "browser_cancelled";
            }
            else
            {
                // NEVER send blind Ctrl+W / Ctrl+T / browser shortcuts to a non-browser window!
                string ensureErr;
                browserHwnd = EnsureActiveBrowserHwnd(cancel, out ensureErr);
                if (browserHwnd == IntPtr.Zero)
                {
                    return string.IsNullOrEmpty(ensureErr) ? "error: no_active_browser" : ensureErr;
                }
            }

            if (act == "switch_tab" || act == "tab" || act == "вкладка")
            {
                string sub = argText.ToLowerInvariant();
                int idx = tabIndex;
                if (idx == 0 && sub.Length > 0)
                {
                    int parsed;
                    if (int.TryParse(sub, out parsed))
                    {
                        idx = parsed;
                    }
                }

                string hk;
                if (sub == "next" || sub == "следующая")
                {
                    hk = "ctrl+pagedown";
                }
                else if (sub == "prev" || sub == "previous" || sub == "предыдущая")
                {
                    hk = "ctrl+pageup";
                }
                else if (sub == "last" || sub == "последняя" || idx == -1 || idx >= 9)
                {
                    hk = "ctrl+9";
                }
                else if (sub == "first" || sub == "первая")
                {
                    hk = "ctrl+1";
                }
                else if (idx >= 1 && idx <= 8)
                {
                    hk = "ctrl+" + idx;
                }
                else
                {
                    hk = "ctrl+pagedown";
                }

                string r = SendHotkey(hk);
                if (r.StartsWith("uipi_blocked_", StringComparison.Ordinal) || r.StartsWith("error:", StringComparison.Ordinal))
                {
                    return r;
                }
                return "browser_switch_tab: " + hk;
            }

            if (act == "next_tab")
            {
                string r = SendHotkey("ctrl+pagedown");
                return r.StartsWith("uipi_blocked_", StringComparison.Ordinal) ? r : "browser_next_tab";
            }

            if (act == "prev_tab" || act == "previous_tab")
            {
                string r = SendHotkey("ctrl+pageup");
                return r.StartsWith("uipi_blocked_", StringComparison.Ordinal) ? r : "browser_prev_tab";
            }

            if (act == "close_tab" || act == "закрыть_вкладку")
            {
                if (tabIndex >= 1 && tabIndex <= 8)
                {
                    string rSw = SendHotkey("ctrl+" + tabIndex);
                    if (rSw.StartsWith("uipi_blocked_", StringComparison.Ordinal)) return rSw;
                    if (SleepCancellable(45, cancel)) return "browser_cancelled";
                }
                else if (tabIndex == -1)
                {
                    string rSw = SendHotkey("ctrl+9");
                    if (rSw.StartsWith("uipi_blocked_", StringComparison.Ordinal)) return rSw;
                    if (SleepCancellable(45, cancel)) return "browser_cancelled";
                }

                string r = SendHotkey("ctrl+w");
                return r.StartsWith("uipi_blocked_", StringComparison.Ordinal) ? r : "browser_close_tab";
            }

            if (act == "reopen_tab" || act == "restore_tab")
            {
                string r = SendHotkey("ctrl+shift+t");
                return r.StartsWith("uipi_blocked_", StringComparison.Ordinal) ? r : "browser_reopen_tab";
            }

            if (act == "new_tab" || act == "новая_вкладка")
            {
                if (argText.Length > 0)
                {
                    return NavigateBrowserReliable(browserHwnd, argText, true, cancel);
                }
                string r = SendHotkey("ctrl+t");
                return r.StartsWith("uipi_blocked_", StringComparison.Ordinal) ? r : "browser_new_tab";
            }

            if (act == "navigate" || act == "open_url" || act == "goto" || act == "url")
            {
                if (argText.Length == 0) return "error: empty url";
                return NavigateBrowserReliable(browserHwnd, argText, false, cancel);
            }

            if (act == "get_url" || act == "current_url")
            {
                // First try zero-clipboard, zero-Esc UIA3 address bar extraction
                try
                {
                    string uiaUrl = ScreenAndUia.TryGetBrowserAddressBarUrl(browserHwnd);
                    if (!string.IsNullOrEmpty(uiaUrl))
                    {
                        string trimmedUrl = uiaUrl.Trim();
                        if (trimmedUrl.Length > 0)
                        {
                            return "browser_url: " + trimmedUrl;
                        }
                    }
                }
                catch { }

                return BrowserGetUrlPreserveClipboard(cancel);
            }

            if (act == "back" || act == "назад")
            {
                string r = SendHotkey("alt+left");
                return r.StartsWith("uipi_blocked_", StringComparison.Ordinal) ? r : "browser_back";
            }

            if (act == "forward" || act == "вперёд" || act == "вперед")
            {
                string r = SendHotkey("alt+right");
                return r.StartsWith("uipi_blocked_", StringComparison.Ordinal) ? r : "browser_forward";
            }

            if (act == "reload" || act == "refresh" || act == "обновить")
            {
                string r = SendHotkey("f5");
                return r.StartsWith("uipi_blocked_", StringComparison.Ordinal) ? r : "browser_reload";
            }

            if (act == "find" || act == "search" || act == "поиск" || act == "найти")
            {
                string r1 = SendHotkey("ctrl+f");
                if (r1.StartsWith("uipi_blocked_", StringComparison.Ordinal)) return r1;
                if (argText.Length > 0)
                {
                    if (SleepCancellable(55, cancel)) return "browser_cancelled";
                    string r2 = TypeText(argText, true);
                    if (r2.StartsWith("uipi_blocked_", StringComparison.Ordinal)) return r2;
                    return "browser_find: " + argText;
                }
                return "browser_find";
            }

            if (act == "address_bar" || act == "focus_url")
            {
                string r = SendHotkey("ctrl+l");
                return r.StartsWith("uipi_blocked_", StringComparison.Ordinal) ? r : "browser_address_bar";
            }

            return "error: unknown_browser_action: " + action;
        }

        private static bool IsChromiumProfileBrowserProcess(string proc)
        {
            if (string.IsNullOrEmpty(proc)) return false;
            string p = proc.Trim().ToLowerInvariant();
            if (p.EndsWith(".exe", StringComparison.Ordinal))
            {
                p = p.Substring(0, p.Length - 4);
            }
            return p == "chrome" ||
                   p == "msedge" ||
                   p == "opera" ||
                   p == "brave" ||
                   p == "vivaldi" ||
                   p == "chromium";
        }

        private static bool IsNonNavigableTrappedTab(string proc, string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return false;
            string low = title.Trim().ToLowerInvariant();
            if (low.IndexOf("gx corner", StringComparison.Ordinal) >= 0)
            {
                return true;
            }
            string p = (proc ?? "").Trim().ToLowerInvariant();
            if (p.EndsWith(".exe", StringComparison.Ordinal))
            {
                p = p.Substring(0, p.Length - 4);
            }
            if (p == "opera" &&
                (low.IndexOf("speed dial", StringComparison.Ordinal) >= 0 ||
                 low.IndexOf("экспресс-панель", StringComparison.Ordinal) >= 0 ||
                 low.IndexOf("экспресс панель", StringComparison.Ordinal) >= 0))
            {
                return true;
            }
            return false;
        }

        private static string NavigateBrowserReliable(
            IntPtr browserHwnd,
            string argText,
            bool openNewTabExplicit,
            CancellationToken cancel)
        {
            if (cancel.IsCancellationRequested) return "browser_cancelled";

            string browserProc = GetProcessNameSafe(browserHwnd);
            bool isChromiumProfileBrowser = IsChromiumProfileBrowserProcess(browserProc);
            bool isWindowResponsive = browserHwnd != IntPtr.Zero &&
                                      NativeMethods.IsWindow(browserHwnd) &&
                                      !NativeMethods.IsWindowHung(browserHwnd);

            if (isWindowResponsive && NativeMethods.GetForegroundWindow() != browserHwnd)
            {
                FocusHwnd(browserHwnd);
                if (SleepCancellable(35, cancel)) return "browser_cancelled";
            }

            bool isFocusedChromium = isChromiumProfileBrowser &&
                                     isWindowResponsive &&
                                     NativeMethods.GetForegroundWindow() == browserHwnd;

            string titleBefore = GetWindowTitleSafe(browserHwnd);
            bool wasTrappedBefore = IsTrappedSpecialBrowserTabTitle(titleBefore);
            bool needsTrappedEscape = !openNewTabExplicit &&
                                      wasTrappedBefore &&
                                      IsNonNavigableTrappedTab(browserProc, titleBefore);

            // Escape non-navigable special tabs (e.g., Opera GX "GX Corner") or open explicit new tab inside THIS exact window/profile
            if (openNewTabExplicit || needsTrappedEscape)
            {
                if (!openNewTabExplicit && needsTrappedEscape)
                {
                    TrayLogger.Log("BROWSER_ESCAPE_TRAPPED_TAB proc=" + browserProc + " trapped=True");
                }
                string rTab = SendHotkey("ctrl+t");
                if (rTab.StartsWith("uipi_blocked_", StringComparison.Ordinal)) return rTab;
                if (SleepCancellable(150, cancel)) return "browser_cancelled";
            }

            string rAddr = SendHotkey("ctrl+l");
            if (rAddr.StartsWith("uipi_blocked_", StringComparison.Ordinal)) return rAddr;
            if (SleepCancellable(90, cancel)) return "browser_cancelled";

            // Deliver UTF-8 URL atomically via clipboard-preserving Ctrl+V + Enter (100% immune to RU keyboard layout)
            bool uipiBlocked;
            bool pasted = PasteTextPreserveClipboard(argText, true, out uipiBlocked);
            if (uipiBlocked) return UipiBlockedMessage;
            if (!pasted)
            {
                string rFallbackType = TypeText(argText, true);
                if (rFallbackType.StartsWith("uipi_blocked_", StringComparison.Ordinal)) return rFallbackType;
            }

            if (SleepCancellable(360, cancel)) return "browser_cancelled";

            IntPtr activeHwnd = ResolveBrowserHwndAfterNav(browserHwnd);
            string titleAfter = GetWindowTitleSafe(activeHwnd);
            string uiaUrlAfter = TryGetBrowserAddressBarUrlSafe(activeHwnd);
            bool verified = IsBrowserNavigationVerified(argText, titleBefore, titleAfter, uiaUrlAfter, wasTrappedBefore);
            if (!verified)
            {
                for (int poll = 0; poll < 6; poll++)
                {
                    if (SleepCancellable(110, cancel)) return "browser_cancelled";
                    activeHwnd = ResolveBrowserHwndAfterNav(browserHwnd);
                    titleAfter = GetWindowTitleSafe(activeHwnd);
                    uiaUrlAfter = TryGetBrowserAddressBarUrlSafe(activeHwnd);
                    if (IsBrowserNavigationVerified(argText, titleBefore, titleAfter, uiaUrlAfter, wasTrappedBefore))
                    {
                        verified = true;
                        break;
                    }
                }
            }

            if (verified)
            {
                ScreenAndUia.InvalidateCaches();
                string prefix = openNewTabExplicit ? "browser_new_tab: " : "browser_navigate: ";
                return prefix + argText + " (verified)";
            }

            // Profile-preservation law: when a Chromium browser (chrome/msedge/opera/brave) is already focused and responsive,
            // retry cleanly inside THAT exact window via Ctrl+L + paste + Enter and NEVER hijack its profile via external Process.Start!
            bool stillFocusedResponsiveChromium = isFocusedChromium &&
                                                  NativeMethods.IsWindow(browserHwnd) &&
                                                  !NativeMethods.IsWindowHung(browserHwnd);
            if (stillFocusedResponsiveChromium)
            {
                if (NativeMethods.GetForegroundWindow() != browserHwnd)
                {
                    FocusHwnd(browserHwnd);
                    if (SleepCancellable(35, cancel)) return "browser_cancelled";
                }
                if (NativeMethods.GetForegroundWindow() == browserHwnd && !NativeMethods.IsWindowHung(browserHwnd))
                {
                    string rAddrRetry = SendHotkey("ctrl+l");
                    if (rAddrRetry.StartsWith("uipi_blocked_", StringComparison.Ordinal)) return rAddrRetry;
                    if (SleepCancellable(90, cancel)) return "browser_cancelled";

                    bool retryUipi;
                    bool retryPasted = PasteTextPreserveClipboard(argText, true, out retryUipi);
                    if (retryUipi) return UipiBlockedMessage;
                    if (!retryPasted)
                    {
                        string rRetryType = TypeText(argText, true);
                        if (rRetryType.StartsWith("uipi_blocked_", StringComparison.Ordinal)) return rRetryType;
                    }

                    if (SleepCancellable(380, cancel)) return "browser_cancelled";
                    for (int poll = 0; poll < 4; poll++)
                    {
                        activeHwnd = ResolveBrowserHwndAfterNav(browserHwnd);
                        titleAfter = GetWindowTitleSafe(activeHwnd);
                        uiaUrlAfter = TryGetBrowserAddressBarUrlSafe(activeHwnd);
                        if (IsBrowserNavigationVerified(argText, titleBefore, titleAfter, uiaUrlAfter, wasTrappedBefore))
                        {
                            ScreenAndUia.InvalidateCaches();
                            string prefixRetry = openNewTabExplicit ? "browser_new_tab: " : "browser_navigate: ";
                            return prefixRetry + argText + " (verified)";
                        }
                        if (poll < 3 && SleepCancellable(110, cancel)) return "browser_cancelled";
                    }

                    if (NativeMethods.IsWindow(browserHwnd) &&
                        !NativeMethods.IsWindowHung(browserHwnd) &&
                        NativeMethods.GetForegroundWindow() == browserHwnd)
                    {
                        ScreenAndUia.InvalidateCaches();
                        TrayLogger.Log(
                            "BROWSER_NAV_PROFILE_PRESERVED proc=" + browserProc +
                            " hwnd=" + browserHwnd.ToInt64() +
                            " action=" + (openNewTabExplicit ? "new_tab" : "navigate"));
                        if (IsNonNavigableTrappedTab(browserProc, titleAfter))
                        {
                            return "browser_navigate_unverified: still on trapped_tab";
                        }
                        string inWinPrefix = openNewTabExplicit ? "browser_new_tab: " : "browser_navigate: ";
                        return inWinPrefix + argText + " (in_window)";
                    }
                }
            }

            // Fallback external exe launch ONLY when no Chromium browser stayed focused/responsive
            string safeLaunchUrl = BuildSafeBrowserLaunchUrl(argText);
            string exePath = GetProcessImagePathSafe(activeHwnd);
            if (string.IsNullOrEmpty(exePath) && activeHwnd != browserHwnd)
            {
                exePath = GetProcessImagePathSafe(browserHwnd);
            }

            if (!string.IsNullOrEmpty(safeLaunchUrl) &&
                !string.IsNullOrEmpty(exePath) &&
                !IsUncPath(exePath) &&
                exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(exePath) &&
                IsBrowserProcessName(Path.GetFileNameWithoutExtension(exePath)))
            {
                string openDeny;
                if (SecurityPolicy.ValidateOpenAppTarget(exePath, exePath, safeLaunchUrl, out openDeny))
                {
                    try
                    {
                        NativeMethods.TryAllowSetForegroundWindow(NativeMethods.ASFW_ANY);
                        var psi = new ProcessStartInfo();
                        psi.FileName = exePath;
                        psi.Arguments = "-- \"" + safeLaunchUrl + "\"";
                        psi.UseShellExecute = false;
                        StripSensitiveEnvVars(psi);
                        using (Process launched = Process.Start(psi))
                        {
                        }

                        if (SleepCancellable(550, cancel)) return "browser_cancelled";

                        IntPtr postHwnd = ResolveBrowserHwndAfterNav(browserHwnd);
                        string postTitle = GetWindowTitleSafe(postHwnd);
                        if (IsActiveLoadingTitle(postTitle) || IsTrappedSpecialBrowserTabTitle(postTitle))
                        {
                            for (int poll = 0; poll < 4; poll++)
                            {
                                if (SleepCancellable(100, cancel)) return "browser_cancelled";
                                postHwnd = ResolveBrowserHwndAfterNav(browserHwnd);
                                postTitle = GetWindowTitleSafe(postHwnd);
                                if (!IsActiveLoadingTitle(postTitle) && !IsTrappedSpecialBrowserTabTitle(postTitle)) break;
                            }
                        }

                        string postUrl = TryGetBrowserAddressBarUrlSafe(postHwnd);
                        ScreenAndUia.InvalidateCaches();

                        bool postTrapped = IsTrappedSpecialBrowserTabTitle(postTitle) || IsTrappedSpecialBrowserTabUrl(postUrl);
                        bool postTitleChanged = !string.IsNullOrWhiteSpace(postTitle) &&
                                                !string.Equals(titleBefore ?? "", postTitle, StringComparison.OrdinalIgnoreCase);
                        TrayLogger.Log(
                            "BROWSER_NAV_FALLBACK_LAUNCH exe=" + Path.GetFileName(exePath) +
                            " was_trapped=" + wasTrappedBefore +
                            " post_trapped=" + postTrapped +
                            " title_changed=" + postTitleChanged);

                        if (IsBrowserNavigationVerified(safeLaunchUrl, titleBefore, postTitle, postUrl, wasTrappedBefore) ||
                            !postTrapped)
                        {
                            string fbPrefix = openNewTabExplicit
                                ? "browser_new_tab_fallback_launch: "
                                : "browser_navigate_fallback_launch: ";
                            return fbPrefix + safeLaunchUrl;
                        }

                        titleAfter = postTitle;
                    }
                    catch (Exception ex)
                    {
                        TrayLogger.Log("BROWSER_NAV_FALLBACK_ERR: " + ex.Message);
                    }
                }
            }

            ScreenAndUia.InvalidateCaches();
            if (IsTrappedSpecialBrowserTabTitle(titleAfter))
            {
                return "browser_navigate_unverified: still on trapped_tab";
            }
            return "browser_navigate_unverified: " + argText +
                   (string.IsNullOrEmpty(titleAfter) ? "" : (" (title_len=" + titleAfter.Length + ")"));
        }

        private static IntPtr ResolveBrowserHwndAfterNav(IntPtr originalHwnd)
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg != IntPtr.Zero &&
                NativeMethods.IsWindow(fg) &&
                !IsOwnProcessWindow(fg) &&
                IsBrowserProcessName(GetProcessNameSafe(fg)))
            {
                return fg;
            }
            return originalHwnd;
        }

        private static string TryGetBrowserAddressBarUrlSafe(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return "";
            try
            {
                return (ScreenAndUia.TryGetBrowserAddressBarUrl(hWnd) ?? "").Trim();
            }
            catch
            {
                return "";
            }
        }

        private static string GetProcessImagePathSafe(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return "";
            try
            {
                return NativeMethods.TryGetProcessExecutablePathByHwnd(hWnd) ?? "";
            }
            catch
            {
                return "";
            }
        }

        private static bool IsTrappedSpecialBrowserTabUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            string trimmed = url.Trim();
            if (trimmed.StartsWith("opera://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("chrome://newtab", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("edge://newtab", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("vivaldi://startpage", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("brave://newtab", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("about:newtab", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("about:home", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            Uri parsed;
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out parsed) && !string.IsNullOrEmpty(parsed.Host))
            {
                string host = parsed.Host.ToLowerInvariant();
                if (host == "gxcorner.games" || host.EndsWith(".gxcorner.games", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsActiveLoadingTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return true;
            string low = title.Trim().ToLowerInvariant();
            return low.IndexOf("загрузка", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("loading", StringComparison.Ordinal) >= 0 ||
                   low.StartsWith("about:blank", StringComparison.Ordinal) ||
                   low.StartsWith("untitled", StringComparison.Ordinal);
        }

        private static bool IsBrowserNavigationVerified(
            string requestedInput,
            string titleBefore,
            string titleAfter,
            string uiaUrlAfter,
            bool wasTrappedBefore)
        {
            bool stillTrappedTitle = IsTrappedSpecialBrowserTabTitle(titleAfter);
            bool stillTrappedUrl = IsTrappedSpecialBrowserTabUrl(uiaUrlAfter);
            if (stillTrappedUrl)
            {
                return false;
            }

            string expectedHost = ExtractExpectedNavigationHost(requestedInput);
            bool titleChanged = !string.IsNullOrWhiteSpace(titleAfter) &&
                                !string.Equals(titleBefore ?? "", titleAfter, StringComparison.OrdinalIgnoreCase);
            bool beforeMatchedHost = !string.IsNullOrEmpty(expectedHost) &&
                                     !string.IsNullOrEmpty(titleBefore) &&
                                     TitleMatchesExpectedHost(titleBefore, expectedHost);

            bool urlMatchesHost = !string.IsNullOrEmpty(expectedHost) &&
                                  !string.IsNullOrEmpty(uiaUrlAfter) &&
                                  uiaUrlAfter.IndexOf(expectedHost, StringComparison.OrdinalIgnoreCase) >= 0;
            if (urlMatchesHost)
            {
                // If URL already left trapped/newtab onto target host, accept even while title lags on "Speed Dial"
                if (!beforeMatchedHost || wasTrappedBefore || titleChanged)
                {
                    return true;
                }
                // Same-domain navigation without title change requires actual path/query match
                return UrlMatchesRequestedTarget(requestedInput, uiaUrlAfter);
            }

            if (stillTrappedTitle)
            {
                return false;
            }

            bool titleMatchesHost = !string.IsNullOrEmpty(expectedHost) &&
                                    !string.IsNullOrEmpty(titleAfter) &&
                                    TitleMatchesExpectedHost(titleAfter, expectedHost);
            if (titleMatchesHost)
            {
                if (!beforeMatchedHost || wasTrappedBefore || titleChanged)
                {
                    return true;
                }
                return false;
            }

            if (titleChanged)
            {
                return true;
            }

            return false;
        }

        private static bool UrlMatchesRequestedTarget(string requestedInput, string actualUrl)
        {
            if (string.IsNullOrWhiteSpace(requestedInput) || string.IsNullOrWhiteSpace(actualUrl))
            {
                return false;
            }
            string reqTrim = requestedInput.Trim();
            string actTrim = actualUrl.Trim();
            if (string.Equals(reqTrim, actTrim, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string reqCandidate = (reqTrim.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                   reqTrim.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                ? reqTrim
                : ("https://" + reqTrim);
            string actCandidate = (actTrim.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                   actTrim.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                ? actTrim
                : ("https://" + actTrim);

            Uri reqUri;
            Uri actUri;
            if (!Uri.TryCreate(reqCandidate, UriKind.Absolute, out reqUri) ||
                !Uri.TryCreate(actCandidate, UriKind.Absolute, out actUri))
            {
                return false;
            }

            string reqHost = NormalizeHostForMatch(reqUri.Host);
            string actHost = NormalizeHostForMatch(actUri.Host);
            if (string.IsNullOrEmpty(reqHost) || !string.Equals(reqHost, actHost, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string reqPathQuery = (reqUri.PathAndQuery ?? "/").TrimEnd('/');
            string actPathQuery = (actUri.PathAndQuery ?? "/").TrimEnd('/');
            if (reqPathQuery.Length == 0) reqPathQuery = "/";
            if (actPathQuery.Length == 0) actPathQuery = "/";

            if (string.Equals(reqPathQuery, actPathQuery, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (reqPathQuery.Length > 1 &&
                actPathQuery.IndexOf(reqPathQuery, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            return false;
        }

        private static bool HasAnyWhitespace(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsWhiteSpace(s[i])) return true;
            }
            return false;
        }

        private static bool IsDisallowedControlOrFormatChar(char c)
        {
            if (c < 0x20 || c == 0x7F || c == '\u0085' || c == '\u2028' || c == '\u2029')
            {
                return true;
            }
            UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(c);
            return cat == UnicodeCategory.Format ||
                   cat == UnicodeCategory.Control ||
                   cat == UnicodeCategory.LineSeparator ||
                   cat == UnicodeCategory.ParagraphSeparator;
        }

        private static string ExtractExpectedNavigationHost(string rawInput)
        {
            if (string.IsNullOrWhiteSpace(rawInput)) return "";
            string trimmed = rawInput.Trim();
            Uri uri;
            if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (Uri.TryCreate(trimmed, UriKind.Absolute, out uri) && !string.IsNullOrWhiteSpace(uri.Host))
                {
                    return NormalizeHostForMatch(uri.Host);
                }
            }
            else if (!HasAnyWhitespace(trimmed) &&
                     trimmed.IndexOf('.') > 0 &&
                     trimmed.IndexOf("://", StringComparison.Ordinal) < 0)
            {
                if (Uri.TryCreate("https://" + trimmed, UriKind.Absolute, out uri) && !string.IsNullOrWhiteSpace(uri.Host))
                {
                    return NormalizeHostForMatch(uri.Host);
                }
            }
            return "";
        }

        private static string NormalizeHostForMatch(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return "";
            string h = host.Trim().ToLowerInvariant();
            if (h.StartsWith("www.", StringComparison.Ordinal)) h = h.Substring(4);
            if (h.StartsWith("m.", StringComparison.Ordinal)) h = h.Substring(2);
            return h;
        }

        private static bool TitleMatchesExpectedHost(string title, string expectedHost)
        {
            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(expectedHost)) return false;
            if (title.IndexOf(expectedHost, StringComparison.OrdinalIgnoreCase) >= 0) return true;

            string[] parts = expectedHost.Split(new char[] { '.' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                string primaryLabel = parts[parts.Length - 2];
                if (primaryLabel.Length >= 3 &&
                    title.IndexOf(primaryLabel, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static string BuildSafeBrowserLaunchUrl(string rawInput)
        {
            if (string.IsNullOrWhiteSpace(rawInput)) return "";
            string trimmed = rawInput.Trim();
            for (int i = 0; i < trimmed.Length; i++)
            {
                if (IsDisallowedControlOrFormatChar(trimmed[i])) return "";
            }

            if (trimmed.StartsWith("--", StringComparison.Ordinal))
            {
                return "";
            }

            string navDeny;
            if (!SecurityPolicy.ValidateBrowserNavigationInput(trimmed, out navDeny))
            {
                return "";
            }

            Uri uri;
            if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (Uri.TryCreate(trimmed, UriKind.Absolute, out uri) &&
                    (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
                    !string.IsNullOrWhiteSpace(uri.Host))
                {
                    string abs = uri.AbsoluteUri;
                    if (IsSafeLaunchUrlString(abs)) return abs;
                }
                return "";
            }

            bool hasWhitespace = HasAnyWhitespace(trimmed);
            if (!hasWhitespace &&
                !trimmed.StartsWith("-", StringComparison.Ordinal) &&
                !trimmed.StartsWith("/", StringComparison.Ordinal) &&
                !trimmed.StartsWith("\\", StringComparison.Ordinal) &&
                trimmed.IndexOf("://", StringComparison.Ordinal) < 0 &&
                trimmed.IndexOf('.') > 0)
            {
                if (Uri.TryCreate("https://" + trimmed, UriKind.Absolute, out uri) &&
                    uri.Scheme == Uri.UriSchemeHttps &&
                    !string.IsNullOrWhiteSpace(uri.Host) &&
                    uri.Host.IndexOf('.') > 0)
                {
                    string abs = uri.AbsoluteUri;
                    if (IsSafeLaunchUrlString(abs)) return abs;
                }
            }

            string searchUrl = "https://www.google.com/search?q=" + Uri.EscapeDataString(trimmed);
            return IsSafeLaunchUrlString(searchUrl) ? searchUrl : "";
        }

        private static bool IsSafeLaunchUrlString(string url)
        {
            if (string.IsNullOrWhiteSpace(url) || url.Length > 2048) return false;
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            for (int i = 0; i < url.Length; i++)
            {
                char c = url[i];
                if (c <= 0x20 || char.IsWhiteSpace(c) || IsDisallowedControlOrFormatChar(c) ||
                    c == '"' || c == '<' || c == '>' || c == '\\')
                {
                    return false;
                }
            }
            string deny;
            return SecurityPolicy.ValidateBrowserNavigationInput(url, out deny);
        }

        private static bool IsBrowserProcessName(string proc)
        {
            if (string.IsNullOrEmpty(proc)) return false;
            string p = proc.Trim().ToLowerInvariant();
            if (p.EndsWith(".exe", StringComparison.Ordinal)) p = p.Substring(0, p.Length - 4);
            return BrowserProcessNames.Contains(p);
        }

        private static IntPtr GetEffectiveExternalForegroundHwnd()
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg == IntPtr.Zero || IsOwnProcessWindow(fg))
            {
                IntPtr lastExt = ScreenAndUia.LastExternalHwnd;
                if (lastExt != IntPtr.Zero && NativeMethods.IsWindow(lastExt) && !IsOwnProcessWindow(lastExt))
                {
                    return lastExt;
                }
                return IntPtr.Zero;
            }
            return fg;
        }

        private static IntPtr EnsureActiveBrowserHwnd(CancellationToken cancel, out string errMsg)
        {
            errMsg = null;

            IntPtr fg = GetEffectiveExternalForegroundHwnd();
            if (fg != IntPtr.Zero && NativeMethods.IsWindow(fg) && IsBrowserProcessName(GetProcessNameSafe(fg)))
            {
                if (NativeMethods.GetForegroundWindow() != fg)
                {
                    if (!FocusHwnd(fg))
                    {
                        if (NativeMethods.IsWindowElevated(fg) && !NativeMethods.IsCurrentProcessElevated())
                        {
                            errMsg = UipiBlockedMessage;
                            return IntPtr.Zero;
                        }
                    }
                    else if (SleepCancellable(30, cancel))
                    {
                        errMsg = "browser_cancelled";
                        return IntPtr.Zero;
                    }
                }
                return fg;
            }

            // Look for an already-open non-popup browser window in Z-order
            IntPtr found = IntPtr.Zero;
            NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (!IsEligibleExternalWindow(hWnd)) return true;
                string title = GetWindowTitleSafe(hWnd);
                if (IsIgnoredWindowTitle(title)) return true;
                if (IsPopupOrOwnedWindow(hWnd)) return true;
                string proc = GetProcessNameSafe(hWnd);
                if (IsBrowserProcessName(proc))
                {
                    found = hWnd;
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            if (found == IntPtr.Zero)
            {
                errMsg = "error: no_active_browser";
                return IntPtr.Zero;
            }

            if (!FocusHwnd(found))
            {
                if (NativeMethods.IsWindowElevated(found) && !NativeMethods.IsCurrentProcessElevated())
                {
                    errMsg = UipiBlockedMessage;
                }
                else
                {
                    errMsg = "error: no_active_browser";
                }
                return IntPtr.Zero;
            }

            if (SleepCancellable(35, cancel))
            {
                errMsg = "browser_cancelled";
                return IntPtr.Zero;
            }
            return found;
        }

        private static string BrowserGetUrlPreserveClipboard(CancellationToken cancel)
        {
            lock (ClipboardLock)
            {
                Dictionary<string, object> prevSnapshot = null;
                Exception snapErr;

                RunOnStaWorker(delegate()
                {
                    for (int attempt = 0; attempt < 4; attempt++)
                    {
                        try
                        {
                            prevSnapshot = SnapshotAllClipboardFormatsOnSta();
                            System.Windows.Clipboard.Clear();
                            return;
                        }
                        catch
                        {
                            if (attempt == 3) throw;
                            Thread.Sleep(25);
                        }
                    }
                }, 1000, out snapErr);

                string copiedUrl = "";
                string errResult = null;
                try
                {
                    string r1 = SendHotkey("ctrl+l");
                    if (r1.StartsWith("uipi_blocked_", StringComparison.Ordinal))
                    {
                        errResult = r1;
                    }
                    else if (SleepCancellable(55, cancel))
                    {
                        errResult = "browser_cancelled";
                    }
                    else
                    {
                        string r2 = SendHotkey("ctrl+c");
                        if (r2.StartsWith("uipi_blocked_", StringComparison.Ordinal))
                        {
                            SendHotkey("esc");
                            errResult = r2;
                        }
                        else if (SleepCancellable(70, cancel))
                        {
                            SendHotkey("esc");
                            errResult = "browser_cancelled";
                        }
                        else
                        {
                            Exception readErr;
                            RunOnStaWorker(delegate()
                            {
                                if (System.Windows.Clipboard.ContainsText())
                                {
                                    copiedUrl = (System.Windows.Clipboard.GetText() ?? "").Trim();
                                }
                            }, 800, out readErr);
                            SendHotkey("esc");
                        }
                    }
                }
                finally
                {
                    Exception restoreErr;
                    RunOnStaWorker(delegate()
                    {
                        for (int attempt = 0; attempt < 3; attempt++)
                        {
                            try
                            {
                                RestoreAllClipboardFormatsOnSta(prevSnapshot);
                                return;
                            }
                            catch
                            {
                                if (attempt == 2) throw;
                                Thread.Sleep(25);
                            }
                        }
                    }, 800, out restoreErr);
                }

                if (errResult != null) return errResult;
                return copiedUrl.Length > 0 ? ("browser_url: " + copiedUrl) : "browser_url_empty";
            }
        }

        // ==================== Hardened FileOps ====================

        public static string FileOps(string action, string path, string content, string pattern, int maxResults)
        {
            if (string.IsNullOrEmpty(action)) return "error: empty file action";
            string act = action.Trim().ToLowerInvariant();
            string resolvedPath = ResolveFilePath(path);

            try
            {
                if (act == "read" || act == "file_read" || act == "cat")
                {
                    if (string.IsNullOrEmpty(resolvedPath)) return "error: empty path";

                    string canonicalPath;
                    string denyReason;
                    if (!SecurityPolicy.ValidateFilePathPolicy(resolvedPath, false, out canonicalPath, out denyReason))
                    {
                        return "error: access_denied_" + (string.IsNullOrEmpty(denyReason) ? "policy" : denyReason);
                    }
                    if (!File.Exists(canonicalPath)) return "error: file_not_found: " + canonicalPath;

                    byte[] rawBytes;
                    bool fileHasMoreBytes = false;
                    using (var fs = new FileStream(canonicalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var ms = new MemoryStream(Math.Min(FileReadMaxBytes, 16384)))
                    {
                        byte[] buf = new byte[8192];
                        int totalRead = 0;
                        while (totalRead < FileReadMaxBytes)
                        {
                            int toRead = Math.Min(buf.Length, FileReadMaxBytes - totalRead);
                            int n = fs.Read(buf, 0, toRead);
                            if (n <= 0) break;
                            ms.Write(buf, 0, n);
                            totalRead += n;
                        }
                        if (totalRead == FileReadMaxBytes)
                        {
                            int probe = fs.ReadByte();
                            if (probe >= 0) fileHasMoreBytes = true;
                        }
                        rawBytes = ms.ToArray();
                    }

                    if (LooksLikeBinaryPayload(rawBytes))
                    {
                        return "error: binary_file_not_supported: " + canonicalPath;
                    }

                    string decoded = DecodeTextFileBytes(rawBytes);
                    bool truncated = fileHasMoreBytes || decoded.Length > FileReadMaxChars;
                    if (decoded.Length > FileReadMaxChars)
                    {
                        decoded = decoded.Substring(0, FileReadMaxChars);
                    }

                    decoded = ScrubSecretsPreservingNewlines(decoded);
                    if (truncated)
                    {
                        decoded = decoded + "\n...[truncated at " + FileReadMaxChars + " chars]";
                    }
                    return decoded;
                }

                if (act == "write" || act == "file_write")
                {
                    if (string.IsNullOrEmpty(resolvedPath)) return "error: empty path";

                    string canonicalPath;
                    string denyReason;
                    if (!SecurityPolicy.ValidateFilePathPolicy(resolvedPath, true, out canonicalPath, out denyReason))
                    {
                        return "error: access_denied_" + (string.IsNullOrEmpty(denyReason) ? "policy" : denyReason);
                    }

                    string parent = Path.GetDirectoryName(canonicalPath);
                    if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }
                    string text = content ?? "";
                    File.WriteAllText(canonicalPath, text, Utf8NoBom);
                    return "file_written: " + canonicalPath + " (" + text.Length + " chars)";
                }

                if (act == "append" || act == "file_append")
                {
                    if (string.IsNullOrEmpty(resolvedPath)) return "error: empty path";

                    string canonicalPath;
                    string denyReason;
                    if (!SecurityPolicy.ValidateFilePathPolicy(resolvedPath, true, out canonicalPath, out denyReason))
                    {
                        return "error: access_denied_" + (string.IsNullOrEmpty(denyReason) ? "policy" : denyReason);
                    }

                    string parent = Path.GetDirectoryName(canonicalPath);
                    if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }
                    string text = content ?? "";
                    File.AppendAllText(canonicalPath, text, Utf8NoBom);
                    return "file_appended: " + canonicalPath + " (" + text.Length + " chars)";
                }

                if (act == "mkdir" || act == "file_mkdir" || act == "create_dir" || act == "makedirs")
                {
                    if (string.IsNullOrEmpty(resolvedPath)) return "error: empty path";

                    string canonicalPath;
                    string denyReason;
                    if (!SecurityPolicy.ValidateFilePathPolicy(resolvedPath, true, out canonicalPath, out denyReason))
                    {
                        return "error: access_denied_" + (string.IsNullOrEmpty(denyReason) ? "policy" : denyReason);
                    }

                    Directory.CreateDirectory(canonicalPath);
                    return "dir_created: " + canonicalPath;
                }

                if (act == "move" || act == "file_move" || act == "rename" || act == "file_rename" || act == "mv")
                {
                    if (string.IsNullOrEmpty(resolvedPath)) return "error: empty path";
                    string rawDst = content != null ? content.Trim() : "";
                    if (rawDst.Length == 0) return "error: empty destination path";

                    string srcCanon;
                    string denyReason;
                    if (!SecurityPolicy.ValidateFilePathPolicy(resolvedPath, false, out srcCanon, out denyReason) ||
                        !SecurityPolicy.ValidateFilePathPolicy(resolvedPath, true, out srcCanon, out denyReason))
                    {
                        return "error: access_denied_" + (string.IsNullOrEmpty(denyReason) ? "policy" : denyReason);
                    }

                    string dstResolved;
                    if ((act == "rename" || act == "file_rename") &&
                        rawDst.IndexOf('\\') < 0 && rawDst.IndexOf('/') < 0 && rawDst.IndexOf(':') < 0)
                    {
                        string srcDir = Path.GetDirectoryName(srcCanon);
                        dstResolved = string.IsNullOrEmpty(srcDir) ? ResolveFilePath(rawDst) : Path.Combine(srcDir, rawDst);
                    }
                    else
                    {
                        dstResolved = ResolveFilePath(rawDst);
                    }

                    string dstCanon;
                    if (!SecurityPolicy.ValidateFilePathPolicy(dstResolved, true, out dstCanon, out denyReason))
                    {
                        return "error: access_denied_" + (string.IsNullOrEmpty(denyReason) ? "policy" : denyReason);
                    }

                    if (File.Exists(srcCanon))
                    {
                        string finalDst = dstCanon;
                        if (Directory.Exists(dstCanon))
                        {
                            string combined = Path.Combine(dstCanon, Path.GetFileName(srcCanon));
                            if (!SecurityPolicy.ValidateFilePathPolicy(combined, true, out finalDst, out denyReason))
                            {
                                return "error: access_denied_" + (string.IsNullOrEmpty(denyReason) ? "policy" : denyReason);
                            }
                        }
                        if (File.Exists(finalDst) || Directory.Exists(finalDst))
                        {
                            return "error: destination_already_exists: " + finalDst;
                        }
                        string dstParent = Path.GetDirectoryName(finalDst);
                        if (!string.IsNullOrEmpty(dstParent) && !Directory.Exists(dstParent))
                        {
                            Directory.CreateDirectory(dstParent);
                        }
                        File.Move(srcCanon, finalDst);
                        return "file_moved: " + srcCanon + " -> " + finalDst;
                    }
                    if (Directory.Exists(srcCanon))
                    {
                        if (IsProtectedRootDir(srcCanon))
                        {
                            return "error: access_denied_protected_root_dir";
                        }
                        if (File.Exists(dstCanon) || Directory.Exists(dstCanon))
                        {
                            return "error: destination_already_exists: " + dstCanon;
                        }
                        string dstParent = Path.GetDirectoryName(dstCanon);
                        if (!string.IsNullOrEmpty(dstParent) && !Directory.Exists(dstParent))
                        {
                            Directory.CreateDirectory(dstParent);
                        }
                        Directory.Move(srcCanon, dstCanon);
                        return "dir_moved: " + srcCanon + " -> " + dstCanon;
                    }
                    return "error: not_found: " + srcCanon;
                }

                if (act == "copy" || act == "file_copy" || act == "cp")
                {
                    if (string.IsNullOrEmpty(resolvedPath)) return "error: empty path";
                    string rawDst = content != null ? content.Trim() : "";
                    if (rawDst.Length == 0) return "error: empty destination path";

                    string srcCanon;
                    string denyReason;
                    if (!SecurityPolicy.ValidateFilePathPolicy(resolvedPath, false, out srcCanon, out denyReason) ||
                        !SecurityPolicy.ValidateFilePathPolicy(resolvedPath, true, out srcCanon, out denyReason))
                    {
                        return "error: access_denied_" + (string.IsNullOrEmpty(denyReason) ? "policy" : denyReason);
                    }

                    string dstResolved = ResolveFilePath(rawDst);
                    string dstCanon;
                    if (!SecurityPolicy.ValidateFilePathPolicy(dstResolved, true, out dstCanon, out denyReason))
                    {
                        return "error: access_denied_" + (string.IsNullOrEmpty(denyReason) ? "policy" : denyReason);
                    }

                    if (File.Exists(srcCanon))
                    {
                        string finalDst = dstCanon;
                        if (Directory.Exists(dstCanon))
                        {
                            string combined = Path.Combine(dstCanon, Path.GetFileName(srcCanon));
                            if (!SecurityPolicy.ValidateFilePathPolicy(combined, true, out finalDst, out denyReason))
                            {
                                return "error: access_denied_" + (string.IsNullOrEmpty(denyReason) ? "policy" : denyReason);
                            }
                        }
                        if (File.Exists(finalDst))
                        {
                            return "error: destination_already_exists: " + finalDst;
                        }
                        string dstParent = Path.GetDirectoryName(finalDst);
                        if (!string.IsNullOrEmpty(dstParent) && !Directory.Exists(dstParent))
                        {
                            Directory.CreateDirectory(dstParent);
                        }
                        File.Copy(srcCanon, finalDst, false);
                        return "file_copied: " + srcCanon + " -> " + finalDst;
                    }
                    if (Directory.Exists(srcCanon))
                    {
                        if (File.Exists(dstCanon) || Directory.Exists(dstCanon))
                        {
                            return "error: destination_already_exists: " + dstCanon;
                        }
                        int copiedCount = CopyDirectoryNoReparse(srcCanon, dstCanon, 0);
                        return "dir_copied: " + srcCanon + " -> " + dstCanon + " (" + copiedCount + " files)";
                    }
                    return "error: not_found: " + srcCanon;
                }

                if (act == "delete" || act == "file_delete" || act == "rm" || act == "remove")
                {
                    if (string.IsNullOrEmpty(resolvedPath)) return "error: empty path";

                    string canonicalPath;
                    string denyReason;
                    if (!SecurityPolicy.ValidateFilePathPolicy(resolvedPath, true, out canonicalPath, out denyReason))
                    {
                        return "error: access_denied_" + (string.IsNullOrEmpty(denyReason) ? "policy" : denyReason);
                    }

                    if (File.Exists(canonicalPath))
                    {
                        File.Delete(canonicalPath);
                        return "file_deleted: " + canonicalPath;
                    }
                    if (Directory.Exists(canonicalPath))
                    {
                        if (IsProtectedRootDir(canonicalPath))
                        {
                            return "error: access_denied_protected_root_dir";
                        }
                        DeleteDirectoryNoReparseFollow(canonicalPath);
                        return "dir_deleted: " + canonicalPath;
                    }
                    return "error: not_found: " + canonicalPath;
                }

                if (act == "list" || act == "file_list" || act == "ls" || act == "dir")
                {
                    string rawDir = string.IsNullOrEmpty(resolvedPath)
                        ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                        : resolvedPath;

                    string canonicalDir;
                    string denyReason;
                    if (!SecurityPolicy.ValidateFilePathPolicy(rawDir, false, out canonicalDir, out denyReason))
                    {
                        return "error: access_denied_" + (string.IsNullOrEmpty(denyReason) ? "policy" : denyReason);
                    }
                    if (!Directory.Exists(canonicalDir)) return "error: dir_not_found: " + canonicalDir;

                    int limit = maxResults > 0 ? Math.Min(maxResults, 60) : 60;
                    string searchPat = string.IsNullOrEmpty(pattern) ? "*" : pattern.Trim();

                    var dirInfo = new DirectoryInfo(canonicalDir);
                    FileSystemInfo[] entries = dirInfo.GetFileSystemInfos(searchPat);
                    Array.Sort(entries, delegate(FileSystemInfo a, FileSystemInfo b)
                    {
                        return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc);
                    });

                    var sb = new StringBuilder(1024);
                    sb.Append("dir: ").Append(canonicalDir).Append(" (").Append(entries.Length).Append(" items)\n");
                    int count = Math.Min(entries.Length, limit);
                    for (int i = 0; i < count; i++)
                    {
                        FileSystemInfo item = entries[i];
                        var fi = item as FileInfo;
                        if (fi != null)
                        {
                            sb.Append("[F] ").Append(fi.Name)
                              .Append(" (").Append(FormatCompactBytes(fi.Length))
                              .Append(", ").Append(fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm")).Append(")\n");
                        }
                        else
                        {
                            sb.Append("[D] ").Append(item.Name)
                              .Append(" (").Append(item.LastWriteTime.ToString("yyyy-MM-dd HH:mm")).Append(")\n");
                        }
                    }
                    if (entries.Length > count)
                    {
                        sb.Append("...and ").Append(entries.Length - count).Append(" more");
                    }
                    return sb.ToString().TrimEnd();
                }

                if (act == "find" || act == "file_find" || act == "search")
                {
                    string rawRoot = string.IsNullOrEmpty(resolvedPath)
                        ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                        : resolvedPath;

                    string rootDir;
                    string denyReason;
                    if (!SecurityPolicy.ValidateFilePathPolicy(rawRoot, false, out rootDir, out denyReason))
                    {
                        return "error: access_denied_" + (string.IsNullOrEmpty(denyReason) ? "policy" : denyReason);
                    }
                    if (!Directory.Exists(rootDir)) return "error: dir_not_found: " + rootDir;

                    int limit = maxResults > 0 ? Math.Min(maxResults, 40) : 40;
                    string rawPat = (pattern ?? "").Trim();
                    string searchPat;
                    if (rawPat.Length == 0)
                    {
                        searchPat = "*";
                    }
                    else if (rawPat.IndexOf('*') < 0 && rawPat.IndexOf('?') < 0)
                    {
                        searchPat = "*" + rawPat + "*";
                    }
                    else
                    {
                        searchPat = rawPat;
                    }

                    var results = new List<string>(limit);
                    var queue = new Queue<string>();
                    queue.Enqueue(rootDir);

                    var sw = Stopwatch.StartNew();
                    bool budgetHit = false;

                    while (queue.Count > 0 && results.Count < limit)
                    {
                        if (sw.ElapsedMilliseconds >= FileFindBudgetMs)
                        {
                            budgetHit = true;
                            break;
                        }

                        string curDir = queue.Dequeue();
                        try
                        {
                            string[] matchedFiles = Directory.GetFiles(curDir, searchPat);
                            for (int i = 0; i < matchedFiles.Length && results.Count < limit; i++)
                            {
                                string fCanon;
                                string fDeny;
                                if (SecurityPolicy.ValidateFilePathPolicy(matchedFiles[i], false, out fCanon, out fDeny))
                                {
                                    results.Add(fCanon);
                                }
                            }
                        }
                        catch { }

                        if (results.Count >= limit) break;
                        if (sw.ElapsedMilliseconds >= FileFindBudgetMs)
                        {
                            budgetHit = true;
                            break;
                        }

                        try
                        {
                            string[] subDirs = Directory.GetDirectories(curDir);
                            for (int i = 0; i < subDirs.Length; i++)
                            {
                                string subDir = subDirs[i];
                                string subName = Path.GetFileName(subDir);
                                if (string.IsNullOrEmpty(subName)) continue;
                                if (SkippedFindDirs.Contains(subName)) continue;

                                // Skip ReparsePoints (junctions/symlinks) to avoid loops & policy escapes
                                if (IsReparseDirectorySafe(subDir)) continue;

                                string subCanon;
                                string subDeny;
                                if (!SecurityPolicy.ValidateFilePathPolicy(subDir, false, out subCanon, out subDeny)) continue;

                                queue.Enqueue(subDir);
                            }
                        }
                        catch { }
                    }

                    if (results.Count == 0)
                    {
                        return "find_empty: " + searchPat + " in " + rootDir + (budgetHit ? " (budget 2000ms reached)" : "");
                    }

                    var sb = new StringBuilder(1024);
                    for (int i = 0; i < results.Count; i++)
                    {
                        sb.AppendLine(results[i]);
                    }
                    if (budgetHit)
                    {
                        sb.Append("[stopped at 2000ms budget]");
                    }
                    return sb.ToString().TrimEnd();
                }

                if (act == "exists" || act == "file_exists" || act == "info" || act == "stat")
                {
                    if (string.IsNullOrEmpty(resolvedPath)) return "error: empty path";

                    string canonicalPath;
                    string denyReason;
                    if (!SecurityPolicy.ValidateFilePathPolicy(resolvedPath, false, out canonicalPath, out denyReason))
                    {
                        return "error: access_denied_" + (string.IsNullOrEmpty(denyReason) ? "policy" : denyReason);
                    }

                    if (File.Exists(canonicalPath))
                    {
                        var fi = new FileInfo(canonicalPath);
                        return string.Format("file_exists: {0} ({1}, {2})",
                            canonicalPath, FormatCompactBytes(fi.Length), fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm"));
                    }
                    if (Directory.Exists(canonicalPath))
                    {
                        return "dir_exists: " + canonicalPath;
                    }
                    return "not_found: " + canonicalPath;
                }

                return "error: unknown_file_action: " + action;
            }
            catch (Exception ex)
            {
                return "error: file_ops: " + ex.Message;
            }
        }

        private static bool IsReparseDirectorySafe(string dirPath)
        {
            try
            {
                if (SecurityPolicy.IsReparsePointPath(dirPath)) return true;
                FileAttributes attrs = File.GetAttributes(dirPath);
                return (attrs & FileAttributes.ReparsePoint) != 0;
            }
            catch
            {
                return true;
            }
        }

        private static bool IsProtectedRootDir(string canonicalPath)
        {
            if (string.IsNullOrEmpty(canonicalPath)) return true;
            string norm = canonicalPath.TrimEnd('\\', '/');
            if (norm.Length <= 3) return true; // Drive root like C:

            string[] protectedRoots = new string[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                GetKnownDesktopDir(),
                GetKnownDocumentsDir(),
                GetKnownDownloadsDir()
            };
            for (int i = 0; i < protectedRoots.Length; i++)
            {
                string pr = (protectedRoots[i] ?? "").TrimEnd('\\', '/');
                if (pr.Length > 0 && string.Equals(norm, pr, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static int CopyDirectoryNoReparse(string srcDir, string dstDir, int depth)
        {
            if (depth > 24) return 0;
            Directory.CreateDirectory(dstDir);
            int count = 0;

            string[] files = Directory.GetFiles(srcDir);
            for (int i = 0; i < files.Length; i++)
            {
                string fileCanon;
                string deny;
                if (!SecurityPolicy.ValidateFilePathPolicy(files[i], false, out fileCanon, out deny)) continue;
                string dstFile = Path.Combine(dstDir, Path.GetFileName(files[i]));
                string dstCanon;
                if (!SecurityPolicy.ValidateFilePathPolicy(dstFile, true, out dstCanon, out deny)) continue;
                File.Copy(fileCanon, dstCanon, false);
                count++;
            }

            string[] subDirs = Directory.GetDirectories(srcDir);
            for (int i = 0; i < subDirs.Length; i++)
            {
                if (IsReparseDirectorySafe(subDirs[i])) continue;
                string subCanon;
                string deny;
                if (!SecurityPolicy.ValidateFilePathPolicy(subDirs[i], false, out subCanon, out deny)) continue;
                string dstSub = Path.Combine(dstDir, Path.GetFileName(subDirs[i]));
                count += CopyDirectoryNoReparse(subCanon, dstSub, depth + 1);
            }
            return count;
        }

        private static void DeleteDirectoryNoReparseFollow(string dirPath)
        {
            if (IsReparseDirectorySafe(dirPath))
            {
                // Remove symlink/junction itself without touching target contents
                Directory.Delete(dirPath, false);
                return;
            }

            string[] files = Directory.GetFiles(dirPath);
            for (int i = 0; i < files.Length; i++)
            {
                File.Delete(files[i]);
            }

            string[] subDirs = Directory.GetDirectories(dirPath);
            for (int i = 0; i < subDirs.Length; i++)
            {
                DeleteDirectoryNoReparseFollow(subDirs[i]);
            }

            Directory.Delete(dirPath, false);
        }

        private static bool LooksLikeBinaryPayload(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return false;

            // UTF-16 BOM text files naturally contain NUL bytes
            bool hasUtf16Bom = bytes.Length >= 2 &&
                ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF));
            if (hasUtf16Bom) return false;

            // Check well-known binary magic headers
            if (bytes.Length >= 2 && bytes[0] == 0x4D && bytes[1] == 0x5A) return true; // PE / EXE / DLL ("MZ")
            if (bytes.Length >= 4 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return true; // PNG
            if (bytes.Length >= 5 && bytes[0] == 0x25 && bytes[1] == 0x50 && bytes[2] == 0x44 && bytes[3] == 0x46 && bytes[4] == 0x2D) return true; // %PDF-
            if (bytes.Length >= 4 && bytes[0] == 0x50 && bytes[1] == 0x4B && (bytes[2] == 0x03 || bytes[2] == 0x05) && (bytes[3] == 0x04 || bytes[3] == 0x06)) return true; // ZIP/Office
            if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return true; // JPEG
            if (bytes.Length >= 4 && bytes[0] == 0x7F && bytes[1] == 0x45 && bytes[2] == 0x4C && bytes[3] == 0x46) return true; // ELF
            if (bytes.Length >= 2 && bytes[0] == 0x1F && bytes[1] == 0x8B) return true; // GZIP
            if (bytes.Length >= 6 && bytes[0] == 0x37 && bytes[1] == 0x7A && bytes[2] == 0xBC && bytes[3] == 0xAF && bytes[4] == 0x27 && bytes[5] == 0x1C) return true; // 7z
            if (bytes.Length >= 4 && bytes[0] == 0x52 && bytes[1] == 0x61 && bytes[2] == 0x72 && bytes[3] == 0x21) return true; // RAR

            int inspectLen = Math.Min(bytes.Length, 4096);
            int controlCount = 0;
            for (int i = 0; i < inspectLen; i++)
            {
                byte b = bytes[i];
                if (b == 0x00) return true;
                if (b < 0x09 || (b >= 0x0E && b <= 0x1F))
                {
                    controlCount++;
                }
            }
            return inspectLen >= 32 && (controlCount * 5 > inspectLen);
        }

        private static string DecodeTextFileBytes(byte[] rawBytes)
        {
            if (rawBytes == null || rawBytes.Length == 0) return "";
            if (rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF)
            {
                return Encoding.UTF8.GetString(rawBytes, 3, rawBytes.Length - 3);
            }
            if (rawBytes.Length >= 2 && rawBytes[0] == 0xFF && rawBytes[1] == 0xFE)
            {
                return Encoding.Unicode.GetString(rawBytes, 2, rawBytes.Length - 2);
            }
            if (rawBytes.Length >= 2 && rawBytes[0] == 0xFE && rawBytes[1] == 0xFF)
            {
                return Encoding.BigEndianUnicode.GetString(rawBytes, 2, rawBytes.Length - 2);
            }
            return DecodeStrictUtf8WithCp1251Fallback(rawBytes);
        }

        private static string GetKnownDesktopDir()
        {
            string p;
            if (NativeMethods.TryGetKnownFolderPath(KnownFolderDesktop, out p) && !string.IsNullOrEmpty(p))
            {
                return p;
            }
            return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        }

        private static string GetKnownDocumentsDir()
        {
            string p;
            if (NativeMethods.TryGetKnownFolderPath(KnownFolderDocuments, out p) && !string.IsNullOrEmpty(p))
            {
                return p;
            }
            return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }

        private static string GetKnownDownloadsDir()
        {
            string p;
            if (NativeMethods.TryGetKnownFolderPath(KnownFolderDownloads, out p) && !string.IsNullOrEmpty(p))
            {
                return p;
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        private static bool TryExpandKnownFolderPrefix(string input, string prefix, string knownDir, out string expanded)
        {
            expanded = null;
            if (string.Equals(input, prefix, StringComparison.OrdinalIgnoreCase))
            {
                expanded = knownDir;
                return true;
            }
            if (input.Length > prefix.Length &&
                input.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                (input[prefix.Length] == '\\' || input[prefix.Length] == '/'))
            {
                string tail = input.Substring(prefix.Length + 1);
                expanded = Path.Combine(knownDir, tail);
                return true;
            }
            return false;
        }

        private static string ResolveFilePath(string rawPath)
        {
            if (string.IsNullOrEmpty(rawPath)) return "";

            string p = rawPath.TrimStart();
            if (p.Length >= 2 && p[0] == '"' && p[p.Length - 1] == '"')
            {
                p = p.Substring(1, p.Length - 2);
            }
            if (p.Length == 0) return "";

            // Preserve suspicious UNC, ADS, or trailing dot/space directly for SecurityPolicy rejection
            bool hasSuspiciousSyntax = IsUncPath(p) ||
                                       (p.Length > 2 && p.IndexOf(':', 2) >= 0) ||
                                       p[p.Length - 1] == '.' ||
                                       p[p.Length - 1] == ' ';
            if (hasSuspiciousSyntax)
            {
                return Environment.ExpandEnvironmentVariables(p);
            }

            p = p.Trim();
            if (p.Length == 0) return "";

            string expanded;
            if (TryExpandKnownFolderPrefix(p, "desktop", GetKnownDesktopDir(), out expanded) ||
                TryExpandKnownFolderPrefix(p, "рабочий стол", GetKnownDesktopDir(), out expanded) ||
                TryExpandKnownFolderPrefix(p, "downloads", GetKnownDownloadsDir(), out expanded) ||
                TryExpandKnownFolderPrefix(p, "загрузки", GetKnownDownloadsDir(), out expanded) ||
                TryExpandKnownFolderPrefix(p, "documents", GetKnownDocumentsDir(), out expanded) ||
                TryExpandKnownFolderPrefix(p, "документы", GetKnownDocumentsDir(), out expanded))
            {
                p = expanded;
            }
            else if (p == "~")
            {
                return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }
            else if (p.StartsWith("~\\", StringComparison.Ordinal) || p.StartsWith("~/", StringComparison.Ordinal))
            {
                p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), p.Substring(2));
            }

            p = Environment.ExpandEnvironmentVariables(p);

            // Re-check after env expansion before Path.GetFullPath
            if (IsUncPath(p) || (p.Length > 2 && p.IndexOf(':', 2) >= 0) ||
                p[p.Length - 1] == '.' || p[p.Length - 1] == ' ')
            {
                return p;
            }

            try
            {
                return Path.GetFullPath(p);
            }
            catch
            {
                return p;
            }
        }

        private static string FormatCompactBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024L * 1024L) return string.Format("{0:0.0} KB", bytes / 1024.0);
            if (bytes < 1024L * 1024L * 1024L) return string.Format("{0:0.0} MB", bytes / (1024.0 * 1024.0));
            return string.Format("{0:0.00} GB", bytes / (1024.0 * 1024.0 * 1024.0));
        }

        // ==================== SystemControl (Fixed Mute Inversion + WinRT GSMTC + Process PID) ====================

        public static string SystemControl(string action, int value)
        {
            if (string.IsNullOrEmpty(action)) return "error: empty system action";
            string act = action.Trim().ToLowerInvariant();

            try
            {
                if (act == "volume_get" || act == "get_volume")
                {
                    int pct;
                    bool muted;
                    if (NativeMethods.TryGetMasterVolume(out pct, out muted))
                    {
                        return "volume: " + pct + "% (muted=" + (muted ? "true" : "false") + ")";
                    }
                    return "error: failed to read master volume";
                }

                if (act == "volume_set" || act == "set_volume" || act == "volume")
                {
                    int clamped = Math.Max(0, Math.Min(100, value));
                    if (NativeMethods.TrySetMasterVolume(clamped))
                    {
                        if (clamped > 0)
                        {
                            NativeMethods.TrySetMasterMute(false);
                        }
                        return "volume_set: " + clamped + "%";
                    }
                    return "error: failed to set master volume";
                }

                if (act == "volume_up" || act == "volume_down")
                {
                    int curPct;
                    bool curMuted;
                    if (!NativeMethods.TryGetMasterVolume(out curPct, out curMuted))
                    {
                        return "error: failed to read master volume";
                    }
                    int step = value > 0 ? value : 10;
                    int next = act == "volume_up"
                        ? Math.Min(100, curPct + step)
                        : Math.Max(0, curPct - step);
                    if (NativeMethods.TrySetMasterVolume(next))
                    {
                        if (next > 0 && curMuted) NativeMethods.TrySetMasterMute(false);
                        return "volume_set: " + next + "%";
                    }
                    return "error: failed to set master volume";
                }

                if (act == "mute_set" || act == "set_mute")
                {
                    bool targetMute = (value != 0);
                    if (NativeMethods.TrySetMasterMute(targetMute))
                    {
                        return targetMute ? "muted: true" : "muted: false";
                    }
                    return "error: failed to set master mute";
                }

                if (act == "unmute")
                {
                    if (NativeMethods.TrySetMasterMute(false))
                    {
                        return "muted: false";
                    }
                    return "error: failed to unmute";
                }

                // FIXED P1 mute inversion: value < 0 (default -1) => mute=true; value >= 0 => mute=(value != 0)
                if (act == "mute")
                {
                    bool targetMute = (value < 0) ? true : (value != 0);
                    if (NativeMethods.TrySetMasterMute(targetMute))
                    {
                        return targetMute ? "muted: true" : "muted: false";
                    }
                    return "error: failed to set master mute";
                }

                if (act == "mute_toggle")
                {
                    int curPct;
                    bool curMuted;
                    if (!NativeMethods.TryGetMasterVolume(out curPct, out curMuted))
                    {
                        return "error: failed to read mute state";
                    }
                    bool nextMute = !curMuted;
                    if (NativeMethods.TrySetMasterMute(nextMute))
                    {
                        return nextMute ? "muted: true" : "muted: false";
                    }
                    return "error: failed to toggle mute";
                }

                if (act == "media_play")
                {
                    if (TryControlMediaViaGsmtc(true))
                    {
                        return "media_play: ok";
                    }
                    return SendHotkey("media_play_pause");
                }

                if (act == "media_pause")
                {
                    if (TryControlMediaViaGsmtc(false))
                    {
                        return "media_pause: ok";
                    }
                    return SendHotkey("media_play_pause");
                }

                if (act == "media_play_pause" || act == "play_pause")
                {
                    return SendHotkey("media_play_pause");
                }
                if (act == "media_next" || act == "next_track" || act == "next")
                {
                    return SendHotkey("media_next");
                }
                if (act == "media_prev" || act == "media_previous" || act == "prev_track" || act == "prev")
                {
                    return SendHotkey("media_prev");
                }
                if (act == "media_stop")
                {
                    return SendHotkey("media_stop");
                }

                if (act == "lock_pc" || act == "lock" || act == "lock_workstation")
                {
                    bool locked = NativeMethods.LockWorkStation();
                    return locked ? "locked_workstation" : "error: LockWorkStation failed";
                }

                if (act == "processes" || act == "list_processes" || act == "ps")
                {
                    int topN = value > 0 ? Math.Min(value, 60) : 30;
                    return ListProcessesCompact(topN);
                }

                if (act == "clipboard_image_info" || act == "clipboard_image")
                {
                    return GetClipboardImageInfo();
                }

                if (act == "latest_screenshot" || act == "last_screenshot")
                {
                    return GetLatestScreenshot();
                }

                if (act == "screenshot_to_clipboard" || act == "capture_screenshot")
                {
                    return CaptureScreenshotToClipboard(false);
                }

                if (act == "window_screenshot_to_clipboard")
                {
                    return CaptureScreenshotToClipboard(true);
                }

                if (act == "paste_clipboard_image" || act == "attach_screenshot")
                {
                    return PasteClipboardImage(false);
                }

                return "error: unknown_system_action: " + action;
            }
            catch (Exception ex)
            {
                return "error: system_control: " + ex.Message;
            }
        }

        public static string SystemControl(string action, int value, string arg)
        {
            return SystemControl(action, value);
        }

        // Captures active window (if activeWindowOnly && external) or primary screen via GDI,
        // places genuine Windows Bitmap onto clipboard via STA worker, and saves PNG to %LOCALAPPDATA%\DeskDive\Captures\ (pruning >20).
        public static string CaptureScreenshotToClipboard(bool activeWindowOnly)
        {
            try
            {
                int capX;
                int capY;
                int capW;
                int capH;
                if (!TryResolveScreenshotBounds(activeWindowOnly, out capX, out capY, out capW, out capH))
                {
                    return "error: screenshot_to_clipboard: failed_to_resolve_bounds";
                }

                System.Drawing.Bitmap bmp = null;
                try
                {
                    bmp = new System.Drawing.Bitmap(capW, capH, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                    using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp))
                    {
                        g.CopyFromScreen(
                            capX,
                            capY,
                            0,
                            0,
                            new System.Drawing.Size(capW, capH),
                            System.Drawing.CopyPixelOperation.SourceCopy);
                    }

                    string savedPath = SaveCapturePngAndPrune(bmp);
                    string safePath = SanitizeScreenshotPathForOutput(savedPath);
                    if (string.IsNullOrEmpty(safePath))
                    {
                        safePath = "none";
                    }

                    System.Drawing.Bitmap staBmp = bmp;
                    bmp = null;

                    bool clipOk = false;
                    bool completed = false;
                    Exception clipErr = null;
                    int bmpClaimedBySta = 0;
                    int setCancelled = 0;

                    try
                    {
                        lock (ClipboardLock)
                        {
                            completed = RunOnStaWorker(delegate()
                            {
                                if (Interlocked.CompareExchange(ref setCancelled, 0, 0) != 0)
                                {
                                    return;
                                }
                                if (Interlocked.CompareExchange(ref bmpClaimedBySta, 1, 0) != 0)
                                {
                                    return;
                                }
                                try
                                {
                                    for (int attempt = 0; attempt < 10; attempt++)
                                    {
                                        if (Interlocked.CompareExchange(ref setCancelled, 0, 0) != 0)
                                        {
                                            return;
                                        }
                                        try
                                        {
                                            System.Windows.Forms.Clipboard.SetImage(staBmp);
                                            if (System.Windows.Forms.Clipboard.ContainsImage())
                                            {
                                                clipOk = true;
                                                return;
                                            }
                                        }
                                        catch
                                        {
                                            if (attempt == 9) throw;
                                        }
                                        Thread.Sleep(35);
                                    }
                                }
                                finally
                                {
                                    try { staBmp.Dispose(); } catch { }
                                }
                            }, 2500, out clipErr);
                            if (!completed)
                            {
                                Interlocked.Exchange(ref setCancelled, 1);
                            }
                        }
                    }
                    finally
                    {
                        Interlocked.Exchange(ref setCancelled, 1);
                        if (Interlocked.CompareExchange(ref bmpClaimedBySta, 1, 0) == 0)
                        {
                            try { staBmp.Dispose(); } catch { }
                        }
                    }

                    if (!completed)
                    {
                        return "error: screenshot_to_clipboard: clipboard_timeout";
                    }
                    if (clipErr != null)
                    {
                        return "error: screenshot_to_clipboard: " + clipErr.Message;
                    }
                    if (!clipOk)
                    {
                        return "error: screenshot_to_clipboard: clipboard_set_image_failed";
                    }

                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "SCREENSHOT_TO_CLIPBOARD ok window={0} size={1}x{2} path={3}",
                        activeWindowOnly,
                        capW,
                        capH,
                        SecurityPolicy.SanitizeWindowDescForLog(safePath)));

                    return string.Format(
                        CultureInfo.InvariantCulture,
                        "screenshot_to_clipboard: ok size={0}x{1} path={2} clipboard_image=true",
                        capW,
                        capH,
                        safePath);
                }
                finally
                {
                    if (bmp != null)
                    {
                        try { bmp.Dispose(); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                return "error: screenshot_to_clipboard: " + ex.Message;
            }
        }

        // Ensures clipboard holds a real Windows Bitmap (auto-promoting single safe image FileDropList OFF-STA after header-dimension guard -> fast STA Clipboard.SetImage),
        // sends ctrl+v + 180ms Electron attach settle (+ optional enter).
        public static string PasteClipboardImage(bool pressEnterAfter)
        {
            const string NoImageError =
                "error: clipboard_has_no_image: в буфере нет картинки — сначала вызови pc_tool(action=\"screenshot_to_clipboard\")";

            try
            {
                bool hasImage = false;
                bool promotedFromDrop = false;
                string candidateDropPath = null;
                int imgW = 0;
                int imgH = 0;
                Exception err;
                bool completed;

                // Phase 1: ultra-fast read-only STA probe (ZERO file I/O or image decoding on StaWorkerThread)
                lock (ClipboardLock)
                {
                    completed = RunOnStaWorker(delegate()
                    {
                        for (int attempt = 0; attempt < 10; attempt++)
                        {
                            hasImage = false;
                            candidateDropPath = null;
                            imgW = 0;
                            imgH = 0;
                            try
                            {
                                if (System.Windows.Forms.Clipboard.ContainsImage())
                                {
                                    hasImage = true;
                                    using (System.Drawing.Image img = System.Windows.Forms.Clipboard.GetImage())
                                    {
                                        if (img != null)
                                        {
                                            imgW = img.Width;
                                            imgH = img.Height;
                                        }
                                    }
                                    if ((imgW <= 0 || imgH <= 0) && System.Windows.Clipboard.ContainsImage())
                                    {
                                        BitmapSource bs = System.Windows.Clipboard.GetImage();
                                        if (bs != null)
                                        {
                                            imgW = bs.PixelWidth;
                                            imgH = bs.PixelHeight;
                                        }
                                    }
                                    return;
                                }

                                if (System.Windows.Forms.Clipboard.ContainsFileDropList())
                                {
                                    StringCollection dropList = System.Windows.Forms.Clipboard.GetFileDropList();
                                    if (dropList != null && dropList.Count == 1)
                                    {
                                        candidateDropPath = dropList[0];
                                    }
                                    return;
                                }

                                if (System.Windows.Clipboard.ContainsImage())
                                {
                                    BitmapSource wpfImg = System.Windows.Clipboard.GetImage();
                                    if (wpfImg != null && wpfImg.PixelWidth > 0 && wpfImg.PixelHeight > 0)
                                    {
                                        hasImage = true;
                                        imgW = wpfImg.PixelWidth;
                                        imgH = wpfImg.PixelHeight;
                                        return;
                                    }
                                }

                                return;
                            }
                            catch
                            {
                                if (attempt == 9) throw;
                                Thread.Sleep(35);
                            }
                        }
                    }, 1800, out err);
                }

                if (!completed) return "error: paste_clipboard_image: clipboard_timeout";
                if (err != null) return "error: paste_clipboard_image: " + err.Message;

                // Phase 2 (off-STA): validate policy, inspect image header dimensions BEFORE pixel decode (<=4096x4096 / <=16M px),
                // decode into a fresh memory-backed Bitmap off-STA, then Phase 3: fast STA Clipboard.SetImage with post-timeout cancellation guard.
                if (!hasImage && !string.IsNullOrWhiteSpace(candidateDropPath))
                {
                    System.Drawing.Bitmap preparedBmp = null;
                    int promW = 0;
                    int promH = 0;
                    try
                    {
                        if (TryPrepareDropImageOffSta(candidateDropPath, out preparedBmp, out promW, out promH) &&
                            preparedBmp != null)
                        {
                            System.Drawing.Bitmap staBmp = preparedBmp;
                            preparedBmp = null;

                            bool setOk = false;
                            bool setCompleted = false;
                            Exception setErr = null;
                            int bmpClaimedBySta = 0;
                            int setCancelled = 0;

                            try
                            {
                                lock (ClipboardLock)
                                {
                                    setCompleted = RunOnStaWorker(delegate()
                                    {
                                        if (Interlocked.CompareExchange(ref setCancelled, 0, 0) != 0)
                                        {
                                            return;
                                        }
                                        if (Interlocked.CompareExchange(ref bmpClaimedBySta, 1, 0) != 0)
                                        {
                                            return;
                                        }
                                        try
                                        {
                                            for (int attempt = 0; attempt < 10; attempt++)
                                            {
                                                if (Interlocked.CompareExchange(ref setCancelled, 0, 0) != 0)
                                                {
                                                    return;
                                                }
                                                try
                                                {
                                                    System.Windows.Forms.Clipboard.SetImage(staBmp);
                                                    if (System.Windows.Forms.Clipboard.ContainsImage())
                                                    {
                                                        setOk = true;
                                                        return;
                                                    }
                                                }
                                                catch
                                                {
                                                    if (attempt == 9) throw;
                                                }
                                                Thread.Sleep(35);
                                            }
                                        }
                                        finally
                                        {
                                            try { staBmp.Dispose(); } catch { }
                                        }
                                    }, 1800, out setErr);
                                    if (!setCompleted)
                                    {
                                        Interlocked.Exchange(ref setCancelled, 1);
                                    }
                                }
                            }
                            finally
                            {
                                Interlocked.Exchange(ref setCancelled, 1);
                                if (Interlocked.CompareExchange(ref bmpClaimedBySta, 1, 0) == 0)
                                {
                                    try { staBmp.Dispose(); } catch { }
                                }
                            }

                            if (!setCompleted) return "error: paste_clipboard_image: clipboard_timeout";
                            if (setErr != null) return "error: paste_clipboard_image: " + setErr.Message;
                            if (setOk)
                            {
                                hasImage = true;
                                promotedFromDrop = true;
                                imgW = promW;
                                imgH = promH;
                            }
                        }
                    }
                    finally
                    {
                        if (preparedBmp != null)
                        {
                            try { preparedBmp.Dispose(); } catch { }
                        }
                    }
                }

                if (!hasImage) return NoImageError;

                string pasteRes = SendHotkey("ctrl+v");
                if (pasteRes != null &&
                    (pasteRes.IndexOf("uipi_blocked", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     pasteRes.StartsWith("error:", StringComparison.OrdinalIgnoreCase)))
                {
                    return pasteRes;
                }

                Thread.Sleep(ClipboardImagePasteSettleMs);

                if (pressEnterAfter)
                {
                    string enterRes = SendHotkey("enter");
                    if (enterRes != null &&
                        (enterRes.IndexOf("uipi_blocked", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         enterRes.StartsWith("error:", StringComparison.OrdinalIgnoreCase)))
                    {
                        return enterRes;
                    }
                }

                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "PASTE_CLIPBOARD_IMAGE ok size={0}x{1} promoted_drop={2} enter={3}",
                    imgW,
                    imgH,
                    promotedFromDrop,
                    pressEnterAfter));

                return string.Format(
                    CultureInfo.InvariantCulture,
                    "paste_clipboard_image: ok pasted={0}x{1}",
                    imgW,
                    imgH);
            }
            catch (Exception ex)
            {
                return "error: paste_clipboard_image: " + ex.Message;
            }
        }

        private static bool TryResolveScreenshotBounds(bool activeWindowOnly, out int x, out int y, out int w, out int h)
        {
            x = 0;
            y = 0;
            w = 0;
            h = 0;

            int primX = 0;
            int primY = 0;
            int primW = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN);
            int primH = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN);
            if (primW <= 0 || primH <= 0)
            {
                try
                {
                    System.Drawing.Rectangle pb = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
                    primX = pb.X;
                    primY = pb.Y;
                    primW = pb.Width;
                    primH = pb.Height;
                }
                catch { }
            }

            int virtX = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
            int virtY = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
            int virtW = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
            int virtH = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
            if (virtW <= 0 || virtH <= 0)
            {
                virtX = primX;
                virtY = primY;
                virtW = primW;
                virtH = primH;
            }

            if (activeWindowOnly)
            {
                IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
                if (fgHwnd != IntPtr.Zero &&
                    NativeMethods.IsWindow(fgHwnd) &&
                    NativeMethods.IsWindowVisible(fgHwnd) &&
                    !IsOwnProcessWindow(fgHwnd) &&
                    !NativeMethods.IsIconic(fgHwnd))
                {
                    NativeMethods.RECT winRect = new NativeMethods.RECT();
                    bool gotRect = false;
                    try
                    {
                        int hr = DwmGetWindowRectAttribute(
                            fgHwnd,
                            DwmwaExtendedFrameBounds,
                            out winRect,
                            Marshal.SizeOf(typeof(NativeMethods.RECT)));
                        if (hr == 0 && winRect.Right > winRect.Left && winRect.Bottom > winRect.Top)
                        {
                            gotRect = true;
                        }
                    }
                    catch
                    {
                        gotRect = false;
                    }

                    if (!gotRect)
                    {
                        gotRect = NativeMethods.GetWindowRect(fgHwnd, out winRect) &&
                                  winRect.Right > winRect.Left &&
                                  winRect.Bottom > winRect.Top;
                    }

                    if (gotRect)
                    {
                        int clLeft = Math.Max(virtX, winRect.Left);
                        int clTop = Math.Max(virtY, winRect.Top);
                        int clRight = Math.Min(virtX + virtW, winRect.Right);
                        int clBottom = Math.Min(virtY + virtH, winRect.Bottom);
                        int cw = clRight - clLeft;
                        int ch = clBottom - clTop;
                        if (cw >= 16 && ch >= 16)
                        {
                            x = clLeft;
                            y = clTop;
                            w = cw;
                            h = ch;
                            return true;
                        }
                    }
                }
            }

            if (primW > 0 && primH > 0)
            {
                x = primX;
                y = primY;
                w = primW;
                h = primH;
                return true;
            }
            return false;
        }

        private static string GetSkydiveCapturesDir()
        {
            string localAppData = string.Empty;
            try
            {
                localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) ?? string.Empty;
            }
            catch { }
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                try
                {
                    localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? string.Empty;
                }
                catch { }
            }
            if (string.IsNullOrWhiteSpace(localAppData)) return string.Empty;
            return Path.Combine(Path.Combine(localAppData.Trim(), "DeskDive"), "Captures");
        }

        private static string SaveCapturePngAndPrune(System.Drawing.Bitmap bmp)
        {
            if (bmp == null) return string.Empty;
            try
            {
                string capturesDir = GetSkydiveCapturesDir();
                if (string.IsNullOrWhiteSpace(capturesDir) || IsUncPath(capturesDir))
                {
                    return string.Empty;
                }
                if (HasJunctionOrSymlinkInHierarchy(capturesDir))
                {
                    TrayLogger.Log("SCREENSHOT_CAPTURE_DIR_BLOCKED reason=reparse_junction_or_symlink");
                    return string.Empty;
                }

                Directory.CreateDirectory(capturesDir);

                if (HasJunctionOrSymlinkInHierarchy(capturesDir))
                {
                    TrayLogger.Log("SCREENSHOT_CAPTURE_DIR_BLOCKED reason=post_create_reparse");
                    return string.Empty;
                }

                string canonicalDir;
                string dirDeny;
                if (!TryValidateScreenshotDirectory(capturesDir, out canonicalDir, out dirDeny))
                {
                    TrayLogger.Log("SCREENSHOT_CAPTURE_DIR_BLOCKED reason=" + (dirDeny ?? "unknown"));
                    return string.Empty;
                }

                DateTime now = DateTime.Now;
                string stamp = now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                string filePath = Path.Combine(canonicalDir, "skydive_cap_" + stamp + ".png");
                if (File.Exists(filePath))
                {
                    string msStamp = now.ToString("fff", CultureInfo.InvariantCulture);
                    filePath = Path.Combine(canonicalDir, "skydive_cap_" + stamp + "_" + msStamp + ".png");
                    for (int seq = 1; seq <= 9 && File.Exists(filePath); seq++)
                    {
                        filePath = Path.Combine(
                            canonicalDir,
                            string.Format(CultureInfo.InvariantCulture, "skydive_cap_{0}_{1}_{2}.png", stamp, msStamp, seq));
                    }
                }

                if (HasJunctionOrSymlinkInHierarchy(filePath))
                {
                    return string.Empty;
                }

                bmp.Save(filePath, System.Drawing.Imaging.ImageFormat.Png);

                string canonicalSaved;
                string savedDeny;
                string finalPath = TryValidateScreenshotFile(filePath, canonicalDir, out canonicalSaved, out savedDeny)
                    ? canonicalSaved
                    : filePath;

                PruneOldCaptureFiles(canonicalDir, finalPath, MaxSavedCaptures);
                return finalPath;
            }
            catch (Exception ex)
            {
                TrayLogger.Log("SCREENSHOT_CAPTURE_SAVE_WARN err=" + ex.Message);
                return string.Empty;
            }
        }

        private static void PruneOldCaptureFiles(string canonicalDir, string keepPath, int maxFiles)
        {
            if (string.IsNullOrWhiteSpace(canonicalDir) || maxFiles <= 0) return;
            try
            {
                var di = new DirectoryInfo(canonicalDir);
                if (!di.Exists) return;

                var files = new List<FileInfo>(32);
                foreach (FileInfo fi in di.EnumerateFiles("*.png"))
                {
                    try
                    {
                        if (IsPathJunctionOrSymlink(fi.FullName)) continue;
                        files.Add(fi);
                    }
                    catch { }
                }

                if (files.Count <= maxFiles) return;

                files.Sort(delegate(FileInfo a, FileInfo b)
                {
                    DateTime wa = DateTime.MinValue;
                    DateTime wb = DateTime.MinValue;
                    try { wa = a.LastWriteTimeUtc; } catch { }
                    try { wb = b.LastWriteTimeUtc; } catch { }
                    int cmp = wb.CompareTo(wa);
                    if (cmp != 0) return cmp;

                    DateTime ca = DateTime.MinValue;
                    DateTime cb = DateTime.MinValue;
                    try { ca = a.CreationTimeUtc; } catch { }
                    try { cb = b.CreationTimeUtc; } catch { }
                    int cmpCreate = cb.CompareTo(ca);
                    if (cmpCreate != 0) return cmpCreate;

                    return string.Compare(b.Name, a.Name, StringComparison.OrdinalIgnoreCase);
                });

                for (int i = maxFiles; i < files.Count; i++)
                {
                    try
                    {
                        string delPath = files[i].FullName;
                        if (!string.IsNullOrEmpty(keepPath) &&
                            string.Equals(delPath, keepPath, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        if (IsPathJunctionOrSymlink(delPath)) continue;
                        File.Delete(delPath);
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static bool IsAllowedClipboardImageExtension(string ext)
        {
            return string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".bmp", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryReadExactBytes(Stream stream, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int read = stream.Read(buffer, offset + total, count - total);
                if (read <= 0) return false;
                total += read;
            }
            return true;
        }

        private static bool TryReadJpegHeaderDimensions(Stream stream, out int width, out int height)
        {
            width = 0;
            height = 0;
            try
            {
                stream.Position = 2L;
                byte[] lenBuf = new byte[2];
                byte[] sofBuf = new byte[5];

                for (int seg = 0; seg < 256; seg++)
                {
                    int b = stream.ReadByte();
                    if (b != 0xFF) return false;

                    int padGuard = 0;
                    while (b == 0xFF && padGuard < 64)
                    {
                        b = stream.ReadByte();
                        padGuard++;
                    }
                    if (b < 0 || b == 0xFF) return false;

                    // Standalone markers without length payload
                    if (b == 0xD8 || b == 0x01 || (b >= 0xD0 && b <= 0xD7))
                    {
                        continue;
                    }

                    // EOI or SOS (dimensions must precede compressed scan)
                    if (b == 0xD9 || b == 0xDA)
                    {
                        return false;
                    }

                    if (!TryReadExactBytes(stream, lenBuf, 0, 2)) return false;
                    int segLen = (lenBuf[0] << 8) | lenBuf[1];
                    if (segLen < 2) return false;

                    bool isSof =
                        b == 0xC0 || b == 0xC1 || b == 0xC2 || b == 0xC3 ||
                        b == 0xC5 || b == 0xC6 || b == 0xC7 ||
                        b == 0xC9 || b == 0xCA || b == 0xCB ||
                        b == 0xCD || b == 0xCE || b == 0xCF;
                    if (isSof)
                    {
                        if (segLen < 7) return false;
                        if (!TryReadExactBytes(stream, sofBuf, 0, 5)) return false;
                        int jh = (sofBuf[1] << 8) | sofBuf[2];
                        int jw = (sofBuf[3] << 8) | sofBuf[4];
                        if (jw > 0 && jh > 0)
                        {
                            width = jw;
                            height = jh;
                            return true;
                        }
                        return false;
                    }

                    long skip = (long)(segLen - 2);
                    if (skip < 0L || stream.Position + skip > stream.Length) return false;
                    stream.Seek(skip, SeekOrigin.Current);
                }
            }
            catch { }
            return false;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static bool TryReadImageHeaderViaWicFallback(Stream stream, out int width, out int height)
        {
            width = 0;
            height = 0;
            try
            {
                stream.Position = 0L;
                BitmapDecoder decoder = BitmapDecoder.Create(
                    stream,
                    BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
                    BitmapCacheOption.None);
                if (decoder != null && decoder.Frames != null && decoder.Frames.Count > 0)
                {
                    BitmapFrame frame = decoder.Frames[0];
                    if (frame != null && frame.PixelWidth > 0 && frame.PixelHeight > 0)
                    {
                        width = frame.PixelWidth;
                        height = frame.PixelHeight;
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        // Zero-pixel-decode header inspection for PNG / BMP / JPEG (+ WIC DelayCreation fallback)
        internal static bool TryReadImageHeaderDimensions(Stream stream, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (stream == null || !stream.CanRead || !stream.CanSeek) return false;

            try
            {
                stream.Position = 0L;
                byte[] hdr = new byte[26];
                int hdrLen = 0;
                while (hdrLen < hdr.Length)
                {
                    int r = stream.Read(hdr, hdrLen, hdr.Length - hdrLen);
                    if (r <= 0) break;
                    hdrLen += r;
                }
                if (hdrLen < 4) return false;

                // PNG signature + IHDR chunk (bytes 16..23)
                if (hdr[0] == 0x89 && hdr[1] == 0x50 && hdr[2] == 0x4E && hdr[3] == 0x47)
                {
                    if (hdrLen >= 24 &&
                        hdr[4] == 0x0D && hdr[5] == 0x0A && hdr[6] == 0x1A && hdr[7] == 0x0A &&
                        hdr[12] == 0x49 && hdr[13] == 0x48 && hdr[14] == 0x44 && hdr[15] == 0x52)
                    {
                        uint pw = ((uint)hdr[16] << 24) | ((uint)hdr[17] << 16) | ((uint)hdr[18] << 8) | (uint)hdr[19];
                        uint ph = ((uint)hdr[20] << 24) | ((uint)hdr[21] << 16) | ((uint)hdr[22] << 8) | (uint)hdr[23];
                        if (pw > 0u && ph > 0u && pw <= (uint)int.MaxValue && ph <= (uint)int.MaxValue)
                        {
                            width = (int)pw;
                            height = (int)ph;
                            return true;
                        }
                    }
                    return false;
                }

                // BMP signature + BITMAPINFOHEADER / BITMAPCOREHEADER
                if (hdr[0] == 0x42 && hdr[1] == 0x4D)
                {
                    if (hdrLen >= 22)
                    {
                        uint dibSize = (uint)hdr[14] | ((uint)hdr[15] << 8) | ((uint)hdr[16] << 16) | ((uint)hdr[17] << 24);
                        if (dibSize >= 40u && hdrLen >= 26)
                        {
                            int bw = hdr[18] | (hdr[19] << 8) | (hdr[20] << 16) | (hdr[21] << 24);
                            int bhRaw = hdr[22] | (hdr[23] << 8) | (hdr[24] << 16) | (hdr[25] << 24);
                            if (bw > 0 && bhRaw != 0 && bhRaw != int.MinValue)
                            {
                                width = bw;
                                height = bhRaw < 0 ? -bhRaw : bhRaw;
                                return true;
                            }
                        }
                        else if (dibSize == 12u)
                        {
                            int bw = hdr[18] | (hdr[19] << 8);
                            int bh = hdr[20] | (hdr[21] << 8);
                            if (bw > 0 && bh > 0)
                            {
                                width = bw;
                                height = bh;
                                return true;
                            }
                        }
                    }
                    return false;
                }

                // JPEG SOI + SOF marker scan
                if (hdr[0] == 0xFF && hdr[1] == 0xD8)
                {
                    if (TryReadJpegHeaderDimensions(stream, out width, out height))
                    {
                        return true;
                    }
                }

                // Fallback: WIC header-only metadata probe (DelayCreation + BitmapCacheOption.None = zero pixel decode)
                return TryReadImageHeaderViaWicFallback(stream, out width, out height);
            }
            catch { }

            return false;
        }

        private static bool TryExpandAndNormalizeLocalPath(string rawPath, out string fullPath)
        {
            fullPath = string.Empty;
            if (string.IsNullOrWhiteSpace(rawPath)) return false;

            string expanded = rawPath.Trim().Trim('"');
            if (expanded.Length == 0 || IsUncPath(expanded)) return false;

            if (expanded == "~")
            {
                expanded = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) ?? string.Empty;
            }
            else if (expanded.StartsWith("~\\", StringComparison.Ordinal) ||
                     expanded.StartsWith("~/", StringComparison.Ordinal))
            {
                string userProf = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) ?? string.Empty;
                if (string.IsNullOrWhiteSpace(userProf)) return false;
                expanded = Path.Combine(userProf, expanded.Substring(2));
            }

            for (int expPass = 0; expPass < 3 && expanded.IndexOf('%') >= 0; expPass++)
            {
                string nextExpanded;
                try
                {
                    nextExpanded = Environment.ExpandEnvironmentVariables(expanded);
                }
                catch
                {
                    return false;
                }
                if (string.Equals(nextExpanded, expanded, StringComparison.Ordinal))
                {
                    break;
                }
                expanded = nextExpanded;
                if (IsUncPath(expanded)) return false;
            }

            if (expanded.IndexOf('%') >= 0)
            {
                try
                {
                    string checkStillExpanding = Environment.ExpandEnvironmentVariables(expanded);
                    if (!string.Equals(checkStillExpanding, expanded, StringComparison.Ordinal))
                    {
                        return false;
                    }
                }
                catch
                {
                    return false;
                }
            }

            if (string.IsNullOrWhiteSpace(expanded) || IsUncPath(expanded)) return false;

            try
            {
                string resolved = Path.GetFullPath(expanded);
                if (string.IsNullOrWhiteSpace(resolved) || IsUncPath(resolved)) return false;
                fullPath = resolved;
                return true;
            }
            catch
            {
                return false;
            }
        }

        // Off-STA validation + zero-pixel-decode header dimension check (<=4096x4096 / <=16M px) + memory-backed Bitmap preparation
        internal static bool TryPrepareDropImageOffSta(string rawDropPath, out System.Drawing.Bitmap preparedBmp, out int width, out int height)
        {
            preparedBmp = null;
            width = 0;
            height = 0;

            string fullDropPath;
            if (!TryExpandAndNormalizeLocalPath(rawDropPath, out fullDropPath)) return false;
            if (HasJunctionOrSymlinkInHierarchy(fullDropPath))
            {
                TrayLogger.Log("PASTE_DROP_PROMOTE_BLOCKED reason=reparse_junction_or_symlink");
                return false;
            }

            string rawExt = string.Empty;
            try { rawExt = Path.GetExtension(fullDropPath) ?? string.Empty; } catch { return false; }
            if (!IsAllowedClipboardImageExtension(rawExt)) return false;

            string canonicalPath;
            string denyReason;
            if (!SecurityPolicy.ValidateFilePathPolicy(fullDropPath, false, out canonicalPath, out denyReason))
            {
                TrayLogger.Log("PASTE_DROP_PROMOTE_BLOCKED reason=" + (denyReason ?? "policy_denied"));
                return false;
            }
            if (string.IsNullOrWhiteSpace(canonicalPath) || HasJunctionOrSymlinkInHierarchy(canonicalPath))
            {
                return false;
            }

            string canonExt = string.Empty;
            try { canonExt = Path.GetExtension(canonicalPath) ?? string.Empty; } catch { return false; }
            if (!IsAllowedClipboardImageExtension(canonExt)) return false;

            try
            {
                if (!File.Exists(canonicalPath)) return false;
                var fi = new FileInfo(canonicalPath);
                if (fi.Length <= 0L || fi.Length > MaxClipboardPromoteImageBytes)
                {
                    TrayLogger.Log("PASTE_DROP_PROMOTE_BLOCKED reason=file_size_out_of_bounds bytes=" + fi.Length);
                    return false;
                }

                using (var fs = new FileStream(canonicalPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (fs.Length <= 0L || fs.Length > MaxClipboardPromoteImageBytes)
                    {
                        TrayLogger.Log("PASTE_DROP_PROMOTE_BLOCKED reason=stream_size_out_of_bounds bytes=" + fs.Length);
                        return false;
                    }

                    int hdrW;
                    int hdrH;
                    if (!TryReadImageHeaderDimensions(fs, out hdrW, out hdrH))
                    {
                        TrayLogger.Log("PASTE_DROP_PROMOTE_BLOCKED reason=unreadable_image_header");
                        return false;
                    }

                    long hdrPixels = (long)hdrW * (long)hdrH;
                    if (hdrW > MaxClipboardPromoteMaxDim ||
                        hdrH > MaxClipboardPromoteMaxDim ||
                        hdrPixels > MaxClipboardPromoteMaxPixels)
                    {
                        TrayLogger.Log(string.Format(
                            CultureInfo.InvariantCulture,
                            "PASTE_DROP_PROMOTE_BLOCKED reason=header_dimensions_exceed_limit size={0}x{1} px={2}",
                            hdrW,
                            hdrH,
                            hdrPixels));
                        return false;
                    }

                    fs.Position = 0L;
                    using (System.Drawing.Image loaded = System.Drawing.Image.FromStream(fs, false, false))
                    {
                        if (loaded == null || loaded.Width <= 0 || loaded.Height <= 0)
                        {
                            return false;
                        }
                        if (loaded.Width > MaxClipboardPromoteMaxDim ||
                            loaded.Height > MaxClipboardPromoteMaxDim ||
                            ((long)loaded.Width * (long)loaded.Height) > MaxClipboardPromoteMaxPixels)
                        {
                            TrayLogger.Log(string.Format(
                                CultureInfo.InvariantCulture,
                                "PASTE_DROP_PROMOTE_BLOCKED reason=decoded_dimensions_exceed_limit size={0}x{1}",
                                loaded.Width,
                                loaded.Height));
                            return false;
                        }

                        var bmp = new System.Drawing.Bitmap(
                            loaded.Width,
                            loaded.Height,
                            System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                        try
                        {
                            using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp))
                            {
                                g.Clear(System.Drawing.Color.White);
                                g.DrawImage(loaded, 0, 0, loaded.Width, loaded.Height);
                            }

                            preparedBmp = bmp;
                            width = bmp.Width;
                            height = bmp.Height;
                            bmp = null;
                            return true;
                        }
                        finally
                        {
                            if (bmp != null)
                            {
                                try { bmp.Dispose(); } catch { }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                TrayLogger.Log("PASTE_DROP_PROMOTE_WARN err=" + ex.Message);
            }

            return false;
        }

        // Zero-lock Win32 check for CF_BITMAP (2) / CF_DIB (8) without OpenClipboard or STA hopping
        internal static bool IsClipboardImageAvailableFast()
        {
            try
            {
                return IsClipboardFormatAvailable(CfBitmap) || IsClipboardFormatAvailable(CfDib);
            }
            catch
            {
                return false;
            }
        }

        // Safe read-only STA probe for clipboard image presence & dimensions (ZERO text read!)
        public static string GetClipboardImageInfo()
        {
            lock (ClipboardLock)
            {
                bool hasImage = false;
                int width = 0;
                int height = 0;
                Exception err;

                bool completed = RunOnStaWorker(delegate()
                {
                    for (int attempt = 0; attempt < 10; attempt++)
                    {
                        hasImage = false;
                        width = 0;
                        height = 0;
                        try
                        {
                            hasImage = System.Windows.Forms.Clipboard.ContainsImage();
                            if (!hasImage)
                            {
                                return;
                            }

                            using (System.Drawing.Image img = System.Windows.Forms.Clipboard.GetImage())
                            {
                                if (img != null)
                                {
                                    width = img.Width;
                                    height = img.Height;
                                }
                            }

                            if ((width <= 0 || height <= 0) && System.Windows.Clipboard.ContainsImage())
                            {
                                BitmapSource bs = System.Windows.Clipboard.GetImage();
                                if (bs != null)
                                {
                                    width = bs.PixelWidth;
                                    height = bs.PixelHeight;
                                }
                            }
                            return;
                        }
                        catch
                        {
                            if (attempt == 9) throw;
                            Thread.Sleep(35);
                        }
                    }
                }, 1800, out err);

                if (!completed) return "error: clipboard_image_info: timeout";
                if (err != null) return "error: clipboard_image_info: " + err.Message;
                if (!hasImage) return "clipboard_image=false";
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "clipboard_image=true size={0}x{1}",
                    width,
                    height);
            }
        }

        // Safe read-only newest PNG/JPG lookup in %LOCALAPPDATA%\DeskDive\Captures, Pictures\Screenshots and OneDrive\Pictures\Screenshots
        // Hardened against NTFS junctions/symlinks, secret directory escapes, and control/bidi spoofing
        public static string GetLatestScreenshot()
        {
            try
            {
                var dirs = new List<string>(10);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                string capturesDir = GetSkydiveCapturesDir();
                if (!string.IsNullOrEmpty(capturesDir))
                {
                    TryAddScreenshotDirCandidate(capturesDir, dirs, seen);
                }

                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(userProfile))
                {
                    TryAddScreenshotDirCandidate(Path.Combine(userProfile, @"Pictures\Screenshots"), dirs, seen);
                    TryAddScreenshotDirCandidate(Path.Combine(userProfile, @"OneDrive\Pictures\Screenshots"), dirs, seen);
                }

                string myPictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                if (!string.IsNullOrEmpty(myPictures))
                {
                    TryAddScreenshotDirCandidate(Path.Combine(myPictures, "Screenshots"), dirs, seen);
                    TryAddScreenshotDirCandidate(Path.Combine(myPictures, "Снимки экрана"), dirs, seen);
                }

                string oneDrive = Environment.GetEnvironmentVariable("OneDrive");
                if (!string.IsNullOrEmpty(oneDrive))
                {
                    TryAddScreenshotDirCandidate(Path.Combine(oneDrive, @"Pictures\Screenshots"), dirs, seen);
                    TryAddScreenshotDirCandidate(Path.Combine(oneDrive, @"Рисунки\Screenshots"), dirs, seen);
                }

                string oneDriveConsumer = Environment.GetEnvironmentVariable("OneDriveConsumer");
                if (!string.IsNullOrEmpty(oneDriveConsumer))
                {
                    TryAddScreenshotDirCandidate(Path.Combine(oneDriveConsumer, @"Pictures\Screenshots"), dirs, seen);
                    TryAddScreenshotDirCandidate(Path.Combine(oneDriveConsumer, @"Рисунки\Screenshots"), dirs, seen);
                }

                var candidates = new List<ScreenshotFileCandidate>(64);
                var seenCanonicalDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < dirs.Count; i++)
                {
                    string dir = dirs[i];
                    if (!Directory.Exists(dir)) continue;

                    string canonicalDir;
                    string dirDeny;
                    if (!TryValidateScreenshotDirectory(dir, out canonicalDir, out dirDeny))
                    {
                        continue;
                    }
                    if (!seenCanonicalDirs.Add(canonicalDir))
                    {
                        continue;
                    }

                    try
                    {
                        var di = new DirectoryInfo(canonicalDir);
                        foreach (FileInfo fi in di.EnumerateFiles())
                        {
                            try
                            {
                                string ext = fi.Extension;
                                if (!IsAllowedScreenshotExtension(ext))
                                {
                                    continue;
                                }

                                var cand = new ScreenshotFileCandidate();
                                cand.Info = fi;
                                cand.CanonicalDir = canonicalDir;
                                candidates.Add(cand);
                            }
                            catch { }
                        }
                    }
                    catch { }
                }

                if (candidates.Count == 0)
                {
                    return "latest_screenshot: none";
                }

                // Sort newest-first so we validate full physical policy starting from the newest file
                candidates.Sort(delegate(ScreenshotFileCandidate a, ScreenshotFileCandidate b)
                {
                    DateTime wa = DateTime.MinValue;
                    DateTime wb = DateTime.MinValue;
                    try { wa = a.Info.LastWriteTimeUtc; } catch { }
                    try { wb = b.Info.LastWriteTimeUtc; } catch { }
                    int cmp = wb.CompareTo(wa);
                    if (cmp != 0) return cmp;

                    DateTime ca = DateTime.MinValue;
                    DateTime cb = DateTime.MinValue;
                    try { ca = a.Info.CreationTimeUtc; } catch { }
                    try { cb = b.Info.CreationTimeUtc; } catch { }
                    return cb.CompareTo(ca);
                });

                for (int i = 0; i < candidates.Count; i++)
                {
                    ScreenshotFileCandidate cand = candidates[i];
                    try
                    {
                        string canonicalFile;
                        string fileDeny;
                        if (!TryValidateScreenshotFile(cand.Info.FullName, cand.CanonicalDir, out canonicalFile, out fileDeny))
                        {
                            continue;
                        }

                        string safePath = SanitizeScreenshotPathForOutput(canonicalFile);
                        if (string.IsNullOrEmpty(safePath))
                        {
                            continue;
                        }

                        DateTime bestWriteUtc = cand.Info.LastWriteTimeUtc;
                        long bestLength = cand.Info.Length;
                        double ageSec = (DateTime.UtcNow - bestWriteUtc).TotalSeconds;
                        if (ageSec < 0.0) ageSec = 0.0;
                        long ageSecRounded = (long)Math.Round(ageSec);
                        long kb = bestLength > 0L ? Math.Max(1L, (bestLength + 512L) / 1024L) : 0L;
                        string staleSuffix = ageSec > 120.0
                            ? " [STALE >2m: проверь clipboard_image_info или сделай screenshot_to_clipboard]"
                            : string.Empty;

                        return string.Format(
                            CultureInfo.InvariantCulture,
                            "latest_screenshot: {0} ({1}s ago, {2} KB){3}",
                            safePath,
                            ageSecRounded,
                            kb,
                            staleSuffix);
                    }
                    catch { }
                }

                return "latest_screenshot: none";
            }
            catch (Exception ex)
            {
                return "error: latest_screenshot: " + ex.Message;
            }
        }

        private static bool IsAllowedScreenshotExtension(string ext)
        {
            return string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsPathJunctionOrSymlink(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return true;
            string clean = path.Trim().Trim('"').TrimEnd('\\', '/');
            if (clean.Length <= 2) return false;

            try
            {
                uint attrs = NativeMethods.GetFileAttributesW(clean);
                if (attrs == NativeMethods.INVALID_FILE_ATTRIBUTES)
                {
                    return false;
                }
                if ((attrs & NativeMethods.FILE_ATTRIBUTE_REPARSE_POINT) == 0u)
                {
                    return false;
                }

                WIN32_FIND_DATAW findData;
                IntPtr hFind = FindFirstFileW(clean, out findData);
                if (hFind == IntPtr.Zero || hFind == InvalidFindHandle)
                {
                    // Fail-closed when a reparse point tag cannot be inspected
                    return true;
                }
                try
                {
                    uint tag = findData.dwReserved0;
                    // Reject NTFS junctions (mount points) & symlinks while preserving OneDrive cloud placeholders
                    return tag == IoReparseTagMountPoint || tag == IoReparseTagSymlink;
                }
                finally
                {
                    FindClose(hFind);
                }
            }
            catch
            {
                return true;
            }
        }

        private static bool HasJunctionOrSymlinkInHierarchy(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return true;
            string cur = fullPath.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\');
            int guard = 0;
            while (!string.IsNullOrEmpty(cur) && cur.Length > 3 && guard < 64)
            {
                guard++;
                if (IsPathJunctionOrSymlink(cur))
                {
                    return true;
                }
                string parent = null;
                try { parent = Path.GetDirectoryName(cur); }
                catch { return true; }
                if (string.IsNullOrEmpty(parent)) break;
                string parentTrim = parent.TrimEnd('\\', '/');
                if (string.Equals(parentTrim, cur, StringComparison.OrdinalIgnoreCase)) break;
                cur = parentTrim;
            }
            return false;
        }

        private static bool IsSafeScreenshotsCanonicalDir(string canonicalDir)
        {
            if (string.IsNullOrWhiteSpace(canonicalDir)) return false;
            string norm = canonicalDir.Replace('/', '\\').TrimEnd('\\').ToLowerInvariant();
            if (norm.Length < 10) return false;
            if (norm.EndsWith(@"\pictures\screenshots", StringComparison.Ordinal) ||
                norm.EndsWith(@"\рисунки\screenshots", StringComparison.Ordinal) ||
                norm.EndsWith(@"\pictures\снимки экрана", StringComparison.Ordinal) ||
                norm.EndsWith(@"\рисунки\снимки экрана", StringComparison.Ordinal) ||
                norm.EndsWith(@"\appdata\local\deskdive\captures", StringComparison.Ordinal))
            {
                return true;
            }

            string capturesDir = GetSkydiveCapturesDir();
            if (!string.IsNullOrWhiteSpace(capturesDir))
            {
                string normCaptures = capturesDir.Replace('/', '\\').TrimEnd('\\').ToLowerInvariant();
                if (string.Equals(norm, normCaptures, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool TryValidateScreenshotDirectory(string rawDir, out string canonicalDir, out string denyReason)
        {
            canonicalDir = string.Empty;
            denyReason = string.Empty;

            if (string.IsNullOrWhiteSpace(rawDir))
            {
                denyReason = "empty_dir";
                return false;
            }
            string fullDir;
            if (!TryExpandAndNormalizeLocalPath(rawDir, out fullDir))
            {
                denyReason = "invalid_or_unc_dir";
                return false;
            }
            if (HasJunctionOrSymlinkInHierarchy(fullDir))
            {
                denyReason = "reparse_junction_or_symlink";
                return false;
            }
            if (!SecurityPolicy.ValidateFilePathPolicy(fullDir, false, out canonicalDir, out denyReason))
            {
                return false;
            }
            if (HasJunctionOrSymlinkInHierarchy(canonicalDir))
            {
                canonicalDir = string.Empty;
                denyReason = "canonical_reparse_junction_or_symlink";
                return false;
            }
            if (!IsSafeScreenshotsCanonicalDir(canonicalDir))
            {
                canonicalDir = string.Empty;
                denyReason = "outside_screenshots_dir";
                return false;
            }
            return true;
        }

        internal static bool TryValidateScreenshotFile(string rawFilePath, string validatedCanonicalDir, out string canonicalFile, out string denyReason)
        {
            canonicalFile = string.Empty;
            denyReason = string.Empty;

            if (string.IsNullOrWhiteSpace(rawFilePath) || string.IsNullOrWhiteSpace(validatedCanonicalDir))
            {
                denyReason = "empty_file_or_dir";
                return false;
            }
            string fullFilePath;
            if (!TryExpandAndNormalizeLocalPath(rawFilePath, out fullFilePath))
            {
                denyReason = "invalid_or_unc_file";
                return false;
            }
            if (HasJunctionOrSymlinkInHierarchy(fullFilePath))
            {
                denyReason = "file_reparse_junction_or_symlink";
                return false;
            }
            if (!SecurityPolicy.ValidateFilePathPolicy(fullFilePath, false, out canonicalFile, out denyReason))
            {
                return false;
            }
            if (HasJunctionOrSymlinkInHierarchy(canonicalFile))
            {
                canonicalFile = string.Empty;
                denyReason = "canonical_file_reparse_junction_or_symlink";
                return false;
            }

            string ext = string.Empty;
            try { ext = Path.GetExtension(canonicalFile) ?? string.Empty; } catch { }
            if (!IsAllowedScreenshotExtension(ext))
            {
                canonicalFile = string.Empty;
                denyReason = "disallowed_extension";
                return false;
            }

            string normDir = validatedCanonicalDir.Replace('/', '\\').TrimEnd('\\') + "\\";
            string normFile = canonicalFile.Replace('/', '\\');
            if (!normFile.StartsWith(normDir, StringComparison.OrdinalIgnoreCase))
            {
                canonicalFile = string.Empty;
                denyReason = "file_escaped_screenshots_dir";
                return false;
            }

            string parentDir = string.Empty;
            try { parentDir = Path.GetDirectoryName(normFile) ?? string.Empty; } catch { }
            if (!IsSafeScreenshotsCanonicalDir(parentDir))
            {
                canonicalFile = string.Empty;
                denyReason = "parent_outside_screenshots_dir";
                return false;
            }
            return true;
        }

        internal static string SanitizeScreenshotPathForOutput(string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            var sb = new StringBuilder(path.Length);
            for (int i = 0; i < path.Length; i++)
            {
                char c = path[i];
                if (c < 0x20 || c == 0x7F || c == '\u0085' || c == '\u2028' || c == '\u2029')
                {
                    continue;
                }
                if ((c >= '\u200B' && c <= '\u200F') ||
                    (c >= '\u202A' && c <= '\u202E') ||
                    (c >= '\u2066' && c <= '\u2069') ||
                    c == '\u061C' ||
                    c == '\u00AD' ||
                    c == '\u034F' ||
                    c == '\u180E' ||
                    c == '\u2060' ||
                    c == '\uFEFF' ||
                    c == '\uFFFC' ||
                    c == '\uFFFD')
                {
                    continue;
                }
                UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(c);
                if (cat == UnicodeCategory.Control ||
                    cat == UnicodeCategory.Format ||
                    cat == UnicodeCategory.LineSeparator ||
                    cat == UnicodeCategory.ParagraphSeparator)
                {
                    continue;
                }
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        private static void TryAddScreenshotDirCandidate(string rawDir, List<string> dirs, HashSet<string> seen)
        {
            if (string.IsNullOrWhiteSpace(rawDir)) return;
            try
            {
                string trimmed = rawDir.Trim().Trim('"');
                if (trimmed.Length == 0 || IsUncPath(trimmed)) return;
                string full = Path.GetFullPath(trimmed).TrimEnd('\\', '/');
                if (full.Length == 0 || IsUncPath(full)) return;
                if (seen.Add(full))
                {
                    dirs.Add(full);
                }
            }
            catch { }
        }

        private static bool TryControlMediaViaGsmtc(bool play)
        {
            try
            {
                Windows.Foundation.IAsyncOperation<Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager> mgrOp =
                    Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager mgr;
                if (!TryAwaitWinRtOp(mgrOp, 350, out mgr) || mgr == null)
                {
                    return false;
                }

                Windows.Media.Control.GlobalSystemMediaTransportControlsSession session = mgr.GetCurrentSession();
                if (session == null) return false;

                try
                {
                    Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackInfo info = session.GetPlaybackInfo();
                    if (info != null)
                    {
                        Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus st = info.PlaybackStatus;
                        if (play && st == Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                        {
                            return true;
                        }
                        if (!play &&
                            (st == Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused ||
                             st == Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped))
                        {
                            return true;
                        }
                    }
                }
                catch { }

                Windows.Foundation.IAsyncOperation<bool> cmdOp = play
                    ? session.TryPlayAsync()
                    : session.TryPauseAsync();
                bool ok;
                return TryAwaitWinRtOp(cmdOp, 350, out ok) && ok;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryAwaitWinRtOp<T>(Windows.Foundation.IAsyncOperation<T> op, int timeoutMs, out T result)
        {
            result = default(T);
            if (op == null) return false;

            var gate = new TwoPartySignalGate();
            var holder = new WinRtOpHolder<T>();
            bool handlerAttached = false;

            try
            {
                op.Completed = delegate(Windows.Foundation.IAsyncOperation<T> asyncInfo, Windows.Foundation.AsyncStatus status)
                {
                    try
                    {
                        if (status == Windows.Foundation.AsyncStatus.Completed)
                        {
                            holder.Value = asyncInfo.GetResults();
                            holder.Succeeded = true;
                        }
                    }
                    catch { }
                    finally
                    {
                        try { asyncInfo.Close(); } catch { }
                        gate.SignalAndReleaseWorker();
                    }
                };
                handlerAttached = true;

                if (!gate.Wait(timeoutMs))
                {
                    try { op.Cancel(); } catch { }
                    return false;
                }

                if (holder.Succeeded)
                {
                    result = holder.Value;
                    return true;
                }
                return false;
            }
            catch
            {
                if (!handlerAttached) gate.SignalAndReleaseWorker();
                return false;
            }
            finally
            {
                gate.ReleaseCaller();
            }
        }

        private static string ListProcessesCompact(int topN)
        {
            Process[] procs = Process.GetProcesses();
            var map = new Dictionary<string, ProcessAggregate>(StringComparer.OrdinalIgnoreCase);
            try
            {
                for (int i = 0; i < procs.Length; i++)
                {
                    Process p = procs[i];
                    if (p == null) continue;
                    try
                    {
                        string name = p.ProcessName;
                        if (string.IsNullOrEmpty(name)) continue;
                        long ws = 0;
                        int pid = 0;
                        try { ws = p.WorkingSet64; } catch { }
                        try { pid = p.Id; } catch { }

                        ProcessAggregate agg;
                        if (!map.TryGetValue(name, out agg))
                        {
                            agg = new ProcessAggregate();
                            agg.Name = name;
                            agg.PrimaryPid = pid;
                            agg.PrimaryPidBytes = ws;
                            map[name] = agg;
                        }
                        else if (ws >= agg.PrimaryPidBytes)
                        {
                            agg.PrimaryPid = pid;
                            agg.PrimaryPidBytes = ws;
                        }
                        agg.Count++;
                        agg.WorkingSetBytes += ws;
                    }
                    catch { }
                }
            }
            finally
            {
                for (int i = 0; i < procs.Length; i++)
                {
                    try { if (procs[i] != null) procs[i].Dispose(); } catch { }
                }
            }

            var list = new List<ProcessAggregate>(map.Values);
            list.Sort(delegate(ProcessAggregate a, ProcessAggregate b)
            {
                return b.WorkingSetBytes.CompareTo(a.WorkingSetBytes);
            });

            var sb = new StringBuilder(1024);
            sb.Append("processes (").Append(procs.Length).Append(" total, top ").Append(Math.Min(topN, list.Count)).Append(" by RAM):\n");
            int limit = Math.Min(topN, list.Count);
            for (int i = 0; i < limit; i++)
            {
                ProcessAggregate agg = list[i];
                double mb = agg.WorkingSetBytes / (1024.0 * 1024.0);
                sb.Append(agg.Name);
                if (agg.Count > 1) sb.Append(" x").Append(agg.Count);
                sb.Append(" (").Append(mb.ToString("0")).Append(" MB, pid=").Append(agg.PrimaryPid).Append(")\n");
            }
            return sb.ToString().TrimEnd();
        }

        // ==================== App Catalog & Universal Windows Discovery ====================

        private static ResolvedLaunch ResolveAppTarget(string raw)
        {
            var res = new ResolvedLaunch();
            res.LaunchPath = raw;
            res.DefaultArgs = "";
            res.WorkingDirectory = "";
            res.WindowAppName = "";
            res.IsUrl = false;

            if (IsUncPath(raw))
            {
                return res;
            }

            string low = raw.ToLowerInvariant();

            if (low.StartsWith("http://", StringComparison.Ordinal) || low.StartsWith("https://", StringComparison.Ordinal))
            {
                res.IsUrl = true;
                return res;
            }
            if (low.StartsWith("www.", StringComparison.Ordinal))
            {
                res.IsUrl = true;
                res.LaunchPath = "https://" + raw;
                return res;
            }
            if (low.StartsWith("ms-", StringComparison.Ordinal) ||
                low.StartsWith("shell:", StringComparison.Ordinal) ||
                raw.IndexOf("://", StringComparison.Ordinal) > 0)
            {
                return res;
            }
            if (File.Exists(raw) || Directory.Exists(raw))
            {
                return res;
            }

            string sys32 = Environment.SystemDirectory;
            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

            // Core RU/EN built-in catalog resolved to absolute System32 / Windows paths
            if (low == "calculator" || low == "calc" || low == "calc.exe" || low == "калькулятор")
            {
                res.LaunchPath = Path.Combine(sys32, "calc.exe");
                res.WindowAppName = "CalculatorApp";
                return res;
            }
            if (low == "notepad" || low == "notepad.exe" || low == "блокнот")
            {
                res.LaunchPath = Path.Combine(sys32, "notepad.exe");
                res.WindowAppName = "Notepad";
                return res;
            }
            if (low == "explorer" || low == "explorer.exe" || low == "проводник" || low == "файлы")
            {
                res.LaunchPath = Path.Combine(winDir, "explorer.exe");
                res.WindowAppName = "explorer";
                return res;
            }
            if (low == "cmd" || low == "cmd.exe" || low == "командная строка" || low == "консоль")
            {
                res.LaunchPath = Path.Combine(sys32, "cmd.exe");
                res.WindowAppName = "cmd";
                return res;
            }
            if (low == "powershell" || low == "powershell.exe" || low == "pwsh" || low == "пауэршелл")
            {
                res.LaunchPath = Path.Combine(sys32, @"WindowsPowerShell\v1.0\powershell.exe");
                res.WindowAppName = "powershell";
                return res;
            }
            if (low == "settings" || low == "настройки" || low == "параметры")
            {
                res.LaunchPath = "ms-settings:";
                res.WindowAppName = "SystemSettings";
                return res;
            }
            if (low == "paint" || low == "mspaint" || low == "mspaint.exe" || low == "пейнт" || low == "паинт")
            {
                res.LaunchPath = Path.Combine(sys32, "mspaint.exe");
                res.WindowAppName = "mspaint";
                return res;
            }
            if (low == "taskmgr" || low == "task manager" || low == "диспетчер задач")
            {
                res.LaunchPath = Path.Combine(sys32, "taskmgr.exe");
                res.WindowAppName = "Taskmgr";
                return res;
            }
            if (low == "snip" || low == "snipping" || low == "ножницы")
            {
                res.LaunchPath = "ms-screenclip:";
                return res;
            }
            if (low == "youtube" || low == "ютуб")
            {
                res.IsUrl = true;
                res.LaunchPath = "https://www.youtube.com";
                return res;
            }

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string progFiles86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            if (low == "terminal" || low == "windows terminal" || low == "терминал" || low == "wt")
            {
                string wt = Path.Combine(localAppData, @"Microsoft\WindowsApps\wt.exe");
                res.LaunchPath = File.Exists(wt) ? wt : Path.Combine(sys32, @"WindowsPowerShell\v1.0\powershell.exe");
                res.WindowAppName = "WindowsTerminal";
                return res;
            }
            if (low == "opera" || low == "opera gx" || low == "опера" || low == "опера gx" || low == "опера гх" || low == "оперу" || low == "оперы")
            {
                string op1 = Path.Combine(localAppData, @"Programs\Opera GX\opera.exe");
                string op2 = Path.Combine(localAppData, @"Programs\Opera\opera.exe");
                string op3 = Path.Combine(progFiles, @"Opera\opera.exe");
                if (File.Exists(op1)) { res.LaunchPath = op1; res.WindowAppName = "opera"; return res; }
                if (File.Exists(op2)) { res.LaunchPath = op2; res.WindowAppName = "opera"; return res; }
                if (File.Exists(op3)) { res.LaunchPath = op3; res.WindowAppName = "opera"; return res; }
            }
            if (low == "chrome" || low == "google chrome" || low == "хром" || low == "гугл хром" || low == "хрома")
            {
                string c1 = Path.Combine(progFiles, @"Google\Chrome\Application\chrome.exe");
                string c2 = Path.Combine(progFiles86, @"Google\Chrome\Application\chrome.exe");
                string c3 = Path.Combine(localAppData, @"Google\Chrome\Application\chrome.exe");
                res.WindowAppName = "chrome";
                if (File.Exists(c1)) { res.LaunchPath = c1; return res; }
                if (File.Exists(c2)) { res.LaunchPath = c2; return res; }
                if (File.Exists(c3)) { res.LaunchPath = c3; return res; }
                res.LaunchPath = "chrome";
                return res;
            }
            if (low == "edge" || low == "msedge" || low == "microsoft edge" || low == "эдж" || low == "эйдж" || low == "едж")
            {
                string e1 = Path.Combine(progFiles86, @"Microsoft\Edge\Application\msedge.exe");
                string e2 = Path.Combine(progFiles, @"Microsoft\Edge\Application\msedge.exe");
                res.WindowAppName = "msedge";
                if (File.Exists(e1)) { res.LaunchPath = e1; return res; }
                if (File.Exists(e2)) { res.LaunchPath = e2; return res; }
                res.LaunchPath = "msedge";
                return res;
            }
            if (low == "telegram" || low == "telegram desktop" || low == "телеграм" || low == "телеграмм" || low == "телега" || low == "телегу" || low == "тг" || low == "tg")
            {
                string tg1 = Path.Combine(appData, @"Telegram Desktop\Telegram.exe");
                string tg2 = Path.Combine(localAppData, @"Telegram Desktop\Telegram.exe");
                if (File.Exists(tg1)) { res.LaunchPath = tg1; res.WindowAppName = "Telegram"; return res; }
                if (File.Exists(tg2)) { res.LaunchPath = tg2; res.WindowAppName = "Telegram"; return res; }
            }
            if (low == "spotify" || low == "спотифай")
            {
                string sp1 = Path.Combine(appData, @"Spotify\Spotify.exe");
                string sp2 = Path.Combine(localAppData, @"Microsoft\WindowsApps\Spotify.exe");
                if (File.Exists(sp1)) { res.LaunchPath = sp1; res.WindowAppName = "Spotify"; return res; }
                if (File.Exists(sp2)) { res.LaunchPath = sp2; res.WindowAppName = "Spotify"; return res; }
            }
            if (low == "discord" || low == "дискорд")
            {
                string discDir = Path.Combine(localAppData, "Discord");
                string discExe = ResolveExecutableInDir(discDir, "Discord");
                if (!string.IsNullOrEmpty(discExe) && File.Exists(discExe))
                {
                    res.LaunchPath = discExe;
                    if (string.Equals(Path.GetFileName(discExe), "Update.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        res.DefaultArgs = "--processStart Discord.exe";
                    }
                    res.WindowAppName = "Discord";
                    return res;
                }
            }
            if (low == "vscode" || low == "vs code" || low == "visual studio code" || low == "вс код")
            {
                string vs1 = Path.Combine(localAppData, @"Programs\Microsoft VS Code\Code.exe");
                string vs2 = Path.Combine(progFiles, @"Microsoft VS Code\Code.exe");
                if (File.Exists(vs1)) { res.LaunchPath = vs1; res.WindowAppName = "Code"; return res; }
                if (File.Exists(vs2)) { res.LaunchPath = vs2; res.WindowAppName = "Code"; return res; }
            }
            if (low == "yandex" || low == "яндекс" || low == "яндекс браузер")
            {
                string ya1 = Path.Combine(localAppData, @"Yandex\YandexBrowser\Application\browser.exe");
                string ya2 = Path.Combine(progFiles86, @"Yandex\YandexBrowser\Application\browser.exe");
                if (File.Exists(ya1)) { res.LaunchPath = ya1; res.WindowAppName = "browser"; return res; }
                if (File.Exists(ya2)) { res.LaunchPath = ya2; res.WindowAppName = "browser"; return res; }
            }

            // Translate common Russian app names to English tokens before universal discovery
            string searchQuery = TranslateRussianAppAlias(low);

            // Dedicated Codex resolver (NEVER aliases Codex -> ChatGPT; prefers main non-numbered Codex over Codex N clones)
            if (TryResolveCodexApp(raw, searchQuery, res))
            {
                return res;
            }

            // Universal Windows app discovery: User JSON catalog + App Paths + Start Menu + Desktop + WindowsApps + UWP
            DiscoveredApp discovered = DiscoverInstalledAppEntry(searchQuery);
            if (discovered == null && !string.Equals(searchQuery, low, StringComparison.Ordinal))
            {
                discovered = DiscoverInstalledAppEntry(low);
            }
            if (discovered != null && !string.IsNullOrEmpty(discovered.LaunchPath))
            {
                res.LaunchPath = discovered.LaunchPath;
                res.DefaultArgs = discovered.DefaultArgs ?? "";
                res.WorkingDirectory = discovered.WorkingDirectory ?? "";
                res.WindowAppName = discovered.WindowAppName ?? "";
                return res;
            }

            // Fallback built-in UWP shell:AppsFolder catalog for common Windows 11 packaged apps
            string uwpAumid;
            string uwpWinName;
            if (TryResolveBuiltInUwpApp(low, searchQuery, out uwpAumid, out uwpWinName))
            {
                res.LaunchPath = @"shell:AppsFolder\" + uwpAumid;
                res.WindowAppName = uwpWinName;
                return res;
            }

            return res;
        }

        internal static string ResolveAppAliasForTest(string target)
        {
            if (string.IsNullOrWhiteSpace(target)) return string.Empty;
            string low = target.Trim().Trim('"').ToLowerInvariant();
            if (low.EndsWith(".exe", StringComparison.Ordinal) || low.EndsWith(".lnk", StringComparison.Ordinal))
            {
                low = low.Substring(0, low.Length - 4).Trim();
            }
            if (low.Length == 0) return string.Empty;
            return TranslateRussianAppAlias(low);
        }

        private static string ExtractCodexCloneNumber(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            try
            {
                Match m = CodexCloneNumberRegex.Match(text);
                if (m.Success && m.Groups.Count > 1)
                {
                    return m.Groups[1].Value;
                }
            }
            catch { }
            return string.Empty;
        }

        private static bool ContainsCloneKeyword(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string low = text.ToLowerInvariant();
            return low.IndexOf("клон", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("clone", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("копия", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("copy", StringComparison.Ordinal) >= 0;
        }

        private static bool IsCodexCloneName(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return !string.IsNullOrEmpty(ExtractCodexCloneNumber(text)) || ContainsCloneKeyword(text);
        }

        private static bool IsPlainCodexQuery(string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return false;
            string alias = ResolveAppAliasForTest(query);
            return string.Equals(alias, "codex", StringComparison.Ordinal) &&
                   string.IsNullOrEmpty(ExtractCodexCloneNumber(query)) &&
                   !ContainsCloneKeyword(query);
        }

        private static bool ShouldSkipCloneCandidateForPlainCodex(string rawQuery, WindowCandidate candidate)
        {
            if (candidate == null || !IsPlainCodexQuery(rawQuery)) return false;
            string proc = GetProcessNameSafe(candidate.Hwnd);
            if (IsBrowserProcessName(proc)) return true;
            if (IsCodexCloneName(candidate.Desc))
            {
                // Prefer launching main non-numbered Codex.lnk / Codex.exe if installed on disk rather than focusing Codex 5 clone
                string mainInstall = FindBestCodexInstallPath(string.Empty, false);
                if (!string.IsNullOrEmpty(mainInstall))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool TryResolveCodexApp(string raw, string searchQuery, ResolvedLaunch res)
        {
            string q = (searchQuery ?? raw ?? string.Empty).Trim().ToLowerInvariant();
            if (q.EndsWith(".lnk", StringComparison.Ordinal) || q.EndsWith(".exe", StringComparison.Ordinal))
            {
                q = q.Substring(0, q.Length - 4).Trim();
            }

            bool isCodex = (q == "codex" ||
                            q == "openai codex" ||
                            q.StartsWith("codex ", StringComparison.Ordinal) ||
                            q.StartsWith("codex-", StringComparison.Ordinal) ||
                            q.StartsWith("codex_", StringComparison.Ordinal) ||
                            q.StartsWith("codex#", StringComparison.Ordinal) ||
                            q.StartsWith("codex(", StringComparison.Ordinal) ||
                            (q.StartsWith("codex", StringComparison.Ordinal) &&
                             q.Length <= 8 &&
                             !string.IsNullOrEmpty(ExtractCodexCloneNumber(q))));
            if (!isCodex)
            {
                return false;
            }

            string requestedClone = ExtractCodexCloneNumber(q);
            bool wantsClone = !string.IsNullOrEmpty(requestedClone) || ContainsCloneKeyword(q);

            string bestPath = FindBestCodexInstallPath(requestedClone, wantsClone);
            if (!string.IsNullOrEmpty(bestPath))
            {
                res.LaunchPath = bestPath;
                res.WindowAppName = string.IsNullOrEmpty(requestedClone) ? "Codex" : ("Codex " + requestedClone);
                return true;
            }
            return false;
        }

        private static string FindBestCodexInstallPath(string requestedClone, bool wantsClone)
        {
            string bestPath = null;
            int bestScore = 0;

            string userDesktop = GetKnownDesktopDir();
            string commonDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
            string userStart = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Windows\Start Menu\Programs");
            string commonStart = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                @"Microsoft\Windows\Start Menu\Programs");
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            ScanCodexShortcutsRecursive(userDesktop, 0, 0, requestedClone, wantsClone, 20, ref bestPath, ref bestScore);
            ScanCodexShortcutsRecursive(commonDesktop, 0, 0, requestedClone, wantsClone, 15, ref bestPath, ref bestScore);
            ScanCodexShortcutsRecursive(userStart, 0, 3, requestedClone, wantsClone, 15, ref bestPath, ref bestScore);
            ScanCodexShortcutsRecursive(commonStart, 0, 3, requestedClone, wantsClone, 10, ref bestPath, ref bestScore);

            if (!string.IsNullOrEmpty(localAppData))
            {
                string[] directExes = new string[]
                {
                    Path.Combine(localAppData, @"Programs\Codex\Codex.exe"),
                    Path.Combine(localAppData, @"Programs\OpenAI Codex\Codex.exe"),
                    Path.Combine(localAppData, @"Microsoft\WindowsApps\Codex.exe")
                };
                for (int i = 0; i < directExes.Length; i++)
                {
                    if (File.Exists(directExes[i]))
                    {
                        EvaluateCodexInstallCandidate(directExes[i], requestedClone, wantsClone, 25, ref bestPath, ref bestScore);
                    }
                }
            }

            return bestPath;
        }

        private static void ScanCodexShortcutsRecursive(
            string dir,
            int depth,
            int maxDepth,
            string requestedClone,
            bool wantsClone,
            int locationBonus,
            ref string bestPath,
            ref int bestScore)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;

            try
            {
                string[] files = Directory.GetFiles(dir, "*.lnk");
                for (int i = 0; i < files.Length; i++)
                {
                    EvaluateCodexInstallCandidate(files[i], requestedClone, wantsClone, locationBonus, ref bestPath, ref bestScore);
                }
            }
            catch { }

            if (depth >= maxDepth) return;

            try
            {
                string[] subDirs = Directory.GetDirectories(dir);
                for (int i = 0; i < subDirs.Length; i++)
                {
                    string folderName = Path.GetFileName(subDirs[i]).ToLowerInvariant();
                    if (folderName == "startup" || folderName == "автозагрузка") continue;
                    ScanCodexShortcutsRecursive(subDirs[i], depth + 1, maxDepth, requestedClone, wantsClone, locationBonus, ref bestPath, ref bestScore);
                }
            }
            catch { }
        }

        private static void EvaluateCodexInstallCandidate(
            string filePath,
            string requestedClone,
            bool wantsClone,
            int locationBonus,
            ref string bestPath,
            ref int bestScore)
        {
            if (string.IsNullOrEmpty(filePath) || IsUncPath(filePath)) return;
            string name = Path.GetFileNameWithoutExtension(filePath);
            if (string.IsNullOrEmpty(name)) return;

            string low = name.Trim().ToLowerInvariant();
            if (low.IndexOf("codex", StringComparison.Ordinal) < 0) return;
            if (low.IndexOf("chatgpt", StringComparison.Ordinal) >= 0) return;
            if (IsUtilityShortcutName(low)) return;

            string candClone = ExtractCodexCloneNumber(low);
            bool candIsClone = !string.IsNullOrEmpty(candClone) || ContainsCloneKeyword(low);

            int score = 0;
            if (!string.IsNullOrEmpty(requestedClone))
            {
                if (!string.Equals(candClone, requestedClone, StringComparison.Ordinal)) return;
                if (low == ("codex " + requestedClone) || low == ("codex" + requestedClone))
                {
                    score = 1000 + locationBonus;
                }
                else
                {
                    score = 820 + locationBonus - Math.Min(100, low.Length);
                }
            }
            else if (!wantsClone)
            {
                // User asked for main non-numbered Codex: NEVER pick a numbered/clone shortcut (e.g. Codex 5)
                if (candIsClone) return;
                if (low == "codex")
                {
                    score = 1000 + locationBonus;
                }
                else if (low == "openai codex")
                {
                    score = 920 + locationBonus;
                }
                else
                {
                    score = 720 + locationBonus - Math.Min(100, low.Length);
                }
            }
            else
            {
                score = (candIsClone ? 900 : 600) + locationBonus - Math.Min(100, low.Length);
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestPath = filePath;
            }
        }

        private static bool TryResolveBuiltInUwpApp(string low, string mapped, out string aumid, out string windowAppName)
        {
            aumid = null;
            windowAppName = "";

            if (low == "store" || low == "microsoft store" || low == "магазин")
            {
                aumid = "Microsoft.WindowsStore_8wekyb3d8bbwe!App";
                windowAppName = "WinStore.App";
                return true;
            }
            if (low == "photos" || low == "фотографии" || low == "фото")
            {
                aumid = "Microsoft.Windows.Photos_8wekyb3d8bbwe!App";
                windowAppName = "Photos";
                return true;
            }
            if (low == "clock" || low == "часы" || low == "будильник" || low == "таймер")
            {
                aumid = "Microsoft.WindowsAlarms_8wekyb3d8bbwe!App";
                windowAppName = "Time";
                return true;
            }
            if (low == "camera" || low == "камера")
            {
                aumid = "Microsoft.WindowsCamera_8wekyb3d8bbwe!App";
                windowAppName = "WindowsCamera";
                return true;
            }
            if (low == "xbox")
            {
                aumid = "Microsoft.GamingApp_8wekyb3d8bbwe!Microsoft.Xbox.App";
                windowAppName = "XboxPcApp";
                return true;
            }
            if (low == "sticky notes" || low == "записки")
            {
                aumid = "Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe!App";
                windowAppName = "Microsoft.Notes";
                return true;
            }
            if (low == "sound recorder" || low == "диктофон")
            {
                aumid = "Microsoft.WindowsSoundRecorder_8wekyb3d8bbwe!App";
                windowAppName = "SoundRec";
                return true;
            }
            if (low == "whatsapp" || mapped == "whatsapp")
            {
                aumid = "5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App";
                windowAppName = "WhatsApp.Root";
                return true;
            }
            if (low == "codex" || mapped == "codex")
            {
                aumid = "OpenAI.Codex_2p2nqsd0c76g0!App";
                windowAppName = "Codex";
                return true;
            }
            if (low == "chatgpt" || mapped == "chatgpt")
            {
                aumid = "OpenAI.ChatGPT-Desktop_2p2nqsd0c76g0!App";
                windowAppName = "ChatGPT";
                return true;
            }
            return false;
        }

        private static string TranslateRussianAppAlias(string low)
        {
            if (low == "опера" || low == "опера gx" || low == "опера гх" || low == "оперу" || low == "оперы") return "opera gx";
            if (low == "телеграм" || low == "телеграмм" || low == "телега" || low == "телегу" || low == "тг") return "telegram";
            if (low == "хром" || low == "гугл хром") return "chrome";
            if (low == "дискорд") return "discord";
            if (low == "обс" || low == "обс студио") return "obs";
            if (low == "капкат") return "capcut";
            if (low == "стим") return "steam";
            if (low == "антигравити" || low == "антиграв") return "antigravity";
            if (low == "чатгпт" || low == "чат гпт" || low == "чатджпт" || low == "чат джипити" ||
                low == "chatgpt" || low == "chatgpt desktop")
            {
                return "chatgpt";
            }
            if (low == "кодекс" || low == "кодекса" || low == "кодексу" ||
                low == "codex" || low == "openai codex" ||
                low == "основной кодекс" || low == "основной codex" ||
                low == "основное приложение кодекс" || low == "основное приложение codex")
            {
                return "codex";
            }
            if (low.StartsWith("кодекс ", StringComparison.Ordinal))
            {
                string rest = low.Substring("кодекс ".Length).Trim();
                return rest.Length > 0 ? ("codex " + rest) : "codex";
            }
            if (low == "клод") return "claude";
            if (low == "ворд") return "word";
            if (low == "эксель") return "excel";
            if (low == "поверпоинт" || low == "пауэрпоинт") return "powerpoint";
            if (low == "фотошоп") return "photoshop";
            if (low == "блендер") return "blender";
            if (low == "фигма") return "figma";
            if (low == "файрфокс" || low == "мозилла") return "firefox";
            if (low == "ватсап" || low == "вотсап") return "whatsapp";
            if (low == "зум") return "zoom";
            if (low == "винрар") return "winrar";
            if (low == "торрент") return "torrent";
            if (low == "vscode" || low == "vs code" || low == "вс код") return "visual studio code";
            if (low == "т3 код" || low == "т3" || low == "t3") return "t3 code";
            return low;
        }

        private static DiscoveredApp DiscoverInstalledAppEntry(string query)
        {
            if (string.IsNullOrEmpty(query)) return null;

            string q = query.Trim().ToLowerInvariant();
            if (q.EndsWith(".exe", StringComparison.Ordinal)) q = q.Substring(0, q.Length - 4);
            if (q.EndsWith(".lnk", StringComparison.Ordinal)) q = q.Substring(0, q.Length - 4);
            q = q.Trim();
            if (q.Length == 0) return null;

            string mapped = TranslateRussianAppAlias(q);
            if (!string.Equals(mapped, q, StringComparison.Ordinal))
            {
                q = mapped;
            }

            string qNorm = NormalizeAlnum(q);
            string[] qTokens = q.Split(new char[] { ' ', '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
            bool wantsUninstall = q.IndexOf("uninstall", StringComparison.Ordinal) >= 0 || q.IndexOf("удалить", StringComparison.Ordinal) >= 0;
            bool shortQuery = qNorm.Length <= 3;
            bool queryIsCodex = (q == "codex" || q.StartsWith("codex ", StringComparison.Ordinal) || q == "openai codex");
            bool queryIsChatGpt = (q == "chatgpt" || q == "chatgpt desktop");
            string requestedCodexClone = queryIsCodex ? ExtractCodexCloneNumber(q) : string.Empty;
            bool queryWantsCodexClone = queryIsCodex && (!string.IsNullOrEmpty(requestedCodexClone) || ContainsCloneKeyword(q));

            List<DiscoveredApp> apps = GetOrBuildAppIndex();

            DiscoveredApp best = null;
            int bestScore = 0;

            for (int i = 0; i < apps.Count; i++)
            {
                DiscoveredApp app = apps[i];
                if (!wantsUninstall && IsUtilityShortcutName(app.DisplayNameLower)) continue;

                string appWinLow = NormalizeWindowAppToken(app.WindowAppName);
                if (queryIsCodex)
                {
                    if (appWinLow == "chatgpt" || app.DisplayNameLower == "chatgpt" || app.DisplayNameLower == "chatgpt desktop")
                    {
                        continue;
                    }
                    if (!string.IsNullOrEmpty(requestedCodexClone))
                    {
                        string appClone = ExtractCodexCloneNumber(app.DisplayNameLower);
                        if (!string.Equals(appClone, requestedCodexClone, StringComparison.Ordinal))
                        {
                            continue;
                        }
                    }
                }
                else if (queryIsChatGpt)
                {
                    if (appWinLow == "codex" ||
                        (!string.IsNullOrEmpty(app.LaunchPath) &&
                         app.LaunchPath.IndexOf("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) >= 0) ||
                        (app.DisplayNameLower.IndexOf("codex", StringComparison.Ordinal) >= 0 &&
                         app.DisplayNameLower.IndexOf("chatgpt", StringComparison.Ordinal) < 0))
                    {
                        continue;
                    }
                }

                int score = 0;
                if (app.DisplayNameLower == q || (qNorm.Length > 0 && app.NormalizedAlnum == qNorm))
                {
                    score = 1000 + app.Priority * 10;
                }
                else if (StartsWithWordBoundary(app.DisplayNameLower, q))
                {
                    score = 880 + app.Priority * 10 - Math.Min(150, app.DisplayNameLower.Length);
                }
                else if (ContainsWholeWord(app.DisplayNameLower, q))
                {
                    score = 720 + app.Priority * 10 - Math.Min(150, app.DisplayNameLower.Length);
                }
                else if (!shortQuery &&
                         (app.DisplayNameLower.StartsWith(q, StringComparison.Ordinal) ||
                          (qNorm.Length >= 4 && app.NormalizedAlnum.StartsWith(qNorm, StringComparison.Ordinal))))
                {
                    score = 620 + app.Priority * 10 - Math.Min(150, app.DisplayNameLower.Length);
                }
                else if (!shortQuery && qNorm.Length >= 4 &&
                         (app.DisplayNameLower.IndexOf(q, StringComparison.Ordinal) >= 0 ||
                          app.NormalizedAlnum.IndexOf(qNorm, StringComparison.Ordinal) >= 0))
                {
                    score = 450 + app.Priority * 10 - Math.Min(150, app.DisplayNameLower.Length);
                }
                else if (qTokens.Length > 1)
                {
                    bool allMatch = true;
                    for (int t = 0; t < qTokens.Length; t++)
                    {
                        if (app.DisplayNameLower.IndexOf(qTokens[t], StringComparison.Ordinal) < 0)
                        {
                            allMatch = false;
                            break;
                        }
                    }
                    if (allMatch)
                    {
                        score = 400 + app.Priority * 10 - Math.Min(150, app.DisplayNameLower.Length);
                    }
                }

                if (score > 0 && queryIsCodex && !queryWantsCodexClone && IsCodexCloneName(app.DisplayNameLower))
                {
                    score = Math.Max(1, score - 500);
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    best = app;
                }
            }

            return best;
        }

        private static bool IsWordSep(char c)
        {
            return !char.IsLetterOrDigit(c);
        }

        private static bool StartsWithWordBoundary(string text, string prefix)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(prefix)) return false;
            if (!text.StartsWith(prefix, StringComparison.Ordinal)) return false;
            if (text.Length == prefix.Length) return true;
            return IsWordSep(text[prefix.Length]);
        }

        private static bool ContainsWholeWord(string text, string word)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(word)) return false;
            int idx = text.IndexOf(word, StringComparison.Ordinal);
            while (idx >= 0)
            {
                bool leftOk = (idx == 0) || IsWordSep(text[idx - 1]);
                int end = idx + word.Length;
                bool rightOk = (end == text.Length) || IsWordSep(text[end]);
                if (leftOk && rightOk) return true;
                idx = text.IndexOf(word, idx + 1, StringComparison.Ordinal);
            }
            return false;
        }

        private static List<DiscoveredApp> GetOrBuildAppIndex()
        {
            lock (AppIndexLock)
            {
                if (_cachedApps != null && (DateTime.UtcNow - _cachedAppsUtc) < AppCacheTtl)
                {
                    return _cachedApps;
                }

                var list = new List<DiscoveredApp>(320);

                // 0. User-configured aliases from %USERPROFILE%\.gemini\config\agent-desktop-apps.json (skip profile_restricted_apps!)
                ScanAgentDesktopAppsJson(list);

                // 1. Registry App Paths (HKCU + HKLM)
                ScanRegistryAppPaths(Registry.CurrentUser, list);
                ScanRegistryAppPaths(Registry.LocalMachine, list);

                // 2. Start Menu .lnk folders (User + Common ProgramData)
                string userStart = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    @"Microsoft\Windows\Start Menu\Programs");
                string commonStart = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    @"Microsoft\Windows\Start Menu\Programs");

                ScanShortcutDirectory(userStart, 0, 4, 2, list);
                ScanShortcutDirectory(commonStart, 0, 4, 2, list);

                // 3. Desktop .lnk folders (User + Public Desktop)
                ScanShortcutDirectory(GetKnownDesktopDir(), 0, 0, 2, list);
                ScanShortcutDirectory(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), 0, 0, 2, list);

                // 4. WindowsApps Store execution aliases
                string winApps = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    @"Microsoft\WindowsApps");
                ScanWindowsAppsDirectory(winApps, list);

                _cachedApps = list;
                _cachedAppsUtc = DateTime.UtcNow;
                return list;
            }
        }

        private static void ScanAgentDesktopAppsJson(List<DiscoveredApp> dest)
        {
            try
            {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (string.IsNullOrEmpty(userProfile)) return;

                string jsonPath = Path.Combine(userProfile, @".gemini\config\agent-desktop-apps.json");
                if (!File.Exists(jsonPath)) return;

                // Hardened ReparsePoint and 512KB size check BEFORE reading
                if (SecurityPolicy.IsReparsePointPath(jsonPath)) return;
                var fi = new FileInfo(jsonPath);
                if (fi.Length <= 0 || fi.Length > MaxAgentCatalogBytes) return;

                string rawJson = File.ReadAllText(jsonPath, Encoding.UTF8);
                if (string.IsNullOrEmpty(rawJson)) return;

                var serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = (int)MaxAgentCatalogBytes * 2;
                var root = serializer.DeserializeObject(rawJson) as Dictionary<string, object>;
                if (root == null) return;

                // Load ONLY verified "apps" section — intentionally SKIP "profile_restricted_apps"!
                object appsObj;
                if (root.TryGetValue("apps", out appsObj))
                {
                    IngestAgentDesktopCatalogSection(appsObj as Dictionary<string, object>, dest);
                }
            }
            catch { }
        }

        private static void IngestAgentDesktopCatalogSection(Dictionary<string, object> section, List<DiscoveredApp> dest)
        {
            if (section == null) return;
            string currentUserKeyPrefix = (Environment.UserName ?? string.Empty).Trim().ToLowerInvariant();
            foreach (KeyValuePair<string, object> kv in section)
            {
                var entry = kv.Value as Dictionary<string, object>;
                if (entry == null) continue;

                string kind = GetDictString(entry, "kind").ToLowerInvariant();
                string id = GetDictString(entry, "id");
                string configuredPath = GetDictString(entry, "path");
                if (string.IsNullOrEmpty(configuredPath))
                {
                    configuredPath = GetDictString(entry, "exe_path");
                }
                if (string.IsNullOrEmpty(configuredPath))
                {
                    configuredPath = GetDictString(entry, "user_path");
                }
                if (string.IsNullOrEmpty(configuredPath) && currentUserKeyPrefix.Length > 0)
                {
                    configuredPath = GetDictString(entry, currentUserKeyPrefix + "_path");
                }
                string configuredDir = GetDictString(entry, "dir");
                if (string.IsNullOrEmpty(configuredDir))
                {
                    configuredDir = GetDictString(entry, "install_dir");
                }
                if (string.IsNullOrEmpty(configuredDir))
                {
                    configuredDir = GetDictString(entry, "user_dir");
                }
                if (string.IsNullOrEmpty(configuredDir) && currentUserKeyPrefix.Length > 0)
                {
                    configuredDir = GetDictString(entry, currentUserKeyPrefix + "_dir");
                }
                string cwd = GetDictString(entry, "cwd");
                string windowAppName = GetDictString(entry, "window_app_name");
                string defaultArgs = GetDictArgsString(entry, "args");

                string launchPath = null;
                if (kind == "uwp_aumid" && !string.IsNullOrEmpty(id) && IsValidUwpAumid(id))
                {
                    launchPath = @"shell:AppsFolder\" + id;
                }
                else if (!string.IsNullOrEmpty(configuredPath) && !IsUncPath(configuredPath) && File.Exists(configuredPath))
                {
                    launchPath = configuredPath;
                }
                else if (!string.IsNullOrEmpty(id) && !IsUncPath(id) && File.Exists(id))
                {
                    launchPath = id;
                }
                else if (!string.IsNullOrEmpty(configuredDir) && !IsUncPath(configuredDir) && Directory.Exists(configuredDir))
                {
                    launchPath = ResolveExecutableInDir(configuredDir, windowAppName);
                }

                if (string.IsNullOrEmpty(launchPath)) continue;

                var names = new List<string>(8);
                if (!string.IsNullOrEmpty(kv.Key)) names.Add(kv.Key.Replace('_', ' '));
                string dispName = GetDictString(entry, "name");
                if (!string.IsNullOrEmpty(dispName)) names.Add(dispName);

                object aliasesObj;
                if (entry.TryGetValue("aliases", out aliasesObj))
                {
                    var arr = aliasesObj as object[];
                    if (arr != null)
                    {
                        for (int i = 0; i < arr.Length; i++)
                        {
                            string s = arr[i] as string;
                            if (!string.IsNullOrEmpty(s)) names.Add(s);
                        }
                    }
                    else
                    {
                        var al = aliasesObj as ArrayList;
                        if (al != null)
                        {
                            for (int i = 0; i < al.Count; i++)
                            {
                                string s = al[i] as string;
                                if (!string.IsNullOrEmpty(s)) names.Add(s);
                            }
                        }
                    }
                }

                bool isCodexCatalogEntry =
                    string.Equals(kv.Key, "codex", StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrEmpty(id) && id.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase));
                bool isChatGptCatalogEntry =
                    !isCodexCatalogEntry &&
                    (string.Equals(kv.Key, "chatgpt", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(NormalizeWindowAppToken(windowAppName), "chatgpt", StringComparison.Ordinal));

                if (isCodexCatalogEntry &&
                    string.Equals(NormalizeWindowAppToken(windowAppName), "chatgpt", StringComparison.Ordinal))
                {
                    windowAppName = "Codex";
                }

                int entryPriority = (isCodexCatalogEntry && kind == "uwp_aumid") ? 1 : 5;

                for (int i = 0; i < names.Count; i++)
                {
                    string low = names[i].Trim().ToLowerInvariant();
                    if (low.Length == 0) continue;
                    if (isCodexCatalogEntry &&
                        (low == "chatgpt" || low == "чатгпт" || low == "чат гпт" || low == "chatgpt desktop"))
                    {
                        continue;
                    }
                    if (isChatGptCatalogEntry &&
                        (low.IndexOf("codex", StringComparison.Ordinal) >= 0 ||
                         low.IndexOf("кодекс", StringComparison.Ordinal) >= 0))
                    {
                        continue;
                    }

                    var item = new DiscoveredApp();
                    item.DisplayNameLower = low;
                    item.NormalizedAlnum = NormalizeAlnum(low);
                    item.LaunchPath = launchPath;
                    item.DefaultArgs = defaultArgs;
                    item.WorkingDirectory = cwd;
                    item.WindowAppName = windowAppName;
                    item.Priority = entryPriority;
                    dest.Add(item);
                }
            }
        }

        private static string ResolveExecutableInDir(string dir, string windowAppName)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;
            try
            {
                string preferred = (windowAppName ?? "").Trim();
                if (preferred.Length > 0)
                {
                    if (!preferred.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        preferred = preferred + ".exe";
                    }
                    string direct = Path.Combine(dir, preferred);
                    if (File.Exists(direct)) return direct;

                    string[] subDirs = Directory.GetDirectories(dir);
                    Array.Sort(subDirs, StringComparer.OrdinalIgnoreCase);
                    for (int i = subDirs.Length - 1; i >= 0; i--)
                    {
                        string subDirect = Path.Combine(subDirs[i], preferred);
                        if (File.Exists(subDirect)) return subDirect;
                    }
                }

                string updateExe = Path.Combine(dir, "Update.exe");
                if (File.Exists(updateExe)) return updateExe;

                string[] exes = Directory.GetFiles(dir, "*.exe");
                if (exes.Length > 0) return exes[0];
            }
            catch { }
            return null;
        }

        private static string GetDictArgsString(Dictionary<string, object> dict, string key)
        {
            if (dict == null || string.IsNullOrEmpty(key)) return "";
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return "";

            string asStr = val as string;
            if (asStr != null) return asStr.Trim();

            var parts = new List<string>(4);
            var arr = val as object[];
            if (arr != null)
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    if (arr[i] != null) parts.Add(QuoteArgIfNeeded(arr[i].ToString()));
                }
            }
            else
            {
                var al = val as ArrayList;
                if (al != null)
                {
                    for (int i = 0; i < al.Count; i++)
                    {
                        if (al[i] != null) parts.Add(QuoteArgIfNeeded(al[i].ToString()));
                    }
                }
            }
            return string.Join(" ", parts.ToArray());
        }

        private static string QuoteArgIfNeeded(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return "\"\"";
            if (arg.IndexOf(' ') < 0 && arg.IndexOf('\t') < 0 && arg.IndexOf('"') < 0)
            {
                return arg;
            }
            return "\"" + arg.Replace("\"", "\\\"") + "\"";
        }

        private static string GetDictString(Dictionary<string, object> dict, string key)
        {
            if (dict == null || string.IsNullOrEmpty(key)) return "";
            object val;
            if (dict.TryGetValue(key, out val) && val != null)
            {
                return val.ToString().Trim();
            }
            return "";
        }

        private static void ScanRegistryAppPaths(RegistryKey root, List<DiscoveredApp> dest)
        {
            try
            {
                using (RegistryKey key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths"))
                {
                    if (key == null) return;
                    string[] subNames = key.GetSubKeyNames();
                    for (int i = 0; i < subNames.Length; i++)
                    {
                        string subName = subNames[i];
                        try
                        {
                            using (RegistryKey sub = key.OpenSubKey(subName))
                            {
                                if (sub == null) continue;
                                object valObj = sub.GetValue(null);
                                string pathVal = valObj != null ? valObj.ToString().Trim().Trim('"') : "";
                                if (pathVal.Length == 0 || IsUncPath(pathVal)) continue;

                                pathVal = Environment.ExpandEnvironmentVariables(pathVal);
                                if (IsUncPath(pathVal) || !File.Exists(pathVal)) continue;

                                string baseName = Path.GetFileNameWithoutExtension(subName).ToLowerInvariant();
                                if (baseName.Length == 0) continue;

                                var item = new DiscoveredApp();
                                item.DisplayNameLower = baseName;
                                item.NormalizedAlnum = NormalizeAlnum(baseName);
                                item.LaunchPath = pathVal;
                                item.Priority = 3;
                                dest.Add(item);
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        private static void ScanShortcutDirectory(string dir, int depth, int maxDepth, int priority, List<DiscoveredApp> dest)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;

            try
            {
                string[] files = Directory.GetFiles(dir, "*.lnk");
                for (int i = 0; i < files.Length; i++)
                {
                    string file = files[i];
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (string.IsNullOrEmpty(name)) continue;

                    string low = name.Trim().ToLowerInvariant();
                    var item = new DiscoveredApp();
                    item.DisplayNameLower = low;
                    item.NormalizedAlnum = NormalizeAlnum(low);
                    item.LaunchPath = file;
                    item.Priority = priority;
                    dest.Add(item);
                }
            }
            catch { }

            if (depth >= maxDepth) return;

            try
            {
                string[] subDirs = Directory.GetDirectories(dir);
                for (int i = 0; i < subDirs.Length; i++)
                {
                    string folderName = Path.GetFileName(subDirs[i]).ToLowerInvariant();
                    if (folderName == "startup" || folderName == "автозагрузка") continue;
                    ScanShortcutDirectory(subDirs[i], depth + 1, maxDepth, priority, dest);
                }
            }
            catch { }
        }

        private static void ScanWindowsAppsDirectory(string dir, List<DiscoveredApp> dest)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            try
            {
                string[] files = Directory.GetFiles(dir, "*.exe");
                for (int i = 0; i < files.Length; i++)
                {
                    string file = files[i];
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (string.IsNullOrEmpty(name)) continue;

                    string low = name.Trim().ToLowerInvariant();
                    var item = new DiscoveredApp();
                    item.DisplayNameLower = low;
                    item.NormalizedAlnum = NormalizeAlnum(low);
                    item.LaunchPath = file;
                    item.Priority = 1;
                    dest.Add(item);
                }
            }
            catch { }
        }

        private static bool IsUtilityShortcutName(string low)
        {
            return low.IndexOf("uninstall", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("деинсталл", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("удалить", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("readme", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("documentation", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("website", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("manual", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("release notes", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("faq", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("pydoc", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("safe mode", StringComparison.Ordinal) >= 0;
        }

        private static string NormalizeAlnum(string s)
        {
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        private static string NormalizeWindowAppToken(string windowAppName)
        {
            if (string.IsNullOrEmpty(windowAppName)) return "";
            string tok = windowAppName.Trim().ToLowerInvariant();
            if (tok.EndsWith(".exe", StringComparison.Ordinal))
            {
                tok = tok.Substring(0, tok.Length - 4).Trim();
            }
            return tok;
        }

        private static string GetMatchTokenFromPath(string resolved)
        {
            if (string.IsNullOrEmpty(resolved)) return "";
            if (resolved.IndexOf("://", StringComparison.Ordinal) > 0 ||
                resolved.StartsWith("ms-", StringComparison.OrdinalIgnoreCase) ||
                resolved.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            {
                return "";
            }
            try
            {
                string name = Path.GetFileNameWithoutExtension(resolved);
                return (name ?? "").Trim().ToLowerInvariant();
            }
            catch
            {
                return "";
            }
        }

        // ==================== Window Discovery, Scoring & Matching Helpers ====================

        private static bool IsOwnProcessWindow(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero || CurrentPid == 0) return false;
            try
            {
                uint pid;
                NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
                return pid == CurrentPid;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsEligibleExternalWindow(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return false;
            if (!NativeMethods.IsWindowVisible(hWnd)) return false;
            if (IsOwnProcessWindow(hWnd)) return false;
            try
            {
                if (NativeMethods.IsWindowCloaked(hWnd)) return false;
            }
            catch { }
            return true;
        }

        // Synchronized with ScreenAndUia.cs isLargeMainFrameless logic so Electron/Chromium frameless main windows aren't treated as popups
        private static bool IsPopupOrOwnedWindow(IntPtr hWnd)
        {
            try
            {
                if (NativeMethods.GetWindow(hWnd, NativeMethods.GW_OWNER) != IntPtr.Zero) return true;
                long style = NativeMethods.GetWindowStyle(hWnd).ToInt64();
                long exStyle = NativeMethods.GetWindowExStyle(hWnd).ToInt64();
                bool hasPopupStyle = (unchecked((ulong)style) & (ulong)NativeMethods.WS_POPUP) != 0UL;
                bool isToolWindow = (exStyle & (long)NativeMethods.WS_EX_TOOLWINDOW) != 0L;
                if (isToolWindow) return true;
                if (!hasPopupStyle) return false;

                bool iconic = NativeMethods.IsIconic(hWnd);
                if (iconic) return false;
                bool zoomed = NativeMethods.IsZoomed(hWnd);
                NativeMethods.RECT rect;
                bool hasRect = NativeMethods.GetWindowRect(hWnd, out rect);
                int w = hasRect ? (rect.Right - rect.Left) : 0;
                int h = hasRect ? (rect.Bottom - rect.Top) : 0;
                bool isLargeMainFrameless = zoomed || (hasRect && w >= 750 && h >= 500);
                return !isLargeMainFrameless;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsPermissionPopupTitle(string titleLow)
        {
            if (string.IsNullOrEmpty(titleLow)) return false;
            return titleLow.IndexOf("запрашивает разрешение", StringComparison.Ordinal) >= 0 ||
                   titleLow.IndexOf("разрешение", StringComparison.Ordinal) >= 0 ||
                   titleLow.IndexOf("requests permission", StringComparison.Ordinal) >= 0 ||
                   titleLow.IndexOf("permission", StringComparison.Ordinal) >= 0;
        }

        private static Dictionary<IntPtr, string> SnapshotVisibleWindows()
        {
            var map = new Dictionary<IntPtr, string>();
            NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (!IsEligibleExternalWindow(hWnd)) return true;
                string title = GetWindowTitleSafe(hWnd);
                if (IsIgnoredWindowTitle(title)) return true;
                map[hWnd] = title;
                return true;
            }, IntPtr.Zero);
            return map;
        }

        private static IntPtr FindWindowByQuery(string query, int index, out string matchedName, out int totalMatches)
        {
            matchedName = "";
            totalMatches = 0;
            WindowCandidate best = FindBestWindowCandidate(query, index, false, out totalMatches);
            if (best == null) return IntPtr.Zero;
            matchedName = best.Desc;
            return best.Hwnd;
        }

        private static WindowCandidate FindBestWindowCandidate(string query, int index, bool nonPopupOnly, out int totalMatches)
        {
            return FindBestWindowCandidateInternal(query, index, nonPopupOnly, false, false, out totalMatches);
        }

        private static WindowCandidate FindBestWindowCandidateInternal(
            string query,
            int index,
            bool nonPopupOnly,
            bool skipBrowsers,
            bool skipShellWindows,
            out int totalMatches)
        {
            totalMatches = 0;
            if (string.IsNullOrEmpty(query)) return null;

            int targetIndex = index > 0 ? index : 1;
            string q = query.Trim().ToLowerInvariant();
            if (q.Length == 0) return null;

            bool queryWantsPermission = q.IndexOf("разрешен", StringComparison.Ordinal) >= 0 ||
                                        q.IndexOf("permission", StringComparison.Ordinal) >= 0;
            bool plainCodexQuery = IsPlainCodexQuery(q);

            var candidates = new List<WindowCandidate>(8);
            int zCounter = 0;

            NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                int zIndex = zCounter++;
                if (!IsEligibleExternalWindow(hWnd)) return true;

                string title = GetWindowTitleSafe(hWnd);
                if (IsIgnoredWindowTitle(title)) return true;

                string proc = GetProcessNameSafe(hWnd);
                if (skipBrowsers && IsBrowserProcessName(proc)) return true;
                if (skipShellWindows && IsShellOrTerminalProcessName(proc)) return true;
                if (!WindowMatchesSingleQuery(proc, title, q)) return true;

                bool hasOwner = false;
                bool hasPopupStyle = false;
                bool isToolWindow = false;
                try
                {
                    hasOwner = NativeMethods.GetWindow(hWnd, NativeMethods.GW_OWNER) != IntPtr.Zero;
                    long style = NativeMethods.GetWindowStyle(hWnd).ToInt64();
                    long exStyle = NativeMethods.GetWindowExStyle(hWnd).ToInt64();
                    hasPopupStyle = (unchecked((ulong)style) & (ulong)NativeMethods.WS_POPUP) != 0UL;
                    isToolWindow = (exStyle & (long)NativeMethods.WS_EX_TOOLWINDOW) != 0L;
                }
                catch { }

                bool isMinimized = NativeMethods.IsIconic(hWnd);
                bool isZoomed = !isMinimized && NativeMethods.IsZoomed(hWnd);
                NativeMethods.RECT rect = new NativeMethods.RECT();
                bool hasRect = !isMinimized && NativeMethods.GetWindowRect(hWnd, out rect);
                int w = hasRect ? Math.Max(0, rect.Right - rect.Left) : 0;
                int h = hasRect ? Math.Max(0, rect.Bottom - rect.Top) : 0;
                bool isLargeMainFrameless = isZoomed || (!isMinimized && hasRect && w >= 750 && h >= 500);
                bool isEffectivePopupStyle = hasPopupStyle && !isLargeMainFrameless && !isMinimized;

                string titleLow = title.ToLowerInvariant();
                bool isPermTitle = IsPermissionPopupTitle(titleLow);
                bool popupOrOwned = hasOwner || isEffectivePopupStyle || isToolWindow || (isPermTitle && !queryWantsPermission);

                if (nonPopupOnly && popupOrOwned) return true;

                // Main-vs-Popup scoring synchronized with ScreenAndUia.cs
                int score = 1000;
                if (hasOwner) score -= 650;
                if (isEffectivePopupStyle || isToolWindow) score -= 500;
                if (isPermTitle && !queryWantsPermission) score -= 700;

                if (plainCodexQuery)
                {
                    if (IsBrowserProcessName(proc))
                    {
                        score -= 350;
                    }
                    else if (IsCodexCloneName(title) || IsCodexCloneName(proc))
                    {
                        score -= 450;
                    }
                    else
                    {
                        score += 450;
                        if (string.Equals(titleLow, "codex", StringComparison.Ordinal))
                        {
                            score += 100;
                        }
                    }
                }

                bool isNonPopup = !hasOwner && !isEffectivePopupStyle && !isToolWindow;

                if (isMinimized)
                {
                    if (isNonPopup) score += 150;
                }
                else if (hasRect)
                {
                    long area = (long)w * (long)h;
                    score += (int)Math.Min(300L, area / 10000L);
                }

                var cand = new WindowCandidate();
                cand.Hwnd = hWnd;
                cand.Desc = proc + " (" + title + ") [hwnd=" + hWnd.ToInt64() + "]";
                cand.Score = score;
                cand.ZIndex = zIndex;
                candidates.Add(cand);
                return true;
            }, IntPtr.Zero);

            totalMatches = candidates.Count;
            if (candidates.Count == 0 || targetIndex > candidates.Count)
            {
                return null;
            }

            // Sort descending by score; tie-break by Z-order ascending (frontmost first)
            candidates.Sort(delegate(WindowCandidate a, WindowCandidate b)
            {
                int cmp = b.Score.CompareTo(a.Score);
                if (cmp != 0) return cmp;
                return a.ZIndex.CompareTo(b.ZIndex);
            });

            return candidates[targetIndex - 1];
        }

        private static bool WindowMatchesTarget(string proc, string title, string rawQuery, string resolvedBase, string windowAppToken, bool isUrl)
        {
            string qLow = (rawQuery ?? "").Trim().ToLowerInvariant();
            if (qLow.Length > 0 && WindowMatchesSingleQuery(proc, title, qLow)) return true;

            if (!string.IsNullOrEmpty(windowAppToken) && WindowMatchesSingleQuery(proc, title, windowAppToken)) return true;

            if (!string.IsNullOrEmpty(resolvedBase) && WindowMatchesSingleQuery(proc, title, resolvedBase)) return true;

            if (isUrl && IsBrowserProcessName(proc))
            {
                return true;
            }
            return false;
        }

        private static string NormalizeBrandQuery(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string q = raw.Trim().ToLowerInvariant();
            if (q.EndsWith(".exe", StringComparison.Ordinal)) q = q.Substring(0, q.Length - 4).Trim();

            if (q == "opera gx" || q == "опера gx" || q == "опера гх" || q == "опера" || q == "оперу" || q == "оперы" || q == "опере" || q == "оперой" || q == "opera")
                return "opera";
            if (q == "google chrome" || q == "гугл хром" || q == "хром" || q == "хрома" || q == "хрому" || q == "chrome")
                return "chrome";
            if (q == "microsoft edge" || q == "edge" || q == "msedge" || q == "эдж" || q == "эйдж" || q == "едж")
                return "msedge";
            if (q == "vs code" || q == "vscode" || q == "visual studio code" || q == "вс код" || q == "code")
                return "code";
            if (q == "telegram desktop" || q == "telegram" || q == "телеграм" || q == "телеграмм" || q == "телега" || q == "телегу" || q == "телеги" || q == "тг" || q == "tg")
                return "telegram";
            if (q == "яндекс браузер" || q == "яндекс" || q == "яндекса" || q == "yandex browser" || q == "yandex")
                return "yandex";
            if (q == "антигравити" || q == "антиграв" || q == "antigravity ide" || q == "antigravity")
                return "antigravity";
            if (q == "спотифай" || q == "спотифая" || q == "spotify")
                return "spotify";
            if (q == "дискорд" || q == "дискорда" || q == "discord")
                return "discord";
            if (q == "чатгпт" || q == "чат гпт" || q == "чатджпт" || q == "чат джипити" || q == "chatgpt desktop" || q == "chatgpt")
                return "chatgpt";
            if (q == "кодекс" || q == "кодекса" || q == "кодексу" || q == "openai codex" || q == "codex" ||
                q == "основной кодекс" || q == "основной codex" ||
                q == "основное приложение кодекс" || q == "основное приложение codex")
                return "codex";
            if (q.StartsWith("кодекс ", StringComparison.Ordinal))
            {
                string rest = q.Substring("кодекс ".Length).Trim();
                return rest.Length > 0 ? ("codex " + rest) : "codex";
            }
            if (q == "клод" || q == "claude desktop" || q == "claude")
                return "claude";
            if (q == "ватсап" || q == "вотсап" || q == "whatsapp desktop" || q == "whatsapp.root" || q == "whatsapp")
                return "whatsapp";
            if (q == "т3 код" || q == "т3" || q == "t3" || q == "t3 code")
                return "t3 code";

            return q;
        }

        private static bool WindowMatchesSingleQuery(string proc, string title, string q)
        {
            string procLow = (proc ?? "").Trim().ToLowerInvariant();
            if (procLow.EndsWith(".exe", StringComparison.Ordinal))
            {
                procLow = procLow.Substring(0, procLow.Length - 4).Trim();
            }
            string titleLow = (title ?? "").Trim().ToLowerInvariant();
            string combined = procLow + " " + titleLow;
            string normQ = NormalizeBrandQuery(q);

            bool queryIsChatGpt = (normQ == "chatgpt" ||
                                   q.IndexOf("chatgpt", StringComparison.Ordinal) >= 0 ||
                                   q.IndexOf("чатгпт", StringComparison.Ordinal) >= 0 ||
                                   q.IndexOf("чат гпт", StringComparison.Ordinal) >= 0 ||
                                   q.IndexOf("чатджпт", StringComparison.Ordinal) >= 0);
            bool queryIsCodex = (normQ == "codex" ||
                                 normQ.StartsWith("codex ", StringComparison.Ordinal) ||
                                 q.IndexOf("codex", StringComparison.Ordinal) >= 0 ||
                                 q.IndexOf("кодекс", StringComparison.Ordinal) >= 0);

            if (queryIsCodex && !queryIsChatGpt)
            {
                // Strictly decouple Codex from ChatGPT: NEVER match ChatGPT window/process for a Codex query!
                if (procLow == "chatgpt" || titleLow == "chatgpt" ||
                    (titleLow.StartsWith("chatgpt", StringComparison.Ordinal) && procLow != "codex"))
                {
                    return false;
                }
                if (combined.IndexOf("codex", StringComparison.Ordinal) < 0)
                {
                    return false;
                }
                string reqClone = ExtractCodexCloneNumber(q);
                if (string.IsNullOrEmpty(reqClone)) reqClone = ExtractCodexCloneNumber(normQ);
                if (!string.IsNullOrEmpty(reqClone))
                {
                    string winClone = ExtractCodexCloneNumber(titleLow);
                    if (string.IsNullOrEmpty(winClone)) winClone = ExtractCodexCloneNumber(procLow);
                    return string.Equals(reqClone, winClone, StringComparison.Ordinal);
                }
                return true;
            }

            if (queryIsChatGpt && !queryIsCodex)
            {
                // Strictly decouple ChatGPT from Codex
                if (procLow == "codex" && combined.IndexOf("chatgpt", StringComparison.Ordinal) < 0)
                {
                    return false;
                }
                return combined.IndexOf("chatgpt", StringComparison.Ordinal) >= 0;
            }

            if (combined.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) return true;

            if (normQ.Length > 0 && !string.Equals(normQ, q, StringComparison.Ordinal))
            {
                if (combined.IndexOf(normQ, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }

            if (q.IndexOf("opera gx", StringComparison.Ordinal) >= 0 ||
                q.IndexOf("опера gx", StringComparison.Ordinal) >= 0 ||
                q.IndexOf("опера гх", StringComparison.Ordinal) >= 0 ||
                q.IndexOf("оперу", StringComparison.Ordinal) >= 0 ||
                q.IndexOf("оперы", StringComparison.Ordinal) >= 0 ||
                q.IndexOf("опер", StringComparison.Ordinal) >= 0)
            {
                if (combined.IndexOf("opera", StringComparison.Ordinal) >= 0) return true;
            }

            if (q.IndexOf("google chrome", StringComparison.Ordinal) >= 0 ||
                q.IndexOf("гугл хром", StringComparison.Ordinal) >= 0 ||
                q.IndexOf("хром", StringComparison.Ordinal) >= 0)
            {
                if (combined.IndexOf("chrome", StringComparison.Ordinal) >= 0) return true;
            }

            if (q.IndexOf("microsoft edge", StringComparison.Ordinal) >= 0 ||
                q.IndexOf("эдж", StringComparison.Ordinal) >= 0 ||
                q.IndexOf("эйдж", StringComparison.Ordinal) >= 0 ||
                q.IndexOf("едж", StringComparison.Ordinal) >= 0 ||
                q.IndexOf("edge", StringComparison.Ordinal) >= 0 ||
                normQ == "msedge")
            {
                if (combined.IndexOf("msedge", StringComparison.Ordinal) >= 0 || combined.IndexOf("edge", StringComparison.Ordinal) >= 0) return true;
            }

            if (q.IndexOf("vs code", StringComparison.Ordinal) >= 0 ||
                q.IndexOf("вс код", StringComparison.Ordinal) >= 0 ||
                q == "vscode" ||
                normQ == "code")
            {
                if (procLow == "code" ||
                    combined.IndexOf("visual studio code", StringComparison.Ordinal) >= 0 ||
                    combined.IndexOf("code ", StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }

            if (q.IndexOf("telegram desktop", StringComparison.Ordinal) >= 0 ||
                q.IndexOf("телег", StringComparison.Ordinal) >= 0 ||
                q == "тг" || q == "tg" || normQ == "telegram")
            {
                if (combined.IndexOf("telegram", StringComparison.Ordinal) >= 0) return true;
            }

            if (q.IndexOf("антиграв", StringComparison.Ordinal) >= 0 || normQ == "antigravity")
            {
                if (combined.IndexOf("antigravity", StringComparison.Ordinal) >= 0) return true;
            }

            if ((q.IndexOf("калькул", StringComparison.Ordinal) >= 0 || q == "calc" || q == "calc.exe") &&
                (combined.IndexOf("калькулятор", StringComparison.Ordinal) >= 0 || combined.IndexOf("calculator", StringComparison.Ordinal) >= 0)) return true;

            if ((q.IndexOf("блокнот", StringComparison.Ordinal) >= 0 || q == "notepad" || q == "notepad.exe") &&
                (combined.IndexOf("блокнот", StringComparison.Ordinal) >= 0 || combined.IndexOf("notepad", StringComparison.Ordinal) >= 0)) return true;

            if (q.IndexOf("спотиф", StringComparison.Ordinal) >= 0 && combined.IndexOf("spotify", StringComparison.Ordinal) >= 0) return true;

            if ((q.IndexOf("проводник", StringComparison.Ordinal) >= 0 || q == "explorer" || q == "explorer.exe") &&
                (combined.IndexOf("проводник", StringComparison.Ordinal) >= 0 || combined.IndexOf("explorer", StringComparison.Ordinal) >= 0)) return true;

            if ((q.IndexOf("настройк", StringComparison.Ordinal) >= 0 || q.IndexOf("параметр", StringComparison.Ordinal) >= 0 || q.IndexOf("settings", StringComparison.Ordinal) >= 0) &&
                (combined.IndexOf("параметры", StringComparison.Ordinal) >= 0 || combined.IndexOf("settings", StringComparison.Ordinal) >= 0)) return true;

            if ((q.IndexOf("пейнт", StringComparison.Ordinal) >= 0 || q.IndexOf("paint", StringComparison.Ordinal) >= 0) &&
                (combined.IndexOf("paint", StringComparison.Ordinal) >= 0 || combined.IndexOf("mspaint", StringComparison.Ordinal) >= 0)) return true;

            if ((q.IndexOf("терминал", StringComparison.Ordinal) >= 0 || q == "wt" || q == "powershell" || q == "cmd") &&
                (combined.IndexOf("windowsterminal", StringComparison.Ordinal) >= 0 || combined.IndexOf("powershell", StringComparison.Ordinal) >= 0 || combined.IndexOf("cmd", StringComparison.Ordinal) >= 0)) return true;

            if (q.IndexOf("дискорд", StringComparison.Ordinal) >= 0 && combined.IndexOf("discord", StringComparison.Ordinal) >= 0) return true;
            if (q.IndexOf("обс", StringComparison.Ordinal) >= 0 && combined.IndexOf("obs", StringComparison.Ordinal) >= 0) return true;
            if (q.IndexOf("капкат", StringComparison.Ordinal) >= 0 && combined.IndexOf("capcut", StringComparison.Ordinal) >= 0) return true;
            if (q.IndexOf("стим", StringComparison.Ordinal) >= 0 && combined.IndexOf("steam", StringComparison.Ordinal) >= 0) return true;

            if ((q.IndexOf("яндекс", StringComparison.Ordinal) >= 0 || normQ == "yandex") &&
                (combined.IndexOf("yandex", StringComparison.Ordinal) >= 0 || combined.IndexOf("яндекс", StringComparison.Ordinal) >= 0)) return true;

            if ((normQ == "claude" || q.IndexOf("клод", StringComparison.Ordinal) >= 0) &&
                combined.IndexOf("claude", StringComparison.Ordinal) >= 0) return true;

            if ((q.IndexOf("ватсап", StringComparison.Ordinal) >= 0 || q.IndexOf("вотсап", StringComparison.Ordinal) >= 0 || normQ == "whatsapp") &&
                combined.IndexOf("whatsapp", StringComparison.Ordinal) >= 0) return true;

            if ((q.IndexOf("т3 код", StringComparison.Ordinal) >= 0 || q == "т3" || q == "t3" || normQ == "t3 code") &&
                (combined.IndexOf("t3 code", StringComparison.Ordinal) >= 0 || procLow == "t3" || procLow.StartsWith("t3 ", StringComparison.Ordinal) || procLow.StartsWith("t3-", StringComparison.Ordinal))) return true;

            if (procLow.Length >= 4)
            {
                string[] tokens = q.Split(new char[] { ' ', '-', '_', '.', '(', ')' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < tokens.Length; i++)
                {
                    string tok = NormalizeBrandQuery(tokens[i]);
                    if (tok.Length < 4 || GenericQueryStopTokens.Contains(tok)) continue;
                    if (procLow == tok || procLow.IndexOf(tok, StringComparison.Ordinal) >= 0 ||
                        (procLow.Length >= 4 && tok.StartsWith(procLow, StringComparison.Ordinal)))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static string GetWindowTitleSafe(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return "";
            try
            {
                var sb = new StringBuilder(256);
                NativeMethods.GetWindowText(hWnd, sb, 256);
                return sb.ToString().Trim();
            }
            catch
            {
                return "";
            }
        }

        private static string GetProcessNameSafe(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return "";
            try
            {
                return ScreenAndUia.GetProcessNameByHwndSafe(hWnd) ?? "";
            }
            catch
            {
                return "";
            }
        }

        private static bool IsIgnoredWindowTitle(string title)
        {
            if (string.IsNullOrEmpty(title)) return true;
            return title == "DeskDive" ||
                   title == "Program Manager" ||
                   title == "Windows Input Experience" ||
                   title == "Default IME" ||
                   title == "MSCTFIME UI";
        }

        // ==================== Multi-Monitor Coordinate Conversion Helpers ====================

        private static void ToPhysicalCoords(double x1000, double y1000, out int physX, out int physY)
        {
            CaptureViewport vp = ScreenAndUia.GetLastCaptureViewport();
            int vpLeft = vp.Left;
            int vpTop = vp.Top;
            int vpW = vp.Width;
            int vpH = vp.Height;

            if (vpW <= 0 || vpH <= 0)
            {
                vpLeft = 0;
                vpTop = 0;
                vpW = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN);
                vpH = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN);
                if (vpW <= 0) vpW = 1920;
                if (vpH <= 0) vpH = 1080;
            }

            double px = vpLeft + (x1000 / 1000.0) * Math.Max(1, vpW - 1);
            double py = vpTop + (y1000 / 1000.0) * Math.Max(1, vpH - 1);

            physX = (int)Math.Round(px);
            physY = (int)Math.Round(py);
        }

        private static void FromPhysicalCoords(int physX, int physY, out double x1000, out double y1000)
        {
            CaptureViewport vp = ScreenAndUia.GetLastCaptureViewport();
            int vpLeft = vp.Left;
            int vpTop = vp.Top;
            int vpW = vp.Width;
            int vpH = vp.Height;

            if (vpW <= 0 || vpH <= 0)
            {
                vpLeft = 0;
                vpTop = 0;
                vpW = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN);
                vpH = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN);
                if (vpW <= 0) vpW = 1920;
                if (vpH <= 0) vpH = 1080;
            }

            double nx = ((double)(physX - vpLeft) / (double)Math.Max(1, vpW - 1)) * 1000.0;
            double ny = ((double)(physY - vpTop) / (double)Math.Max(1, vpH - 1)) * 1000.0;
            x1000 = Math.Max(0.0, Math.Min(1000.0, nx));
            y1000 = Math.Max(0.0, Math.Min(1000.0, ny));
        }

        private static void PhysicalToAbsoluteVirtualCoords(int physX, int physY, out int absX, out int absY)
        {
            int virtX = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
            int virtY = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
            int virtW = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
            int virtH = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);

            if (virtW <= 0)
            {
                virtW = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN);
                if (virtW <= 0) virtW = 1920;
            }
            if (virtH <= 0)
            {
                virtH = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN);
                if (virtH <= 0) virtH = 1080;
            }

            absX = (int)Math.Floor(((physX - virtX) * 65536.0 + 32768.0) / (double)virtW);
            absY = (int)Math.Floor(((physY - virtY) * 65536.0 + 32768.0) / (double)virtH);

            if (absX < 0) absX = 0;
            if (absX > 65535) absX = 65535;
            if (absY < 0) absY = 0;
            if (absY > 65535) absY = 65535;
        }

        // ==================== UIPI, Keyboard, ScanCode & Persistent STA Clipboard Helpers ====================

        private static bool IsForegroundUipiBlocked()
        {
            try
            {
                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero) return false;
                return NativeMethods.IsWindowElevated(fg) && !NativeMethods.IsCurrentProcessElevated();
            }
            catch
            {
                return false;
            }
        }

        private static bool IsPointUipiBlocked(int physX, int physY)
        {
            try
            {
                if (NativeMethods.IsCurrentProcessElevated()) return false;
                IntPtr root = NativeMethods.GetRootWindowAtPoint(physX, physY);
                if (root != IntPtr.Zero && NativeMethods.IsWindowElevated(root))
                {
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static bool TrySendInputWithUipiCheck(NativeMethods.INPUT[] inputs, out bool uipiBlocked)
        {
            uipiBlocked = false;
            if (inputs == null || inputs.Length == 0) return true;
            int cbSize = Marshal.SizeOf(typeof(NativeMethods.INPUT));
            uint sent = NativeMethods.SendInput((uint)inputs.Length, inputs, cbSize);
            if (sent == 0)
            {
                if (IsForegroundUipiBlocked())
                {
                    uipiBlocked = true;
                }
                return false;
            }
            return true;
        }

        private static bool TrySendInputWithUipiCheck(NativeMethods.INPUT[] inputs, int physX, int physY, out bool uipiBlocked)
        {
            uipiBlocked = false;
            if (inputs == null || inputs.Length == 0) return true;
            int cbSize = Marshal.SizeOf(typeof(NativeMethods.INPUT));
            uint sent = NativeMethods.SendInput((uint)inputs.Length, inputs, cbSize);
            if (sent == 0)
            {
                if (IsPointUipiBlocked(physX, physY) || IsForegroundUipiBlocked())
                {
                    uipiBlocked = true;
                }
                return false;
            }
            return true;
        }

        private static bool IsPureAscii(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] > 127) return false;
            }
            return true;
        }

        private static string NormalizeCalcOperators(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch == '\u00D7') sb.Append('*');      // multiplication sign
                else if (ch == '\u00F7') sb.Append('/'); // division sign
                else if (ch == '\u2212' || ch == '\u2013' || ch == '\u2014') sb.Append('-');
                else sb.Append(ch);
            }
            return sb.ToString();
        }

        // Process-only Calculator detection (NEVER matches arbitrary browser tabs or filenames containing "calculator")
        private static bool IsCalculatorForeground()
        {
            try
            {
                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero) return false;

                string pname = GetProcessNameSafe(fg).Trim().ToLowerInvariant();
                if (pname.EndsWith(".exe", StringComparison.Ordinal))
                {
                    pname = pname.Substring(0, pname.Length - 4);
                }

                if (pname == "calculatorapp" || pname == "calc" || pname == "calculator")
                {
                    return true;
                }

                if (pname == "applicationframehost")
                {
                    string title = GetWindowTitleSafe(fg).Trim();
                    return string.Equals(title, "Калькулятор", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(title, "Calculator", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { }
            return false;
        }

        private static bool IsChatAppForeground()
        {
            try
            {
                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero) return false;

                string pname = GetProcessNameSafe(fg).Trim().ToLowerInvariant();
                if (pname.EndsWith(".exe", StringComparison.Ordinal))
                {
                    pname = pname.Substring(0, pname.Length - 4);
                }
                return ChatProcessNames.Contains(pname);
            }
            catch
            {
                return false;
            }
        }

        private static void EnsureStaWorkerStartedLocked()
        {
            if (_staWorkerThread != null && _staWorkerThread.IsAlive) return;

            var t = new Thread(StaWorkerLoop);
            t.Name = "SkydiveClipboardSta";
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            _staWorkerThread = t;
            t.Start();
        }

        private static void PruneCancelledStaItemsLocked()
        {
            int count = StaQueue.Count;
            for (int i = 0; i < count; i++)
            {
                StaWorkItem queued = StaQueue.Dequeue();
                if (queued == null) continue;
                if (Interlocked.CompareExchange(ref queued.Cancelled, 0, 0) != 0)
                {
                    queued.Gate.SignalAndReleaseWorker();
                }
                else
                {
                    StaQueue.Enqueue(queued);
                }
            }
        }

        private static void StaWorkerLoop()
        {
            while (true)
            {
                StaWorkItem item = null;
                lock (StaWorkerLock)
                {
                    while (StaQueue.Count > 0)
                    {
                        StaWorkItem candidate = StaQueue.Dequeue();
                        if (candidate == null) continue;
                        if (Interlocked.CompareExchange(ref candidate.Cancelled, 0, 0) != 0)
                        {
                            candidate.Gate.SignalAndReleaseWorker();
                            continue;
                        }
                        item = candidate;
                        break;
                    }
                }

                if (item == null)
                {
                    StaWakeEvent.WaitOne(500);
                    continue;
                }

                try
                {
                    if (Interlocked.CompareExchange(ref item.Cancelled, 0, 0) == 0 && item.Work != null)
                    {
                        item.Work();
                    }
                }
                catch (Exception ex)
                {
                    item.Error = ex;
                }
                finally
                {
                    item.Gate.SignalAndReleaseWorker();
                }
            }
        }

        private static bool RunOnStaWorker(Action work, int timeoutMs, out Exception error)
        {
            error = null;
            int safeTimeoutMs = timeoutMs < 0 ? 0 : timeoutMs;
            var item = new StaWorkItem();
            item.Work = work;
            item.Gate = new TwoPartySignalGate();
            item.Cancelled = 0;

            lock (StaWorkerLock)
            {
                if (StaQueue.Count >= MaxStaQueueDepth)
                {
                    PruneCancelledStaItemsLocked();
                }
                if (StaQueue.Count >= MaxStaQueueDepth)
                {
                    error = new InvalidOperationException("sta_queue_full");
                    item.Gate.SignalAndReleaseWorker();
                    item.Gate.ReleaseCaller();
                    return false;
                }
                EnsureStaWorkerStartedLocked();
                StaQueue.Enqueue(item);
                StaWakeEvent.Set();
            }

            try
            {
                bool ok = item.Gate.Wait(safeTimeoutMs);
                if (!ok)
                {
                    Interlocked.Exchange(ref item.Cancelled, 1);
                    return false;
                }
                error = item.Error;
                return true;
            }
            finally
            {
                item.Gate.ReleaseCaller();
            }
        }

        internal static bool TestStaTimeoutCancelsStaleWorkItem()
        {
            using (var blockerEntered = new ManualResetEventSlim(false))
            using (var releaseBlocker = new ManualResetEventSlim(false))
            {
                int staleExecuted = 0;
                int sentinelExecuted = 0;
                bool blockerRan = false;

                var holdThread = new Thread(delegate()
                {
                    Exception holdErr;
                    blockerRan = RunOnStaWorker(delegate()
                    {
                        blockerEntered.Set();
                        releaseBlocker.Wait(1500);
                    }, 2000, out holdErr);
                });
                holdThread.IsBackground = true;
                holdThread.Start();

                try
                {
                    if (!blockerEntered.Wait(1000))
                    {
                        return false;
                    }

                    Exception staleErr;
                    bool staleCompleted = RunOnStaWorker(delegate()
                    {
                        Interlocked.Increment(ref staleExecuted);
                    }, 25, out staleErr);

                    releaseBlocker.Set();
                    holdThread.Join(1500);

                    Exception sentinelErr;
                    bool sentinelCompleted = RunOnStaWorker(delegate()
                    {
                        Interlocked.Increment(ref sentinelExecuted);
                    }, 1000, out sentinelErr);

                    return blockerRan &&
                           !staleCompleted &&
                           sentinelCompleted &&
                           sentinelErr == null &&
                           Interlocked.CompareExchange(ref sentinelExecuted, 0, 0) == 1 &&
                           Interlocked.CompareExchange(ref staleExecuted, 0, 0) == 0;
                }
                finally
                {
                    try { releaseBlocker.Set(); } catch { }
                    try { holdThread.Join(1500); } catch { }
                }
            }
        }

        private static Dictionary<string, object> SnapshotAllClipboardFormatsOnSta()
        {
            System.Windows.IDataObject cur = System.Windows.Clipboard.GetDataObject();
            if (cur == null) return null;

            string[] formats = cur.GetFormats(false);
            if (formats == null || formats.Length == 0) return null;

            var snapshot = new Dictionary<string, object>(formats.Length, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < formats.Length; i++)
            {
                string fmt = formats[i];
                if (string.IsNullOrEmpty(fmt) || TransientClipboardFormats.Contains(fmt)) continue;
                try
                {
                    object data = cur.GetData(fmt, false);
                    if (data == null) continue;

                    var ms = data as MemoryStream;
                    if (ms != null)
                    {
                        var payload = new ClipboardMemoryPayload();
                        payload.Bytes = ms.ToArray();
                        snapshot[fmt] = payload;
                        continue;
                    }

                    var stream = data as Stream;
                    if (stream != null)
                    {
                        if (stream.CanRead)
                        {
                            if (stream.CanSeek) stream.Position = 0;
                            using (var copy = new MemoryStream())
                            {
                                stream.CopyTo(copy);
                                var payload = new ClipboardMemoryPayload();
                                payload.Bytes = copy.ToArray();
                                snapshot[fmt] = payload;
                            }
                        }
                        continue;
                    }

                    var bmp = data as BitmapSource;
                    if (bmp != null)
                    {
                        if (bmp.CanFreeze && !bmp.IsFrozen) bmp.Freeze();
                        snapshot[fmt] = bmp;
                        continue;
                    }

                    var sc = data as StringCollection;
                    if (sc != null)
                    {
                        var cloned = new StringCollection();
                        for (int j = 0; j < sc.Count; j++) cloned.Add(sc[j]);
                        snapshot[fmt] = cloned;
                        continue;
                    }

                    snapshot[fmt] = data;
                }
                catch { }
            }
            return snapshot;
        }

        private static void RestoreAllClipboardFormatsOnSta(Dictionary<string, object> snapshot)
        {
            if (snapshot == null || snapshot.Count == 0)
            {
                System.Windows.Clipboard.Clear();
                return;
            }

            var dataObj = new System.Windows.DataObject();
            var ownedStreams = new List<MemoryStream>(snapshot.Count + 3);
            try
            {
                int addedCount = 0;
                foreach (KeyValuePair<string, object> kv in snapshot)
                {
                    try
                    {
                        var mem = kv.Value as ClipboardMemoryPayload;
                        if (mem != null && mem.Bytes != null)
                        {
                            var ms = new MemoryStream(mem.Bytes);
                            ownedStreams.Add(ms);
                            dataObj.SetData(kv.Key, ms, false);
                            addedCount++;
                        }
                        else if (kv.Value != null)
                        {
                            dataObj.SetData(kv.Key, kv.Value, false);
                            addedCount++;
                        }
                    }
                    catch { }
                }

                if (addedCount == 0)
                {
                    System.Windows.Clipboard.Clear();
                    return;
                }

                AttachClipboardPrivacyFlags(dataObj, ownedStreams);
                System.Windows.Clipboard.SetDataObject(dataObj, true);
            }
            finally
            {
                for (int i = 0; i < ownedStreams.Count; i++)
                {
                    try { ownedStreams[i].Dispose(); } catch { }
                }
            }
        }

        private static void AttachClipboardPrivacyFlags(System.Windows.DataObject dataObj, List<MemoryStream> ownedStreams)
        {
            byte[] zeroDword = new byte[] { 0, 0, 0, 0 };
            var msExclude = new MemoryStream(zeroDword);
            var msHistory = new MemoryStream(zeroDword);
            var msCloud = new MemoryStream(zeroDword);
            ownedStreams.Add(msExclude);
            ownedStreams.Add(msHistory);
            ownedStreams.Add(msCloud);

            dataObj.SetData("ExcludeClipboardContentFromMonitorProcessing", msExclude);
            dataObj.SetData("CanIncludeInClipboardHistory", msHistory);
            dataObj.SetData("CanUploadToCloudClipboard", msCloud);
        }

        private static void SetClipboardTextNoHistoryOnSta(string text)
        {
            var dataObj = new System.Windows.DataObject();
            dataObj.SetData(System.Windows.DataFormats.UnicodeText, text);
            dataObj.SetData(System.Windows.DataFormats.Text, text);

            var ownedStreams = new List<MemoryStream>(3);
            try
            {
                AttachClipboardPrivacyFlags(dataObj, ownedStreams);
                System.Windows.Clipboard.SetDataObject(dataObj, true);
            }
            finally
            {
                for (int i = 0; i < ownedStreams.Count; i++)
                {
                    try { ownedStreams[i].Dispose(); } catch { }
                }
            }
        }

        private static bool PasteViaStaClipboard(string text, out bool uipiBlocked)
        {
            uipiBlocked = false;

            lock (ClipboardLock)
            {
                bool ok = false;
                Dictionary<string, object> prevSnapshot = null;
                Exception setErr;

                bool setDone = RunOnStaWorker(delegate()
                {
                    for (int attempt = 0; attempt < 4; attempt++)
                    {
                        try
                        {
                            prevSnapshot = SnapshotAllClipboardFormatsOnSta();
                            if (text.Length == 0)
                            {
                                System.Windows.Clipboard.Clear();
                            }
                            else
                            {
                                SetClipboardTextNoHistoryOnSta(text);
                            }
                            ok = true;
                            return;
                        }
                        catch
                        {
                            if (attempt == 3) throw;
                            Thread.Sleep(25);
                        }
                    }
                }, 1200, out setErr);

                if (!setDone || !ok || setErr != null) return false;

                Thread.Sleep(25);
                string pasteRes = SendHotkey("ctrl+v");
                if (pasteRes.StartsWith("uipi_blocked_", StringComparison.Ordinal))
                {
                    uipiBlocked = true;
                }

                // 130ms settle so Electron / Chromium / WinUI3 targets read clipboard before restore
                Thread.Sleep(130);

                Exception restoreErr;
                RunOnStaWorker(delegate()
                {
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        try
                        {
                            RestoreAllClipboardFormatsOnSta(prevSnapshot);
                            return;
                        }
                        catch
                        {
                            if (attempt == 2) throw;
                            Thread.Sleep(25);
                        }
                    }
                }, 800, out restoreErr);

                return true;
            }
        }

        private static void SendCalcKeys(string text, out bool endedWithEquals, out bool uipiBlocked)
        {
            endedWithEquals = false;
            uipiBlocked = false;
            char lastNonSpace = '\0';

            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == ' ' || ch == '\t' || ch == '\r' || ch == '\n') continue;
                lastNonSpace = ch;

                if (ch >= '0' && ch <= '9')
                {
                    if (!SendVk((ushort)ch, false, out uipiBlocked) && uipiBlocked) return;
                    Thread.Sleep(20);
                    continue;
                }
                if (ch == '=')
                {
                    if (!SendVk(0x0D, false, out uipiBlocked) && uipiBlocked) return;
                    Thread.Sleep(25);
                    continue;
                }
                if (ch == '*') { if (!SendVk(0x6A, false, out uipiBlocked) && uipiBlocked) return; Thread.Sleep(20); continue; }
                if (ch == '+') { if (!SendVk(0x6B, false, out uipiBlocked) && uipiBlocked) return; Thread.Sleep(20); continue; }
                if (ch == '-') { if (!SendVk(0x6D, false, out uipiBlocked) && uipiBlocked) return; Thread.Sleep(20); continue; }
                if (ch == '/') { if (!SendVk(0x6F, false, out uipiBlocked) && uipiBlocked) return; Thread.Sleep(20); continue; }
                if (ch == '.' || ch == ',') { if (!SendVk(0x6E, false, out uipiBlocked) && uipiBlocked) return; Thread.Sleep(20); continue; }
                if (ch == '%') { if (!SendVk(0x35, true, out uipiBlocked) && uipiBlocked) return; Thread.Sleep(20); continue; }
                if (ch == '(') { if (!SendVk(0x39, true, out uipiBlocked) && uipiBlocked) return; Thread.Sleep(20); continue; }
                if (ch == ')') { if (!SendVk(0x30, true, out uipiBlocked) && uipiBlocked) return; Thread.Sleep(20); continue; }

                short vkScan = NativeMethods.VkKeyScanW(ch);
                if (vkScan != -1)
                {
                    ushort vk = (ushort)(vkScan & 0xFF);
                    bool shift = (vkScan & 0x100) != 0;
                    if (!SendVk(vk, shift, out uipiBlocked) && uipiBlocked) return;
                    Thread.Sleep(20);
                }
                else
                {
                    SendUnicodeChars(ch.ToString(), false, out uipiBlocked);
                    if (uipiBlocked) return;
                    Thread.Sleep(20);
                }
            }

            endedWithEquals = (lastNonSpace == '=');
        }

        private static bool SendVk(ushort vk, bool shift, out bool uipiBlocked)
        {
            uipiBlocked = false;
            int cbSize = Marshal.SizeOf(typeof(NativeMethods.INPUT));

            if (shift)
            {
                var shDown = new NativeMethods.INPUT[1];
                shDown[0] = MakeKey(0x10, false);
                if (!TrySendInputWithUipiCheck(shDown, out uipiBlocked) && uipiBlocked) return false;
                Thread.Sleep(8);
            }

            var down = new NativeMethods.INPUT[1];
            down[0] = MakeKey(vk, false);
            if (!TrySendInputWithUipiCheck(down, out uipiBlocked) && uipiBlocked)
            {
                if (shift)
                {
                    var shRel = new NativeMethods.INPUT[1];
                    shRel[0] = MakeKey(0x10, true);
                    NativeMethods.SendInput(1, shRel, cbSize);
                }
                return false;
            }
            Thread.Sleep(10);

            var up = new NativeMethods.INPUT[1];
            up[0] = MakeKey(vk, true);
            NativeMethods.SendInput(1, up, cbSize);

            if (shift)
            {
                Thread.Sleep(8);
                var shUp = new NativeMethods.INPUT[1];
                shUp[0] = MakeKey(0x10, true);
                NativeMethods.SendInput(1, shUp, cbSize);
            }
            return true;
        }

        // ZWJ / surrogate-safe 6-char chunked Unicode input with sent==inputs.Length verification
        private static void SendUnicodeChars(string text, bool shiftEnterForNewline, out bool uipiBlocked)
        {
            uipiBlocked = false;
            if (string.IsNullOrEmpty(text)) return;

            const int MaxCharsPerChunk = 6;
            var batch = new List<NativeMethods.INPUT>(MaxCharsPerChunk * 2 + 16);

            int i = 0;
            while (i < text.Length)
            {
                char ch = text[i];
                if (ch == '\r')
                {
                    i++;
                    continue;
                }

                if (ch == '\n' || ch == '\t')
                {
                    if (batch.Count > 0)
                    {
                        if (!FlushUnicodeBatch(batch, out uipiBlocked)) return;
                        Thread.Sleep(8);
                    }
                    if (ch == '\n')
                    {
                        if (!SendVk(0x0D, shiftEnterForNewline, out uipiBlocked) && uipiBlocked) return;
                    }
                    else
                    {
                        if (!SendVk(0x09, false, out uipiBlocked) && uipiBlocked) return;
                    }
                    Thread.Sleep(10);
                    i++;
                    continue;
                }

                int clusterEnd = FindGraphemeClusterEnd(text, i);
                int clusterChars = clusterEnd - i;

                if (batch.Count > 0 && (batch.Count / 2) + clusterChars > MaxCharsPerChunk)
                {
                    if (!FlushUnicodeBatch(batch, out uipiBlocked)) return;
                    Thread.Sleep(8);
                }

                for (int k = i; k < clusterEnd; k++)
                {
                    AppendUnicodeChar(batch, text[k]);
                }
                i = clusterEnd;
            }

            if (batch.Count > 0)
            {
                FlushUnicodeBatch(batch, out uipiBlocked);
            }
        }

        private static int FindGraphemeClusterEnd(string text, int start)
        {
            int len = text.Length;
            int idx = AdvanceScalar(text, start);

            while (idx < len)
            {
                char next = text[idx];
                if (next == '\r' || next == '\n' || next == '\t') break;

                // Zero Width Joiner (ZWJ): bind following emoji/scalar into the same cluster
                if (next == '\u200D')
                {
                    idx++;
                    if (idx < len && text[idx] != '\r' && text[idx] != '\n' && text[idx] != '\t')
                    {
                        idx = AdvanceScalar(text, idx);
                    }
                    continue;
                }

                // Variation selectors & combining enclosing keycap
                if (next == '\uFE0E' || next == '\uFE0F' || next == '\u20E3')
                {
                    idx++;
                    continue;
                }

                // Emoji Fitzpatrick skin-tone modifiers (U+1F3FB..U+1F3FF -> \uD83C[\uDFFB-\uDFFF])
                if (next == '\uD83C' && idx + 1 < len && text[idx + 1] >= '\uDFFB' && text[idx + 1] <= '\uDFFF')
                {
                    idx += 2;
                    continue;
                }

                // Combining marks
                UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(text, idx);
                if (cat == UnicodeCategory.NonSpacingMark ||
                    cat == UnicodeCategory.EnclosingMark ||
                    cat == UnicodeCategory.SpacingCombiningMark)
                {
                    idx = AdvanceScalar(text, idx);
                    continue;
                }

                break;
            }

            return idx;
        }

        private static int AdvanceScalar(string text, int idx)
        {
            if (idx >= text.Length) return idx;
            if (char.IsHighSurrogate(text[idx]) && idx + 1 < text.Length && char.IsLowSurrogate(text[idx + 1]))
            {
                return idx + 2;
            }
            return idx + 1;
        }

        private static void AppendUnicodeChar(List<NativeMethods.INPUT> batch, char ch)
        {
            var down = new NativeMethods.INPUT();
            down.type = NativeMethods.INPUT_KEYBOARD;
            down.U.ki.wScan = (ushort)ch;
            down.U.ki.dwFlags = NativeMethods.KEYEVENTF_UNICODE;

            var up = new NativeMethods.INPUT();
            up.type = NativeMethods.INPUT_KEYBOARD;
            up.U.ki.wScan = (ushort)ch;
            up.U.ki.dwFlags = NativeMethods.KEYEVENTF_UNICODE | NativeMethods.KEYEVENTF_KEYUP;

            batch.Add(down);
            batch.Add(up);
        }

        private static bool FlushUnicodeBatch(List<NativeMethods.INPUT> batch, out bool uipiBlocked)
        {
            uipiBlocked = false;
            if (batch.Count == 0) return true;

            NativeMethods.INPUT[] arr = batch.ToArray();
            batch.Clear();

            int cbSize = Marshal.SizeOf(typeof(NativeMethods.INPUT));
            uint sent = NativeMethods.SendInput((uint)arr.Length, arr, cbSize);
            if (sent == (uint)arr.Length)
            {
                return true;
            }

            if (IsForegroundUipiBlocked())
            {
                uipiBlocked = true;
                return false;
            }

            // Partial delivery fallback: retry remaining unsent tail once after brief pause
            if (sent < (uint)arr.Length)
            {
                int remaining = arr.Length - (int)sent;
                var tail = new NativeMethods.INPUT[remaining];
                Array.Copy(arr, (int)sent, tail, 0, remaining);
                Thread.Sleep(15);
                uint sent2 = NativeMethods.SendInput((uint)tail.Length, tail, cbSize);
                if (sent2 != (uint)tail.Length && IsForegroundUipiBlocked())
                {
                    uipiBlocked = true;
                    return false;
                }
            }
            return true;
        }

        private static bool IsExtendedVk(ushort vk)
        {
            if (vk >= 0x21 && vk <= 0x28) return true; // PgUp, PgDn, End, Home, Arrows
            if (vk == 0x2D || vk == 0x2E) return true; // Insert, Delete
            if (vk == 0x5B || vk == 0x5C || vk == 0x5D) return true; // LWin, RWin, Apps
            if (vk == 0x6F) return true; // VK_DIVIDE
            if (vk == 0xA3 || vk == 0xA5) return true; // RControl, RAlt
            if (vk >= 0xAD && vk <= 0xB3) return true; // Volume & Media keys
            return false;
        }

        private static NativeMethods.INPUT MakeKey(ushort vk, bool keyUp)
        {
            uint scan = NativeMethods.MapVirtualKeyW(vk, NativeMethods.MAPVK_VK_TO_VSC);
            uint flags = 0;
            if (IsExtendedVk(vk)) flags |= NativeMethods.KEYEVENTF_EXTENDEDKEY;
            if (keyUp) flags |= NativeMethods.KEYEVENTF_KEYUP;

            var inp = new NativeMethods.INPUT();
            inp.type = NativeMethods.INPUT_KEYBOARD;
            inp.U.ki.wVk = vk;
            inp.U.ki.wScan = (ushort)(scan & 0xFF);
            inp.U.ki.dwFlags = flags;
            return inp;
        }

        private static ushort ParseVk(string token)
        {
            string k = token.Trim().ToLowerInvariant();
            if (k == "ctrl" || k == "control" || k == "lctrl") return 0x11;
            if (k == "rctrl") return 0xA3;
            if (k == "alt" || k == "menu" || k == "lalt") return 0x12;
            if (k == "ralt") return 0xA5;
            if (k == "shift" || k == "lshift") return 0x10;
            if (k == "rshift") return 0xA1;
            if (k == "win" || k == "lwin" || k == "meta" || k == "super" || k == "cmd") return 0x5B;
            if (k == "rwin") return 0x5C;
            if (k == "apps" || k == "contextmenu") return 0x5D;

            if (k == "enter" || k == "return") return 0x0D;
            if (k == "tab") return 0x09;
            if (k == "esc" || k == "escape") return 0x1B;
            if (k == "space" || k == "spacebar") return 0x20;
            if (k == "backspace" || k == "back" || k == "bs") return 0x08;
            if (k == "delete" || k == "del") return 0x2E;
            if (k == "insert" || k == "ins") return 0x2D;
            if (k == "home") return 0x24;
            if (k == "end") return 0x23;
            if (k == "pageup" || k == "pgup") return 0x21;
            if (k == "pagedown" || k == "pgdn") return 0x22;
            if (k == "left") return 0x25;
            if (k == "up") return 0x26;
            if (k == "right") return 0x27;
            if (k == "down") return 0x28;
            if (k == "printscreen" || k == "prtsc" || k == "snapshot") return 0x2C;
            if (k == "capslock" || k == "caps") return 0x14;
            if (k == "numlock") return 0x90;
            if (k == "pause") return 0x13;

            // Volume & media keys
            if (k == "volume_up" || k == "volumeup" || k == "vol_up" || k == "volup") return 0xAF;
            if (k == "volume_down" || k == "volumedown" || k == "vol_down" || k == "voldown") return 0xAE;
            if (k == "volume_mute" || k == "volumemute" || k == "vol_mute" || k == "mute") return 0xAD;
            if (k == "media_play" || k == "mediaplay" || k == "play_pause" || k == "playpause" || k == "media_play_pause" || k == "mediaplaypause") return 0xB3;
            if (k == "media_next" || k == "medianext" || k == "next_track") return 0xB0;
            if (k == "media_prev" || k == "mediaprev" || k == "prev_track" || k == "media_previous") return 0xB1;
            if (k == "media_stop" || k == "mediastop") return 0xB2;

            // Punctuation / OEM keys
            if (k == "plus" || k == "equal" || k == "=") return 0xBB;
            if (k == "minus" || k == "-") return 0xBD;
            if (k == "comma" || k == ",") return 0xBC;
            if (k == "period" || k == "dot" || k == ".") return 0xBE;
            if (k == "slash" || k == "/") return 0xBF;
            if (k == "semicolon" || k == ";") return 0xBA;
            if (k == "quote" || k == "'") return 0xDE;
            if (k == "lbracket" || k == "[") return 0xDB;
            if (k == "rbracket" || k == "]") return 0xDD;
            if (k == "backslash" || k == "\\") return 0xDC;
            if (k == "tilde" || k == "backtick" || k == "grave" || k == "`") return 0xC0;

            // Function keys F1-F24
            if (k.Length >= 2 && k[0] == 'f')
            {
                int fn;
                if (int.TryParse(k.Substring(1), out fn) && fn >= 1 && fn <= 24)
                {
                    return (ushort)(0x6F + fn);
                }
            }

            if (k.Length == 1)
            {
                char c = char.ToUpperInvariant(k[0]);
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return (ushort)c;
            }
            return 0;
        }
    }
}
