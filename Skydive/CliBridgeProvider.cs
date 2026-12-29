using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace DeskDiveTray
{
    internal sealed class CliBridgeStatus
    {
        public string Name;       // "claude_cli" or "codex_cli"
        public bool Installed;
        public bool LoggedIn;
        public string ExecutablePath;
        public string Version;
        public string SummaryRu;
    }

    internal static class CliBridgeProvider
    {
        public const string BridgeClaude = "claude_cli";
        public const string BridgeCodex = "codex_cli";

        internal const int ProbeTimeoutMs = 15000;
        internal const int MaxWarmTurnsBeforeRotate = 4;
        internal const int MaxWarmCodexProcessTurns = 24;
        internal const int CodexStandbyPrewarmTurnThreshold = 18;
        internal const int MaxWarmCacheReadTokensBeforeRotate = 18000;
        internal const int ConsecutiveTimeoutTripThreshold = 2;
        internal const int TransientTimeoutCooldownSec = 60;

        private const int DefaultFastTimeoutMs = 18000;
        private const int DefaultDeepTimeoutMs = 35000;
        internal const int CodexAppServerHandshakeTimeoutMs = 2800;
        private const int MaxStdoutChars = 2 * 1024 * 1024;
        private const int MaxStderrChars = 65536;
        private const ulong StatusCacheTtlMs = 20000UL;
        private const ulong StatusCachePositiveTtlMs = 300000UL;
        private const ulong StandbyMaxIdleMs = 15UL * 60UL * 1000UL;
        internal const ulong CodexAppServerBackoffMs = 45000UL;
        private const ulong SandboxSweepThrottleMs = 60000UL;
        private const int SandboxStaleTempAgeMinutes = 5;
        private const int CompactSystemPromptMaxChars = 16500;
        private const int CodexExecFallbackCapMs = 9000;
        private const int CodexExecFallbackMinRemainingMs = 7000;
        private const string ClaudeFallbackFastModel = "claude-haiku-5-5";
        private const int DefaultBillingCooldownSec = 14400;
        private const int DefaultAuthCooldownSec = 14400;
        private const int DefaultQuotaCooldownSec = 300;
        private const int DefaultGenericCircuitCooldownSec = 300;
        private const int MinParsedCooldownSec = 30;
        private const int MaxParsedCooldownSec = 86400;

        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly DateTime UnixEpochUtc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly object PipeSpawnLock = new object();
        private static readonly object SandboxSweepLock = new object();
        private static ulong _lastSandboxSweepTick;

        private static readonly object CacheLock = new object();
        private static CliBridgeStatus _cachedClaudeStatus;
        private static ulong _cachedClaudeTick;
        private static CliBridgeStatus _cachedCodexStatus;
        private static ulong _cachedCodexTick;
        private static string _cachedAppServerExe = string.Empty;
        private static bool _cachedAppServerSupported;
        private static ulong _codexAppServerBackoffUntilTick;

        internal static volatile bool AllowPersistedCircuitReadInEval = false;

        private static readonly object CircuitLock = new object();
        private static readonly Dictionary<string, BridgeCircuitState> CircuitStates =
            new Dictionary<string, BridgeCircuitState>(StringComparer.OrdinalIgnoreCase);
        private static string _circuitStatePathOverride;
        private static bool _circuitStateHydrated;
        private static bool _circuitStateHydratedWithEvalRead;
        private static int _codexConsecutiveTimeouts;
        private static int _claudeConsecutiveTimeouts;

        private static readonly Regex ResetTime12hAnchoredRegex = new Regex(
            @"(?i)\b(?:at|after|until|resets(?:\s+at)?|again(?:\s+at)?|available(?:\s+at)?)\s+(\d{1,2})(?::(\d{2}))?\s*(a\.?m\.?|p\.?m\.?)(?!\w)",
            RegexOptions.Compiled);
        private static readonly Regex ResetTime12hColonRegex = new Regex(
            @"(?i)(?<!\d)(\d{1,2}):(\d{2})\s*(a\.?m\.?|p\.?m\.?)(?!\w)",
            RegexOptions.Compiled);
        private static readonly Regex ResetTime24hAnchoredRegex = new Regex(
            @"(?i)\b(?:at|after|until|resets(?:\s+at)?|again(?:\s+at)?|available(?:\s+at)?|в|до)\s+(\d{1,2}):(\d{2})(?!\s*(?:a\.?m\.?|p\.?m\.?))\b",
            RegexOptions.Compiled);
        private static readonly Regex ResetRelativeRegex = new Regex(
            @"(?i)\b(?:in|after|retry\s+after|через)\s+(?=\d+\s*(?:days?|d|hours?|hrs?|hr|h|minutes?|mins?|min|m|seconds?|secs?|sec|s|дней|дня|день|дн|д|часов|часа|час|ч|минут|минуты|минуту|мин|секунд|секунды|секунду|сек)(?![a-zA-Zа-яА-ЯёЁ]))(?:(\d+)\s*(?:days?|d|дней|дня|день|дн|д)(?![a-zA-Zа-яА-ЯёЁ])\s*,?\s*)?(?:(\d+)\s*(?:hours?|hrs?|hr|h|часов|часа|час|ч)(?![a-zA-Zа-яА-ЯёЁ])\s*,?\s*)?(?:(\d+)\s*(?:minutes?|mins?|min|m|минут|минуты|минуту|мин)(?![a-zA-Zа-яА-ЯёЁ])\s*,?\s*)?(?:(\d+)\s*(?:seconds?|secs?|sec|s|секунд|секунды|секунду|сек)(?![a-zA-Zа-яА-ЯёЁ]))?",
            RegexOptions.Compiled);

        private static readonly object WarmPoolLock = new object();
        private static WarmClaudeWorker _activeClaudeWorker;
        private static WarmClaudeWorker _standbyClaudeWorker;
        private static WarmCodexAppServerWorker _activeCodexWorker;
        private static WarmCodexAppServerWorker _standbyCodexWorker;
        private static bool _standbySpawning;
        private static bool _codexStandbySpawning;
        private static bool _codexBridgeActivated;
        private static CancellationTokenSource _codexStandbyCts;
        private static bool _shutdownRequested;
        private static string _lastPrewarmSysPrompt = string.Empty;
        private static string _lastPrewarmSysHash = string.Empty;
        private static string _lastPrewarmModel = "claude-sonnet-5-6";
        private static string _lastPrewarmEffort = "low";

        private sealed class BridgeCircuitState
        {
            public bool Tripped;
            public bool PersistToDisk;
            public string ReasonCode;
            public string NoticeRu;
            public string LastError;
            public ulong CooldownUntilTick;
            public long CooldownUntilUtcMs;
        }

        // Win32 zero-BOM anonymous-pipe child process wrapper:
        // Avoids .NET Framework 4.8 Process.StandardInput StreamWriter AutoFlush BOM (0xEF 0xBB 0xBF) on CP65001 hosts,
        // and attaches child directly to a KILL_ON_JOB_CLOSE Job Object while suspended (zero spawn race, zero handle leaks).
        private sealed class ZeroBomChildProcess : IDisposable
        {
            private const uint HANDLE_FLAG_INHERIT = 0x00000001u;
            private const int STARTF_USESTDHANDLES = 0x00000100;
            private const uint CREATE_SUSPENDED = 0x00000004u;
            private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400u;
            private const uint CREATE_NO_WINDOW = 0x08000000u;
            private const uint WAIT_OBJECT_0 = 0x00000000u;
            private const uint STILL_ACTIVE = 259u;
            private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

            [StructLayout(LayoutKind.Sequential)]
            private struct SECURITY_ATTRIBUTES
            {
                public int nLength;
                public IntPtr lpSecurityDescriptor;
                [MarshalAs(UnmanagedType.Bool)]
                public bool bInheritHandle;
            }

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            private struct STARTUPINFO
            {
                public int cb;
                public string lpReserved;
                public string lpDesktop;
                public string lpTitle;
                public int dwX;
                public int dwY;
                public int dwXSize;
                public int dwYSize;
                public int dwXCountChars;
                public int dwYCountChars;
                public int dwFillAttribute;
                public int dwFlags;
                public short wShowWindow;
                public short cbReserved2;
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

            [DllImport("kernel32.dll", SetLastError = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool CreatePipe(
                out IntPtr hReadPipe,
                out IntPtr hWritePipe,
                ref SECURITY_ATTRIBUTES lpPipeAttributes,
                uint nSize);

            [DllImport("kernel32.dll", SetLastError = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool SetHandleInformation(IntPtr hObject, uint dwMask, uint dwFlags);

            [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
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
                ref STARTUPINFO lpStartupInfo,
                out PROCESS_INFORMATION lpProcessInformation);

            [DllImport("kernel32.dll", SetLastError = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            private static extern uint ResumeThread(IntPtr hThread);

            [DllImport("kernel32.dll", SetLastError = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

            [DllImport("kernel32.dll", SetLastError = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

            [DllImport("kernel32.dll", SetLastError = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

            [DllImport("kernel32.dll", SetLastError = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool CloseHandle(IntPtr hObject);

            private sealed class SafeWin32ProcessHandle : SafeHandleZeroOrMinusOneIsInvalid
            {
                public SafeWin32ProcessHandle(IntPtr preexistingHandle) : base(true)
                {
                    SetHandle(preexistingHandle);
                }

                protected override bool ReleaseHandle()
                {
                    return CloseHandle(handle);
                }
            }

            private sealed class SafeWin32JobHandle : SafeHandleZeroOrMinusOneIsInvalid
            {
                public SafeWin32JobHandle(IntPtr preexistingHandle) : base(true)
                {
                    SetHandle(preexistingHandle);
                }

                protected override bool ReleaseHandle()
                {
                    try { NativeMethods.CloseJobHandleSafe(handle); } catch { }
                    return true;
                }
            }

            private readonly object _handleLock = new object();
            private readonly object _killLock = new object();
            private SafeWin32ProcessHandle _hProcess;
            private SafeWin32JobHandle _jobHandle;
            private readonly int _pid;
            private readonly bool _attachedToJob;
            private FileStream _stdinStream;
            private StreamReader _stdoutReader;
            private StreamReader _stderrReader;
            private bool _disposed;

            private ZeroBomChildProcess(
                SafeWin32ProcessHandle hProcess,
                int pid,
                SafeWin32JobHandle jobHandle,
                bool attachedToJob,
                FileStream stdinStream,
                StreamReader stdoutReader,
                StreamReader stderrReader)
            {
                _hProcess = hProcess;
                _pid = pid;
                _jobHandle = jobHandle;
                _attachedToJob = attachedToJob && jobHandle != null && !jobHandle.IsInvalid;
                _stdinStream = stdinStream;
                _stdoutReader = stdoutReader;
                _stderrReader = stderrReader;
            }

            public int Id { get { return _pid; } }
            public bool AttachedToJob { get { return _attachedToJob; } }
            public Stream StandardInputStream { get { return _stdinStream; } }
            public StreamReader StandardOutput { get { return _stdoutReader; } }
            public StreamReader StandardError { get { return _stderrReader; } }

            private SafeWin32ProcessHandle AcquireProcessHandle(out bool addedRef)
            {
                addedRef = false;
                lock (_handleLock)
                {
                    if (_disposed || _hProcess == null || _hProcess.IsInvalid || _hProcess.IsClosed)
                    {
                        return null;
                    }
                    try
                    {
                        _hProcess.DangerousAddRef(ref addedRef);
                        return _hProcess;
                    }
                    catch (ObjectDisposedException)
                    {
                        if (addedRef)
                        {
                            try { _hProcess.DangerousRelease(); } catch { }
                            addedRef = false;
                        }
                        return null;
                    }
                }
            }

            public bool HasExited
            {
                get
                {
                    bool addedRef;
                    SafeWin32ProcessHandle h = AcquireProcessHandle(out addedRef);
                    if (h == null) return true;
                    try
                    {
                        IntPtr raw = h.DangerousGetHandle();
                        uint exitCode;
                        if (!GetExitCodeProcess(raw, out exitCode)) return true;
                        if (exitCode != STILL_ACTIVE) return true;
                        return WaitForSingleObject(raw, 0u) == WAIT_OBJECT_0;
                    }
                    finally
                    {
                        if (addedRef) h.DangerousRelease();
                    }
                }
            }

            public int ExitCode
            {
                get
                {
                    bool addedRef;
                    SafeWin32ProcessHandle h = AcquireProcessHandle(out addedRef);
                    if (h == null) return -1;
                    try
                    {
                        uint code;
                        return GetExitCodeProcess(h.DangerousGetHandle(), out code) ? unchecked((int)code) : -1;
                    }
                    finally
                    {
                        if (addedRef) h.DangerousRelease();
                    }
                }
            }

            public bool WaitForExit(int timeoutMs)
            {
                bool addedRef;
                SafeWin32ProcessHandle h = AcquireProcessHandle(out addedRef);
                if (h == null) return true;
                try
                {
                    uint waitMs = timeoutMs < 0 ? 0xFFFFFFFFu : (uint)timeoutMs;
                    return WaitForSingleObject(h.DangerousGetHandle(), waitMs) == WAIT_OBJECT_0;
                }
                finally
                {
                    if (addedRef) h.DangerousRelease();
                }
            }

            public void CloseStandardInput()
            {
                FileStream s;
                lock (_handleLock)
                {
                    s = _stdinStream;
                    _stdinStream = null;
                }
                if (s != null)
                {
                    try { s.Close(); } catch { }
                    try { s.Dispose(); } catch { }
                }
            }

            public void Kill()
            {
                lock (_killLock)
                {
                    SafeWin32JobHandle hJobToClose;
                    lock (_handleLock)
                    {
                        hJobToClose = _jobHandle;
                        _jobHandle = null;
                    }

                    // 1. Instant kernel-level process-tree kill via KILL_ON_JOB_CLOSE Job Object (<1ms)
                    if (hJobToClose != null)
                    {
                        try { hJobToClose.Dispose(); } catch { }
                    }

                    int fallbackPid = 0;
                    bool addedRef;
                    SafeWin32ProcessHandle hProc = AcquireProcessHandle(out addedRef);
                    try
                    {
                        if (hProc != null)
                        {
                            IntPtr raw = hProc.DangerousGetHandle();
                            uint code;
                            bool alive = GetExitCodeProcess(raw, out code) &&
                                         code == STILL_ACTIVE &&
                                         (WaitForSingleObject(raw, 0u) != WAIT_OBJECT_0);

                            if (alive)
                            {
                                try { TerminateProcess(raw, 1u); } catch { }
                                if (!_attachedToJob && _pid > 0)
                                {
                                    fallbackPid = _pid;
                                }
                            }
                        }
                    }
                    finally
                    {
                        if (addedRef) hProc.DangerousRelease();
                    }

                    // 2. Never run taskkill.exe synchronously on the caller/cancel thread
                    if (fallbackPid > 0)
                    {
                        int pidCopy = fallbackPid;
                        ThreadPool.QueueUserWorkItem(delegate
                        {
                            TryKillProcessTreeFallback(pidCopy);
                        });
                    }
                }
            }

            public void Dispose()
            {
                SafeWin32ProcessHandle hProc;
                SafeWin32JobHandle hJob;
                FileStream sIn;
                StreamReader sOut;
                StreamReader sErr;

                lock (_handleLock)
                {
                    if (_disposed) return;
                    _disposed = true;
                    hProc = _hProcess;
                    _hProcess = null;
                    hJob = _jobHandle;
                    _jobHandle = null;
                    sIn = _stdinStream;
                    _stdinStream = null;
                    sOut = _stdoutReader;
                    _stdoutReader = null;
                    sErr = _stderrReader;
                    _stderrReader = null;
                }

                if (sIn != null)
                {
                    try { sIn.Close(); } catch { }
                    try { sIn.Dispose(); } catch { }
                }
                if (hJob != null)
                {
                    try { hJob.Dispose(); } catch { }
                }
                if (hProc != null)
                {
                    try { hProc.Dispose(); } catch { }
                }
                if (sOut != null)
                {
                    try { sOut.Dispose(); } catch { }
                }
                if (sErr != null)
                {
                    try { sErr.Dispose(); } catch { }
                }
            }

            public static ZeroBomChildProcess TryStart(
                string fileName,
                string arguments,
                string workingDir,
                string bridgeName,
                out string launchError)
            {
                launchError = string.Empty;
                IntPtr hStdinRead = IntPtr.Zero;
                IntPtr hStdinWrite = IntPtr.Zero;
                IntPtr hStdoutRead = IntPtr.Zero;
                IntPtr hStdoutWrite = IntPtr.Zero;
                IntPtr hStderrRead = IntPtr.Zero;
                IntPtr hStderrWrite = IntPtr.Zero;
                IntPtr hProcess = IntPtr.Zero;
                IntPtr hThread = IntPtr.Zero;
                IntPtr hJob = IntPtr.Zero;
                GCHandle envPin = default(GCHandle);
                bool envPinned = false;

                try
                {
                    string safeWorkingDir = (!string.IsNullOrEmpty(workingDir) && Directory.Exists(workingDir)) ? workingDir : null;
                    string cmdLine = QuoteWin32Arg(fileName);
                    if (!string.IsNullOrEmpty(arguments))
                    {
                        cmdLine = cmdLine + " " + arguments;
                    }
                    var cmdSb = new StringBuilder(cmdLine);

                    byte[] envBlock = BuildFilteredUnicodeEnvironmentBlock(bridgeName);
                    IntPtr envPtr = IntPtr.Zero;
                    if (envBlock != null && envBlock.Length > 0)
                    {
                        envPin = GCHandle.Alloc(envBlock, GCHandleType.Pinned);
                        envPinned = true;
                        envPtr = envPin.AddrOfPinnedObject();
                    }

                    uint pid = 0u;
                    bool attachedToJob = false;

                    lock (PipeSpawnLock)
                    {
                        var sa = new SECURITY_ATTRIBUTES();
                        sa.nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES));
                        sa.lpSecurityDescriptor = IntPtr.Zero;
                        sa.bInheritHandle = true;

                        if (!CreatePipe(out hStdinRead, out hStdinWrite, ref sa, 0u) ||
                            !SetHandleInformation(hStdinWrite, HANDLE_FLAG_INHERIT, 0u))
                        {
                            launchError = "create_stdin_pipe_failed_" + Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture);
                            return null;
                        }

                        if (!CreatePipe(out hStdoutRead, out hStdoutWrite, ref sa, 0u) ||
                            !SetHandleInformation(hStdoutRead, HANDLE_FLAG_INHERIT, 0u))
                        {
                            launchError = "create_stdout_pipe_failed_" + Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture);
                            return null;
                        }

                        if (!CreatePipe(out hStderrRead, out hStderrWrite, ref sa, 0u) ||
                            !SetHandleInformation(hStderrRead, HANDLE_FLAG_INHERIT, 0u))
                        {
                            launchError = "create_stderr_pipe_failed_" + Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture);
                            return null;
                        }

                        var si = new STARTUPINFO();
                        si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
                        si.dwFlags = STARTF_USESTDHANDLES;
                        si.hStdInput = hStdinRead;
                        si.hStdOutput = hStdoutWrite;
                        si.hStdError = hStderrWrite;

                        PROCESS_INFORMATION pi;
                        uint flags = CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT | CREATE_SUSPENDED;
                        bool created = CreateProcessW(
                            fileName,
                            cmdSb,
                            IntPtr.Zero,
                            IntPtr.Zero,
                            true,
                            flags,
                            envPtr,
                            safeWorkingDir,
                            ref si,
                            out pi);

                        // Close child-side pipe ends in parent immediately (inside lock before any next spawn)
                        CloseHandleSafe(ref hStdinRead);
                        CloseHandleSafe(ref hStdoutWrite);
                        CloseHandleSafe(ref hStderrWrite);

                        if (!created)
                        {
                            launchError = "create_process_failed_" + Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture);
                            return null;
                        }

                        hProcess = pi.hProcess;
                        hThread = pi.hThread;
                        pid = pi.dwProcessId;
                    }

                    // Attach child process to KILL_ON_JOB_CLOSE Job Object BEFORE resuming main thread
                    attachedToJob = TryAttachHandleToKillOnCloseJob(hProcess, out hJob) && hJob != IntPtr.Zero;

                    uint resumeRc = ResumeThread(hThread);
                    CloseHandleSafe(ref hThread);
                    if (resumeRc == unchecked((uint)-1))
                    {
                        launchError = "resume_thread_failed_" + Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture);
                        return null;
                    }

                    // Transfer ownership of parent pipe handles to FileStream/StreamReader (raw UTF-8 NO BOM!)
                    var inHandle = new SafeFileHandle(hStdinWrite, true);
                    hStdinWrite = IntPtr.Zero;
                    var outHandle = new SafeFileHandle(hStdoutRead, true);
                    hStdoutRead = IntPtr.Zero;
                    var errHandle = new SafeFileHandle(hStderrRead, true);
                    hStderrRead = IntPtr.Zero;

                    FileStream stdinStream = new FileStream(inHandle, FileAccess.Write, 4096, false);
                    StreamReader stdoutReader = new StreamReader(new FileStream(outHandle, FileAccess.Read, 4096, false), Utf8NoBom, false, 4096);
                    StreamReader stderrReader = new StreamReader(new FileStream(errHandle, FileAccess.Read, 4096, false), Utf8NoBom, false, 4096);

                    var ownedProc = new SafeWin32ProcessHandle(hProcess);
                    hProcess = IntPtr.Zero;
                    SafeWin32JobHandle ownedJob = (hJob != IntPtr.Zero) ? new SafeWin32JobHandle(hJob) : null;
                    hJob = IntPtr.Zero;

                    return new ZeroBomChildProcess(ownedProc, (int)pid, ownedJob, attachedToJob, stdinStream, stdoutReader, stderrReader);
                }
                catch (Exception ex)
                {
                    launchError = ex.Message;
                    return null;
                }
                finally
                {
                    if (envPinned)
                    {
                        try { envPin.Free(); } catch { }
                    }
                    CloseHandleSafe(ref hStdinRead);
                    CloseHandleSafe(ref hStdinWrite);
                    CloseHandleSafe(ref hStdoutRead);
                    CloseHandleSafe(ref hStdoutWrite);
                    CloseHandleSafe(ref hStderrRead);
                    CloseHandleSafe(ref hStderrWrite);
                    CloseHandleSafe(ref hThread);
                    if (hProcess != IntPtr.Zero)
                    {
                        try { TerminateProcess(hProcess, 1u); } catch { }
                        CloseHandleSafe(ref hProcess);
                    }
                    if (hJob != IntPtr.Zero)
                    {
                        try { NativeMethods.CloseJobHandleSafe(hJob); } catch { }
                        hJob = IntPtr.Zero;
                    }
                }
            }

            private static bool TryAttachHandleToKillOnCloseJob(IntPtr hProcess, out IntPtr jobHandle)
            {
                jobHandle = IntPtr.Zero;
                if (hProcess == IntPtr.Zero || hProcess == INVALID_HANDLE_VALUE) return false;

                IntPtr hJob = IntPtr.Zero;
                try
                {
                    hJob = NativeMethods.CreateJobObjectW(IntPtr.Zero, null);
                    if (hJob == IntPtr.Zero || hJob == INVALID_HANDLE_VALUE)
                    {
                        hJob = IntPtr.Zero;
                        return false;
                    }

                    NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION info = new NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                    info.BasicLimitInformation.LimitFlags = NativeMethods.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
                    uint infoSize = (uint)Marshal.SizeOf(typeof(NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION));

                    if (!NativeMethods.SetInformationJobObject(hJob, NativeMethods.JobObjectExtendedLimitInformation, ref info, infoSize))
                    {
                        return false;
                    }

                    if (!NativeMethods.AssignProcessToJobObject(hJob, hProcess))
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
                        try { NativeMethods.CloseJobHandleSafe(hJob); } catch { }
                    }
                }
            }

            private static byte[] BuildFilteredUnicodeEnvironmentBlock(string bridgeName)
            {
                var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                blocked.Add("GEMINI_API_KEY");
                blocked.Add("GEMINI_API_KEYS");
                blocked.Add("OPENROUTER_API_KEY");
                blocked.Add("DEEPSEEK_API_KEY");
                blocked.Add("AWS_SECRET_ACCESS_KEY");
                blocked.Add("AWS_SESSION_TOKEN");
                blocked.Add("GITHUB_TOKEN");
                blocked.Add("GH_TOKEN");

                if (string.Equals(bridgeName, BridgeClaude, StringComparison.OrdinalIgnoreCase))
                {
                    blocked.Add("OPENAI_API_KEY");
                    blocked.Add("ANTHROPIC_API_KEY");
                }
                else if (string.Equals(bridgeName, BridgeCodex, StringComparison.OrdinalIgnoreCase))
                {
                    blocked.Add("ANTHROPIC_API_KEY");
                }

                var pairs = new List<KeyValuePair<string, string>>(64);
                IDictionary env = Environment.GetEnvironmentVariables();
                foreach (DictionaryEntry de in env)
                {
                    string k = de.Key as string;
                    if (string.IsNullOrEmpty(k) || blocked.Contains(k)) continue;
                    string v = de.Value as string ?? string.Empty;
                    pairs.Add(new KeyValuePair<string, string>(k, v));
                }

                pairs.Sort(delegate(KeyValuePair<string, string> a, KeyValuePair<string, string> b)
                {
                    return StringComparer.OrdinalIgnoreCase.Compare(a.Key, b.Key);
                });

                var sb = new StringBuilder(4096);
                for (int i = 0; i < pairs.Count; i++)
                {
                    sb.Append(pairs[i].Key).Append('=').Append(pairs[i].Value).Append('\0');
                }
                sb.Append('\0');
                return Encoding.Unicode.GetBytes(sb.ToString());
            }

            private static void CloseHandleSafe(ref IntPtr h)
            {
                if (h != IntPtr.Zero && h != INVALID_HANDLE_VALUE)
                {
                    try { CloseHandle(h); } catch { }
                }
                h = IntPtr.Zero;
            }
        }

        private sealed class WarmTurnResult
        {
            public bool Ok;
            public bool Cancelled;
            public bool TimedOut;
            public bool IsErrorEvent;
            public bool WorkerDied;
            public string ResultLine;
            public string ResultText;
            public string ResolvedModel;
            public long ElapsedMs;
            public long ApiMs;
            public int CacheReadTokens;
            public int CacheCreateTokens;
            public string ErrorDetail;
        }

        private sealed class WarmClaudeWorker
        {
            public readonly string Model;
            public readonly string Effort;
            public readonly string SysPromptHash;
            public readonly ulong CreatedTick;
            public ulong LastUsedTick;
            public int TurnsUsed;
            public int LastConsumedContentCount;
            public int LastCacheReadTokens;

            private readonly ZeroBomChildProcess _proc;
            private readonly int _pid;
            private readonly object _ioLock = new object();
            private readonly Queue<string> _stdoutQueue = new Queue<string>(32);
            private readonly AutoResetEvent _stdoutSignal = new AutoResetEvent(false);
            private bool _signalDisposed;
            private bool _stdoutEof;
            private readonly StringBuilder _stderrTail = new StringBuilder(1024);
            private bool _disposed;

            private WarmClaudeWorker(
                ZeroBomChildProcess proc,
                string model,
                string effort,
                string sysPromptHash)
            {
                _proc = proc;
                _pid = proc != null ? proc.Id : 0;
                Model = model;
                Effort = effort;
                SysPromptHash = sysPromptHash;
                CreatedTick = NativeMethods.GetTickCount64();
                LastUsedTick = CreatedTick;
                TurnsUsed = 0;
                LastConsumedContentCount = 0;
                LastCacheReadTokens = 0;

                Thread outThread = new Thread(ReadStdoutLoop);
                outThread.IsBackground = true;
                outThread.Name = "SkydiveClaudeWarmOut";
                outThread.Start();

                Thread errThread = new Thread(ReadStderrLoop);
                errThread.IsBackground = true;
                errThread.Name = "SkydiveClaudeWarmErr";
                errThread.Start();
            }

            public bool IsAlive
            {
                get
                {
                    lock (_ioLock)
                    {
                        if (_disposed || _stdoutEof) return false;
                    }
                    try { return _proc != null && !_proc.HasExited; }
                    catch { return false; }
                }
            }

            public int ProcessId
            {
                get
                {
                    if (_pid > 0) return _pid;
                    return _proc != null ? _proc.Id : 0;
                }
            }

            public bool IsExpired(ulong maxIdleMs)
            {
                ulong now = NativeMethods.GetTickCount64();
                return now >= LastUsedTick && (now - LastUsedTick) > maxIdleMs;
            }

            public static WarmClaudeWorker TrySpawn(
                string exePath,
                string model,
                string effort,
                string compactSystemPrompt,
                string sysPromptHash,
                string sandboxDir,
                out string launchError)
            {
                launchError = string.Empty;
                ZeroBomChildProcess proc = null;
                try
                {
                    string launchFileName = (exePath ?? string.Empty).Trim();
                    string prependedArg = string.Empty;
                    bool isBatchWrapper = launchFileName.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                                          launchFileName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
                    if (isBatchWrapper)
                    {
                        string directExe;
                        if (!TryResolveCmdShimToDirectTarget(launchFileName, out directExe, out prependedArg))
                        {
                            launchError = "cli_cmd_shim_unsupported";
                            return null;
                        }
                        launchFileName = directExe;
                    }
                    else if (!launchFileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        launchError = "cli_cmd_shim_unsupported";
                        return null;
                    }

                    string args = BuildClaudeWarmStreamArguments(model, effort, compactSystemPrompt);
                    if (!string.IsNullOrEmpty(prependedArg))
                    {
                        args = prependedArg + " " + args;
                    }

                    proc = ZeroBomChildProcess.TryStart(launchFileName, args, sandboxDir, BridgeClaude, out launchError);
                    if (proc == null)
                    {
                        if (string.IsNullOrEmpty(launchError)) launchError = "process_start_returned_false";
                        return null;
                    }

                    return new WarmClaudeWorker(proc, model, effort, sysPromptHash);
                }
                catch (Exception ex)
                {
                    launchError = ex.Message;
                    if (proc != null)
                    {
                        try { proc.Kill(); } catch { }
                        try { proc.Dispose(); } catch { }
                    }
                    return null;
                }
            }

            public WarmTurnResult SendTurn(string ndjsonLine, int timeoutMs, CancellationToken cancel)
            {
                var res = new WarmTurnResult();
                var sw = Stopwatch.StartNew();

                if (cancel.IsCancellationRequested)
                {
                    res.Cancelled = true;
                    res.ErrorDetail = "cancelled";
                    return res;
                }

                if (!IsAlive)
                {
                    res.WorkerDied = true;
                    res.ErrorDetail = "warm_worker_not_alive";
                    return res;
                }

                // Drain any leftover lines from previous turn just in case
                lock (_ioLock)
                {
                    _stdoutQueue.Clear();
                }

                int cancelFired = 0;
                CancellationTokenRegistration ctr = default(CancellationTokenRegistration);
                bool hasCtr = false;
                if (cancel.CanBeCanceled)
                {
                    try
                    {
                        ctr = cancel.Register(delegate
                        {
                            Interlocked.Exchange(ref cancelFired, 1);
                            KillImmediate();
                        });
                        hasCtr = true;
                    }
                    catch (ObjectDisposedException)
                    {
                        res.Cancelled = true;
                        res.ErrorDetail = "cancelled";
                        return res;
                    }
                }

                try
                {
                    byte[] payload = Utf8NoBom.GetBytes((ndjsonLine ?? string.Empty) + "\n");
                    Stream stdin = _proc.StandardInputStream;
                    if (stdin == null)
                    {
                        res.WorkerDied = true;
                        res.ErrorDetail = "warm_worker_stdin_closed";
                        return res;
                    }
                    stdin.Write(payload, 0, payload.Length);
                    stdin.Flush();

                    int effectiveTimeout = timeoutMs > 0 ? timeoutMs : DefaultFastTimeoutMs;
                    string lastAssistantText = string.Empty;

                    while (true)
                    {
                        if (cancel.IsCancellationRequested || Interlocked.CompareExchange(ref cancelFired, 0, 0) != 0)
                        {
                            res.Cancelled = true;
                            res.ErrorDetail = "cancelled";
                            KillImmediate();
                            break;
                        }

                        string line = null;
                        bool eofNow = false;
                        lock (_ioLock)
                        {
                            if (_stdoutQueue.Count > 0)
                            {
                                line = _stdoutQueue.Dequeue();
                            }
                            else
                            {
                                eofNow = _stdoutEof || _signalDisposed;
                            }
                        }

                        if (line != null)
                        {
                            string trimmed = line.Trim();
                            if (trimmed.Length == 0 || trimmed[0] != '{') continue;

                            Dictionary<string, object> ev = SchemaTranslator.ParseJsonObject(trimmed);
                            if (ev == null) continue;

                            string evType = ReadString(ev, "type").ToLowerInvariant();
                            if (evType == "system")
                            {
                                string m = ReadString(ev, "model");
                                if (!string.IsNullOrEmpty(m)) res.ResolvedModel = m;
                                continue;
                            }
                            if (evType == "assistant")
                            {
                                string aText = ExtractAssistantTextFromEvent(ev);
                                if (!string.IsNullOrEmpty(aText)) lastAssistantText = aText;
                                continue;
                            }
                            if (evType == "result")
                            {
                                res.ResultLine = trimmed;
                                res.IsErrorEvent = ReadBool(ev, "is_error");
                                res.ApiMs = ReadLong(ev, "duration_api_ms");
                                ReadUsageCacheTokens(ev, out res.CacheCreateTokens, out res.CacheReadTokens);

                                object resObj;
                                if (ev.TryGetValue("result", out resObj) && resObj != null)
                                {
                                    res.ResultText = resObj is string ? (string)resObj : SchemaTranslator.SerializeJson(resObj);
                                }
                                else if (!string.IsNullOrEmpty(lastAssistantText))
                                {
                                    res.ResultText = lastAssistantText;
                                }

                                if (res.IsErrorEvent)
                                {
                                    res.ErrorDetail = FirstLineOrTrim(res.ResultText, 220);
                                }
                                else
                                {
                                    res.Ok = true;
                                }
                                LastUsedTick = NativeMethods.GetTickCount64();
                                break;
                            }
                            continue;
                        }

                        if (eofNow)
                        {
                            if (cancel.IsCancellationRequested || Interlocked.CompareExchange(ref cancelFired, 0, 0) != 0)
                            {
                                res.Cancelled = true;
                                res.ErrorDetail = "cancelled";
                            }
                            else
                            {
                                res.WorkerDied = true;
                                string stderrText = GetStderrTailSafe();
                                res.ErrorDetail = string.IsNullOrEmpty(stderrText)
                                    ? "warm_worker_eof"
                                    : FirstLineOrTrim(stderrText, 220);
                            }
                            break;
                        }

                        int remaining = effectiveTimeout - (int)sw.ElapsedMilliseconds;
                        if (remaining <= 0)
                        {
                            res.TimedOut = true;
                            res.ErrorDetail = "claude_cli_timeout_" + effectiveTimeout.ToString(CultureInfo.InvariantCulture) + "ms";
                            KillImmediate();
                            break;
                        }

                        int waitSlice = Math.Min(remaining, 40);
                        try { _stdoutSignal.WaitOne(waitSlice); }
                        catch (ObjectDisposedException)
                        {
                            res.WorkerDied = true;
                            res.ErrorDetail = "worker_disposed";
                            break;
                        }
                        catch
                        {
                            res.WorkerDied = true;
                            res.ErrorDetail = "worker_wait_failed";
                            break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (cancel.IsCancellationRequested || Interlocked.CompareExchange(ref cancelFired, 0, 0) != 0)
                    {
                        res.Cancelled = true;
                        res.ErrorDetail = "cancelled";
                    }
                    else
                    {
                        res.WorkerDied = true;
                        res.ErrorDetail = ex.Message;
                    }
                }
                finally
                {
                    sw.Stop();
                    res.ElapsedMs = sw.ElapsedMilliseconds;
                    if (hasCtr)
                    {
                        try { ctr.Dispose(); } catch { }
                    }
                }

                return res;
            }

            public void KillImmediate()
            {
                lock (_ioLock)
                {
                    if (_disposed) return;
                    _disposed = true;
                    _stdoutEof = true;
                }
                SignalStdoutSafe();
                try { if (_proc != null) _proc.Kill(); } catch { }
                try { if (_proc != null) _proc.Dispose(); } catch { }
                DisposeStdoutSignalSafe();
            }

            private void SignalStdoutSafe()
            {
                lock (_ioLock)
                {
                    if (_signalDisposed) return;
                    try { _stdoutSignal.Set(); }
                    catch (ObjectDisposedException) { }
                    catch { }
                }
            }

            private void DisposeStdoutSignalSafe()
            {
                lock (_ioLock)
                {
                    if (_signalDisposed) return;
                    _signalDisposed = true;
                    try { _stdoutSignal.Set(); }
                    catch (ObjectDisposedException) { }
                    catch { }
                    try { _stdoutSignal.Dispose(); }
                    catch (ObjectDisposedException) { }
                    catch { }
                }
            }

            public void RetireAsync()
            {
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        try { if (_proc != null && !_proc.HasExited) _proc.CloseStandardInput(); } catch { }
                        try { if (_proc != null && !_proc.HasExited) _proc.WaitForExit(600); } catch { }
                    }
                    catch { }
                    finally
                    {
                        KillImmediate();
                    }
                });
            }

            private void ReadStdoutLoop()
            {
                try
                {
                    StreamReader sr = _proc.StandardOutput;
                    if (sr == null) return;
                    while (true)
                    {
                        string ln = sr.ReadLine();
                        if (ln == null) break;
                        lock (_ioLock)
                        {
                            if (_stdoutQueue.Count < 512)
                            {
                                _stdoutQueue.Enqueue(ln);
                            }
                        }
                        SignalStdoutSafe();
                    }
                }
                catch { }
                finally
                {
                    lock (_ioLock) { _stdoutEof = true; }
                    SignalStdoutSafe();
                }
            }

            private void ReadStderrLoop()
            {
                try
                {
                    StreamReader sr = _proc.StandardError;
                    if (sr == null) return;
                    char[] buf = new char[1024];
                    while (true)
                    {
                        int n = sr.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        lock (_ioLock)
                        {
                            if (_stderrTail.Length > 8192)
                            {
                                _stderrTail.Remove(0, _stderrTail.Length - 4096);
                            }
                            _stderrTail.Append(buf, 0, n);
                        }
                    }
                }
                catch { }
            }

            private string GetStderrTailSafe()
            {
                lock (_ioLock)
                {
                    return _stderrTail.ToString().Trim();
                }
            }
        }

        private sealed class WarmCodexAppServerWorker
        {
            public string Model;
            public string Effort;
            public string SysPromptHash;
            public string ThreadId;
            public string ResolvedModel;
            public readonly ulong CreatedTick;
            public ulong LastUsedTick;
            public int TurnsUsed;
            public int LastConsumedContentCount;
            public bool ForceNewThreadOnNextTurn;

            private readonly ZeroBomChildProcess _proc;
            private readonly int _pid;
            private readonly object _stdinLock = new object();
            private readonly object _ioLock = new object();
            private readonly Queue<string> _stdoutQueue = new Queue<string>(64);
            private readonly AutoResetEvent _stdoutSignal = new AutoResetEvent(false);
            private bool _signalDisposed;
            private bool _stdoutEof;
            private readonly StringBuilder _stderrTail = new StringBuilder(1024);
            private bool _disposed;
            private int _nextRpcId;

            private WarmCodexAppServerWorker(
                ZeroBomChildProcess proc,
                string model,
                string effort,
                string sysPromptHash)
            {
                _proc = proc;
                _pid = proc != null ? proc.Id : 0;
                Model = model ?? string.Empty;
                Effort = effort ?? "low";
                SysPromptHash = sysPromptHash ?? string.Empty;
                ThreadId = string.Empty;
                ResolvedModel = string.Empty;
                CreatedTick = NativeMethods.GetTickCount64();
                LastUsedTick = CreatedTick;
                TurnsUsed = 0;
                LastConsumedContentCount = 0;
                ForceNewThreadOnNextTurn = false;
                _nextRpcId = 0;

                Thread outThread = new Thread(ReadStdoutLoop);
                outThread.IsBackground = true;
                outThread.Name = "SkydiveCodexWarmOut";
                outThread.Start();

                Thread errThread = new Thread(ReadStderrLoop);
                errThread.IsBackground = true;
                errThread.Name = "SkydiveCodexWarmErr";
                errThread.Start();
            }

            public bool IsAlive
            {
                get
                {
                    lock (_ioLock)
                    {
                        if (_disposed || _stdoutEof) return false;
                    }
                    try { return _proc != null && !_proc.HasExited; }
                    catch { return false; }
                }
            }

            public int ProcessId
            {
                get
                {
                    if (_pid > 0) return _pid;
                    return _proc != null ? _proc.Id : 0;
                }
            }

            public bool IsExpired(ulong maxIdleMs)
            {
                ulong now = NativeMethods.GetTickCount64();
                return now >= LastUsedTick && (now - LastUsedTick) > maxIdleMs;
            }

            public static WarmCodexAppServerWorker TrySpawnInitializedProcessOnly(
                string exePath,
                string sandboxDir,
                int handshakeTimeoutMs,
                CancellationToken cancel,
                out bool isFatalError,
                out string launchError)
            {
                Stopwatch sharedSw = Stopwatch.StartNew();
                int budgetMs = handshakeTimeoutMs > 0 ? handshakeTimeoutMs : CodexAppServerHandshakeTimeoutMs;
                return TrySpawnInitializedProcessOnlyInternal(
                    exePath,
                    string.Empty,
                    "low",
                    string.Empty,
                    sandboxDir,
                    sharedSw,
                    budgetMs,
                    cancel,
                    out isFatalError,
                    out launchError);
            }

            private static WarmCodexAppServerWorker TrySpawnInitializedProcessOnlyInternal(
                string exePath,
                string model,
                string effort,
                string sysPromptHash,
                string sandboxDir,
                Stopwatch handshakeSw,
                int totalHandshakeBudgetMs,
                CancellationToken cancel,
                out bool isFatalError,
                out string launchError)
            {
                isFatalError = false;
                launchError = string.Empty;
                ZeroBomChildProcess proc = null;
                WarmCodexAppServerWorker worker = null;

                try
                {
                    if (cancel.IsCancellationRequested)
                    {
                        launchError = "cancelled";
                        return null;
                    }

                    int remBeforeSpawn = totalHandshakeBudgetMs - (int)handshakeSw.ElapsedMilliseconds;
                    if (remBeforeSpawn <= 0)
                    {
                        launchError = "codex_app_server_handshake_timeout_" + totalHandshakeBudgetMs.ToString(CultureInfo.InvariantCulture) + "ms";
                        return null;
                    }

                    string launchFileName = (exePath ?? string.Empty).Trim();
                    string prependedArg = string.Empty;
                    bool isBatchWrapper = launchFileName.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                                          launchFileName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
                    if (isBatchWrapper)
                    {
                        string directExe;
                        if (!TryResolveCmdShimToDirectTarget(launchFileName, out directExe, out prependedArg))
                        {
                            launchError = "cli_cmd_shim_unsupported";
                            return null;
                        }
                        launchFileName = directExe;
                    }
                    else if (!launchFileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        launchError = "cli_cmd_shim_unsupported";
                        return null;
                    }

                    string args = "app-server --stdio";
                    if (!string.IsNullOrEmpty(prependedArg))
                    {
                        args = prependedArg + " " + args;
                    }

                    proc = ZeroBomChildProcess.TryStart(launchFileName, args, sandboxDir, BridgeCodex, out launchError);
                    if (proc == null)
                    {
                        if (string.IsNullOrEmpty(launchError)) launchError = "process_start_returned_false";
                        return null;
                    }

                    worker = new WarmCodexAppServerWorker(proc, model, effort, sysPromptHash);
                    worker.ForceNewThreadOnNextTurn = true;
                    // Ownership of proc transferred to worker
                    proc = null;

                    int remInitMs = totalHandshakeBudgetMs - (int)handshakeSw.ElapsedMilliseconds;
                    if (remInitMs <= 0)
                    {
                        launchError = "codex_app_server_handshake_timeout_" + totalHandshakeBudgetMs.ToString(CultureInfo.InvariantCulture) + "ms";
                        worker.KillImmediate();
                        return null;
                    }

                    // Step 1: JSON-RPC 2.0 initialize (within shared handshake deadline)
                    var clientInfo = new Dictionary<string, object>(3, StringComparer.Ordinal);
                    clientInfo["name"] = "skydive";
                    clientInfo["title"] = "Skydive Desktop Agent";
                    clientInfo["version"] = "16.0.0";

                    var capabilities = new Dictionary<string, object>(1, StringComparer.Ordinal);
                    capabilities["experimentalApi"] = true;

                    var initParams = new Dictionary<string, object>(2, StringComparer.Ordinal);
                    initParams["clientInfo"] = clientInfo;
                    initParams["capabilities"] = capabilities;

                    int initId = worker.SendRpcRequest("initialize", initParams);
                    string initErr;
                    Dictionary<string, object> initResp = worker.ReadRpcResponseForId(initId, remInitMs, cancel, out initErr);
                    if (initResp == null)
                    {
                        launchError = string.IsNullOrEmpty(initErr) ? "codex_app_server_initialize_failed" : initErr;
                        isFatalError = IsFatalCliErrorMessage(launchError);
                        worker.KillImmediate();
                        return null;
                    }
                    string initRpcErr = ExtractJsonRpcErrorDetail(initResp);
                    if (!string.IsNullOrEmpty(initRpcErr))
                    {
                        launchError = "codex_app_server_initialize_error: " + initRpcErr;
                        isFatalError = IsFatalCliErrorMessage(initRpcErr);
                        worker.KillImmediate();
                        return null;
                    }

                    // Step 2: JSON-RPC 2.0 initialized notification
                    worker.SendRpcNotification("initialized", null);
                    worker.LastUsedTick = NativeMethods.GetTickCount64();
                    return worker;
                }
                catch (Exception ex)
                {
                    launchError = ex.Message;
                    isFatalError = IsFatalCliErrorMessage(launchError);
                    if (worker != null)
                    {
                        worker.KillImmediate();
                    }
                    else if (proc != null)
                    {
                        try { proc.Kill(); } catch { }
                        try { proc.Dispose(); } catch { }
                    }
                    return null;
                }
            }

            public static WarmCodexAppServerWorker TrySpawnAndInitialize(
                string exePath,
                string model,
                string effort,
                string compactSystemPrompt,
                string sysPromptHash,
                string sandboxDir,
                int handshakeTimeoutMs,
                CancellationToken cancel,
                out bool isFatalError,
                out string launchError)
            {
                return TrySpawnAndInitialize(
                    exePath,
                    model,
                    effort,
                    compactSystemPrompt,
                    sysPromptHash,
                    sandboxDir,
                    handshakeTimeoutMs,
                    cancel,
                    false,
                    out isFatalError,
                    out launchError);
            }

            public static WarmCodexAppServerWorker TrySpawnAndInitialize(
                string exePath,
                string model,
                string effort,
                string compactSystemPrompt,
                string sysPromptHash,
                string sandboxDir,
                int handshakeTimeoutMs,
                CancellationToken cancel,
                bool isUtilityTextMode,
                out bool isFatalError,
                out string launchError)
            {
                isFatalError = false;
                launchError = string.Empty;

                // Single shared Stopwatch deadline across process spawn + initialize + thread/start + serviceTier retry!
                Stopwatch handshakeSw = Stopwatch.StartNew();
                int totalBudgetMs = handshakeTimeoutMs > 0 ? handshakeTimeoutMs : CodexAppServerHandshakeTimeoutMs;

                WarmCodexAppServerWorker worker = TrySpawnInitializedProcessOnlyInternal(
                    exePath,
                    model,
                    effort,
                    sysPromptHash,
                    sandboxDir,
                    handshakeSw,
                    totalBudgetMs,
                    cancel,
                    out isFatalError,
                    out launchError);
                if (worker == null)
                {
                    return null;
                }

                try
                {
                    int remThreadMs = totalBudgetMs - (int)handshakeSw.ElapsedMilliseconds;
                    if (remThreadMs <= 0)
                    {
                        launchError = "codex_app_server_handshake_timeout_" + totalBudgetMs.ToString(CultureInfo.InvariantCulture) + "ms";
                        worker.KillImmediate();
                        return null;
                    }

                    // Step 3: thread/start using ONLY remaining handshake budget
                    string threadErr;
                    bool threadFatal;
                    if (!worker.StartNewThread(
                            model,
                            effort,
                            compactSystemPrompt,
                            sysPromptHash,
                            sandboxDir,
                            remThreadMs,
                            cancel,
                            isUtilityTextMode,
                            out threadFatal,
                            out threadErr))
                    {
                        launchError = string.IsNullOrEmpty(threadErr) ? "codex_app_server_thread_start_failed" : threadErr;
                        isFatalError = threadFatal || IsFatalCliErrorMessage(launchError);
                        worker.KillImmediate();
                        return null;
                    }

                    return worker;
                }
                catch (Exception ex)
                {
                    launchError = ex.Message;
                    isFatalError = IsFatalCliErrorMessage(launchError);
                    worker.KillImmediate();
                    return null;
                }
            }

            public bool StartNewThread(
                string model,
                string effort,
                string compactSystemPrompt,
                string sysPromptHash,
                string sandboxDir,
                int timeoutMs,
                CancellationToken cancel,
                out bool isFatalError,
                out string errorDetail)
            {
                return StartNewThread(
                    model,
                    effort,
                    compactSystemPrompt,
                    sysPromptHash,
                    sandboxDir,
                    timeoutMs,
                    cancel,
                    false,
                    out isFatalError,
                    out errorDetail);
            }

            public bool StartNewThread(
                string model,
                string effort,
                string compactSystemPrompt,
                string sysPromptHash,
                string sandboxDir,
                int timeoutMs,
                CancellationToken cancel,
                bool isUtilityTextMode,
                out bool isFatalError,
                out string errorDetail)
            {
                isFatalError = false;
                errorDetail = string.Empty;

                if (!IsAlive)
                {
                    errorDetail = "codex_warm_worker_not_alive";
                    return false;
                }

                Stopwatch threadSw = Stopwatch.StartNew();
                int totalBudgetMs = timeoutMs > 0 ? timeoutMs : CodexAppServerHandshakeTimeoutMs;

                string safeModel = SanitizeModelToken(model, "gpt-6.3-astra");
                string safeEffort = SanitizeEffortToken(effort);
                string baseInstructions = isUtilityTextMode
                    ? (compactSystemPrompt ?? string.Empty).Trim()
                    : BuildCodexBaseInstructions(compactSystemPrompt);

                bool ok = TryStartThreadInternal(safeModel, baseInstructions, sandboxDir, true, totalBudgetMs, cancel, out isFatalError, out errorDetail);
                if (!ok && !isFatalError && !cancel.IsCancellationRequested && IsServiceTierRejection(errorDetail))
                {
                    int remRetryMs = totalBudgetMs - (int)threadSw.ElapsedMilliseconds;
                    if (remRetryMs > 100)
                    {
                        // Retry once without serviceTier:"fast" using ONLY remaining shared deadline
                        ok = TryStartThreadInternal(safeModel, baseInstructions, sandboxDir, false, remRetryMs, cancel, out isFatalError, out errorDetail);
                    }
                    else
                    {
                        errorDetail = "codex_thread_start_timeout_" + totalBudgetMs.ToString(CultureInfo.InvariantCulture) + "ms";
                    }
                }

                if (ok)
                {
                    Model = safeModel;
                    Effort = safeEffort;
                    SysPromptHash = sysPromptHash ?? string.Empty;
                    LastConsumedContentCount = 0;
                    ForceNewThreadOnNextTurn = isUtilityTextMode;
                    LastUsedTick = NativeMethods.GetTickCount64();
                }

                return ok;
            }

            private bool TryStartThreadInternal(
                string safeModel,
                string baseInstructions,
                string sandboxDir,
                bool includeFastServiceTier,
                int timeoutMs,
                CancellationToken cancel,
                out bool isFatalError,
                out string errorDetail)
            {
                isFatalError = false;
                errorDetail = string.Empty;

                var cfg = new Dictionary<string, object>(2, StringComparer.Ordinal);
                cfg["web_search"] = "disabled";
                cfg["mcp_servers"] = new Dictionary<string, object>(0, StringComparer.Ordinal);

                var tsParams = new Dictionary<string, object>(9, StringComparer.Ordinal);
                tsParams["model"] = safeModel;
                if (!string.IsNullOrEmpty(sandboxDir))
                {
                    tsParams["cwd"] = sandboxDir;
                }
                tsParams["ephemeral"] = true;
                tsParams["sandbox"] = "read-only";
                tsParams["approvalPolicy"] = "never";
                tsParams["baseInstructions"] = baseInstructions;
                if (includeFastServiceTier)
                {
                    tsParams["serviceTier"] = "fast";
                }
                tsParams["config"] = cfg;

                int reqId = SendRpcRequest("thread/start", tsParams);
                string readErr;
                Dictionary<string, object> resp = ReadRpcResponseForId(reqId, timeoutMs, cancel, out readErr);
                if (resp == null)
                {
                    errorDetail = string.IsNullOrEmpty(readErr) ? "codex_thread_start_no_response" : readErr;
                    isFatalError = IsFatalCliErrorMessage(errorDetail);
                    return false;
                }

                string rpcErr = ExtractJsonRpcErrorDetail(resp);
                if (!string.IsNullOrEmpty(rpcErr))
                {
                    errorDetail = rpcErr;
                    isFatalError = IsFatalCliErrorMessage(rpcErr);
                    return false;
                }

                object resObj;
                if (!resp.TryGetValue("result", out resObj))
                {
                    errorDetail = "codex_thread_start_missing_result";
                    return false;
                }

                var resDict = resObj as Dictionary<string, object>;
                if (resDict == null)
                {
                    errorDetail = "codex_thread_start_invalid_result";
                    return false;
                }

                object threadObj;
                var threadDict = resDict.TryGetValue("thread", out threadObj) ? (threadObj as Dictionary<string, object>) : null;
                string tid = ReadString(threadDict, "id").Trim();
                if (string.IsNullOrEmpty(tid))
                {
                    errorDetail = "codex_thread_start_missing_thread_id";
                    return false;
                }

                ThreadId = tid;
                string resModel = ReadString(resDict, "model").Trim();
                if (!string.IsNullOrEmpty(resModel))
                {
                    ResolvedModel = resModel;
                }
                return true;
            }

            public WarmTurnResult SendTurn(
                string promptText,
                string localImagePath,
                Dictionary<string, object> outputSchemaObj,
                int timeoutMs,
                CancellationToken cancel)
            {
                var res = new WarmTurnResult();
                var sw = Stopwatch.StartNew();

                if (cancel.IsCancellationRequested)
                {
                    res.Cancelled = true;
                    res.ErrorDetail = "cancelled";
                    return res;
                }

                if (!IsAlive || string.IsNullOrEmpty(ThreadId))
                {
                    res.WorkerDied = true;
                    res.ErrorDetail = "codex_warm_worker_not_ready";
                    return res;
                }

                // Drain any idle server notifications before sending the new turn
                lock (_ioLock)
                {
                    _stdoutQueue.Clear();
                }

                int cancelFired = 0;
                CancellationTokenRegistration ctr = default(CancellationTokenRegistration);
                bool hasCtr = false;
                if (cancel.CanBeCanceled)
                {
                    try
                    {
                        ctr = cancel.Register(delegate
                        {
                            Interlocked.Exchange(ref cancelFired, 1);
                            KillImmediate();
                        });
                        hasCtr = true;
                    }
                    catch (ObjectDisposedException)
                    {
                        res.Cancelled = true;
                        res.ErrorDetail = "cancelled";
                        return res;
                    }
                }

                try
                {
                    var inputItems = new List<object>(2);
                    if (!string.IsNullOrEmpty(localImagePath))
                    {
                        var imgItem = new Dictionary<string, object>(2, StringComparer.Ordinal);
                        imgItem["type"] = "localImage";
                        imgItem["path"] = localImagePath;
                        inputItems.Add(imgItem);
                    }

                    var txtItem = new Dictionary<string, object>(2, StringComparer.Ordinal);
                    txtItem["type"] = "text";
                    txtItem["text"] = promptText ?? string.Empty;
                    inputItems.Add(txtItem);

                    var turnParams = new Dictionary<string, object>(4, StringComparer.Ordinal);
                    turnParams["threadId"] = ThreadId;
                    turnParams["effort"] = SanitizeEffortToken(Effort);
                    if (outputSchemaObj != null)
                    {
                        turnParams["outputSchema"] = outputSchemaObj;
                    }
                    turnParams["input"] = inputItems;

                    int turnReqId = SendRpcRequest("turn/start", turnParams);

                    int effectiveTimeout = timeoutMs > 0 ? timeoutMs : DefaultFastTimeoutMs;
                    var deltaChunks = new StringBuilder(1024);
                    string finalAgentText = string.Empty;
                    string lastNotifError = string.Empty;

                    if (!string.IsNullOrEmpty(ResolvedModel))
                    {
                        res.ResolvedModel = ResolvedModel;
                    }

                    while (true)
                    {
                        if (cancel.IsCancellationRequested || Interlocked.CompareExchange(ref cancelFired, 0, 0) != 0)
                        {
                            res.Cancelled = true;
                            res.ErrorDetail = "cancelled";
                            KillImmediate();
                            break;
                        }

                        string line = null;
                        bool eofNow = false;
                        lock (_ioLock)
                        {
                            if (_stdoutQueue.Count > 0)
                            {
                                line = _stdoutQueue.Dequeue();
                            }
                            else
                            {
                                eofNow = _stdoutEof || _signalDisposed;
                            }
                        }

                        if (line != null)
                        {
                            string trimmed = line.Trim();
                            if (trimmed.Length == 0 || trimmed[0] != '{') continue;

                            Dictionary<string, object> msg = SchemaTranslator.ParseJsonObject(trimmed);
                            if (msg == null) continue;

                            // Check JSON-RPC response matching turnReqId
                            int msgId;
                            bool hasId = TryReadRpcIdInt(msg, out msgId);
                            string method = ReadString(msg, "method");

                            if (hasId && !string.IsNullOrEmpty(method))
                            {
                                // Server-initiated request (e.g. unexpected approval/elicitation): decline safely so server never stalls
                                SendRpcDeclineResponse(msg["id"], method);
                                continue;
                            }

                            if (hasId && msgId == turnReqId)
                            {
                                string rpcErr = ExtractJsonRpcErrorDetail(msg);
                                if (!string.IsNullOrEmpty(rpcErr))
                                {
                                    res.IsErrorEvent = true;
                                    res.ErrorDetail = rpcErr;
                                    break;
                                }
                                continue;
                            }

                            if (string.IsNullOrEmpty(method))
                            {
                                continue;
                            }

                            object pObj;
                            Dictionary<string, object> pDict = msg.TryGetValue("params", out pObj) ? (pObj as Dictionary<string, object>) : null;

                            if (string.Equals(method, "item/agentMessage/delta", StringComparison.Ordinal))
                            {
                                string delta = ReadString(pDict, "delta");
                                if (!string.IsNullOrEmpty(delta))
                                {
                                    deltaChunks.Append(delta);
                                }
                                continue;
                            }

                            if (string.Equals(method, "item/completed", StringComparison.Ordinal))
                            {
                                object itemObj;
                                var itemDict = (pDict != null && pDict.TryGetValue("item", out itemObj)) ? (itemObj as Dictionary<string, object>) : null;
                                if (itemDict != null && string.Equals(ReadString(itemDict, "type"), "agentMessage", StringComparison.OrdinalIgnoreCase))
                                {
                                    string itemText = ReadString(itemDict, "text");
                                    if (!string.IsNullOrEmpty(itemText))
                                    {
                                        finalAgentText = itemText;
                                    }
                                }
                                continue;
                            }

                            if (string.Equals(method, "error", StringComparison.Ordinal))
                            {
                                // S9: ignore transient server errors when Codex signals willRetry=true
                                if (ReadBool(pDict, "willRetry"))
                                {
                                    continue;
                                }
                                object errObj;
                                var errDict = (pDict != null && pDict.TryGetValue("error", out errObj)) ? (errObj as Dictionary<string, object>) : null;
                                string errText = ExtractCodexTurnErrorDetail(errDict);
                                if (string.IsNullOrEmpty(errText) && pDict != null)
                                {
                                    errText = FirstLineOrTrim(SchemaTranslator.SerializeJson(pDict), 260);
                                }
                                if (!string.IsNullOrEmpty(errText))
                                {
                                    lastNotifError = errText;
                                }
                                continue;
                            }

                            if (string.Equals(method, "turn/completed", StringComparison.Ordinal))
                            {
                                object turnObj;
                                var turnDict = (pDict != null && pDict.TryGetValue("turn", out turnObj)) ? (turnObj as Dictionary<string, object>) : null;
                                string status = ReadString(turnDict, "status").Trim().ToLowerInvariant();

                                if (string.Equals(status, "completed", StringComparison.Ordinal))
                                {
                                    string combined = !string.IsNullOrEmpty(finalAgentText) ? finalAgentText : deltaChunks.ToString();
                                    res.ResultText = combined;
                                    res.Ok = true;
                                    LastUsedTick = NativeMethods.GetTickCount64();
                                }
                                else
                                {
                                    res.IsErrorEvent = true;
                                    object tErrObj;
                                    var tErrDict = (turnDict != null && turnDict.TryGetValue("error", out tErrObj)) ? (tErrObj as Dictionary<string, object>) : null;
                                    string tErr = ExtractCodexTurnErrorDetail(tErrDict);
                                    if (string.IsNullOrEmpty(tErr))
                                    {
                                        tErr = !string.IsNullOrEmpty(lastNotifError)
                                            ? lastNotifError
                                            : ("codex_turn_status_" + (string.IsNullOrEmpty(status) ? "failed" : status));
                                    }
                                    res.ErrorDetail = tErr;
                                }
                                break;
                            }

                            continue;
                        }

                        if (eofNow)
                        {
                            if (cancel.IsCancellationRequested || Interlocked.CompareExchange(ref cancelFired, 0, 0) != 0)
                            {
                                res.Cancelled = true;
                                res.ErrorDetail = "cancelled";
                            }
                            else
                            {
                                res.WorkerDied = true;
                                if (!string.IsNullOrEmpty(lastNotifError))
                                {
                                    res.IsErrorEvent = true;
                                    res.ErrorDetail = lastNotifError;
                                }
                                else
                                {
                                    string stderrText = GetStderrTailSafe();
                                    res.ErrorDetail = string.IsNullOrEmpty(stderrText)
                                        ? "codex_warm_worker_eof"
                                        : FirstLineOrTrim(stderrText, 240);
                                }
                            }
                            break;
                        }

                        int remaining = effectiveTimeout - (int)sw.ElapsedMilliseconds;
                        if (remaining <= 0)
                        {
                            res.TimedOut = true;
                            res.ErrorDetail = "codex_app_server_timeout_" + effectiveTimeout.ToString(CultureInfo.InvariantCulture) + "ms";
                            KillImmediate();
                            break;
                        }

                        int waitSlice = Math.Min(remaining, 40);
                        try { _stdoutSignal.WaitOne(waitSlice); }
                        catch (ObjectDisposedException)
                        {
                            res.WorkerDied = true;
                            res.ErrorDetail = "worker_disposed";
                            break;
                        }
                        catch
                        {
                            res.WorkerDied = true;
                            res.ErrorDetail = "worker_wait_failed";
                            break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (cancel.IsCancellationRequested || Interlocked.CompareExchange(ref cancelFired, 0, 0) != 0)
                    {
                        res.Cancelled = true;
                        res.ErrorDetail = "cancelled";
                    }
                    else
                    {
                        res.WorkerDied = true;
                        res.ErrorDetail = ex.Message;
                    }
                }
                finally
                {
                    sw.Stop();
                    res.ElapsedMs = sw.ElapsedMilliseconds;
                    if (hasCtr)
                    {
                        try { ctr.Dispose(); } catch { }
                    }
                }

                return res;
            }

            private int SendRpcRequest(string method, Dictionary<string, object> paramsObj)
            {
                int id = Interlocked.Increment(ref _nextRpcId);
                var req = new Dictionary<string, object>(4, StringComparer.Ordinal);
                req["jsonrpc"] = "2.0";
                req["id"] = id;
                req["method"] = method;
                if (paramsObj != null)
                {
                    req["params"] = paramsObj;
                }
                WriteJsonLine(req);
                return id;
            }

            private void SendRpcNotification(string method, Dictionary<string, object> paramsObj)
            {
                var notif = new Dictionary<string, object>(3, StringComparer.Ordinal);
                notif["jsonrpc"] = "2.0";
                notif["method"] = method;
                if (paramsObj != null)
                {
                    notif["params"] = paramsObj;
                }
                WriteJsonLine(notif);
            }

            private void SendRpcDeclineResponse(object idObj, string method)
            {
                try
                {
                    var errBody = new Dictionary<string, object>(2, StringComparer.Ordinal);
                    errBody["code"] = -32601;
                    errBody["message"] = "Unsupported server request in read-only mode: " + (method ?? string.Empty);

                    var resp = new Dictionary<string, object>(3, StringComparer.Ordinal);
                    resp["jsonrpc"] = "2.0";
                    resp["id"] = idObj;
                    resp["error"] = errBody;
                    WriteJsonLine(resp);
                }
                catch { }
            }

            private void WriteJsonLine(Dictionary<string, object> payloadObj)
            {
                string json = SchemaTranslator.SerializeJson(payloadObj);
                byte[] bytes = Utf8NoBom.GetBytes(json + "\n");
                lock (_stdinLock)
                {
                    Stream stdin = _proc != null ? _proc.StandardInputStream : null;
                    if (stdin == null) throw new IOException("codex_stdin_closed");
                    stdin.Write(bytes, 0, bytes.Length);
                    stdin.Flush();
                }
            }

            private Dictionary<string, object> ReadRpcResponseForId(
                int targetId,
                int timeoutMs,
                CancellationToken cancel,
                out string errorDetail)
            {
                errorDetail = string.Empty;
                var sw = Stopwatch.StartNew();
                int effectiveTimeout = timeoutMs > 0 ? timeoutMs : CodexAppServerHandshakeTimeoutMs;

                int cancelFired = 0;
                CancellationTokenRegistration ctr = default(CancellationTokenRegistration);
                bool hasCtr = false;
                if (cancel.CanBeCanceled)
                {
                    try
                    {
                        ctr = cancel.Register(delegate
                        {
                            Interlocked.Exchange(ref cancelFired, 1);
                            KillImmediate();
                        });
                        hasCtr = true;
                    }
                    catch (ObjectDisposedException)
                    {
                        errorDetail = "cancelled";
                        return null;
                    }
                }

                try
                {
                    while (true)
                    {
                        if (cancel.IsCancellationRequested || Interlocked.CompareExchange(ref cancelFired, 0, 0) != 0)
                        {
                            errorDetail = "cancelled";
                            KillImmediate();
                            return null;
                        }

                        string line = null;
                        bool eofNow = false;
                        lock (_ioLock)
                        {
                            if (_stdoutQueue.Count > 0)
                            {
                                line = _stdoutQueue.Dequeue();
                            }
                            else
                            {
                                eofNow = _stdoutEof || _signalDisposed;
                            }
                        }

                        if (line != null)
                        {
                            string trimmed = line.Trim();
                            if (trimmed.Length == 0 || trimmed[0] != '{') continue;

                            Dictionary<string, object> obj = SchemaTranslator.ParseJsonObject(trimmed);
                            if (obj == null) continue;

                            int id;
                            if (TryReadRpcIdInt(obj, out id) && id == targetId && !obj.ContainsKey("method"))
                            {
                                return obj;
                            }
                            continue;
                        }

                        if (eofNow)
                        {
                            string stderrText = GetStderrTailSafe();
                            errorDetail = string.IsNullOrEmpty(stderrText)
                                ? "codex_app_server_eof"
                                : FirstLineOrTrim(stderrText, 240);
                            return null;
                        }

                        int remaining = effectiveTimeout - (int)sw.ElapsedMilliseconds;
                        if (remaining <= 0)
                        {
                            errorDetail = "codex_app_server_rpc_timeout_" + effectiveTimeout.ToString(CultureInfo.InvariantCulture) + "ms";
                            return null;
                        }

                        int waitSlice = Math.Min(remaining, 40);
                        try { _stdoutSignal.WaitOne(waitSlice); }
                        catch (ObjectDisposedException)
                        {
                            errorDetail = "worker_disposed";
                            return null;
                        }
                        catch
                        {
                            errorDetail = "worker_wait_failed";
                            return null;
                        }
                    }
                }
                finally
                {
                    if (hasCtr)
                    {
                        try { ctr.Dispose(); } catch { }
                    }
                }
            }

            public void KillImmediate()
            {
                lock (_ioLock)
                {
                    if (_disposed) return;
                    _disposed = true;
                    _stdoutEof = true;
                }
                SignalStdoutSafe();
                try { if (_proc != null) _proc.Kill(); } catch { }
                try { if (_proc != null) _proc.Dispose(); } catch { }
                DisposeStdoutSignalSafe();
            }

            public void RetireAsync()
            {
                RetireAsync(null);
            }

            public void RetireAsync(string tempFileToDelete)
            {
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        try { if (_proc != null && !_proc.HasExited) _proc.CloseStandardInput(); } catch { }
                        try { if (_proc != null && !_proc.HasExited) _proc.WaitForExit(600); } catch { }
                    }
                    catch { }
                    finally
                    {
                        KillImmediate();
                        if (!string.IsNullOrEmpty(tempFileToDelete))
                        {
                            SafeDeleteFileWithRetry(tempFileToDelete, 4, 40);
                        }
                    }
                });
            }

            private void SignalStdoutSafe()
            {
                lock (_ioLock)
                {
                    if (_signalDisposed) return;
                    try { _stdoutSignal.Set(); }
                    catch (ObjectDisposedException) { }
                    catch { }
                }
            }

            private void DisposeStdoutSignalSafe()
            {
                lock (_ioLock)
                {
                    if (_signalDisposed) return;
                    _signalDisposed = true;
                    try { _stdoutSignal.Set(); }
                    catch (ObjectDisposedException) { }
                    catch { }
                    try { _stdoutSignal.Dispose(); }
                    catch (ObjectDisposedException) { }
                    catch { }
                }
            }

            private void ReadStdoutLoop()
            {
                try
                {
                    StreamReader sr = _proc.StandardOutput;
                    if (sr == null) return;
                    while (true)
                    {
                        string ln = sr.ReadLine();
                        if (ln == null) break;
                        lock (_ioLock)
                        {
                            if (_stdoutQueue.Count < 1024)
                            {
                                _stdoutQueue.Enqueue(ln);
                            }
                        }
                        SignalStdoutSafe();
                    }
                }
                catch { }
                finally
                {
                    lock (_ioLock) { _stdoutEof = true; }
                    SignalStdoutSafe();
                }
            }

            private void ReadStderrLoop()
            {
                try
                {
                    StreamReader sr = _proc.StandardError;
                    if (sr == null) return;
                    char[] buf = new char[1024];
                    while (true)
                    {
                        int n = sr.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        lock (_ioLock)
                        {
                            if (_stderrTail.Length > 8192)
                            {
                                _stderrTail.Remove(0, _stderrTail.Length - 4096);
                            }
                            _stderrTail.Append(buf, 0, n);
                        }
                    }
                }
                catch { }
            }

            private string GetStderrTailSafe()
            {
                lock (_ioLock)
                {
                    return _stderrTail.ToString().Trim();
                }
            }

            private static bool TryReadRpcIdInt(Dictionary<string, object> msg, out int id)
            {
                id = 0;
                if (msg == null) return false;
                object idObj;
                if (!msg.TryGetValue("id", out idObj) || idObj == null) return false;
                if (idObj is int)
                {
                    id = (int)idObj;
                    return true;
                }
                if (idObj is long)
                {
                    id = (int)(long)idObj;
                    return true;
                }
                return int.TryParse(idObj.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
            }

            private static string ExtractJsonRpcErrorDetail(Dictionary<string, object> resp)
            {
                if (resp == null) return string.Empty;
                object errObj;
                if (!resp.TryGetValue("error", out errObj) || errObj == null) return string.Empty;
                var errDict = errObj as Dictionary<string, object>;
                if (errDict == null)
                {
                    return FirstLineOrTrim(errObj.ToString(), 260);
                }
                string msg = ReadString(errDict, "message").Trim();
                string code = ReadString(errDict, "code").Trim();
                string dataStr = string.Empty;
                object dataObj;
                if (errDict.TryGetValue("data", out dataObj) && dataObj != null)
                {
                    dataStr = dataObj is string ? (string)dataObj : SchemaTranslator.SerializeJson(dataObj);
                }
                var sb = new StringBuilder(160);
                if (!string.IsNullOrEmpty(code)) sb.Append("rpc_").Append(code);
                if (!string.IsNullOrEmpty(msg))
                {
                    if (sb.Length > 0) sb.Append(": ");
                    sb.Append(msg);
                }
                if (!string.IsNullOrEmpty(dataStr))
                {
                    if (sb.Length > 0) sb.Append(" | ");
                    sb.Append(FirstLineOrTrim(dataStr, 140));
                }
                return sb.ToString();
            }

            private static string ExtractCodexTurnErrorDetail(Dictionary<string, object> errDict)
            {
                if (errDict == null) return string.Empty;
                var sb = new StringBuilder(220);

                object infoObj;
                if (errDict.TryGetValue("codexErrorInfo", out infoObj) && infoObj != null)
                {
                    string infoStr = infoObj as string;
                    if (!string.IsNullOrEmpty(infoStr))
                    {
                        sb.Append(infoStr.Trim());
                    }
                    else
                    {
                        string serializedInfo = FirstLineOrTrim(SchemaTranslator.SerializeJson(infoObj), 120);
                        if (!string.IsNullOrEmpty(serializedInfo))
                        {
                            sb.Append(serializedInfo);
                        }
                    }
                }

                string msg = ReadString(errDict, "message").Trim();
                if (!string.IsNullOrEmpty(msg))
                {
                    if (sb.Length > 0) sb.Append(": ");
                    sb.Append(msg);
                }

                string details = ReadString(errDict, "additionalDetails").Trim();
                if (!string.IsNullOrEmpty(details))
                {
                    if (sb.Length > 0) sb.Append(" | ");
                    sb.Append(FirstLineOrTrim(details, 160));
                }

                return sb.ToString();
            }

            private static bool IsServiceTierRejection(string err)
            {
                if (string.IsNullOrEmpty(err)) return false;
                string low = err.ToLowerInvariant();
                return low.IndexOf("servicetier", StringComparison.Ordinal) >= 0 ||
                       low.IndexOf("service_tier", StringComparison.Ordinal) >= 0 ||
                       low.IndexOf("fast tier", StringComparison.Ordinal) >= 0 ||
                       low.IndexOf("unsupported tier", StringComparison.Ordinal) >= 0;
            }

            private static string BuildCodexBaseInstructions(string compactSystemPrompt)
            {
                string baseText = CliBridgeProvider.EnsureV15CompactCliInstructions(compactSystemPrompt);
                const string codexSchemaRule =
                    "\nCODEX STRICT OUTPUT SCHEMA: Always return a single JSON object with keys screen_check, reply, tool_calls. " +
                    "Encode each tool_calls[i].args as a valid JSON object string (for example \"{\\\"x\\\":500,\\\"y\\\":300}\" or \"{}\").";
                return baseText + codexSchemaRule;
            }
        }

        private sealed class ProcessRunResult
        {
            public bool Started;
            public bool TimedOut;
            public bool Cancelled;
            public int ExitCode;
            public string StdOut;
            public string StdErr;
            public long ElapsedMs;
            public string LaunchError;
        }

        internal static void SetCircuitStatePathForTest(string pathOrNull)
        {
            lock (CircuitLock)
            {
                _circuitStatePathOverride = string.IsNullOrWhiteSpace(pathOrNull) ? null : pathOrNull.Trim();
                CircuitStates.Clear();
                _codexConsecutiveTimeouts = 0;
                _claudeConsecutiveTimeouts = 0;
                _circuitStateHydrated = false;
                _circuitStateHydratedWithEvalRead = false;
            }
        }

        internal static void RecordCliTimeoutForTest(string bridge)
        {
            RecordCliTimeout(bridge, "test_timeout");
        }

        internal static int GetConsecutiveTimeoutCountForTest(string bridge)
        {
            string key = NormalizeBridgeKey(bridge);
            lock (CircuitLock)
            {
                if (string.Equals(key, BridgeCodex, StringComparison.OrdinalIgnoreCase))
                {
                    return _codexConsecutiveTimeouts;
                }
                if (string.Equals(key, BridgeClaude, StringComparison.OrdinalIgnoreCase))
                {
                    return _claudeConsecutiveTimeouts;
                }
                return 0;
            }
        }

        private static void RecordCliSuccess(string bridgeName)
        {
            string key = NormalizeBridgeKey(bridgeName);
            if (string.IsNullOrEmpty(key)) return;
            lock (CircuitLock)
            {
                if (string.Equals(key, BridgeCodex, StringComparison.OrdinalIgnoreCase))
                {
                    _codexConsecutiveTimeouts = 0;
                }
                else if (string.Equals(key, BridgeClaude, StringComparison.OrdinalIgnoreCase))
                {
                    _claudeConsecutiveTimeouts = 0;
                }
            }
        }

        private static void RecordCliTimeout(string bridgeName, string rawDetail)
        {
            string key = NormalizeBridgeKey(bridgeName);
            if (string.IsNullOrEmpty(key)) return;

            bool trippedNow = false;
            int streak = 0;
            ulong nowTick = NativeMethods.GetTickCount64();
            long nowUtcMs = GetUtcNowUnixMs();
            string displayName = FormatBridgeDisplayName(key);
            string noticeRu = BuildBridgeScopedNoticeRu(displayName, "transient_timeout", string.Empty, 0);
            string safeErr = SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(rawDetail, 200));

            lock (CircuitLock)
            {
                EnsureCircuitStateHydratedLocked(nowTick);

                if (string.Equals(key, BridgeCodex, StringComparison.OrdinalIgnoreCase))
                {
                    _codexConsecutiveTimeouts++;
                    streak = _codexConsecutiveTimeouts;
                }
                else if (string.Equals(key, BridgeClaude, StringComparison.OrdinalIgnoreCase))
                {
                    _claudeConsecutiveTimeouts++;
                    streak = _claudeConsecutiveTimeouts;
                }
                else
                {
                    return;
                }

                if (streak >= ConsecutiveTimeoutTripThreshold)
                {
                    ulong transientUntilTick = nowTick + ((ulong)TransientTimeoutCooldownSec * 1000UL);
                    BridgeCircuitState existing;
                    bool hasLongerCircuit = CircuitStates.TryGetValue(key, out existing) &&
                                            existing != null &&
                                            existing.Tripped &&
                                            existing.CooldownUntilTick >= transientUntilTick;
                    if (!hasLongerCircuit)
                    {
                        var st = new BridgeCircuitState();
                        st.Tripped = true;
                        st.PersistToDisk = false; // In-memory only — NEVER persisted as 4h billing error!
                        st.ReasonCode = "transient_timeout";
                        st.NoticeRu = noticeRu;
                        st.LastError = safeErr;
                        st.CooldownUntilTick = transientUntilTick;
                        st.CooldownUntilUtcMs = nowUtcMs + ((long)TransientTimeoutCooldownSec * 1000L);
                        CircuitStates[key] = st;
                        trippedNow = true;
                    }
                }
            }

            if (trippedNow)
            {
                RetireWarmWorkersForBridge(key);
                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "CLI_TRANSIENT_TIMEOUT_CIRCUIT_TRIP bridge={0} streak={1} cooldown_s={2} err={3}",
                    key,
                    streak,
                    TransientTimeoutCooldownSec,
                    safeErr));
            }
        }

        internal static bool IsBridgeOnCircuitCooldown(
            string bridgeName,
            out string reasonCode,
            out string noticeRu,
            out int remainingSec)
        {
            reasonCode = string.Empty;
            noticeRu = string.Empty;
            remainingSec = 0;

            string key = NormalizeBridgeKey(bridgeName);
            if (string.IsNullOrEmpty(key)) return false;

            ulong nowTick = NativeMethods.GetTickCount64();
            bool expiredNeedsSave = false;
            lock (CircuitLock)
            {
                EnsureCircuitStateHydratedLocked(nowTick);

                BridgeCircuitState st;
                if (!CircuitStates.TryGetValue(key, out st) || st == null || !st.Tripped)
                {
                    return false;
                }

                if (nowTick >= st.CooldownUntilTick)
                {
                    bool wasTransient = !st.PersistToDisk ||
                        string.Equals(st.ReasonCode, "transient_timeout", StringComparison.OrdinalIgnoreCase);
                    st.Tripped = false;
                    CircuitStates.Remove(key);
                    expiredNeedsSave = st.PersistToDisk;
                    if (wasTransient)
                    {
                        if (string.Equals(key, BridgeCodex, StringComparison.OrdinalIgnoreCase))
                        {
                            _codexConsecutiveTimeouts = 0;
                        }
                        else if (string.Equals(key, BridgeClaude, StringComparison.OrdinalIgnoreCase))
                        {
                            _claudeConsecutiveTimeouts = 0;
                        }
                    }
                }
                else
                {
                    ulong remMs = st.CooldownUntilTick - nowTick;
                    remainingSec = (int)((remMs + 999UL) / 1000UL);
                    if (remainingSec < 1) remainingSec = 1;
                    reasonCode = st.ReasonCode ?? string.Empty;
                    noticeRu = st.NoticeRu ?? string.Empty;
                    return true;
                }

                if (expiredNeedsSave)
                {
                    SaveCircuitStateLocked(nowTick);
                }
            }
            return false;
        }

        internal static void TripBridgeCircuitBreaker(string bridgeName, string rawError)
        {
            string key = NormalizeBridgeKey(bridgeName);
            if (string.IsNullOrEmpty(key)) return;

            string reasonCode;
            string noticeRu;
            int defaultCooldownSec;
            string classified = ClassifyCliFatalError(rawError, out reasonCode, out noticeRu, out defaultCooldownSec);

            string displayName = FormatBridgeDisplayName(key);
            if (string.IsNullOrEmpty(classified))
            {
                reasonCode = "cli_error";
                defaultCooldownSec = DefaultGenericCircuitCooldownSec;
                noticeRu = displayName + ": временно отключён из-за ошибки — переключено на резервный ИИ";
            }

            int cooldownSec = defaultCooldownSec > 0 ? defaultCooldownSec : DefaultGenericCircuitCooldownSec;
            int parsedResetSec;
            bool hasParsedReset = TryParseResetTimeSeconds(rawError, DateTime.Now, out parsedResetSec);
            if (hasParsedReset && parsedResetSec > 0)
            {
                if (parsedResetSec < MinParsedCooldownSec) parsedResetSec = MinParsedCooldownSec;
                if (parsedResetSec > MaxParsedCooldownSec) parsedResetSec = MaxParsedCooldownSec;
                cooldownSec = parsedResetSec;
            }

            string finalNotice = BuildBridgeScopedNoticeRu(displayName, reasonCode, noticeRu, hasParsedReset ? cooldownSec : 0);
            string bestLine = ExtractBestFatalOrErrorLine(rawError, 220);
            string safeErr = SecurityPolicy.ScrubSecretsForLog(bestLine);
            ulong nowTick = NativeMethods.GetTickCount64();
            long nowUtcMs = GetUtcNowUnixMs();

            lock (CircuitLock)
            {
                EnsureCircuitStateHydratedLocked(nowTick);

                BridgeCircuitState st;
                if (!CircuitStates.TryGetValue(key, out st) || st == null)
                {
                    st = new BridgeCircuitState();
                    CircuitStates[key] = st;
                }
                st.Tripped = true;
                st.PersistToDisk = true;
                st.ReasonCode = reasonCode;
                st.NoticeRu = finalNotice;
                st.LastError = safeErr;
                st.CooldownUntilTick = nowTick + ((ulong)cooldownSec * 1000UL);
                st.CooldownUntilUtcMs = nowUtcMs + ((long)cooldownSec * 1000L);

                SaveCircuitStateLocked(nowTick);
            }

            // Retire any warm workers for the tripped bridge immediately so no doomed processes sit idle
            RetireWarmWorkersForBridge(key);

            TrayLogger.Log(string.Format(
                CultureInfo.InvariantCulture,
                "CLI_CIRCUIT_TRIP bridge={0} reason={1} cooldown_s={2} err={3}",
                key,
                reasonCode,
                cooldownSec,
                safeErr));
        }

        internal static void ResetBridgeCircuitBreaker(string bridgeName)
        {
            string key = NormalizeBridgeKey(bridgeName);
            ulong nowTick = NativeMethods.GetTickCount64();
            lock (CircuitLock)
            {
                EnsureCircuitStateHydratedLocked(nowTick);

                if (string.IsNullOrEmpty(key) || string.Equals(key, "all", StringComparison.OrdinalIgnoreCase))
                {
                    CircuitStates.Clear();
                    _codexConsecutiveTimeouts = 0;
                    _claudeConsecutiveTimeouts = 0;
                }
                else
                {
                    CircuitStates.Remove(key);
                    if (string.Equals(key, BridgeCodex, StringComparison.OrdinalIgnoreCase))
                    {
                        _codexConsecutiveTimeouts = 0;
                    }
                    else if (string.Equals(key, BridgeClaude, StringComparison.OrdinalIgnoreCase))
                    {
                        _claudeConsecutiveTimeouts = 0;
                    }
                }

                SaveCircuitStateLocked(nowTick);
            }

            lock (CacheLock)
            {
                if (string.IsNullOrEmpty(key) || string.Equals(key, "all", StringComparison.OrdinalIgnoreCase))
                {
                    _cachedClaudeTick = 0UL;
                    _cachedCodexTick = 0UL;
                    _codexAppServerBackoffUntilTick = 0UL;
                }
                else if (string.Equals(key, BridgeClaude, StringComparison.OrdinalIgnoreCase))
                {
                    _cachedClaudeTick = 0UL;
                }
                else if (string.Equals(key, BridgeCodex, StringComparison.OrdinalIgnoreCase))
                {
                    _cachedCodexTick = 0UL;
                    _codexAppServerBackoffUntilTick = 0UL;
                }
            }

            TrayLogger.Log("CLI_CIRCUIT_RESET bridge=" + (string.IsNullOrEmpty(key) ? "all" : key));
        }

        private static string ResolveCircuitStateFilePath(bool forWrite)
        {
            if (!string.IsNullOrWhiteSpace(_circuitStatePathOverride))
            {
                return _circuitStatePathOverride;
            }
            // During CLI test suites without an explicit test override path, NEVER mutate real %APPDATA%.
            // In --live-eval-v15 (AllowPersistedCircuitReadInEval == true), allow read-only hydration of open circuits.
            if (IsCliTestMode())
            {
                if (forWrite || !AllowPersistedCircuitReadInEval)
                {
                    return string.Empty;
                }
            }
            string appData = SafeGetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(appData)) return string.Empty;
            string deskDiveDir = Path.Combine(appData, "DeskDive");
            return Path.Combine(deskDiveDir, "cli_circuit_state.json");
        }

        private static void EnsureCircuitStateHydratedLocked(ulong nowTick)
        {
            bool evalReadEnabled = AllowPersistedCircuitReadInEval;
            if (_circuitStateHydrated && (!evalReadEnabled || _circuitStateHydratedWithEvalRead))
            {
                return;
            }
            _circuitStateHydrated = true;
            if (evalReadEnabled)
            {
                _circuitStateHydratedWithEvalRead = true;
            }

            string path = ResolveCircuitStateFilePath(false);
            if (string.IsNullOrEmpty(path)) return;

            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && SecurityPolicy.HasReparsePointInHierarchy(dir)) return;
                if (!File.Exists(path) || SecurityPolicy.HasReparsePointInHierarchy(path)) return;

                var fi = new FileInfo(path);
                if (fi.Length <= 0L || fi.Length > 65536L) return;

                string json = File.ReadAllText(path, Utf8NoBom);
                Dictionary<string, object> root = SchemaTranslator.ParseJsonObject(json);
                if (root == null) return;

                object bridgesObj;
                if (!root.TryGetValue("bridges", out bridgesObj)) return;
                var bridgesDict = bridgesObj as Dictionary<string, object>;
                if (bridgesDict == null) return;

                long nowUtcMs = GetUtcNowUnixMs();
                long maxRemMs = (long)MaxParsedCooldownSec * 1000L;
                bool prunedAny = false;

                foreach (KeyValuePair<string, object> kv in bridgesDict)
                {
                    string key = NormalizeBridgeKey(kv.Key);
                    var entry = kv.Value as Dictionary<string, object>;
                    if (string.IsNullOrEmpty(key) || entry == null)
                    {
                        prunedAny = true;
                        continue;
                    }

                    long untilUtcMs = ReadLong(entry, "cooldownUntilUtcMs");
                    long remMs = untilUtcMs - nowUtcMs;
                    if (remMs <= 0L)
                    {
                        prunedAny = true;
                        continue;
                    }
                    if (remMs > maxRemMs)
                    {
                        remMs = maxRemMs;
                        untilUtcMs = nowUtcMs + remMs;
                    }

                    string reasonCode = ReadString(entry, "reasonCode").Trim();
                    if (string.IsNullOrEmpty(reasonCode)) reasonCode = "cli_error";
                    string noticeRu = ReadString(entry, "noticeRu").Trim();
                    if (string.IsNullOrEmpty(noticeRu))
                    {
                        noticeRu = BuildBridgeScopedNoticeRu(FormatBridgeDisplayName(key), reasonCode, string.Empty, 0);
                    }

                    var st = new BridgeCircuitState();
                    st.Tripped = true;
                    st.PersistToDisk = true;
                    st.ReasonCode = reasonCode;
                    st.NoticeRu = noticeRu;
                    st.LastError = string.Empty;
                    st.CooldownUntilTick = nowTick + (ulong)remMs;
                    st.CooldownUntilUtcMs = untilUtcMs;

                    BridgeCircuitState existingSt;
                    if (!CircuitStates.TryGetValue(key, out existingSt) ||
                        existingSt == null ||
                        !existingSt.Tripped ||
                        st.CooldownUntilTick > existingSt.CooldownUntilTick)
                    {
                        CircuitStates[key] = st;
                    }
                }

                if (prunedAny && (!IsCliTestMode() || !string.IsNullOrWhiteSpace(_circuitStatePathOverride)))
                {
                    SaveCircuitStateLocked(nowTick);
                }
            }
            catch { }
        }

        private static void SaveCircuitStateLocked(ulong nowTick)
        {
            string path = ResolveCircuitStateFilePath(true);
            if (string.IsNullOrEmpty(path)) return;

            try
            {
                string dir = Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(dir)) return;
                if (SecurityPolicy.HasReparsePointInHierarchy(dir)) return;
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                if (SecurityPolicy.HasReparsePointInHierarchy(dir) || SecurityPolicy.HasReparsePointInHierarchy(path)) return;

                long nowUtcMs = GetUtcNowUnixMs();
                var bridgesOut = new Dictionary<string, object>(CircuitStates.Count, StringComparer.Ordinal);
                var expiredKeys = new List<string>(2);

                foreach (KeyValuePair<string, BridgeCircuitState> kv in CircuitStates)
                {
                    BridgeCircuitState st = kv.Value;
                    if (st == null || !st.Tripped || nowTick >= st.CooldownUntilTick)
                    {
                        expiredKeys.Add(kv.Key);
                        continue;
                    }

                    // Transient timeout circuit trips are strictly in-memory (NEVER written to cli_circuit_state.json)
                    if (!st.PersistToDisk ||
                        string.Equals(st.ReasonCode, "transient_timeout", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    ulong remMs = st.CooldownUntilTick - nowTick;
                    long untilUtcMs = nowUtcMs + (long)remMs;
                    st.CooldownUntilUtcMs = untilUtcMs;

                    // Persist strictly non-secret metadata only (NEVER raw error text or credentials)
                    var entry = new Dictionary<string, object>(3, StringComparer.Ordinal);
                    entry["reasonCode"] = st.ReasonCode ?? "cli_error";
                    entry["noticeRu"] = st.NoticeRu ?? string.Empty;
                    entry["cooldownUntilUtcMs"] = untilUtcMs;
                    bridgesOut[kv.Key] = entry;
                }

                for (int i = 0; i < expiredKeys.Count; i++)
                {
                    CircuitStates.Remove(expiredKeys[i]);
                }

                var root = new Dictionary<string, object>(2, StringComparer.Ordinal);
                root["version"] = 1;
                root["bridges"] = bridgesOut;
                string payload = SchemaTranslator.SerializeJson(root);

                string tmpPath = path + ".tmp." + Guid.NewGuid().ToString("N").Substring(0, 8);
                try
                {
                    WriteFileAtomicUtf8(tmpPath, payload);
                    if (SecurityPolicy.HasReparsePointInHierarchy(path))
                    {
                        SafeDeleteFile(tmpPath);
                        return;
                    }
                    if (File.Exists(path))
                    {
                        try
                        {
                            File.Replace(tmpPath, path, null, true);
                        }
                        catch
                        {
                            File.Copy(tmpPath, path, true);
                            SafeDeleteFile(tmpPath);
                        }
                    }
                    else
                    {
                        File.Move(tmpPath, path);
                    }
                }
                finally
                {
                    SafeDeleteFile(tmpPath);
                }
            }
            catch { }
        }

        private static long GetUtcNowUnixMs()
        {
            return (long)(DateTime.UtcNow - UnixEpochUtc).TotalMilliseconds;
        }

        internal static bool TryParseResetTimeSeconds(string errorText, DateTime nowLocal, out int remainingSec)
        {
            remainingSec = 0;
            if (string.IsNullOrWhiteSpace(errorText)) return false;

            // 1. Anchored 12-hour AM/PM time (e.g. "try again at 7:14 AM", "resets at 5pm", "resets 7 AM")
            Match m12 = ResetTime12hAnchoredRegex.Match(errorText);
            if (!m12.Success)
            {
                // Fallback: standalone HH:MM AM/PM (requires explicit colon)
                m12 = ResetTime12hColonRegex.Match(errorText);
            }
            if (m12.Success)
            {
                int hour12;
                int minute = 0;
                if (int.TryParse(m12.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out hour12) &&
                    hour12 >= 1 && hour12 <= 12)
                {
                    bool minOk = true;
                    if (m12.Groups[2].Success && !string.IsNullOrEmpty(m12.Groups[2].Value))
                    {
                        minOk = int.TryParse(m12.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out minute) &&
                                minute >= 0 && minute <= 59;
                    }
                    if (minOk)
                    {
                        string ampm = (m12.Groups[3].Value ?? string.Empty).Replace(".", string.Empty).Trim().ToLowerInvariant();
                        int hour24 = hour12 % 12;
                        if (ampm == "pm") hour24 += 12;

                        DateTime target = new DateTime(nowLocal.Year, nowLocal.Month, nowLocal.Day, hour24, minute, 0, nowLocal.Kind);
                        if (target <= nowLocal)
                        {
                            target = target.AddDays(1);
                        }
                        double diffSec = (target - nowLocal).TotalSeconds;
                        if (diffSec > 0.0 && diffSec <= 86400.0)
                        {
                            remainingSec = (int)Math.Ceiling(diffSec);
                            if (remainingSec < 1) remainingSec = 1;
                            return true;
                        }
                    }
                }
            }

            // 2. Anchored 24-hour HH:MM time (e.g. "try again at 19:30", "попробуйте снова в 07:14")
            Match m24 = ResetTime24hAnchoredRegex.Match(errorText);
            if (m24.Success)
            {
                int hour24;
                int minute;
                if (int.TryParse(m24.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out hour24) &&
                    int.TryParse(m24.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out minute) &&
                    hour24 >= 0 && hour24 <= 23 && minute >= 0 && minute <= 59)
                {
                    DateTime target = new DateTime(nowLocal.Year, nowLocal.Month, nowLocal.Day, hour24, minute, 0, nowLocal.Kind);
                    if (target <= nowLocal)
                    {
                        target = target.AddDays(1);
                    }
                    double diffSec = (target - nowLocal).TotalSeconds;
                    if (diffSec > 0.0 && diffSec <= 86400.0)
                    {
                        remainingSec = (int)Math.Ceiling(diffSec);
                        if (remainingSec < 1) remainingSec = 1;
                        return true;
                    }
                }
            }

            // 3. Relative duration with strict unit boundaries, positive lookahead, and multi-clause scan (R2-2)
            MatchCollection relMatches = ResetRelativeRegex.Matches(errorText);
            for (int mi = 0; mi < relMatches.Count; mi++)
            {
                Match mRel = relMatches[mi];
                if (!mRel.Success) continue;

                const long maxAllowedSec = 7L * 86400L;
                long totalSec = 0L;
                bool matchedAny = false;
                bool overflowed = false;
                long val;
                if (mRel.Groups[1].Success)
                {
                    if (!long.TryParse(mRel.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out val) ||
                        val < 0L || val > 7L)
                    {
                        overflowed = true;
                    }
                    else
                    {
                        totalSec += val * 86400L;
                        matchedAny = true;
                    }
                }
                if (!overflowed && mRel.Groups[2].Success)
                {
                    if (!long.TryParse(mRel.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out val) ||
                        val < 0L || val > 168L)
                    {
                        overflowed = true;
                    }
                    else
                    {
                        totalSec += val * 3600L;
                        matchedAny = true;
                    }
                }
                if (!overflowed && mRel.Groups[3].Success)
                {
                    if (!long.TryParse(mRel.Groups[3].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out val) ||
                        val < 0L || val > 10080L)
                    {
                        overflowed = true;
                    }
                    else
                    {
                        totalSec += val * 60L;
                        matchedAny = true;
                    }
                }
                if (!overflowed && mRel.Groups[4].Success)
                {
                    if (!long.TryParse(mRel.Groups[4].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out val) ||
                        val < 0L || val > maxAllowedSec)
                    {
                        overflowed = true;
                    }
                    else
                    {
                        totalSec += val;
                        matchedAny = true;
                    }
                }
                if (!overflowed && matchedAny && totalSec > 0L && totalSec <= maxAllowedSec)
                {
                    remainingSec = (int)totalSec;
                    return true;
                }
            }

            return false;
        }

        internal static string ClassifyCliFatalError(
            string rawError,
            out string reasonCode,
            out string noticeRu,
            out int defaultCooldownSec)
        {
            reasonCode = string.Empty;
            noticeRu = string.Empty;
            defaultCooldownSec = 0;

            if (string.IsNullOrWhiteSpace(rawError)) return string.Empty;

            string low = rawError.Trim().ToLowerInvariant();
            if (low == "cancelled") return string.Empty;

            // 1. Billing / past-due / payment / spend limit (explicit error phrases only — never bare "billing"/"payment")
            if (low.IndexOf("past due", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("payment is past due", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("payment required", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("payment failed", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("payment declined", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("payment issue", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("settings/billing", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("pay or renew", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("billing error", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("billing_error", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("billing issue", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("billing required", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("can't use your claude subscription", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("cannot use your claude subscription", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("subscription expired", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("subscription is inactive", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("insufficient credits", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("credit balance is too low", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("out of credits", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("spendlimitexceeded", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("spend_limit_exceeded", StringComparison.Ordinal) >= 0 ||
                ContainsExplicitHttpErrorStatus(low, "402"))
            {
                reasonCode = "billing_past_due";
                noticeRu = "Подписка требует оплаты или продления — переключено на резервный ИИ";
                defaultCooldownSec = DefaultBillingCooldownSec;
                return reasonCode;
            }

            // 2. Auth / login required / HTTP 401 / 403 (explicit error phrases only — never bare "login"/"401"/"403")
            if (low.IndexOf("not logged in", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("logged out", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("login required", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("login_required", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("login failed", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("login expired", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("please log in", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("please login", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("run /login", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("claude auth login", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("codex login", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("auth login", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("unauthenticated", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("unauthorized", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("no credentials", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("missing credentials", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("authentication failed", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("authentication_error", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("authentication required", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("invalid api key", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("invalid_api_key", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("invalid token", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("token expired", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("re-authenticate", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("reauthenticate", StringComparison.Ordinal) >= 0 ||
                ContainsExplicitHttpErrorStatus(low, "401") ||
                ContainsExplicitHttpErrorStatus(low, "403"))
            {
                reasonCode = "auth_required";
                noticeRu = "Требуется вход в аккаунт CLI — переключено на резервный ИИ";
                defaultCooldownSec = DefaultAuthCooldownSec;
                return reasonCode;
            }

            // 3. Usage limit / quota / rate limit / HTTP 429
            if (low.IndexOf("usagelimitexceeded", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("usage_limit_exceeded", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("hit your usage limit", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("hit your limit", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("reached your usage limit", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("reached your limit", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("usage limit exceeded", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("usage limit reached", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("ratelimitexceeded", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("rate_limit_exceeded", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("rate limit exceeded", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("rate limit reached", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("quota exceeded", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("quota_exceeded", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("insufficient_quota", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("sessionbudgetexceeded", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("too many requests", StringComparison.Ordinal) >= 0 ||
                (low.IndexOf("try again at ", StringComparison.Ordinal) >= 0 && HasParsableResetTime(rawError)) ||
                ContainsExplicitHttpErrorStatus(low, "429"))
            {
                reasonCode = "usage_limit";
                noticeRu = "Достигнут лимит использования CLI — переключено на резервный ИИ";
                defaultCooldownSec = DefaultQuotaCooldownSec;
                return reasonCode;
            }

            return string.Empty;
        }

        private static bool HasParsableResetTime(string rawError)
        {
            int parsedSec;
            return TryParseResetTimeSeconds(rawError, DateTime.Now, out parsedSec) && parsedSec > 0;
        }

        private static bool IsFatalCliErrorMessage(string rawError)
        {
            string code;
            string notice;
            int cooldown;
            return !string.IsNullOrEmpty(ClassifyCliFatalError(rawError, out code, out notice, out cooldown));
        }

        private static bool ContainsExplicitHttpErrorStatus(string lowerText, string code)
        {
            if (string.IsNullOrEmpty(lowerText) || string.IsNullOrEmpty(code)) return false;
            if (string.Equals(lowerText, code, StringComparison.Ordinal)) return true;

            string[] prefixes = new string[]
            {
                "http " + code,
                "http/" + code,
                "http/1.0 " + code,
                "http/1.1 " + code,
                "http/2 " + code,
                "http_" + code,
                "status " + code,
                "status: " + code,
                "status:" + code,
                "status=" + code,
                "statuscode " + code,
                "statuscode: " + code,
                "statuscode=" + code,
                "httpstatuscode\":" + code,
                "httpstatuscode\": " + code,
                "code " + code,
                "code: " + code,
                "code=" + code,
                "error " + code,
                "error: " + code,
                "error_" + code,
                code + " unauthorized",
                code + " forbidden",
                code + " payment",
                code + " too many"
            };

            for (int i = 0; i < prefixes.Length; i++)
            {
                int found = lowerText.IndexOf(prefixes[i], StringComparison.Ordinal);
                if (found < 0) continue;
                int after = found + prefixes[i].Length;
                if (after >= lowerText.Length || !char.IsDigit(lowerText[after]))
                {
                    return true;
                }
            }
            return false;
        }

        private static string ExtractBestFatalOrErrorLine(string text, int maxLen)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            string bestErrorLine = string.Empty;
            string firstNonWarning = string.Empty;

            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i].Trim();
                if (ln.Length == 0) continue;

                string rc;
                string nr;
                int cd;
                if (!string.IsNullOrEmpty(ClassifyCliFatalError(ln, out rc, out nr, out cd)))
                {
                    return ln.Length > maxLen ? ln.Substring(0, maxLen) : ln;
                }

                string low = ln.ToLowerInvariant();
                bool isWarning = low.StartsWith("warning:", StringComparison.Ordinal) ||
                                 low.StartsWith("warn:", StringComparison.Ordinal) ||
                                 low.StartsWith("warn ", StringComparison.Ordinal);
                if (!isWarning && string.IsNullOrEmpty(firstNonWarning))
                {
                    firstNonWarning = ln;
                }
                if (string.IsNullOrEmpty(bestErrorLine) && !isWarning &&
                    (low.IndexOf("error", StringComparison.Ordinal) >= 0 ||
                     low.IndexOf("failed", StringComparison.Ordinal) >= 0 ||
                     low.IndexOf("exceeded", StringComparison.Ordinal) >= 0))
                {
                    bestErrorLine = ln;
                }
            }

            string chosen = !string.IsNullOrEmpty(bestErrorLine)
                ? bestErrorLine
                : (!string.IsNullOrEmpty(firstNonWarning) ? firstNonWarning : FirstLineOrTrim(text, maxLen));
            return chosen.Length > maxLen ? chosen.Substring(0, maxLen) : chosen;
        }

        private static string NormalizeBridgeKey(string bridgeName)
        {
            string b = (bridgeName ?? string.Empty).Trim().ToLowerInvariant();
            if (b == "claude" || b == BridgeClaude) return BridgeClaude;
            if (b == "codex" || b == BridgeCodex) return BridgeCodex;
            return b;
        }

        private static string FormatBridgeDisplayName(string normalizedBridgeKey)
        {
            if (string.Equals(normalizedBridgeKey, BridgeClaude, StringComparison.OrdinalIgnoreCase))
            {
                return "Claude CLI";
            }
            if (string.Equals(normalizedBridgeKey, BridgeCodex, StringComparison.OrdinalIgnoreCase))
            {
                return "Codex CLI";
            }
            return string.IsNullOrEmpty(normalizedBridgeKey) ? "CLI" : normalizedBridgeKey;
        }

        private static string BuildBridgeScopedNoticeRu(string displayName, string reasonCode, string baseNoticeRu, int parsedResetSec)
        {
            if (string.Equals(reasonCode, "transient_timeout", StringComparison.Ordinal))
            {
                return displayName + " не отвечает — переключено на резерв (повтор через ~1 мин)";
            }
            if (string.Equals(reasonCode, "billing_past_due", StringComparison.Ordinal))
            {
                return displayName + ": оплата подписки просрочена — переключено на резервный ИИ";
            }
            if (string.Equals(reasonCode, "auth_required", StringComparison.Ordinal))
            {
                return displayName + ": требуется вход в аккаунт — переключено на резервный ИИ";
            }
            if (string.Equals(reasonCode, "usage_limit", StringComparison.Ordinal))
            {
                if (parsedResetSec > 0)
                {
                    return displayName + ": достигнут лимит (повтор через ~" + FormatCooldownDurationRu(parsedResetSec) + ") — переключено на резервный ИИ";
                }
                return displayName + ": достигнут лимит использования — переключено на резервный ИИ";
            }
            if (!string.IsNullOrEmpty(baseNoticeRu))
            {
                return baseNoticeRu.StartsWith(displayName, StringComparison.OrdinalIgnoreCase)
                    ? baseNoticeRu
                    : (displayName + ": " + baseNoticeRu);
            }
            return displayName + ": временно недоступен — переключено на резервный ИИ";
        }

        private static string FormatCooldownDurationRu(int seconds)
        {
            if (seconds < 60)
            {
                return seconds.ToString(CultureInfo.InvariantCulture) + " сек";
            }
            int totalMin = (seconds + 59) / 60;
            if (totalMin < 60)
            {
                return totalMin.ToString(CultureInfo.InvariantCulture) + " мин";
            }
            int hours = totalMin / 60;
            int remMin = totalMin % 60;
            if (remMin == 0)
            {
                return hours.ToString(CultureInfo.InvariantCulture) + " ч";
            }
            return hours.ToString(CultureInfo.InvariantCulture) + " ч " + remMin.ToString(CultureInfo.InvariantCulture) + " мин";
        }

        private static void RetireWarmWorkersForBridge(string normalizedBridgeKey)
        {
            WarmClaudeWorker claudeActive = null;
            WarmClaudeWorker claudeStandby = null;
            WarmCodexAppServerWorker codexActive = null;
            WarmCodexAppServerWorker codexStandby = null;
            CancellationTokenSource codexCtsToCancel = null;

            lock (WarmPoolLock)
            {
                if (string.Equals(normalizedBridgeKey, BridgeClaude, StringComparison.OrdinalIgnoreCase))
                {
                    claudeActive = _activeClaudeWorker;
                    claudeStandby = _standbyClaudeWorker;
                    _activeClaudeWorker = null;
                    _standbyClaudeWorker = null;
                }
                else if (string.Equals(normalizedBridgeKey, BridgeCodex, StringComparison.OrdinalIgnoreCase))
                {
                    codexActive = _activeCodexWorker;
                    codexStandby = _standbyCodexWorker;
                    _activeCodexWorker = null;
                    _standbyCodexWorker = null;
                    codexCtsToCancel = _codexStandbyCts;
                    _codexStandbyCts = null;
                }
            }

            if (codexCtsToCancel != null)
            {
                try { codexCtsToCancel.Cancel(); } catch { }
            }
            if (claudeActive != null) claudeActive.RetireAsync();
            if (claudeStandby != null) claudeStandby.RetireAsync();
            if (codexActive != null) codexActive.RetireAsync();
            if (codexStandby != null) codexStandby.RetireAsync();
        }

        public static string ResolveClaudeExecutable()
        {
            string appData = SafeGetFolderPath(Environment.SpecialFolder.ApplicationData);
            string localAppData = SafeGetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string userProfile = SafeGetFolderPath(Environment.SpecialFolder.UserProfile);

            var candidates = new List<string>(8);
            if (!string.IsNullOrEmpty(appData))
            {
                candidates.Add(Path.Combine(appData, @"npm\node_modules\@anthropic-ai\claude-code\bin\claude.exe"));
            }
            if (!string.IsNullOrEmpty(localAppData))
            {
                candidates.Add(Path.Combine(localAppData, @"Programs\claude\claude.exe"));
                candidates.Add(Path.Combine(localAppData, @"Programs\claude-code\claude.exe"));
            }
            if (!string.IsNullOrEmpty(userProfile))
            {
                candidates.Add(Path.Combine(userProfile, @".local\bin\claude.exe"));
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                if (IsUsableExecutableFile(candidates[i]))
                {
                    return candidates[i];
                }
            }

            string fromPathExe = FindOnPath("claude.exe");
            if (!string.IsNullOrEmpty(fromPathExe))
            {
                return fromPathExe;
            }

            string fromPathCmd = FindOnPath("claude.cmd");
            if (!string.IsNullOrEmpty(fromPathCmd))
            {
                string cmdDir = Path.GetDirectoryName(fromPathCmd);
                if (!string.IsNullOrEmpty(cmdDir))
                {
                    string nativeBesideCmd = Path.Combine(cmdDir, @"node_modules\@anthropic-ai\claude-code\bin\claude.exe");
                    if (IsUsableExecutableFile(nativeBesideCmd))
                    {
                        return nativeBesideCmd;
                    }
                }
                string directExe;
                string prependedArg;
                if (TryResolveCmdShimToDirectTarget(fromPathCmd, out directExe, out prependedArg))
                {
                    return string.IsNullOrEmpty(prependedArg) ? directExe : fromPathCmd;
                }
            }

            return string.Empty;
        }

        public static string ResolveCodexExecutable()
        {
            string appData = SafeGetFolderPath(Environment.SpecialFolder.ApplicationData);
            string localAppData = SafeGetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string userProfile = SafeGetFolderPath(Environment.SpecialFolder.UserProfile);

            var candidates = new List<string>(10);
            if (!string.IsNullOrEmpty(appData))
            {
                candidates.Add(Path.Combine(appData, @"npm\node_modules\@openai\codex\bin\codex.exe"));
                candidates.Add(Path.Combine(appData, @"npm\node_modules\@openai\codex\vendor\x86_64-pc-windows-msvc\codex\codex.exe"));
                candidates.Add(Path.Combine(appData, @"npm\node_modules\@openai\codex-win32-x64\vendor\x86_64-pc-windows-msvc\codex\codex.exe"));
            }
            if (!string.IsNullOrEmpty(userProfile))
            {
                candidates.Add(Path.Combine(userProfile, @".cargo\bin\codex.exe"));
                candidates.Add(Path.Combine(userProfile, @".local\bin\codex.exe"));
            }
            if (!string.IsNullOrEmpty(localAppData))
            {
                candidates.Add(Path.Combine(localAppData, @"Programs\codex\codex.exe"));
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                if (IsUsableExecutableFile(candidates[i]))
                {
                    return candidates[i];
                }
            }

            string fromPathExe = FindOnPath("codex.exe");
            if (!string.IsNullOrEmpty(fromPathExe))
            {
                return fromPathExe;
            }

            string fromWindowsApps = ResolveWindowsAppsCodexExecutable();
            if (!string.IsNullOrEmpty(fromWindowsApps))
            {
                return fromWindowsApps;
            }

            string fromPathCmd = FindOnPath("codex.cmd");
            if (!string.IsNullOrEmpty(fromPathCmd))
            {
                string cmdDir = Path.GetDirectoryName(fromPathCmd);
                if (!string.IsNullOrEmpty(cmdDir))
                {
                    string native1 = Path.Combine(cmdDir, @"node_modules\@openai\codex\bin\codex.exe");
                    if (IsUsableExecutableFile(native1)) return native1;
                    string native2 = Path.Combine(cmdDir, @"node_modules\@openai\codex\vendor\x86_64-pc-windows-msvc\codex\codex.exe");
                    if (IsUsableExecutableFile(native2)) return native2;
                }
                string directExe;
                string prependedArg;
                if (TryResolveCmdShimToDirectTarget(fromPathCmd, out directExe, out prependedArg))
                {
                    return string.IsNullOrEmpty(prependedArg) ? directExe : fromPathCmd;
                }
            }

            return string.Empty;
        }

        // Pure Registry / FS discovery for Microsoft Store / MSIX OpenAI.Codex_*\app\resources\codex.exe
        internal static string ResolveWindowsAppsCodexExecutable()
        {
            var foundCandidates = new List<KeyValuePair<Version, string>>(4);

            // 1. Registry AppModel package repository (works without admin rights even when WindowsApps dir listing is ACL-restricted)
            try
            {
                const string packagesKeyPath = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
                using (RegistryKey packagesKey = Registry.CurrentUser.OpenSubKey(packagesKeyPath, false))
                {
                    if (packagesKey != null)
                    {
                        string[] subKeys = packagesKey.GetSubKeyNames();
                        for (int i = 0; i < subKeys.Length; i++)
                        {
                            string pkgName = subKeys[i];
                            if (string.IsNullOrEmpty(pkgName) ||
                                !pkgName.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            try
                            {
                                using (RegistryKey pkgKey = packagesKey.OpenSubKey(pkgName, false))
                                {
                                    if (pkgKey == null) continue;
                                    string rootFolder = pkgKey.GetValue("PackageRootFolder") as string;
                                    if (string.IsNullOrWhiteSpace(rootFolder)) continue;

                                    string exeCandidate = FindCodexCliInsidePackageRoot(rootFolder.Trim());
                                    if (!string.IsNullOrEmpty(exeCandidate))
                                    {
                                        foundCandidates.Add(new KeyValuePair<Version, string>(
                                            ParseMsixPackageVersion(pkgName),
                                            exeCandidate));
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }

            if (foundCandidates.Count > 0)
            {
                return PickHighestVersionCandidate(foundCandidates);
            }

            // 2. Filesystem fallback: %ProgramFiles%\WindowsApps\OpenAI.Codex_*\app\resources\codex.exe
            try
            {
                string programFiles = SafeGetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!string.IsNullOrEmpty(programFiles))
                {
                    string windowsAppsDir = Path.Combine(programFiles, "WindowsApps");
                    if (Directory.Exists(windowsAppsDir))
                    {
                        string[] dirs = Directory.GetDirectories(windowsAppsDir, "OpenAI.Codex_*");
                        for (int i = 0; i < dirs.Length; i++)
                        {
                            string dir = dirs[i];
                            string exeCandidate = FindCodexCliInsidePackageRoot(dir);
                            if (!string.IsNullOrEmpty(exeCandidate))
                            {
                                string folderName = Path.GetFileName(dir) ?? string.Empty;
                                foundCandidates.Add(new KeyValuePair<Version, string>(
                                    ParseMsixPackageVersion(folderName),
                                    exeCandidate));
                            }
                        }
                    }
                }
            }
            catch { }

            if (foundCandidates.Count > 0)
            {
                return PickHighestVersionCandidate(foundCandidates);
            }

            return string.Empty;
        }

        internal static bool IsCodexAppServerSupported()
        {
            string exe = ResolveCodexExecutable();
            if (string.IsNullOrEmpty(exe)) return false;

            lock (CacheLock)
            {
                if (!string.IsNullOrEmpty(_cachedAppServerExe) &&
                    string.Equals(_cachedAppServerExe, exe, StringComparison.OrdinalIgnoreCase))
                {
                    return _cachedAppServerSupported;
                }
            }

            bool supported = false;
            try
            {
                string sandboxDir = EnsureIsolatedSandboxDir();
                ProcessRunResult helpRes = RunSubprocessWithJobObject(
                    exe,
                    "app-server --help",
                    sandboxDir,
                    null,
                    BridgeCodex,
                    5000,
                    CancellationToken.None);

                if (helpRes != null && helpRes.Started && !helpRes.TimedOut && helpRes.ExitCode == 0)
                {
                    string combined = (helpRes.StdOut ?? string.Empty) + "\n" + (helpRes.StdErr ?? string.Empty);
                    supported = combined.IndexOf("--stdio", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch
            {
                supported = false;
            }

            lock (CacheLock)
            {
                _cachedAppServerExe = exe;
                _cachedAppServerSupported = supported;
            }

            return supported;
        }

        private static string FindCodexCliInsidePackageRoot(string packageRoot)
        {
            if (string.IsNullOrWhiteSpace(packageRoot)) return string.Empty;
            string primary = Path.Combine(packageRoot, @"app\resources\codex.exe");
            if (IsUsableExecutableFile(primary)) return primary;
            string secondary = Path.Combine(packageRoot, @"resources\codex.exe");
            if (IsUsableExecutableFile(secondary)) return secondary;
            return string.Empty;
        }

        private static Version ParseMsixPackageVersion(string packageFolderName)
        {
            if (string.IsNullOrWhiteSpace(packageFolderName)) return new Version(0, 0, 0, 0);
            string[] parts = packageFolderName.Split('_');
            if (parts.Length >= 2)
            {
                Version parsed;
                if (Version.TryParse(parts[1], out parsed))
                {
                    return parsed;
                }
            }
            return new Version(0, 0, 0, 0);
        }

        private static string PickHighestVersionCandidate(List<KeyValuePair<Version, string>> candidates)
        {
            if (candidates == null || candidates.Count == 0) return string.Empty;
            int bestIdx = 0;
            for (int i = 1; i < candidates.Count; i++)
            {
                int cmp = candidates[i].Key.CompareTo(candidates[bestIdx].Key);
                if (cmp > 0 || (cmp == 0 && string.CompareOrdinal(candidates[i].Value, candidates[bestIdx].Value) > 0))
                {
                    bestIdx = i;
                }
            }
            return candidates[bestIdx].Value;
        }

        public static CliBridgeStatus ProbeClaudeCodeCli()
        {
            var status = new CliBridgeStatus();
            status.Name = BridgeClaude;
            status.Installed = false;
            status.LoggedIn = false;
            status.ExecutablePath = string.Empty;
            status.Version = string.Empty;
            status.SummaryRu = "Claude Code CLI не найден в системе";

            string exe = ResolveClaudeExecutable();
            if (string.IsNullOrEmpty(exe))
            {
                UpdateCachedStatus(BridgeClaude, status);
                return status;
            }

            status.Installed = true;
            status.ExecutablePath = exe;

            string sandboxDir = EnsureIsolatedSandboxDir();

            // Run --version and auth status in parallel so Windows cold startup latency (~5-8s) is paid once, not twice.
            ProcessRunResult verRes = null;
            using (var verDone = new ManualResetEvent(false))
            {
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        verRes = RunSubprocessWithJobObject(
                            exe,
                            "--version",
                            sandboxDir,
                            null,
                            BridgeClaude,
                            ProbeTimeoutMs,
                            CancellationToken.None);
                    }
                    catch { }
                    finally
                    {
                        try { verDone.Set(); } catch { }
                    }
                });

                // Official auth status probe (ZERO scraping of local auth/credential files!)
                ProcessRunResult authRes = RunSubprocessWithJobObject(
                    exe,
                    "auth status",
                    sandboxDir,
                    null,
                    BridgeClaude,
                    ProbeTimeoutMs,
                    CancellationToken.None);

                verDone.WaitOne(ProbeTimeoutMs);

                if (verRes != null && verRes.Started && !verRes.TimedOut && verRes.ExitCode == 0)
                {
                    status.Version = ExtractVersionToken(verRes.StdOut);
                }

                bool loggedIn = false;
                string subPlan = string.Empty;
                if (authRes.Started && !authRes.TimedOut)
                {
                    loggedIn = ParseClaudeAuthStatus(authRes.StdOut, authRes.StdErr, authRes.ExitCode);
                    subPlan = ExtractClaudeSubscriptionBadge(authRes.StdOut);
                }
                else if (authRes.TimedOut)
                {
                    TrayLogger.Log("CLI_PROBE_TIMEOUT bridge=claude_cli timeout_ms=" + ProbeTimeoutMs);
                }

                status.LoggedIn = loggedIn;
                string meta = string.Empty;
                if (!string.IsNullOrEmpty(subPlan) && !string.IsNullOrEmpty(status.Version))
                {
                    meta = " (" + subPlan + ", v" + status.Version + ")";
                }
                else if (!string.IsNullOrEmpty(subPlan))
                {
                    meta = " (" + subPlan + ")";
                }
                else if (!string.IsNullOrEmpty(status.Version))
                {
                    meta = " (v" + status.Version + ")";
                }

                if (loggedIn)
                {
                    status.SummaryRu = "Claude Code CLI подключён" + meta;
                }
                else if (authRes.TimedOut)
                {
                    status.SummaryRu = "Claude Code найден" + meta + ", проверка входа не успела завершиться (нажмите «Проверить»)";
                }
                else
                {
                    status.SummaryRu = "Claude Code найден" + meta + ", но вход не выполнен (запустите claude auth login --claudeai)";
                }
            }

            UpdateCachedStatus(BridgeClaude, status);
            return status;
        }

        public static CliBridgeStatus ProbeCodexCli()
        {
            var status = new CliBridgeStatus();
            status.Name = BridgeCodex;
            status.Installed = false;
            status.LoggedIn = false;
            status.ExecutablePath = string.Empty;
            status.Version = string.Empty;
            status.SummaryRu = "OpenAI Codex CLI не найден в системе";

            string exe = ResolveCodexExecutable();
            if (string.IsNullOrEmpty(exe))
            {
                UpdateCachedStatus(BridgeCodex, status);
                return status;
            }

            status.Installed = true;
            status.ExecutablePath = exe;

            string sandboxDir = EnsureIsolatedSandboxDir();

            ProcessRunResult verRes = RunSubprocessWithJobObject(
                exe,
                "--version",
                sandboxDir,
                null,
                BridgeCodex,
                ProbeTimeoutMs,
                CancellationToken.None);
            if (verRes.Started && !verRes.TimedOut && verRes.ExitCode == 0)
            {
                status.Version = ExtractVersionToken(verRes.StdOut);
            }

            // Official auth status probe (ZERO scraping of local auth/credential files!)
            ProcessRunResult authRes = RunSubprocessWithJobObject(
                exe,
                "login status",
                sandboxDir,
                null,
                BridgeCodex,
                ProbeTimeoutMs,
                CancellationToken.None);

            bool loggedIn = false;
            if (authRes.Started && !authRes.TimedOut)
            {
                loggedIn = ParseCodexLoginStatus(authRes.StdOut, authRes.StdErr, authRes.ExitCode);
            }

            status.LoggedIn = loggedIn;
            string verSuffix = string.IsNullOrEmpty(status.Version) ? string.Empty : (" (v" + status.Version + ")");
            if (loggedIn)
            {
                status.SummaryRu = "OpenAI Codex CLI подключён" + verSuffix;
            }
            else
            {
                status.SummaryRu = "Codex CLI найден" + verSuffix + ", но вход не выполнен (запустите codex login)";
            }

            UpdateCachedStatus(BridgeCodex, status);
            return status;
        }

        internal static CliBridgeStatus GetCachedOrProbeStatus(string bridgeName, bool allowLiveProbe)
        {
            bool isClaude = string.Equals(bridgeName, BridgeClaude, StringComparison.OrdinalIgnoreCase);
            ulong now = NativeMethods.GetTickCount64();

            lock (CacheLock)
            {
                CliBridgeStatus cached = isClaude ? _cachedClaudeStatus : _cachedCodexStatus;
                ulong tick = isClaude ? _cachedClaudeTick : _cachedCodexTick;
                ulong ttl = (cached != null && cached.LoggedIn) ? StatusCachePositiveTtlMs : StatusCacheTtlMs;
                if (cached != null && now >= tick && (now - tick) < ttl)
                {
                    return CloneStatus(cached);
                }
            }

            if (!allowLiveProbe)
            {
                // Fast non-blocking filesystem check for UI badges
                string exe = isClaude ? ResolveClaudeExecutable() : ResolveCodexExecutable();
                var quick = new CliBridgeStatus();
                quick.Name = isClaude ? BridgeClaude : BridgeCodex;
                quick.Installed = !string.IsNullOrEmpty(exe);
                quick.LoggedIn = false;
                quick.ExecutablePath = exe;
                quick.Version = string.Empty;
                quick.SummaryRu = quick.Installed ? "Найден (проверка входа…)" : "Не найден";
                return quick;
            }

            return isClaude ? ProbeClaudeCodeCli() : ProbeCodexCli();
        }

        // Builds safe Claude Code CLI arguments:
        // - NEVER passes --bare (which disables OAuth subscription auth!).
        // - Uses --safe-mode + --tools "" + --no-session-persistence + stream-json I/O.
        public static string BuildClaudeCliArguments(string model, string jsonSchemaPath)
        {
            string safeModel = SanitizeModelToken(model, "sonnet");
            var sb = new StringBuilder(320);
            sb.Append("-p --safe-mode --no-session-persistence --tools \"\" ");
            sb.Append("--permission-mode dontAsk --permission-prompts none ");
            sb.Append("--strict-mcp-config --disable-slash-commands --no-chrome ");
            sb.Append("--input-format stream-json --output-format stream-json --verbose ");
            sb.Append("--model ").Append(safeModel);

            if (!string.IsNullOrWhiteSpace(jsonSchemaPath))
            {
                string trimmed = jsonSchemaPath.Trim();
                string schemaArgValue = trimmed;

                // Claude CLI --json-schema accepts a JSON Schema string; if caller passed an existing file path,
                // read its contents cleanly, otherwise pass the trimmed JSON/path safely escaped.
                if (!trimmed.StartsWith("{", StringComparison.Ordinal))
                {
                    try
                    {
                        if (File.Exists(trimmed) && !SecurityPolicy.IsReparsePointPath(trimmed))
                        {
                            string fileContent = File.ReadAllText(trimmed, Utf8NoBom);
                            if (!string.IsNullOrWhiteSpace(fileContent))
                            {
                                schemaArgValue = fileContent.Trim();
                            }
                        }
                    }
                    catch { }
                }

                sb.Append(" --json-schema ").Append(QuoteWin32Arg(schemaArgValue));
            }

            return sb.ToString();
        }

        // Builds safe OpenAI Codex CLI arguments:
        // codex exec --json --skip-git-repo-check --sandbox read-only --model <model> -i <isolated_jpg> --output-schema <schema.json> -
        public static string BuildCodexCliArguments(string model, string imagePath, string schemaPath)
        {
            string safeModel = SanitizeModelToken(model, "gpt-5.1");
            var sb = new StringBuilder(320);
            sb.Append("exec --json --skip-git-repo-check --sandbox read-only");
            if (!string.IsNullOrEmpty(safeModel))
            {
                sb.Append(" --model ").Append(safeModel);
            }
            if (!string.IsNullOrWhiteSpace(imagePath))
            {
                sb.Append(" -i ").Append(QuoteWin32Arg(imagePath.Trim()));
            }
            if (!string.IsNullOrWhiteSpace(schemaPath))
            {
                sb.Append(" --output-schema ").Append(QuoteWin32Arg(schemaPath.Trim()));
            }
            sb.Append(" -");
            return sb.ToString();
        }

        // Builds fast warm persistent Claude Code CLI arguments (no --json-schema double-turn penalty,
        // uses --system-prompt-snapshot on for 95% Anthropic Prompt Cache hits across steps).
        internal static string BuildClaudeWarmStreamArguments(string model, string effort, string compactSystemPrompt)
        {
            string safeModel = SanitizeModelToken(model, "claude-sonnet-5-6");
            string safeEffort = SanitizeEffortToken(effort);
            var sb = new StringBuilder(compactSystemPrompt != null ? (compactSystemPrompt.Length + 384) : 384);
            sb.Append("-p --safe-mode --no-session-persistence --tools \"\" ");
            sb.Append("--permission-mode dontAsk --permission-prompts none ");
            sb.Append("--strict-mcp-config --disable-slash-commands --no-chrome ");
            sb.Append("--input-format stream-json --output-format stream-json --verbose ");
            sb.Append("--system-prompt-snapshot on ");
            sb.Append("--model ").Append(safeModel).Append(" --effort ").Append(safeEffort);

            if (!string.IsNullOrWhiteSpace(compactSystemPrompt))
            {
                string cleanSys = compactSystemPrompt.Replace("\r\n", "\n").Replace('\r', '\n');
                sb.Append(" --system-prompt ").Append(QuoteWin32Arg(cleanSys));
            }
            return sb.ToString();
        }

        internal static string EnsureV15CompactCliInstructions(string compactSystemPrompt)
        {
            string text = (compactSystemPrompt ?? string.Empty).Trim();
            if (text.IndexOf(SchemaTranslator.V15CompactCliLawsMarker, StringComparison.Ordinal) >= 0)
            {
                return text;
            }
            if (text.Length == 0)
            {
                return SchemaTranslator.V15CompactCliLawsBlock;
            }
            return text + "\n" + SchemaTranslator.V15CompactCliLawsBlock;
        }

        internal static string BuildCompactCliSystemPromptForBridge(string systemPrompt, List<object> geminiTools)
        {
            string compactSys = SchemaTranslator.BuildCompactCliSystemPrompt(
                systemPrompt,
                geminiTools,
                CompactSystemPromptMaxChars);
            return EnsureV15CompactCliInstructions(compactSys);
        }

        public static void PrewarmClaudeStandbyAsync(string systemPrompt, List<object> geminiTools, string modelOverride)
        {
            if (IsCliTestMode()) return;

            string cbReason;
            string cbNotice;
            int cbRemaining;
            if (IsBridgeOnCircuitCooldown(BridgeClaude, out cbReason, out cbNotice, out cbRemaining))
            {
                return;
            }

            string model = ProviderRouter.SelectSmartModelForProvider(BridgeClaude, "subscription", AiWorkload.DeepVisionGround, modelOverride);
            string compactSys = BuildCompactCliSystemPromptForBridge(systemPrompt, geminiTools);
            string sysHash = ComputeShortSha256(compactSys);

            lock (WarmPoolLock)
            {
                if (_shutdownRequested) return;
                _lastPrewarmSysPrompt = compactSys;
                _lastPrewarmSysHash = sysHash;
                _lastPrewarmModel = model;
                _lastPrewarmEffort = "low";
            }

            EnsureStandbyClaudeWorkerInBackground(model, "low", compactSys, sysHash);
        }

        public static void TryPrewarmCodexStandbyIfConfigured(UserSettings settings)
        {
            if (IsCliTestMode()) return;
            if (settings == null || !settings.EnableCodexCliBridge) return;

            string strategy = (settings.ActiveProviderStrategy ?? "auto").Trim().ToLowerInvariant();
            bool explicitCodexOrHybrid =
                strategy == BridgeCodex ||
                strategy == "hybrid_fast_deep" ||
                strategy == "hybrid" ||
                strategy == "fast_deep";
            if (!explicitCodexOrHybrid && strategy != "auto")
            {
                return;
            }

            string cbReason;
            string cbNotice;
            int cbRemaining;
            if (IsBridgeOnCircuitCooldown(BridgeCodex, out cbReason, out cbNotice, out cbRemaining))
            {
                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "PREWARM_CODEX_CIRCUIT_SKIP reason={0} remaining_sec={1}",
                    cbReason ?? "tripped",
                    cbRemaining));
                return;
            }

            ulong nowTick = NativeMethods.GetTickCount64();
            lock (CacheLock)
            {
                if (_codexAppServerBackoffUntilTick > nowTick)
                {
                    return;
                }
            }

            string exeCheck = ResolveCodexExecutable();
            if (string.IsNullOrEmpty(exeCheck))
            {
                return;
            }

            lock (WarmPoolLock)
            {
                _codexBridgeActivated = true;
            }

            TriggerCodexStandbyPrewarmAsync(!explicitCodexOrHybrid);
        }

        internal static void TriggerCodexStandbyPrewarmAsync(bool requireLoginProbe)
        {
            EnsureStandbyCodexWorkerInBackground(requireLoginProbe);
        }

        internal static void EnsureCodexStandbyWarming()
        {
            EnsureStandbyCodexWorkerInBackground(false);
        }

        private static void EnsureStandbyCodexWorkerInBackground(bool requireLoginProbe)
        {
            if (IsCliTestMode()) return;

            string cbReason;
            string cbNotice;
            int cbRemaining;
            if (IsBridgeOnCircuitCooldown(BridgeCodex, out cbReason, out cbNotice, out cbRemaining))
            {
                return;
            }

            ulong nowTick = NativeMethods.GetTickCount64();
            lock (CacheLock)
            {
                if (_codexAppServerBackoffUntilTick > nowTick)
                {
                    return;
                }
            }

            lock (WarmPoolLock)
            {
                if (_shutdownRequested || _codexStandbySpawning) return;

                // Already have a healthy warm standby ready for <150ms promotion
                if (_standbyCodexWorker != null &&
                    _standbyCodexWorker.IsAlive &&
                    !_standbyCodexWorker.IsExpired(StandbyMaxIdleMs))
                {
                    return;
                }

                _codexStandbySpawning = true;
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                WarmCodexAppServerWorker spawned = null;
                WarmCodexAppServerWorker oldStandby = null;
                CancellationTokenSource myCts = new CancellationTokenSource();
                bool cancelledBeforeStart = false;

                lock (WarmPoolLock)
                {
                    if (_shutdownRequested)
                    {
                        cancelledBeforeStart = true;
                    }
                    else
                    {
                        _codexStandbyCts = myCts;
                    }
                }

                try
                {
                    if (cancelledBeforeStart) return;

                    string bgReason;
                    string bgNotice;
                    int bgRemaining;
                    if (IsBridgeOnCircuitCooldown(BridgeCodex, out bgReason, out bgNotice, out bgRemaining))
                    {
                        return;
                    }

                    string exe = ResolveCodexExecutable();
                    if (string.IsNullOrEmpty(exe)) return;
                    if (!IsCodexAppServerSupported()) return;

                    if (requireLoginProbe)
                    {
                        CliBridgeStatus st = GetCachedOrProbeStatus(BridgeCodex, true);
                        if (st == null || !st.Installed || !st.LoggedIn)
                        {
                            return;
                        }
                    }

                    if (myCts.IsCancellationRequested) return;

                    string sandboxDir = EnsureIsolatedSandboxDir();
                    if (string.IsNullOrEmpty(sandboxDir)) return;

                    bool isFatal;
                    string launchErr;
                    spawned = WarmCodexAppServerWorker.TrySpawnInitializedProcessOnly(
                        exe,
                        sandboxDir,
                        CodexAppServerHandshakeTimeoutMs,
                        myCts.Token,
                        out isFatal,
                        out launchErr);

                    if (spawned != null)
                    {
                        TrayLogger.Log("CLI_STANDBY_WARMED bridge=codex_cli pid=" + spawned.ProcessId.ToString(CultureInfo.InvariantCulture));
                    }
                    else if (!myCts.IsCancellationRequested)
                    {
                        TrayLogger.Log(string.Format(
                            CultureInfo.InvariantCulture,
                            "CLI_STANDBY_WARM_ERR bridge=codex_cli fatal={0} err={1}",
                            isFatal,
                            SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(launchErr, 180))));
                    }
                }
                catch (Exception ex)
                {
                    TrayLogger.Log("CLI_STANDBY_WARM_ERR bridge=codex_cli ex=" + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                }
                finally
                {
                    string finReason;
                    string finNotice;
                    int finRemaining;
                    bool trippedNow = IsBridgeOnCircuitCooldown(BridgeCodex, out finReason, out finNotice, out finRemaining);
                    bool killImmediately = false;

                    lock (WarmPoolLock)
                    {
                        _codexStandbySpawning = false;
                        if (object.ReferenceEquals(_codexStandbyCts, myCts))
                        {
                            _codexStandbyCts = null;
                        }
                        if (_shutdownRequested || trippedNow || myCts.IsCancellationRequested)
                        {
                            oldStandby = spawned;
                            killImmediately = _shutdownRequested;
                        }
                        else if (spawned != null)
                        {
                            oldStandby = _standbyCodexWorker;
                            _standbyCodexWorker = spawned;
                        }
                    }

                    try { myCts.Dispose(); } catch { }

                    if (oldStandby != null)
                    {
                        if (killImmediately)
                        {
                            oldStandby.KillImmediate();
                        }
                        else
                        {
                            oldStandby.RetireAsync();
                        }
                    }
                }
            });
        }

        public static void ResetWarmClaudeSession(bool prewarmNext)
        {
            WarmClaudeWorker toRetire = null;
            WarmCodexAppServerWorker codexToRetire = null;
            string preModel;
            string preEffort;
            string preSys;
            string preHash;
            bool shouldPrewarm = false;
            bool shouldPrewarmCodex = false;

            string cbReason;
            string cbNotice;
            int cbRemaining;
            bool claudeTripped = IsBridgeOnCircuitCooldown(BridgeClaude, out cbReason, out cbNotice, out cbRemaining);
            bool codexTripped = IsBridgeOnCircuitCooldown(BridgeCodex, out cbReason, out cbNotice, out cbRemaining);

            lock (WarmPoolLock)
            {
                toRetire = _activeClaudeWorker;
                _activeClaudeWorker = null;
                if (_activeCodexWorker != null)
                {
                    if (!_activeCodexWorker.IsAlive || ShouldRotateWarmCodexProcess(_activeCodexWorker.TurnsUsed))
                    {
                        codexToRetire = _activeCodexWorker;
                        _activeCodexWorker = null;
                        shouldPrewarmCodex = prewarmNext && !codexTripped && !_shutdownRequested && _standbyCodexWorker == null;
                    }
                    else
                    {
                        _activeCodexWorker.ForceNewThreadOnNextTurn = true;
                        _activeCodexWorker.LastConsumedContentCount = 0;
                        if (prewarmNext && !codexTripped && !_shutdownRequested && _standbyCodexWorker == null)
                        {
                            shouldPrewarmCodex = true;
                        }
                    }
                }
                else if (_codexBridgeActivated && prewarmNext && !codexTripped && !_shutdownRequested && _standbyCodexWorker == null)
                {
                    shouldPrewarmCodex = true;
                }
                preModel = _lastPrewarmModel;
                preEffort = _lastPrewarmEffort;
                preSys = _lastPrewarmSysPrompt;
                preHash = _lastPrewarmSysHash;
                shouldPrewarm = prewarmNext && !claudeTripped && !_shutdownRequested && !string.IsNullOrEmpty(preSys) && _standbyClaudeWorker == null;
            }

            if (toRetire != null)
            {
                toRetire.RetireAsync();
            }
            if (codexToRetire != null)
            {
                codexToRetire.RetireAsync();
            }

            if (shouldPrewarm)
            {
                EnsureStandbyClaudeWorkerInBackground(preModel, preEffort, preSys, preHash);
            }
            if (shouldPrewarmCodex)
            {
                EnsureCodexStandbyWarming();
            }
        }

        internal static bool ShouldRotateWarmWorker(int turnsUsed, int lastCacheReadTokens)
        {
            return turnsUsed >= MaxWarmTurnsBeforeRotate ||
                   lastCacheReadTokens >= MaxWarmCacheReadTokensBeforeRotate;
        }

        internal static bool ShouldRotateWarmCodexProcess(int processTurnsUsed)
        {
            return processTurnsUsed >= MaxWarmCodexProcessTurns;
        }

        public static void ShutdownAllWarmWorkers()
        {
            WarmClaudeWorker active;
            WarmClaudeWorker standby;
            WarmCodexAppServerWorker codexActive;
            WarmCodexAppServerWorker codexStandby;
            CancellationTokenSource codexCtsToCancel;
            lock (WarmPoolLock)
            {
                _shutdownRequested = true;
                active = _activeClaudeWorker;
                standby = _standbyClaudeWorker;
                codexActive = _activeCodexWorker;
                codexStandby = _standbyCodexWorker;
                codexCtsToCancel = _codexStandbyCts;
                _activeClaudeWorker = null;
                _standbyClaudeWorker = null;
                _activeCodexWorker = null;
                _standbyCodexWorker = null;
                _codexStandbyCts = null;
            }
            if (codexCtsToCancel != null)
            {
                try { codexCtsToCancel.Cancel(); } catch { }
            }
            if (active != null) active.KillImmediate();
            if (standby != null) standby.KillImmediate();
            if (codexActive != null) codexActive.KillImmediate();
            if (codexStandby != null) codexStandby.KillImmediate();

            try
            {
                string sandboxDir = EnsureIsolatedSandboxDir();
                if (!string.IsNullOrEmpty(sandboxDir))
                {
                    SweepStaleSandboxTempFiles(sandboxDir, true);
                }
            }
            catch { }
        }

        public static Dictionary<string, object> TryExecuteTurn(
            string bridgeName,
            string systemPrompt,
            List<object> geminiContents,
            List<object> geminiTools,
            AiWorkload workload,
            int timeoutMs,
            CancellationToken cancel,
            out string usedModel,
            out long elapsedMs,
            out string errorDetail)
        {
            return TryExecuteTurn(
                bridgeName,
                systemPrompt,
                geminiContents,
                geminiTools,
                workload,
                string.Empty,
                timeoutMs,
                cancel,
                out usedModel,
                out elapsedMs,
                out errorDetail);
        }

        public static Dictionary<string, object> TryExecuteTurn(
            string bridgeName,
            string systemPrompt,
            List<object> geminiContents,
            List<object> geminiTools,
            AiWorkload workload,
            string modelOverride,
            int timeoutMs,
            CancellationToken cancel,
            out string usedModel,
            out long elapsedMs,
            out string errorDetail)
        {
            usedModel = string.Empty;
            elapsedMs = 0;
            errorDetail = string.Empty;

            if (cancel.IsCancellationRequested)
            {
                errorDetail = "cancelled";
                return null;
            }

            string cbReason;
            string cbNotice;
            int cbRemaining;
            if (IsBridgeOnCircuitCooldown(bridgeName, out cbReason, out cbNotice, out cbRemaining))
            {
                errorDetail = "cli_circuit_open:" + cbReason + " (retry_in_" + cbRemaining.ToString(CultureInfo.InvariantCulture) + "s)";
                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "CLI_CIRCUIT_BYPASS bridge={0} reason={1} remaining_s={2}",
                    NormalizeBridgeKey(bridgeName),
                    cbReason,
                    cbRemaining));
                return null;
            }

            int effectiveTimeout = timeoutMs > 0
                ? timeoutMs
                : (workload == AiWorkload.DeepVisionGround ? DefaultDeepTimeoutMs : DefaultFastTimeoutMs);

            if (string.Equals(bridgeName, BridgeClaude, StringComparison.OrdinalIgnoreCase))
            {
                return TryExecuteClaudeTurn(
                    systemPrompt,
                    geminiContents,
                    geminiTools,
                    workload,
                    modelOverride,
                    effectiveTimeout,
                    cancel,
                    out usedModel,
                    out elapsedMs,
                    out errorDetail);
            }

            if (string.Equals(bridgeName, BridgeCodex, StringComparison.OrdinalIgnoreCase))
            {
                return TryExecuteCodexTurn(
                    systemPrompt,
                    geminiContents,
                    geminiTools,
                    workload,
                    modelOverride,
                    effectiveTimeout,
                    cancel,
                    out usedModel,
                    out elapsedMs,
                    out errorDetail);
            }

            errorDetail = "unknown_cli_bridge";
            return null;
        }

        private static Dictionary<string, object> TryExecuteClaudeTurn(
            string systemPrompt,
            List<object> geminiContents,
            List<object> geminiTools,
            AiWorkload workload,
            string modelOverride,
            int timeoutMs,
            CancellationToken cancel,
            out string usedModel,
            out long elapsedMs,
            out string errorDetail)
        {
            usedModel = string.Empty;
            elapsedMs = 0;
            errorDetail = string.Empty;

            string cbReason;
            string cbNotice;
            int cbRemaining;
            if (IsBridgeOnCircuitCooldown(BridgeClaude, out cbReason, out cbNotice, out cbRemaining))
            {
                errorDetail = "cli_circuit_open:" + cbReason + " (retry_in_" + cbRemaining.ToString(CultureInfo.InvariantCulture) + "s)";
                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "CLI_CIRCUIT_BYPASS bridge={0} reason={1} remaining_s={2}",
                    BridgeClaude,
                    cbReason,
                    cbRemaining));
                return null;
            }

            string exe = ResolveClaudeExecutable();
            if (string.IsNullOrEmpty(exe))
            {
                errorDetail = "claude_cli_not_installed";
                return null;
            }

            string primaryModel = ProviderRouter.SelectSmartModelForProvider(BridgeClaude, "subscription", workload, modelOverride);
            string effort = "low";
            string compactSys = BuildCompactCliSystemPromptForBridge(systemPrompt, geminiTools);
            string sysHash = ComputeShortSha256(compactSys);
            string sandboxDir = EnsureIsolatedSandboxDir();

            lock (WarmPoolLock)
            {
                if (!_shutdownRequested)
                {
                    _lastPrewarmSysPrompt = compactSys;
                    _lastPrewarmSysHash = sysHash;
                    _lastPrewarmModel = primaryModel;
                    _lastPrewarmEffort = effort;
                }
            }

            Dictionary<string, object> resp = ExecuteSingleClaudeModelTurn(
                exe,
                primaryModel,
                effort,
                compactSys,
                sysHash,
                sandboxDir,
                geminiContents,
                workload,
                timeoutMs,
                cancel,
                out usedModel,
                out elapsedMs,
                out errorDetail);

            if (resp != null || cancel.IsCancellationRequested)
            {
                return resp;
            }

            // Never retry Claude fallback model when circuit breaker just tripped on billing/auth/quota
            if (IsBridgeOnCircuitCooldown(BridgeClaude, out cbReason, out cbNotice, out cbRemaining))
            {
                return null;
            }

            // Automatic Claude Pro resilience: if primary Sonnet hits rate-limit/overloaded/error, retry once on claude-haiku-5-5
            if (!string.Equals(primaryModel, ClaudeFallbackFastModel, StringComparison.OrdinalIgnoreCase) &&
                ShouldFallbackClaudeModel(errorDetail))
            {
                TrayLogger.Log("CLI_BRIDGE_FALLBACK from=" + primaryModel + " to=" + ClaudeFallbackFastModel +
                    " reason=" + SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(errorDetail, 120)));

                long fbMs;
                string fbModel;
                string fbErr;
                Dictionary<string, object> fbResp = ExecuteSingleClaudeModelTurn(
                    exe,
                    ClaudeFallbackFastModel,
                    "low",
                    compactSys,
                    sysHash,
                    sandboxDir,
                    geminiContents,
                    workload,
                    timeoutMs,
                    cancel,
                    out fbModel,
                    out fbMs,
                    out fbErr);
                elapsedMs += fbMs;
                if (fbResp != null)
                {
                    usedModel = fbModel;
                    errorDetail = string.Empty;
                    return fbResp;
                }
                if (!string.IsNullOrEmpty(fbErr))
                {
                    errorDetail = fbErr;
                }
            }

            return null;
        }

        private static Dictionary<string, object> ExecuteSingleClaudeModelTurn(
            string exe,
            string model,
            string effort,
            string compactSys,
            string sysHash,
            string sandboxDir,
            List<object> geminiContents,
            AiWorkload workload,
            int timeoutMs,
            CancellationToken cancel,
            out string usedModel,
            out long elapsedMs,
            out string errorDetail)
        {
            usedModel = "claude_cli:" + model;
            elapsedMs = 0;
            errorDetail = string.Empty;

            int totalContents = geminiContents != null ? geminiContents.Count : 0;
            WarmClaudeWorker worker = null;
            WarmClaudeWorker staleToRetire = null;
            bool isDeltaTurn = false;
            int deltaStartIdx = 0;
            string modeLabel = "cold_warm";
            bool rotatedForBloat = false;
            int rotatedTurns = 0;
            int rotatedCacheRead = 0;

            lock (WarmPoolLock)
            {
                bool activeMatchesTask =
                    _activeClaudeWorker != null &&
                    _activeClaudeWorker.IsAlive &&
                    string.Equals(_activeClaudeWorker.Model, model, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(_activeClaudeWorker.Effort, effort, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(_activeClaudeWorker.SysPromptHash, sysHash, StringComparison.Ordinal) &&
                    _activeClaudeWorker.LastConsumedContentCount > 0 &&
                    totalContents > _activeClaudeWorker.LastConsumedContentCount;

                // 1. Reuse active task worker for Steps 2..N (incremental delta + Prompt Cache hit!),
                //    unless v12 context-bloat guard triggers auto-rotation to a fresh standby worker.
                if (activeMatchesTask &&
                    !ShouldRotateWarmWorker(_activeClaudeWorker.TurnsUsed, _activeClaudeWorker.LastCacheReadTokens))
                {
                    worker = _activeClaudeWorker;
                    _activeClaudeWorker = null;
                    isDeltaTurn = true;
                    deltaStartIdx = worker.LastConsumedContentCount;
                    modeLabel = "warm_delta";
                }
                else
                {
                    if (activeMatchesTask)
                    {
                        rotatedForBloat = true;
                        rotatedTurns = _activeClaudeWorker.TurnsUsed;
                        rotatedCacheRead = _activeClaudeWorker.LastCacheReadTokens;
                    }

                    staleToRetire = _activeClaudeWorker;
                    _activeClaudeWorker = null;

                    // 2. Promote pre-booted standby worker instantaneously (0ms boot penalty!)
                    if (_standbyClaudeWorker != null &&
                        _standbyClaudeWorker.IsAlive &&
                        !_standbyClaudeWorker.IsExpired(StandbyMaxIdleMs) &&
                        string.Equals(_standbyClaudeWorker.Model, model, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(_standbyClaudeWorker.Effort, effort, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(_standbyClaudeWorker.SysPromptHash, sysHash, StringComparison.Ordinal))
                    {
                        worker = _standbyClaudeWorker;
                        _standbyClaudeWorker = null;
                        modeLabel = rotatedForBloat ? "standby_rotated" : "standby_promoted";
                    }
                    else if (rotatedForBloat)
                    {
                        modeLabel = "cold_rotated";
                    }
                }
            }

            if (rotatedForBloat)
            {
                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "CLI_WARM_ROTATE_BLOAT turns={0} cache_read={1} mode={2}",
                    rotatedTurns,
                    rotatedCacheRead,
                    modeLabel));
            }

            if (staleToRetire != null)
            {
                staleToRetire.RetireAsync();
            }

            if (worker == null)
            {
                string launchErr;
                worker = WarmClaudeWorker.TrySpawn(exe, model, effort, compactSys, sysHash, sandboxDir, out launchErr);
                if (worker == null)
                {
                    errorDetail = "claude_cli_launch_failed: " + SecurityPolicy.ScrubSecretsForLog(launchErr);
                    TrayLogger.Log("CLI_BRIDGE_ERR bridge=claude_cli " + errorDetail);
                    return null;
                }
            }

            string latestImgB64;
            string latestImgMime;
            string promptText = SchemaTranslator.BuildCliDeltaTurnPromptFromCanonical(
                geminiContents,
                isDeltaTurn ? deltaStartIdx : 0,
                !isDeltaTurn,
                out latestImgB64,
                out latestImgMime);

            bool includeImg = (workload != AiWorkload.TextSummary) && !string.IsNullOrEmpty(latestImgB64);
            string stdinNdjson = BuildClaudeStreamJsonMessage(promptText, includeImg ? latestImgB64 : null, latestImgMime);

            WarmTurnResult turn = worker.SendTurn(stdinNdjson, timeoutMs, cancel);
            elapsedMs = turn.ElapsedMs;

            if (!string.IsNullOrEmpty(turn.ResolvedModel))
            {
                usedModel = "claude_cli:" + turn.ResolvedModel;
            }

            if (turn.Cancelled)
            {
                worker.RetireAsync();
                EnsureStandbyClaudeWorkerInBackground(model, effort, compactSys, sysHash);
                errorDetail = "cancelled";
                return null;
            }

            if (turn.TimedOut || turn.WorkerDied || turn.IsErrorEvent)
            {
                worker.RetireAsync();
                string rawFailure = !string.IsNullOrEmpty(turn.ErrorDetail) ? turn.ErrorDetail : turn.ResultText;
                errorDetail = string.IsNullOrEmpty(rawFailure)
                    ? "claude_cli_turn_failed"
                    : SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(rawFailure, 220));
                TrayLogger.Log("CLI_BRIDGE_ERR bridge=claude_cli mode=" + modeLabel + " model=" + model + " ms=" + elapsedMs + " " + errorDetail);

                string fatalCode;
                string fatalNotice;
                int fatalCooldown;
                if (!string.IsNullOrEmpty(ClassifyCliFatalError(rawFailure, out fatalCode, out fatalNotice, out fatalCooldown)))
                {
                    TripBridgeCircuitBreaker(BridgeClaude, rawFailure);
                }
                else
                {
                    if (turn.TimedOut)
                    {
                        RecordCliTimeout(BridgeClaude, rawFailure);
                    }
                    EnsureStandbyClaudeWorkerInBackground(model, effort, compactSys, sysHash);
                }
                return null;
            }

            Dictionary<string, object> canonical = ParseClaudeStreamJsonOutput(turn.ResultLine);
            if (canonical == null && !string.IsNullOrWhiteSpace(turn.ResultText))
            {
                canonical = SchemaTranslator.ConvertCliActionEnvelopeToCanonical(turn.ResultText);
                if (canonical == null && !turn.IsErrorEvent)
                {
                    // Clean plain-text Russian reply fallback when Claude answered directly without JSON wrapper
                    string cleanReply = turn.ResultText.Trim();
                    if (cleanReply.Length > 0 && cleanReply.Length <= 2400 &&
                        cleanReply.IndexOf("\"tool_calls\"", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        var fallbackEnv = new Dictionary<string, object>(2, StringComparer.Ordinal);
                        fallbackEnv["reply"] = cleanReply;
                        fallbackEnv["tool_calls"] = new List<object>(0);
                        canonical = SchemaTranslator.ConvertCliActionEnvelopeToCanonical(SchemaTranslator.SerializeJson(fallbackEnv));
                    }
                }
            }

            if (canonical != null)
            {
                RecordCliSuccess(BridgeClaude);
                worker.TurnsUsed++;
                worker.LastConsumedContentCount = totalContents;
                worker.LastCacheReadTokens = turn.CacheReadTokens;

                bool parked = false;
                bool shutdownNow = false;
                lock (WarmPoolLock)
                {
                    shutdownNow = _shutdownRequested;
                    if (!_shutdownRequested && _activeClaudeWorker == null && worker.IsAlive)
                    {
                        _activeClaudeWorker = worker;
                        parked = true;
                    }
                }
                if (!parked)
                {
                    if (shutdownNow)
                    {
                        worker.KillImmediate();
                    }
                    else
                    {
                        worker.RetireAsync();
                    }
                }

                // Keep standby slot always warm for next task or preempt
                EnsureStandbyClaudeWorkerInBackground(model, effort, compactSys, sysHash);

                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "CLI_BRIDGE_OK bridge=claude_cli mode={0} model={1} turn={2} ms={3} api_ms={4} cache_read={5} cache_create={6}",
                    modeLabel,
                    string.IsNullOrEmpty(turn.ResolvedModel) ? model : turn.ResolvedModel,
                    worker.TurnsUsed,
                    elapsedMs,
                    turn.ApiMs,
                    turn.CacheReadTokens,
                    turn.CacheCreateTokens));
                return canonical;
            }

            worker.RetireAsync();
            EnsureStandbyClaudeWorkerInBackground(model, effort, compactSys, sysHash);
            errorDetail = "claude_cli_unparseable_response: " + SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(turn.ResultText, 180));
            TrayLogger.Log("CLI_BRIDGE_ERR bridge=claude_cli " + errorDetail);
            return null;
        }

        private static void EnsureStandbyClaudeWorkerInBackground(string model, string effort, string compactSys, string sysHash)
        {
            if (IsCliTestMode()) return;
            if (string.IsNullOrEmpty(compactSys)) return;

            string cbReason;
            string cbNotice;
            int cbRemaining;
            if (IsBridgeOnCircuitCooldown(BridgeClaude, out cbReason, out cbNotice, out cbRemaining))
            {
                return;
            }

            lock (WarmPoolLock)
            {
                if (_shutdownRequested || _standbySpawning) return;
                if (_standbyClaudeWorker != null &&
                    _standbyClaudeWorker.IsAlive &&
                    !_standbyClaudeWorker.IsExpired(StandbyMaxIdleMs) &&
                    string.Equals(_standbyClaudeWorker.Model, model, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(_standbyClaudeWorker.Effort, effort, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(_standbyClaudeWorker.SysPromptHash, sysHash, StringComparison.Ordinal))
                {
                    return;
                }
                _standbySpawning = true;
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                WarmClaudeWorker spawned = null;
                WarmClaudeWorker oldStandby = null;
                bool shutdownBeforeStart = false;
                lock (WarmPoolLock)
                {
                    shutdownBeforeStart = _shutdownRequested;
                }
                try
                {
                    if (shutdownBeforeStart)
                    {
                        return;
                    }

                    string bgReason;
                    string bgNotice;
                    int bgRemaining;
                    if (IsBridgeOnCircuitCooldown(BridgeClaude, out bgReason, out bgNotice, out bgRemaining))
                    {
                        return;
                    }

                    string exe = ResolveClaudeExecutable();
                    string sandboxDir = EnsureIsolatedSandboxDir();
                    if (!string.IsNullOrEmpty(exe))
                    {
                        string launchErr;
                        spawned = WarmClaudeWorker.TrySpawn(exe, model, effort, compactSys, sysHash, sandboxDir, out launchErr);
                        if (spawned != null)
                        {
                            TrayLogger.Log("CLI_STANDBY_WARMED bridge=claude_cli model=" + model + " effort=" + effort + " pid=" + spawned.ProcessId);
                        }
                        else
                        {
                            TrayLogger.Log("CLI_STANDBY_WARM_ERR bridge=claude_cli err=" + SecurityPolicy.ScrubSecretsForLog(launchErr));
                        }
                    }
                }
                catch (Exception ex)
                {
                    TrayLogger.Log("CLI_STANDBY_WARM_ERR bridge=claude_cli ex=" + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                }
                finally
                {
                    string finReason;
                    string finNotice;
                    int finRemaining;
                    bool trippedNow = IsBridgeOnCircuitCooldown(BridgeClaude, out finReason, out finNotice, out finRemaining);
                    bool killImmediately = false;

                    lock (WarmPoolLock)
                    {
                        _standbySpawning = false;
                        if (_shutdownRequested || trippedNow)
                        {
                            oldStandby = spawned;
                            killImmediately = _shutdownRequested;
                        }
                        else if (spawned != null)
                        {
                            oldStandby = _standbyClaudeWorker;
                            _standbyClaudeWorker = spawned;
                        }
                    }
                    if (oldStandby != null)
                    {
                        if (killImmediately)
                        {
                            oldStandby.KillImmediate();
                        }
                        else
                        {
                            oldStandby.RetireAsync();
                        }
                    }
                }
            });
        }

        private static bool ShouldFallbackClaudeModel(string err)
        {
            if (string.IsNullOrEmpty(err)) return false;
            string low = err.ToLowerInvariant();
            return low.IndexOf("rate", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("limit", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("overload", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("credit", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("429", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("529", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("not found", StringComparison.Ordinal) >= 0 ||
                   low.IndexOf("timeout", StringComparison.Ordinal) >= 0;
        }

        private static bool IsCliTestMode()
        {
            try
            {
                return string.Equals(Environment.GetEnvironmentVariable("DESKDIVE_ALLOW_CLI_TESTS"), "1", StringComparison.Ordinal);
            }
            catch
            {
                return false;
            }
        }

        private static string SanitizeEffortToken(string effort)
        {
            string e = (effort ?? string.Empty).Trim().ToLowerInvariant();
            if (e == "low" || e == "medium" || e == "high") return e;
            return "low";
        }

        private static string ComputeShortSha256(string text)
        {
            try
            {
                using (var sha = SHA256.Create())
                {
                    byte[] hash = sha.ComputeHash(Utf8NoBom.GetBytes(text ?? string.Empty));
                    var sb = new StringBuilder(16);
                    for (int i = 0; i < 8 && i < hash.Length; i++)
                    {
                        sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                    }
                    return sb.ToString();
                }
            }
            catch
            {
                return (text ?? string.Empty).Length.ToString(CultureInfo.InvariantCulture);
            }
        }

        private static string ExtractAssistantTextFromEvent(Dictionary<string, object> ev)
        {
            if (ev == null) return string.Empty;
            var msg = ev.ContainsKey("message") ? (ev["message"] as Dictionary<string, object>) : null;
            if (msg == null) return string.Empty;
            var blocks = msg.ContainsKey("content") ? (msg["content"] as IList) : null;
            if (blocks == null) return string.Empty;
            var sb = new StringBuilder();
            for (int i = 0; i < blocks.Count; i++)
            {
                var blk = blocks[i] as Dictionary<string, object>;
                if (blk == null) continue;
                if (string.Equals(ReadString(blk, "type"), "text", StringComparison.OrdinalIgnoreCase))
                {
                    string t = ReadString(blk, "text");
                    if (!string.IsNullOrEmpty(t)) sb.Append(t);
                }
            }
            return sb.ToString();
        }

        private static bool ReadBool(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null)
            {
                if (v is bool) return (bool)v;
                return string.Equals(v.ToString().Trim(), "true", StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }

        private static long ReadLong(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null)
            {
                long n;
                if (long.TryParse(v.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
                {
                    return n;
                }
            }
            return 0L;
        }

        private static void ReadUsageCacheTokens(Dictionary<string, object> ev, out int cacheCreate, out int cacheRead)
        {
            cacheCreate = 0;
            cacheRead = 0;
            if (ev == null) return;
            object uObj;
            if (!ev.TryGetValue("usage", out uObj)) return;
            var usage = uObj as Dictionary<string, object>;
            if (usage == null) return;
            cacheCreate = (int)ReadLong(usage, "cache_creation_input_tokens");
            cacheRead = (int)ReadLong(usage, "cache_read_input_tokens");
        }

        public static string TryExecuteUtilityTextTurn(
            string bridge,
            UserSettings settings,
            string systemPrompt,
            string userPrompt,
            int timeoutMs,
            CancellationToken cancel,
            out string usedModel,
            out string errorDetail)
        {
            usedModel = string.Empty;
            errorDetail = string.Empty;

            if (cancel.IsCancellationRequested)
            {
                errorDetail = "cancelled";
                return null;
            }

            if (string.IsNullOrWhiteSpace(userPrompt))
            {
                errorDetail = "empty_user_prompt";
                return null;
            }

            string normBridge = NormalizeBridgeKey(bridge);
            string cbReason;
            string cbNotice;
            int cbRemaining;
            if (IsBridgeOnCircuitCooldown(normBridge, out cbReason, out cbNotice, out cbRemaining))
            {
                errorDetail = "cli_circuit_open:" + cbReason + " (retry_in_" + cbRemaining.ToString(CultureInfo.InvariantCulture) + "s)";
                return null;
            }

            int effectiveTimeout = timeoutMs > 0 ? timeoutMs : DefaultDeepTimeoutMs;

            if (string.Equals(normBridge, BridgeCodex, StringComparison.OrdinalIgnoreCase))
            {
                return TryExecuteCodexUtilityTextTurn(
                    settings,
                    systemPrompt,
                    userPrompt,
                    effectiveTimeout,
                    cancel,
                    out usedModel,
                    out errorDetail);
            }

            if (string.Equals(normBridge, BridgeClaude, StringComparison.OrdinalIgnoreCase))
            {
                return TryExecuteClaudeUtilityTextTurn(
                    settings,
                    systemPrompt,
                    userPrompt,
                    effectiveTimeout,
                    cancel,
                    out usedModel,
                    out errorDetail);
            }

            errorDetail = "unknown_cli_bridge";
            return null;
        }

        private static string ResolveUtilityModelOverride(string normBridge, UserSettings settings)
        {
            if (settings == null) return string.Empty;
            if (string.Equals(normBridge, BridgeCodex, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(settings.PreferredCodexCliModel))
                {
                    return settings.PreferredCodexCliModel.Trim();
                }
            }
            else if (string.Equals(normBridge, BridgeClaude, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(settings.PreferredClaudeCliModel))
                {
                    return settings.PreferredClaudeCliModel.Trim();
                }
            }
            return string.Empty;
        }

        private static string TryExecuteCodexUtilityTextTurn(
            UserSettings settings,
            string systemPrompt,
            string userPrompt,
            int timeoutMs,
            CancellationToken cancel,
            out string usedModel,
            out string errorDetail)
        {
            usedModel = string.Empty;
            errorDetail = string.Empty;

            string exe = ResolveCodexExecutable();
            if (string.IsNullOrEmpty(exe))
            {
                errorDetail = "codex_cli_not_installed";
                return null;
            }

            lock (WarmPoolLock)
            {
                _codexBridgeActivated = true;
            }

            string sandboxDir = EnsureIsolatedSandboxDir();
            if (string.IsNullOrEmpty(sandboxDir))
            {
                errorDetail = "codex_cli_sandbox_dir_unavailable";
                return null;
            }

            string modelOverride = ResolveUtilityModelOverride(BridgeCodex, settings);
            string model = ProviderRouter.SelectSmartModelForProvider(BridgeCodex, "subscription", AiWorkload.TextSummary, modelOverride);
            usedModel = "codex_cli:" + model;

            string cleanSys = (systemPrompt ?? string.Empty).Trim();
            if (cleanSys.Length > CompactSystemPromptMaxChars)
            {
                cleanSys = SchemaTranslator.TruncatePreservingStateBlocks(cleanSys, CompactSystemPromptMaxChars);
            }
            string utilSysHash = "util:" + ComputeShortSha256(cleanSys);
            var totalSw = Stopwatch.StartNew();

            ulong nowTick = NativeMethods.GetTickCount64();
            bool appServerOnBackoff;
            lock (CacheLock)
            {
                appServerOnBackoff = _codexAppServerBackoffUntilTick > nowTick;
            }

            if (!appServerOnBackoff && IsCodexAppServerSupported())
            {
                WarmCodexAppServerWorker worker = null;
                WarmCodexAppServerWorker staleActive = null;
                WarmCodexAppServerWorker staleStandby = null;
                bool promotedStandby = false;
                string modeLabel = "util_app_cold";

                lock (WarmPoolLock)
                {
                    if (_activeCodexWorker != null)
                    {
                        bool aliveAndFresh = _activeCodexWorker.IsAlive && !_activeCodexWorker.IsExpired(StandbyMaxIdleMs);
                        if (!aliveAndFresh || ShouldRotateWarmCodexProcess(_activeCodexWorker.TurnsUsed))
                        {
                            staleActive = _activeCodexWorker;
                            _activeCodexWorker = null;
                        }
                        else
                        {
                            worker = _activeCodexWorker;
                            _activeCodexWorker = null;
                            modeLabel = "util_app_warm";
                        }
                    }

                    if (worker == null && _standbyCodexWorker != null)
                    {
                        if (_standbyCodexWorker.IsAlive && !_standbyCodexWorker.IsExpired(StandbyMaxIdleMs))
                        {
                            worker = _standbyCodexWorker;
                            _standbyCodexWorker = null;
                            promotedStandby = true;
                            modeLabel = "util_app_standby";
                        }
                        else
                        {
                            staleStandby = _standbyCodexWorker;
                            _standbyCodexWorker = null;
                        }
                    }
                }

                if (staleActive != null) staleActive.RetireAsync();
                if (staleStandby != null) staleStandby.RetireAsync();
                if (promotedStandby) EnsureCodexStandbyWarming();

                int totalHsBudgetMs = Math.Min(CodexAppServerHandshakeTimeoutMs, timeoutMs > 0 ? timeoutMs : CodexAppServerHandshakeTimeoutMs);
                bool handshakeFailed = false;

                if (worker != null)
                {
                    int remThreadMs = totalHsBudgetMs - (int)totalSw.ElapsedMilliseconds;
                    bool threadFatal = false;
                    string threadErr = string.Empty;
                    if (remThreadMs <= 0 || !worker.StartNewThread(model, "low", cleanSys, utilSysHash, sandboxDir, remThreadMs, cancel, true, out threadFatal, out threadErr))
                    {
                        worker.RetireAsync();
                        worker = null;
                        if (cancel.IsCancellationRequested)
                        {
                            EnsureCodexStandbyWarming();
                            errorDetail = "cancelled";
                            return null;
                        }
                        string effThreadErr = (remThreadMs <= 0)
                            ? ("codex_app_server_handshake_timeout_" + totalHsBudgetMs.ToString(CultureInfo.InvariantCulture) + "ms")
                            : threadErr;
                        if (remThreadMs > 0 && (threadFatal || IsFatalCliErrorMessage(threadErr)))
                        {
                            TripBridgeCircuitBreaker(BridgeCodex, threadErr);
                            errorDetail = SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(threadErr, 220));
                            return null;
                        }
                        int remAfterWarmMs = totalHsBudgetMs - (int)totalSw.ElapsedMilliseconds;
                        if (remAfterWarmMs < 800)
                        {
                            handshakeFailed = true;
                            errorDetail = "codex_utility_handshake_failed: " + SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(effThreadErr, 200));
                        }
                        else
                        {
                            modeLabel = "util_app_cold";
                        }
                    }
                }

                if (worker == null && !handshakeFailed)
                {
                    int remColdHsMs = totalHsBudgetMs - (int)totalSw.ElapsedMilliseconds;
                    if (remColdHsMs <= 0)
                    {
                        handshakeFailed = true;
                        errorDetail = "codex_utility_handshake_timeout_" + totalHsBudgetMs.ToString(CultureInfo.InvariantCulture) + "ms";
                    }
                    else
                    {
                        bool launchFatal;
                        string launchErr;
                        worker = WarmCodexAppServerWorker.TrySpawnAndInitialize(
                            exe,
                            model,
                            "low",
                            cleanSys,
                            utilSysHash,
                            sandboxDir,
                            remColdHsMs,
                            cancel,
                            true,
                            out launchFatal,
                            out launchErr);

                        if (worker == null)
                        {
                            if (cancel.IsCancellationRequested)
                            {
                                EnsureCodexStandbyWarming();
                                errorDetail = "cancelled";
                                return null;
                            }
                            errorDetail = "codex_utility_handshake_failed: " + SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(launchErr, 220));
                            if (launchFatal || IsFatalCliErrorMessage(launchErr))
                            {
                                TripBridgeCircuitBreaker(BridgeCodex, launchErr);
                                return null;
                            }
                            handshakeFailed = true;
                        }
                    }
                }

                if (worker != null)
                {
                    EnsureCodexStandbyWarming();

                    int remTurnMs = timeoutMs - (int)totalSw.ElapsedMilliseconds;
                    if (remTurnMs <= 0)
                    {
                        worker.RetireAsync();
                        EnsureCodexStandbyWarming();
                        errorDetail = "codex_utility_timeout_" + timeoutMs.ToString(CultureInfo.InvariantCulture) + "ms";
                        RecordCliTimeout(BridgeCodex, errorDetail);
                        return null;
                    }

                    WarmTurnResult turn = worker.SendTurn(userPrompt, string.Empty, null, remTurnMs, cancel);
                    if (!string.IsNullOrEmpty(turn.ResolvedModel))
                    {
                        usedModel = "codex_cli:" + turn.ResolvedModel;
                    }

                    if (turn.Cancelled)
                    {
                        worker.RetireAsync();
                        EnsureCodexStandbyWarming();
                        errorDetail = "cancelled";
                        return null;
                    }

                    if (turn.TimedOut || turn.WorkerDied || turn.IsErrorEvent)
                    {
                        worker.RetireAsync();
                        string rawErr = !string.IsNullOrEmpty(turn.ErrorDetail) ? turn.ErrorDetail : turn.ResultText;
                        errorDetail = string.IsNullOrEmpty(rawErr)
                            ? "codex_utility_turn_failed"
                            : SecurityPolicy.ScrubSecretsForLog(ExtractBestFatalOrErrorLine(rawErr, 220));
                        TrayLogger.Log("CLI_UTILITY_ERR bridge=codex_cli mode=" + modeLabel + " ms=" + totalSw.ElapsedMilliseconds + " " + errorDetail);

                        string fatalCode;
                        string fatalNotice;
                        int fatalCooldown;
                        if (!string.IsNullOrEmpty(ClassifyCliFatalError(rawErr, out fatalCode, out fatalNotice, out fatalCooldown)))
                        {
                            TripBridgeCircuitBreaker(BridgeCodex, rawErr);
                        }
                        else
                        {
                            if (turn.TimedOut)
                            {
                                RecordCliTimeout(BridgeCodex, rawErr);
                            }
                            EnsureCodexStandbyWarming();
                        }
                        return null;
                    }

                    string textOut = (turn.ResultText ?? string.Empty).Trim();
                    if (!string.IsNullOrEmpty(textOut))
                    {
                        RecordCliSuccess(BridgeCodex);
                        worker.TurnsUsed++;
                        worker.ForceNewThreadOnNextTurn = true;
                        worker.LastConsumedContentCount = 0;

                        bool parked = false;
                        bool retireAtLimit = ShouldRotateWarmCodexProcess(worker.TurnsUsed);
                        lock (WarmPoolLock)
                        {
                            if (!_shutdownRequested && !retireAtLimit && _activeCodexWorker == null && worker.IsAlive)
                            {
                                _activeCodexWorker = worker;
                                parked = true;
                            }
                        }
                        if (!parked)
                        {
                            worker.RetireAsync();
                        }
                        EnsureCodexStandbyWarming();

                        TrayLogger.Log(string.Format(
                            CultureInfo.InvariantCulture,
                            "CLI_UTILITY_OK bridge=codex_cli mode={0} model={1} turn={2} ms={3} chars={4}",
                            modeLabel,
                            string.IsNullOrEmpty(turn.ResolvedModel) ? model : turn.ResolvedModel,
                            worker.TurnsUsed,
                            totalSw.ElapsedMilliseconds,
                            textOut.Length));
                        return textOut;
                    }

                    worker.RetireAsync();
                    EnsureCodexStandbyWarming();
                    errorDetail = "codex_utility_empty_response";
                    return null;
                }

                if (handshakeFailed)
                {
                    lock (CacheLock)
                    {
                        _codexAppServerBackoffUntilTick = NativeMethods.GetTickCount64() + CodexAppServerBackoffMs;
                    }

                    int remAfterHsMs = timeoutMs - (int)totalSw.ElapsedMilliseconds;
                    bool fastGeminiAvailable = false;
                    try { fastGeminiAvailable = ProviderRouter.IsGeminiTopHealthyFallbackKey(); } catch { fastGeminiAvailable = false; }

                    if (fastGeminiAvailable || remAfterHsMs < CodexExecFallbackMinRemainingMs)
                    {
                        RecordCliTimeout(BridgeCodex, errorDetail);
                        TrayLogger.Log(string.Format(
                            CultureInfo.InvariantCulture,
                            "CLI_UTILITY_SKIP_EXEC_FALLBACK fast_gemini={0} rem_ms={1} reason={2}",
                            fastGeminiAvailable,
                            remAfterHsMs,
                            SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(errorDetail, 160))));
                        return null;
                    }

                    int cappedFallbackMs = Math.Min(remAfterHsMs, CodexExecFallbackCapMs);
                    bool fbTimedOut;
                    string fbErr;
                    string fbOut = TryExecuteCodexUtilityExecFallback(exe, model, cleanSys, userPrompt, sandboxDir, cappedFallbackMs, cancel, out fbTimedOut, out fbErr);
                    if (!string.IsNullOrEmpty(fbOut))
                    {
                        errorDetail = string.Empty;
                        return fbOut;
                    }
                    if (!string.IsNullOrEmpty(fbErr)) errorDetail = fbErr;
                    string cbR;
                    string cbN;
                    int cbRem;
                    if (!cancel.IsCancellationRequested &&
                        (fbTimedOut || handshakeFailed) &&
                        !IsBridgeOnCircuitCooldown(BridgeCodex, out cbR, out cbN, out cbRem))
                    {
                        RecordCliTimeout(BridgeCodex, errorDetail);
                    }
                    return null;
                }
            }

            bool execTimedOut;
            string execOut = TryExecuteCodexUtilityExecFallback(exe, model, cleanSys, userPrompt, sandboxDir, timeoutMs, cancel, out execTimedOut, out errorDetail);
            if (string.IsNullOrEmpty(execOut) && execTimedOut && !cancel.IsCancellationRequested)
            {
                string cbR;
                string cbN;
                int cbRem;
                if (!IsBridgeOnCircuitCooldown(BridgeCodex, out cbR, out cbN, out cbRem))
                {
                    RecordCliTimeout(BridgeCodex, errorDetail);
                }
            }
            return execOut;
        }

        private static string TryExecuteCodexUtilityExecFallback(
            string exe,
            string model,
            string systemPrompt,
            string userPrompt,
            string sandboxDir,
            int timeoutMs,
            CancellationToken cancel,
            out bool timedOut,
            out string errorDetail)
        {
            timedOut = false;
            errorDetail = string.Empty;

            string combinedPrompt = string.IsNullOrEmpty(systemPrompt)
                ? (userPrompt ?? string.Empty)
                : (systemPrompt + "\n\n" + (userPrompt ?? string.Empty));
            string args = BuildCodexCliArguments(model, string.Empty, string.Empty);
            byte[] stdinBytes = Utf8NoBom.GetBytes(combinedPrompt);

            ProcessRunResult run = RunSubprocessWithJobObject(
                exe,
                args,
                sandboxDir,
                stdinBytes,
                BridgeCodex,
                timeoutMs,
                cancel);

            if (run.Cancelled)
            {
                errorDetail = "cancelled";
                return null;
            }
            if (!run.Started)
            {
                errorDetail = "codex_utility_launch_failed: " + SecurityPolicy.ScrubSecretsForLog(run.LaunchError);
                return null;
            }
            if (run.TimedOut)
            {
                timedOut = true;
                errorDetail = "codex_utility_timeout_" + timeoutMs.ToString(CultureInfo.InvariantCulture) + "ms";
                return null;
            }

            string rawText = ExtractCodexJsonlRawText(run.StdOut);
            if (!string.IsNullOrWhiteSpace(rawText))
            {
                RecordCliSuccess(BridgeCodex);
                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "CLI_UTILITY_OK bridge=codex_cli mode=exec model={0} ms={1} chars={2}",
                    model,
                    run.ElapsedMs,
                    rawText.Length));
                return rawText.Trim();
            }

            string jsonlErrs = ExtractCodexJsonlErrorEventsOnly(run.StdOut);
            string structuredErrSource = ((run.StdErr ?? string.Empty) + "\n" + jsonlErrs).Trim();
            string bestErrLine = ExtractBestFatalOrErrorLine(structuredErrSource, 220);
            string safeErr = SecurityPolicy.ScrubSecretsForLog(bestErrLine);
            errorDetail = "codex_utility_exec_exit_" + run.ExitCode.ToString(CultureInfo.InvariantCulture) +
                (string.IsNullOrEmpty(safeErr) ? string.Empty : (": " + safeErr));

            string fatalCode;
            string fatalNotice;
            int fatalCooldown;
            if (!string.IsNullOrEmpty(ClassifyCliFatalError(structuredErrSource, out fatalCode, out fatalNotice, out fatalCooldown)))
            {
                TripBridgeCircuitBreaker(BridgeCodex, structuredErrSource);
            }
            return null;
        }

        private static string TryExecuteClaudeUtilityTextTurn(
            UserSettings settings,
            string systemPrompt,
            string userPrompt,
            int timeoutMs,
            CancellationToken cancel,
            out string usedModel,
            out string errorDetail)
        {
            usedModel = string.Empty;
            errorDetail = string.Empty;

            string exe = ResolveClaudeExecutable();
            if (string.IsNullOrEmpty(exe))
            {
                errorDetail = "claude_cli_not_installed";
                return null;
            }

            string sandboxDir = EnsureIsolatedSandboxDir();
            if (string.IsNullOrEmpty(sandboxDir))
            {
                errorDetail = "claude_cli_sandbox_dir_unavailable";
                return null;
            }

            string modelOverride = ResolveUtilityModelOverride(BridgeClaude, settings);
            string model = ProviderRouter.SelectSmartModelForProvider(BridgeClaude, "subscription", AiWorkload.TextSummary, modelOverride);
            usedModel = "claude_cli:" + model;

            string cleanSys = (systemPrompt ?? string.Empty).Trim();
            if (cleanSys.Length > CompactSystemPromptMaxChars)
            {
                cleanSys = SchemaTranslator.TruncatePreservingStateBlocks(cleanSys, CompactSystemPromptMaxChars);
            }
            string sysHash = "util:" + ComputeShortSha256(cleanSys);

            string launchErr;
            WarmClaudeWorker worker = WarmClaudeWorker.TrySpawn(exe, model, "low", cleanSys, sysHash, sandboxDir, out launchErr);
            if (worker == null)
            {
                errorDetail = "claude_utility_launch_failed: " + SecurityPolicy.ScrubSecretsForLog(launchErr);
                return null;
            }

            try
            {
                string stdinNdjson = BuildClaudeStreamJsonMessage(userPrompt, null, null);
                WarmTurnResult turn = worker.SendTurn(stdinNdjson, timeoutMs, cancel);
                if (!string.IsNullOrEmpty(turn.ResolvedModel))
                {
                    usedModel = "claude_cli:" + turn.ResolvedModel;
                }

                if (turn.Cancelled)
                {
                    errorDetail = "cancelled";
                    return null;
                }

                if (turn.TimedOut || turn.WorkerDied || turn.IsErrorEvent)
                {
                    string rawErr = !string.IsNullOrEmpty(turn.ErrorDetail) ? turn.ErrorDetail : turn.ResultText;
                    errorDetail = string.IsNullOrEmpty(rawErr)
                        ? "claude_utility_turn_failed"
                        : SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(rawErr, 220));
                    TrayLogger.Log("CLI_UTILITY_ERR bridge=claude_cli ms=" + turn.ElapsedMs + " " + errorDetail);

                    string fatalCode;
                    string fatalNotice;
                    int fatalCooldown;
                    if (!string.IsNullOrEmpty(ClassifyCliFatalError(rawErr, out fatalCode, out fatalNotice, out fatalCooldown)))
                    {
                        TripBridgeCircuitBreaker(BridgeClaude, rawErr);
                    }
                    else if (turn.TimedOut)
                    {
                        RecordCliTimeout(BridgeClaude, rawErr);
                    }
                    return null;
                }

                string textOut = (turn.ResultText ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(textOut))
                {
                    RecordCliSuccess(BridgeClaude);
                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "CLI_UTILITY_OK bridge=claude_cli model={0} ms={1} chars={2}",
                        string.IsNullOrEmpty(turn.ResolvedModel) ? model : turn.ResolvedModel,
                        turn.ElapsedMs,
                        textOut.Length));
                    return textOut;
                }

                errorDetail = "claude_utility_empty_response";
                return null;
            }
            finally
            {
                worker.RetireAsync();
            }
        }

        private static string ExtractCodexJsonlRawText(string stdout)
        {
            if (string.IsNullOrWhiteSpace(stdout)) return string.Empty;
            string[] lines = stdout.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            string lastText = string.Empty;

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] != '{') continue;
                Dictionary<string, object> ev = SchemaTranslator.ParseJsonObject(line);
                if (ev == null) continue;

                string evType = ReadString(ev, "type").ToLowerInvariant();
                if (evType == "item.completed" || evType == "item.created")
                {
                    var item = ev.ContainsKey("item") ? (ev["item"] as Dictionary<string, object>) : null;
                    if (item != null)
                    {
                        string text = ReadString(item, "text");
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            lastText = text;
                            continue;
                        }
                        var content = item.ContainsKey("content") ? (item["content"] as IList) : null;
                        if (content != null)
                        {
                            for (int c = 0; c < content.Count; c++)
                            {
                                var blk = content[c] as Dictionary<string, object>;
                                if (blk == null) continue;
                                string blkText = ReadString(blk, "text");
                                if (!string.IsNullOrWhiteSpace(blkText))
                                {
                                    lastText = blkText;
                                }
                            }
                        }
                    }
                }
            }

            return lastText;
        }

        private static Dictionary<string, object> TryExecuteCodexTurn(
            string systemPrompt,
            List<object> geminiContents,
            List<object> geminiTools,
            AiWorkload workload,
            string modelOverride,
            int timeoutMs,
            CancellationToken cancel,
            out string usedModel,
            out long elapsedMs,
            out string errorDetail)
        {
            usedModel = string.Empty;
            elapsedMs = 0;
            errorDetail = string.Empty;

            string cbReason;
            string cbNotice;
            int cbRemaining;
            if (IsBridgeOnCircuitCooldown(BridgeCodex, out cbReason, out cbNotice, out cbRemaining))
            {
                errorDetail = "cli_circuit_open:" + cbReason + " (retry_in_" + cbRemaining.ToString(CultureInfo.InvariantCulture) + "s)";
                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "CLI_CIRCUIT_BYPASS bridge={0} reason={1} remaining_s={2}",
                    BridgeCodex,
                    cbReason,
                    cbRemaining));
                return null;
            }

            string exe = ResolveCodexExecutable();
            if (string.IsNullOrEmpty(exe))
            {
                errorDetail = "codex_cli_not_installed";
                return null;
            }

            lock (WarmPoolLock)
            {
                _codexBridgeActivated = true;
            }

            string model = ProviderRouter.SelectSmartModelForProvider(BridgeCodex, "subscription", workload, modelOverride);
            usedModel = "codex_cli:" + model;

            string sandboxDir = EnsureIsolatedSandboxDir();
            if (string.IsNullOrEmpty(sandboxDir))
            {
                errorDetail = "codex_cli_sandbox_dir_unavailable";
                return null;
            }

            var totalSw = Stopwatch.StartNew();
            ulong nowTick = NativeMethods.GetTickCount64();
            bool appServerOnBackoff;
            lock (CacheLock)
            {
                appServerOnBackoff = _codexAppServerBackoffUntilTick > nowTick;
            }

            if (!appServerOnBackoff && IsCodexAppServerSupported())
            {
                bool handshakeFailed;
                bool appServerTimedOut;
                Dictionary<string, object> warmResp = TryExecuteCodexAppServerTurn(
                    exe,
                    model,
                    "low",
                    systemPrompt,
                    geminiContents,
                    geminiTools,
                    workload,
                    sandboxDir,
                    timeoutMs,
                    cancel,
                    out usedModel,
                    out elapsedMs,
                    out handshakeFailed,
                    out appServerTimedOut,
                    out errorDetail);

                if (warmResp != null || cancel.IsCancellationRequested)
                {
                    return warmResp;
                }

                // Never fall back to codex exec when a fatal billing/auth/quota error just tripped the circuit breaker
                if (IsBridgeOnCircuitCooldown(BridgeCodex, out cbReason, out cbNotice, out cbRemaining))
                {
                    return null;
                }

                if (!handshakeFailed)
                {
                    if (appServerTimedOut)
                    {
                        RecordCliTimeout(BridgeCodex, errorDetail);
                    }
                    return null;
                }

                lock (CacheLock)
                {
                    _codexAppServerBackoffUntilTick = NativeMethods.GetTickCount64() + CodexAppServerBackoffMs;
                }

                int remainingAfterHsMs = timeoutMs - (int)totalSw.ElapsedMilliseconds;
                bool fastGeminiAvailable = false;
                try { fastGeminiAvailable = ProviderRouter.IsGeminiTopHealthyFallbackKey(); } catch { fastGeminiAvailable = false; }

                // Never chain a 16-22s codex exec fallback after a handshake timeout when fast Gemini REST is healthy
                // or remaining timeout budget is < 7000ms.
                if (fastGeminiAvailable || remainingAfterHsMs < CodexExecFallbackMinRemainingMs)
                {
                    RecordCliTimeout(BridgeCodex, errorDetail);
                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "CLI_CODEX_SKIP_EXEC_FALLBACK fast_gemini={0} rem_ms={1} reason={2}",
                        fastGeminiAvailable,
                        remainingAfterHsMs,
                        SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(errorDetail, 160))));
                    elapsedMs = totalSw.ElapsedMilliseconds;
                    return null;
                }

                int cappedFallbackTimeoutMs = Math.Min(remainingAfterHsMs, CodexExecFallbackCapMs);
                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "CLI_CODEX_APPSERVER_FALLBACK_EXEC cap_ms={0} reason={1}",
                    cappedFallbackTimeoutMs,
                    SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(errorDetail, 160))));

                long execElapsed;
                bool execTimedOut;
                Dictionary<string, object> fbResp = TryExecuteCodexExecTurn(
                    exe,
                    model,
                    systemPrompt,
                    geminiContents,
                    geminiTools,
                    workload,
                    sandboxDir,
                    cappedFallbackTimeoutMs,
                    cancel,
                    out usedModel,
                    out execElapsed,
                    out execTimedOut,
                    out errorDetail);
                elapsedMs = Math.Max(totalSw.ElapsedMilliseconds, execElapsed);
                if (fbResp == null && !cancel.IsCancellationRequested &&
                    (execTimedOut || appServerTimedOut || handshakeFailed) &&
                    !IsBridgeOnCircuitCooldown(BridgeCodex, out cbReason, out cbNotice, out cbRemaining))
                {
                    RecordCliTimeout(BridgeCodex, errorDetail);
                }
                return fbResp;
            }

            bool directExecTimedOut;
            Dictionary<string, object> directResp = TryExecuteCodexExecTurn(
                exe,
                model,
                systemPrompt,
                geminiContents,
                geminiTools,
                workload,
                sandboxDir,
                timeoutMs,
                cancel,
                out usedModel,
                out elapsedMs,
                out directExecTimedOut,
                out errorDetail);
            if (directResp == null && !cancel.IsCancellationRequested && directExecTimedOut &&
                !IsBridgeOnCircuitCooldown(BridgeCodex, out cbReason, out cbNotice, out cbRemaining))
            {
                RecordCliTimeout(BridgeCodex, errorDetail);
            }
            return directResp;
        }

        private static Dictionary<string, object> TryExecuteCodexAppServerTurn(
            string exe,
            string model,
            string effort,
            string systemPrompt,
            List<object> geminiContents,
            List<object> geminiTools,
            AiWorkload workload,
            string sandboxDir,
            int timeoutMs,
            CancellationToken cancel,
            out string usedModel,
            out long elapsedMs,
            out bool handshakeFailed,
            out bool timedOut,
            out string errorDetail)
        {
            usedModel = "codex_cli:" + model;
            elapsedMs = 0;
            handshakeFailed = false;
            timedOut = false;
            errorDetail = string.Empty;

            var turnTotalSw = Stopwatch.StartNew();
            int effectiveTotalTimeoutMs = timeoutMs > 0 ? timeoutMs : DefaultFastTimeoutMs;
            int totalHsBudgetMs = Math.Min(CodexAppServerHandshakeTimeoutMs, effectiveTotalTimeoutMs);

            string compactSys = BuildCompactCliSystemPromptForBridge(systemPrompt, geminiTools);
            string sysHash = ComputeShortSha256(compactSys);
            int totalContents = geminiContents != null ? geminiContents.Count : 0;

            WarmCodexAppServerWorker worker = null;
            WarmCodexAppServerWorker staleToRetire = null;
            WarmCodexAppServerWorker staleStandbyToRetire = null;
            bool isDeltaTurn = false;
            bool needNewThread = false;
            bool promotedStandby = false;
            int deltaStartIdx = 0;
            string modeLabel = "app_cold";
            bool rotatedForBloat = false;
            int rotatedTurns = 0;

            lock (WarmPoolLock)
            {
                if (_activeCodexWorker != null)
                {
                    bool aliveAndFresh = _activeCodexWorker.IsAlive && !_activeCodexWorker.IsExpired(StandbyMaxIdleMs);
                    if (!aliveAndFresh)
                    {
                        staleToRetire = _activeCodexWorker;
                        _activeCodexWorker = null;
                    }
                    else if (ShouldRotateWarmCodexProcess(_activeCodexWorker.TurnsUsed))
                    {
                        rotatedForBloat = true;
                        rotatedTurns = _activeCodexWorker.TurnsUsed;
                        staleToRetire = _activeCodexWorker;
                        _activeCodexWorker = null;
                        modeLabel = "app_rotated";
                    }
                    else
                    {
                        bool activeMatchesTask =
                            !_activeCodexWorker.ForceNewThreadOnNextTurn &&
                            !string.IsNullOrEmpty(_activeCodexWorker.ThreadId) &&
                            string.Equals(_activeCodexWorker.Model, model, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(_activeCodexWorker.Effort, effort, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(_activeCodexWorker.SysPromptHash, sysHash, StringComparison.Ordinal) &&
                            _activeCodexWorker.LastConsumedContentCount > 0 &&
                            totalContents > _activeCodexWorker.LastConsumedContentCount;

                        worker = _activeCodexWorker;
                        _activeCodexWorker = null;
                        if (activeMatchesTask)
                        {
                            isDeltaTurn = true;
                            deltaStartIdx = worker.LastConsumedContentCount;
                            modeLabel = "app_warm_delta";
                        }
                        else
                        {
                            needNewThread = true;
                            modeLabel = "app_warm_new_thread";
                        }
                    }
                }

                // Double-buffer promotion: promote pre-initialized standby codex app-server instantaneously (<150ms!)
                if (worker == null && _standbyCodexWorker != null)
                {
                    if (_standbyCodexWorker.IsAlive && !_standbyCodexWorker.IsExpired(StandbyMaxIdleMs))
                    {
                        worker = _standbyCodexWorker;
                        _standbyCodexWorker = null;
                        needNewThread = true;
                        promotedStandby = true;
                        modeLabel = rotatedForBloat ? "app_standby_rotated" : "app_standby_promoted";
                    }
                    else
                    {
                        staleStandbyToRetire = _standbyCodexWorker;
                        _standbyCodexWorker = null;
                    }
                }
            }

            if (rotatedForBloat)
            {
                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "CLI_WARM_ROTATE_PROCESS bridge=codex_cli turns={0} max_turns={1} mode={2}",
                    rotatedTurns,
                    MaxWarmCodexProcessTurns,
                    modeLabel));
            }

            if (staleToRetire != null)
            {
                staleToRetire.RetireAsync();
            }
            if (staleStandbyToRetire != null)
            {
                staleStandbyToRetire.RetireAsync();
            }
            if (promotedStandby)
            {
                EnsureCodexStandbyWarming();
            }

            if (worker != null && needNewThread)
            {
                bool threadFatal = false;
                string threadErr = string.Empty;
                int remThreadMs = totalHsBudgetMs - (int)turnTotalSw.ElapsedMilliseconds;
                if (remThreadMs <= 0 || !worker.StartNewThread(model, effort, compactSys, sysHash, sandboxDir, remThreadMs, cancel, out threadFatal, out threadErr))
                {
                    worker.RetireAsync();
                    worker = null;
                    if (cancel.IsCancellationRequested)
                    {
                        EnsureCodexStandbyWarming();
                        elapsedMs = turnTotalSw.ElapsedMilliseconds;
                        errorDetail = "cancelled";
                        return null;
                    }
                    string effThreadErr = remThreadMs <= 0
                        ? ("codex_app_server_handshake_timeout_" + totalHsBudgetMs.ToString(CultureInfo.InvariantCulture) + "ms")
                        : threadErr;
                    if (remThreadMs > 0 && (threadFatal || IsFatalCliErrorMessage(threadErr)))
                    {
                        TripBridgeCircuitBreaker(BridgeCodex, threadErr);
                        elapsedMs = turnTotalSw.ElapsedMilliseconds;
                        errorDetail = SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(threadErr, 220));
                        TrayLogger.Log("CLI_BRIDGE_ERR bridge=codex_cli mode=app_new_thread model=" + model + " " + errorDetail);
                        return null;
                    }

                    // Enforce single shared 2800ms handshake deadline: do not chain a cold spawn if budget is nearly spent
                    int remAfterThreadMs = totalHsBudgetMs - (int)turnTotalSw.ElapsedMilliseconds;
                    if (remAfterThreadMs < 800)
                    {
                        elapsedMs = turnTotalSw.ElapsedMilliseconds;
                        errorDetail = "codex_app_server_handshake_failed: " + SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(effThreadErr, 220));
                        TrayLogger.Log("CLI_BRIDGE_ERR bridge=codex_cli mode=" + modeLabel + " model=" + model + " ms=" + elapsedMs + " " + errorDetail);
                        handshakeFailed = true;
                        timedOut = true;
                        return null;
                    }
                    modeLabel = "app_cold";
                }
            }

            if (worker == null)
            {
                int remColdHsMs = totalHsBudgetMs - (int)turnTotalSw.ElapsedMilliseconds;
                if (remColdHsMs <= 0)
                {
                    elapsedMs = turnTotalSw.ElapsedMilliseconds;
                    errorDetail = "codex_app_server_handshake_timeout_" + totalHsBudgetMs.ToString(CultureInfo.InvariantCulture) + "ms";
                    TrayLogger.Log("CLI_BRIDGE_ERR bridge=codex_cli mode=" + modeLabel + " model=" + model + " ms=" + elapsedMs + " " + errorDetail);
                    handshakeFailed = true;
                    timedOut = true;
                    return null;
                }

                bool launchFatal;
                string launchErr;
                worker = WarmCodexAppServerWorker.TrySpawnAndInitialize(
                    exe,
                    model,
                    effort,
                    compactSys,
                    sysHash,
                    sandboxDir,
                    remColdHsMs,
                    cancel,
                    out launchFatal,
                    out launchErr);

                if (worker == null)
                {
                    elapsedMs = turnTotalSw.ElapsedMilliseconds;
                    if (cancel.IsCancellationRequested)
                    {
                        EnsureCodexStandbyWarming();
                        errorDetail = "cancelled";
                        return null;
                    }
                    errorDetail = "codex_app_server_handshake_failed: " + SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(launchErr, 220));
                    TrayLogger.Log("CLI_BRIDGE_ERR bridge=codex_cli mode=" + modeLabel + " model=" + model + " ms=" + elapsedMs + " " + errorDetail);
                    if (launchFatal || IsFatalCliErrorMessage(launchErr))
                    {
                        TripBridgeCircuitBreaker(BridgeCodex, launchErr);
                        return null;
                    }
                    handshakeFailed = true;
                    timedOut = true;
                    return null;
                }
            }

            // v16: Always keep a hot standby Codex app-server warming in background during active turns
            // so preemption/steering/barge-in promotes in <150ms instead of 10.5s app_cold restarts.
            EnsureCodexStandbyWarming();

            string latestImgB64;
            string latestImgMime;
            string promptText = SchemaTranslator.BuildCliDeltaTurnPromptFromCanonical(
                geminiContents,
                isDeltaTurn ? deltaStartIdx : 0,
                !isDeltaTurn,
                out latestImgB64,
                out latestImgMime);

            string imagePath = string.Empty;
            bool imageCleanupDelegatedToRetire = false;
            try
            {
                bool includeImg = (workload != AiWorkload.TextSummary) && !string.IsNullOrEmpty(latestImgB64);
                if (includeImg)
                {
                    byte[] imgBytes = null;
                    try { imgBytes = Convert.FromBase64String(latestImgB64); } catch { imgBytes = null; }
                    if (imgBytes != null && imgBytes.Length > 0)
                    {
                        string ext = (latestImgMime != null && latestImgMime.IndexOf("png", StringComparison.OrdinalIgnoreCase) >= 0) ? ".png" : ".jpg";
                        string token = Guid.NewGuid().ToString("N").Substring(0, 12);
                        imagePath = Path.Combine(sandboxDir, "shot_" + token + ext);
                        File.WriteAllBytes(imagePath, imgBytes);
                    }
                }

                int remTurnMs = effectiveTotalTimeoutMs - (int)turnTotalSw.ElapsedMilliseconds;
                if (remTurnMs <= 0)
                {
                    imageCleanupDelegatedToRetire = !string.IsNullOrEmpty(imagePath);
                    worker.RetireAsync(imagePath);
                    EnsureCodexStandbyWarming();
                    elapsedMs = turnTotalSw.ElapsedMilliseconds;
                    timedOut = true;
                    errorDetail = "codex_app_server_timeout_" + effectiveTotalTimeoutMs.ToString(CultureInfo.InvariantCulture) + "ms";
                    return null;
                }

                Dictionary<string, object> outputSchemaObj = BuildCodexAppServerOutputSchema(geminiTools);
                WarmTurnResult turn = worker.SendTurn(promptText, imagePath, outputSchemaObj, remTurnMs, cancel);
                elapsedMs = turnTotalSw.ElapsedMilliseconds;

                if (!string.IsNullOrEmpty(turn.ResolvedModel))
                {
                    usedModel = "codex_cli:" + turn.ResolvedModel;
                }

                if (turn.Cancelled)
                {
                    imageCleanupDelegatedToRetire = !string.IsNullOrEmpty(imagePath);
                    worker.RetireAsync(imagePath);
                    EnsureCodexStandbyWarming();
                    errorDetail = "cancelled";
                    return null;
                }

                if (turn.TimedOut || turn.WorkerDied || turn.IsErrorEvent)
                {
                    imageCleanupDelegatedToRetire = !string.IsNullOrEmpty(imagePath);
                    worker.RetireAsync(imagePath);
                    timedOut = turn.TimedOut;
                    string rawErr = !string.IsNullOrEmpty(turn.ErrorDetail) ? turn.ErrorDetail : turn.ResultText;
                    errorDetail = string.IsNullOrEmpty(rawErr)
                        ? "codex_app_server_turn_failed"
                        : SecurityPolicy.ScrubSecretsForLog(ExtractBestFatalOrErrorLine(rawErr, 240));
                    TrayLogger.Log("CLI_BRIDGE_ERR bridge=codex_cli mode=" + modeLabel + " model=" + model + " ms=" + elapsedMs + " " + errorDetail);

                    string fatalCode;
                    string fatalNotice;
                    int fatalCooldown;
                    if (!string.IsNullOrEmpty(ClassifyCliFatalError(rawErr, out fatalCode, out fatalNotice, out fatalCooldown)))
                    {
                        TripBridgeCircuitBreaker(BridgeCodex, rawErr);
                    }
                    else
                    {
                        EnsureCodexStandbyWarming();
                    }
                    return null;
                }

                Dictionary<string, object> canonical = ParseCodexAppServerOutput(turn.ResultText);
                if (canonical != null)
                {
                    RecordCliSuccess(BridgeCodex);
                    worker.TurnsUsed++;
                    worker.LastConsumedContentCount = totalContents;

                    bool parked = false;
                    bool retireAtLimit = ShouldRotateWarmCodexProcess(worker.TurnsUsed);
                    lock (WarmPoolLock)
                    {
                        if (!_shutdownRequested && !retireAtLimit && _activeCodexWorker == null && worker.IsAlive)
                        {
                            _activeCodexWorker = worker;
                            parked = true;
                        }
                    }
                    if (!parked)
                    {
                        imageCleanupDelegatedToRetire = !string.IsNullOrEmpty(imagePath);
                        worker.RetireAsync(imagePath);
                    }
                    EnsureCodexStandbyWarming();

                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "CLI_BRIDGE_OK bridge=codex_cli mode={0} model={1} turn={2} ms={3} pid={4}",
                        modeLabel,
                        string.IsNullOrEmpty(turn.ResolvedModel) ? model : turn.ResolvedModel,
                        worker.TurnsUsed,
                        elapsedMs,
                        worker.ProcessId));
                    return canonical;
                }

                imageCleanupDelegatedToRetire = !string.IsNullOrEmpty(imagePath);
                worker.RetireAsync(imagePath);
                EnsureCodexStandbyWarming();
                errorDetail = "codex_app_server_unparseable_response: " + SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(turn.ResultText, 180));
                TrayLogger.Log("CLI_BRIDGE_ERR bridge=codex_cli mode=" + modeLabel + " " + errorDetail);
                return null;
            }
            catch (Exception ex)
            {
                if (worker != null)
                {
                    imageCleanupDelegatedToRetire = !string.IsNullOrEmpty(imagePath);
                    worker.RetireAsync(imagePath);
                }
                EnsureCodexStandbyWarming();
                elapsedMs = turnTotalSw.ElapsedMilliseconds;
                errorDetail = "codex_app_server_exception: " + SecurityPolicy.ScrubSecretsForLog(ex.Message);
                TrayLogger.Log("CLI_BRIDGE_ERR bridge=codex_cli mode=" + modeLabel + " " + errorDetail);
                return null;
            }
            finally
            {
                if (!string.IsNullOrEmpty(imagePath))
                {
                    bool deletedNow = SafeDeleteFile(imagePath);
                    if (!deletedNow && !imageCleanupDelegatedToRetire)
                    {
                        string pathForRetry = imagePath;
                        ThreadPool.QueueUserWorkItem(delegate
                        {
                            SafeDeleteFileWithRetry(pathForRetry, 4, 80);
                        });
                    }
                }
            }
        }

        private static Dictionary<string, object> BuildCodexAppServerOutputSchema(List<object> geminiTools)
        {
            var toolNames = new List<object>();
            try
            {
                string baseSchemaJson = SchemaTranslator.BuildCliActionEnvelopeJsonSchema(geminiTools);
                Dictionary<string, object> parsed = SchemaTranslator.ParseJsonObject(baseSchemaJson);
                var props = parsed != null && parsed.ContainsKey("properties") ? (parsed["properties"] as Dictionary<string, object>) : null;
                var tcProp = props != null && props.ContainsKey("tool_calls") ? (props["tool_calls"] as Dictionary<string, object>) : null;
                var items = tcProp != null && tcProp.ContainsKey("items") ? (tcProp["items"] as Dictionary<string, object>) : null;
                var itemProps = items != null && items.ContainsKey("properties") ? (items["properties"] as Dictionary<string, object>) : null;
                var nameObj = itemProps != null && itemProps.ContainsKey("name") ? (itemProps["name"] as Dictionary<string, object>) : null;
                var enumList = nameObj != null && nameObj.ContainsKey("enum") ? (nameObj["enum"] as IList) : null;
                if (enumList != null)
                {
                    for (int i = 0; i < enumList.Count; i++)
                    {
                        if (enumList[i] != null) toolNames.Add(enumList[i].ToString());
                    }
                }
            }
            catch { }

            var nameSchema = new Dictionary<string, object>(2, StringComparer.Ordinal);
            nameSchema["type"] = "string";
            if (toolNames.Count > 0)
            {
                nameSchema["enum"] = toolNames;
            }

            var argsSchema = new Dictionary<string, object>(2, StringComparer.Ordinal);
            argsSchema["type"] = "string";
            argsSchema["description"] = "JSON object string of tool arguments, e.g. {}";

            var itemProperties = new Dictionary<string, object>(2, StringComparer.Ordinal);
            itemProperties["name"] = nameSchema;
            itemProperties["args"] = argsSchema;

            var itemSchema = new Dictionary<string, object>(4, StringComparer.Ordinal);
            itemSchema["type"] = "object";
            itemSchema["additionalProperties"] = false;
            itemSchema["properties"] = itemProperties;
            itemSchema["required"] = new string[] { "name", "args" };

            var toolCallsSchema = new Dictionary<string, object>(2, StringComparer.Ordinal);
            toolCallsSchema["type"] = "array";
            toolCallsSchema["items"] = itemSchema;

            var screenCheckSchema = new Dictionary<string, object>(1, StringComparer.Ordinal);
            screenCheckSchema["type"] = "string";

            var replySchema = new Dictionary<string, object>(1, StringComparer.Ordinal);
            replySchema["type"] = "string";

            var rootProperties = new Dictionary<string, object>(3, StringComparer.Ordinal);
            rootProperties["screen_check"] = screenCheckSchema;
            rootProperties["reply"] = replySchema;
            rootProperties["tool_calls"] = toolCallsSchema;

            var rootSchema = new Dictionary<string, object>(4, StringComparer.Ordinal);
            rootSchema["type"] = "object";
            rootSchema["additionalProperties"] = false;
            rootSchema["properties"] = rootProperties;
            rootSchema["required"] = new string[] { "screen_check", "reply", "tool_calls" };
            return rootSchema;
        }

        private static Dictionary<string, object> ParseCodexAppServerOutput(string rawText)
        {
            if (string.IsNullOrWhiteSpace(rawText)) return null;

            string normalizedJson = rawText;
            try
            {
                Dictionary<string, object> parsed = SchemaTranslator.ParseJsonObject(rawText.Trim());
                if (parsed != null && parsed.ContainsKey("tool_calls"))
                {
                    IList calls = parsed["tool_calls"] as IList;
                    if (calls != null)
                    {
                        bool modified = false;
                        for (int i = 0; i < calls.Count; i++)
                        {
                            var tc = calls[i] as Dictionary<string, object>;
                            if (tc != null && !tc.ContainsKey("args") && tc.ContainsKey("args_json"))
                            {
                                tc["args"] = tc["args_json"];
                                modified = true;
                            }
                        }
                        if (modified)
                        {
                            normalizedJson = SchemaTranslator.SerializeJson(parsed);
                        }
                    }
                }
            }
            catch { }

            Dictionary<string, object> canonical = SchemaTranslator.ConvertCliActionEnvelopeToCanonical(normalizedJson);
            if (canonical != null)
            {
                return canonical;
            }

            string cleanReply = rawText.Trim();
            if (cleanReply.Length > 0 && cleanReply.Length <= 2400 &&
                cleanReply.IndexOf("\"tool_calls\"", StringComparison.OrdinalIgnoreCase) < 0)
            {
                var fallbackEnv = new Dictionary<string, object>(2, StringComparer.Ordinal);
                fallbackEnv["reply"] = cleanReply;
                fallbackEnv["tool_calls"] = new List<object>(0);
                return SchemaTranslator.ConvertCliActionEnvelopeToCanonical(SchemaTranslator.SerializeJson(fallbackEnv));
            }

            return null;
        }

        private static Dictionary<string, object> TryExecuteCodexExecTurn(
            string exe,
            string model,
            string systemPrompt,
            List<object> geminiContents,
            List<object> geminiTools,
            AiWorkload workload,
            string sandboxDir,
            int timeoutMs,
            CancellationToken cancel,
            out string usedModel,
            out long elapsedMs,
            out bool timedOut,
            out string errorDetail)
        {
            usedModel = "codex_cli:" + model;
            elapsedMs = 0;
            timedOut = false;
            errorDetail = string.Empty;

            string schemaJson = SchemaTranslator.BuildCliActionEnvelopeJsonSchema(geminiTools);
            string latestImgB64;
            string latestImgMime;
            string promptText = SchemaTranslator.BuildCliPromptFromCanonical(
                systemPrompt,
                geminiContents,
                geminiTools,
                true,
                out latestImgB64,
                out latestImgMime);

            string token = Guid.NewGuid().ToString("N").Substring(0, 12);
            string schemaPath = Path.Combine(sandboxDir, "schema_" + token + ".json");
            string imagePath = string.Empty;

            try
            {
                WriteFileAtomicUtf8(schemaPath, schemaJson);

                bool includeImg = (workload != AiWorkload.TextSummary) && !string.IsNullOrEmpty(latestImgB64);
                if (includeImg)
                {
                    byte[] imgBytes = null;
                    try { imgBytes = Convert.FromBase64String(latestImgB64); } catch { imgBytes = null; }
                    if (imgBytes != null && imgBytes.Length > 0)
                    {
                        string ext = (latestImgMime != null && latestImgMime.IndexOf("png", StringComparison.OrdinalIgnoreCase) >= 0) ? ".png" : ".jpg";
                        imagePath = Path.Combine(sandboxDir, "shot_" + token + ext);
                        File.WriteAllBytes(imagePath, imgBytes);
                    }
                }

                string args = BuildCodexCliArguments(model, imagePath, schemaPath);
                byte[] stdinBytes = Utf8NoBom.GetBytes(promptText);

                ProcessRunResult run = RunSubprocessWithJobObject(
                    exe,
                    args,
                    sandboxDir,
                    stdinBytes,
                    BridgeCodex,
                    timeoutMs,
                    cancel);
                elapsedMs = run.ElapsedMs;

                if (run.Cancelled)
                {
                    errorDetail = "cancelled";
                    return null;
                }
                if (!run.Started)
                {
                    errorDetail = "codex_cli_launch_failed: " + SecurityPolicy.ScrubSecretsForLog(run.LaunchError);
                    return null;
                }
                if (run.TimedOut)
                {
                    timedOut = true;
                    errorDetail = "codex_cli_timeout_" + timeoutMs.ToString(CultureInfo.InvariantCulture) + "ms";
                    return null;
                }

                Dictionary<string, object> canonical = ParseCodexJsonlOutput(run.StdOut);
                if (canonical != null)
                {
                    RecordCliSuccess(BridgeCodex);
                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "CLI_BRIDGE_OK bridge=codex_cli mode=exec model={0} ms={1}",
                        model,
                        elapsedMs));
                    return canonical;
                }

                // RC-11 + C5: classify fatal errors ONLY from stderr and structured JSONL error events (NEVER raw assistant stdout prose!)
                string jsonlErrs = ExtractCodexJsonlErrorEventsOnly(run.StdOut);
                string structuredErrSource = ((run.StdErr ?? string.Empty) + "\n" + jsonlErrs).Trim();
                string bestErrLine = ExtractBestFatalOrErrorLine(structuredErrSource, 220);
                string safeErr = SecurityPolicy.ScrubSecretsForLog(bestErrLine);
                if (string.IsNullOrEmpty(safeErr))
                {
                    safeErr = SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(run.StdOut, 200));
                }
                errorDetail = "codex_cli_exit_" + run.ExitCode.ToString(CultureInfo.InvariantCulture) +
                    (string.IsNullOrEmpty(safeErr) ? string.Empty : (": " + safeErr));
                TrayLogger.Log("CLI_BRIDGE_ERR bridge=codex_cli mode=exec " + errorDetail);

                string fatalCode;
                string fatalNotice;
                int fatalCooldown;
                if (!string.IsNullOrEmpty(ClassifyCliFatalError(structuredErrSource, out fatalCode, out fatalNotice, out fatalCooldown)))
                {
                    TripBridgeCircuitBreaker(BridgeCodex, structuredErrSource);
                }
                return null;
            }
            catch (Exception ex)
            {
                errorDetail = "codex_cli_exception: " + SecurityPolicy.ScrubSecretsForLog(ex.Message);
                return null;
            }
            finally
            {
                SafeDeleteFile(schemaPath);
                SafeDeleteFile(imagePath);
            }
        }

        private static string ExtractCodexJsonlErrorEventsOnly(string stdout)
        {
            if (string.IsNullOrWhiteSpace(stdout)) return string.Empty;
            var sb = new StringBuilder(512);
            string[] lines = stdout.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] != '{') continue;
                Dictionary<string, object> ev = SchemaTranslator.ParseJsonObject(line);
                if (ev == null) continue;

                string evType = ReadString(ev, "type").Trim().ToLowerInvariant();
                bool isErrorEvent =
                    evType == "error" ||
                    evType == "turn.failed" ||
                    evType == "response.failed" ||
                    evType == "failed" ||
                    ev.ContainsKey("error") ||
                    ev.ContainsKey("codexErrorInfo");

                if (!isErrorEvent) continue;

                string msg = ReadString(ev, "message").Trim();
                string errCode = ReadString(ev, "codexErrorInfo").Trim();
                object errObj;
                if (ev.TryGetValue("error", out errObj) && errObj != null)
                {
                    var errDict = errObj as Dictionary<string, object>;
                    if (errDict != null)
                    {
                        string innerCode = ReadString(errDict, "codexErrorInfo").Trim();
                        string innerMsg = ReadString(errDict, "message").Trim();
                        if (!string.IsNullOrEmpty(innerCode)) errCode = innerCode;
                        if (!string.IsNullOrEmpty(innerMsg)) msg = innerMsg;
                    }
                    else if (string.IsNullOrEmpty(msg))
                    {
                        msg = errObj.ToString();
                    }
                }

                if (sb.Length > 0) sb.Append('\n');
                if (!string.IsNullOrEmpty(errCode) && !string.IsNullOrEmpty(msg))
                {
                    sb.Append(errCode).Append(": ").Append(msg);
                }
                else if (!string.IsNullOrEmpty(msg))
                {
                    sb.Append(msg);
                }
                else if (!string.IsNullOrEmpty(errCode))
                {
                    sb.Append(errCode);
                }
                else
                {
                    sb.Append(FirstLineOrTrim(line, 240));
                }
            }
            return sb.ToString();
        }

        private static string BuildClaudeStreamJsonMessage(string promptText, string imageBase64, string imageMimeType)
        {
            var contentBlocks = new List<object>(2);

            if (!string.IsNullOrEmpty(imageBase64))
            {
                string mime = string.IsNullOrEmpty(imageMimeType) ? "image/jpeg" : imageMimeType;
                if (string.Equals(mime, "image/jpg", StringComparison.OrdinalIgnoreCase))
                {
                    mime = "image/jpeg";
                }

                var src = new Dictionary<string, object>(3, StringComparer.Ordinal);
                src["type"] = "base64";
                src["media_type"] = mime;
                src["data"] = imageBase64;

                var imgBlock = new Dictionary<string, object>(2, StringComparer.Ordinal);
                imgBlock["type"] = "image";
                imgBlock["source"] = src;
                contentBlocks.Add(imgBlock);
            }

            var txtBlock = new Dictionary<string, object>(2, StringComparer.Ordinal);
            txtBlock["type"] = "text";
            txtBlock["text"] = promptText ?? string.Empty;
            contentBlocks.Add(txtBlock);

            var msgObj = new Dictionary<string, object>(2, StringComparer.Ordinal);
            msgObj["role"] = "user";
            msgObj["content"] = contentBlocks;

            var envelope = new Dictionary<string, object>(2, StringComparer.Ordinal);
            envelope["type"] = "user";
            envelope["message"] = msgObj;

            return SchemaTranslator.SerializeJson(envelope);
        }

        private static Dictionary<string, object> ParseClaudeStreamJsonOutput(string stdout)
        {
            if (string.IsNullOrWhiteSpace(stdout)) return null;

            string[] lines = stdout.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            Dictionary<string, object> lastCanonical = null;

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] != '{') continue;

                Dictionary<string, object> ev = SchemaTranslator.ParseJsonObject(line);
                if (ev == null) continue;

                string evType = ReadString(ev, "type").ToLowerInvariant();
                if (evType == "result")
                {
                    // Prefer structured_output when --json-schema was enforced
                    object soObj;
                    if (ev.TryGetValue("structured_output", out soObj) && soObj != null)
                    {
                        string soJson = soObj is string ? (string)soObj : SchemaTranslator.SerializeJson(soObj);
                        Dictionary<string, object> cand = SchemaTranslator.ConvertCliActionEnvelopeToCanonical(soJson);
                        if (cand != null)
                        {
                            lastCanonical = cand;
                            continue;
                        }
                    }

                    object resObj;
                    if (ev.TryGetValue("result", out resObj) && resObj != null)
                    {
                        string resStr = resObj is string ? (string)resObj : SchemaTranslator.SerializeJson(resObj);
                        Dictionary<string, object> cand = SchemaTranslator.ConvertCliActionEnvelopeToCanonical(resStr);
                        if (cand != null)
                        {
                            lastCanonical = cand;
                            continue;
                        }
                    }
                }
                else if (evType == "assistant")
                {
                    var msg = ev.ContainsKey("message") ? (ev["message"] as Dictionary<string, object>) : null;
                    if (msg != null)
                    {
                        var blocks = msg.ContainsKey("content") ? (msg["content"] as IList) : null;
                        if (blocks != null)
                        {
                            for (int b = 0; b < blocks.Count; b++)
                            {
                                var blk = blocks[b] as Dictionary<string, object>;
                                if (blk == null) continue;
                                if (string.Equals(ReadString(blk, "type"), "text", StringComparison.OrdinalIgnoreCase))
                                {
                                    Dictionary<string, object> cand = SchemaTranslator.ConvertCliActionEnvelopeToCanonical(ReadString(blk, "text"));
                                    if (cand != null) lastCanonical = cand;
                                }
                            }
                        }
                    }
                }
            }

            if (lastCanonical != null)
            {
                return lastCanonical;
            }

            // Fallback: attempt direct action envelope parse on full stdout
            return SchemaTranslator.ConvertCliActionEnvelopeToCanonical(stdout);
        }

        private static Dictionary<string, object> ParseCodexJsonlOutput(string stdout)
        {
            if (string.IsNullOrWhiteSpace(stdout)) return null;

            string[] lines = stdout.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            Dictionary<string, object> lastCanonical = null;

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] != '{') continue;

                Dictionary<string, object> ev = SchemaTranslator.ParseJsonObject(line);
                if (ev == null) continue;

                string evType = ReadString(ev, "type").ToLowerInvariant();
                if (evType == "item.completed" || evType == "item.created")
                {
                    var item = ev.ContainsKey("item") ? (ev["item"] as Dictionary<string, object>) : null;
                    if (item != null)
                    {
                        string text = ReadString(item, "text");
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            Dictionary<string, object> cand = SchemaTranslator.ConvertCliActionEnvelopeToCanonical(text);
                            if (cand != null)
                            {
                                lastCanonical = cand;
                                continue;
                            }
                        }

                        var content = item.ContainsKey("content") ? (item["content"] as IList) : null;
                        if (content != null)
                        {
                            for (int c = 0; c < content.Count; c++)
                            {
                                var blk = content[c] as Dictionary<string, object>;
                                if (blk == null) continue;
                                string blkText = ReadString(blk, "text");
                                if (!string.IsNullOrWhiteSpace(blkText))
                                {
                                    Dictionary<string, object> cand = SchemaTranslator.ConvertCliActionEnvelopeToCanonical(blkText);
                                    if (cand != null) lastCanonical = cand;
                                }
                            }
                        }
                    }
                }
                else if (ev.ContainsKey("tool_calls") || ev.ContainsKey("reply"))
                {
                    Dictionary<string, object> cand = SchemaTranslator.ConvertCliActionEnvelopeToCanonical(line);
                    if (cand != null) lastCanonical = cand;
                }
            }

            if (lastCanonical != null)
            {
                return lastCanonical;
            }

            return SchemaTranslator.ConvertCliActionEnvelopeToCanonical(stdout);
        }

        private static bool ParseClaudeAuthStatus(string stdout, string stderr, int exitCode)
        {
            string combined = ((stdout ?? string.Empty) + "\n" + (stderr ?? string.Empty)).Trim();
            Dictionary<string, object> obj = SchemaTranslator.ParseJsonObject(stdout);
            if (obj == null)
            {
                int brace = combined.IndexOf('{');
                int endBrace = combined.LastIndexOf('}');
                if (brace >= 0 && endBrace > brace)
                {
                    obj = SchemaTranslator.ParseJsonObject(combined.Substring(brace, endBrace - brace + 1));
                }
            }

            if (obj != null)
            {
                object loggedObj;
                if (obj.TryGetValue("loggedIn", out loggedObj) && loggedObj != null)
                {
                    if (loggedObj is bool) return (bool)loggedObj;
                    return string.Equals(loggedObj.ToString().Trim(), "true", StringComparison.OrdinalIgnoreCase);
                }
                if (obj.TryGetValue("logged_in", out loggedObj) && loggedObj != null)
                {
                    if (loggedObj is bool) return (bool)loggedObj;
                    return string.Equals(loggedObj.ToString().Trim(), "true", StringComparison.OrdinalIgnoreCase);
                }
                if (obj.TryGetValue("authenticated", out loggedObj) && loggedObj != null)
                {
                    if (loggedObj is bool) return (bool)loggedObj;
                    return string.Equals(loggedObj.ToString().Trim(), "true", StringComparison.OrdinalIgnoreCase);
                }
            }

            if (exitCode == 0)
            {
                string lower = combined.ToLowerInvariant();
                if (lower.IndexOf("not logged in", StringComparison.Ordinal) < 0 &&
                    lower.IndexOf("logged out", StringComparison.Ordinal) < 0 &&
                    (lower.IndexOf("logged in", StringComparison.Ordinal) >= 0 ||
                     lower.IndexOf("authenticated", StringComparison.Ordinal) >= 0))
                {
                    return true;
                }
            }

            return false;
        }

        private static string ExtractClaudeSubscriptionBadge(string stdout)
        {
            if (string.IsNullOrWhiteSpace(stdout)) return string.Empty;
            Dictionary<string, object> obj = SchemaTranslator.ParseJsonObject(stdout);
            if (obj == null)
            {
                int brace = stdout.IndexOf('{');
                int endBrace = stdout.LastIndexOf('}');
                if (brace >= 0 && endBrace > brace)
                {
                    obj = SchemaTranslator.ParseJsonObject(stdout.Substring(brace, endBrace - brace + 1));
                }
            }
            if (obj == null) return string.Empty;
            string raw = ReadString(obj, "subscriptionType").Trim();
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            string low = raw.ToLowerInvariant();
            if (low == "pro") return "Pro";
            if (low == "max") return "Max";
            if (low == "team") return "Team";
            if (low == "enterprise") return "Enterprise";
            return raw.Length <= 20 ? raw : raw.Substring(0, 20);
        }

        private static bool ParseCodexLoginStatus(string stdout, string stderr, int exitCode)
        {
            string combined = ((stdout ?? string.Empty) + "\n" + (stderr ?? string.Empty)).Trim();
            Dictionary<string, object> obj = SchemaTranslator.ParseJsonObject(stdout);
            if (obj != null)
            {
                object val;
                if (obj.TryGetValue("loggedIn", out val) && val is bool) return (bool)val;
                if (obj.TryGetValue("logged_in", out val) && val is bool) return (bool)val;
                if (obj.TryGetValue("authenticated", out val) && val is bool) return (bool)val;
            }

            string lower = combined.ToLowerInvariant();
            if (lower.IndexOf("not logged in", StringComparison.Ordinal) >= 0 ||
                lower.IndexOf("logged out", StringComparison.Ordinal) >= 0 ||
                lower.IndexOf("no credentials", StringComparison.Ordinal) >= 0 ||
                lower.IndexOf("unauthenticated", StringComparison.Ordinal) >= 0)
            {
                return false;
            }

            if (exitCode == 0 &&
                (lower.IndexOf("logged in", StringComparison.Ordinal) >= 0 ||
                 lower.IndexOf("authenticated", StringComparison.Ordinal) >= 0 ||
                 lower.IndexOf("chatgpt", StringComparison.Ordinal) >= 0 ||
                 lower.IndexOf("subscription", StringComparison.Ordinal) >= 0 ||
                 lower.IndexOf("api key", StringComparison.Ordinal) >= 0))
            {
                return true;
            }

            return false;
        }

        internal static bool TryResolveCmdShimToDirectTarget(
            string cmdPath,
            out string directExePath,
            out string prependedArg)
        {
            directExePath = string.Empty;
            prependedArg = string.Empty;

            if (string.IsNullOrWhiteSpace(cmdPath)) return false;
            try
            {
                if (!File.Exists(cmdPath) || SecurityPolicy.IsReparsePointPath(cmdPath))
                {
                    return false;
                }

                var fi = new FileInfo(cmdPath);
                if (fi.Length <= 0L || fi.Length > 16384L)
                {
                    return false;
                }

                string rawDir = Path.GetDirectoryName(cmdPath);
                if (string.IsNullOrEmpty(rawDir)) return false;
                string cmdDir = Path.GetFullPath(rawDir);
                string cmdDirWithSep = cmdDir.EndsWith("\\", StringComparison.Ordinal) ? cmdDir : (cmdDir + "\\");

                string content = File.ReadAllText(cmdPath, Utf8NoBom);
                if (string.IsNullOrWhiteSpace(content)) return false;

                string foundJsEntry = string.Empty;
                string[] lines = content.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    int searchIdx = 0;
                    while (searchIdx < line.Length)
                    {
                        int relStart;
                        if (!TryFindNextDp0Token(line, searchIdx, out relStart))
                        {
                            break;
                        }

                        int relEnd = relStart;
                        while (relEnd < line.Length)
                        {
                            char c = line[relEnd];
                            if (c == '"' || c == '\'' || char.IsWhiteSpace(c))
                            {
                                break;
                            }
                            relEnd++;
                        }

                        searchIdx = relEnd + 1;
                        if (relEnd <= relStart) continue;

                        string relPath = line.Substring(relStart, relEnd - relStart).TrimStart('\\', '/');
                        if (!IsSafeShimRelativePath(relPath)) continue;

                        string fullCandidate;
                        try
                        {
                            fullCandidate = Path.GetFullPath(Path.Combine(cmdDir, relPath.Replace('/', '\\')));
                        }
                        catch
                        {
                            continue;
                        }

                        if (!fullCandidate.StartsWith(cmdDirWithSep, StringComparison.OrdinalIgnoreCase)) continue;
                        if (SecurityPolicy.IsReparsePointPath(fullCandidate) || !File.Exists(fullCandidate)) continue;

                        string fileName = Path.GetFileName(fullCandidate) ?? string.Empty;
                        if (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            if (string.Equals(fileName, "node.exe", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }
                            directExePath = fullCandidate;
                            prependedArg = string.Empty;
                            return true;
                        }

                        if (string.IsNullOrEmpty(foundJsEntry) &&
                            (fileName.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
                             fileName.EndsWith(".cjs", StringComparison.OrdinalIgnoreCase) ||
                             fileName.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase)))
                        {
                            foundJsEntry = fullCandidate;
                        }
                    }
                }

                if (!string.IsNullOrEmpty(foundJsEntry))
                {
                    string nodeExe = ResolveNodeExecutable(cmdDir);
                    if (!string.IsNullOrEmpty(nodeExe))
                    {
                        directExePath = nodeExe;
                        prependedArg = QuoteWin32Arg(foundJsEntry);
                        return true;
                    }
                }
            }
            catch { }

            return false;
        }

        private static bool TryFindNextDp0Token(string line, int startIdx, out int relStart)
        {
            relStart = -1;

            int idx1 = line.IndexOf("%dp0%\\", startIdx, StringComparison.OrdinalIgnoreCase);
            int idx2 = line.IndexOf("%~dp0\\", startIdx, StringComparison.OrdinalIgnoreCase);
            int idx3 = line.IndexOf("%dp0%/", startIdx, StringComparison.OrdinalIgnoreCase);
            int idx4 = line.IndexOf("%~dp0/", startIdx, StringComparison.OrdinalIgnoreCase);

            int best = -1;
            int len = 0;
            if (idx1 >= 0 && (best < 0 || idx1 < best)) { best = idx1; len = 6; }
            if (idx2 >= 0 && (best < 0 || idx2 < best)) { best = idx2; len = 6; }
            if (idx3 >= 0 && (best < 0 || idx3 < best)) { best = idx3; len = 6; }
            if (idx4 >= 0 && (best < 0 || idx4 < best)) { best = idx4; len = 6; }

            if (best < 0) return false;
            relStart = best + len;
            return true;
        }

        private static bool IsSafeShimRelativePath(string relPath)
        {
            if (string.IsNullOrWhiteSpace(relPath) || relPath.Length > 260) return false;
            if (relPath.IndexOf("..", StringComparison.Ordinal) >= 0) return false;
            for (int i = 0; i < relPath.Length; i++)
            {
                char c = relPath[i];
                if (c < 0x20 || c == ':' || c == '&' || c == '|' || c == '<' || c == '>' ||
                    c == '^' || c == '!' || c == ';' || c == '%' || c == '`' || c == '*' || c == '?')
                {
                    return false;
                }
            }
            return true;
        }

        private static string ResolveNodeExecutable(string preferredDir)
        {
            if (!string.IsNullOrEmpty(preferredDir))
            {
                string localNode = Path.Combine(preferredDir, "node.exe");
                if (IsUsableExecutableFile(localNode) && !SecurityPolicy.IsReparsePointPath(localNode))
                {
                    return localNode;
                }
            }

            string onPath = FindOnPath("node.exe");
            if (!string.IsNullOrEmpty(onPath) && !SecurityPolicy.IsReparsePointPath(onPath))
            {
                return onPath;
            }

            string pf = SafeGetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = SafeGetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string localApp = SafeGetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var stdCandidates = new List<string>(3);
            if (!string.IsNullOrEmpty(pf)) stdCandidates.Add(Path.Combine(pf, @"nodejs\node.exe"));
            if (!string.IsNullOrEmpty(pf86)) stdCandidates.Add(Path.Combine(pf86, @"nodejs\node.exe"));
            if (!string.IsNullOrEmpty(localApp)) stdCandidates.Add(Path.Combine(localApp, @"Programs\nodejs\node.exe"));
            for (int i = 0; i < stdCandidates.Count; i++)
            {
                if (IsUsableExecutableFile(stdCandidates[i]) && !SecurityPolicy.IsReparsePointPath(stdCandidates[i]))
                {
                    return stdCandidates[i];
                }
            }

            return string.Empty;
        }

        private static ProcessRunResult RunSubprocessWithJobObject(
            string executablePath,
            string arguments,
            string workingDir,
            byte[] stdinBytes,
            string bridgeName,
            int timeoutMs,
            CancellationToken cancel)
        {
            var res = new ProcessRunResult();
            res.ExitCode = -1;
            res.StdOut = string.Empty;
            res.StdErr = string.Empty;

            var sw = Stopwatch.StartNew();
            ZeroBomChildProcess proc = null;
            object killLock = new object();
            bool terminated = false;
            int cancelCallbackFired = 0;

            Action killProcessAndJob = delegate
            {
                lock (killLock)
                {
                    if (terminated) return;
                    terminated = true;
                    try
                    {
                        if (proc != null)
                        {
                            proc.Kill();
                        }
                    }
                    catch { }
                }
            };

            try
            {
                if (cancel.IsCancellationRequested)
                {
                    res.Cancelled = true;
                    return res;
                }

                if (string.IsNullOrWhiteSpace(executablePath))
                {
                    res.LaunchError = "cli_executable_missing";
                    return res;
                }

                string launchFileName = executablePath.Trim();
                string launchArguments = arguments ?? string.Empty;

                // SEC2: NEVER execute .cmd/.bat shims via a command shell!
                // Resolve npm .cmd shims strictly to direct native .exe or node.exe + JS entrypoint, or refuse cleanly.
                bool isBatchWrapper = launchFileName.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                                      launchFileName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
                if (isBatchWrapper)
                {
                    string directExe;
                    string prependedArg;
                    if (!TryResolveCmdShimToDirectTarget(launchFileName, out directExe, out prependedArg))
                    {
                        res.LaunchError = "cli_cmd_shim_unsupported";
                        return res;
                    }
                    launchFileName = directExe;
                    if (!string.IsNullOrEmpty(prependedArg))
                    {
                        launchArguments = string.IsNullOrEmpty(launchArguments)
                            ? prependedArg
                            : (prependedArg + " " + launchArguments);
                    }
                }
                else if (!launchFileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    res.LaunchError = "cli_cmd_shim_unsupported";
                    return res;
                }

                string startErr;
                proc = ZeroBomChildProcess.TryStart(launchFileName, launchArguments, workingDir, bridgeName, out startErr);
                if (proc == null)
                {
                    res.LaunchError = string.IsNullOrEmpty(startErr) ? "process_start_returned_false" : startErr;
                    return res;
                }
                res.Started = true;

                var outSb = new StringBuilder(4096);
                var errSb = new StringBuilder(1024);
                var outDone = new ManualResetEvent(false);
                var errDone = new ManualResetEvent(false);

                StreamReader outReader = proc.StandardOutput;
                StreamReader errReader = proc.StandardError;

                Thread outThread = new Thread(delegate()
                {
                    try { if (outReader != null) ReadStreamBounded(outReader, outSb, MaxStdoutChars); }
                    catch { }
                    finally { try { outDone.Set(); } catch { } }
                });
                outThread.IsBackground = true;
                outThread.Name = "SkydiveCliOut";
                outThread.Start();

                Thread errThread = new Thread(delegate()
                {
                    try { if (errReader != null) ReadStreamBounded(errReader, errSb, MaxStderrChars); }
                    catch { }
                    finally { try { errDone.Set(); } catch { } }
                });
                errThread.IsBackground = true;
                errThread.Name = "SkydiveCliErr";
                errThread.Start();

                CancellationTokenRegistration ctr = default(CancellationTokenRegistration);
                bool hasCtr = false;
                if (cancel.CanBeCanceled)
                {
                    try
                    {
                        ctr = cancel.Register(delegate
                        {
                            Interlocked.Exchange(ref cancelCallbackFired, 1);
                            killProcessAndJob();
                        });
                        hasCtr = true;
                    }
                    catch (ObjectDisposedException)
                    {
                        killProcessAndJob();
                        res.Cancelled = true;
                        return res;
                    }
                }

                try
                {
                    // Stream UTF-8 NO BOM payload directly over raw Win32 pipe and close stdin cleanly!
                    try
                    {
                        Stream stdinStream = proc.StandardInputStream;
                        if (stdinStream != null && stdinBytes != null && stdinBytes.Length > 0)
                        {
                            stdinStream.Write(stdinBytes, 0, stdinBytes.Length);
                            stdinStream.Flush();
                        }
                        proc.CloseStandardInput();
                    }
                    catch { }

                    int effectiveTimeout = timeoutMs > 0 ? timeoutMs : DefaultFastTimeoutMs;
                    bool exited = false;
                    while (!exited)
                    {
                        if (cancel.IsCancellationRequested || Interlocked.CompareExchange(ref cancelCallbackFired, 0, 0) != 0)
                        {
                            res.Cancelled = true;
                            killProcessAndJob();
                            break;
                        }

                        int remaining = effectiveTimeout - (int)sw.ElapsedMilliseconds;
                        if (remaining <= 0)
                        {
                            res.TimedOut = true;
                            killProcessAndJob();
                            break;
                        }

                        int slice = Math.Min(remaining, 50);
                        exited = proc.WaitForExit(slice);
                    }

                    // C1/SEC7: Re-check cancellation immediately after WaitForExit so a process killed
                    // by the cancel callback while inside WaitForExit ALWAYS reports Cancelled=true.
                    if (cancel.IsCancellationRequested || Interlocked.CompareExchange(ref cancelCallbackFired, 0, 0) != 0)
                    {
                        res.Cancelled = true;
                        killProcessAndJob();
                    }

                    if (exited && !res.Cancelled && !res.TimedOut)
                    {
                        outDone.WaitOne(1000);
                        errDone.WaitOne(1000);
                        try { res.ExitCode = proc.ExitCode; } catch { res.ExitCode = -1; }
                        res.StdOut = outSb.ToString();
                        res.StdErr = errSb.ToString();
                    }
                    else if (res.Cancelled)
                    {
                        // Instant non-blocking cancel (<30ms total post-cancel wait)
                        Stopwatch cancelDrainSw = Stopwatch.StartNew();
                        bool gotOut = outDone.WaitOne(15);
                        int remErrWait = 25 - (int)cancelDrainSw.ElapsedMilliseconds;
                        bool gotErr = remErrWait > 0 ? errDone.WaitOne(remErrWait) : errDone.WaitOne(0);
                        res.StdOut = gotOut ? outSb.ToString() : string.Empty;
                        res.StdErr = gotErr ? errSb.ToString() : string.Empty;
                    }
                    else
                    {
                        bool gotOut = outDone.WaitOne(120);
                        bool gotErr = errDone.WaitOne(120);
                        res.StdOut = gotOut ? outSb.ToString() : string.Empty;
                        res.StdErr = gotErr ? errSb.ToString() : string.Empty;
                    }

                    return res;
                }
                finally
                {
                    if (hasCtr)
                    {
                        try { ctr.Dispose(); } catch { }
                    }
                    try { outDone.Close(); } catch { }
                    try { errDone.Close(); } catch { }
                }
            }
            catch (Exception ex)
            {
                if (cancel.IsCancellationRequested || Interlocked.CompareExchange(ref cancelCallbackFired, 0, 0) != 0)
                {
                    res.Cancelled = true;
                }
                else
                {
                    res.LaunchError = ex.Message;
                }
                return res;
            }
            finally
            {
                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;
                killProcessAndJob();
                lock (killLock)
                {
                    if (proc != null)
                    {
                        try { proc.Dispose(); } catch { }
                        proc = null;
                    }
                }
            }
        }

        internal static void TryKillProcessTreeFallback(int pid)
        {
            if (pid <= 0) return;
            Process tk = null;
            try
            {
                string taskkillExe = Path.Combine(Environment.SystemDirectory, "taskkill.exe");
                if (!File.Exists(taskkillExe))
                {
                    taskkillExe = "taskkill.exe";
                }
                var psi = new ProcessStartInfo();
                psi.FileName = taskkillExe;
                psi.Arguments = "/T /F /PID " + pid.ToString(CultureInfo.InvariantCulture);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;

                tk = new Process();
                tk.StartInfo = psi;
                tk.OutputDataReceived += delegate { };
                tk.ErrorDataReceived += delegate { };
                if (tk.Start())
                {
                    try { tk.BeginOutputReadLine(); } catch { }
                    try { tk.BeginErrorReadLine(); } catch { }
                    if (!tk.WaitForExit(5000))
                    {
                        try { tk.Kill(); } catch { }
                    }
                }
            }
            catch { }
            finally
            {
                if (tk != null)
                {
                    try { tk.Dispose(); } catch { }
                }
            }
        }

        private static void ReadStreamBounded(StreamReader reader, StringBuilder target, int maxChars)
        {
            char[] buf = new char[4096];
            while (true)
            {
                int n = reader.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                int room = maxChars - target.Length;
                if (room > 0)
                {
                    target.Append(buf, 0, Math.Min(n, room));
                }
            }
        }

        private static string EnsureIsolatedSandboxDir()
        {
            try
            {
                string baseDir = SafeGetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(baseDir))
                {
                    baseDir = Path.GetTempPath();
                }

                string deskDiveDir = Path.Combine(baseDir, "DeskDive");
                if (SecurityPolicy.HasReparsePointInHierarchy(deskDiveDir)) return string.Empty;
                if (!Directory.Exists(deskDiveDir))
                {
                    Directory.CreateDirectory(deskDiveDir);
                }

                string sandboxDir = Path.Combine(deskDiveDir, "cli_sandbox");
                if (SecurityPolicy.HasReparsePointInHierarchy(sandboxDir)) return string.Empty;

                DirectorySecurity sec = BuildCurrentUserDirectorySecurity();
                if (!Directory.Exists(sandboxDir))
                {
                    if (sec != null)
                    {
                        Directory.CreateDirectory(sandboxDir, sec);
                    }
                    else
                    {
                        Directory.CreateDirectory(sandboxDir);
                    }
                }
                else if (sec != null)
                {
                    try { Directory.SetAccessControl(sandboxDir, sec); } catch { }
                }

                if (SecurityPolicy.HasReparsePointInHierarchy(sandboxDir)) return string.Empty;
                SweepStaleSandboxTempFiles(sandboxDir, false);
                return sandboxDir;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static void SweepStaleSandboxTempFiles(string sandboxDir, bool force)
        {
            if (string.IsNullOrEmpty(sandboxDir)) return;

            ulong nowTick = NativeMethods.GetTickCount64();
            lock (SandboxSweepLock)
            {
                if (!force && _lastSandboxSweepTick > 0UL && nowTick >= _lastSandboxSweepTick &&
                    (nowTick - _lastSandboxSweepTick) < SandboxSweepThrottleMs)
                {
                    return;
                }
                _lastSandboxSweepTick = nowTick;
            }

            try
            {
                if (!Directory.Exists(sandboxDir) || SecurityPolicy.HasReparsePointInHierarchy(sandboxDir)) return;
                DateTime cutoffUtc = DateTime.UtcNow.AddMinutes(-SandboxStaleTempAgeMinutes);
                string[] patterns = new string[] { "shot_*.*", "schema_*.json" };
                for (int p = 0; p < patterns.Length; p++)
                {
                    string[] files;
                    try { files = Directory.GetFiles(sandboxDir, patterns[p]); }
                    catch { continue; }
                    for (int i = 0; i < files.Length; i++)
                    {
                        string f = files[i];
                        try
                        {
                            if (SecurityPolicy.IsReparsePointPath(f)) continue;
                            DateTime mtime = File.GetLastWriteTimeUtc(f);
                            if (mtime <= cutoffUtc)
                            {
                                SafeDeleteFile(f);
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        private static DirectorySecurity BuildCurrentUserDirectorySecurity()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    if (id == null || id.User == null) return null;
                    var sec = new DirectorySecurity();
                    sec.SetAccessRuleProtection(true, false);
                    sec.AddAccessRule(new FileSystemAccessRule(
                        id.User,
                        FileSystemRights.FullControl,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                        PropagationFlags.None,
                        AccessControlType.Allow));
                    return sec;
                }
            }
            catch
            {
                return null;
            }
        }

        private static void WriteFileAtomicUtf8(string path, string content)
        {
            byte[] bytes = Utf8NoBom.GetBytes(content ?? string.Empty);
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush();
            }
        }

        private static bool SafeDeleteFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return true;
            try
            {
                if (!File.Exists(path)) return true;
                if (SecurityPolicy.IsReparsePointPath(path)) return false;
                File.Delete(path);
                return !File.Exists(path);
            }
            catch
            {
                return false;
            }
        }

        private static void SafeDeleteFileWithRetry(string path, int maxAttempts, int delayMs)
        {
            if (string.IsNullOrEmpty(path)) return;
            int attempts = maxAttempts > 0 ? maxAttempts : 1;
            for (int i = 0; i < attempts; i++)
            {
                if (SafeDeleteFile(path)) return;
                if (i + 1 < attempts && delayMs > 0)
                {
                    try { Thread.Sleep(delayMs); } catch { }
                }
            }
        }

        private static string FindOnPath(string fileName)
        {
            try
            {
                string pathEnv = Environment.GetEnvironmentVariable("PATH");
                if (string.IsNullOrEmpty(pathEnv)) return string.Empty;

                string[] dirs = pathEnv.Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < dirs.Length; i++)
                {
                    string dir = dirs[i].Trim().Trim('"');
                    if (dir.Length == 0) continue;
                    string candidate = Path.Combine(dir, fileName);
                    if (IsUsableExecutableFile(candidate))
                    {
                        return candidate;
                    }
                }
            }
            catch { }
            return string.Empty;
        }

        private static bool IsUsableExecutableFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                return File.Exists(path);
            }
            catch
            {
                return false;
            }
        }

        private static string SafeGetFolderPath(Environment.SpecialFolder folder)
        {
            try
            {
                return Environment.GetFolderPath(folder) ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string SanitizeModelToken(string model, string fallback)
        {
            if (string.IsNullOrWhiteSpace(model)) return fallback;
            var sb = new StringBuilder(model.Length);
            for (int i = 0; i < model.Length && sb.Length < 64; i++)
            {
                char c = model[i];
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                    (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.' || c == ':' || c == '/')
                {
                    sb.Append(c);
                }
            }
            string clean = sb.ToString();
            return clean.Length > 0 ? clean : fallback;
        }

        private static string QuoteWin32Arg(string arg)
        {
            if (arg == null) return "\"\"";
            var sb = new StringBuilder(arg.Length + 16);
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
                    if (backslashes > 0)
                    {
                        sb.Append('\\', backslashes * 2);
                        backslashes = 0;
                    }
                    sb.Append("\\\"");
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

        private static string ExtractVersionToken(string rawOutput)
        {
            if (string.IsNullOrWhiteSpace(rawOutput)) return string.Empty;
            string line = FirstLineOrTrim(rawOutput, 80);
            string[] parts = line.Split(new char[] { ' ', '\t', '(', ')' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string tok = parts[i].TrimStart('v', 'V');
                if (tok.Length >= 3 && char.IsDigit(tok[0]) && tok.IndexOf('.') > 0)
                {
                    return tok;
                }
            }
            return line;
        }

        private static string FirstLineOrTrim(string text, int maxLen)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            string first = lines.Length > 0 ? lines[0].Trim() : text.Trim();
            if (first.Length > maxLen)
            {
                return first.Substring(0, maxLen);
            }
            return first;
        }

        private static string ReadString(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null)
            {
                return v.ToString();
            }
            return string.Empty;
        }

        private static void UpdateCachedStatus(string bridgeName, CliBridgeStatus status)
        {
            ulong now = NativeMethods.GetTickCount64();
            CliBridgeStatus copy = CloneStatus(status);
            lock (CacheLock)
            {
                if (string.Equals(bridgeName, BridgeClaude, StringComparison.OrdinalIgnoreCase))
                {
                    _cachedClaudeStatus = copy;
                    _cachedClaudeTick = now;
                }
                else
                {
                    _cachedCodexStatus = copy;
                    _cachedCodexTick = now;
                }
            }
        }

        private static CliBridgeStatus CloneStatus(CliBridgeStatus src)
        {
            if (src == null) return null;
            var c = new CliBridgeStatus();
            c.Name = src.Name;
            c.Installed = src.Installed;
            c.LoggedIn = src.LoggedIn;
            c.ExecutablePath = src.ExecutablePath;
            c.Version = src.Version;
            c.SummaryRu = src.SummaryRu;
            return c;
        }
    }
}
