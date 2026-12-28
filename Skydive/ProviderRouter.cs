using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace DeskDiveTray
{
    internal sealed class ProviderTestResult
    {
        public bool Ok;
        public string Provider;
        public string Model;
        public string Tier;       // "paid", "free", "subscription", "unknown"
        public long LatencyMs;
        public string MessageRu;
    }

    internal static class ProviderRouter
    {
        private const string GeminiModelsEndpoint = "https://generativelanguage.googleapis.com/v1beta/models";
        private const string OpenAiDefaultBaseUrl = "https://api.openai.com/v1";
        private const string AnthropicDefaultBaseUrl = "https://api.anthropic.com/v1";
        private const string OpenRouterDefaultBaseUrl = "https://openrouter.ai/api/v1";
        private const string DeepSeekDefaultBaseUrl = "https://api.deepseek.com/v1";
        private const string AnthropicApiVersion = "2023-06-01";
        private const string OpenRouterDefaultReferer = "https://skydive-releases.seryak-license-control.workers.dev";

        private const int DefaultFastTimeoutMs = 10000;
        private const int DefaultDeepTimeoutMs = 20000;
        private const int LiveProbeTimeoutMs = 8000;
        private const int AudioTranscribeTimeoutMs = 10000;
        private const int MaxResponseBytes = 16 * 1024 * 1024;
        private const int MaxErrorBodyBytes = 8192;
        private const int ServicePointMaxIdleMs = 40000;
        private const int ServicePointLeaseTimeoutMs = 75000;

        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        private sealed class HttpWireResult
        {
            public bool TransportOk;
            public bool Cancelled;
            public bool TimedOut;
            public int StatusCode;
            public int RetryAfterSec;
            public string Body;
            public string ErrorText;
            public long ElapsedMs;
        }

        static ProviderRouter()
        {
            ConfigureHttpStack();
        }

        private static void ConfigureHttpStack()
        {
            // Never overwrite SecurityProtocol with `=`; add TLS 1.2 (3072) and TLS 1.3 (12288) via `|=`.
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288; } catch { }
            try
            {
                ServicePointManager.DefaultConnectionLimit = 16;
                ServicePointManager.UseNagleAlgorithm = false;
                ServicePointManager.Expect100Continue = false;
                ServicePointManager.DnsRefreshTimeout = 60000;
            }
            catch { }
        }

        public static string SelectSmartModelForProvider(string provider, string tier, AiWorkload workload, string modelOverride)
        {
            if (!string.IsNullOrWhiteSpace(modelOverride))
            {
                return modelOverride.Trim();
            }

            string normProvider = (provider ?? string.Empty).Trim().ToLowerInvariant();

            if (normProvider == ProviderVault.ProviderGemini)
            {
                // Skydive v13: live-benchmarked gemini-3-flash-preview (fast + 4-tool batching)
                // across paid/free/unknown tiers for VoiceFastAction, DeepVisionGround, and TextSummary.
                return "gemini-3-flash-preview";
            }

            if (normProvider == ProviderVault.ProviderOpenAi)
            {
                if (workload == AiWorkload.VoiceFastAction)
                {
                    return "gpt-4.1-mini";
                }
                return "gpt-4.1";
            }

            if (normProvider == ProviderVault.ProviderAnthropic)
            {
                if (workload == AiWorkload.VoiceFastAction)
                {
                    return "claude-haiku-4-5";
                }
                return "claude-sonnet-4-5";
            }

            if (normProvider == ProviderVault.ProviderOpenRouter)
            {
                if (workload == AiWorkload.VoiceFastAction)
                {
                    return "openai/gpt-4.1-mini";
                }
                if (workload == AiWorkload.TextSummary)
                {
                    return "google/gemini-2.5-pro";
                }
                return "anthropic/claude-sonnet-4.5";
            }

            if (normProvider == CliBridgeProvider.BridgeClaude)
            {
                // Live benchmarked on Claude Pro (2.1.314): warm claude-sonnet-5-6 Vision Turn 1 (~1.8s)
                // is both smarter and faster than haiku (~2.2s); users can still override via PreferredFastModel.
                return "claude-sonnet-5-6";
            }

            if (normProvider == CliBridgeProvider.BridgeCodex)
            {
                if (workload == AiWorkload.VoiceFastAction)
                {
                    return "gpt-6.2-astra";
                }
                return "gpt-6.3-astra";
            }

            // Custom OpenAI-compatible default (e.g. DeepSeek / Ollama when ModelOverride not specified)
            return "deepseek-chat";
        }

        public static string GetActiveBrainBadgeText(UserSettings settings)
        {
            return GetEffectiveActiveBrainBadgeText(settings, string.Empty);
        }

        public static string GetEffectiveActiveBrainBadgeText(UserSettings settings, string lastActualModel)
        {
            string strategy = NormalizeStrategy(settings != null ? settings.ActiveProviderStrategy : "auto");
            bool claudeEnabled = settings == null || settings.EnableClaudeCliBridge;
            bool codexEnabled = settings == null || settings.EnableCodexCliBridge;

            string clReason;
            string clNotice;
            int clRem;
            bool claudeTripped = CliBridgeProvider.IsBridgeOnCircuitCooldown(
                CliBridgeProvider.BridgeClaude, out clReason, out clNotice, out clRem);

            string cxReason;
            string cxNotice;
            int cxRem;
            bool codexTripped = CliBridgeProvider.IsBridgeOnCircuitCooldown(
                CliBridgeProvider.BridgeCodex, out cxReason, out cxNotice, out cxRem);

            string actualTrim = SanitizeModelLabelForBadge(lastActualModel);
            bool actualIsTrippedClaude = claudeTripped && IsModelFromBridge(actualTrim, CliBridgeProvider.BridgeClaude);
            bool actualIsTrippedCodex = codexTripped && IsModelFromBridge(actualTrim, CliBridgeProvider.BridgeCodex);

            // 1. Truthful runtime view: if a live model actually served (and isn't stale from a now-tripped CLI),
            //    render the real served brain immediately (marking reserve failover honestly).
            if (!string.IsNullOrEmpty(actualTrim) && !actualIsTrippedClaude && !actualIsTrippedCodex)
            {
                bool isReserve = false;
                if (strategy == CliBridgeProvider.BridgeClaude)
                {
                    isReserve = claudeTripped || !IsModelFromBridge(actualTrim, CliBridgeProvider.BridgeClaude);
                }
                else if (strategy == CliBridgeProvider.BridgeCodex)
                {
                    isReserve = codexTripped || !IsModelFromBridge(actualTrim, CliBridgeProvider.BridgeCodex);
                }
                else if (IsApiProviderName(strategy))
                {
                    isReserve = !IsActualModelFromStrategy(actualTrim, strategy);
                }

                string servedBadge = FormatServedModelBadge(actualTrim, isReserve);
                if (!string.IsNullOrEmpty(servedBadge))
                {
                    return ClampBadgeLength(servedBadge);
                }
            }

            // 2. Explicit Claude CLI strategy: NEVER lie "Claude Sonnet 5.6" when Claude is circuit-tripped or disabled!
            if (strategy == CliBridgeProvider.BridgeClaude)
            {
                if (claudeEnabled && !claudeTripped)
                {
                    string preferred = ResolveEffectiveCliModelOverride(CliBridgeProvider.BridgeClaude, settings, AiWorkload.DeepVisionGround);
                    if (!string.IsNullOrEmpty(preferred))
                    {
                        return ClampBadgeLength(FormatClaudeCliBadge(preferred));
                    }
                    return "Claude Sonnet 5.6";
                }

                return ClampBadgeLength(ResolveCliFailoverBadge(
                    settings,
                    CliBridgeProvider.BridgeClaude,
                    claudeTripped,
                    claudeEnabled,
                    codexEnabled,
                    claudeTripped,
                    codexTripped));
            }

            // 3. Explicit Codex CLI strategy
            if (strategy == CliBridgeProvider.BridgeCodex)
            {
                if (codexEnabled && !codexTripped)
                {
                    string preferred = ResolveEffectiveCliModelOverride(CliBridgeProvider.BridgeCodex, settings, AiWorkload.DeepVisionGround);
                    return ClampBadgeLength(FormatCodexCliBadge(preferred, false));
                }

                return ClampBadgeLength(ResolveCliFailoverBadge(
                    settings,
                    CliBridgeProvider.BridgeCodex,
                    codexTripped,
                    claudeEnabled,
                    codexEnabled,
                    claudeTripped,
                    codexTripped));
            }

            // 4. Auto or explicit API provider strategy
            string preferredProvider = strategy == "auto" ? string.Empty : strategy;
            List<ProviderKeyEntry> keys = ProviderVault.GetAllActiveHealthyKeysOrdered(preferredProvider, string.Empty);
            if (keys != null && keys.Count > 0)
            {
                for (int i = 0; i < keys.Count; i++)
                {
                    ProviderKeyEntry entry = keys[i];
                    if (entry == null || !entry.Enabled) continue;
                    string prov = (entry.Provider ?? string.Empty).Trim().ToLowerInvariant();
                    if (prov == ProviderVault.ProviderGemini)
                    {
                        if (!IsGeminiEntryHealthyForAnyModel(entry)) continue;
                    }
                    else if (!IsNonGeminiEntryHealthy(entry, prov))
                    {
                        continue;
                    }
                    bool isReserve = IsApiProviderName(strategy) &&
                                     !string.Equals(entry.Provider, strategy, StringComparison.OrdinalIgnoreCase);
                    return ClampBadgeLength(FormatBadgeForEntry(entry, isReserve));
                }
            }

            if (HasHealthyGeminiApiKeyAvailable())
            {
                bool isReserve = IsApiProviderName(strategy) &&
                                 !string.Equals(strategy, ProviderVault.ProviderGemini, StringComparison.OrdinalIgnoreCase);
                return isReserve ? "Gemini 3 Flash (резерв)" : "Gemini 3 Flash";
            }

            if (claudeEnabled && !claudeTripped)
            {
                CliBridgeStatus claudeSt = CliBridgeProvider.GetCachedOrProbeStatus(CliBridgeProvider.BridgeClaude, false);
                if (claudeSt != null && claudeSt.Installed)
                {
                    return "Claude CLI";
                }
            }
            if (codexEnabled && !codexTripped)
            {
                CliBridgeStatus codexSt = CliBridgeProvider.GetCachedOrProbeStatus(CliBridgeProvider.BridgeCodex, false);
                if (codexSt != null && codexSt.Installed)
                {
                    return "Codex CLI";
                }
            }

            if (claudeTripped && claudeEnabled && !codexEnabled)
            {
                return "Claude недоступен";
            }
            if (codexTripped && codexEnabled && !claudeEnabled)
            {
                return "Codex недоступен";
            }

            return "ИИ не настроен";
        }

        public static string GetActiveFailoverNoticeRu(UserSettings settings, string lastActualModel)
        {
            string strategy = NormalizeStrategy(settings != null ? settings.ActiveProviderStrategy : "auto");
            bool claudeEnabled = settings == null || settings.EnableClaudeCliBridge;
            bool codexEnabled = settings == null || settings.EnableCodexCliBridge;

            string clReason;
            string clNotice;
            int clRem;
            bool claudeTripped = CliBridgeProvider.IsBridgeOnCircuitCooldown(
                CliBridgeProvider.BridgeClaude, out clReason, out clNotice, out clRem);

            string cxReason;
            string cxNotice;
            int cxRem;
            bool codexTripped = CliBridgeProvider.IsBridgeOnCircuitCooldown(
                CliBridgeProvider.BridgeCodex, out cxReason, out cxNotice, out cxRem);

            string actualTrim = SanitizeModelLabelForBadge(lastActualModel);
            string effectiveBadge = GetEffectiveActiveBrainBadgeText(settings, actualTrim);
            string fallbackTarget = StripReserveSuffix(effectiveBadge);

            if (strategy == CliBridgeProvider.BridgeClaude)
            {
                if (claudeTripped)
                {
                    return FormatCompactCliFailoverNoticeRu(
                        CliBridgeProvider.BridgeClaude,
                        clReason,
                        clNotice,
                        fallbackTarget,
                        "Claude недоступен");
                }
                if (!string.IsNullOrEmpty(actualTrim) && !IsModelFromBridge(actualTrim, CliBridgeProvider.BridgeClaude))
                {
                    string served = FormatServedModelBadge(actualTrim, false);
                    if (!string.IsNullOrEmpty(served))
                    {
                        return FitCompactFailoverNoticeRu("Claude CLI: сбой", "Claude: сбой", served);
                    }
                }
                return string.Empty;
            }

            if (strategy == CliBridgeProvider.BridgeCodex)
            {
                if (codexTripped)
                {
                    return FormatCompactCliFailoverNoticeRu(
                        CliBridgeProvider.BridgeCodex,
                        cxReason,
                        cxNotice,
                        fallbackTarget,
                        "Codex недоступен");
                }
                if (!string.IsNullOrEmpty(actualTrim) && !IsModelFromBridge(actualTrim, CliBridgeProvider.BridgeCodex))
                {
                    string served = FormatServedModelBadge(actualTrim, false);
                    if (!string.IsNullOrEmpty(served))
                    {
                        return FitCompactFailoverNoticeRu("Codex CLI: сбой", "Codex: сбой", served);
                    }
                }
                return string.Empty;
            }

            if (IsApiProviderName(strategy))
            {
                if (!string.IsNullOrEmpty(actualTrim) && !IsActualModelFromStrategy(actualTrim, strategy))
                {
                    string served = FormatServedModelBadge(actualTrim, false);
                    if (!string.IsNullOrEmpty(served))
                    {
                        return FitCompactFailoverNoticeRu("Резерв", "Резерв", served);
                    }
                }
                return string.Empty;
            }

            // strategy == "auto"
            if (claudeTripped && claudeEnabled)
            {
                return FormatCompactCliFailoverNoticeRu(
                    CliBridgeProvider.BridgeClaude,
                    clReason,
                    clNotice,
                    fallbackTarget,
                    "Claude недоступен");
            }
            if (codexTripped && codexEnabled)
            {
                return FormatCompactCliFailoverNoticeRu(
                    CliBridgeProvider.BridgeCodex,
                    cxReason,
                    cxNotice,
                    fallbackTarget,
                    "Codex недоступен");
            }

            return string.Empty;
        }

        internal static bool IsGeminiTopHealthyFallbackKey()
        {
            try
            {
                List<ProviderKeyEntry> keys = ProviderVault.GetAllActiveHealthyKeysOrdered(string.Empty, string.Empty);
                bool sawAnyVaultGeminiEntry = false;

                if (keys != null)
                {
                    for (int i = 0; i < keys.Count; i++)
                    {
                        ProviderKeyEntry entry = keys[i];
                        if (entry == null || !entry.Enabled) continue;

                        string prov = (entry.Provider ?? string.Empty).Trim().ToLowerInvariant();
                        if (prov == ProviderVault.ProviderGemini)
                        {
                            sawAnyVaultGeminiEntry = true;
                            if (IsGeminiEntryHealthyForStandardChain(entry))
                            {
                                return true;
                            }
                            continue;
                        }

                        if (IsNonGeminiEntryHealthy(entry, prov))
                        {
                            // A higher-priority enabled healthy non-Gemini vault API key outranks Gemini
                            return false;
                        }
                    }
                }

                if (sawAnyVaultGeminiEntry)
                {
                    // Vault has enabled Gemini key(s), all cooled down across the 3 standard models
                    return false;
                }

                return !string.IsNullOrEmpty(ProviderVault.GetPrimaryGeminiKey());
            }
            catch
            {
                return false;
            }
        }

        public static Dictionary<string, object> TryGenerateTurn(
            UserSettings settings,
            string systemPrompt,
            List<object> geminiContents,
            List<object> geminiTools,
            AiWorkload workload,
            bool includeGeminiKeys,
            int timeoutMs,
            CancellationToken cancel,
            out string usedProviderAndModel,
            out long elapsedMs,
            out int httpStatus,
            out string errorDetail)
        {
            bool deferredToFastGemini;
            return TryGenerateTurn(
                settings,
                systemPrompt,
                geminiContents,
                geminiTools,
                workload,
                includeGeminiKeys,
                timeoutMs,
                true,
                cancel,
                out usedProviderAndModel,
                out elapsedMs,
                out httpStatus,
                out errorDetail,
                out deferredToFastGemini);
        }

        public static Dictionary<string, object> TryGenerateTurn(
            UserSettings settings,
            string systemPrompt,
            List<object> geminiContents,
            List<object> geminiTools,
            AiWorkload workload,
            bool includeGeminiKeys,
            int timeoutMs,
            bool allowFastGeminiDefer,
            CancellationToken cancel,
            out string usedProviderAndModel,
            out long elapsedMs,
            out int httpStatus,
            out string errorDetail,
            out bool deferredToFastGemini)
        {
            usedProviderAndModel = string.Empty;
            elapsedMs = 0;
            httpStatus = 0;
            errorDetail = string.Empty;
            deferredToFastGemini = false;

            var totalSw = Stopwatch.StartNew();
            if (cancel.IsCancellationRequested)
            {
                errorDetail = "cancelled";
                return null;
            }

            int effectiveTimeout = timeoutMs > 0
                ? timeoutMs
                : (workload == AiWorkload.DeepVisionGround ? DefaultDeepTimeoutMs : DefaultFastTimeoutMs);

            string strategy = NormalizeStrategy(settings != null ? settings.ActiveProviderStrategy : "auto");
            bool claudeCliEnabled = settings == null || settings.EnableClaudeCliBridge;
            bool codexCliEnabled = settings == null || settings.EnableCodexCliBridge;
            bool triedClaudeCli = false;
            bool triedCodexCli = false;
            string lastErr = string.Empty;
            int lastHttp = 0;

            // 1. If user explicitly selected a local CLI subscription bridge, invoke it FIRST
            //    (with 0ms circuit-breaker bypass; RC-3 unified priority prefers fast healthy API keys
            //     in Step 2 / Gemini REST before falling back to a secondary CLI bridge in Step 3)
            if (strategy == CliBridgeProvider.BridgeClaude && claudeCliEnabled)
            {
                triedClaudeCli = true;
                string clSkipErr;
                if (IsCliBridgeCircuitTrippedAndLogSkip(CliBridgeProvider.BridgeClaude, out clSkipErr))
                {
                    lastErr = clSkipErr;
                }
                else
                {
                    Dictionary<string, object> cliResp = TryRunCliBridge(
                        CliBridgeProvider.BridgeClaude,
                        settings,
                        systemPrompt,
                        geminiContents,
                        geminiTools,
                        workload,
                        effectiveTimeout,
                        cancel,
                        out usedProviderAndModel,
                        out lastErr);
                    if (cliResp != null)
                    {
                        totalSw.Stop();
                        elapsedMs = totalSw.ElapsedMilliseconds;
                        httpStatus = 200;
                        errorDetail = string.Empty;
                        return cliResp;
                    }
                    if (cancel.IsCancellationRequested)
                    {
                        totalSw.Stop();
                        elapsedMs = totalSw.ElapsedMilliseconds;
                        errorDetail = "cancelled";
                        return null;
                    }
                }
            }
            else if (strategy == CliBridgeProvider.BridgeCodex && codexCliEnabled)
            {
                triedCodexCli = true;
                string cxSkipErr;
                if (IsCliBridgeCircuitTrippedAndLogSkip(CliBridgeProvider.BridgeCodex, out cxSkipErr))
                {
                    lastErr = cxSkipErr;
                }
                else
                {
                    Dictionary<string, object> cliResp = TryRunCliBridge(
                        CliBridgeProvider.BridgeCodex,
                        settings,
                        systemPrompt,
                        geminiContents,
                        geminiTools,
                        workload,
                        effectiveTimeout,
                        cancel,
                        out usedProviderAndModel,
                        out lastErr);
                    if (cliResp != null)
                    {
                        totalSw.Stop();
                        elapsedMs = totalSw.ElapsedMilliseconds;
                        httpStatus = 200;
                        errorDetail = string.Empty;
                        return cliResp;
                    }
                    if (cancel.IsCancellationRequested)
                    {
                        totalSw.Stop();
                        elapsedMs = totalSw.ElapsedMilliseconds;
                        errorDetail = "cancelled";
                        return null;
                    }
                }
            }

            // 2. Iterate ordered healthy API keys across configured providers
            string preferredProvider = IsApiProviderName(strategy) ? strategy : string.Empty;
            List<ProviderKeyEntry> candidates = ProviderVault.GetAllActiveHealthyKeysOrdered(preferredProvider, string.Empty);

            if (candidates != null)
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (cancel.IsCancellationRequested)
                    {
                        totalSw.Stop();
                        elapsedMs = totalSw.ElapsedMilliseconds;
                        errorDetail = "cancelled";
                        return null;
                    }

                    ProviderKeyEntry entry = candidates[i];
                    if (entry == null || !entry.Enabled) continue;

                    string prov = (entry.Provider ?? string.Empty).Trim().ToLowerInvariant();
                    if (!includeGeminiKeys && prov == ProviderVault.ProviderGemini)
                    {
                        continue;
                    }

                    string modelOverride = ResolveEffectiveModelOverride(entry, settings, workload);
                    string model = SelectSmartModelForProvider(prov, entry.DetectedTier, workload, modelOverride);

                    if (!string.IsNullOrEmpty(entry.Id) && ProviderVault.IsKeyModelOnCooldown(entry.Id, model))
                    {
                        continue;
                    }

                    int attemptStatus = 0;
                    string attemptErr = string.Empty;
                    string servedLabel = prov + ":" + model;
                    Dictionary<string, object> canonical = ExecuteApiProviderTurn(
                        entry,
                        prov,
                        model,
                        systemPrompt,
                        geminiContents,
                        geminiTools,
                        workload,
                        effectiveTimeout,
                        cancel,
                        out servedLabel,
                        out attemptStatus,
                        out attemptErr);

                    if (canonical != null)
                    {
                        totalSw.Stop();
                        usedProviderAndModel = servedLabel;
                        elapsedMs = totalSw.ElapsedMilliseconds;
                        httpStatus = attemptStatus > 0 ? attemptStatus : 200;
                        errorDetail = string.Empty;
                        TrayLogger.Log(string.Format(
                            CultureInfo.InvariantCulture,
                            "ROUTER_OK brain={0} ms={1}",
                            servedLabel,
                            elapsedMs));
                        return canonical;
                    }

                    if (attemptStatus > 0) lastHttp = attemptStatus;
                    if (!string.IsNullOrEmpty(attemptErr)) lastErr = attemptErr;

                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "ROUTER_FAILOVER provider={0} model={1} http={2} err={3}",
                        prov,
                        model,
                        attemptStatus,
                        SecurityPolicy.ScrubSecretsForLog(TrimForLog(attemptErr, 160))));
                }
            }

            // RC-3 / S2-1 unified priority: when an explicit primary CLI (claude_cli/codex_cli) just failed or was
            // circuit-tripped AND caller handles Gemini REST next (allowFastGeminiDefer && !includeGeminiKeys) AND
            // a fast healthy Gemini API key is available, defer immediately (0ms) to Gemini REST instead of blocking
            // Step 1 on a cold probe+boot of the secondary CLI bridge. When allowFastGeminiDefer == false (e.g. Step 3
            // after Gemini exhausted RPD) OR NO healthy Gemini API key exists (zero-API-key mode), proceed to Step 3!
            bool isExplicitCliStrategy =
                strategy == CliBridgeProvider.BridgeClaude ||
                strategy == CliBridgeProvider.BridgeCodex;
            if (allowFastGeminiDefer &&
                !cancel.IsCancellationRequested &&
                isExplicitCliStrategy &&
                !includeGeminiKeys &&
                HasHealthyGeminiApiKeyAvailable())
            {
                deferredToFastGemini = true;
                totalSw.Stop();
                elapsedMs = totalSw.ElapsedMilliseconds;
                httpStatus = lastHttp;
                errorDetail = string.IsNullOrEmpty(lastErr)
                    ? "cli_deferred_to_fast_gemini"
                    : SecurityPolicy.ScrubSecretsForLog(lastErr);
                TrayLogger.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "ROUTER_CLI_DEFER_FAST_GEMINI strategy={0} ms={1}",
                    strategy,
                    elapsedMs));
                return null;
            }

            // 3. Automatic zero-API-key / quota-exhaustion failover to official local CLI subscription bridges
            //    (0ms circuit-breaker bypass checked BEFORE any probe or process launch!)
            if (!cancel.IsCancellationRequested && claudeCliEnabled && !triedClaudeCli)
            {
                triedClaudeCli = true;
                string clSkipErr;
                if (IsCliBridgeCircuitTrippedAndLogSkip(CliBridgeProvider.BridgeClaude, out clSkipErr))
                {
                    if (string.IsNullOrEmpty(lastErr)) lastErr = clSkipErr;
                }
                else
                {
                    CliBridgeStatus st = CliBridgeProvider.GetCachedOrProbeStatus(CliBridgeProvider.BridgeClaude, true);
                    if (st != null && st.Installed && st.LoggedIn)
                    {
                        string cliErr;
                        Dictionary<string, object> cliResp = TryRunCliBridge(
                            CliBridgeProvider.BridgeClaude,
                            settings,
                            systemPrompt,
                            geminiContents,
                            geminiTools,
                            workload,
                            effectiveTimeout,
                            cancel,
                            out usedProviderAndModel,
                            out cliErr);
                        if (cliResp != null)
                        {
                            totalSw.Stop();
                            elapsedMs = totalSw.ElapsedMilliseconds;
                            httpStatus = 200;
                            errorDetail = string.Empty;
                            if (strategy == CliBridgeProvider.BridgeCodex)
                            {
                                TrayLogger.Log(string.Format(
                                    CultureInfo.InvariantCulture,
                                    "ROUTER_CLI_FAILOVER from=codex_cli to=claude_cli brain={0} ms={1}",
                                    usedProviderAndModel ?? CliBridgeProvider.BridgeClaude,
                                    elapsedMs));
                            }
                            return cliResp;
                        }
                        if (!string.IsNullOrEmpty(cliErr)) lastErr = cliErr;
                    }
                }
            }

            if (!cancel.IsCancellationRequested && codexCliEnabled && !triedCodexCli)
            {
                triedCodexCli = true;
                string cxSkipErr;
                if (IsCliBridgeCircuitTrippedAndLogSkip(CliBridgeProvider.BridgeCodex, out cxSkipErr))
                {
                    if (string.IsNullOrEmpty(lastErr)) lastErr = cxSkipErr;
                }
                else
                {
                    CliBridgeStatus st = CliBridgeProvider.GetCachedOrProbeStatus(CliBridgeProvider.BridgeCodex, true);
                    if (st != null && st.Installed && st.LoggedIn)
                    {
                        string cliErr;
                        Dictionary<string, object> cliResp = TryRunCliBridge(
                            CliBridgeProvider.BridgeCodex,
                            settings,
                            systemPrompt,
                            geminiContents,
                            geminiTools,
                            workload,
                            effectiveTimeout,
                            cancel,
                            out usedProviderAndModel,
                            out cliErr);
                        if (cliResp != null)
                        {
                            totalSw.Stop();
                            elapsedMs = totalSw.ElapsedMilliseconds;
                            httpStatus = 200;
                            errorDetail = string.Empty;
                            if (strategy == CliBridgeProvider.BridgeClaude)
                            {
                                TrayLogger.Log(string.Format(
                                    CultureInfo.InvariantCulture,
                                    "ROUTER_CLI_FAILOVER from=claude_cli to=codex_cli brain={0} ms={1}",
                                    usedProviderAndModel ?? CliBridgeProvider.BridgeCodex,
                                    elapsedMs));
                            }
                            return cliResp;
                        }
                        if (!string.IsNullOrEmpty(cliErr)) lastErr = cliErr;
                    }
                }
            }

            totalSw.Stop();
            elapsedMs = totalSw.ElapsedMilliseconds;
            httpStatus = lastHttp;
            errorDetail = cancel.IsCancellationRequested
                ? "cancelled"
                : (string.IsNullOrEmpty(lastErr) ? "no_healthy_ai_provider" : SecurityPolicy.ScrubSecretsForLog(lastErr));
            return null;
        }

        public static string TryTranscribeAudioWithOpenAi(
            byte[] wavBytes,
            CancellationToken cancel,
            out long elapsedMs,
            out string errorDetail)
        {
            elapsedMs = 0;
            errorDetail = string.Empty;
            var sw = Stopwatch.StartNew();

            if (wavBytes == null || wavBytes.Length <= 44)
            {
                errorDetail = "empty_audio";
                return string.Empty;
            }
            if (cancel.IsCancellationRequested)
            {
                errorDetail = "cancelled";
                return string.Empty;
            }

            List<ProviderKeyEntry> keys = ProviderVault.GetActiveHealthyKeys(ProviderVault.ProviderOpenAi, "gpt-4o-mini-transcribe");
            if (keys == null || keys.Count == 0)
            {
                sw.Stop();
                elapsedMs = sw.ElapsedMilliseconds;
                errorDetail = "openai_key_not_configured";
                return string.Empty;
            }

            string[] sttModels = new string[] { "gpt-4o-mini-transcribe", "whisper-1" };
            string lastErr = string.Empty;

            for (int k = 0; k < keys.Count; k++)
            {
                if (cancel.IsCancellationRequested)
                {
                    sw.Stop();
                    elapsedMs = sw.ElapsedMilliseconds;
                    errorDetail = "cancelled";
                    return string.Empty;
                }

                ProviderKeyEntry entry = keys[k];
                if (entry == null || string.IsNullOrWhiteSpace(entry.ApiKey)) continue;

                string baseUrl = NormalizeBaseUrl(entry.BaseUrl, OpenAiDefaultBaseUrl);
                Uri endpointUri;
                if (!TryBuildUri(baseUrl + "/audio/transcriptions", out endpointUri) ||
                    !SecurityPolicy.IsAllowedAiEndpointUri(endpointUri, entry.AllowLocalLoopback))
                {
                    lastErr = "blocked_openai_audio_endpoint";
                    continue;
                }

                for (int m = 0; m < sttModels.Length; m++)
                {
                    if (cancel.IsCancellationRequested)
                    {
                        sw.Stop();
                        elapsedMs = sw.ElapsedMilliseconds;
                        errorDetail = "cancelled";
                        return string.Empty;
                    }

                    string model = sttModels[m];
                    if (!string.IsNullOrEmpty(entry.Id) && ProviderVault.IsKeyModelOnCooldown(entry.Id, model))
                    {
                        continue;
                    }

                    string boundary = "----SkydiveAudio" + Guid.NewGuid().ToString("N");
                    byte[] multipartBody = BuildOpenAiMultipartAudioBody(boundary, wavBytes, model);

                    var headers = new Dictionary<string, string>(1, StringComparer.OrdinalIgnoreCase);
                    headers["Authorization"] = "Bearer " + entry.ApiKey.Trim();

                    HttpWireResult wire = SendHttpRequest(
                        "POST",
                        endpointUri,
                        headers,
                        multipartBody,
                        "multipart/form-data; boundary=" + boundary,
                        entry.AllowLocalLoopback,
                        AudioTranscribeTimeoutMs,
                        cancel);

                    if (wire.TransportOk && wire.StatusCode >= 200 && wire.StatusCode < 300)
                    {
                        Dictionary<string, object> parsed = SchemaTranslator.ParseJsonObject(wire.Body);
                        string text = ReadString(parsed, "text").Trim();
                        sw.Stop();
                        elapsedMs = sw.ElapsedMilliseconds;
                        errorDetail = string.Empty;
                        TrayLogger.Log(string.Format(
                            CultureInfo.InvariantCulture,
                            "OPENAI_STT_OK model={0} ms={1} chars={2}",
                            model,
                            elapsedMs,
                            text.Length));
                        return text;
                    }

                    HandleHttpFailureCooldown(entry, model, wire);
                    lastErr = FormatWireError("openai_stt", wire);

                    // Auth/quota error applies to key -> move to next key; 400/404 model error -> try whisper-1
                    if (wire.StatusCode == 401 || wire.StatusCode == 403 || wire.StatusCode == 429)
                    {
                        break;
                    }
                }
            }

            sw.Stop();
            elapsedMs = sw.ElapsedMilliseconds;
            errorDetail = SecurityPolicy.ScrubSecretsForLog(string.IsNullOrEmpty(lastErr) ? "openai_stt_failed" : lastErr);
            return string.Empty;
        }

        public static ProviderTestResult TestKeyLive(ProviderKeyEntry entry, CancellationToken cancel)
        {
            var result = new ProviderTestResult();
            result.Ok = false;
            result.Provider = entry != null ? (entry.Provider ?? string.Empty).Trim().ToLowerInvariant() : string.Empty;
            result.Model = string.Empty;
            result.Tier = "unknown";
            result.LatencyMs = 0;
            result.MessageRu = "Запись ключа не заполнена.";

            if (entry == null)
            {
                return result;
            }

            string prov = (entry.Provider ?? string.Empty).Trim().ToLowerInvariant();
            result.Provider = prov;

            if (prov == CliBridgeProvider.BridgeClaude)
            {
                var cliSw = Stopwatch.StartNew();
                CliBridgeStatus st = CliBridgeProvider.ProbeClaudeCodeCli();
                cliSw.Stop();
                result.Model = SelectSmartModelForProvider(prov, "subscription", AiWorkload.DeepVisionGround, entry.ModelOverride);
                result.LatencyMs = cliSw.ElapsedMilliseconds;
                string cdReason;
                string cdNotice;
                int cdRem;
                if (CliBridgeProvider.IsBridgeOnCircuitCooldown(prov, out cdReason, out cdNotice, out cdRem))
                {
                    result.Ok = false;
                    result.Tier = st.LoggedIn ? "subscription" : "unknown";
                    result.MessageRu = BuildFriendlyCliCircuitNoticeRu(prov, cdReason, cdNotice);
                    return result;
                }
                result.Ok = st.Installed && st.LoggedIn;
                result.Tier = st.LoggedIn ? "subscription" : "unknown";
                result.MessageRu = st.SummaryRu;
                return result;
            }

            if (prov == CliBridgeProvider.BridgeCodex)
            {
                var cliSw = Stopwatch.StartNew();
                CliBridgeStatus st = CliBridgeProvider.ProbeCodexCli();
                cliSw.Stop();
                result.Model = SelectSmartModelForProvider(prov, "subscription", AiWorkload.DeepVisionGround, entry.ModelOverride);
                result.LatencyMs = cliSw.ElapsedMilliseconds;
                string cdReason;
                string cdNotice;
                int cdRem;
                if (CliBridgeProvider.IsBridgeOnCircuitCooldown(prov, out cdReason, out cdNotice, out cdRem))
                {
                    result.Ok = false;
                    result.Tier = st.LoggedIn ? "subscription" : "unknown";
                    result.MessageRu = BuildFriendlyCliCircuitNoticeRu(prov, cdReason, cdNotice);
                    return result;
                }
                result.Ok = st.Installed && st.LoggedIn;
                result.Tier = st.LoggedIn ? "subscription" : "unknown";
                result.MessageRu = st.SummaryRu;
                return result;
            }

            if (prov != ProviderVault.ProviderCustom && string.IsNullOrWhiteSpace(entry.ApiKey))
            {
                result.MessageRu = "Введите API-ключ перед проверкой.";
                return result;
            }

            if (prov == ProviderVault.ProviderGemini)
            {
                return TestGeminiKeyLive(entry, cancel);
            }
            if (prov == ProviderVault.ProviderOpenAi)
            {
                return TestOpenAiKeyLive(entry, cancel);
            }
            if (prov == ProviderVault.ProviderAnthropic)
            {
                return TestAnthropicKeyLive(entry, cancel);
            }
            if (prov == ProviderVault.ProviderOpenRouter)
            {
                return TestOpenRouterKeyLive(entry, cancel);
            }
            if (prov == ProviderVault.ProviderCustom)
            {
                return TestCustomEndpointLive(entry, cancel);
            }

            result.MessageRu = "Неизвестный тип провайдера.";
            return result;
        }

        private static ProviderTestResult TestGeminiKeyLive(ProviderKeyEntry entry, CancellationToken cancel)
        {
            var res = new ProviderTestResult();
            res.Provider = ProviderVault.ProviderGemini;
            res.Tier = "unknown";

            var sw = Stopwatch.StartNew();
            Uri listUri;
            if (!TryBuildUri(GeminiModelsEndpoint + "?pageSize=20", out listUri) ||
                !SecurityPolicy.IsAllowedAiEndpointUri(listUri, false))
            {
                res.MessageRu = "Некорректный адрес Gemini API.";
                return res;
            }

            var headers = new Dictionary<string, string>(1, StringComparer.OrdinalIgnoreCase);
            headers["x-goog-api-key"] = entry.ApiKey.Trim();

            HttpWireResult listWire = SendHttpRequest("GET", listUri, headers, null, null, false, LiveProbeTimeoutMs, cancel);
            if (!listWire.TransportOk || listWire.StatusCode != 200)
            {
                sw.Stop();
                res.LatencyMs = sw.ElapsedMilliseconds;
                res.Ok = false;
                if (listWire.StatusCode == 400 || listWire.StatusCode == 401 || listWire.StatusCode == 403)
                {
                    res.MessageRu = "Ключ Gemini отклонён сервером (код " + listWire.StatusCode.ToString(CultureInfo.InvariantCulture) + "). Проверьте ключ в Google AI Studio.";
                }
                else if (listWire.StatusCode == 429)
                {
                    res.MessageRu = "Gemini: лимит запросов (429). Попробуйте повторить через минуту.";
                }
                else if (listWire.TimedOut)
                {
                    res.MessageRu = "Сервер Gemini не ответил вовремя. Проверьте интернет или прокси.";
                }
                else
                {
                    res.MessageRu = "Не удалось подключиться к серверу Gemini (код " + listWire.StatusCode.ToString(CultureInfo.InvariantCulture) + ").";
                }
                return res;
            }

            // Paid vs Free tier sentinel probe: 1-token request to gemini-2.5-pro
            string detectedTier = "free";
            byte[] probePayload = Utf8NoBom.GetBytes(
                "{\"contents\":[{\"role\":\"user\",\"parts\":[{\"text\":\"ok\"}]}],\"generationConfig\":{\"maxOutputTokens\":1}}");

            Uri sentinelUri;
            if (TryBuildUri(GeminiModelsEndpoint + "/gemini-2.5-pro:generateContent", out sentinelUri))
            {
                HttpWireResult proWire = SendHttpRequest(
                    "POST",
                    sentinelUri,
                    headers,
                    probePayload,
                    "application/json",
                    false,
                    LiveProbeTimeoutMs,
                    cancel);

                if (proWire.TransportOk && proWire.StatusCode == 200)
                {
                    detectedTier = "paid";
                }
                else if (proWire.StatusCode == 429)
                {
                    // Zero-limit quota on Pro sentinel explicitly proves Free tier; normal RPM 429 keeps prior/unknown tier
                    if (IsZeroQuotaLimitBody(proWire.Body))
                    {
                        detectedTier = "free";
                    }
                    else
                    {
                        detectedTier = string.Equals(entry.DetectedTier, "paid", StringComparison.OrdinalIgnoreCase)
                            ? "paid"
                            : "free";
                    }
                }
                else if (proWire.StatusCode == 403 || proWire.StatusCode == 404)
                {
                    detectedTier = "free";
                }
                else
                {
                    detectedTier = string.IsNullOrEmpty(entry.DetectedTier) ? "unknown" : entry.DetectedTier;
                }
            }

            sw.Stop();
            res.LatencyMs = sw.ElapsedMilliseconds;
            res.Ok = true;
            res.Tier = detectedTier;
            res.Model = SelectSmartModelForProvider(ProviderVault.ProviderGemini, detectedTier, AiWorkload.DeepVisionGround, entry.ModelOverride);

            if (!string.IsNullOrEmpty(entry.Id) && (detectedTier == "paid" || detectedTier == "free"))
            {
                ProviderVault.UpdateDetectedTier(entry.Id, detectedTier);
            }

            string tierLabel = detectedTier == "paid"
                ? "Paid (открыты старшие модели)"
                : (detectedTier == "free" ? "Free (лимит бесплатного проекта)" : "Уровень не определён");
            res.MessageRu = string.Format(
                CultureInfo.InvariantCulture,
                "Ключ Gemini активен · {0} · {1} мс",
                tierLabel,
                res.LatencyMs);
            return res;
        }

        private static ProviderTestResult TestOpenAiKeyLive(ProviderKeyEntry entry, CancellationToken cancel)
        {
            var res = new ProviderTestResult();
            res.Provider = ProviderVault.ProviderOpenAi;
            res.Tier = "unknown";

            string baseUrl = NormalizeBaseUrl(entry.BaseUrl, OpenAiDefaultBaseUrl);
            Uri uri;
            if (!TryBuildUri(baseUrl + "/models", out uri) ||
                !SecurityPolicy.IsAllowedAiEndpointUri(uri, entry.AllowLocalLoopback))
            {
                res.MessageRu = "Адрес OpenAI API заблокирован политикой безопасности.";
                return res;
            }

            var headers = new Dictionary<string, string>(1, StringComparer.OrdinalIgnoreCase);
            headers["Authorization"] = "Bearer " + entry.ApiKey.Trim();

            HttpWireResult wire = SendHttpRequest("GET", uri, headers, null, null, entry.AllowLocalLoopback, LiveProbeTimeoutMs, cancel);
            res.LatencyMs = wire.ElapsedMs;

            if (wire.TransportOk && wire.StatusCode == 200)
            {
                res.Ok = true;
                res.Tier = "paid";
                res.Model = SelectSmartModelForProvider(ProviderVault.ProviderOpenAi, "paid", AiWorkload.DeepVisionGround, entry.ModelOverride);
                if (!string.IsNullOrEmpty(entry.Id))
                {
                    ProviderVault.UpdateDetectedTier(entry.Id, "paid");
                }
                res.MessageRu = string.Format(
                    CultureInfo.InvariantCulture,
                    "Ключ OpenAI активен · {0} · {1} мс",
                    res.Model,
                    res.LatencyMs);
                return res;
            }

            res.MessageRu = BuildFriendlyProbeFailureRu("OpenAI", wire);
            return res;
        }

        private static ProviderTestResult TestAnthropicKeyLive(ProviderKeyEntry entry, CancellationToken cancel)
        {
            var res = new ProviderTestResult();
            res.Provider = ProviderVault.ProviderAnthropic;
            res.Tier = "unknown";

            string baseUrl = NormalizeBaseUrl(entry.BaseUrl, AnthropicDefaultBaseUrl);
            Uri uri;
            if (!TryBuildUri(baseUrl + "/models", out uri) ||
                !SecurityPolicy.IsAllowedAiEndpointUri(uri, entry.AllowLocalLoopback))
            {
                res.MessageRu = "Адрес Anthropic API заблокирован политикой безопасности.";
                return res;
            }

            var headers = new Dictionary<string, string>(2, StringComparer.OrdinalIgnoreCase);
            headers["x-api-key"] = entry.ApiKey.Trim();
            headers["anthropic-version"] = AnthropicApiVersion;

            HttpWireResult wire = SendHttpRequest("GET", uri, headers, null, null, entry.AllowLocalLoopback, LiveProbeTimeoutMs, cancel);
            res.LatencyMs = wire.ElapsedMs;

            if (wire.TransportOk && wire.StatusCode == 200)
            {
                res.Ok = true;
                res.Tier = "paid";
                res.Model = SelectSmartModelForProvider(ProviderVault.ProviderAnthropic, "paid", AiWorkload.DeepVisionGround, entry.ModelOverride);
                if (!string.IsNullOrEmpty(entry.Id))
                {
                    ProviderVault.UpdateDetectedTier(entry.Id, "paid");
                }
                res.MessageRu = string.Format(
                    CultureInfo.InvariantCulture,
                    "Ключ Anthropic активен · {0} · {1} мс",
                    res.Model,
                    res.LatencyMs);
                return res;
            }

            res.MessageRu = BuildFriendlyProbeFailureRu("Anthropic", wire);
            return res;
        }

        private static ProviderTestResult TestOpenRouterKeyLive(ProviderKeyEntry entry, CancellationToken cancel)
        {
            var res = new ProviderTestResult();
            res.Provider = ProviderVault.ProviderOpenRouter;
            res.Tier = "unknown";

            string baseUrl = NormalizeBaseUrl(entry.BaseUrl, OpenRouterDefaultBaseUrl);
            Uri uri;
            if (!TryBuildUri(baseUrl + "/auth/key", out uri) ||
                !SecurityPolicy.IsAllowedAiEndpointUri(uri, entry.AllowLocalLoopback))
            {
                res.MessageRu = "Адрес OpenRouter API заблокирован политикой безопасности.";
                return res;
            }

            var headers = new Dictionary<string, string>(3, StringComparer.OrdinalIgnoreCase);
            headers["Authorization"] = "Bearer " + entry.ApiKey.Trim();
            headers["HTTP-Referer"] = OpenRouterDefaultReferer;
            headers["X-Title"] = "Skydive";

            HttpWireResult wire = SendHttpRequest("GET", uri, headers, null, null, entry.AllowLocalLoopback, LiveProbeTimeoutMs, cancel);
            res.LatencyMs = wire.ElapsedMs;

            if (wire.TransportOk && wire.StatusCode == 200)
            {
                string tier = "paid";
                Dictionary<string, object> parsed = SchemaTranslator.ParseJsonObject(wire.Body);
                var data = parsed != null && parsed.ContainsKey("data") ? (parsed["data"] as Dictionary<string, object>) : null;
                if (data != null && data.ContainsKey("is_free_tier") && data["is_free_tier"] is bool && (bool)data["is_free_tier"])
                {
                    tier = "free";
                }

                res.Ok = true;
                res.Tier = tier;
                res.Model = SelectSmartModelForProvider(ProviderVault.ProviderOpenRouter, tier, AiWorkload.DeepVisionGround, entry.ModelOverride);
                if (!string.IsNullOrEmpty(entry.Id))
                {
                    ProviderVault.UpdateDetectedTier(entry.Id, tier);
                }
                res.MessageRu = string.Format(
                    CultureInfo.InvariantCulture,
                    "Ключ OpenRouter активен · {0} · {1} мс",
                    tier == "free" ? "Free" : "Paid",
                    res.LatencyMs);
                return res;
            }

            res.MessageRu = BuildFriendlyProbeFailureRu("OpenRouter", wire);
            return res;
        }

        private static ProviderTestResult TestCustomEndpointLive(ProviderKeyEntry entry, CancellationToken cancel)
        {
            var res = new ProviderTestResult();
            res.Provider = ProviderVault.ProviderCustom;
            res.Tier = entry.AllowLocalLoopback ? "local" : "unknown";

            string baseUrl = NormalizeBaseUrl(entry.BaseUrl, DeepSeekDefaultBaseUrl);
            Uri probeUri;
            bool isOllama = baseUrl.IndexOf(":11434", StringComparison.OrdinalIgnoreCase) >= 0;
            string probeUrl = isOllama
                ? (StripTrailingV1(baseUrl) + "/api/tags")
                : (StripChatCompletionsSuffix(baseUrl) + "/models");

            if (!TryBuildUri(probeUrl, out probeUri) ||
                !SecurityPolicy.IsAllowedAiEndpointUri(probeUri, entry.AllowLocalLoopback))
            {
                res.MessageRu = "Адрес заблокирован: для облачных API нужен HTTPS, для Ollama/LM Studio включите локальный доступ.";
                return res;
            }

            var headers = new Dictionary<string, string>(1, StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(entry.ApiKey))
            {
                headers["Authorization"] = "Bearer " + entry.ApiKey.Trim();
            }

            HttpWireResult wire = SendHttpRequest("GET", probeUri, headers, null, null, entry.AllowLocalLoopback, LiveProbeTimeoutMs, cancel);
            res.LatencyMs = wire.ElapsedMs;

            if (wire.TransportOk && wire.StatusCode >= 200 && wire.StatusCode < 300)
            {
                res.Ok = true;
                res.Tier = entry.AllowLocalLoopback ? "local" : "paid";
                res.Model = SelectSmartModelForProvider(ProviderVault.ProviderCustom, res.Tier, AiWorkload.DeepVisionGround, entry.ModelOverride);
                res.MessageRu = string.Format(
                    CultureInfo.InvariantCulture,
                    "Адрес сервера доступен · {0} · {1} мс",
                    res.Model,
                    res.LatencyMs);
                return res;
            }

            res.MessageRu = BuildFriendlyProbeFailureRu("своего сервера", wire);
            return res;
        }

        private static Dictionary<string, object> ExecuteApiProviderTurn(
            ProviderKeyEntry entry,
            string provider,
            string model,
            string systemPrompt,
            List<object> geminiContents,
            List<object> geminiTools,
            AiWorkload workload,
            int timeoutMs,
            CancellationToken cancel,
            out string servedLabel,
            out int httpStatus,
            out string errorDetail)
        {
            servedLabel = provider + ":" + model;
            httpStatus = 0;
            errorDetail = string.Empty;

            if (provider == ProviderVault.ProviderGemini)
            {
                return ExecuteGeminiTurn(
                    entry, model, systemPrompt, geminiContents, geminiTools, workload, timeoutMs, cancel,
                    out servedLabel, out httpStatus, out errorDetail);
            }
            if (provider == ProviderVault.ProviderOpenAi)
            {
                return ExecuteOpenAiTurn(
                    entry, model, systemPrompt, geminiContents, geminiTools, workload, timeoutMs, cancel,
                    out servedLabel, out httpStatus, out errorDetail);
            }
            if (provider == ProviderVault.ProviderAnthropic)
            {
                return ExecuteAnthropicTurn(
                    entry, model, systemPrompt, geminiContents, geminiTools, workload, timeoutMs, cancel,
                    out servedLabel, out httpStatus, out errorDetail);
            }
            if (provider == ProviderVault.ProviderOpenRouter)
            {
                return ExecuteOpenRouterTurn(
                    entry, model, systemPrompt, geminiContents, geminiTools, workload, timeoutMs, cancel,
                    out servedLabel, out httpStatus, out errorDetail);
            }
            if (provider == ProviderVault.ProviderCustom)
            {
                return ExecuteCustomOpenAiCompatTurn(
                    entry, model, systemPrompt, geminiContents, geminiTools, workload, timeoutMs, cancel,
                    out servedLabel, out httpStatus, out errorDetail);
            }

            errorDetail = "unsupported_provider_" + provider;
            return null;
        }

        private static Dictionary<string, object> ExecuteGeminiTurn(
            ProviderKeyEntry entry,
            string model,
            string systemPrompt,
            List<object> geminiContents,
            List<object> geminiTools,
            AiWorkload workload,
            int timeoutMs,
            CancellationToken cancel,
            out string servedLabel,
            out int httpStatus,
            out string errorDetail)
        {
            servedLabel = "gemini:" + model;
            httpStatus = 0;
            errorDetail = string.Empty;

            if (string.IsNullOrWhiteSpace(entry.ApiKey))
            {
                errorDetail = "gemini_key_empty";
                return null;
            }

            Uri uri;
            if (!TryBuildUri(GeminiModelsEndpoint + "/" + Uri.EscapeDataString(model) + ":generateContent", out uri) ||
                !SecurityPolicy.IsAllowedAiEndpointUri(uri, false))
            {
                errorDetail = "blocked_gemini_uri";
                return null;
            }

            List<object> safeContents = GeminiClient.CloneContentsWithoutThoughts(geminiContents);
            var bodyObj = new Dictionary<string, object>(4, StringComparer.Ordinal);
            bodyObj["contents"] = safeContents;

            if (!string.IsNullOrWhiteSpace(systemPrompt))
            {
                var sysPart = new Dictionary<string, object>(1, StringComparer.Ordinal);
                sysPart["text"] = systemPrompt;
                var sysInstr = new Dictionary<string, object>(1, StringComparer.Ordinal);
                sysInstr["parts"] = new List<object> { sysPart };
                bodyObj["systemInstruction"] = sysInstr;
            }

            if (geminiTools != null && geminiTools.Count > 0)
            {
                bodyObj["tools"] = geminiTools;
            }

            var genCfg = new Dictionary<string, object>(3, StringComparer.Ordinal);
            genCfg["temperature"] = 0.35;
            genCfg["maxOutputTokens"] = workload == AiWorkload.DeepVisionGround ? 2048 : 1024;
            if (model.IndexOf("gemini-3", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var thinkCfg = new Dictionary<string, object>(1, StringComparer.Ordinal);
                thinkCfg["thinkingLevel"] = workload == AiWorkload.DeepVisionGround ? "MEDIUM" : "LOW";
                genCfg["thinkingConfig"] = thinkCfg;
            }
            bodyObj["generationConfig"] = genCfg;

            byte[] payloadBytes = Utf8NoBom.GetBytes(SchemaTranslator.SerializeJson(bodyObj));
            var headers = new Dictionary<string, string>(1, StringComparer.OrdinalIgnoreCase);
            headers["x-goog-api-key"] = entry.ApiKey.Trim();

            HttpWireResult wire = SendHttpRequest("POST", uri, headers, payloadBytes, "application/json", false, timeoutMs, cancel);
            httpStatus = wire.StatusCode;

            if (wire.TransportOk && wire.StatusCode >= 200 && wire.StatusCode < 300)
            {
                Dictionary<string, object> parsed = SchemaTranslator.ParseJsonObject(wire.Body);
                if (parsed != null && parsed.ContainsKey("candidates"))
                {
                    return parsed;
                }
                errorDetail = "gemini_invalid_json_response";
                return null;
            }

            HandleHttpFailureCooldown(entry, model, wire);
            errorDetail = FormatWireError("gemini", wire);
            return null;
        }

        private static Dictionary<string, object> ExecuteOpenAiTurn(
            ProviderKeyEntry entry,
            string model,
            string systemPrompt,
            List<object> geminiContents,
            List<object> geminiTools,
            AiWorkload workload,
            int timeoutMs,
            CancellationToken cancel,
            out string servedLabel,
            out int httpStatus,
            out string errorDetail)
        {
            servedLabel = "openai:" + model;
            httpStatus = 0;
            errorDetail = string.Empty;

            if (string.IsNullOrWhiteSpace(entry.ApiKey))
            {
                errorDetail = "openai_key_empty";
                return null;
            }

            string baseUrl = StripChatCompletionsSuffix(NormalizeBaseUrl(entry.BaseUrl, OpenAiDefaultBaseUrl));
            bool useResponsesApi = IsOpenAiReasoningResponsesModel(model);
            string fullUrl = useResponsesApi ? (baseUrl + "/responses") : (baseUrl + "/chat/completions");

            Uri uri;
            if (!TryBuildUri(fullUrl, out uri) ||
                !SecurityPolicy.IsAllowedAiEndpointUri(uri, entry.AllowLocalLoopback))
            {
                errorDetail = "blocked_openai_uri";
                return null;
            }

            bool includeImages = workload != AiWorkload.TextSummary;
            var bodyObj = new Dictionary<string, object>(8, StringComparer.Ordinal);
            bodyObj["model"] = model;

            if (useResponsesApi)
            {
                bodyObj["store"] = false;
                if (!string.IsNullOrWhiteSpace(systemPrompt))
                {
                    bodyObj["instructions"] = systemPrompt;
                }
                bodyObj["input"] = SchemaTranslator.ConvertGeminiContentsToOpenAiResponsesInput(geminiContents, includeImages);

                List<object> respTools = SchemaTranslator.ConvertGeminiToolsToOpenAiResponses(geminiTools);
                if (respTools.Count > 0)
                {
                    bodyObj["tools"] = respTools;
                }

                var reasoning = new Dictionary<string, object>(1, StringComparer.Ordinal);
                reasoning["effort"] = workload == AiWorkload.DeepVisionGround ? "medium" : "low";
                bodyObj["reasoning"] = reasoning;
                bodyObj["max_output_tokens"] = workload == AiWorkload.DeepVisionGround ? 4096 : 2048;
            }
            else
            {
                bodyObj["messages"] = SchemaTranslator.ConvertGeminiContentsToOpenAiChat(systemPrompt, geminiContents, includeImages);
                List<object> chatTools = SchemaTranslator.ConvertGeminiToolsToOpenAi(geminiTools);
                if (chatTools.Count > 0)
                {
                    bodyObj["tools"] = chatTools;
                    bodyObj["tool_choice"] = "auto";
                    bodyObj["parallel_tool_calls"] = true;
                }
                bodyObj["temperature"] = 0.35;
                bodyObj["max_completion_tokens"] = workload == AiWorkload.DeepVisionGround ? 2048 : 1024;
            }

            byte[] payloadBytes = Utf8NoBom.GetBytes(SchemaTranslator.SerializeJson(bodyObj));
            var headers = new Dictionary<string, string>(1, StringComparer.OrdinalIgnoreCase);
            headers["Authorization"] = "Bearer " + entry.ApiKey.Trim();

            HttpWireResult wire = SendHttpRequest("POST", uri, headers, payloadBytes, "application/json", entry.AllowLocalLoopback, timeoutMs, cancel);
            httpStatus = wire.StatusCode;

            if (wire.TransportOk && wire.StatusCode >= 200 && wire.StatusCode < 300)
            {
                Dictionary<string, object> parsed = SchemaTranslator.ParseJsonObject(wire.Body);
                Dictionary<string, object> canonical = useResponsesApi
                    ? SchemaTranslator.ConvertOpenAiResponsesToCanonical(parsed)
                    : SchemaTranslator.ConvertOpenAiChatResponseToCanonical(parsed);
                if (canonical != null)
                {
                    return canonical;
                }
                errorDetail = "openai_empty_canonical_response";
                return null;
            }

            HandleHttpFailureCooldown(entry, model, wire);
            errorDetail = FormatWireError("openai", wire);
            return null;
        }

        private static Dictionary<string, object> ExecuteAnthropicTurn(
            ProviderKeyEntry entry,
            string model,
            string systemPrompt,
            List<object> geminiContents,
            List<object> geminiTools,
            AiWorkload workload,
            int timeoutMs,
            CancellationToken cancel,
            out string servedLabel,
            out int httpStatus,
            out string errorDetail)
        {
            servedLabel = "anthropic:" + model;
            httpStatus = 0;
            errorDetail = string.Empty;

            if (string.IsNullOrWhiteSpace(entry.ApiKey))
            {
                errorDetail = "anthropic_key_empty";
                return null;
            }

            string baseUrl = NormalizeBaseUrl(entry.BaseUrl, AnthropicDefaultBaseUrl);
            string fullUrl = baseUrl.EndsWith("/messages", StringComparison.OrdinalIgnoreCase)
                ? baseUrl
                : (baseUrl + "/messages");

            Uri uri;
            if (!TryBuildUri(fullUrl, out uri) ||
                !SecurityPolicy.IsAllowedAiEndpointUri(uri, entry.AllowLocalLoopback))
            {
                errorDetail = "blocked_anthropic_uri";
                return null;
            }

            bool includeImages = workload != AiWorkload.TextSummary;
            List<object> messages = SchemaTranslator.ConvertGeminiContentsToAnthropic(geminiContents, includeImages);
            if (messages.Count == 0)
            {
                errorDetail = "anthropic_empty_messages";
                return null;
            }

            var bodyObj = new Dictionary<string, object>(6, StringComparer.Ordinal);
            bodyObj["model"] = model;
            bodyObj["max_tokens"] = workload == AiWorkload.DeepVisionGround ? 2048 : 1024;
            bodyObj["temperature"] = 0.35;

            List<object> sysBlocks = SchemaTranslator.BuildAnthropicSystemBlocks(systemPrompt);
            if (sysBlocks != null && sysBlocks.Count > 0)
            {
                bodyObj["system"] = sysBlocks;
            }

            bodyObj["messages"] = messages;

            List<object> tools = SchemaTranslator.ConvertGeminiToolsToAnthropic(geminiTools);
            if (tools.Count > 0)
            {
                bodyObj["tools"] = tools;
            }

            byte[] payloadBytes = Utf8NoBom.GetBytes(SchemaTranslator.SerializeJson(bodyObj));
            var headers = new Dictionary<string, string>(2, StringComparer.OrdinalIgnoreCase);
            headers["x-api-key"] = entry.ApiKey.Trim();
            headers["anthropic-version"] = AnthropicApiVersion;

            HttpWireResult wire = SendHttpRequest("POST", uri, headers, payloadBytes, "application/json", entry.AllowLocalLoopback, timeoutMs, cancel);
            httpStatus = wire.StatusCode;

            if (wire.TransportOk && wire.StatusCode >= 200 && wire.StatusCode < 300)
            {
                Dictionary<string, object> parsed = SchemaTranslator.ParseJsonObject(wire.Body);
                Dictionary<string, object> canonical = SchemaTranslator.ConvertAnthropicResponseToCanonical(parsed);
                if (canonical != null)
                {
                    return canonical;
                }
                errorDetail = "anthropic_empty_canonical_response";
                return null;
            }

            HandleHttpFailureCooldown(entry, model, wire);
            errorDetail = FormatWireError("anthropic", wire);
            return null;
        }

        private static Dictionary<string, object> ExecuteOpenRouterTurn(
            ProviderKeyEntry entry,
            string model,
            string systemPrompt,
            List<object> geminiContents,
            List<object> geminiTools,
            AiWorkload workload,
            int timeoutMs,
            CancellationToken cancel,
            out string servedLabel,
            out int httpStatus,
            out string errorDetail)
        {
            servedLabel = "openrouter:" + model;
            httpStatus = 0;
            errorDetail = string.Empty;

            if (string.IsNullOrWhiteSpace(entry.ApiKey))
            {
                errorDetail = "openrouter_key_empty";
                return null;
            }

            string baseUrl = StripChatCompletionsSuffix(NormalizeBaseUrl(entry.BaseUrl, OpenRouterDefaultBaseUrl));
            Uri uri;
            if (!TryBuildUri(baseUrl + "/chat/completions", out uri) ||
                !SecurityPolicy.IsAllowedAiEndpointUri(uri, entry.AllowLocalLoopback))
            {
                errorDetail = "blocked_openrouter_uri";
                return null;
            }

            bool includeImages = workload != AiWorkload.TextSummary;
            List<object> modelsChain = BuildOpenRouterModelsChain(model, workload);

            var providerPref = new Dictionary<string, object>(2, StringComparer.Ordinal);
            providerPref["sort"] = "throughput";
            providerPref["allow_fallbacks"] = true;

            var bodyObj = new Dictionary<string, object>(8, StringComparer.Ordinal);
            bodyObj["model"] = model;
            bodyObj["models"] = modelsChain;
            bodyObj["provider"] = providerPref;
            bodyObj["messages"] = SchemaTranslator.ConvertGeminiContentsToOpenAiChat(systemPrompt, geminiContents, includeImages);

            List<object> tools = SchemaTranslator.ConvertGeminiToolsToOpenAi(geminiTools);
            if (tools.Count > 0)
            {
                bodyObj["tools"] = tools;
                bodyObj["tool_choice"] = "auto";
                bodyObj["parallel_tool_calls"] = true;
            }
            bodyObj["temperature"] = 0.35;
            bodyObj["max_tokens"] = workload == AiWorkload.DeepVisionGround ? 2048 : 1024;

            byte[] payloadBytes = Utf8NoBom.GetBytes(SchemaTranslator.SerializeJson(bodyObj));
            var headers = new Dictionary<string, string>(3, StringComparer.OrdinalIgnoreCase);
            headers["Authorization"] = "Bearer " + entry.ApiKey.Trim();
            headers["HTTP-Referer"] = OpenRouterDefaultReferer;
            headers["X-Title"] = "Skydive";

            HttpWireResult wire = SendHttpRequest("POST", uri, headers, payloadBytes, "application/json", entry.AllowLocalLoopback, timeoutMs, cancel);
            httpStatus = wire.StatusCode;

            if (wire.TransportOk && wire.StatusCode >= 200 && wire.StatusCode < 300)
            {
                Dictionary<string, object> parsed = SchemaTranslator.ParseJsonObject(wire.Body);
                Dictionary<string, object> canonical = SchemaTranslator.ConvertOpenAiChatResponseToCanonical(parsed);
                if (canonical != null)
                {
                    string actualModel = ReadString(parsed, "model");
                    if (!string.IsNullOrEmpty(actualModel))
                    {
                        servedLabel = "openrouter:" + actualModel;
                    }
                    return canonical;
                }
                errorDetail = "openrouter_empty_canonical_response";
                return null;
            }

            HandleHttpFailureCooldown(entry, model, wire);
            errorDetail = FormatWireError("openrouter", wire);
            return null;
        }

        private static Dictionary<string, object> ExecuteCustomOpenAiCompatTurn(
            ProviderKeyEntry entry,
            string model,
            string systemPrompt,
            List<object> geminiContents,
            List<object> geminiTools,
            AiWorkload workload,
            int timeoutMs,
            CancellationToken cancel,
            out string servedLabel,
            out int httpStatus,
            out string errorDetail)
        {
            servedLabel = "custom:" + model;
            httpStatus = 0;
            errorDetail = string.Empty;

            string baseUrl = NormalizeBaseUrl(entry.BaseUrl, DeepSeekDefaultBaseUrl);
            string fullUrl = baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
                ? baseUrl
                : (baseUrl + "/chat/completions");

            Uri uri;
            if (!TryBuildUri(fullUrl, out uri) ||
                !SecurityPolicy.IsAllowedAiEndpointUri(uri, entry.AllowLocalLoopback))
            {
                errorDetail = "blocked_custom_ai_endpoint";
                return null;
            }

            bool isTextOnlyModel = IsLikelyTextOnlyCustomEndpoint(baseUrl, model);
            bool includeImages = (workload != AiWorkload.TextSummary) && !isTextOnlyModel;

            var bodyObj = new Dictionary<string, object>(6, StringComparer.Ordinal);
            bodyObj["model"] = model;
            bodyObj["messages"] = SchemaTranslator.ConvertGeminiContentsToOpenAiChat(systemPrompt, geminiContents, includeImages);

            List<object> tools = SchemaTranslator.ConvertGeminiToolsToOpenAi(geminiTools);
            if (tools.Count > 0)
            {
                bodyObj["tools"] = tools;
                bodyObj["tool_choice"] = "auto";
            }

            if (model.IndexOf("reasoner", StringComparison.OrdinalIgnoreCase) < 0)
            {
                bodyObj["temperature"] = 0.35;
            }
            bodyObj["max_tokens"] = workload == AiWorkload.DeepVisionGround ? 2048 : 1024;

            byte[] payloadBytes = Utf8NoBom.GetBytes(SchemaTranslator.SerializeJson(bodyObj));
            var headers = new Dictionary<string, string>(1, StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(entry.ApiKey))
            {
                headers["Authorization"] = "Bearer " + entry.ApiKey.Trim();
            }

            HttpWireResult wire = SendHttpRequest("POST", uri, headers, payloadBytes, "application/json", entry.AllowLocalLoopback, timeoutMs, cancel);
            httpStatus = wire.StatusCode;

            if (wire.TransportOk && wire.StatusCode >= 200 && wire.StatusCode < 300)
            {
                Dictionary<string, object> parsed = SchemaTranslator.ParseJsonObject(wire.Body);
                Dictionary<string, object> canonical = SchemaTranslator.ConvertOpenAiChatResponseToCanonical(parsed);
                if (canonical != null)
                {
                    return canonical;
                }
                errorDetail = "custom_empty_canonical_response";
                return null;
            }

            HandleHttpFailureCooldown(entry, model, wire);
            errorDetail = FormatWireError("custom", wire);
            return null;
        }

        private static Dictionary<string, object> TryRunCliBridge(
            string bridgeName,
            UserSettings settings,
            string systemPrompt,
            List<object> geminiContents,
            List<object> geminiTools,
            AiWorkload workload,
            int timeoutMs,
            CancellationToken cancel,
            out string usedProviderAndModel,
            out string errorDetail)
        {
            usedProviderAndModel = string.Empty;
            errorDetail = string.Empty;

            // Defense-in-depth 0ms circuit-breaker guard before invoking CliBridgeProvider
            string cdReason;
            string cdNotice;
            int cdRemSec;
            if (CliBridgeProvider.IsBridgeOnCircuitCooldown(bridgeName, out cdReason, out cdNotice, out cdRemSec))
            {
                errorDetail = FormatCliCircuitSkipError(bridgeName, cdReason);
                return null;
            }

            string modelOverride = ResolveEffectiveCliModelOverride(bridgeName, settings, workload);
            long cliMs;
            Dictionary<string, object> resp = CliBridgeProvider.TryExecuteTurn(
                bridgeName,
                systemPrompt,
                geminiContents,
                geminiTools,
                workload,
                modelOverride,
                timeoutMs,
                cancel,
                out usedProviderAndModel,
                out cliMs,
                out errorDetail);
            return resp;
        }

        private static bool IsCliBridgeCircuitTrippedAndLogSkip(string bridgeName, out string skipErrorDetail)
        {
            skipErrorDetail = string.Empty;
            string cdReason;
            string cdNotice;
            int cdRemSec;
            if (!CliBridgeProvider.IsBridgeOnCircuitCooldown(bridgeName, out cdReason, out cdNotice, out cdRemSec))
            {
                return false;
            }

            string safeReason = string.IsNullOrWhiteSpace(cdReason)
                ? "tripped"
                : SecurityPolicy.ScrubSecretsForLog(TrimForLog(cdReason, 64));
            skipErrorDetail = FormatCliCircuitSkipError(bridgeName, safeReason);

            TrayLogger.Log(string.Format(
                CultureInfo.InvariantCulture,
                "ROUTER_CLI_CIRCUIT_SKIP bridge={0} reason={1} rem_s={2}",
                bridgeName ?? string.Empty,
                safeReason,
                cdRemSec));
            return true;
        }

        private static string FormatCliCircuitSkipError(string bridgeName, string reasonCode)
        {
            string b = string.IsNullOrWhiteSpace(bridgeName) ? "cli" : bridgeName.Trim().ToLowerInvariant();
            string r = string.IsNullOrWhiteSpace(reasonCode) ? "tripped" : reasonCode.Trim().ToLowerInvariant();
            return "cli_circuit_open:" + b + ":" + r;
        }

        private static string ResolveEffectiveCliModelOverride(string bridgeName, UserSettings settings, AiWorkload workload)
        {
            if (settings == null || string.IsNullOrWhiteSpace(bridgeName)) return string.Empty;
            string normBridge = bridgeName.Trim().ToLowerInvariant();

            if (normBridge == CliBridgeProvider.BridgeClaude &&
                !string.IsNullOrWhiteSpace(settings.PreferredClaudeCliModel) &&
                IsModelCompatibleWithProvider(settings.PreferredClaudeCliModel.Trim(), normBridge))
            {
                return settings.PreferredClaudeCliModel.Trim();
            }
            if (normBridge == CliBridgeProvider.BridgeCodex &&
                !string.IsNullOrWhiteSpace(settings.PreferredCodexCliModel) &&
                IsModelCompatibleWithProvider(settings.PreferredCodexCliModel.Trim(), normBridge))
            {
                return settings.PreferredCodexCliModel.Trim();
            }

            string preferred = workload == AiWorkload.VoiceFastAction
                ? settings.PreferredFastModel
                : settings.PreferredSmartModel;
            if (string.IsNullOrWhiteSpace(preferred))
            {
                preferred = settings.PreferredSmartModel;
            }
            if (!string.IsNullOrWhiteSpace(preferred) &&
                IsModelCompatibleWithProvider(preferred.Trim(), normBridge))
            {
                return preferred.Trim();
            }
            return string.Empty;
        }

        private static string FormatClaudeCliBadge(string model)
        {
            string m = (model ?? string.Empty).Trim().ToLowerInvariant();
            if (m.IndexOf("5-6", StringComparison.Ordinal) >= 0) return "Claude Sonnet 5.6";
            if (m.IndexOf("opus", StringComparison.Ordinal) >= 0) return "Claude Opus";
            if (m.IndexOf("haiku", StringComparison.Ordinal) >= 0) return "Claude Haiku";
            if (m.IndexOf("sonnet", StringComparison.Ordinal) >= 0) return "Claude Sonnet";
            return "Claude CLI";
        }

        private static string FormatCodexCliBadge(string model, bool isReserve)
        {
            string m = (model ?? string.Empty).Trim().ToLowerInvariant();
            string label;
            if (m.IndexOf("6.3", StringComparison.Ordinal) >= 0) label = "Codex GPT-6.3 Astra";
            else if (m.IndexOf("6.2", StringComparison.Ordinal) >= 0) label = "Codex GPT-6.2 Astra";
            else if (m.IndexOf("5.1", StringComparison.Ordinal) >= 0) label = "Codex GPT-5.1";
            else if (m.IndexOf("5-mini", StringComparison.Ordinal) >= 0) label = "Codex GPT-5 Mini";
            else if (string.IsNullOrEmpty(m)) label = "Codex GPT-6.3 Astra";
            else label = "Codex CLI";
            return isReserve ? (label + " (резерв)") : label;
        }

        private static string ResolveCliFailoverBadge(
            UserSettings settings,
            string primaryBridge,
            bool primaryTripped,
            bool claudeEnabled,
            bool codexEnabled,
            bool claudeTripped,
            bool codexTripped)
        {
            bool primaryIsClaude = string.Equals(primaryBridge, CliBridgeProvider.BridgeClaude, StringComparison.OrdinalIgnoreCase);
            string peerBridge = primaryIsClaude ? CliBridgeProvider.BridgeCodex : CliBridgeProvider.BridgeClaude;
            bool peerEnabled = primaryIsClaude ? codexEnabled : claudeEnabled;
            bool peerTripped = primaryIsClaude ? codexTripped : claudeTripped;

            // RC-3 / S2-1 unified priority: MUST match runtime failover order!
            // 1. Healthy API keys in vault (fast Gemini 3 Flash / OpenAI / Anthropic / OpenRouter / Custom)
            List<ProviderKeyEntry> keys = ProviderVault.GetAllActiveHealthyKeysOrdered(string.Empty, string.Empty);
            if (keys != null && keys.Count > 0)
            {
                for (int i = 0; i < keys.Count; i++)
                {
                    ProviderKeyEntry entry = keys[i];
                    if (entry == null || !entry.Enabled) continue;
                    string prov = (entry.Provider ?? string.Empty).Trim().ToLowerInvariant();
                    if (prov == ProviderVault.ProviderGemini)
                    {
                        if (!IsGeminiEntryHealthyForStandardChain(entry)) continue;
                    }
                    else if (!IsNonGeminiEntryHealthy(entry, prov))
                    {
                        continue;
                    }
                    return FormatBadgeForEntry(entry, true);
                }
            }

            // 2. Legacy/env Gemini API key fallback
            if (HasHealthyGeminiApiKeyAvailable())
            {
                return "Gemini 3 Flash (резерв)";
            }

            // 3. Zero-API-key subscription-only failover: healthy verified peer CLI subscription
            CliBridgeStatus peerSt = null;
            if (peerEnabled && !peerTripped)
            {
                peerSt = CliBridgeProvider.GetCachedOrProbeStatus(peerBridge, false);
                if (peerSt != null && peerSt.Installed && peerSt.LoggedIn)
                {
                    if (primaryIsClaude)
                    {
                        string cxPref = ResolveEffectiveCliModelOverride(CliBridgeProvider.BridgeCodex, settings, AiWorkload.DeepVisionGround);
                        return FormatCodexCliBadge(cxPref, true);
                    }
                    string clPref = ResolveEffectiveCliModelOverride(CliBridgeProvider.BridgeClaude, settings, AiWorkload.DeepVisionGround);
                    return FormatClaudeCliBadge(string.IsNullOrEmpty(clPref) ? "claude-sonnet-5-6" : clPref) + " (резерв)";
                }
            }

            // 4. Installed (not yet probed) peer CLI bridge (only when NO healthy API key exists)
            if (peerSt != null && peerSt.Installed)
            {
                return primaryIsClaude ? "Codex CLI (резерв)" : "Claude CLI (резерв)";
            }

            // 5. No fallback available: NEVER lie that the tripped bridge is active!
            if (primaryTripped)
            {
                return primaryIsClaude ? "Claude недоступен" : "Codex недоступен";
            }
            return "ИИ не настроен";
        }

        private static bool IsGeminiEntryHealthyForStandardChain(ProviderKeyEntry entry)
        {
            if (entry == null || !entry.Enabled || string.IsNullOrWhiteSpace(entry.ApiKey))
            {
                return false;
            }
            if (string.IsNullOrEmpty(entry.Id))
            {
                return true;
            }
            return !ProviderVault.IsKeyModelOnCooldown(entry.Id, "gemini-3-flash-preview") ||
                   !ProviderVault.IsKeyModelOnCooldown(entry.Id, "gemini-3.1-flash-lite") ||
                   !ProviderVault.IsKeyModelOnCooldown(entry.Id, "gemini-3.5-flash-lite");
        }

        private static bool IsGeminiEntryHealthyForAnyModel(ProviderKeyEntry entry)
        {
            if (entry == null || !entry.Enabled || string.IsNullOrWhiteSpace(entry.ApiKey))
            {
                return false;
            }
            if (string.IsNullOrEmpty(entry.Id))
            {
                return true;
            }
            if (!string.IsNullOrWhiteSpace(entry.ModelOverride) &&
                !ProviderVault.IsKeyModelOnCooldown(entry.Id, entry.ModelOverride.Trim()))
            {
                return true;
            }
            return IsGeminiEntryHealthyForStandardChain(entry);
        }

        private static bool IsNonGeminiEntryHealthy(ProviderKeyEntry entry, string normalizedProvider)
        {
            if (entry == null || !entry.Enabled)
            {
                return false;
            }
            if (normalizedProvider != ProviderVault.ProviderCustom && string.IsNullOrWhiteSpace(entry.ApiKey))
            {
                return false;
            }
            if (string.IsNullOrEmpty(entry.Id))
            {
                return true;
            }
            string fastModel = SelectSmartModelForProvider(normalizedProvider, entry.DetectedTier, AiWorkload.VoiceFastAction, entry.ModelOverride);
            string deepModel = SelectSmartModelForProvider(normalizedProvider, entry.DetectedTier, AiWorkload.DeepVisionGround, entry.ModelOverride);
            return !ProviderVault.IsKeyModelOnCooldown(entry.Id, fastModel) ||
                   !ProviderVault.IsKeyModelOnCooldown(entry.Id, deepModel);
        }

        private static string ResolveTopUncooledGeminiModel(ProviderKeyEntry entry)
        {
            string[] chain = new string[]
            {
                "gemini-3-flash-preview",
                "gemini-3.1-flash-lite",
                "gemini-3.5-flash-lite"
            };
            if (entry != null && !string.IsNullOrEmpty(entry.Id))
            {
                for (int i = 0; i < chain.Length; i++)
                {
                    if (!ProviderVault.IsKeyModelOnCooldown(entry.Id, chain[i]))
                    {
                        return chain[i];
                    }
                }
            }
            return chain[0];
        }

        private static bool HasHealthyGeminiApiKeyAvailable()
        {
            try
            {
                List<ProviderKeyEntry> gemKeys = ProviderVault.GetActiveHealthyKeys(ProviderVault.ProviderGemini, string.Empty);
                if (gemKeys != null && gemKeys.Count > 0)
                {
                    for (int i = 0; i < gemKeys.Count; i++)
                    {
                        if (IsGeminiEntryHealthyForStandardChain(gemKeys[i]))
                        {
                            return true;
                        }
                    }
                    return false;
                }
                return !string.IsNullOrEmpty(ProviderVault.GetPrimaryGeminiKey());
            }
            catch
            {
                return false;
            }
        }

        private static string SanitizeModelLabelForBadge(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string s = raw.Trim();
            if (s.IndexOf("AIza", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("sk-", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return string.Empty;
            }
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            if (s.Length > 96)
            {
                s = s.Substring(0, 96);
            }
            return s;
        }

        private static bool IsModelFromBridge(string model, string bridgeName)
        {
            if (string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(bridgeName)) return false;
            string m = model.Trim().ToLowerInvariant();
            string b = bridgeName.Trim().ToLowerInvariant();

            if (b == CliBridgeProvider.BridgeClaude)
            {
                return m.StartsWith("claude_cli:", StringComparison.Ordinal) ||
                       m == CliBridgeProvider.BridgeClaude ||
                       m.StartsWith("claude-", StringComparison.Ordinal) ||
                       m == "sonnet" || m == "haiku" || m == "opus";
            }
            if (b == CliBridgeProvider.BridgeCodex)
            {
                return m.StartsWith("codex_cli:", StringComparison.Ordinal) ||
                       m == CliBridgeProvider.BridgeCodex ||
                       m.StartsWith("codex", StringComparison.Ordinal) ||
                       m.IndexOf("astra", StringComparison.Ordinal) >= 0;
            }
            return false;
        }

        private static bool IsActualModelFromStrategy(string model, string strategy)
        {
            if (string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(strategy)) return false;
            string m = model.Trim().ToLowerInvariant();
            string s = strategy.Trim().ToLowerInvariant();

            if (s == CliBridgeProvider.BridgeClaude || s == CliBridgeProvider.BridgeCodex)
            {
                return IsModelFromBridge(m, s);
            }
            if (s == ProviderVault.ProviderGemini)
            {
                return m.StartsWith("gemini", StringComparison.Ordinal) ||
                       m.StartsWith("live:", StringComparison.Ordinal);
            }
            if (s == ProviderVault.ProviderOpenAi)
            {
                if (m.StartsWith("openai:", StringComparison.Ordinal)) return true;
                if (m.StartsWith("codex_cli:", StringComparison.Ordinal) || m.IndexOf("astra", StringComparison.Ordinal) >= 0) return false;
                return m.StartsWith("gpt-", StringComparison.Ordinal) ||
                       m.StartsWith("o1", StringComparison.Ordinal) ||
                       m.StartsWith("o3", StringComparison.Ordinal) ||
                       m.StartsWith("o4", StringComparison.Ordinal);
            }
            if (s == ProviderVault.ProviderAnthropic)
            {
                return m.StartsWith("anthropic:", StringComparison.Ordinal);
            }
            if (s == ProviderVault.ProviderOpenRouter)
            {
                return m.StartsWith("openrouter:", StringComparison.Ordinal);
            }
            if (s == ProviderVault.ProviderCustom)
            {
                return m.StartsWith("custom:", StringComparison.Ordinal) ||
                       m.StartsWith("deepseek", StringComparison.Ordinal);
            }
            return true;
        }

        private static string FormatServedModelBadge(string actualModel, bool isReserve)
        {
            if (string.IsNullOrWhiteSpace(actualModel)) return string.Empty;
            string raw = actualModel.Trim();
            string prefix = string.Empty;
            string modelPart = raw;

            int colonIdx = raw.IndexOf(':');
            if (colonIdx > 0 && colonIdx < raw.Length - 1)
            {
                prefix = raw.Substring(0, colonIdx).Trim().ToLowerInvariant();
                modelPart = raw.Substring(colonIdx + 1).Trim();
            }

            string m = modelPart.ToLowerInvariant();
            string label;

            if (prefix == CliBridgeProvider.BridgeClaude || (string.IsNullOrEmpty(prefix) && m.StartsWith("claude-", StringComparison.Ordinal)))
            {
                label = FormatClaudeCliBadge(modelPart);
            }
            else if (prefix == CliBridgeProvider.BridgeCodex || m.IndexOf("astra", StringComparison.Ordinal) >= 0)
            {
                label = FormatCodexCliBadge(modelPart, false);
            }
            else if (prefix == "live")
            {
                label = "Gemini Live";
            }
            else if (prefix == ProviderVault.ProviderGemini || m.StartsWith("gemini", StringComparison.Ordinal))
            {
                if (m.IndexOf("3.1-flash-lite", StringComparison.Ordinal) >= 0) label = "Gemini 3.1 Lite";
                else if (m.IndexOf("3.5-flash-lite", StringComparison.Ordinal) >= 0) label = "Gemini 3.5 Lite";
                else if (m.IndexOf("3-flash", StringComparison.Ordinal) >= 0) label = "Gemini 3 Flash";
                else if (m.IndexOf("3.8-flash", StringComparison.Ordinal) >= 0) label = "Gemini 3.8 Flash";
                else if (m.IndexOf("3.5-flash", StringComparison.Ordinal) >= 0) label = "Gemini 3.5 Flash";
                else if (m.IndexOf("2.5-pro", StringComparison.Ordinal) >= 0) label = "Gemini 2.5 Pro";
                else if (m.IndexOf("2.5-flash", StringComparison.Ordinal) >= 0) label = "Gemini 2.5 Flash";
                else label = "Gemini";
            }
            else if (prefix == ProviderVault.ProviderAnthropic)
            {
                if (m.IndexOf("haiku", StringComparison.Ordinal) >= 0) label = "Claude Haiku API";
                else if (m.IndexOf("opus", StringComparison.Ordinal) >= 0) label = "Claude Opus API";
                else label = "Claude Sonnet API";
            }
            else if (prefix == ProviderVault.ProviderOpenAi || m.StartsWith("gpt-", StringComparison.Ordinal))
            {
                if (m.IndexOf("4.1-mini", StringComparison.Ordinal) >= 0) label = "OpenAI GPT-4.1 Mini";
                else if (m.IndexOf("4.1", StringComparison.Ordinal) >= 0) label = "OpenAI GPT-4.1";
                else label = "OpenAI";
            }
            else if (prefix == ProviderVault.ProviderOpenRouter)
            {
                label = "OpenRouter";
            }
            else if (prefix == ProviderVault.ProviderCustom)
            {
                label = m.IndexOf("deepseek", StringComparison.Ordinal) >= 0 ? "DeepSeek" : "Custom API";
            }
            else
            {
                label = modelPart;
            }

            return isReserve ? (label + " (резерв)") : label;
        }

        private static string BuildFriendlyCliCircuitNoticeRu(string bridgeName, string reasonCode, string noticeRu)
        {
            bool isClaude = string.Equals(bridgeName, CliBridgeProvider.BridgeClaude, StringComparison.OrdinalIgnoreCase);
            string label = isClaude ? "Claude CLI" : "Codex CLI";
            string r = (reasonCode ?? string.Empty).Trim().ToLowerInvariant();
            string cleanedRaw = StripRedundantFailoverTailRu(noticeRu);

            if (r.IndexOf("bill", StringComparison.Ordinal) >= 0 ||
                r.IndexOf("pay", StringComparison.Ordinal) >= 0 ||
                r.IndexOf("past_due", StringComparison.Ordinal) >= 0)
            {
                return label + ": оплата просрочена";
            }
            if (r.IndexOf("auth", StringComparison.Ordinal) >= 0 ||
                r.IndexOf("login", StringComparison.Ordinal) >= 0 ||
                r.IndexOf("401", StringComparison.Ordinal) >= 0 ||
                r.IndexOf("403", StringComparison.Ordinal) >= 0)
            {
                return label + ": требуется вход";
            }
            if (r.IndexOf("quota", StringComparison.Ordinal) >= 0 ||
                r.IndexOf("limit", StringComparison.Ordinal) >= 0 ||
                r.IndexOf("rate", StringComparison.Ordinal) >= 0 ||
                r.IndexOf("429", StringComparison.Ordinal) >= 0)
            {
                string resetWin = ExtractShortResetWindowRu(cleanedRaw);
                if (!string.IsNullOrEmpty(resetWin))
                {
                    return label + ": лимит (" + resetWin + ")";
                }
                return label + ": лимит исчерпан";
            }
            if (!string.IsNullOrWhiteSpace(cleanedRaw))
            {
                return cleanedRaw;
            }
            return label + ": временно на паузе";
        }

        private static string FormatCompactCliFailoverNoticeRu(
            string bridgeName,
            string reasonCode,
            string rawNoticeRu,
            string fallbackTarget,
            string unavailableLabel)
        {
            bool isClaude = string.Equals(bridgeName, CliBridgeProvider.BridgeClaude, StringComparison.OrdinalIgnoreCase);
            string fullBridge = isClaude ? "Claude CLI" : "Codex CLI";
            string shortBridge = isClaude ? "Claude" : "Codex";
            string r = (reasonCode ?? string.Empty).Trim().ToLowerInvariant();
            string cleanedRaw = StripRedundantFailoverTailRu(rawNoticeRu);

            bool hasTarget = !string.IsNullOrWhiteSpace(fallbackTarget) &&
                             !string.Equals(fallbackTarget, unavailableLabel, StringComparison.OrdinalIgnoreCase) &&
                             !string.Equals(fallbackTarget, "ИИ не настроен", StringComparison.OrdinalIgnoreCase);

            string preferredPrefix;
            string shortPrefix;

            if (r.IndexOf("bill", StringComparison.Ordinal) >= 0 ||
                r.IndexOf("pay", StringComparison.Ordinal) >= 0 ||
                r.IndexOf("past_due", StringComparison.Ordinal) >= 0)
            {
                preferredPrefix = fullBridge + ": оплата просрочена";
                shortPrefix = shortBridge + ": оплата";
            }
            else if (r.IndexOf("auth", StringComparison.Ordinal) >= 0 ||
                     r.IndexOf("login", StringComparison.Ordinal) >= 0 ||
                     r.IndexOf("401", StringComparison.Ordinal) >= 0 ||
                     r.IndexOf("403", StringComparison.Ordinal) >= 0)
            {
                preferredPrefix = fullBridge + ": нужен вход";
                shortPrefix = shortBridge + ": вход";
            }
            else if (r.IndexOf("quota", StringComparison.Ordinal) >= 0 ||
                     r.IndexOf("limit", StringComparison.Ordinal) >= 0 ||
                     r.IndexOf("rate", StringComparison.Ordinal) >= 0 ||
                     r.IndexOf("429", StringComparison.Ordinal) >= 0)
            {
                string resetWin = ExtractShortResetWindowRu(cleanedRaw);
                if (!string.IsNullOrEmpty(resetWin))
                {
                    preferredPrefix = fullBridge + ": лимит (" + resetWin + ")";
                    shortPrefix = fullBridge + ": лимит";
                }
                else
                {
                    preferredPrefix = fullBridge + ": лимит исчерпан";
                    shortPrefix = shortBridge + ": лимит";
                }
            }
            else if (!string.IsNullOrWhiteSpace(cleanedRaw))
            {
                preferredPrefix = cleanedRaw;
                shortPrefix = fullBridge + ": на паузе";
            }
            else
            {
                preferredPrefix = fullBridge + ": на паузе";
                shortPrefix = shortBridge + ": пауза";
            }

            if (!hasTarget)
            {
                return preferredPrefix.Length <= 58 ? preferredPrefix : shortPrefix;
            }

            return FitCompactFailoverNoticeRu(preferredPrefix, shortPrefix, fallbackTarget.Trim());
        }

        private static string FitCompactFailoverNoticeRu(string preferredPrefix, string shortPrefix, string target)
        {
            const int maxCompactLen = 58;
            const string arrow = " \u2192 ";

            string pref = (preferredPrefix ?? string.Empty).Trim();
            string shrt = (shortPrefix ?? string.Empty).Trim();
            string tgt = (target ?? string.Empty).Trim();

            if (string.IsNullOrEmpty(tgt))
            {
                return pref.Length <= maxCompactLen ? pref : shrt;
            }

            if (pref.IndexOf(tgt, StringComparison.OrdinalIgnoreCase) >= 0 && pref.Length <= maxCompactLen)
            {
                return pref;
            }

            string candidate = pref + arrow + tgt;
            if (candidate.Length <= maxCompactLen)
            {
                return candidate;
            }

            string compact = shrt + arrow + tgt;
            if (compact.Length <= maxCompactLen)
            {
                return compact;
            }

            int colonIdx = shrt.IndexOf(':');
            if (colonIdx > 0)
            {
                string bare = shrt.Substring(0, colonIdx).Trim() + arrow + tgt;
                if (bare.Length <= maxCompactLen)
                {
                    return bare;
                }
            }

            return compact;
        }

        private static string StripRedundantFailoverTailRu(string rawNoticeRu)
        {
            if (string.IsNullOrWhiteSpace(rawNoticeRu)) return string.Empty;
            string s = SecurityPolicy.ScrubSecretsForLog(TrimForLog(rawNoticeRu, 160));
            if (string.IsNullOrWhiteSpace(s)) return string.Empty;

            string[] markers = new string[]
            {
                " — переключено на",
                " – переключено на",
                " - переключено на",
                " · переключено на",
                "— переключено на",
                "переключено на резервный"
            };
            for (int i = 0; i < markers.Length; i++)
            {
                int idx = s.IndexOf(markers[i], StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    s = s.Substring(0, idx).Trim();
                }
            }

            return s.TrimEnd(' ', '-', '—', '–', '·', ',', ';');
        }

        private static string ExtractShortResetWindowRu(string noticeText)
        {
            if (string.IsNullOrWhiteSpace(noticeText)) return string.Empty;
            int tildeIdx = noticeText.IndexOf('~');
            if (tildeIdx < 0) return string.Empty;

            int endIdx = noticeText.IndexOf(')', tildeIdx);
            if (endIdx < 0) endIdx = noticeText.Length;
            string window = noticeText.Substring(tildeIdx, endIdx - tildeIdx).Trim();
            if (window.Length >= 3 && window.Length <= 16)
            {
                return window;
            }
            return string.Empty;
        }

        private static string StripReserveSuffix(string badge)
        {
            if (string.IsNullOrWhiteSpace(badge)) return string.Empty;
            const string suffix = " (резерв)";
            string s = badge.Trim();
            if (s.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return s.Substring(0, s.Length - suffix.Length).Trim();
            }
            return s;
        }

        private static string ClampBadgeLength(string badge)
        {
            if (string.IsNullOrWhiteSpace(badge)) return "ИИ не настроен";
            string s = badge.Trim();
            if (s.IndexOf("AIza", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("sk-", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "ИИ";
            }
            if (s.Length > 60)
            {
                return s.Substring(0, 60).Trim();
            }
            return s;
        }

        private static HttpWireResult SendHttpRequest(
            string method,
            Uri uri,
            Dictionary<string, string> headers,
            byte[] bodyBytes,
            string contentType,
            bool allowLoopbackLocalAi,
            int timeoutMs,
            CancellationToken cancel)
        {
            var res = new HttpWireResult();
            res.Body = string.Empty;
            res.ErrorText = string.Empty;

            var sw = Stopwatch.StartNew();
            if (cancel.IsCancellationRequested)
            {
                res.Cancelled = true;
                res.ErrorText = "cancelled";
                return res;
            }

            if (uri == null || !SecurityPolicy.IsAllowedAiEndpointUri(uri, allowLoopbackLocalAi))
            {
                res.ErrorText = "blocked_ai_endpoint_uri";
                return res;
            }

            int effectiveTimeout = timeoutMs > 0 ? timeoutMs : DefaultFastTimeoutMs;
            HttpWebRequest req = null;
            Timer timeoutTimer = null;
            int timedOutFlag = 0;
            CancellationTokenRegistration ctr = default(CancellationTokenRegistration);
            bool hasCtr = false;

            try
            {
                req = (HttpWebRequest)WebRequest.Create(uri);
                req.Method = method;
                req.AllowAutoRedirect = false; // NEVER leak auth headers across redirects
                req.ProtocolVersion = HttpVersion.Version11;
                req.KeepAlive = true;
                req.Pipelined = false;
                req.Timeout = effectiveTimeout;
                req.ReadWriteTimeout = effectiveTimeout;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                req.UserAgent = "Skydive/13.0";

                ApplyServicePointTuning(req.ServicePoint);

                if (!string.IsNullOrEmpty(contentType))
                {
                    req.ContentType = contentType;
                }

                if (headers != null)
                {
                    foreach (KeyValuePair<string, string> kv in headers)
                    {
                        if (string.IsNullOrEmpty(kv.Key) || kv.Value == null) continue;
                        if (string.Equals(kv.Key, "Referer", StringComparison.OrdinalIgnoreCase))
                        {
                            req.Referer = kv.Value;
                        }
                        else if (string.Equals(kv.Key, "User-Agent", StringComparison.OrdinalIgnoreCase))
                        {
                            req.UserAgent = kv.Value;
                        }
                        else
                        {
                            req.Headers[kv.Key] = kv.Value;
                        }
                    }
                }

                HttpWebRequest capturedReq = req;
                if (cancel.CanBeCanceled)
                {
                    try
                    {
                        ctr = cancel.Register(delegate
                        {
                            try { capturedReq.Abort(); } catch { }
                        });
                        hasCtr = true;
                    }
                    catch (ObjectDisposedException)
                    {
                        res.Cancelled = true;
                        res.ErrorText = "cancelled";
                        return res;
                    }
                }

                timeoutTimer = new Timer(delegate
                {
                    Interlocked.Exchange(ref timedOutFlag, 1);
                    try { capturedReq.Abort(); } catch { }
                }, null, effectiveTimeout, Timeout.Infinite);

                if (bodyBytes != null && bodyBytes.Length > 0)
                {
                    req.ContentLength = bodyBytes.Length;
                    using (Stream reqStream = req.GetRequestStream())
                    {
                        reqStream.Write(bodyBytes, 0, bodyBytes.Length);
                        reqStream.Flush();
                    }
                }
                else if (string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
                {
                    req.ContentLength = 0;
                }

                using (var httpResp = (HttpWebResponse)req.GetResponse())
                {
                    res.StatusCode = (int)httpResp.StatusCode;
                    res.Body = ReadStreamUtf8Bounded(httpResp.GetResponseStream(), MaxResponseBytes);
                    res.TransportOk = true;
                    return res;
                }
            }
            catch (WebException wex)
            {
                if (cancel.IsCancellationRequested)
                {
                    res.Cancelled = true;
                    res.ErrorText = "cancelled";
                    return res;
                }
                if (Interlocked.CompareExchange(ref timedOutFlag, 0, 0) != 0 ||
                    wex.Status == WebExceptionStatus.Timeout)
                {
                    res.TimedOut = true;
                    res.ErrorText = "timeout_" + effectiveTimeout.ToString(CultureInfo.InvariantCulture) + "ms";
                    return res;
                }

                var errResp = wex.Response as HttpWebResponse;
                if (errResp != null)
                {
                    try
                    {
                        res.StatusCode = (int)errResp.StatusCode;
                        res.RetryAfterSec = ParseRetryAfterSeconds(errResp.Headers);
                        res.Body = ReadStreamUtf8Bounded(errResp.GetResponseStream(), MaxErrorBodyBytes);
                        res.ErrorText = "http_" + res.StatusCode.ToString(CultureInfo.InvariantCulture);
                    }
                    catch
                    {
                        res.ErrorText = "http_error";
                    }
                    finally
                    {
                        try { errResp.Close(); } catch { }
                    }
                }
                else
                {
                    res.ErrorText = "web_err_" + wex.Status.ToString();
                }

                return res;
            }
            catch (Exception ex)
            {
                if (cancel.IsCancellationRequested)
                {
                    res.Cancelled = true;
                    res.ErrorText = "cancelled";
                }
                else
                {
                    res.ErrorText = SecurityPolicy.ScrubSecretsForLog(ex.Message);
                }
                return res;
            }
            finally
            {
                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;
                if (timeoutTimer != null)
                {
                    try { timeoutTimer.Dispose(); } catch { }
                }
                if (hasCtr)
                {
                    try { ctr.Dispose(); } catch { }
                }
            }
        }

        private static void ApplyServicePointTuning(ServicePoint sp)
        {
            if (sp == null) return;
            try
            {
                sp.ConnectionLimit = 16;
                sp.UseNagleAlgorithm = false;
                sp.Expect100Continue = false;
                sp.MaxIdleTime = ServicePointMaxIdleMs;
                sp.ConnectionLeaseTimeout = ServicePointLeaseTimeoutMs;
            }
            catch { }
        }

        private static string ReadStreamUtf8Bounded(Stream stream, int maxBytes)
        {
            if (stream == null) return string.Empty;
            using (stream)
            using (var ms = new MemoryStream(4096))
            {
                byte[] buf = new byte[8192];
                int total = 0;
                while (total < maxBytes)
                {
                    int toRead = Math.Min(buf.Length, maxBytes - total);
                    int n = stream.Read(buf, 0, toRead);
                    if (n <= 0) break;
                    ms.Write(buf, 0, n);
                    total += n;
                }
                return Utf8NoBom.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            }
        }

        private static byte[] BuildOpenAiMultipartAudioBody(string boundary, byte[] wavBytes, string model)
        {
            using (var ms = new MemoryStream(wavBytes.Length + 512))
            {
                WriteAscii(ms, "--" + boundary + "\r\n");
                WriteAscii(ms, "Content-Disposition: form-data; name=\"file\"; filename=\"audio.wav\"\r\n");
                WriteAscii(ms, "Content-Type: audio/wav\r\n\r\n");
                ms.Write(wavBytes, 0, wavBytes.Length);
                WriteAscii(ms, "\r\n");

                WriteMultipartTextField(ms, boundary, "model", model);
                WriteMultipartTextField(ms, boundary, "language", "ru");
                WriteMultipartTextField(ms, boundary, "response_format", "json");

                WriteAscii(ms, "--" + boundary + "--\r\n");
                return ms.ToArray();
            }
        }

        private static void WriteMultipartTextField(MemoryStream ms, string boundary, string name, string value)
        {
            WriteAscii(ms, "--" + boundary + "\r\n");
            WriteAscii(ms, "Content-Disposition: form-data; name=\"" + name + "\"\r\n\r\n");
            byte[] valBytes = Utf8NoBom.GetBytes(value ?? string.Empty);
            ms.Write(valBytes, 0, valBytes.Length);
            WriteAscii(ms, "\r\n");
        }

        private static void WriteAscii(MemoryStream ms, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            ms.Write(bytes, 0, bytes.Length);
        }

        private static void HandleHttpFailureCooldown(ProviderKeyEntry entry, string model, HttpWireResult wire)
        {
            if (entry == null || string.IsNullOrEmpty(entry.Id) || wire == null || wire.Cancelled) return;

            if (wire.StatusCode == 429)
            {
                bool isDaily = IsDailyQuotaBody(wire.Body);
                int cooldownSec = isDaily
                    ? 1800
                    : Math.Max(62, wire.RetryAfterSec > 0 ? (wire.RetryAfterSec + 2) : 65);
                ProviderVault.MarkKeyModelCooldown(entry.Id, model, cooldownSec, isDaily ? "rpd_429" : "rpm_429");
            }
            else if (wire.StatusCode == 401 || wire.StatusCode == 403)
            {
                ProviderVault.MarkKeyModelCooldown(entry.Id, model, 300, "auth_" + wire.StatusCode.ToString(CultureInfo.InvariantCulture));
            }
            else if (wire.StatusCode == 503 || wire.StatusCode == 529)
            {
                int cooldownSec = Math.Max(30, wire.RetryAfterSec > 0 ? wire.RetryAfterSec : 45);
                ProviderVault.MarkKeyModelCooldown(entry.Id, model, cooldownSec, "http_" + wire.StatusCode.ToString(CultureInfo.InvariantCulture));
            }
        }

        private static bool IsDailyQuotaBody(string body)
        {
            if (string.IsNullOrEmpty(body)) return false;
            string lower = body.ToLowerInvariant();
            return lower.IndexOf("per_day", StringComparison.Ordinal) >= 0 ||
                   lower.IndexOf("perday", StringComparison.Ordinal) >= 0 ||
                   lower.IndexOf("rpd", StringComparison.Ordinal) >= 0 ||
                   lower.IndexOf("daily", StringComparison.Ordinal) >= 0 ||
                   lower.IndexOf("insufficient_quota", StringComparison.Ordinal) >= 0 ||
                   IsZeroQuotaLimitBody(body);
        }

        private static bool IsZeroQuotaLimitBody(string body)
        {
            if (string.IsNullOrEmpty(body)) return false;
            return body.IndexOf("\"quotaValue\":\"0\"", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   body.IndexOf("\"quotaValue\": \"0\"", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   body.IndexOf("limit: 0", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static int ParseRetryAfterSeconds(WebHeaderCollection headers)
        {
            if (headers == null) return 0;
            try
            {
                string raw = headers["Retry-After"];
                if (string.IsNullOrWhiteSpace(raw)) return 0;
                int sec;
                if (int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out sec) && sec > 0)
                {
                    return Math.Min(sec, 3600);
                }
                DateTime dt;
                if (DateTime.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out dt))
                {
                    double diff = (dt - DateTime.UtcNow).TotalSeconds;
                    if (diff > 0 && diff <= 3600)
                    {
                        return (int)Math.Ceiling(diff);
                    }
                }
            }
            catch { }
            return 0;
        }

        private static List<object> BuildOpenRouterModelsChain(string primaryModel, AiWorkload workload)
        {
            const int maxOpenRouterModels = 3;
            var chain = new List<object>(maxOpenRouterModels);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Action<string> addIfNew = delegate(string m)
            {
                if (chain.Count >= maxOpenRouterModels) return;
                if (!string.IsNullOrWhiteSpace(m) && seen.Add(m))
                {
                    chain.Add(m);
                }
            };

            addIfNew(primaryModel);
            if (workload == AiWorkload.VoiceFastAction)
            {
                addIfNew("google/gemini-3.5-flash-lite");
                addIfNew("openai/gpt-4.1-mini");
                addIfNew("anthropic/claude-haiku-4.5");
            }
            else if (workload == AiWorkload.TextSummary)
            {
                addIfNew("google/gemini-2.5-pro");
                addIfNew("deepseek/deepseek-chat-v3-0324");
                addIfNew("openai/gpt-4.1-mini");
            }
            else
            {
                addIfNew("anthropic/claude-sonnet-4.5");
                addIfNew("openai/gpt-4.1");
                addIfNew("google/gemini-2.5-pro");
            }
            return chain;
        }

        private static string ResolveEffectiveModelOverride(ProviderKeyEntry entry, UserSettings settings, AiWorkload workload)
        {
            if (entry != null && !string.IsNullOrWhiteSpace(entry.ModelOverride))
            {
                return entry.ModelOverride.Trim();
            }
            if (settings == null || entry == null)
            {
                return string.Empty;
            }

            string preferred = workload == AiWorkload.VoiceFastAction
                ? settings.PreferredFastModel
                : settings.PreferredSmartModel;
            if (!string.IsNullOrWhiteSpace(preferred) &&
                IsModelCompatibleWithProvider(preferred.Trim(), entry.Provider))
            {
                return preferred.Trim();
            }

            return string.Empty;
        }

        private static bool IsModelCompatibleWithProvider(string model, string provider)
        {
            if (string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(provider)) return false;
            string m = model.ToLowerInvariant();
            string p = provider.Trim().ToLowerInvariant();

            if (p == ProviderVault.ProviderOpenRouter || p == ProviderVault.ProviderCustom) return true;
            if (p == ProviderVault.ProviderGemini) return m.StartsWith("gemini", StringComparison.Ordinal);
            if (p == ProviderVault.ProviderAnthropic) return m.StartsWith("claude", StringComparison.Ordinal);
            if (p == CliBridgeProvider.BridgeClaude)
            {
                return m.StartsWith("claude-", StringComparison.Ordinal) ||
                       m == "sonnet" || m == "haiku" || m == "opus";
            }
            if (p == ProviderVault.ProviderOpenAi || p == CliBridgeProvider.BridgeCodex)
            {
                return m.StartsWith("gpt-", StringComparison.Ordinal) ||
                       m.StartsWith("o1", StringComparison.Ordinal) ||
                       m.StartsWith("o3", StringComparison.Ordinal) ||
                       m.StartsWith("o4", StringComparison.Ordinal);
            }
            return false;
        }

        private static bool IsOpenAiReasoningResponsesModel(string model)
        {
            if (string.IsNullOrEmpty(model)) return false;
            string m = model.Trim().ToLowerInvariant();
            return m.StartsWith("gpt-5", StringComparison.Ordinal) ||
                   m.StartsWith("o3", StringComparison.Ordinal) ||
                   m.StartsWith("o4-", StringComparison.Ordinal);
        }

        private static bool IsLikelyTextOnlyCustomEndpoint(string baseUrl, string model)
        {
            string urlLower = (baseUrl ?? string.Empty).ToLowerInvariant();
            string modelLower = (model ?? string.Empty).ToLowerInvariant();
            if (urlLower.IndexOf("deepseek.com", StringComparison.Ordinal) >= 0) return true;
            if (modelLower.StartsWith("deepseek-", StringComparison.Ordinal)) return true;
            return false;
        }

        private static bool IsApiProviderName(string strategy)
        {
            return strategy == ProviderVault.ProviderGemini ||
                   strategy == ProviderVault.ProviderOpenAi ||
                   strategy == ProviderVault.ProviderAnthropic ||
                   strategy == ProviderVault.ProviderOpenRouter ||
                   strategy == ProviderVault.ProviderCustom;
        }

        private static string NormalizeStrategy(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "auto";
            return raw.Trim().ToLowerInvariant();
        }

        private static string FormatBadgeForEntry(ProviderKeyEntry entry, bool isReserve)
        {
            if (entry == null) return "ИИ не настроен";
            string prov = (entry.Provider ?? string.Empty).Trim().ToLowerInvariant();

            if (prov == ProviderVault.ProviderGemini)
            {
                if (!string.IsNullOrWhiteSpace(entry.ModelOverride))
                {
                    string ov = entry.ModelOverride.Trim();
                    if (string.IsNullOrEmpty(entry.Id) || !ProviderVault.IsKeyModelOnCooldown(entry.Id, ov))
                    {
                        return FormatServedModelBadge(ProviderVault.ProviderGemini + ":" + ov, isReserve);
                    }
                }
                string effectiveModel = ResolveTopUncooledGeminiModel(entry);
                return FormatServedModelBadge(ProviderVault.ProviderGemini + ":" + effectiveModel, isReserve);
            }
            if (prov == ProviderVault.ProviderOpenAi)
            {
                string label = !string.IsNullOrWhiteSpace(entry.ModelOverride) && entry.ModelOverride.Length <= 16
                    ? ("OpenAI " + entry.ModelOverride.Trim())
                    : "OpenAI GPT-4.1";
                return isReserve ? (label + " (резерв)") : label;
            }
            if (prov == ProviderVault.ProviderAnthropic)
            {
                return isReserve ? "Claude Sonnet API (резерв)" : "Claude Sonnet";
            }
            if (prov == ProviderVault.ProviderOpenRouter)
            {
                return isReserve ? "OpenRouter (резерв)" : "OpenRouter";
            }
            if (prov == ProviderVault.ProviderCustom)
            {
                string label;
                if (entry.AllowLocalLoopback) label = "Локальный ИИ";
                else if (!string.IsNullOrEmpty(entry.BaseUrl) &&
                         entry.BaseUrl.IndexOf("deepseek", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    label = "DeepSeek";
                }
                else
                {
                    label = "Custom API";
                }
                return isReserve ? (label + " (резерв)") : label;
            }

            return isReserve ? "AI (резерв)" : "AI";
        }

        private static string BuildFriendlyProbeFailureRu(string providerLabel, HttpWireResult wire)
        {
            if (wire == null)
            {
                return "Не удалось выполнить проверку " + providerLabel + ".";
            }
            if (wire.Cancelled)
            {
                return "Проверка отменена.";
            }
            if (wire.TimedOut)
            {
                return "Сервер " + providerLabel + " не ответил вовремя. Проверьте интернет или прокси.";
            }
            if (wire.StatusCode == 401 || wire.StatusCode == 403)
            {
                return "Ключ " + providerLabel + " отклонён сервером (код " + wire.StatusCode.ToString(CultureInfo.InvariantCulture) + ").";
            }
            if (wire.StatusCode == 429)
            {
                return providerLabel + ": лимит запросов (429).";
            }
            if (wire.StatusCode > 0)
            {
                return providerLabel + " вернул ошибку сервера (код " + wire.StatusCode.ToString(CultureInfo.InvariantCulture) + ").";
            }
            return "Не удалось подключиться к " + providerLabel + ".";
        }

        private static string FormatWireError(string providerPrefix, HttpWireResult wire)
        {
            if (wire == null) return providerPrefix + "_unknown_error";
            if (wire.Cancelled) return "cancelled";
            if (wire.TimedOut) return providerPrefix + "_timeout";
            if (wire.StatusCode == 429 && IsDailyQuotaBody(wire.Body))
            {
                return "http_429_rpd_exhausted";
            }
            if (wire.StatusCode > 0)
            {
                string snippet = ExtractJsonErrorMessage(wire.Body);
                return providerPrefix + "_http_" + wire.StatusCode.ToString(CultureInfo.InvariantCulture) +
                    (string.IsNullOrEmpty(snippet) ? string.Empty : (": " + snippet));
            }
            return providerPrefix + "_" + (string.IsNullOrEmpty(wire.ErrorText) ? "transport_error" : wire.ErrorText);
        }

        private static string ExtractJsonErrorMessage(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return string.Empty;
            Dictionary<string, object> obj = SchemaTranslator.ParseJsonObject(body);
            if (obj != null)
            {
                var errObj = obj.ContainsKey("error") ? (obj["error"] as Dictionary<string, object>) : null;
                if (errObj != null)
                {
                    string msg = ReadString(errObj, "message");
                    if (!string.IsNullOrEmpty(msg))
                    {
                        return SecurityPolicy.ScrubSecretsForLog(TrimForLog(msg, 120));
                    }
                }
                string topMsg = ReadString(obj, "message");
                if (!string.IsNullOrEmpty(topMsg))
                {
                    return SecurityPolicy.ScrubSecretsForLog(TrimForLog(topMsg, 120));
                }
            }
            return SecurityPolicy.ScrubSecretsForLog(TrimForLog(body, 120));
        }

        private static string NormalizeBaseUrl(string customUrl, string defaultUrl)
        {
            string raw = string.IsNullOrWhiteSpace(customUrl) ? defaultUrl : customUrl.Trim();
            return raw.TrimEnd('/');
        }

        private static string StripChatCompletionsSuffix(string url)
        {
            if (string.IsNullOrEmpty(url)) return string.Empty;
            const string suffix = "/chat/completions";
            if (url.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return url.Substring(0, url.Length - suffix.Length);
            }
            return url;
        }

        private static string StripTrailingV1(string url)
        {
            if (string.IsNullOrEmpty(url)) return string.Empty;
            string s = StripChatCompletionsSuffix(url).TrimEnd('/');
            if (s.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            {
                return s.Substring(0, s.Length - 3);
            }
            return s;
        }

        private static bool TryBuildUri(string rawUrl, out Uri uri)
        {
            uri = null;
            if (string.IsNullOrWhiteSpace(rawUrl)) return false;
            return Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out uri) && uri != null;
        }

        private static string TrimForLog(string text, int maxLen)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            string single = text.Replace("\r", " ").Replace("\n", " ").Trim();
            if (single.Length <= maxLen) return single;
            return single.Substring(0, maxLen) + "...";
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
    }
}
