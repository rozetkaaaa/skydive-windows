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
            string normTier = (tier ?? string.Empty).Trim().ToLowerInvariant();

            if (normProvider == ProviderVault.ProviderGemini)
            {
                if (normTier == "paid")
                {
                    if (workload == AiWorkload.VoiceFastAction)
                    {
                        return "gemini-3.5-flash";
                    }
                    return "gemini-3.8-flash";
                }
                return "gemini-3.5-flash-lite";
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
                if (workload == AiWorkload.DeepVisionGround)
                {
                    return "gpt-5.1";
                }
                return "gpt-5-mini";
            }

            // Custom OpenAI-compatible default (e.g. DeepSeek / Ollama when ModelOverride not specified)
            return "deepseek-chat";
        }

        public static string GetActiveBrainBadgeText(UserSettings settings)
        {
            string strategy = NormalizeStrategy(settings != null ? settings.ActiveProviderStrategy : "auto");

            if (strategy == CliBridgeProvider.BridgeClaude)
            {
                string preferred = settings != null ? (settings.PreferredSmartModel ?? string.Empty).Trim() : string.Empty;
                if (!string.IsNullOrEmpty(preferred) && IsModelCompatibleWithProvider(preferred, CliBridgeProvider.BridgeClaude))
                {
                    return FormatClaudeCliBadge(preferred);
                }
                return "Claude Sonnet 5.6";
            }
            if (strategy == CliBridgeProvider.BridgeCodex)
            {
                return "Codex CLI";
            }

            string preferredProvider = strategy == "auto" ? string.Empty : strategy;
            List<ProviderKeyEntry> keys = ProviderVault.GetAllActiveHealthyKeysOrdered(preferredProvider, string.Empty);
            if (keys != null && keys.Count > 0)
            {
                return FormatBadgeForEntry(keys[0]);
            }

            bool claudeEnabled = settings == null || settings.EnableClaudeCliBridge;
            bool codexEnabled = settings == null || settings.EnableCodexCliBridge;

            if (claudeEnabled)
            {
                CliBridgeStatus claudeSt = CliBridgeProvider.GetCachedOrProbeStatus(CliBridgeProvider.BridgeClaude, false);
                if (claudeSt != null && claudeSt.Installed)
                {
                    return "Claude CLI";
                }
            }
            if (codexEnabled)
            {
                CliBridgeStatus codexSt = CliBridgeProvider.GetCachedOrProbeStatus(CliBridgeProvider.BridgeCodex, false);
                if (codexSt != null && codexSt.Installed)
                {
                    return "Codex CLI";
                }
            }

            return "ИИ не настроен";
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
            usedProviderAndModel = string.Empty;
            elapsedMs = 0;
            httpStatus = 0;
            errorDetail = string.Empty;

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
            if (strategy == CliBridgeProvider.BridgeClaude && claudeCliEnabled)
            {
                triedClaudeCli = true;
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
            else if (strategy == CliBridgeProvider.BridgeCodex && codexCliEnabled)
            {
                triedCodexCli = true;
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

            // 3. Automatic zero-API-key / quota-exhaustion failover to official local CLI subscription bridges
            if (!cancel.IsCancellationRequested && claudeCliEnabled && !triedClaudeCli)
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
                        return cliResp;
                    }
                    if (!string.IsNullOrEmpty(cliErr)) lastErr = cliErr;
                }
            }

            if (!cancel.IsCancellationRequested && codexCliEnabled && !triedCodexCli)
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
                        return cliResp;
                    }
                    if (!string.IsNullOrEmpty(cliErr)) lastErr = cliErr;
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
                result.Ok = st.Installed && st.LoggedIn;
                result.Tier = st.LoggedIn ? "subscription" : "unknown";
                result.Model = SelectSmartModelForProvider(prov, "subscription", AiWorkload.DeepVisionGround, entry.ModelOverride);
                result.LatencyMs = cliSw.ElapsedMilliseconds;
                result.MessageRu = st.SummaryRu;
                return result;
            }

            if (prov == CliBridgeProvider.BridgeCodex)
            {
                var cliSw = Stopwatch.StartNew();
                CliBridgeStatus st = CliBridgeProvider.ProbeCodexCli();
                cliSw.Stop();
                result.Ok = st.Installed && st.LoggedIn;
                result.Tier = st.LoggedIn ? "subscription" : "unknown";
                result.Model = SelectSmartModelForProvider(prov, "subscription", AiWorkload.DeepVisionGround, entry.ModelOverride);
                result.LatencyMs = cliSw.ElapsedMilliseconds;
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
                thinkCfg["thinkingLevel"] = workload == AiWorkload.DeepVisionGround ? "HIGH" : "LOW";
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

        private static string ResolveEffectiveCliModelOverride(string bridgeName, UserSettings settings, AiWorkload workload)
        {
            if (settings == null || string.IsNullOrWhiteSpace(bridgeName)) return string.Empty;
            string preferred = workload == AiWorkload.VoiceFastAction
                ? settings.PreferredFastModel
                : settings.PreferredSmartModel;
            if (string.IsNullOrWhiteSpace(preferred))
            {
                preferred = settings.PreferredSmartModel;
            }
            if (!string.IsNullOrWhiteSpace(preferred) &&
                IsModelCompatibleWithProvider(preferred.Trim(), bridgeName))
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
                req.UserAgent = "Skydive/11.0";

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

        private static string FormatBadgeForEntry(ProviderKeyEntry entry)
        {
            if (entry == null) return "ИИ не настроен";
            string prov = (entry.Provider ?? string.Empty).Trim().ToLowerInvariant();
            string tier = (entry.DetectedTier ?? string.Empty).Trim().ToLowerInvariant();

            if (prov == ProviderVault.ProviderGemini)
            {
                if (tier == "paid") return "Gemini Paid";
                if (tier == "free") return "Gemini Free";
                return "Gemini";
            }
            if (prov == ProviderVault.ProviderOpenAi)
            {
                return !string.IsNullOrWhiteSpace(entry.ModelOverride) && entry.ModelOverride.Length <= 16
                    ? ("OpenAI " + entry.ModelOverride.Trim())
                    : "OpenAI GPT-4.1";
            }
            if (prov == ProviderVault.ProviderAnthropic)
            {
                return "Claude Sonnet";
            }
            if (prov == ProviderVault.ProviderOpenRouter)
            {
                return "OpenRouter";
            }
            if (prov == ProviderVault.ProviderCustom)
            {
                if (entry.AllowLocalLoopback) return "Локальный ИИ";
                if (!string.IsNullOrEmpty(entry.BaseUrl) &&
                    entry.BaseUrl.IndexOf("deepseek", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return "DeepSeek";
                }
                return "Custom API";
            }

            return "AI";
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
