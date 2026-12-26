using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.AccessControl;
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

        private const int ProbeTimeoutMs = 4000;
        private const int DefaultFastTimeoutMs = 18000;
        private const int DefaultDeepTimeoutMs = 35000;
        private const int MaxStdoutChars = 2 * 1024 * 1024;
        private const int MaxStderrChars = 65536;
        private const ulong StatusCacheTtlMs = 20000UL;

        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly object CacheLock = new object();
        private static CliBridgeStatus _cachedClaudeStatus;
        private static ulong _cachedClaudeTick;
        private static CliBridgeStatus _cachedCodexStatus;
        private static ulong _cachedCodexTick;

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

            ProcessRunResult verRes = RunSubprocessWithJobObject(
                exe,
                "--version",
                sandboxDir,
                null,
                BridgeClaude,
                ProbeTimeoutMs,
                CancellationToken.None);
            if (verRes.Started && !verRes.TimedOut && verRes.ExitCode == 0)
            {
                status.Version = ExtractVersionToken(verRes.StdOut);
            }

            // Official auth status probe (ZERO scraping of local auth/credential files!)
            ProcessRunResult authRes = RunSubprocessWithJobObject(
                exe,
                "auth status",
                sandboxDir,
                null,
                BridgeClaude,
                ProbeTimeoutMs,
                CancellationToken.None);

            bool loggedIn = false;
            if (authRes.Started && !authRes.TimedOut)
            {
                loggedIn = ParseClaudeAuthStatus(authRes.StdOut, authRes.StdErr, authRes.ExitCode);
            }

            status.LoggedIn = loggedIn;
            string verSuffix = string.IsNullOrEmpty(status.Version) ? string.Empty : (" (v" + status.Version + ")");
            if (loggedIn)
            {
                status.SummaryRu = "Claude Code CLI подключён" + verSuffix;
            }
            else
            {
                status.SummaryRu = "Claude Code найден" + verSuffix + ", но вход не выполнен (запустите claude auth login)";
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
                if (cached != null && now >= tick && (now - tick) < StatusCacheTtlMs)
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

            string model = ProviderRouter.SelectSmartModelForProvider(BridgeClaude, "subscription", workload, string.Empty);
            usedModel = "claude_cli:" + model;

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

            bool includeImg = (workload != AiWorkload.TextSummary) && !string.IsNullOrEmpty(latestImgB64);
            string stdinNdjson = BuildClaudeStreamJsonMessage(promptText, includeImg ? latestImgB64 : null, latestImgMime);
            byte[] stdinBytes = Utf8NoBom.GetBytes(stdinNdjson + "\n");

            string effort = workload == AiWorkload.DeepVisionGround ? "medium" : "low";
            string args = BuildClaudeCliArguments(model, schemaJson) + " --effort " + effort;
            string sandboxDir = EnsureIsolatedSandboxDir();

            ProcessRunResult run = RunSubprocessWithJobObject(
                exe,
                args,
                sandboxDir,
                stdinBytes,
                BridgeClaude,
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
                errorDetail = "claude_cli_launch_failed: " + SecurityPolicy.ScrubSecretsForLog(run.LaunchError);
                return null;
            }
            if (run.TimedOut)
            {
                errorDetail = "claude_cli_timeout_" + timeoutMs.ToString(CultureInfo.InvariantCulture) + "ms";
                return null;
            }

            Dictionary<string, object> canonical = ParseClaudeStreamJsonOutput(run.StdOut);
            if (canonical != null)
            {
                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "CLI_BRIDGE_OK bridge=claude_cli model={0} ms={1}",
                    model,
                    elapsedMs));
                return canonical;
            }

            string safeErr = SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(run.StdErr, 200));
            if (string.IsNullOrEmpty(safeErr))
            {
                safeErr = SecurityPolicy.ScrubSecretsForLog(FirstLineOrTrim(run.StdOut, 200));
            }
            errorDetail = "claude_cli_exit_" + run.ExitCode.ToString(CultureInfo.InvariantCulture) +
                (string.IsNullOrEmpty(safeErr) ? string.Empty : (": " + safeErr));
            TrayLogger.Log("CLI_BRIDGE_ERR bridge=claude_cli " + errorDetail);
            return null;
        }

        private static Dictionary<string, object> TryExecuteCodexTurn(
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
            usedModel = string.Empty;
            elapsedMs = 0;
            errorDetail = string.Empty;

            string exe = ResolveCodexExecutable();
            if (string.IsNullOrEmpty(exe))
            {
                errorDetail = "codex_cli_not_installed";
                return null;
            }

            string model = ProviderRouter.SelectSmartModelForProvider(BridgeCodex, "subscription", workload, string.Empty);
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

                // Attach child to Win32 KILL_ON_JOB_CLOSE Job Object so parent exit/cancel atomically kills the entire process tree.
                NativeMethods.TryAttachProcessToKillOnCloseJob(proc, out jobHandle);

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
