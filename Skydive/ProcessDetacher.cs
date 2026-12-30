using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace DeskDiveTray
{
    internal static class ProcessDetacher
    {
        public const string DetachedArgFlag = "--detached";
        public const string ForceDetachArgFlag = "--force-detach";
        public const string NoDetachArgFlag = "--no-detach";
        public const string NoDetachEnvVar = "DESKDIVE_NO_DETACH";

        private const uint TH32CS_SNAPPROCESS = 0x00000002u;
        private const int MaxAncestorDepth = 6;
        private const int ComRelaunchTimeoutMs = 5000;
        private const int JobObjectExtendedLimitInformation = 9;
        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000u;

        private const uint DETACHED_PROCESS = 0x00000008u;
        private const uint CREATE_NEW_PROCESS_GROUP = 0x00000200u;
        private const uint CREATE_BREAKAWAY_FROM_JOB = 0x01000000u;
        private const uint BreakawayCreationFlags = CREATE_BREAKAWAY_FROM_JOB | CREATE_NEW_PROCESS_GROUP | DETACHED_PROCESS;

        private const int SWC_DESKTOP = 0x08;
        private const int SWFO_NEEDDISPATCH = 0x01;
        private const uint SVGIO_BACKGROUND = 0x00000000u;

        private const int TASK_ACTION_EXEC = 0;
        private const int TASK_CREATE_OR_UPDATE = 6;
        private const int TASK_LOGON_INTERACTIVE_TOKEN = 3;
        private const int TASK_RUNLEVEL_LUA = 0;
        private const int TASK_INSTANCES_PARALLEL = 0;

        private const string AutoStartRegKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AutoStartValueName = "SkydiveDeskDive";

        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);
        private static readonly Guid CLSID_ShellWindows = new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
        private static readonly Guid SID_STopLevelBrowser = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
        private static readonly Guid IID_IShellBrowser = new Guid("000214E2-0000-0000-C000-000000000046");
        private static readonly Guid IID_IDispatch = new Guid("00020400-0000-0000-C000-000000000046");

        private static readonly HashSet<string> ExactHostProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "antigravity",
            "language_server",
            "python",
            "pythonw",
            "node",
            "code",
            "code - insiders",
            "cursor",
            "windsurf",
            "t3 code",
            "t3code",
            "claude",
            "codex",
            "zed",
            "powershell",
            "pwsh",
            "cmd",
            "windowsterminal",
            "wt",
            "conhost"
        };

        private static readonly int ProcessEntrySize = Marshal.SizeOf(typeof(PROCESSENTRY32W));
        private static readonly int OffsetProcessId = Marshal.OffsetOf(typeof(PROCESSENTRY32W), "th32ProcessID").ToInt32();
        private static readonly int OffsetParentProcessId = Marshal.OffsetOf(typeof(PROCESSENTRY32W), "th32ParentProcessID").ToInt32();
        private static readonly int OffsetExeFile = Marshal.OffsetOf(typeof(PROCESSENTRY32W), "szExeFile").ToInt32();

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

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFOW
        {
            public uint cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public uint dwX;
            public uint dwY;
            public uint dwXSize;
            public uint dwYSize;
            public uint dwXCountChars;
            public uint dwYCountChars;
            public uint dwFillAttribute;
            public uint dwFlags;
            public ushort wShowWindow;
            public ushort cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public uint dwProcessId;
            public uint dwThreadId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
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
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [ComImport]
        [Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85")]
        [InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface IShellWindows
        {
            int Count { get; }

            [return: MarshalAs(UnmanagedType.IDispatch)]
            object Item([In, MarshalAs(UnmanagedType.Struct)] object index);

            [return: MarshalAs(UnmanagedType.IUnknown)]
            object _NewEnum();

            void Register(
                [In, MarshalAs(UnmanagedType.IDispatch)] object pid,
                int hwnd,
                int swClass,
                out int plCookie);

            void RegisterPending(
                int lThreadId,
                [In, MarshalAs(UnmanagedType.Struct)] ref object pvarloc,
                [In, MarshalAs(UnmanagedType.Struct)] ref object pvarlocRoot,
                int swClass,
                out int plCookie);

            void Revoke(int lCookie);

            void OnNavigate(
                int lCookie,
                [In, MarshalAs(UnmanagedType.Struct)] ref object pvarloc);

            void OnActivated(
                int lCookie,
                [In, MarshalAs(UnmanagedType.VariantBool)] bool fActive);

            [return: MarshalAs(UnmanagedType.IDispatch)]
            object FindWindowSW(
                [In, MarshalAs(UnmanagedType.Struct)] ref object pvarloc,
                [In, MarshalAs(UnmanagedType.Struct)] ref object pvarlocRoot,
                int swClass,
                out int pHWND,
                int swfwOptions);

            void OnCreated(
                int lCookie,
                [In, MarshalAs(UnmanagedType.IUnknown)] object punk);

            void ProcessAttachDetach(
                [In, MarshalAs(UnmanagedType.VariantBool)] bool fAttach);
        }

        [ComImport]
        [Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IComServiceProvider
        {
            [PreserveSig]
            int QueryService(
                ref Guid guidService,
                ref Guid riid,
                [MarshalAs(UnmanagedType.Interface)] out object ppvObject);
        }

        [ComImport]
        [Guid("000214E2-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellBrowser
        {
            [PreserveSig] int GetWindow(out IntPtr phwnd);
            [PreserveSig] int ContextSensitiveHelp(int fEnterMode);
            [PreserveSig] int InsertMenusSB(IntPtr hmenuShared, IntPtr lpMenuWidths);
            [PreserveSig] int SetMenuSB(IntPtr hmenuShared, IntPtr holemenuRes, IntPtr hwndActiveObject);
            [PreserveSig] int RemoveMenusSB(IntPtr hmenuShared);
            [PreserveSig] int SetStatusTextSB([MarshalAs(UnmanagedType.LPWStr)] string pszStatusText);
            [PreserveSig] int EnableModelessSB(int fEnable);
            [PreserveSig] int TranslateAcceleratorSB(IntPtr pmsg, ushort wID);
            [PreserveSig] int BrowseObject(IntPtr pidl, uint wFlags);
            [PreserveSig] int GetViewStateStream(uint grfMode, out IntPtr ppStrm);
            [PreserveSig] int GetControlWindow(uint id, out IntPtr phwnd);
            [PreserveSig] int SendControlMsg(uint id, uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr pret);
            [PreserveSig] int QueryActiveShellView(out IShellView ppshv);
        }

        [ComImport]
        [Guid("000214E3-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellView
        {
            [PreserveSig] int GetWindow(out IntPtr phwnd);
            [PreserveSig] int ContextSensitiveHelp(int fEnterMode);
            [PreserveSig] int TranslateAccelerator(IntPtr pmsg);
            [PreserveSig] int EnableModeless(int fEnable);
            [PreserveSig] int UIActivate(uint uState);
            [PreserveSig] int Refresh();
            [PreserveSig] int CreateViewWindow(IntPtr psvPrevious, IntPtr pfs, IShellBrowser psb, IntPtr prcView, out IntPtr phWnd);
            [PreserveSig] int DestroyViewWindow();
            [PreserveSig] int GetCurrentInfo(IntPtr pfs);
            [PreserveSig] int AddPropertySheetPages(uint dwReserved, IntPtr pfn, IntPtr lparam);
            [PreserveSig] int SaveViewState();
            [PreserveSig] int SelectItem(IntPtr pidlItem, uint uFlags);
            [PreserveSig] int GetItemObject(uint uItem, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "Process32FirstW", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32FirstW(IntPtr hSnapshot, IntPtr lppe);

        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "Process32NextW", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32NextW(IntPtr hSnapshot, IntPtr lppe);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsProcessInJob(
            IntPtr processHandle,
            IntPtr jobHandle,
            [MarshalAs(UnmanagedType.Bool)] out bool result);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryInformationJobObject(
            IntPtr hJob,
            int jobObjectInfoClass,
            out JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo,
            uint cbJobObjectInfoLength,
            IntPtr lpReturnLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateProcessW", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcessW(
            string lpApplicationName,
            StringBuilder lpCommandLine,
            IntPtr lpProcessAttributes,
            IntPtr lpThreadAttributes,
            [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
            uint dwCreationFlags,
            IntPtr lpEnvironment,
            string lpCurrentDirectory,
            ref STARTUPINFOW lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        public static bool IsLaunchedUnderHostIdeOrTerminal(out string ancestorChain)
        {
            bool hasExitedParent;
            return IsLaunchedUnderHostIdeOrTerminalInternal(out ancestorChain, out hasExitedParent);
        }

        private static bool IsLaunchedUnderHostIdeOrTerminalInternal(out string ancestorChain, out bool hasExitedParent)
        {
            ancestorChain = string.Empty;
            hasExitedParent = false;
            IntPtr snapshot = IntPtr.Zero;
            IntPtr entryBuf = IntPtr.Zero;
            try
            {
                snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0u);
                if (snapshot == IntPtr.Zero || snapshot == INVALID_HANDLE_VALUE)
                {
                    ancestorChain = "snapshot_failed:" + Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture);
                    return false;
                }

                entryBuf = Marshal.AllocHGlobal(ProcessEntrySize);
                Marshal.WriteInt32(entryBuf, 0, ProcessEntrySize);

                Dictionary<uint, uint> parentMap = new Dictionary<uint, uint>(512);
                if (Process32FirstW(snapshot, entryBuf))
                {
                    do
                    {
                        uint pid = unchecked((uint)Marshal.ReadInt32(entryBuf, OffsetProcessId));
                        uint ppid = unchecked((uint)Marshal.ReadInt32(entryBuf, OffsetParentProcessId));
                        parentMap[pid] = ppid;
                    }
                    while (Process32NextW(snapshot, entryBuf));
                }

                uint currentPid = GetCurrentProcessId();
                List<uint> lineagePids = new List<uint>(MaxAncestorDepth + 1);
                HashSet<uint> neededPids = new HashSet<uint>();
                bool hasCycle = false;
                uint cyclePid = 0u;
                uint exitedPid = 0u;

                lineagePids.Add(currentPid);
                neededPids.Add(currentPid);

                uint nextPid;
                if (parentMap.TryGetValue(currentPid, out nextPid))
                {
                    for (int depth = 0; depth < MaxAncestorDepth && nextPid != 0u; depth++)
                    {
                        if (!neededPids.Add(nextPid))
                        {
                            hasCycle = true;
                            cyclePid = nextPid;
                            break;
                        }

                        uint parentOfNext;
                        if (!parentMap.TryGetValue(nextPid, out parentOfNext))
                        {
                            hasExitedParent = true;
                            exitedPid = nextPid;
                            neededPids.Remove(nextPid);
                            break;
                        }

                        lineagePids.Add(nextPid);
                        if (parentOfNext == nextPid)
                        {
                            break;
                        }
                        nextPid = parentOfNext;
                    }
                }

                Dictionary<uint, string> nameMap = new Dictionary<uint, string>(lineagePids.Count);
                Marshal.WriteInt32(entryBuf, 0, ProcessEntrySize);
                if (Process32FirstW(snapshot, entryBuf))
                {
                    IntPtr exePtr = new IntPtr(entryBuf.ToInt64() + OffsetExeFile);
                    do
                    {
                        uint pid = unchecked((uint)Marshal.ReadInt32(entryBuf, OffsetProcessId));
                        if (neededPids.Contains(pid))
                        {
                            string exe = Marshal.PtrToStringUni(exePtr) ?? string.Empty;
                            nameMap[pid] = StripExeExtension(exe);
                            if (nameMap.Count >= neededPids.Count)
                            {
                                break;
                            }
                        }
                    }
                    while (Process32NextW(snapshot, entryBuf));
                }

                StringBuilder chain = new StringBuilder(192);
                bool detectedHost = false;
                for (int i = 0; i < lineagePids.Count; i++)
                {
                    uint pid = lineagePids[i];
                    string cleanName;
                    if (!nameMap.TryGetValue(pid, out cleanName) || string.IsNullOrEmpty(cleanName))
                    {
                        cleanName = (i == 0) ? "self" : "unknown";
                    }

                    if (i > 0)
                    {
                        chain.Append(" <- ");
                        if (!detectedHost && IsHostIdeOrTerminalName(cleanName))
                        {
                            detectedHost = true;
                        }
                    }

                    chain.Append(cleanName);
                    chain.Append("(");
                    chain.Append(pid.ToString(CultureInfo.InvariantCulture));
                    chain.Append(")");
                }

                if (hasCycle)
                {
                    chain.Append(" <- <cycle:");
                    chain.Append(cyclePid.ToString(CultureInfo.InvariantCulture));
                    chain.Append(">");
                }
                else if (hasExitedParent)
                {
                    chain.Append(" <- <exited:");
                    chain.Append(exitedPid.ToString(CultureInfo.InvariantCulture));
                    chain.Append(">");
                }

                ancestorChain = chain.ToString();
                return detectedHost;
            }
            catch (Exception ex)
            {
                ancestorChain = "error:" + ex.GetType().Name;
                return false;
            }
            finally
            {
                if (entryBuf != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(entryBuf);
                }
                if (snapshot != IntPtr.Zero && snapshot != INVALID_HANDLE_VALUE)
                {
                    CloseHandle(snapshot);
                }
            }
        }

        public static bool IsCurrentProcessInJobObject()
        {
            try
            {
                bool inJob;
                if (IsProcessInJob(GetCurrentProcess(), IntPtr.Zero, out inJob))
                {
                    return inJob;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        public static bool TryRelaunchDetachedViaExplorer(
            string exePath,
            string workDir,
            string extraArgs,
            out string methodUsed,
            out string detail)
        {
            methodUsed = string.Empty;
            detail = string.Empty;

            if (string.IsNullOrWhiteSpace(exePath))
            {
                detail = "exePath_empty";
                return false;
            }

            string normalizedExe;
            try
            {
                normalizedExe = Path.GetFullPath(exePath.Trim().Trim('"'));
            }
            catch (Exception ex)
            {
                detail = "exePath_invalid:" + ex.Message;
                return false;
            }

            if (!File.Exists(normalizedExe))
            {
                detail = "exePath_missing:" + normalizedExe;
                return false;
            }

            string normalizedWorkDir;
            try
            {
                normalizedWorkDir = string.IsNullOrWhiteSpace(workDir)
                    ? (Path.GetDirectoryName(normalizedExe) ?? Environment.CurrentDirectory)
                    : Path.GetFullPath(workDir.Trim().Trim('"'));
            }
            catch
            {
                normalizedWorkDir = Path.GetDirectoryName(normalizedExe) ?? Environment.CurrentDirectory;
            }

            string effectiveArgs = BuildEffectiveArgsForTarget(normalizedExe, extraArgs);

            string m1Detail;
            if (TryLaunchViaDesktopExplorerCom(normalizedExe, normalizedWorkDir, effectiveArgs, out m1Detail))
            {
                methodUsed = "explorer_com_shellexecute";
                detail = m1Detail;
                return true;
            }

            string m2Detail;
            if (TryLaunchViaTaskSchedulerCom(normalizedExe, normalizedWorkDir, effectiveArgs, out m2Detail))
            {
                methodUsed = "task_scheduler_com";
                detail = m2Detail + "; explorer_fallback=" + m1Detail;
                return true;
            }

            string m3Detail;
            if (TryLaunchViaBreakawayCreateProcess(normalizedExe, normalizedWorkDir, effectiveArgs, out m3Detail))
            {
                methodUsed = "createprocess_breakaway";
                detail = m3Detail + "; explorer_fallback=" + m1Detail + "; tasksched_fallback=" + m2Detail;
                return true;
            }

            detail = "explorer=" + m1Detail + "; tasksched=" + m2Detail + "; breakaway=" + m3Detail;
            return false;
        }

        public static bool EnsureDetachedOnStartup(string[] args, out string diagnostic)
        {
            diagnostic = string.Empty;

            string envNoDetach = Environment.GetEnvironmentVariable(NoDetachEnvVar);
            if (!string.IsNullOrWhiteSpace(envNoDetach))
            {
                string trimmedEnv = envNoDetach.Trim();
                if (string.Equals(trimmedEnv, "1", StringComparison.Ordinal) ||
                    string.Equals(trimmedEnv, "true", StringComparison.OrdinalIgnoreCase))
                {
                    diagnostic = "skip:env:" + NoDetachEnvVar + "=" + trimmedEnv;
                    return false;
                }
            }

            bool forceDetach = false;
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string a = args[i];
                    if (string.IsNullOrWhiteSpace(a))
                    {
                        continue;
                    }
                    string trimmedArg = a.Trim();
                    if (ShouldSkipDetachForArg(trimmedArg))
                    {
                        diagnostic = "skip:arg:" + trimmedArg;
                        return false;
                    }
                    if (string.Equals(trimmedArg, ForceDetachArgFlag, StringComparison.OrdinalIgnoreCase))
                    {
                        forceDetach = true;
                    }
                }
            }

            string ancestorChain;
            bool hasExitedParent;
            bool underHost = IsLaunchedUnderHostIdeOrTerminalInternal(out ancestorChain, out hasExitedParent);
            bool inJob = IsCurrentProcessInJobObject();
            bool killOnCloseOrphanJob = false;
            if (!forceDetach && !underHost && hasExitedParent && inJob)
            {
                killOnCloseOrphanJob = IsCurrentProcessInKillOnCloseJobObject();
            }

            if (!forceDetach && !underHost && !killOnCloseOrphanJob)
            {
                diagnostic = "skip:direct_launch in_job=" + (inJob ? "1" : "0") + " exited_parent=" + (hasExitedParent ? "1" : "0") + " chain=" + ancestorChain;
                return false;
            }

            string detachReason = forceDetach
                ? "force_detach"
                : (underHost ? "host_ide" : "exited_parent_kill_on_close_job");

            string exePath = ResolveCurrentExecutablePath();
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                diagnostic = "skip:exe_unresolved reason=" + detachReason + " in_job=" + (inJob ? "1" : "0") + " chain=" + ancestorChain;
                return false;
            }

            string workDir = Path.GetDirectoryName(exePath) ?? Environment.CurrentDirectory;
            string relaunchArgs = BuildRelaunchArguments(args);

            string methodUsed;
            string detail;
            bool launched = TryRelaunchDetachedViaExplorer(exePath, workDir, relaunchArgs, out methodUsed, out detail);
            if (launched)
            {
                diagnostic = "detached:ok reason=" + detachReason + " method=" + methodUsed + " in_job=" + (inJob ? "1" : "0") + " detail=" + detail + " chain=" + ancestorChain;
                SafeLog("PROCESS_DETACH_RELAUNCH " + diagnostic);
                return true;
            }

            diagnostic = "detached:failed reason=" + detachReason + " in_job=" + (inJob ? "1" : "0") + " detail=" + detail + " chain=" + ancestorChain;
            SafeLog("PROCESS_DETACH_FALLBACK_INPLACE " + diagnostic);
            return false;
        }

        public static bool IsWindowsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutoStartRegKeyPath, false))
                {
                    if (key == null)
                    {
                        return false;
                    }
                    object val = key.GetValue(AutoStartValueName, null);
                    string strVal = val as string;
                    return !string.IsNullOrWhiteSpace(strVal);
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool SetWindowsAutoStart(bool enable, string exePathOrNull, out string error)
        {
            error = string.Empty;
            try
            {
                if (enable)
                {
                    string targetExe = string.IsNullOrWhiteSpace(exePathOrNull)
                        ? ResolveCurrentExecutablePath()
                        : exePathOrNull.Trim().Trim('"');

                    if (string.IsNullOrWhiteSpace(targetExe))
                    {
                        error = "Executable path could not be resolved.";
                        return false;
                    }

                    if (targetExe.IndexOf('\0') >= 0 || targetExe.IndexOf('\r') >= 0 || targetExe.IndexOf('\n') >= 0)
                    {
                        error = "Executable path contains invalid control characters.";
                        return false;
                    }

                    targetExe = Path.GetFullPath(targetExe);
                    if (targetExe.StartsWith("\\\\", StringComparison.Ordinal))
                    {
                        error = "UNC executable paths are not allowed for Windows auto-start.";
                        return false;
                    }

                    if (!string.Equals(Path.GetExtension(targetExe), ".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        error = "Windows auto-start target must be an .exe file.";
                        return false;
                    }

                    if (!File.Exists(targetExe))
                    {
                        error = "Windows auto-start executable does not exist.";
                        return false;
                    }

                    if (SecurityPolicy.IsReparsePointPath(targetExe) || SecurityPolicy.HasReparsePointInHierarchy(targetExe))
                    {
                        error = "Reparse points are not allowed in Windows auto-start executable path.";
                        return false;
                    }

                    string commandValue = "\"" + targetExe + "\" " + DetachedArgFlag;

                    using (RegistryKey key = Registry.CurrentUser.CreateSubKey(AutoStartRegKeyPath))
                    {
                        if (key == null)
                        {
                            error = "Failed to open HKCU Run registry key.";
                            return false;
                        }
                        key.SetValue(AutoStartValueName, commandValue, RegistryValueKind.String);
                    }
                    return true;
                }
                else
                {
                    using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutoStartRegKeyPath, true))
                    {
                        if (key != null)
                        {
                            key.DeleteValue(AutoStartValueName, false);
                        }
                    }
                    return true;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static bool TryLaunchViaDesktopExplorerCom(
            string exePath,
            string workDir,
            string args,
            out string detail)
        {
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                return TryLaunchViaDesktopExplorerComSta(exePath, workDir, args, out detail);
            }

            bool result = false;
            string threadDetail = "sta_timeout";
            Thread staThread = new Thread(delegate()
            {
                string localDetail;
                result = TryLaunchViaDesktopExplorerComSta(exePath, workDir, args, out localDetail);
                threadDetail = localDetail;
            });
            staThread.IsBackground = true;
            staThread.SetApartmentState(ApartmentState.STA);
            staThread.Start();

            if (!staThread.Join(ComRelaunchTimeoutMs))
            {
                detail = "sta_timeout";
                return false;
            }

            detail = threadDetail;
            return result;
        }

        private static bool TryLaunchViaDesktopExplorerComSta(
            string exePath,
            string workDir,
            string args,
            out string detail)
        {
            detail = string.Empty;
            object shellWindowsObj = null;
            object desktopDisp = null;
            object shellBrowserObj = null;
            IShellView shellView = null;
            object folderViewObj = null;
            object shellDispatch = null;

            try
            {
                Type shellWindowsType = Type.GetTypeFromCLSID(CLSID_ShellWindows);
                if (shellWindowsType == null)
                {
                    detail = "clsid_shellwindows_null";
                    return false;
                }

                shellWindowsObj = Activator.CreateInstance(shellWindowsType);
                IShellWindows shellWindows = shellWindowsObj as IShellWindows;
                if (shellWindows == null)
                {
                    detail = "qi_ishellwindows_null";
                    return false;
                }

                object vtEmpty1 = null;
                object vtEmpty2 = null;
                int desktopHwnd;
                desktopDisp = shellWindows.FindWindowSW(
                    ref vtEmpty1,
                    ref vtEmpty2,
                    SWC_DESKTOP,
                    out desktopHwnd,
                    SWFO_NEEDDISPATCH);

                if (desktopDisp == null)
                {
                    detail = "desktop_window_not_found";
                    return false;
                }

                IComServiceProvider serviceProvider = desktopDisp as IComServiceProvider;
                if (serviceProvider == null)
                {
                    detail = "qi_iserviceprovider_null";
                    return false;
                }

                Guid sidTopLevel = SID_STopLevelBrowser;
                Guid iidBrowser = IID_IShellBrowser;
                int hr = serviceProvider.QueryService(ref sidTopLevel, ref iidBrowser, out shellBrowserObj);
                if (hr < 0 || shellBrowserObj == null)
                {
                    detail = "queryservice_browser_hr=0x" + hr.ToString("X8", CultureInfo.InvariantCulture);
                    return false;
                }

                IShellBrowser shellBrowser = shellBrowserObj as IShellBrowser;
                if (shellBrowser == null)
                {
                    detail = "qi_ishellbrowser_null";
                    return false;
                }

                hr = shellBrowser.QueryActiveShellView(out shellView);
                if (hr < 0 || shellView == null)
                {
                    detail = "queryactiveshellview_hr=0x" + hr.ToString("X8", CultureInfo.InvariantCulture);
                    return false;
                }

                Guid iidDispatch = IID_IDispatch;
                hr = shellView.GetItemObject(SVGIO_BACKGROUND, ref iidDispatch, out folderViewObj);
                if (hr < 0 || folderViewObj == null)
                {
                    detail = "getitemobject_hr=0x" + hr.ToString("X8", CultureInfo.InvariantCulture);
                    return false;
                }

                shellDispatch = folderViewObj.GetType().InvokeMember(
                    "Application",
                    BindingFlags.GetProperty,
                    null,
                    folderViewObj,
                    null);

                if (shellDispatch == null)
                {
                    detail = "folderview_application_null";
                    return false;
                }

                shellDispatch.GetType().InvokeMember(
                    "ShellExecute",
                    BindingFlags.InvokeMethod,
                    null,
                    shellDispatch,
                    new object[] { exePath, args ?? string.Empty, workDir, "open", 1 });

                detail = "desktop_hwnd=0x" + desktopHwnd.ToString("X", CultureInfo.InvariantCulture);
                return true;
            }
            catch (Exception ex)
            {
                Exception inner = (ex is TargetInvocationException && ex.InnerException != null) ? ex.InnerException : ex;
                detail = inner.GetType().Name + ":" + inner.Message;
                return false;
            }
            finally
            {
                SafeReleaseComObject(shellDispatch);
                SafeReleaseComObject(folderViewObj);
                SafeReleaseComObject(shellView);
                SafeReleaseComObject(shellBrowserObj);
                SafeReleaseComObject(desktopDisp);
                SafeReleaseComObject(shellWindowsObj);
            }
        }

        private static bool TryLaunchViaTaskSchedulerCom(
            string exePath,
            string workDir,
            string args,
            out string detail)
        {
            detail = string.Empty;
            object service = null;
            object rootFolder = null;
            object taskDef = null;
            object regInfo = null;
            object principal = null;
            object settings = null;
            object actions = null;
            object execAction = null;
            object registeredTask = null;
            object runningTask = null;
            string taskName = "Skydive_Detach_" + Guid.NewGuid().ToString("N").Substring(0, 12);
            bool registered = false;

            try
            {
                Type schedType = Type.GetTypeFromProgID("Schedule.Service");
                if (schedType == null)
                {
                    detail = "progid_schedule_service_null";
                    return false;
                }

                service = Activator.CreateInstance(schedType);
                if (service == null)
                {
                    detail = "schedule_service_create_null";
                    return false;
                }

                schedType.InvokeMember(
                    "Connect",
                    BindingFlags.InvokeMethod,
                    null,
                    service,
                    new object[] { Type.Missing, Type.Missing, Type.Missing, Type.Missing });

                rootFolder = service.GetType().InvokeMember(
                    "GetFolder",
                    BindingFlags.InvokeMethod,
                    null,
                    service,
                    new object[] { "\\" });

                taskDef = service.GetType().InvokeMember(
                    "NewTask",
                    BindingFlags.InvokeMethod,
                    null,
                    service,
                    new object[] { 0 });

                regInfo = GetComProperty(taskDef, "RegistrationInfo");
                SetComProperty(regInfo, "Description", "Skydive v16 Detached Launch");

                principal = GetComProperty(taskDef, "Principal");
                SetComProperty(principal, "LogonType", TASK_LOGON_INTERACTIVE_TOKEN);
                SetComProperty(principal, "RunLevel", TASK_RUNLEVEL_LUA);

                settings = GetComProperty(taskDef, "Settings");
                SetComProperty(settings, "Enabled", true);
                SetComProperty(settings, "DisallowStartIfOnBatteries", false);
                SetComProperty(settings, "StopIfGoingOnBatteries", false);
                SetComProperty(settings, "AllowHardTerminate", false);
                SetComProperty(settings, "StartWhenAvailable", true);
                SetComProperty(settings, "ExecutionTimeLimit", "PT0S");
                SetComProperty(settings, "MultipleInstances", TASK_INSTANCES_PARALLEL);

                actions = GetComProperty(taskDef, "Actions");
                execAction = actions.GetType().InvokeMember(
                    "Create",
                    BindingFlags.InvokeMethod,
                    null,
                    actions,
                    new object[] { TASK_ACTION_EXEC });

                SetComProperty(execAction, "Path", exePath);
                if (!string.IsNullOrEmpty(args))
                {
                    SetComProperty(execAction, "Arguments", args);
                }
                SetComProperty(execAction, "WorkingDirectory", workDir);

                registeredTask = rootFolder.GetType().InvokeMember(
                    "RegisterTaskDefinition",
                    BindingFlags.InvokeMethod,
                    null,
                    rootFolder,
                    new object[]
                    {
                        taskName,
                        taskDef,
                        TASK_CREATE_OR_UPDATE,
                        null,
                        null,
                        TASK_LOGON_INTERACTIVE_TOKEN,
                        null
                    });

                registered = (registeredTask != null);
                if (!registered)
                {
                    detail = "register_task_returned_null";
                    return false;
                }

                runningTask = registeredTask.GetType().InvokeMember(
                    "Run",
                    BindingFlags.InvokeMethod,
                    null,
                    registeredTask,
                    new object[] { null });

                if (runningTask == null)
                {
                    detail = "task_run_returned_null";
                    return false;
                }

                Thread.Sleep(60);
                detail = "task=" + taskName;
                return true;
            }
            catch (Exception ex)
            {
                Exception inner = (ex is TargetInvocationException && ex.InnerException != null) ? ex.InnerException : ex;
                detail = inner.GetType().Name + ":" + inner.Message;
                return false;
            }
            finally
            {
                if (registered && rootFolder != null)
                {
                    try
                    {
                        rootFolder.GetType().InvokeMember(
                            "DeleteTask",
                            BindingFlags.InvokeMethod,
                            null,
                            rootFolder,
                            new object[] { taskName, 0 });
                    }
                    catch { }
                }

                SafeReleaseComObject(runningTask);
                SafeReleaseComObject(registeredTask);
                SafeReleaseComObject(execAction);
                SafeReleaseComObject(actions);
                SafeReleaseComObject(settings);
                SafeReleaseComObject(principal);
                SafeReleaseComObject(regInfo);
                SafeReleaseComObject(taskDef);
                SafeReleaseComObject(rootFolder);
                SafeReleaseComObject(service);
            }
        }

        private static bool TryLaunchViaBreakawayCreateProcess(
            string exePath,
            string workDir,
            string args,
            out string detail)
        {
            detail = string.Empty;
            PROCESS_INFORMATION pi = new PROCESS_INFORMATION();
            try
            {
                STARTUPINFOW si = new STARTUPINFOW();
                si.cb = (uint)Marshal.SizeOf(typeof(STARTUPINFOW));

                StringBuilder cmdLine = new StringBuilder(exePath.Length + (args != null ? args.Length : 0) + 16);
                cmdLine.Append('"');
                cmdLine.Append(exePath);
                cmdLine.Append('"');
                if (!string.IsNullOrWhiteSpace(args))
                {
                    cmdLine.Append(' ');
                    cmdLine.Append(args.Trim());
                }

                bool ok = CreateProcessW(
                    exePath,
                    cmdLine,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    BreakawayCreationFlags,
                    IntPtr.Zero,
                    workDir,
                    ref si,
                    out pi);

                if (!ok)
                {
                    int err = Marshal.GetLastWin32Error();
                    detail = "win32_error=" + err.ToString(CultureInfo.InvariantCulture);
                    return false;
                }

                detail = "pid=" + pi.dwProcessId.ToString(CultureInfo.InvariantCulture);
                return true;
            }
            catch (Exception ex)
            {
                detail = ex.GetType().Name + ":" + ex.Message;
                return false;
            }
            finally
            {
                if (pi.hThread != IntPtr.Zero)
                {
                    CloseHandle(pi.hThread);
                }
                if (pi.hProcess != IntPtr.Zero)
                {
                    CloseHandle(pi.hProcess);
                }
            }
        }

        private static bool IsHostIdeOrTerminalName(string cleanProcessName)
        {
            if (string.IsNullOrWhiteSpace(cleanProcessName))
            {
                return false;
            }

            string name = cleanProcessName.Trim().ToLowerInvariant();
            if (ExactHostProcessNames.Contains(name))
            {
                return true;
            }

            if (name.StartsWith("antigravity", StringComparison.Ordinal) ||
                name.StartsWith("language_server", StringComparison.Ordinal) ||
                name.StartsWith("python3", StringComparison.Ordinal) ||
                name.StartsWith("pythonw3", StringComparison.Ordinal))
            {
                return true;
            }

            return false;
        }

        private static string StripExeExtension(string exeName)
        {
            if (string.IsNullOrEmpty(exeName))
            {
                return string.Empty;
            }
            if (exeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return exeName.Substring(0, exeName.Length - 4);
            }
            return exeName;
        }

        private static bool ShouldSkipDetachForArg(string arg)
        {
            if (string.Equals(arg, DetachedArgFlag, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, NoDetachArgFlag, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "--render-qa", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "--post-update", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (arg.StartsWith("--test-", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--live-eval-", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--qa-", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--bench-", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        private static string BuildEffectiveArgsForTarget(string normalizedExePath, string extraArgs)
        {
            string trimmed = string.IsNullOrWhiteSpace(extraArgs) ? string.Empty : extraArgs.Trim();
            string fileName = Path.GetFileName(normalizedExePath) ?? string.Empty;
            bool isDeskDiveExe = string.Equals(fileName, "DeskDiveTray.exe", StringComparison.OrdinalIgnoreCase);

            if (!isDeskDiveExe)
            {
                return trimmed;
            }

            if (string.IsNullOrEmpty(trimmed))
            {
                return DetachedArgFlag;
            }

            if (ContainsSkipOrDetachedToken(trimmed))
            {
                return trimmed;
            }

            return DetachedArgFlag + " " + trimmed;
        }

        private static bool IsCurrentProcessInKillOnCloseJobObject()
        {
            try
            {
                JOBOBJECT_EXTENDED_LIMIT_INFORMATION info;
                uint infoSize = (uint)Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
                if (QueryInformationJobObject(
                    IntPtr.Zero,
                    JobObjectExtendedLimitInformation,
                    out info,
                    infoSize,
                    IntPtr.Zero))
                {
                    return (info.BasicLimitInformation.LimitFlags & JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE) != 0u;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        internal static bool ContainsSkipOrDetachedToken(string argLine)
        {
            if (string.IsNullOrWhiteSpace(argLine))
            {
                return false;
            }

            int len = argLine.Length;
            int idx = 0;
            while (idx < len)
            {
                while (idx < len && (argLine[idx] == ' ' || argLine[idx] == '\t'))
                {
                    idx++;
                }
                if (idx >= len)
                {
                    break;
                }

                bool inQuotes = false;
                bool tokenHadQuotes = false;
                int start = idx;
                while (idx < len)
                {
                    char c = argLine[idx];
                    if (c == '"')
                    {
                        // SEC-R2-MIN-01: Count preceding backslashes per Windows CommandLineToArgvW rules
                        // so escaped quotes (\" / \\\") do not toggle quote state while \\" closes quotes.
                        int backslashes = 0;
                        for (int k = idx - 1; k >= start && argLine[k] == '\\'; k--)
                        {
                            backslashes++;
                        }
                        if ((backslashes & 1) == 0)
                        {
                            tokenHadQuotes = true;
                            inQuotes = !inQuotes;
                        }
                        idx++;
                        continue;
                    }
                    if (!inQuotes && (c == ' ' || c == '\t'))
                    {
                        break;
                    }
                    idx++;
                }

                if (tokenHadQuotes)
                {
                    continue;
                }

                string token = argLine.Substring(start, idx - start);
                if (ShouldSkipDetachForArg(token))
                {
                    return true;
                }
            }
            return false;
        }

        private static string BuildRelaunchArguments(string[] originalArgs)
        {
            StringBuilder sb = new StringBuilder(64);
            sb.Append(DetachedArgFlag);

            if (originalArgs != null)
            {
                for (int i = 0; i < originalArgs.Length; i++)
                {
                    string a = originalArgs[i];
                    if (string.IsNullOrEmpty(a))
                    {
                        continue;
                    }
                    if (string.Equals(a, DetachedArgFlag, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(a, ForceDetachArgFlag, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    sb.Append(' ');
                    sb.Append(QuoteWindowsArg(a));
                }
            }

            return sb.ToString();
        }

        private static string QuoteWindowsArg(string arg)
        {
            if (string.IsNullOrEmpty(arg))
            {
                return "\"\"";
            }

            bool needsQuotes = false;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == ' ' || c == '\t' || c == '"')
                {
                    needsQuotes = true;
                    break;
                }
            }

            if (!needsQuotes)
            {
                return arg;
            }

            StringBuilder sb = new StringBuilder(arg.Length + 4);
            sb.Append('"');
            int backslashes = 0;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        sb.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    sb.Append(c);
                }
            }
            if (backslashes > 0)
            {
                sb.Append('\\', backslashes * 2);
            }
            sb.Append('"');
            return sb.ToString();
        }

        private static string ResolveCurrentExecutablePath()
        {
            try
            {
                using (Process current = Process.GetCurrentProcess())
                {
                    if (current != null && current.MainModule != null && !string.IsNullOrWhiteSpace(current.MainModule.FileName))
                    {
                        return current.MainModule.FileName;
                    }
                }
            }
            catch { }

            try
            {
                Assembly entry = Assembly.GetEntryAssembly();
                if (entry != null && !string.IsNullOrWhiteSpace(entry.Location))
                {
                    return entry.Location;
                }
            }
            catch { }

            return string.Empty;
        }

        private static object GetComProperty(object comObj, string propertyName)
        {
            return comObj.GetType().InvokeMember(
                propertyName,
                BindingFlags.GetProperty,
                null,
                comObj,
                null);
        }

        private static void SetComProperty(object comObj, string propertyName, object value)
        {
            comObj.GetType().InvokeMember(
                propertyName,
                BindingFlags.SetProperty,
                null,
                comObj,
                new object[] { value });
        }

        private static void SafeReleaseComObject(object comObj)
        {
            if (comObj == null)
            {
                return;
            }
            try
            {
                if (Marshal.IsComObject(comObj))
                {
                    Marshal.ReleaseComObject(comObj);
                }
            }
            catch { }
        }

        private static void SafeLog(string message)
        {
            try
            {
                TrayLogger.Log(message);
            }
            catch { }
        }
    }
}
