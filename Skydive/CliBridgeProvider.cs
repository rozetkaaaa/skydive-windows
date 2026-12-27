using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;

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
        internal const int MaxWarmCacheReadTokensBeforeRotate = 18000;

        private const int DefaultFastTimeoutMs = 18000;
        private const int DefaultDeepTimeoutMs = 35000;
        private const int MaxStdoutChars = 2 * 1024 * 1024;
        private const int MaxStderrChars = 65536;
        private const ulong StatusCacheTtlMs = 20000UL;
        private const ulong StatusCachePositiveTtlMs = 300000UL;
        private const ulong StandbyMaxIdleMs = 15UL * 60UL * 1000UL;
        private const int CompactSystemPromptMaxChars = 15000;
        private const string ClaudeFallbackFastModel = "claude-haiku-5-5";

        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly object CacheLock = new object();
        private static CliBridgeStatus _cachedClaudeStatus;
        private static ulong _cachedClaudeTick;
        private static CliBridgeStatus _cachedCodexStatus;
        private static ulong _cachedCodexTick;

        private static readonly object WarmPoolLock = new object();
        private static WarmClaudeWorker _activeClaudeWorker;
        private static WarmClaudeWorker _standbyClaudeWorker;
        private static bool _standbySpawning;
        private static bool _shutdownRequested;
        private static string _lastPrewarmSysPrompt = string.Empty;
        private static string _lastPrewarmSysHash = string.Empty;
        private static string _lastPrewarmModel = "claude-sonnet-5-6";
        private static string _lastPrewarmEffort = "low";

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

            private readonly Process _proc;
            private readonly int _pid;
            private readonly bool _attachedToJob;
            private IntPtr _jobHandle;
            private readonly object _ioLock = new object();
            private readonly Queue<string> _stdoutQueue = new Queue<string>(32);
            private readonly AutoResetEvent _stdoutSignal = new AutoResetEvent(false);
            private bool _signalDisposed;
            private bool _stdoutEof;
            private readonly StringBuilder _stderrTail = new StringBuilder(1024);
            private bool _disposed;

            private WarmClaudeWorker(
                Process proc,
                IntPtr jobHandle,
                bool attachedToJob,
                string model,
                string effort,
                string sysPromptHash)
            {
                _proc = proc;
                try { _pid = proc != null ? proc.Id : 0; } catch { _pid = 0; }
                _jobHandle = jobHandle;
                _attachedToJob = attachedToJob && jobHandle != IntPtr.Zero;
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
                    try { return _proc != null ? _proc.Id : 0; }
                    catch { return 0; }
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
                Process proc = null;
                IntPtr jobHandle = IntPtr.Zero;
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

                    var psi = new ProcessStartInfo();
                    psi.FileName = launchFileName;
                    psi.Arguments = args;
                    if (!string.IsNullOrEmpty(sandboxDir) && Directory.Exists(sandboxDir))
                    {
                        psi.WorkingDirectory = sandboxDir;
                    }
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    psi.RedirectStandardInput = true;
                    psi.RedirectStandardOutput = true;
                    psi.RedirectStandardError = true;
                    psi.StandardOutputEncoding = Utf8NoBom;
                    psi.StandardErrorEncoding = Utf8NoBom;

                    StripSkydiveSecretsFromCliEnv(psi, BridgeClaude);

                    proc = new Process();
                    proc.StartInfo = psi;
                    if (!proc.Start())
                    {
                        launchError = "process_start_returned_false";
                        return null;
                    }

                    bool attachedToJob = NativeMethods.TryAttachProcessToKillOnCloseJob(proc, out jobHandle);
                    return new WarmClaudeWorker(proc, jobHandle, attachedToJob, model, effort, sysPromptHash);
                }
                catch (Exception ex)
                {
                    launchError = ex.Message;
                    int failPid = 0;
                    try { if (proc != null && !proc.HasExited) failPid = proc.Id; } catch { failPid = 0; }
                    if (jobHandle == IntPtr.Zero && failPid > 0)
                    {
                        TryKillProcessTreeFallback(failPid);
                    }
                    try { if (proc != null && !proc.HasExited) proc.Kill(); } catch { }
                    try { if (proc != null) proc.Dispose(); } catch { }
                    if (jobHandle != IntPtr.Zero)
                    {
                        try { NativeMethods.CloseJobHandleSafe(jobHandle); } catch { }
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
                    Stream stdin = _proc.StandardInput.BaseStream;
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

                        int waitSlice = Math.Min(remaining, 80);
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
                bool procAlive = false;
                try { procAlive = (_proc != null && !_proc.HasExited); } catch { procAlive = false; }
                if (procAlive && !_attachedToJob && _pid > 0)
                {
                    TryKillProcessTreeFallback(_pid);
                }
                try { if (_proc != null && !_proc.HasExited) _proc.Kill(); } catch { }
                if (_jobHandle != IntPtr.Zero)
                {
                    try { NativeMethods.CloseJobHandleSafe(_jobHandle); } catch { }
                    _jobHandle = IntPtr.Zero;
                }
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
                        try { if (_proc != null && !_proc.HasExited) _proc.StandardInput.Close(); } catch { }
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

        public static void PrewarmClaudeStandbyAsync(string systemPrompt, List<object> geminiTools, string modelOverride)
        {
            if (IsCliTestMode()) return;

            string model = ProviderRouter.SelectSmartModelForProvider(BridgeClaude, "subscription", AiWorkload.DeepVisionGround, modelOverride);
            string compactSys = SchemaTranslator.BuildCompactCliSystemPrompt(systemPrompt, geminiTools, CompactSystemPromptMaxChars);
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

        public static void ResetWarmClaudeSession(bool prewarmNext)
        {
            WarmClaudeWorker toRetire = null;
            string preModel;
            string preEffort;
            string preSys;
            string preHash;
            bool shouldPrewarm = false;

            lock (WarmPoolLock)
            {
                toRetire = _activeClaudeWorker;
                _activeClaudeWorker = null;
                preModel = _lastPrewarmModel;
                preEffort = _lastPrewarmEffort;
                preSys = _lastPrewarmSysPrompt;
                preHash = _lastPrewarmSysHash;
                shouldPrewarm = prewarmNext && !_shutdownRequested && !string.IsNullOrEmpty(preSys) && _standbyClaudeWorker == null;
            }

            if (toRetire != null)
            {
                toRetire.RetireAsync();
            }

            if (shouldPrewarm)
            {
                EnsureStandbyClaudeWorkerInBackground(preModel, preEffort, preSys, preHash);
            }
        }

        internal static bool ShouldRotateWarmWorker(int turnsUsed, int lastCacheReadTokens)
        {
            return turnsUsed >= MaxWarmTurnsBeforeRotate ||
                   lastCacheReadTokens >= MaxWarmCacheReadTokensBeforeRotate;
        }

        public static void ShutdownAllWarmWorkers()
        {
            WarmClaudeWorker active;
            WarmClaudeWorker standby;
            lock (WarmPoolLock)
            {
                _shutdownRequested = true;
                active = _activeClaudeWorker;
                standby = _standbyClaudeWorker;
                _activeClaudeWorker = null;
                _standbyClaudeWorker = null;
            }
            if (active != null) active.KillImmediate();
            if (standby != null) standby.KillImmediate();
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

            string exe = ResolveClaudeExecutable();
            if (string.IsNullOrEmpty(exe))
            {
                errorDetail = "claude_cli_not_installed";
                return null;
            }

            string primaryModel = ProviderRouter.SelectSmartModelForProvider(BridgeClaude, "subscription", workload, modelOverride);
            string effort = "low";
            string compactSys = SchemaTranslator.BuildCompactCliSystemPrompt(systemPrompt, geminiTools, CompactSystemPromptMaxChars);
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
                EnsureStandbyClaudeWorkerInBackground(model, effort, compactSys, sysHash);
                errorDetail = string.IsNullOrEmpty(turn.ErrorDetail)
                    ? "claude_cli_turn_failed"
                    : SecurityPolicy.ScrubSecretsForLog(turn.ErrorDetail);
                TrayLogger.Log("CLI_BRIDGE_ERR bridge=claude_cli mode=" + modeLabel + " model=" + model + " ms=" + elapsedMs + " " + errorDetail);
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
                worker.TurnsUsed++;
                worker.LastConsumedContentCount = totalContents;
                worker.LastCacheReadTokens = turn.CacheReadTokens;

                bool parked = false;
                lock (WarmPoolLock)
                {
                    if (!_shutdownRequested && _activeClaudeWorker == null && worker.IsAlive)
                    {
                        _activeClaudeWorker = worker;
                        parked = true;
                    }
                }
                if (!parked)
                {
                    worker.RetireAsync();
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
                try
                {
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
                    lock (WarmPoolLock)
                    {
                        _standbySpawning = false;
                        if (_shutdownRequested)
                        {
                            oldStandby = spawned;
                        }
                        else if (spawned != null)
                        {
                            oldStandby = _standbyClaudeWorker;
                            _standbyClaudeWorker = spawned;
                        }
                    }
                    if (oldStandby != null)
                    {
                        oldStandby.RetireAsync();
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

            string exe = ResolveCodexExecutable();
            if (string.IsNullOrEmpty(exe))
            {
                errorDetail = "codex_cli_not_installed";
                return null;
            }

            string model = ProviderRouter.SelectSmartModelForProvider(BridgeCodex, "subscription", workload, modelOverride);
            usedModel = "codex_cli:" + model;

            string sandboxDir = EnsureIsolatedSandboxDir();
            if (string.IsNullOrEmpty(sandboxDir))
            {
                errorDetail = "codex_cli_sandbox_dir_unavailable";
                return null;
            }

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
                    errorDetail = "codex_cli_timeout_" + timeoutMs.ToString(CultureInfo.InvariantCulture) + "ms";
                    return null;
                }

                Dictionary<string, object> canonical = ParseCodexJsonlOutput(run.StdOut);
                if (canonical != null)
                {
                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "CLI_BRIDGE_OK bridge=codex_cli model={0} ms={1}",
                        model,
                        elapsedMs));
                    return canonical;
                }

                string safeErr = SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(run.StdErr, 200));
                if (string.IsNullOrEmpty(safeErr))
                {
                    safeErr = SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(run.StdOut, 200));
                }
                errorDetail = "codex_cli_exit_" + run.ExitCode.ToString(CultureInfo.InvariantCulture) +
                    (string.IsNullOrEmpty(safeErr) ? string.Empty : (": " + safeErr));
                TrayLogger.Log("CLI_BRIDGE_ERR bridge=codex_cli " + errorDetail);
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
            Process proc = null;
            IntPtr jobHandle = IntPtr.Zero;
            bool attachedToJob = false;
            int childPid = 0;
            object killLock = new object();
            bool terminated = false;
            int cancelCallbackFired = 0;

            Action killProcessAndJob = delegate
            {
                lock (killLock)
                {
                    if (terminated) return;
                    terminated = true;
                }
                bool alive = false;
                try { alive = (proc != null && !proc.HasExited); } catch { alive = false; }
                if (alive && !attachedToJob && childPid > 0)
                {
                    TryKillProcessTreeFallback(childPid);
                }
                try
                {
                    if (proc != null && !proc.HasExited)
                    {
                        proc.Kill();
                    }
                }
                catch { }
                if (jobHandle != IntPtr.Zero)
                {
                    try { NativeMethods.CloseJobHandleSafe(jobHandle); } catch { }
                    jobHandle = IntPtr.Zero;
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

                var psi = new ProcessStartInfo();
                psi.FileName = launchFileName;
                psi.Arguments = launchArguments;

                if (!string.IsNullOrEmpty(workingDir) && Directory.Exists(workingDir))
                {
                    psi.WorkingDirectory = workingDir;
                }

                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardInput = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Utf8NoBom;
                psi.StandardErrorEncoding = Utf8NoBom;

                StripSkydiveSecretsFromCliEnv(psi, bridgeName);

                proc = new Process();
                proc.StartInfo = psi;
                if (!proc.Start())
                {
                    res.LaunchError = "process_start_returned_false";
                    return res;
                }
                res.Started = true;
                try { childPid = proc.Id; } catch { childPid = 0; }

                // Attach child to Win32 KILL_ON_JOB_CLOSE Job Object so parent exit/cancel atomically kills the entire process tree.
                attachedToJob = NativeMethods.TryAttachProcessToKillOnCloseJob(proc, out jobHandle) && jobHandle != IntPtr.Zero;

                var outSb = new StringBuilder(4096);
                var errSb = new StringBuilder(1024);
                var outDone = new ManualResetEvent(false);
                var errDone = new ManualResetEvent(false);

                StreamReader outReader = proc.StandardOutput;
                StreamReader errReader = proc.StandardError;

                Thread outThread = new Thread(delegate()
                {
                    try { ReadStreamBounded(outReader, outSb, MaxStdoutChars); }
                    catch { }
                    finally { try { outDone.Set(); } catch { } }
                });
                outThread.IsBackground = true;
                outThread.Name = "SkydiveCliOut";
                outThread.Start();

                Thread errThread = new Thread(delegate()
                {
                    try { ReadStreamBounded(errReader, errSb, MaxStderrChars); }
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
                    // Stream UTF-8 NO BOM payload directly over stdin BaseStream and close stdin cleanly!
                    try
                    {
                        Stream stdinStream = proc.StandardInput.BaseStream;
                        if (stdinBytes != null && stdinBytes.Length > 0)
                        {
                            stdinStream.Write(stdinBytes, 0, stdinBytes.Length);
                            stdinStream.Flush();
                        }
                        stdinStream.Close();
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

                        int slice = Math.Min(remaining, 100);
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
                    }
                    else
                    {
                        outDone.WaitOne(250);
                        errDone.WaitOne(250);
                    }

                    res.StdOut = outSb.ToString();
                    res.StdErr = errSb.ToString();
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
                if (proc != null)
                {
                    try { proc.Dispose(); } catch { }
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

        private static void StripSkydiveSecretsFromCliEnv(ProcessStartInfo psi, string bridgeName)
        {
            if (psi == null) return;
            try
            {
                string[] alwaysRemove = new string[]
                {
                    "GEMINI_API_KEY",
                    "GEMINI_API_KEYS",
                    "OPENROUTER_API_KEY",
                    "DEEPSEEK_API_KEY",
                    "AWS_SECRET_ACCESS_KEY",
                    "AWS_SESSION_TOKEN",
                    "GITHUB_TOKEN",
                    "GH_TOKEN"
                };

                for (int i = 0; i < alwaysRemove.Length; i++)
                {
                    RemoveEnvIgnoreCase(psi, alwaysRemove[i]);
                }

                // Isolate provider API keys so Claude CLI uses its official subscription auth and Codex CLI never sees Anthropic keys
                if (string.Equals(bridgeName, BridgeClaude, StringComparison.OrdinalIgnoreCase))
                {
                    RemoveEnvIgnoreCase(psi, "OPENAI_API_KEY");
                    RemoveEnvIgnoreCase(psi, "ANTHROPIC_API_KEY");
                }
                else if (string.Equals(bridgeName, BridgeCodex, StringComparison.OrdinalIgnoreCase))
                {
                    RemoveEnvIgnoreCase(psi, "ANTHROPIC_API_KEY");
                }
            }
            catch { }
        }

        private static void RemoveEnvIgnoreCase(ProcessStartInfo psi, string targetKey)
        {
            var keysToRemove = new List<string>(2);
            foreach (DictionaryEntry de in psi.EnvironmentVariables)
            {
                string k = de.Key as string;
                if (!string.IsNullOrEmpty(k) && string.Equals(k, targetKey, StringComparison.OrdinalIgnoreCase))
                {
                    keysToRemove.Add(k);
                }
            }
            for (int i = 0; i < keysToRemove.Count; i++)
            {
                try { psi.EnvironmentVariables.Remove(keysToRemove[i]); } catch { }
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
                if (SecurityPolicy.IsReparsePointPath(deskDiveDir)) return string.Empty;
                if (!Directory.Exists(deskDiveDir))
                {
                    Directory.CreateDirectory(deskDiveDir);
                }

                string sandboxDir = Path.Combine(deskDiveDir, "cli_sandbox");
                if (SecurityPolicy.IsReparsePointPath(sandboxDir)) return string.Empty;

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

                return SecurityPolicy.IsReparsePointPath(sandboxDir) ? string.Empty : sandboxDir;
            }
            catch
            {
                return string.Empty;
            }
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

        private static void SafeDeleteFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch { }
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
