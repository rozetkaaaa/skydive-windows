using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DeskDiveTray
{
    internal static partial class NativeMethods
    {
        // Hotkey constants
        public const int WM_HOTKEY = 0x0312;
        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_SHIFT = 0x0004;
        public const uint MOD_NOREPEAT = 0x4000;
        public const uint VK_SPACE = 0x20;
        public const int VK_MENU = 0x12;

        // Display / DPI / monitor / ancestor constants
        public const uint WM_DPICHANGED = 0x02E0u;
        public const uint WM_DISPLAYCHANGE = 0x007Eu;
        public const uint MONITOR_DEFAULTTONEAREST = 2u;
        public const uint GA_ROOT = 2u;

        // System metrics constants
        public const int SM_CXSCREEN = 0;
        public const int SM_CYSCREEN = 1;
        public const int SM_XVIRTUALSCREEN = 76;
        public const int SM_YVIRTUALSCREEN = 77;
        public const int SM_CXVIRTUALSCREEN = 78;
        public const int SM_CYVIRTUALSCREEN = 79;

        // Window command and message constants
        public const int SW_MAXIMIZE = 3;
        public const int SW_SHOW = 5;
        public const int SW_MINIMIZE = 6;
        public const int SW_RESTORE = 9;
        public const uint WM_CLOSE = 0x0010;
        public const int ASFW_ANY = -1;
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        public const int WS_EX_TOPMOST = 0x00000008;

        // SetWindowPos flags
        public const uint SWP_NOSIZE = 0x0001u;
        public const uint SWP_NOMOVE = 0x0002u;
        public const uint SWP_NOZORDER = 0x0004u;
        public const uint SWP_NOACTIVATE = 0x0010u;
        public const uint SWP_FRAMECHANGED = 0x0020u;
        public const uint SWP_SHOWWINDOW = 0x0040u;

        // Window styles, activation, capture affinity, UIA wake-up, and DWM constants
        public const int GWL_STYLE = -16;
        public const int GWL_EXSTYLE = -20;
        public const uint GW_OWNER = 4;
        public const uint WS_POPUP = 0x80000000u;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const int WS_EX_TRANSPARENT = 0x00000020;
        public const int WS_EX_LAYERED = 0x00080000;
        public const int MA_ACTIVATE = 1;
        public const int MA_NOACTIVATE = 3;
        public const uint WDA_NONE = 0u;
        public const uint WDA_MONITOR = 0x01u;
        public const uint WDA_EXCLUDEFROMCAPTURE = 0x11u;
        public const uint WM_GETOBJECT = 0x003Du;
        public const uint SMTO_ABORTIFHUNG = 0x0002u;
        public const int DWMWA_CLOAKED = 14;
        internal const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        internal const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        internal const int DWMWCP_ROUND = 2;
        internal const int DWMWA_BORDER_COLOR = 34;

        // SendInput constants
        public const uint INPUT_MOUSE = 0;
        public const uint INPUT_KEYBOARD = 1;

        public const uint MOUSEEVENTF_MOVE = 0x0001;
        public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        public const uint MOUSEEVENTF_LEFTUP = 0x0004;
        public const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        public const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        public const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        public const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
        public const uint MOUSEEVENTF_WHEEL = 0x0800;
        public const uint MOUSEEVENTF_HWHEEL = 0x1000;
        public const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
        public const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

        public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        public const uint KEYEVENTF_KEYUP = 0x0002;
        public const uint KEYEVENTF_UNICODE = 0x0004;
        public const uint KEYEVENTF_SCANCODE = 0x0008;

        public const uint MAPVK_VK_TO_VSC = 0;

        // WinMM waveIn constants (strictly event-driven signaling)
        public const int WAVE_MAPPER = -1;
        public const uint CALLBACK_EVENT = 0x00050000;
        public const uint WHDR_DONE = 0x00000001;

        // File attribute / canonical path constants (shared with SecurityPolicy)
        public const uint INVALID_FILE_ATTRIBUTES = 0xFFFFFFFFu;
        public const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x00000400u;
        private const uint FILE_SHARE_READ = 0x00000001u;
        private const uint FILE_SHARE_WRITE = 0x00000002u;
        private const uint FILE_SHARE_DELETE = 0x00000004u;
        private const uint OPEN_EXISTING = 3u;
        private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000u;
        private const uint VOLUME_NAME_DOS = 0x0u;
        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        // UIPI / token elevation / Job Object constants (internal helpers)
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000u;
        private const uint TOKEN_QUERY = 0x0008u;
        private const int TokenElevationInfoClass = 20;
        private const int TokenUIAccessInfoClass = 26;
        private const int ERROR_ACCESS_DENIED = 5;
        public const int JobObjectExtendedLimitInformation = 9;
        public const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000u;

        // Core Audio COM constants
        private const int EDataFlowRender = 0;
        private const int EDataFlowCapture = 1;
        private const int ERoleConsole = 0;
        private const int ERoleMultimedia = 1;
        private const int ERoleCommunications = 2;
        private const uint ClsCtxAll = 0x17u;
        private const uint STGM_READ = 0x0u;
        private const float MinAudibleVolumeScalar = 0.08f;
        private const ushort VT_I4 = 3;
        private const ushort VT_UI4 = 19;
        private const uint FormFactorHeadphones = 3u;
        private const uint FormFactorHeadset = 5u;

        private static readonly Guid IidAudioEndpointVolume = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
        private static readonly Guid IidAudioMeterInformation = new Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064");
        private static readonly Guid PkeyAudioEndpointFormFactorFmtId = new Guid("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E");

        // Separate locks so 120-200ms peak polling NEVER stalls master volume/mute calls
        private static readonly object PeakMeterLock = new object();
        private static readonly object MasterVolumeLock = new object();
        private static readonly object AudioNotifLock = new object();

        // Cached MTA audio meters (Multimedia + optional Communications) so AudioDuckingMonitor stays <0.05% CPU
        private const ulong PeakMeterRefreshIntervalMs = 30000UL;
        private static IMMDeviceEnumerator _cachedPeakEnumerator;
        private static IMMDevice _cachedMmDevice;
        private static object _cachedMmMeterRaw;
        private static IAudioMeterInformation _cachedMmMeter;
        private static object _cachedMmVolRaw;
        private static IAudioEndpointVolume _cachedMmVol;
        private static IMMDevice _cachedCommDevice;
        private static object _cachedCommMeterRaw;
        private static IAudioMeterInformation _cachedCommMeter;
        private static object _cachedCommVolRaw;
        private static IAudioEndpointVolume _cachedCommVol;
        private static ulong _cachedPeakMeterTick;
        private static int _peakMeterInvalidated;
        private static volatile int _cachedHeadphonesState = -1; // -1 unknown, 0 speakers/other, 1 headphones/headset
        private static bool _coreAudioExitHooked;

        // Lightweight IMMNotificationClient registration state
        private static IMMDeviceEnumerator _audioNotifEnumerator;
        private static AudioNotificationClient _audioNotifClient;
        private static long _lastCaptureNotifyTick;
        private static long _lastRenderNotifyTick;

        private static volatile int _currentProcessElevatedCache = -1;

        public static event Action DefaultCaptureDeviceChanged;
        public static event Action DefaultRenderDeviceChanged;

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        // Strict Pack = 1 => exact 18-byte WinMM WAVEFORMATEX ABI
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public uint cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPVARIANT
        {
            public ushort vt;
            public ushort wReserved1;
            public ushort wReserved2;
            public ushort wReserved3;
            public IntPtr p1;
            public IntPtr p2;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        // Exact x64-aligned (144 bytes) / x86-aligned (112 bytes) Win32 Job Object structures
        [StructLayout(LayoutKind.Sequential)]
        public struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        internal struct FocusAttemptDiagnostics
        {
            public IntPtr ForegroundHwndBefore;
            public bool ForegroundElevatedBefore;
            public bool AttachedFg;
            public int AttachFgError;
            public bool AttachedTarget;
            public int AttachTargetError;
            public bool SfwStage1Result;
            public int SfwStage1Error;
            public int StageReached;
        }

        // Core Audio COM declarations (strict SDK vtable slot order, zero NuGet)
        [ComImport]
        [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorComObject
        {
        }

        [ComImport]
        [Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMNotificationClient
        {
            [PreserveSig]
            int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, uint newState);

            [PreserveSig]
            int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);

            [PreserveSig]
            int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string deviceId);

            [PreserveSig]
            int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string defaultDeviceId);

            [PreserveSig]
            int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, PROPERTYKEY key);
        }

        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);

            [PreserveSig]
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);

            [PreserveSig]
            int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);

            [PreserveSig]
            int RegisterEndpointNotificationCallback([MarshalAs(UnmanagedType.Interface)] IMMNotificationClient pClient);

            [PreserveSig]
            int UnregisterEndpointNotificationCallback([MarshalAs(UnmanagedType.Interface)] IMMNotificationClient pClient);
        }

        [ComImport]
        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(
                ref Guid iid,
                uint dwClsCtx,
                IntPtr pActivationParams,
                [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);

            [PreserveSig]
            int OpenPropertyStore(uint stgmAccess, out IntPtr ppProperties);

            [PreserveSig]
            int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);

            [PreserveSig]
            int GetState(out uint pdwState);
        }

        [ComImport]
        [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig]
            int GetCount(out uint cProps);

            [PreserveSig]
            int GetAt(uint iProp, out PROPERTYKEY pkey);

            [PreserveSig]
            int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);

            [PreserveSig]
            int SetValue(ref PROPERTYKEY key, ref PROPVARIANT propvar);

            [PreserveSig]
            int Commit();
        }

        [ComImport]
        [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            [PreserveSig]
            int RegisterControlChangeNotify(IntPtr pNotify);

            [PreserveSig]
            int UnregisterControlChangeNotify(IntPtr pNotify);

            [PreserveSig]
            int GetChannelCount(out uint pnChannelCount);

            [PreserveSig]
            int SetMasterVolumeLevel(float fLevelDB, IntPtr pguidEventContext);

            [PreserveSig]
            int SetMasterVolumeLevelScalar(float fLevel, IntPtr pguidEventContext);

            [PreserveSig]
            int GetMasterVolumeLevel(out float pfLevelDB);

            [PreserveSig]
            int GetMasterVolumeLevelScalar(out float pfLevel);

            [PreserveSig]
            int SetChannelVolumeLevel(uint nChannel, float fLevelDB, IntPtr pguidEventContext);

            [PreserveSig]
            int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, IntPtr pguidEventContext);

            [PreserveSig]
            int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);

            [PreserveSig]
            int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);

            [PreserveSig]
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, IntPtr pguidEventContext);

            [PreserveSig]
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);

            [PreserveSig]
            int GetVolumeStepInfo(out uint pnStep, out uint pnStepCount);

            [PreserveSig]
            int VolumeStepUp(IntPtr pguidEventContext);

            [PreserveSig]
            int VolumeStepDown(IntPtr pguidEventContext);

            [PreserveSig]
            int QueryHardwareSupport(out uint pdwHardwareSupportMask);

            [PreserveSig]
            int GetVolumeRange(out float pflVolumeMindB, out float pflVolumeMaxdB, out float pflVolumeIncrementdB);
        }

        [ComImport]
        [Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            [PreserveSig]
            int GetPeakValue(out float pfPeak);

            [PreserveSig]
            int GetMeteringChannelCount(out uint pnChannelCount);

            [PreserveSig]
            int GetChannelsPeakValues(uint u32ChannelCount, IntPtr afPeakValues);

            [PreserveSig]
            int QueryHardwareSupport(out uint pdwHardwareSupportMask);
        }

        [ComVisible(true)]
        [ClassInterface(ClassInterfaceType.None)]
        private sealed class AudioNotificationClient : IMMNotificationClient
        {
            public int OnDeviceStateChanged(string deviceId, uint newState)
            {
                return 0;
            }

            public int OnDeviceAdded(string pwstrDeviceId)
            {
                return 0;
            }

            public int OnDeviceRemoved(string deviceId)
            {
                return 0;
            }

            public int OnDefaultDeviceChanged(int flow, int role, string defaultDeviceId)
            {
                try
                {
                    if (flow == EDataFlowRender)
                    {
                        InvalidateCachedAudioPeakMeter();
                        long now = unchecked((long)GetTickCount64());
                        long prev = Interlocked.Read(ref _lastRenderNotifyTick);
                        if (now < prev || (now - prev) >= 250L)
                        {
                            Interlocked.Exchange(ref _lastRenderNotifyTick, now);
                            Action handler = DefaultRenderDeviceChanged;
                            if (handler != null)
                            {
                                ThreadPool.QueueUserWorkItem(delegate(object state)
                                {
                                    Action h = state as Action;
                                    if (h != null)
                                    {
                                        try { h(); } catch { }
                                    }
                                }, handler);
                            }
                        }
                    }
                    else if (flow == EDataFlowCapture)
                    {
                        long now = unchecked((long)GetTickCount64());
                        long prev = Interlocked.Read(ref _lastCaptureNotifyTick);
                        if (now < prev || (now - prev) >= 250L)
                        {
                            Interlocked.Exchange(ref _lastCaptureNotifyTick, now);
                            Action handler = DefaultCaptureDeviceChanged;
                            if (handler != null)
                            {
                                ThreadPool.QueueUserWorkItem(delegate(object state)
                                {
                                    Action h = state as Action;
                                    if (h != null)
                                    {
                                        try { h(); } catch { }
                                    }
                                }, handler);
                            }
                        }
                    }
                }
                catch { }
                return 0;
            }

            public int OnPropertyValueChanged(string pwstrDeviceId, PROPERTYKEY key)
            {
                return 0;
            }
        }

        // DPI awareness
        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        // Display metrics, monitors & icon cleanup
        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool DestroyIcon(IntPtr hIcon);

        // Global hotkeys & async key state
        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern short GetAsyncKeyState(int vKey);

        // Input synthesis & virtual-key / scan-code mapping
        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern short VkKeyScanW(char ch);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

        // Window enumeration, inspection, focus, styles, affinity, and messaging
        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool IsHungAppWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr WindowFromPoint(POINT point);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool SetWindowPos(
            IntPtr hWnd,
            IntPtr hWndInsertAfter,
            int X,
            int Y,
            int cx,
            int cy,
            uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool LockWorkStation();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern void SwitchToThisWindow(IntPtr hWnd, [MarshalAs(UnmanagedType.Bool)] bool fAltTab);

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AllowSetForegroundWindow(int dwProcessId);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr SendMessageTimeoutW(
            IntPtr hWnd,
            uint msg,
            IntPtr wParam,
            IntPtr lParam,
            uint fuFlags,
            uint uTimeout,
            out IntPtr lpdwResult);

        // DWM inspection & Win11 frame attributes
        [DllImport("dwmapi.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int DwmGetWindowAttribute(
            IntPtr hwnd,
            int dwAttribute,
            out int pvAttribute,
            int cbAttribute);

        [DllImport("dwmapi.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int DwmSetWindowAttribute(
            IntPtr hwnd,
            int dwAttribute,
            ref int pvAttribute,
            int cbAttribute);

        // Shell known folders & OLE PropVariant cleanup
        [DllImport("shell32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int SHGetKnownFolderPath(
            ref Guid rfid,
            uint dwFlags,
            IntPtr hToken,
            out IntPtr ppszPath);

        [DllImport("ole32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int PropVariantClear(ref PROPVARIANT pvar);

        // Kernel32 & Advapi32 process/thread/token/file helpers
        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint GetCurrentProcessId();

        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern ulong GetTickCount64();

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool SetProcessWorkingSetSize(
            IntPtr hProcess,
            IntPtr dwMinimumWorkingSetSize,
            IntPtr dwMaximumWorkingSetSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetInformationJobObject(
            IntPtr hJob,
            int jobObjectInfoClass,
            ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo,
            uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetInformationJobObject(
            IntPtr hJob,
            int jobObjectInfoClass,
            IntPtr lpJobObjectInfo,
            uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageNameW(
            IntPtr hProcess,
            uint dwFlags,
            StringBuilder lpExeName,
            ref uint lpdwSize);

        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint GetFinalPathNameByHandleW(
            IntPtr hFile,
            StringBuilder lpszFilePath,
            uint cchFilePath,
            uint dwFlags);

        [DllImport("kernel32.dll", EntryPoint = "GetFileAttributesW", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint GetFileAttributesW(string lpFileName);

        [DllImport("advapi32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool GetTokenInformation(
            IntPtr tokenHandle,
            int tokenInformationClass,
            out uint tokenInformation,
            uint tokenInformationLength,
            out uint returnLength);

        // Acoustic feedback
        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern bool MessageBeep(uint uType);

        // WinMM waveIn PCM capture (event-handle callback only)
        [DllImport("winmm.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint waveInOpen(out IntPtr phwi, int uDeviceID, ref WAVEFORMATEX lpFormat, IntPtr dwCallbackEvent, IntPtr dwInstance, uint fdwOpen);

        [DllImport("winmm.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint waveInPrepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint waveInUnprepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint waveInAddBuffer(IntPtr hwi, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint waveInStart(IntPtr hwi);

        [DllImport("winmm.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint waveInStop(IntPtr hwi);

        [DllImport("winmm.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint waveInReset(IntPtr hwi);

        [DllImport("winmm.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint waveInClose(IntPtr hwi);

        public static void EnablePerMonitorDpi()
        {
            try
            {
                // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 (-4)
                if (!SetProcessDpiAwarenessContext(new IntPtr(-4)))
                {
                    // Fallback to Per-Monitor v1 (-3), then legacy system DPI awareness
                    if (!SetProcessDpiAwarenessContext(new IntPtr(-3)))
                    {
                        SetProcessDPIAware();
                    }
                }
            }
            catch
            {
                try { SetProcessDPIAware(); } catch { }
            }
        }

        public static bool TryGetMonitorWorkAreaForPoint(int physX, int physY, out RECT workArea, out RECT monitorBounds)
        {
            workArea = new RECT();
            monitorBounds = new RECT();
            try
            {
                POINT pt = new POINT { X = physX, Y = physY };
                IntPtr hMon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
                if (hMon == IntPtr.Zero) return false;

                MONITORINFO mi = new MONITORINFO();
                mi.cbSize = (uint)Marshal.SizeOf(typeof(MONITORINFO));
                if (!GetMonitorInfoW(hMon, ref mi))
                {
                    return false;
                }
                workArea = mi.rcWork;
                monitorBounds = mi.rcMonitor;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool TryGetMonitorBoundsForWindow(IntPtr hWnd, out RECT workArea, out RECT monitorBounds)
        {
            workArea = new RECT();
            monitorBounds = new RECT();
            try
            {
                IntPtr hMon = IntPtr.Zero;
                if (hWnd != IntPtr.Zero && IsWindow(hWnd))
                {
                    hMon = MonitorFromWindow(hWnd, MONITOR_DEFAULTTONEAREST);
                }
                if (hMon == IntPtr.Zero)
                {
                    POINT pt = new POINT { X = 0, Y = 0 };
                    hMon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
                }
                if (hMon == IntPtr.Zero) return false;

                MONITORINFO mi = new MONITORINFO();
                mi.cbSize = (uint)Marshal.SizeOf(typeof(MONITORINFO));
                if (!GetMonitorInfoW(hMon, ref mi))
                {
                    return false;
                }
                workArea = mi.rcWork;
                monitorBounds = mi.rcMonitor;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static IntPtr GetRootWindowAtPoint(int physX, int physY)
        {
            try
            {
                POINT pt = new POINT { X = physX, Y = physY };
                IntPtr h = WindowFromPoint(pt);
                if (h == IntPtr.Zero) return IntPtr.Zero;
                IntPtr root = GetAncestor(h, GA_ROOT);
                return root != IntPtr.Zero ? root : h;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        public static bool IsWindowHung(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return false;
            try
            {
                return IsHungAppWindow(hWnd);
            }
            catch
            {
                return false;
            }
        }

        public static bool TrySwitchToThisWindow(IntPtr hwnd, bool fAltTab)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return false;
            try
            {
                SwitchToThisWindow(hwnd, fAltTab);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool TryAllowSetForegroundWindow(int processId)
        {
            try
            {
                return AllowSetForegroundWindow(processId);
            }
            catch
            {
                return false;
            }
        }

        public static bool SendAltKeyBypassTap()
        {
            try
            {
                int cbSize = Marshal.SizeOf(typeof(INPUT));
                INPUT[] inputs = new INPUT[2];
                inputs[0].type = INPUT_KEYBOARD;
                inputs[0].U.ki.wVk = (ushort)VK_MENU;
                inputs[0].U.ki.wScan = 0;
                inputs[0].U.ki.dwFlags = KEYEVENTF_EXTENDEDKEY;

                inputs[1].type = INPUT_KEYBOARD;
                inputs[1].U.ki.wVk = (ushort)VK_MENU;
                inputs[1].U.ki.wScan = 0;
                inputs[1].U.ki.dwFlags = KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP;

                return SendInput(2u, inputs, cbSize) == 2u;
            }
            catch
            {
                return false;
            }
        }

        internal static bool ActivateWithAltBypass(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return false;
            bool altWasDown = IsAltKeyDown();
            bool sentDown = false;
            int cbSize = Marshal.SizeOf(typeof(INPUT));
            try
            {
                if (!altWasDown)
                {
                    INPUT[] down = new INPUT[1];
                    down[0].type = INPUT_KEYBOARD;
                    down[0].U.ki.wVk = (ushort)VK_MENU;
                    down[0].U.ki.wScan = 0;
                    down[0].U.ki.dwFlags = KEYEVENTF_EXTENDEDKEY;
                    sentDown = (SendInput(1u, down, cbSize) == 1u);
                }

                BringWindowToTop(hwnd);
                bool sfw = SetForegroundWindow(hwnd);
                return sfw || GetForegroundWindow() == hwnd;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (sentDown)
                {
                    try
                    {
                        INPUT[] up = new INPUT[1];
                        up[0].type = INPUT_KEYBOARD;
                        up[0].U.ki.wVk = (ushort)VK_MENU;
                        up[0].U.ki.wScan = 0;
                        up[0].U.ki.dwFlags = KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP;
                        SendInput(1u, up, cbSize);
                    }
                    catch { }
                }
            }
        }

        public static ulong GetAvailablePhysicalMemoryMb()
        {
            try
            {
                MEMORYSTATUSEX mem = new MEMORYSTATUSEX();
                mem.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
                if (!GlobalMemoryStatusEx(ref mem))
                {
                    return 0UL;
                }
                return mem.ullAvailPhys / (1024UL * 1024UL);
            }
            catch
            {
                return 0UL;
            }
        }

        public static bool TryAttachProcessToKillOnCloseJob(Process proc, out IntPtr jobHandle)
        {
            jobHandle = IntPtr.Zero;
            if (proc == null) return false;

            IntPtr hJob = IntPtr.Zero;
            try
            {
                if (proc.HasExited) return false;
                IntPtr procHandle = proc.Handle;
                if (procHandle == IntPtr.Zero || procHandle == INVALID_HANDLE_VALUE) return false;

                hJob = CreateJobObjectW(IntPtr.Zero, null);
                if (hJob == IntPtr.Zero || hJob == INVALID_HANDLE_VALUE)
                {
                    hJob = IntPtr.Zero;
                    return false;
                }

                JOBOBJECT_EXTENDED_LIMIT_INFORMATION info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
                uint infoSize = (uint)Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));

                if (!SetInformationJobObject(hJob, JobObjectExtendedLimitInformation, ref info, infoSize))
                {
                    return false;
                }

                if (!AssignProcessToJobObject(hJob, procHandle))
                {
                    return false;
                }

                jobHandle = hJob;
                hJob = IntPtr.Zero;
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (hJob != IntPtr.Zero && hJob != INVALID_HANDLE_VALUE)
                {
                    try { CloseHandle(hJob); } catch { }
                }
            }
        }

        public static void CloseJobHandleSafe(IntPtr jobHandle)
        {
            if (jobHandle == IntPtr.Zero || jobHandle == INVALID_HANDLE_VALUE) return;
            try
            {
                CloseHandle(jobHandle);
            }
            catch { }
        }

        internal static string TryGetProcessExecutablePathByHwnd(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return "";
            IntPtr hProcess = IntPtr.Zero;
            try
            {
                uint pid = 0u;
                if (GetWindowThreadProcessId(hWnd, out pid) == 0u || pid == 0u)
                {
                    return "";
                }

                hProcess = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (hProcess == IntPtr.Zero || hProcess == INVALID_HANDLE_VALUE)
                {
                    hProcess = IntPtr.Zero;
                    return "";
                }

                var sb = new StringBuilder(520);
                uint len = (uint)sb.Capacity;
                if (QueryFullProcessImageNameW(hProcess, 0u, sb, ref len) && len > 0u)
                {
                    return sb.ToString(0, (int)len);
                }
                return "";
            }
            catch
            {
                return "";
            }
            finally
            {
                if (hProcess != IntPtr.Zero && hProcess != INVALID_HANDLE_VALUE)
                {
                    try { CloseHandle(hProcess); } catch { }
                }
            }
        }

        public static bool TryActivateWindowReliable(IntPtr targetHwnd)
        {
            FocusAttemptDiagnostics diag;
            return TryActivateWindowReliableCore(targetHwnd, out diag);
        }

        // Unified 4-stage Win32 focus escalation defeating SPI_GETFOREGROUNDLOCKTIMEOUT=infinity and UWP err=5
        internal static bool TryActivateWindowReliableCore(IntPtr targetHwnd, out FocusAttemptDiagnostics diag)
        {
            diag = new FocusAttemptDiagnostics();
            diag.ForegroundHwndBefore = IntPtr.Zero;
            diag.ForegroundElevatedBefore = false;
            diag.AttachedFg = false;
            diag.AttachFgError = 0;
            diag.AttachedTarget = false;
            diag.AttachTargetError = 0;
            diag.SfwStage1Result = false;
            diag.SfwStage1Error = 0;
            diag.StageReached = 0;

            if (targetHwnd == IntPtr.Zero || !IsWindow(targetHwnd)) return false;
            if (IsWindowHung(targetHwnd)) return false;

            try
            {
                uint targetPid;
                uint targetTid = GetWindowThreadProcessId(targetHwnd, out targetPid);
                if (targetTid == 0u) return false;

                // Stage 0: Restore minimized / show hidden tray windows asynchronously (NEVER synchronous ShowWindow)
                if (IsIconic(targetHwnd))
                {
                    ShowWindowAsync(targetHwnd, SW_RESTORE);
                    for (int r = 0; r < 9 && IsIconic(targetHwnd); r++)
                    {
                        Thread.Sleep(20);
                    }
                }
                if (!IsWindowVisible(targetHwnd))
                {
                    ShowWindowAsync(targetHwnd, SW_SHOW);
                    for (int r = 0; r < 10 && !IsWindowVisible(targetHwnd); r++)
                    {
                        Thread.Sleep(20);
                    }
                }

                IntPtr fgNow = GetForegroundWindow();
                if (fgNow == targetHwnd)
                {
                    BringWindowToTop(targetHwnd);
                    return true;
                }

                diag.ForegroundHwndBefore = fgNow;
                diag.ForegroundElevatedBefore = (fgNow != IntPtr.Zero) && IsWindowElevated(fgNow);

                // Stage 1: AllowSetForegroundWindow(ASFW_ANY) + AttachThreadInput + BringWindowToTop + SetForegroundWindow
                diag.StageReached = 1;
                TryAllowSetForegroundWindow(ASFW_ANY);

                uint curTid = GetCurrentThreadId();
                uint fgTid = 0u;
                if (fgNow != IntPtr.Zero && !IsWindowHung(fgNow))
                {
                    uint fgPid;
                    fgTid = GetWindowThreadProcessId(fgNow, out fgPid);
                }

                bool attachedFg = false;
                bool attachedTarget = false;
                try
                {
                    if (fgTid != 0u && fgTid != curTid)
                    {
                        attachedFg = AttachThreadInput(curTid, fgTid, true);
                        diag.AttachedFg = attachedFg;
                        if (!attachedFg)
                        {
                            diag.AttachFgError = Marshal.GetLastWin32Error();
                        }
                    }
                    if (targetTid != 0u && targetTid != curTid && targetTid != fgTid)
                    {
                        attachedTarget = AttachThreadInput(curTid, targetTid, true);
                        diag.AttachedTarget = attachedTarget;
                        if (!attachedTarget)
                        {
                            diag.AttachTargetError = Marshal.GetLastWin32Error();
                        }
                    }

                    BringWindowToTop(targetHwnd);
                    diag.SfwStage1Result = SetForegroundWindow(targetHwnd);
                    if (!diag.SfwStage1Result)
                    {
                        diag.SfwStage1Error = Marshal.GetLastWin32Error();
                    }
                }
                finally
                {
                    if (attachedTarget)
                    {
                        try { AttachThreadInput(curTid, targetTid, false); } catch { }
                    }
                    if (attachedFg)
                    {
                        try { AttachThreadInput(curTid, fgTid, false); } catch { }
                    }
                }

                for (int p = 0; p < 3; p++)
                {
                    if (GetForegroundWindow() == targetHwnd) return true;
                    Thread.Sleep(10);
                }
                if (GetForegroundWindow() == targetHwnd) return true;

                // Stage 2: SwitchToThisWindow(hwnd, true) — bypasses UWP ApplicationFrameHost / AppContainer err=5
                diag.StageReached = 2;
                TrySwitchToThisWindow(targetHwnd, true);
                for (int p = 0; p < 5; p++)
                {
                    if (GetForegroundWindow() == targetHwnd) return true;
                    Thread.Sleep(15);
                }
                if (GetForegroundWindow() == targetHwnd) return true;

                // Stage 3: VK_MENU EXTENDEDKEY bypass — defeats ForegroundLockTimeout=0x7FFFFFFF when fg is not elevated
                IntPtr fgStep3 = GetForegroundWindow();
                bool fgElevStep3 = (fgStep3 != IntPtr.Zero) && IsWindowElevated(fgStep3);
                if (fgElevStep3)
                {
                    diag.ForegroundHwndBefore = fgStep3;
                    diag.ForegroundElevatedBefore = true;
                }
                if (!fgElevStep3 || IsCurrentProcessElevated())
                {
                    diag.StageReached = 3;
                    TryAllowSetForegroundWindow(ASFW_ANY);
                    ActivateWithAltBypass(targetHwnd);
                    for (int p = 0; p < 5; p++)
                    {
                        if (GetForegroundWindow() == targetHwnd) return true;
                        Thread.Sleep(15);
                    }
                    if (GetForegroundWindow() == targetHwnd) return true;
                }

                // Stage 4: Last-resort Z-order nudge for Qt6 / Electron windows (preserving existing WS_EX_TOPMOST)
                diag.StageReached = 4;
                bool wasTopmost = (GetWindowExStyle(targetHwnd).ToInt64() & (long)WS_EX_TOPMOST) != 0L;
                uint swpFlags = SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW;
                SetWindowPos(targetHwnd, HWND_TOPMOST, 0, 0, 0, 0, swpFlags);
                if (!wasTopmost)
                {
                    SetWindowPos(targetHwnd, HWND_NOTOPMOST, 0, 0, 0, 0, swpFlags);
                }
                BringWindowToTop(targetHwnd);
                SetForegroundWindow(targetHwnd);
                for (int p = 0; p < 3; p++)
                {
                    if (GetForegroundWindow() == targetHwnd) return true;
                    Thread.Sleep(15);
                }

                return GetForegroundWindow() == targetHwnd;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsAltKeyDown()
        {
            try
            {
                return (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
            }
            catch
            {
                return false;
            }
        }

        public static bool TryGetKnownFolderPath(Guid folderId, out string path)
        {
            path = string.Empty;
            IntPtr ptr = IntPtr.Zero;
            try
            {
                Guid id = folderId;
                int hr = SHGetKnownFolderPath(ref id, 0u, IntPtr.Zero, out ptr);
                if (hr == 0 && ptr != IntPtr.Zero)
                {
                    string s = Marshal.PtrToStringUni(ptr);
                    if (!string.IsNullOrEmpty(s))
                    {
                        path = s;
                        return true;
                    }
                }
                return false;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (ptr != IntPtr.Zero)
                {
                    try { Marshal.FreeCoTaskMem(ptr); } catch { }
                }
            }
        }

        internal static bool TryGetFinalPathName(string path, out string finalPath)
        {
            finalPath = string.Empty;
            if (string.IsNullOrWhiteSpace(path)) return false;

            IntPtr handle = INVALID_HANDLE_VALUE;
            try
            {
                handle = CreateFileW(
                    path,
                    0u,
                    FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    FILE_FLAG_BACKUP_SEMANTICS,
                    IntPtr.Zero);

                if (handle == IntPtr.Zero || handle == INVALID_HANDLE_VALUE)
                {
                    return false;
                }

                var sb = new StringBuilder(520);
                uint len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, VOLUME_NAME_DOS);
                if (len == 0u) return false;
                if (len >= (uint)sb.Capacity)
                {
                    sb = new StringBuilder((int)len + 2);
                    len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, VOLUME_NAME_DOS);
                    if (len == 0u || len >= (uint)sb.Capacity) return false;
                }

                string raw = sb.ToString();
                if (raw.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                {
                    raw = @"\\" + raw.Substring(8);
                }
                else if (raw.StartsWith(@"\\?\", StringComparison.Ordinal))
                {
                    raw = raw.Substring(4);
                }

                if (raw.Length == 0) return false;
                finalPath = raw;
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (handle != IntPtr.Zero && handle != INVALID_HANDLE_VALUE)
                {
                    try { CloseHandle(handle); } catch { }
                }
            }
        }

        // x64/x86 safe window style helpers
        private static IntPtr GetWindowLongPtrSafe(IntPtr hWnd, int nIndex)
        {
            if (hWnd == IntPtr.Zero) return IntPtr.Zero;
            return IntPtr.Size == 8
                ? GetWindowLongPtr64(hWnd, nIndex)
                : new IntPtr(GetWindowLong32(hWnd, nIndex));
        }

        private static IntPtr SetWindowLongPtrSafe(IntPtr hWnd, int nIndex, IntPtr dwNewLong)
        {
            if (hWnd == IntPtr.Zero) return IntPtr.Zero;
            return IntPtr.Size == 8
                ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong)
                : new IntPtr(SetWindowLong32(hWnd, nIndex, unchecked((int)dwNewLong.ToInt64())));
        }

        public static IntPtr GetWindowStyle(IntPtr hWnd)
        {
            return GetWindowLongPtrSafe(hWnd, GWL_STYLE);
        }

        public static IntPtr GetWindowExStyle(IntPtr hWnd)
        {
            return GetWindowLongPtrSafe(hWnd, GWL_EXSTYLE);
        }

        public static IntPtr SetWindowExStyle(IntPtr hWnd, IntPtr dwNewLong)
        {
            return SetWindowLongPtrSafe(hWnd, GWL_EXSTYLE, dwNewLong);
        }

        public static bool IsWindowCloaked(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return false;
            try
            {
                int cloaked = 0;
                int hr = DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out cloaked, sizeof(int));
                return hr == 0 && cloaked != 0;
            }
            catch
            {
                return false;
            }
        }

        internal static bool ApplyWindows11DarkRoundedFrame(IntPtr hwnd, uint borderColorBgr)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return false;

            bool appliedAny = false;
            try
            {
                int useDark = 1;
                int hrDark = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
                if (hrDark == 0)
                {
                    appliedAny = true;
                }
                else
                {
                    // Fallback for Windows 10 1809-1909 builds where attribute 19 preceded 20
                    try
                    {
                        if (DwmSetWindowAttribute(hwnd, 19, ref useDark, sizeof(int)) == 0)
                        {
                            appliedAny = true;
                        }
                    }
                    catch { }
                }

                // Windows 11 (22000+) native rounded corners; returns E_INVALIDARG gracefully on Win10
                try
                {
                    int cornerPref = DWMWCP_ROUND;
                    if (DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int)) == 0)
                    {
                        appliedAny = true;
                    }
                }
                catch { }

                // Windows 11 (22000+) hairline frame border color (COLORREF 0x00BBGGRR); graceful no-op on Win10
                try
                {
                    int borderColor = unchecked((int)borderColorBgr);
                    if (DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int)) == 0)
                    {
                        appliedAny = true;
                    }
                }
                catch { }
            }
            catch
            {
                return false;
            }

            return appliedAny;
        }

        // UIPI elevation helpers (checks TokenElevation (20) AND TokenUIAccess (26))
        public static bool IsCurrentProcessElevated()
        {
            int cached = _currentProcessElevatedCache;
            if (cached >= 0) return cached == 1;

            bool elevated = false;
            try
            {
                TryCheckProcessHandleElevated(GetCurrentProcess(), out elevated);
            }
            catch
            {
                elevated = false;
            }

            _currentProcessElevatedCache = elevated ? 1 : 0;
            return elevated;
        }

        public static bool IsWindowElevated(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return false;

            IntPtr hProcess = IntPtr.Zero;
            try
            {
                uint pid = 0;
                uint tid = GetWindowThreadProcessId(hWnd, out pid);
                if (tid == 0 || pid == 0) return false;

                if (pid == GetCurrentProcessId())
                {
                    return IsCurrentProcessElevated();
                }

                hProcess = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (hProcess == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    return err == ERROR_ACCESS_DENIED;
                }

                bool elevated = false;
                if (TryCheckProcessHandleElevated(hProcess, out elevated))
                {
                    return elevated;
                }
                return false;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (hProcess != IntPtr.Zero)
                {
                    try { CloseHandle(hProcess); } catch { }
                }
            }
        }

        private static bool TryCheckProcessHandleElevated(IntPtr hProcess, out bool isElevated)
        {
            isElevated = false;
            IntPtr hToken = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(hProcess, TOKEN_QUERY, out hToken))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == ERROR_ACCESS_DENIED)
                    {
                        isElevated = true;
                        return true;
                    }
                    return false;
                }

                uint elevation = 0;
                uint retLen = 0;
                bool okElev = GetTokenInformation(hToken, TokenElevationInfoClass, out elevation, (uint)sizeof(uint), out retLen);
                if (okElev && elevation != 0u)
                {
                    isElevated = true;
                    return true;
                }

                uint uiAccess = 0;
                uint uiRetLen = 0;
                bool okUiAccess = GetTokenInformation(hToken, TokenUIAccessInfoClass, out uiAccess, (uint)sizeof(uint), out uiRetLen);
                if (okUiAccess && uiAccess != 0u)
                {
                    isElevated = true;
                    return true;
                }

                return okElev || okUiAccess;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (hToken != IntPtr.Zero)
                {
                    try { CloseHandle(hToken); } catch { }
                }
            }
        }

        // Core Audio COM wrappers (zero throw, STA/MTA safe, split locks, deterministic RCW release)
        public static bool TryGetMasterVolume(out int percent, out bool muted)
        {
            percent = 0;
            muted = false;

            lock (MasterVolumeLock)
            {
                IMMDeviceEnumerator enumerator = null;
                IMMDevice device = null;
                object rawEndpointVol = null;
                try
                {
                    if (!TryGetDefaultRenderDevice(out enumerator, out device))
                    {
                        return false;
                    }

                    Guid iid = IidAudioEndpointVolume;
                    int hr = device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out rawEndpointVol);
                    if (hr < 0 || rawEndpointVol == null)
                    {
                        return false;
                    }

                    IAudioEndpointVolume endpointVol = rawEndpointVol as IAudioEndpointVolume;
                    if (endpointVol == null)
                    {
                        return false;
                    }

                    float scalar = 0f;
                    bool isMuted = false;
                    int hrVol = endpointVol.GetMasterVolumeLevelScalar(out scalar);
                    int hrMute = endpointVol.GetMute(out isMuted);
                    if (hrVol < 0 || hrMute < 0)
                    {
                        return false;
                    }

                    if (float.IsNaN(scalar) || float.IsInfinity(scalar))
                    {
                        return false;
                    }
                    if (scalar < 0f) scalar = 0f;
                    if (scalar > 1f) scalar = 1f;

                    int pct = (int)Math.Round(scalar * 100.0);
                    if (pct < 0) pct = 0;
                    if (pct > 100) pct = 100;

                    percent = pct;
                    muted = isMuted;
                    return true;
                }
                catch
                {
                    return false;
                }
                finally
                {
                    ReleaseComSafe(rawEndpointVol);
                    ReleaseComSafe(device);
                    ReleaseComSafe(enumerator);
                }
            }
        }

        public static bool TrySetMasterVolume(int percent)
        {
            if (percent < 0) percent = 0;
            if (percent > 100) percent = 100;
            float scalar = percent / 100.0f;

            lock (MasterVolumeLock)
            {
                IMMDeviceEnumerator enumerator = null;
                IMMDevice device = null;
                object rawEndpointVol = null;
                try
                {
                    if (!TryGetDefaultRenderDevice(out enumerator, out device))
                    {
                        return false;
                    }

                    Guid iid = IidAudioEndpointVolume;
                    int hr = device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out rawEndpointVol);
                    if (hr < 0 || rawEndpointVol == null)
                    {
                        return false;
                    }

                    IAudioEndpointVolume endpointVol = rawEndpointVol as IAudioEndpointVolume;
                    if (endpointVol == null)
                    {
                        return false;
                    }

                    int hrSet = endpointVol.SetMasterVolumeLevelScalar(scalar, IntPtr.Zero);
                    return hrSet >= 0;
                }
                catch
                {
                    return false;
                }
                finally
                {
                    ReleaseComSafe(rawEndpointVol);
                    ReleaseComSafe(device);
                    ReleaseComSafe(enumerator);
                }
            }
        }

        public static bool TrySetMasterMute(bool muted)
        {
            lock (MasterVolumeLock)
            {
                IMMDeviceEnumerator enumerator = null;
                IMMDevice device = null;
                object rawEndpointVol = null;
                try
                {
                    if (!TryGetDefaultRenderDevice(out enumerator, out device))
                    {
                        return false;
                    }

                    Guid iid = IidAudioEndpointVolume;
                    int hr = device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out rawEndpointVol);
                    if (hr < 0 || rawEndpointVol == null)
                    {
                        return false;
                    }

                    IAudioEndpointVolume endpointVol = rawEndpointVol as IAudioEndpointVolume;
                    if (endpointVol == null)
                    {
                        return false;
                    }

                    int hrMute = endpointVol.SetMute(muted, IntPtr.Zero);
                    return hrMute >= 0;
                }
                catch
                {
                    return false;
                }
                finally
                {
                    ReleaseComSafe(rawEndpointVol);
                    ReleaseComSafe(device);
                    ReleaseComSafe(enumerator);
                }
            }
        }

        public static bool IsHeadphonesRenderEndpoint()
        {
            int cached = _cachedHeadphonesState;
            if (cached >= 0 && Interlocked.CompareExchange(ref _peakMeterInvalidated, 0, 0) == 0)
            {
                return cached == 1;
            }

            bool isHeadphones = false;
            lock (MasterVolumeLock)
            {
                IMMDeviceEnumerator enumerator = null;
                IMMDevice device = null;
                IntPtr propStorePtr = IntPtr.Zero;
                object propStoreObj = null;
                try
                {
                    if (TryGetDefaultRenderDevice(out enumerator, out device))
                    {
                        isHeadphones = QueryDeviceIsHeadphones(device, out propStorePtr, out propStoreObj);
                    }
                }
                catch
                {
                    isHeadphones = false;
                }
                finally
                {
                    ReleaseComSafe(propStoreObj);
                    if (propStorePtr != IntPtr.Zero)
                    {
                        try { Marshal.Release(propStorePtr); } catch { }
                    }
                    ReleaseComSafe(device);
                    ReleaseComSafe(enumerator);
                }
            }

            _cachedHeadphonesState = isHeadphones ? 1 : 0;
            return isHeadphones;
        }

        private static bool QueryDeviceIsHeadphones(IMMDevice device, out IntPtr propStorePtr, out object propStoreObj)
        {
            propStorePtr = IntPtr.Zero;
            propStoreObj = null;
            if (device == null) return false;

            int hr = device.OpenPropertyStore(STGM_READ, out propStorePtr);
            if (hr < 0 || propStorePtr == IntPtr.Zero)
            {
                return false;
            }

            propStoreObj = Marshal.GetObjectForIUnknown(propStorePtr);
            IPropertyStore store = propStoreObj as IPropertyStore;
            if (store == null)
            {
                return false;
            }

            PROPERTYKEY key = new PROPERTYKEY();
            key.fmtid = PkeyAudioEndpointFormFactorFmtId;
            key.pid = 0u;

            PROPVARIANT pv = new PROPVARIANT();
            try
            {
                int hrVal = store.GetValue(ref key, out pv);
                if (hrVal < 0) return false;

                if (pv.vt == VT_UI4 || pv.vt == VT_I4)
                {
                    uint formFactor = unchecked((uint)pv.p1.ToInt64());
                    return (formFactor == FormFactorHeadphones || formFactor == FormFactorHeadset);
                }
                return false;
            }
            finally
            {
                try { PropVariantClear(ref pv); } catch { }
            }
        }

        public static void EnsureAudioDeviceNotificationRegistered()
        {
            lock (AudioNotifLock)
            {
                EnsureCoreAudioExitHookLocked();
                if (_audioNotifEnumerator != null && _audioNotifClient != null)
                {
                    return;
                }

                IMMDeviceEnumerator enumerator = null;
                try
                {
                    enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                    var client = new AudioNotificationClient();
                    int hr = enumerator.RegisterEndpointNotificationCallback(client);
                    if (hr >= 0)
                    {
                        _audioNotifEnumerator = enumerator;
                        _audioNotifClient = client;
                        enumerator = null;
                    }
                }
                catch { }
                finally
                {
                    if (enumerator != null)
                    {
                        ReleaseComSafe(enumerator);
                    }
                }
            }
        }

        public static void InvalidateCachedAudioPeakMeter()
        {
            Interlocked.Exchange(ref _peakMeterInvalidated, 1);
            _cachedHeadphonesState = -1;
        }

        public static void ReleaseCachedAudioPeakMeter()
        {
            Interlocked.Exchange(ref _peakMeterInvalidated, 1);
            _cachedHeadphonesState = -1;

            bool taken = false;
            try
            {
                Monitor.TryEnter(PeakMeterLock, 200, ref taken);
                if (taken)
                {
                    ReleaseCachedPeakMeterLocked();
                }
            }
            catch { }
            finally
            {
                if (taken)
                {
                    Monitor.Exit(PeakMeterLock);
                }
            }
        }

        public static float TryGetSystemAudioPeak()
        {
            bool isSta = false;
            try
            {
                isSta = (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA);
            }
            catch
            {
                isSta = true;
            }

            if (isSta)
            {
                return TryGetSystemAudioPeakOneShot();
            }

            lock (PeakMeterLock)
            {
                EnsureCoreAudioExitHookLocked();
                try
                {
                    ulong now = GetTickCount64();
                    bool invalidated = Interlocked.Exchange(ref _peakMeterInvalidated, 0) != 0;
                    if (invalidated || _cachedMmMeter == null || (now - _cachedPeakMeterTick) >= PeakMeterRefreshIntervalMs)
                    {
                        if (!TryAcquireCachedPeakMeterLocked(now))
                        {
                            return -1f;
                        }
                    }

                    float mmPeak;
                    if (!TryReadEffectiveEndpointPeak(_cachedMmMeter, _cachedMmVol, out mmPeak))
                    {
                        // Endpoint may have been unplugged or switched; refresh once
                        if (!TryAcquireCachedPeakMeterLocked(now))
                        {
                            return -1f;
                        }
                        if (!TryReadEffectiveEndpointPeak(_cachedMmMeter, _cachedMmVol, out mmPeak))
                        {
                            ReleaseCachedPeakMeterLocked();
                            return -1f;
                        }
                    }

                    float maxPeak = mmPeak;
                    if (_cachedCommMeter != null)
                    {
                        float commPeak;
                        if (TryReadEffectiveEndpointPeak(_cachedCommMeter, _cachedCommVol, out commPeak))
                        {
                            if (commPeak > maxPeak) maxPeak = commPeak;
                        }
                    }

                    return maxPeak;
                }
                catch
                {
                    ReleaseCachedPeakMeterLocked();
                    return -1f;
                }
            }
        }

        private static bool TryReadEffectiveEndpointPeak(
            IAudioMeterInformation meter,
            IAudioEndpointVolume vol,
            out float peak)
        {
            peak = 0f;
            if (meter == null) return false;

            if (vol != null)
            {
                bool muted = false;
                if (vol.GetMute(out muted) >= 0 && muted)
                {
                    peak = 0f;
                    return true;
                }

                float scalar = 1f;
                if (vol.GetMasterVolumeLevelScalar(out scalar) >= 0 &&
                    !float.IsNaN(scalar) && !float.IsInfinity(scalar) &&
                    scalar < MinAudibleVolumeScalar)
                {
                    peak = 0f;
                    return true;
                }
            }

            float rawPeak = 0f;
            int hrPeak = meter.GetPeakValue(out rawPeak);
            if (hrPeak < 0 || float.IsNaN(rawPeak) || float.IsInfinity(rawPeak))
            {
                return false;
            }
            if (rawPeak < 0f) rawPeak = 0f;
            if (rawPeak > 1f) rawPeak = 1f;
            peak = rawPeak;
            return true;
        }

        private static float TryGetSystemAudioPeakOneShot()
        {
            lock (PeakMeterLock)
            {
                IMMDeviceEnumerator enumerator = null;
                IMMDevice mmDevice = null;
                object mmMeterRaw = null;
                object mmVolRaw = null;
                IMMDevice commDevice = null;
                object commMeterRaw = null;
                object commVolRaw = null;
                try
                {
                    enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                    if (!TryGetRenderDeviceForRole(enumerator, ERoleMultimedia, out mmDevice))
                    {
                        if (!TryGetRenderDeviceForRole(enumerator, ERoleConsole, out mmDevice))
                        {
                            return -1f;
                        }
                    }

                    IAudioMeterInformation mmMeter;
                    IAudioEndpointVolume mmVol;
                    if (!TryActivateMeterAndVolume(mmDevice, out mmMeterRaw, out mmMeter, out mmVolRaw, out mmVol))
                    {
                        return -1f;
                    }

                    float mmPeak;
                    if (!TryReadEffectiveEndpointPeak(mmMeter, mmVol, out mmPeak))
                    {
                        return -1f;
                    }

                    float maxPeak = mmPeak;
                    string mmId = SafeGetDeviceId(mmDevice);
                    if (TryGetRenderDeviceForRole(enumerator, ERoleCommunications, out commDevice))
                    {
                        string commId = SafeGetDeviceId(commDevice);
                        if (!string.IsNullOrEmpty(commId) &&
                            !string.Equals(commId, mmId, StringComparison.OrdinalIgnoreCase))
                        {
                            IAudioMeterInformation commMeter;
                            IAudioEndpointVolume commVol;
                            if (TryActivateMeterAndVolume(commDevice, out commMeterRaw, out commMeter, out commVolRaw, out commVol))
                            {
                                float commPeak;
                                if (TryReadEffectiveEndpointPeak(commMeter, commVol, out commPeak) && commPeak > maxPeak)
                                {
                                    maxPeak = commPeak;
                                }
                            }
                        }
                    }

                    return maxPeak;
                }
                catch
                {
                    return -1f;
                }
                finally
                {
                    ReleaseComSafe(commVolRaw);
                    ReleaseComSafe(commMeterRaw);
                    ReleaseComSafe(commDevice);
                    ReleaseComSafe(mmVolRaw);
                    ReleaseComSafe(mmMeterRaw);
                    ReleaseComSafe(mmDevice);
                    ReleaseComSafe(enumerator);
                }
            }
        }

        private static bool TryAcquireCachedPeakMeterLocked(ulong nowTick)
        {
            ReleaseCachedPeakMeterLocked();

            IMMDeviceEnumerator enumerator = null;
            IMMDevice mmDevice = null;
            object mmMeterRaw = null;
            object mmVolRaw = null;
            IMMDevice commDevice = null;
            object commMeterRaw = null;
            object commVolRaw = null;

            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                if (!TryGetRenderDeviceForRole(enumerator, ERoleMultimedia, out mmDevice))
                {
                    if (!TryGetRenderDeviceForRole(enumerator, ERoleConsole, out mmDevice))
                    {
                        return false;
                    }
                }

                IAudioMeterInformation mmMeter;
                IAudioEndpointVolume mmVol;
                if (!TryActivateMeterAndVolume(mmDevice, out mmMeterRaw, out mmMeter, out mmVolRaw, out mmVol))
                {
                    return false;
                }

                // Refresh cached headphones state from the newly acquired default render device
                IntPtr propPtr = IntPtr.Zero;
                object propObj = null;
                try
                {
                    bool hp = QueryDeviceIsHeadphones(mmDevice, out propPtr, out propObj);
                    _cachedHeadphonesState = hp ? 1 : 0;
                }
                catch { }
                finally
                {
                    ReleaseComSafe(propObj);
                    if (propPtr != IntPtr.Zero)
                    {
                        try { Marshal.Release(propPtr); } catch { }
                    }
                }

                // Also attach Communications render endpoint if distinct (e.g. Bluetooth HFP / Discord / Zoom)
                IAudioMeterInformation commMeter = null;
                IAudioEndpointVolume commVol = null;
                string mmId = SafeGetDeviceId(mmDevice);
                if (TryGetRenderDeviceForRole(enumerator, ERoleCommunications, out commDevice))
                {
                    string commId = SafeGetDeviceId(commDevice);
                    if (!string.IsNullOrEmpty(commId) &&
                        !string.Equals(commId, mmId, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!TryActivateMeterAndVolume(commDevice, out commMeterRaw, out commMeter, out commVolRaw, out commVol))
                        {
                            ReleaseComSafe(commVolRaw); commVolRaw = null;
                            ReleaseComSafe(commMeterRaw); commMeterRaw = null;
                            ReleaseComSafe(commDevice); commDevice = null;
                            commMeter = null;
                            commVol = null;
                        }
                    }
                    else
                    {
                        ReleaseComSafe(commDevice);
                        commDevice = null;
                    }
                }

                _cachedPeakEnumerator = enumerator; enumerator = null;
                _cachedMmDevice = mmDevice; mmDevice = null;
                _cachedMmMeterRaw = mmMeterRaw; mmMeterRaw = null;
                _cachedMmMeter = mmMeter;
                _cachedMmVolRaw = mmVolRaw; mmVolRaw = null;
                _cachedMmVol = mmVol;
                _cachedCommDevice = commDevice; commDevice = null;
                _cachedCommMeterRaw = commMeterRaw; commMeterRaw = null;
                _cachedCommMeter = commMeter;
                _cachedCommVolRaw = commVolRaw; commVolRaw = null;
                _cachedCommVol = commVol;
                _cachedPeakMeterTick = nowTick;
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                ReleaseComSafe(commVolRaw);
                ReleaseComSafe(commMeterRaw);
                ReleaseComSafe(commDevice);
                ReleaseComSafe(mmVolRaw);
                ReleaseComSafe(mmMeterRaw);
                ReleaseComSafe(mmDevice);
                ReleaseComSafe(enumerator);
            }
        }

        private static bool TryActivateMeterAndVolume(
            IMMDevice device,
            out object meterRaw,
            out IAudioMeterInformation meter,
            out object volRaw,
            out IAudioEndpointVolume vol)
        {
            meterRaw = null;
            meter = null;
            volRaw = null;
            vol = null;
            if (device == null) return false;

            Guid meterIid = IidAudioMeterInformation;
            int hrMeter = device.Activate(ref meterIid, ClsCtxAll, IntPtr.Zero, out meterRaw);
            if (hrMeter < 0 || meterRaw == null)
            {
                ReleaseComSafe(meterRaw);
                meterRaw = null;
                return false;
            }

            meter = meterRaw as IAudioMeterInformation;
            if (meter == null)
            {
                ReleaseComSafe(meterRaw);
                meterRaw = null;
                return false;
            }

            Guid volIid = IidAudioEndpointVolume;
            int hrVol = device.Activate(ref volIid, ClsCtxAll, IntPtr.Zero, out volRaw);
            if (hrVol >= 0 && volRaw != null)
            {
                vol = volRaw as IAudioEndpointVolume;
                if (vol == null)
                {
                    ReleaseComSafe(volRaw);
                    volRaw = null;
                }
            }
            else
            {
                ReleaseComSafe(volRaw);
                volRaw = null;
            }

            return true;
        }

        private static bool TryGetRenderDeviceForRole(IMMDeviceEnumerator enumerator, int role, out IMMDevice device)
        {
            device = null;
            if (enumerator == null) return false;
            int hr = enumerator.GetDefaultAudioEndpoint(EDataFlowRender, role, out device);
            if (hr < 0 || device == null)
            {
                ReleaseComSafe(device);
                device = null;
                return false;
            }
            return true;
        }

        private static string SafeGetDeviceId(IMMDevice device)
        {
            if (device == null) return string.Empty;
            try
            {
                string id;
                if (device.GetId(out id) >= 0 && !string.IsNullOrEmpty(id))
                {
                    return id;
                }
            }
            catch { }
            return string.Empty;
        }

        private static void ReleaseCachedPeakMeterLocked()
        {
            object commVolRaw = _cachedCommVolRaw;
            object commMeterRaw = _cachedCommMeterRaw;
            IMMDevice commDevice = _cachedCommDevice;
            object mmVolRaw = _cachedMmVolRaw;
            object mmMeterRaw = _cachedMmMeterRaw;
            IMMDevice mmDevice = _cachedMmDevice;
            IMMDeviceEnumerator enumerator = _cachedPeakEnumerator;

            _cachedCommVol = null;
            _cachedCommVolRaw = null;
            _cachedCommMeter = null;
            _cachedCommMeterRaw = null;
            _cachedCommDevice = null;
            _cachedMmVol = null;
            _cachedMmVolRaw = null;
            _cachedMmMeter = null;
            _cachedMmMeterRaw = null;
            _cachedMmDevice = null;
            _cachedPeakEnumerator = null;
            _cachedPeakMeterTick = 0UL;

            ReleaseComSafe(commVolRaw);
            ReleaseComSafe(commMeterRaw);
            ReleaseComSafe(commDevice);
            ReleaseComSafe(mmVolRaw);
            ReleaseComSafe(mmMeterRaw);
            ReleaseComSafe(mmDevice);
            ReleaseComSafe(enumerator);
        }

        private static void EnsureCoreAudioExitHookLocked()
        {
            if (_coreAudioExitHooked) return;
            _coreAudioExitHooked = true;
            try
            {
                AppDomain.CurrentDomain.ProcessExit += OnCoreAudioProcessExit;
            }
            catch { }
        }

        private static void OnCoreAudioProcessExit(object sender, EventArgs e)
        {
            // Never block indefinitely on process exit (bounded 150ms TryEnter)
            bool peakTaken = false;
            try
            {
                Monitor.TryEnter(PeakMeterLock, 150, ref peakTaken);
                if (peakTaken)
                {
                    ReleaseCachedPeakMeterLocked();
                }
            }
            catch { }
            finally
            {
                if (peakTaken) Monitor.Exit(PeakMeterLock);
            }

            bool notifTaken = false;
            try
            {
                Monitor.TryEnter(AudioNotifLock, 150, ref notifTaken);
                if (notifTaken)
                {
                    IMMDeviceEnumerator notifEnum = _audioNotifEnumerator;
                    AudioNotificationClient notifClient = _audioNotifClient;
                    _audioNotifEnumerator = null;
                    _audioNotifClient = null;
                    if (notifEnum != null && notifClient != null)
                    {
                        try { notifEnum.UnregisterEndpointNotificationCallback(notifClient); } catch { }
                    }
                    ReleaseComSafe(notifEnum);
                }
            }
            catch { }
            finally
            {
                if (notifTaken) Monitor.Exit(AudioNotifLock);
            }
        }

        private static bool TryGetDefaultRenderDevice(out IMMDeviceEnumerator enumerator, out IMMDevice device)
        {
            enumerator = null;
            device = null;

            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            int hr = enumerator.GetDefaultAudioEndpoint(EDataFlowRender, ERoleMultimedia, out device);
            if (hr < 0 || device == null)
            {
                ReleaseComSafe(device);
                device = null;
                hr = enumerator.GetDefaultAudioEndpoint(EDataFlowRender, ERoleConsole, out device);
            }

            if (hr < 0 || device == null)
            {
                ReleaseComSafe(device);
                device = null;
                ReleaseComSafe(enumerator);
                enumerator = null;
                return false;
            }

            return true;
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
                catch { }
            }
        }
    }
}
