using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace DeskDiveTray
{
    // Skydive v10 WebSocket BidiGenerateContent multimodal tool-calling brain:
    // - Targets gemini-3.8-live -> gemini-live-1 -> gemini-3.1-flash-live-preview -> gemini-4-live
    // - Strictly validates endpoint via SecurityPolicy.IsAllowedGeminiWsHost(Uri)
    // - Warm persistent task session: setup once (systemInstruction + tools + responseModalities=["AUDIO"] + outputAudioTranscription={}),
    //   Turn 1 sends clientContent (image + text), Turn 2+ sends per-frame realtimeInput.video + toolResponse (with steering/context)
    // - Non-destructive post-toolCall drain + Turn 2+ stale empty turnComplete skip + strict turn continuity verification
    // - Returns exact REST-compatible Dictionary<string, object> (candidates[0].content.parts with functionCall/text) or null on error/timeout
    internal sealed class LiveMultimodalBrain : IDisposable
    {
        public static readonly string[] LiveBrainModels = new string[]
        {
            "gemini-3.8-live",
            "gemini-live-1",
            "gemini-3.1-flash-live-preview",
            "gemini-4-live"
        };

        private const string WsEndpointBase =
            "wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent";

        private const int MaxJsonLengthBytes = 50 * 1024 * 1024;
        private const int MaxWsMessageBytes = 4 * 1024 * 1024;
        private const int DefaultTurnTimeoutMs = 5500;
        private const int MinRemainingBudgetForNextModelMs = 1400;
        private const int MaxConnectBudgetMs = 2400;
        private const int MaxSetupBudgetMs = 1800;
        private const int PostToolCallDrainMs = 40;
        private const int StaleTurnCompleteSkipWindowMs = 80;
        private const int MaxStaleTurnCompleteSkips = 2;
        private const ulong ModelUnavailableCooldownMs = 600000UL;
        private const ulong ModelTransientCooldownMs = 45000UL;
        private const double DefaultLiveTemperature = 0.35;

        private static readonly Regex HttpStatusCodeRegex = new Regex(
            @"(?:\(|status\s+code\s*'|\bHTTP\s+)(400|401|403|404|429)(?:\)|'|\b)",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private sealed class LiveKeyCandidate
        {
            public readonly string EntryId;
            public readonly string ApiKey;

            public LiveKeyCandidate(string entryId, string apiKey)
            {
                EntryId = entryId;
                ApiKey = apiKey;
            }
        }

        private readonly object _turnLock = new object();
        private readonly object _wsSwapLock = new object();
        private readonly object _cooldownLock = new object();
        private readonly Dictionary<string, ulong> _modelCooldownUntilMs =
            new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _authFailedKeys =
            new HashSet<string>(StringComparer.Ordinal);
        private readonly Queue<string> _prefetchedFrames = new Queue<string>();

        private ClientWebSocket _ws;
        private CancellationTokenSource _sessionCts;
        private Task<WebSocketReceiveResult> _inflightReceiveTask;
        private byte[] _inflightReceiveBuffer;
        private string _activeModel;
        private string _activeKeyId;
        private string _activeApiKey;
        private string _sessionFingerprint;
        private int _syncedTurnCount;
        private int _warmTurnSteps;
        private bool _goAwayReceived;
        private List<string> _pendingToolCallIds = new List<string>();
        private List<string> _pendingToolCallNames = new List<string>();
        private volatile bool _disposed;

        public string ActiveModel
        {
            get
            {
                lock (_wsSwapLock)
                {
                    return _activeModel ?? string.Empty;
                }
            }
        }

        public bool HasWarmSession
        {
            get
            {
                lock (_wsSwapLock)
                {
                    return _ws != null && _ws.State == WebSocketState.Open && !_goAwayReceived;
                }
            }
        }

        public Dictionary<string, object> TryGenerateTurn(
            string apiKey,
            string systemPrompt,
            List<object> contents,
            List<object> tools,
            int timeoutMs,
            CancellationToken cancel,
            out string usedModel,
            out long elapsedMs,
            out string errorDetail)
        {
            usedModel = null;
            elapsedMs = 0;
            errorDetail = string.Empty;

            var totalSw = Stopwatch.StartNew();

            if (_disposed)
            {
                totalSw.Stop();
                elapsedMs = totalSw.ElapsedMilliseconds;
                errorDetail = "live_ws_disposed";
                return null;
            }

            if (cancel.IsCancellationRequested)
            {
                totalSw.Stop();
                elapsedMs = totalSw.ElapsedMilliseconds;
                errorDetail = "cancelled";
                return null;
            }

            if (!string.IsNullOrEmpty(apiKey))
            {
                SecurityPolicy.RegisterRuntimeSecret(apiKey);
            }

            if (contents == null || contents.Count == 0)
            {
                totalSw.Stop();
                elapsedMs = totalSw.ElapsedMilliseconds;
                errorDetail = "empty_contents";
                return null;
            }

            int budgetMs = timeoutMs > 0 ? timeoutMs : DefaultTurnTimeoutMs;
            string fingerprint = ComputeSetupFingerprint(systemPrompt, tools);

            lock (_turnLock)
            {
                if (_disposed || cancel.IsCancellationRequested)
                {
                    totalSw.Stop();
                    elapsedMs = totalSw.ElapsedMilliseconds;
                    errorDetail = cancel.IsCancellationRequested ? "cancelled" : "live_ws_disposed";
                    return null;
                }

                // 1. Attempt fast warm persistent session continuation on Steps 2..6+ (strict continuity verified)
                bool isFreshTask = !HasAnyModelTurn(contents);
                if (!isFreshTask)
                {
                    if (_ws != null &&
                        _ws.State == WebSocketState.Open &&
                        !_goAwayReceived &&
                        string.Equals(_sessionFingerprint, fingerprint, StringComparison.Ordinal) &&
                        VerifyWarmSessionContinuityLocked(contents))
                    {
                        string warmModel = _activeModel;
                        string warmKeyId = _activeKeyId;
                        string warmKey = !string.IsNullOrEmpty(_activeApiKey) ? _activeApiKey : apiKey;
                        string warmErr;
                        bool warmAuthErr;
                        bool warmRateLimitErr;
                        bool warmNormalClose;
                        Dictionary<string, object> warmResult = TryContinueWarmSessionLocked(
                            contents,
                            budgetMs,
                            totalSw,
                            cancel,
                            warmKey,
                            out warmErr,
                            out warmAuthErr,
                            out warmRateLimitErr,
                            out warmNormalClose);

                        totalSw.Stop();
                        elapsedMs = totalSw.ElapsedMilliseconds;

                        if (warmResult != null)
                        {
                            _warmTurnSteps++;
                            usedModel = warmModel;
                            errorDetail = string.Empty;
                            return warmResult;
                        }

                        bool hadGoAway = _goAwayReceived;
                        CloseSessionLocked();
                        if (!cancel.IsCancellationRequested && !string.IsNullOrEmpty(warmModel))
                        {
                            if (warmRateLimitErr)
                            {
                                int coolSec = LooksLikeDailyQuotaError(warmErr) ? 1800 : 90;
                                if (!string.IsNullOrEmpty(warmKeyId))
                                {
                                    MarkVaultKeyCooldownSafe(warmKeyId, warmModel, coolSec, "live_ws_warm_429");
                                }
                                if (ResolveCandidateKeysForModel(apiKey, warmModel).Count == 0)
                                {
                                    RecordModelCooldown(warmModel, ModelTransientCooldownMs);
                                }
                            }
                            else if (warmAuthErr)
                            {
                                RecordAuthFailureForKey(warmKey);
                                if (!string.IsNullOrEmpty(warmKeyId))
                                {
                                    MarkVaultKeyCooldownSafe(warmKeyId, warmModel, 3600, "live_ws_warm_403");
                                }
                            }
                            else if (!warmNormalClose && !hadGoAway)
                            {
                                RecordModelCooldown(warmModel, ModelTransientCooldownMs);
                            }
                        }
                        errorDetail = string.IsNullOrEmpty(warmErr)
                            ? "live_ws_warm_failed"
                            : SanitizeError(warmErr, warmKey);
                        return null;
                    }

                    // Mid-task without a strictly aligned warm WS session -> reset & immediately yield to REST
                    bool closedForGoAway = _goAwayReceived;
                    CloseSessionLocked();
                    totalSw.Stop();
                    elapsedMs = totalSw.ElapsedMilliseconds;
                    errorDetail = closedForGoAway ? "live_ws_goaway_yield" : "live_ws_state_desync";
                    return null;
                }

                // 2. Fresh Turn 1: close any prior task session and try eligible live models with multi-key rotation
                CloseSessionLocked();

                bool sawAnyCandidateKey = false;
                string lastErr = "live_ws_all_models_cooled";
                for (int i = 0; i < LiveBrainModels.Length; i++)
                {
                    if (_disposed || cancel.IsCancellationRequested)
                    {
                        lastErr = cancel.IsCancellationRequested ? "cancelled" : "live_ws_disposed";
                        break;
                    }

                    string model = LiveBrainModels[i];
                    if (IsModelCooledDown(model))
                    {
                        continue;
                    }

                    List<LiveKeyCandidate> candidates = ResolveCandidateKeysForModel(apiKey, model);
                    if (candidates.Count == 0)
                    {
                        continue;
                    }
                    sawAnyCandidateKey = true;

                    bool anyNonKeyFailure = false;
                    bool modelExhaustedAllKeys = true;

                    for (int k = 0; k < candidates.Count; k++)
                    {
                        if (_disposed || cancel.IsCancellationRequested)
                        {
                            lastErr = cancel.IsCancellationRequested ? "cancelled" : "live_ws_disposed";
                            modelExhaustedAllKeys = false;
                            break;
                        }

                        int remainingMs = budgetMs - (int)totalSw.ElapsedMilliseconds;
                        if (remainingMs < MinRemainingBudgetForNextModelMs)
                        {
                            lastErr = "live_ws_budget_exhausted";
                            modelExhaustedAllKeys = false;
                            break;
                        }

                        LiveKeyCandidate cand = candidates[k];
                        Uri wsUri;
                        try
                        {
                            wsUri = new Uri(WsEndpointBase + "?key=" + Uri.EscapeDataString(cand.ApiKey));
                        }
                        catch
                        {
                            lastErr = "invalid_ws_uri";
                            continue;
                        }

                        if (!SecurityPolicy.IsAllowedGeminiWsHost(wsUri))
                        {
                            lastErr = "ws_host_blocked";
                            TrayLogger.Log("LIVE_WS_BLOCKED reason=host_guard");
                            modelExhaustedAllKeys = false;
                            break;
                        }

                        string attemptErr;
                        bool modelRejectedPermanently;
                        bool authError;
                        bool rateLimitError;
                        Dictionary<string, object> turnResult = TryFreshSessionAndTurn1Locked(
                            wsUri,
                            cand.ApiKey,
                            cand.EntryId,
                            model,
                            systemPrompt,
                            contents,
                            tools,
                            fingerprint,
                            budgetMs,
                            totalSw,
                            cancel,
                            out attemptErr,
                            out modelRejectedPermanently,
                            out authError,
                            out rateLimitError);

                        if (turnResult != null)
                        {
                            totalSw.Stop();
                            _warmTurnSteps = 1;
                            usedModel = model;
                            elapsedMs = totalSw.ElapsedMilliseconds;
                            errorDetail = string.Empty;
                            return turnResult;
                        }

                        CloseSessionLocked();
                        lastErr = string.IsNullOrEmpty(attemptErr) ? "live_ws_turn_failed" : SanitizeError(attemptErr, cand.ApiKey);

                        if (cancel.IsCancellationRequested)
                        {
                            modelExhaustedAllKeys = false;
                            break;
                        }

                        if (rateLimitError)
                        {
                            int coolSec = LooksLikeDailyQuotaError(attemptErr) ? 1800 : 90;
                            if (!string.IsNullOrEmpty(cand.EntryId))
                            {
                                MarkVaultKeyCooldownSafe(cand.EntryId, model, coolSec, "live_ws_429");
                            }
                            TrayLogger.Log(string.Format(
                                CultureInfo.InvariantCulture,
                                "LIVE_WS_KEY_ROTATE model={0} key_id={1} reason=429 cooldown_sec={2} ms={3}",
                                model,
                                string.IsNullOrEmpty(cand.EntryId) ? "legacy" : cand.EntryId,
                                coolSec,
                                totalSw.ElapsedMilliseconds));
                            continue;
                        }

                        if (authError)
                        {
                            RecordAuthFailureForKey(cand.ApiKey);
                            if (!string.IsNullOrEmpty(cand.EntryId))
                            {
                                MarkVaultKeyCooldownSafe(cand.EntryId, model, 3600, "live_ws_auth_403");
                            }
                            TrayLogger.Log(string.Format(
                                CultureInfo.InvariantCulture,
                                "LIVE_WS_AUTH_DISABLED model={0} key_id={1} ms={2} err={3}",
                                model,
                                string.IsNullOrEmpty(cand.EntryId) ? "legacy" : cand.EntryId,
                                totalSw.ElapsedMilliseconds,
                                SanitizeError(lastErr, cand.ApiKey)));
                            continue;
                        }

                        anyNonKeyFailure = true;
                        modelExhaustedAllKeys = false;
                        ulong cooldownMs = modelRejectedPermanently ? ModelUnavailableCooldownMs : ModelTransientCooldownMs;
                        RecordModelCooldown(model, cooldownMs);

                        TrayLogger.Log(string.Format(
                            CultureInfo.InvariantCulture,
                            "LIVE_WS_MODEL_FAIL model={0} perm={1} ms={2} err={3}",
                            model,
                            modelRejectedPermanently ? 1 : 0,
                            totalSw.ElapsedMilliseconds,
                            SanitizeError(lastErr, cand.ApiKey)));
                        break;
                    }

                    if (!anyNonKeyFailure && modelExhaustedAllKeys && !cancel.IsCancellationRequested)
                    {
                        RecordModelCooldown(model, ModelTransientCooldownMs);
                    }
                }

                if (!sawAnyCandidateKey && string.IsNullOrEmpty(apiKey))
                {
                    lastErr = "missing_api_key";
                }
                else if (!sawAnyCandidateKey)
                {
                    lastErr = "live_ws_no_healthy_keys";
                }

                totalSw.Stop();
                elapsedMs = totalSw.ElapsedMilliseconds;
                errorDetail = SanitizeError(lastErr, apiKey);
                return null;
            }
        }

        public void ResetSession()
        {
            AbortActiveWebSocketImmediate();
            lock (_turnLock)
            {
                CloseSessionLocked();
            }
        }

        public void Dispose()
        {
            _disposed = true;
            AbortActiveWebSocketImmediate();
            lock (_turnLock)
            {
                CloseSessionLocked();
            }
        }

        // Deterministic BidiGenerateContent setup payload builder (also verified by --test-v10-gates)
        public static string BuildSetupPayload(string model, string systemPrompt, List<object> tools)
        {
            string normalizedModel = string.IsNullOrWhiteSpace(model) ? LiveBrainModels[0] : model.Trim();
            if (!normalizedModel.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
            {
                normalizedModel = "models/" + normalizedModel;
            }

            var genConfig = new Dictionary<string, object>();
            genConfig["responseModalities"] = new string[] { "AUDIO" };
            genConfig["temperature"] = DefaultLiveTemperature;

            var setup = new Dictionary<string, object>();
            setup["model"] = normalizedModel;
            setup["generationConfig"] = genConfig;
            setup["outputAudioTranscription"] = new Dictionary<string, object>();

            if (!string.IsNullOrWhiteSpace(systemPrompt))
            {
                var sysPart = new Dictionary<string, object>();
                sysPart["text"] = systemPrompt;
                var sysParts = new List<object>();
                sysParts.Add(sysPart);
                var sysInstr = new Dictionary<string, object>();
                sysInstr["parts"] = sysParts;
                setup["systemInstruction"] = sysInstr;
            }

            if (tools != null && tools.Count > 0)
            {
                setup["tools"] = tools;
            }

            var root = new Dictionary<string, object>();
            root["setup"] = setup;

            return CreateSerializer().Serialize(root);
        }

        // Deterministic per-frame realtimeInput.video payload builder (modern Live WS video schema)
        internal static string BuildRealtimeVideoFrameJson(string mimeType, string base64Data)
        {
            if (string.IsNullOrEmpty(mimeType) || string.IsNullOrEmpty(base64Data))
            {
                return string.Empty;
            }

            var video = new Dictionary<string, object>();
            video["mimeType"] = mimeType;
            video["data"] = base64Data;

            var rtInput = new Dictionary<string, object>();
            rtInput["video"] = video;

            var envelope = new Dictionary<string, object>();
            envelope["realtimeInput"] = rtInput;

            return CreateSerializer().Serialize(envelope);
        }

        // Deterministic check for Turn 2+ stale trailing Turn 1 empty turnComplete frames
        internal static bool ShouldSkipStaleEmptyTurnComplete(
            bool isTurn2Plus,
            long elapsedSinceSendMs,
            bool hasToolCalls,
            bool hasText,
            bool gotTurnComplete)
        {
            return isTurn2Plus &&
                   gotTurnComplete &&
                   !hasToolCalls &&
                   !hasText &&
                   elapsedSinceSendMs >= 0 &&
                   elapsedSinceSendMs < StaleTurnCompleteSkipWindowMs;
        }

        // Deterministic converter from Gemini Live BidiGenerateContent server JSON frame
        // into the exact REST-compatible candidates[0].content.parts dictionary expected by SkydiveEngine.
        public static Dictionary<string, object> ConvertLiveToolCallToRestCandidate(
            string liveServerJson,
            out bool gotToolCall,
            out bool gotTurnComplete,
            out string outputTranscript)
        {
            gotToolCall = false;
            gotTurnComplete = false;
            outputTranscript = string.Empty;

            if (string.IsNullOrWhiteSpace(liveServerJson))
            {
                return null;
            }

            Dictionary<string, object> root = null;
            try
            {
                root = CreateSerializer().DeserializeObject(liveServerJson) as Dictionary<string, object>;
            }
            catch
            {
                return null;
            }

            if (root == null)
            {
                return null;
            }

            var parts = new List<object>();

            // 1. Top-level toolCall.functionCalls (standard BidiGenerateContent tool invocation)
            Dictionary<string, object> toolCallObj = GetDict(root, "toolCall");
            if (toolCallObj == null)
            {
                toolCallObj = GetDict(root, "tool_call");
            }
            if (toolCallObj != null)
            {
                IList fnCalls = GetList(toolCallObj, "functionCalls");
                if (fnCalls == null)
                {
                    fnCalls = GetList(toolCallObj, "function_calls");
                }
                if (fnCalls != null)
                {
                    for (int i = 0; i < fnCalls.Count; i++)
                    {
                        var fcRaw = fnCalls[i] as Dictionary<string, object>;
                        Dictionary<string, object> normalizedFc = NormalizeFunctionCallDict(fcRaw);
                        if (normalizedFc != null)
                        {
                            var part = new Dictionary<string, object>();
                            part["functionCall"] = normalizedFc;
                            parts.Add(part);
                            gotToolCall = true;
                        }
                    }
                }
            }

            // 2. serverContent (outputTranscription, modelTurn parts, turnComplete)
            Dictionary<string, object> serverContent = GetDict(root, "serverContent");
            if (serverContent == null)
            {
                serverContent = GetDict(root, "server_content");
            }
            if (serverContent != null)
            {
                if (GetBool(serverContent, "turnComplete") || GetBool(serverContent, "turn_complete"))
                {
                    gotTurnComplete = true;
                }

                // Extract outputTranscription.text (never play raw audio!)
                string tx = ExtractTranscriptionText(serverContent, "outputTranscription");
                if (string.IsNullOrEmpty(tx))
                {
                    tx = ExtractTranscriptionText(serverContent, "output_transcription");
                }
                if (!string.IsNullOrEmpty(tx))
                {
                    outputTranscript = tx;
                }

                // Extract modelTurn.parts (skip thought parts and raw inlineData audio blobs)
                Dictionary<string, object> modelTurn = GetDict(serverContent, "modelTurn");
                if (modelTurn == null)
                {
                    modelTurn = GetDict(serverContent, "model_turn");
                }
                if (modelTurn != null)
                {
                    IList mtParts = GetList(modelTurn, "parts");
                    if (mtParts != null)
                    {
                        for (int i = 0; i < mtParts.Count; i++)
                        {
                            var pDict = mtParts[i] as Dictionary<string, object>;
                            if (pDict == null) continue;
                            if (GetBool(pDict, "thought")) continue;

                            Dictionary<string, object> inlineFc = GetDict(pDict, "functionCall");
                            if (inlineFc == null)
                            {
                                inlineFc = GetDict(pDict, "function_call");
                            }
                            if (inlineFc != null)
                            {
                                Dictionary<string, object> normalizedFc = NormalizeFunctionCallDict(inlineFc);
                                if (normalizedFc != null)
                                {
                                    var part = new Dictionary<string, object>();
                                    part["functionCall"] = normalizedFc;
                                    parts.Add(part);
                                    gotToolCall = true;
                                }
                                continue;
                            }

                            string textPiece = GetString(pDict, "text");
                            if (!string.IsNullOrEmpty(textPiece))
                            {
                                var textPart = new Dictionary<string, object>();
                                textPart["text"] = textPiece;
                                parts.Add(textPart);
                            }
                        }
                    }
                }
            }

            if (!gotToolCall && parts.Count == 0 && !string.IsNullOrEmpty(outputTranscript))
            {
                var txPart = new Dictionary<string, object>();
                txPart["text"] = outputTranscript;
                parts.Add(txPart);
            }

            if (parts.Count == 0)
            {
                return null;
            }

            return BuildRestCandidateEnvelope(parts);
        }

        private Dictionary<string, object> TryFreshSessionAndTurn1Locked(
            Uri wsUri,
            string apiKey,
            string keyEntryId,
            string model,
            string systemPrompt,
            List<object> contents,
            List<object> tools,
            string fingerprint,
            int totalBudgetMs,
            Stopwatch totalSw,
            CancellationToken cancel,
            out string errorDetail,
            out bool modelRejectedPermanently,
            out bool isAuthError,
            out bool isRateLimitError)
        {
            errorDetail = string.Empty;
            modelRejectedPermanently = false;
            isAuthError = false;
            isRateLimitError = false;

            ClientWebSocket ws = null;
            try
            {
                ws = new ClientWebSocket();
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);

                int connectBudget = Math.Min(MaxConnectBudgetMs, totalBudgetMs - (int)totalSw.ElapsedMilliseconds);
                if (connectBudget < 400)
                {
                    errorDetail = "connect_budget_exhausted";
                    DisposeWebSocketQuietly(ws);
                    return null;
                }

                string connectErr;
                int connectHttpStatus;
                bool connectAuthError;
                if (!ConnectWithTimeout(ws, wsUri, connectBudget, cancel, out connectErr, out connectHttpStatus, out connectAuthError))
                {
                    errorDetail = connectErr;
                    isAuthError = connectAuthError;
                    isRateLimitError = (connectHttpStatus == 429 || LooksLikeRateLimitError(connectErr));
                    if (connectAuthError ||
                        connectHttpStatus == 404 ||
                        connectHttpStatus == 400 ||
                        LooksLikePermanentModelOrEndpointError(connectErr))
                    {
                        modelRejectedPermanently = true;
                    }
                    DisposeWebSocketQuietly(ws);
                    return null;
                }

                SetActiveWebSocket(ws, model, keyEntryId, apiKey, fingerprint);

                // Send setup payload
                string setupJson = BuildSetupPayload(model, systemPrompt, tools);
                int setupBudget = Math.Min(MaxSetupBudgetMs, totalBudgetMs - (int)totalSw.ElapsedMilliseconds);
                if (setupBudget < 350)
                {
                    errorDetail = "setup_budget_exhausted";
                    return null;
                }

                string sendErr;
                if (!SendTextFrame(ws, setupJson, setupBudget, cancel, out sendErr))
                {
                    errorDetail = sendErr;
                    return null;
                }

                // Wait for setupComplete
                bool setupOk = WaitForSetupCompleteLocked(
                    ws,
                    totalBudgetMs,
                    totalSw,
                    cancel,
                    out errorDetail,
                    out modelRejectedPermanently,
                    out isAuthError,
                    out isRateLimitError);
                if (!setupOk)
                {
                    return null;
                }

                // Build & send Turn 1 clientContent
                string turn1Json = BuildClientContentTurnJson(contents[contents.Count - 1] as Dictionary<string, object>);
                if (string.IsNullOrEmpty(turn1Json))
                {
                    errorDetail = "empty_turn1_payload";
                    return null;
                }

                int sendTurnBudget = totalBudgetMs - (int)totalSw.ElapsedMilliseconds;
                if (sendTurnBudget < 400)
                {
                    errorDetail = "turn1_budget_exhausted";
                    return null;
                }

                TrayLogger.IncrementApiCalls();
                var turnSendSw = Stopwatch.StartNew();
                if (!SendTextFrame(ws, turn1Json, sendTurnBudget, cancel, out sendErr))
                {
                    errorDetail = sendErr;
                    return null;
                }

                bool ignoredNormalClose;
                Dictionary<string, object> candidate = ReceiveTurnCandidateLocked(
                    ws,
                    totalBudgetMs,
                    totalSw,
                    false,
                    turnSendSw,
                    cancel,
                    out errorDetail,
                    out modelRejectedPermanently,
                    out isAuthError,
                    out isRateLimitError,
                    out ignoredNormalClose);

                if (candidate != null)
                {
                    _syncedTurnCount = contents.Count;
                }

                return candidate;
            }
            catch (Exception ex)
            {
                int statusCode;
                bool authErr;
                string detail = ExtractWebSocketExceptionDetail(ex, out statusCode, out authErr);
                errorDetail = SanitizeError(detail, apiKey);
                isAuthError = authErr;
                isRateLimitError = (statusCode == 429 || LooksLikeRateLimitError(detail));
                if (authErr || statusCode == 404 || statusCode == 400 || LooksLikePermanentModelOrEndpointError(errorDetail))
                {
                    modelRejectedPermanently = true;
                }
                return null;
            }
        }

        private Dictionary<string, object> TryContinueWarmSessionLocked(
            List<object> contents,
            int totalBudgetMs,
            Stopwatch totalSw,
            CancellationToken cancel,
            string apiKey,
            out string errorDetail,
            out bool isAuthError,
            out bool isRateLimitError,
            out bool closedNormally)
        {
            errorDetail = string.Empty;
            isAuthError = false;
            isRateLimitError = false;
            closedNormally = false;

            ClientWebSocket ws = _ws;
            if (ws == null || ws.State != WebSocketState.Open)
            {
                errorDetail = "ws_not_open";
                return null;
            }

            var latestTurn = contents[contents.Count - 1] as Dictionary<string, object>;
            if (latestTurn == null)
            {
                errorDetail = "invalid_latest_turn";
                return null;
            }

            IList rawParts = GetList(latestTurn, "parts");
            if (rawParts == null || rawParts.Count == 0)
            {
                errorDetail = "empty_latest_parts";
                return null;
            }

            var funcResponses = new List<Dictionary<string, object>>();
            var videoFrames = new List<KeyValuePair<string, string>>();
            var textUpdates = new List<string>();

            for (int i = 0; i < rawParts.Count; i++)
            {
                var pd = rawParts[i] as Dictionary<string, object>;
                if (pd == null) continue;

                Dictionary<string, object> fr = GetDict(pd, "functionResponse");
                if (fr != null)
                {
                    funcResponses.Add(CloneFunctionResponse(fr));
                    continue;
                }

                Dictionary<string, object> inlineData = GetDict(pd, "inlineData");
                if (inlineData != null)
                {
                    string mime = GetString(inlineData, "mimeType");
                    string data = GetString(inlineData, "data");
                    if (!string.IsNullOrEmpty(mime) && !string.IsNullOrEmpty(data))
                    {
                        videoFrames.Add(new KeyValuePair<string, string>(mime, data));
                    }
                    continue;
                }

                string txt = GetString(pd, "text");
                if (!string.IsNullOrWhiteSpace(txt))
                {
                    textUpdates.Add(txt.Trim());
                }
            }

            string sendErr = string.Empty;
            int remMs = totalBudgetMs - (int)totalSw.ElapsedMilliseconds;
            if (remMs < 400)
            {
                errorDetail = "warm_budget_exhausted";
                return null;
            }

            Stopwatch turnSendSw;
            if (funcResponses.Count > 0)
            {
                // Ensure every functionResponse has the matching Live WS call id
                AttachPendingToolCallIds(funcResponses);

                // Send ALL fresh screenshot frames individually via modern realtimeInput.video
                for (int i = 0; i < videoFrames.Count; i++)
                {
                    string videoJson = BuildRealtimeVideoFrameJson(videoFrames[i].Key, videoFrames[i].Value);
                    if (string.IsNullOrEmpty(videoJson)) continue;

                    remMs = totalBudgetMs - (int)totalSw.ElapsedMilliseconds;
                    if (remMs < 350)
                    {
                        errorDetail = "warm_video_budget";
                        return null;
                    }
                    if (!SendTextFrame(ws, videoJson, remMs, cancel, out sendErr))
                    {
                        errorDetail = "warm_video_send: " + SanitizeError(sendErr, apiKey);
                        return null;
                    }
                }

                // Embed fresh screen context & live steering directly in the last functionResponse payload
                if (textUpdates.Count > 0)
                {
                    string combinedUpdate = string.Join("\n", textUpdates.ToArray());
                    Dictionary<string, object> lastFr = funcResponses[funcResponses.Count - 1];
                    Dictionary<string, object> respDict = GetDict(lastFr, "response");
                    if (respDict == null)
                    {
                        respDict = new Dictionary<string, object>();
                        lastFr["response"] = respDict;
                    }
                    respDict["screen_context_and_steering"] = combinedUpdate;
                }

                var trObj = new Dictionary<string, object>();
                trObj["functionResponses"] = funcResponses;
                var trEnvelope = new Dictionary<string, object>();
                trEnvelope["toolResponse"] = trObj;
                string trJson = CreateSerializer().Serialize(trEnvelope);

                remMs = totalBudgetMs - (int)totalSw.ElapsedMilliseconds;
                if (remMs < 350)
                {
                    errorDetail = "warm_toolresp_budget";
                    return null;
                }

                TrayLogger.IncrementApiCalls();
                turnSendSw = Stopwatch.StartNew();
                if (!SendTextFrame(ws, trJson, remMs, cancel, out sendErr))
                {
                    errorDetail = "warm_toolresp_send: " + SanitizeError(sendErr, apiKey);
                    return null;
                }
            }
            else if (_pendingToolCallIds.Count == 0)
            {
                // Follow-up user text/steering/screenshot turn without pending toolCall
                string ccJson = BuildClientContentTurnJson(latestTurn);
                if (string.IsNullOrEmpty(ccJson))
                {
                    errorDetail = "empty_followup_turn";
                    return null;
                }

                TrayLogger.IncrementApiCalls();
                turnSendSw = Stopwatch.StartNew();
                if (!SendTextFrame(ws, ccJson, remMs, cancel, out sendErr))
                {
                    errorDetail = "warm_cc_send: " + SanitizeError(sendErr, apiKey);
                    return null;
                }
            }
            else
            {
                errorDetail = "pending_toolcall_mismatch";
                return null;
            }

            bool ignoredPerm;
            Dictionary<string, object> candidate = ReceiveTurnCandidateLocked(
                ws,
                totalBudgetMs,
                totalSw,
                true,
                turnSendSw,
                cancel,
                out errorDetail,
                out ignoredPerm,
                out isAuthError,
                out isRateLimitError,
                out closedNormally);

            if (candidate != null)
            {
                _syncedTurnCount = contents.Count;
            }

            return candidate;
        }

        private bool VerifyWarmSessionContinuityLocked(List<object> contents)
        {
            if (contents == null || _syncedTurnCount <= 0)
            {
                return false;
            }

            if (_pendingToolCallIds.Count > 0)
            {
                // Strict step progression: previous WS turn emitted toolCalls, so contents MUST have advanced by exactly 2
                // ([..., model(functionCall), user(functionResponse)]) with matching tool call names/ids.
                if (contents.Count != _syncedTurnCount + 2)
                {
                    return false;
                }

                var prevModel = contents[contents.Count - 2] as Dictionary<string, object>;
                var curUser = contents[contents.Count - 1] as Dictionary<string, object>;
                if (prevModel == null || curUser == null)
                {
                    return false;
                }

                if (!string.Equals(GetString(prevModel, "role"), "model", StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(GetString(curUser, "role"), "user", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                IList modelParts = GetList(prevModel, "parts");
                if (modelParts == null) return false;

                var modelFcNames = new List<string>();
                var modelFcIds = new List<string>();
                for (int i = 0; i < modelParts.Count; i++)
                {
                    var pd = modelParts[i] as Dictionary<string, object>;
                    if (pd == null) continue;
                    Dictionary<string, object> fc = GetDict(pd, "functionCall");
                    if (fc != null)
                    {
                        modelFcNames.Add(GetString(fc, "name"));
                        modelFcIds.Add(GetString(fc, "id"));
                    }
                }

                if (modelFcNames.Count != _pendingToolCallNames.Count)
                {
                    return false;
                }

                for (int i = 0; i < modelFcNames.Count; i++)
                {
                    if (!string.Equals(modelFcNames[i], _pendingToolCallNames[i], StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                    if (!string.IsNullOrEmpty(_pendingToolCallIds[i]) &&
                        !string.IsNullOrEmpty(modelFcIds[i]) &&
                        !string.Equals(modelFcIds[i], _pendingToolCallIds[i], StringComparison.Ordinal))
                    {
                        return false;
                    }
                }

                IList userParts = GetList(curUser, "parts");
                if (userParts == null) return false;

                int frCount = 0;
                for (int i = 0; i < userParts.Count; i++)
                {
                    var pd = userParts[i] as Dictionary<string, object>;
                    if (pd == null) continue;
                    Dictionary<string, object> fr = GetDict(pd, "functionResponse");
                    if (fr == null) continue;

                    string frId = GetString(fr, "id");
                    if (!string.IsNullOrEmpty(frId) &&
                        frCount < _pendingToolCallIds.Count &&
                        !string.IsNullOrEmpty(_pendingToolCallIds[frCount]) &&
                        !string.Equals(frId, _pendingToolCallIds[frCount], StringComparison.Ordinal))
                    {
                        return false;
                    }
                    frCount++;
                }

                return frCount == _pendingToolCallNames.Count;
            }

            // No pending tool calls: allow exact +1 or +2 progression without orphaned functionResponse parts
            if (contents.Count != _syncedTurnCount + 1 && contents.Count != _syncedTurnCount + 2)
            {
                return false;
            }

            var tailUser = contents[contents.Count - 1] as Dictionary<string, object>;
            if (tailUser == null ||
                !string.Equals(GetString(tailUser, "role"), "user", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            IList tailParts = GetList(tailUser, "parts");
            if (tailParts == null || tailParts.Count == 0) return false;
            for (int i = 0; i < tailParts.Count; i++)
            {
                var pd = tailParts[i] as Dictionary<string, object>;
                if (pd != null && pd.ContainsKey("functionResponse"))
                {
                    return false;
                }
            }

            return true;
        }

        private bool WaitForSetupCompleteLocked(
            ClientWebSocket ws,
            int totalBudgetMs,
            Stopwatch totalSw,
            CancellationToken cancel,
            out string errorDetail,
            out bool modelRejectedPermanently,
            out bool isAuthError,
            out bool isRateLimitError)
        {
            errorDetail = string.Empty;
            modelRejectedPermanently = false;
            isAuthError = false;
            isRateLimitError = false;

            while (true)
            {
                int remMs = totalBudgetMs - (int)totalSw.ElapsedMilliseconds;
                if (remMs < 200)
                {
                    errorDetail = "setup_complete_timeout";
                    return false;
                }

                string msgJson;
                string recvErr;
                bool closedByPeer;
                WebSocketCloseStatus closeStatus;
                string closeDesc;
                bool timedOutSoft;
                if (!ReceiveJsonFrameLocked(
                    ws,
                    Math.Min(MaxSetupBudgetMs, remMs),
                    true,
                    cancel,
                    out msgJson,
                    out recvErr,
                    out closedByPeer,
                    out closeStatus,
                    out closeDesc,
                    out timedOutSoft))
                {
                    if (closedByPeer)
                    {
                        errorDetail = string.Format(
                            CultureInfo.InvariantCulture,
                            "ws_closed_setup status={0} desc={1}",
                            (int)closeStatus,
                            closeDesc ?? string.Empty);
                        if (LooksLikeRateLimitError(closeDesc))
                        {
                            isRateLimitError = true;
                        }
                        else if (LooksLikeAuthError(closeDesc))
                        {
                            isAuthError = true;
                            modelRejectedPermanently = true;
                        }
                        else if (IsPermanentCloseStatus(closeStatus, closeDesc))
                        {
                            modelRejectedPermanently = true;
                        }
                    }
                    else
                    {
                        errorDetail = string.IsNullOrEmpty(recvErr) ? "setup_recv_failed" : recvErr;
                        if (LooksLikeRateLimitError(errorDetail))
                        {
                            isRateLimitError = true;
                        }
                    }
                    return false;
                }

                if (string.IsNullOrEmpty(msgJson))
                {
                    continue;
                }

                Dictionary<string, object> parsed = null;
                try
                {
                    parsed = CreateSerializer().DeserializeObject(msgJson) as Dictionary<string, object>;
                }
                catch
                {
                    parsed = null;
                }

                if (parsed == null)
                {
                    continue;
                }

                if (parsed.ContainsKey("setupComplete") || parsed.ContainsKey("setup_complete"))
                {
                    return true;
                }

                if (parsed.ContainsKey("goAway") || parsed.ContainsKey("go_away"))
                {
                    _goAwayReceived = true;
                    continue;
                }

                if (parsed.ContainsKey("error"))
                {
                    errorDetail = "setup_server_error: " + ExtractServerErrorSummary(parsed);
                    if (LooksLikeRateLimitError(errorDetail))
                    {
                        isRateLimitError = true;
                    }
                    else if (LooksLikeAuthError(errorDetail))
                    {
                        isAuthError = true;
                        modelRejectedPermanently = true;
                    }
                    else if (LooksLikePermanentModelOrEndpointError(errorDetail))
                    {
                        modelRejectedPermanently = true;
                    }
                    return false;
                }
            }
        }

        private Dictionary<string, object> ReceiveTurnCandidateLocked(
            ClientWebSocket ws,
            int totalBudgetMs,
            Stopwatch totalSw,
            bool isTurn2Plus,
            Stopwatch turnSendSw,
            CancellationToken cancel,
            out string errorDetail,
            out bool modelRejectedPermanently,
            out bool isAuthError,
            out bool isRateLimitError,
            out bool closedNormally)
        {
            errorDetail = string.Empty;
            modelRejectedPermanently = false;
            isAuthError = false;
            isRateLimitError = false;
            closedNormally = false;

            var collectedFcParts = new List<object>();
            var pendingIds = new List<string>();
            var pendingNames = new List<string>();
            var transcriptSb = new StringBuilder(256);
            var modelTextSb = new StringBuilder(256);
            int staleTurnCompleteSkips = 0;

            while (true)
            {
                if (cancel.IsCancellationRequested)
                {
                    errorDetail = "cancelled";
                    return null;
                }

                int remMs = totalBudgetMs - (int)totalSw.ElapsedMilliseconds;
                if (remMs <= 120)
                {
                    errorDetail = "live_ws_turn_timeout";
                    return null;
                }

                string frameJson;
                string recvErr;
                bool closedByPeer;
                WebSocketCloseStatus closeStatus;
                string closeDesc;
                bool timedOutSoft;

                if (!ReceiveJsonFrameLocked(
                    ws,
                    remMs,
                    true,
                    cancel,
                    out frameJson,
                    out recvErr,
                    out closedByPeer,
                    out closeStatus,
                    out closeDesc,
                    out timedOutSoft))
                {
                    if (closedByPeer)
                    {
                        closedNormally = (closeStatus == WebSocketCloseStatus.NormalClosure);
                        errorDetail = string.Format(
                            CultureInfo.InvariantCulture,
                            "ws_closed_turn status={0} desc={1}",
                            (int)closeStatus,
                            closeDesc ?? string.Empty);
                        if (LooksLikeRateLimitError(closeDesc))
                        {
                            isRateLimitError = true;
                        }
                        else if (LooksLikeAuthError(closeDesc))
                        {
                            isAuthError = true;
                            modelRejectedPermanently = true;
                        }
                        else if (IsPermanentCloseStatus(closeStatus, closeDesc))
                        {
                            modelRejectedPermanently = true;
                        }
                    }
                    else
                    {
                        errorDetail = string.IsNullOrEmpty(recvErr) ? "turn_recv_failed" : recvErr;
                        if (LooksLikeRateLimitError(errorDetail))
                        {
                            isRateLimitError = true;
                        }
                    }
                    return null;
                }

                if (string.IsNullOrEmpty(frameJson))
                {
                    continue;
                }

                if (frameJson.IndexOf("\"goAway\"", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    frameJson.IndexOf("\"go_away\"", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _goAwayReceived = true;
                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "LIVE_WS_GOAWAY model={0} warm_steps={1}",
                        _activeModel ?? "live",
                        _warmTurnSteps));
                }

                bool frameGotTool;
                bool frameTurnComplete;
                string frameTranscript;
                Dictionary<string, object> frameCand = ConvertLiveToolCallToRestCandidate(
                    frameJson,
                    out frameGotTool,
                    out frameTurnComplete,
                    out frameTranscript);

                if (!string.IsNullOrEmpty(frameTranscript))
                {
                    transcriptSb.Append(frameTranscript);
                }

                if (frameCand != null)
                {
                    Dictionary<string, object> content = GeminiClient.ExtractModelContent(frameCand);
                    IList cParts = content != null ? GetList(content, "parts") : null;
                    if (cParts != null)
                    {
                        for (int i = 0; i < cParts.Count; i++)
                        {
                            var pd = cParts[i] as Dictionary<string, object>;
                            if (pd == null) continue;

                            Dictionary<string, object> fc = GetDict(pd, "functionCall");
                            if (fc != null)
                            {
                                collectedFcParts.Add(pd);
                                pendingIds.Add(GetString(fc, "id"));
                                pendingNames.Add(GetString(fc, "name"));
                            }
                            else if (string.IsNullOrEmpty(frameTranscript))
                            {
                                string piece = GetString(pd, "text");
                                if (!string.IsNullOrEmpty(piece))
                                {
                                    modelTextSb.Append(piece);
                                }
                            }
                        }
                    }
                }
                else
                {
                    // Check if the frame carries a server error object
                    if (frameJson.IndexOf("\"error\"", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        try
                        {
                            var errRoot = CreateSerializer().DeserializeObject(frameJson) as Dictionary<string, object>;
                            if (errRoot != null && errRoot.ContainsKey("error"))
                            {
                                errorDetail = "turn_server_error: " + ExtractServerErrorSummary(errRoot);
                                if (LooksLikeRateLimitError(errorDetail))
                                {
                                    isRateLimitError = true;
                                }
                                else if (LooksLikeAuthError(errorDetail))
                                {
                                    isAuthError = true;
                                    modelRejectedPermanently = true;
                                }
                                else if (LooksLikePermanentModelOrEndpointError(errorDetail))
                                {
                                    modelRejectedPermanently = true;
                                }
                                return null;
                            }
                        }
                        catch { }
                    }
                }

                // Tool calls return quickly without waiting for audio tail; run a non-destructive 40ms drain
                // to clear any immediate trailing Turn 1 {"serverContent":{"turnComplete":true}} frame!
                if (frameGotTool && collectedFcParts.Count > 0)
                {
                    _pendingToolCallIds = pendingIds;
                    _pendingToolCallNames = pendingNames;
                    if (!frameTurnComplete && !cancel.IsCancellationRequested)
                    {
                        DrainImmediateTrailingTurnCompleteLocked(ws, PostToolCallDrainMs, cancel);
                    }
                    return BuildRestCandidateEnvelope(collectedFcParts);
                }

                if (frameTurnComplete)
                {
                    string finalText = transcriptSb.ToString().Trim();
                    if (string.IsNullOrEmpty(finalText))
                    {
                        finalText = modelTextSb.ToString().Trim();
                    }

                    long sinceSendMs = turnSendSw != null ? turnSendSw.ElapsedMilliseconds : 9999L;
                    if (staleTurnCompleteSkips < MaxStaleTurnCompleteSkips &&
                        ShouldSkipStaleEmptyTurnComplete(
                            isTurn2Plus,
                            sinceSendMs,
                            collectedFcParts.Count > 0,
                            !string.IsNullOrEmpty(finalText),
                            frameTurnComplete))
                    {
                        staleTurnCompleteSkips++;
                        TrayLogger.Log(string.Format(
                            CultureInfo.InvariantCulture,
                            "LIVE_WS_SKIP_STALE_TURN_COMPLETE since_send_ms={0} skip={1}",
                            sinceSendMs,
                            staleTurnCompleteSkips));
                        continue;
                    }

                    _pendingToolCallIds = new List<string>();
                    _pendingToolCallNames = new List<string>();

                    if (string.IsNullOrEmpty(finalText))
                    {
                        errorDetail = "live_ws_empty_turn_complete";
                        return null;
                    }

                    var textParts = new List<object>();
                    textParts.Add(GeminiClient.MakeTextPart(finalText));
                    return BuildRestCandidateEnvelope(textParts);
                }
            }
        }

        // Non-destructively drains any trailing empty {"serverContent":{"turnComplete":true}} frame arriving within 40ms
        // after a toolCall. NEVER cancels _sessionCts or aborts the socket on timeout (leaves _inflightReceiveTask primed for Turn 2!).
        private void DrainImmediateTrailingTurnCompleteLocked(ClientWebSocket ws, int drainWindowMs, CancellationToken cancel)
        {
            if (ws == null || ws.State != WebSocketState.Open || drainWindowMs <= 0)
            {
                return;
            }

            var drainSw = Stopwatch.StartNew();
            for (int i = 0; i < 2; i++)
            {
                int remMs = drainWindowMs - (int)drainSw.ElapsedMilliseconds;
                if (remMs <= 2 || cancel.IsCancellationRequested)
                {
                    break;
                }

                string frameJson;
                string recvErr;
                bool closedByPeer;
                WebSocketCloseStatus closeStatus;
                string closeDesc;
                bool timedOutSoft;

                bool ok = ReceiveJsonFrameLocked(
                    ws,
                    remMs,
                    false,
                    cancel,
                    out frameJson,
                    out recvErr,
                    out closedByPeer,
                    out closeStatus,
                    out closeDesc,
                    out timedOutSoft);

                if (!ok)
                {
                    // Either timedOutSoft (nothing arrived within 40ms -> socket stays healthy!) or socket closed
                    break;
                }

                if (string.IsNullOrEmpty(frameJson))
                {
                    continue;
                }

                bool gotTool;
                bool gotTurnDone;
                string outTx;
                Dictionary<string, object> cand = ConvertLiveToolCallToRestCandidate(
                    frameJson,
                    out gotTool,
                    out gotTurnDone,
                    out outTx);

                if (!gotTool && gotTurnDone && string.IsNullOrEmpty(outTx) && cand == null)
                {
                    TrayLogger.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "LIVE_WS_DRAINED_STALE_TURN_COMPLETE ms={0}",
                        drainSw.ElapsedMilliseconds));
                    continue;
                }

                // Preserve any non-empty unexpected frame so zero server output is ever lost
                _prefetchedFrames.Enqueue(frameJson);
                break;
            }
        }

        private void AttachPendingToolCallIds(List<Dictionary<string, object>> funcResponses)
        {
            if (funcResponses == null || funcResponses.Count == 0) return;

            var usedPending = new bool[_pendingToolCallIds.Count];
            for (int i = 0; i < funcResponses.Count; i++)
            {
                Dictionary<string, object> fr = funcResponses[i];
                string existingId = GetString(fr, "id");
                if (!string.IsNullOrEmpty(existingId))
                {
                    continue;
                }

                string frName = GetString(fr, "name");
                string matchedId = string.Empty;

                for (int j = 0; j < _pendingToolCallIds.Count; j++)
                {
                    if (usedPending[j]) continue;
                    if (!string.IsNullOrEmpty(_pendingToolCallIds[j]) &&
                        string.Equals(_pendingToolCallNames[j], frName, StringComparison.OrdinalIgnoreCase))
                    {
                        matchedId = _pendingToolCallIds[j];
                        usedPending[j] = true;
                        break;
                    }
                }

                if (string.IsNullOrEmpty(matchedId) && i < _pendingToolCallIds.Count && !usedPending[i])
                {
                    matchedId = _pendingToolCallIds[i];
                    usedPending[i] = true;
                }

                if (!string.IsNullOrEmpty(matchedId))
                {
                    fr["id"] = matchedId;
                }
            }
        }

        private static string BuildClientContentTurnJson(Dictionary<string, object> userMsg)
        {
            if (userMsg == null) return string.Empty;
            IList rawParts = GetList(userMsg, "parts");
            if (rawParts == null || rawParts.Count == 0) return string.Empty;

            var cleanParts = new List<object>();
            for (int i = 0; i < rawParts.Count; i++)
            {
                var pd = rawParts[i] as Dictionary<string, object>;
                if (pd == null) continue;

                Dictionary<string, object> inlineData = GetDict(pd, "inlineData");
                if (inlineData != null)
                {
                    string mime = GetString(inlineData, "mimeType");
                    string data = GetString(inlineData, "data");
                    if (!string.IsNullOrEmpty(mime) && !string.IsNullOrEmpty(data))
                    {
                        cleanParts.Add(GeminiClient.MakeInlineData(mime, data));
                    }
                    continue;
                }

                string txt = GetString(pd, "text");
                if (!string.IsNullOrEmpty(txt))
                {
                    cleanParts.Add(GeminiClient.MakeTextPart(txt));
                }
            }

            if (cleanParts.Count == 0) return string.Empty;

            var turn = new Dictionary<string, object>();
            turn["role"] = "user";
            turn["parts"] = cleanParts;

            var turns = new List<object>();
            turns.Add(turn);

            var cc = new Dictionary<string, object>();
            cc["turns"] = turns;
            cc["turnComplete"] = true;

            var root = new Dictionary<string, object>();
            root["clientContent"] = cc;

            return CreateSerializer().Serialize(root);
        }

        private static bool ConnectWithTimeout(
            ClientWebSocket ws,
            Uri uri,
            int timeoutMs,
            CancellationToken cancel,
            out string errorDetail,
            out int httpStatusCode,
            out bool isAuthError)
        {
            errorDetail = string.Empty;
            httpStatusCode = 0;
            isAuthError = false;

            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                linkedCts.CancelAfter(timeoutMs);
                try
                {
                    Task connectTask = ws.ConnectAsync(uri, linkedCts.Token);
                    if (!connectTask.Wait(timeoutMs + 200))
                    {
                        try { ws.Abort(); } catch { }
                        errorDetail = "ws_connect_timeout";
                        return false;
                    }
                    return ws.State == WebSocketState.Open;
                }
                catch (Exception ex)
                {
                    errorDetail = ExtractWebSocketExceptionDetail(ex, out httpStatusCode, out isAuthError);
                    return false;
                }
            }
        }

        private static bool SendTextFrame(
            ClientWebSocket ws,
            string json,
            int timeoutMs,
            CancellationToken cancel,
            out string errorDetail)
        {
            errorDetail = string.Empty;
            if (ws == null || ws.State != WebSocketState.Open)
            {
                errorDetail = "ws_send_not_open";
                return false;
            }

            byte[] bytes = Encoding.UTF8.GetBytes(json);
            var seg = new ArraySegment<byte>(bytes);

            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                linkedCts.CancelAfter(timeoutMs);
                try
                {
                    Task sendTask = ws.SendAsync(seg, WebSocketMessageType.Text, true, linkedCts.Token);
                    if (!sendTask.Wait(timeoutMs + 200))
                    {
                        try { ws.Abort(); } catch { }
                        errorDetail = "ws_send_timeout";
                        return false;
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    int ignoredStatus;
                    bool ignoredAuth;
                    errorDetail = ExtractWebSocketExceptionDetail(ex, out ignoredStatus, out ignoredAuth);
                    return false;
                }
            }
        }

        // Session-safe WebSocket frame reader using a single persistent _inflightReceiveTask tied to _sessionCts.
        // When abortOnTimeout == false (short post-toolCall drain), a timeout before the first fragment arrives
        // leaves _inflightReceiveTask alive and keeps the ClientWebSocket healthy for Turn 2!
        private bool ReceiveJsonFrameLocked(
            ClientWebSocket ws,
            int timeoutMs,
            bool abortOnTimeout,
            CancellationToken cancel,
            out string frameJson,
            out string errorDetail,
            out bool closedByPeer,
            out WebSocketCloseStatus closeStatus,
            out string closeDesc,
            out bool timedOutSoft)
        {
            frameJson = string.Empty;
            errorDetail = string.Empty;
            closedByPeer = false;
            closeStatus = WebSocketCloseStatus.Empty;
            closeDesc = string.Empty;
            timedOutSoft = false;

            if (_prefetchedFrames.Count > 0)
            {
                frameJson = _prefetchedFrames.Dequeue();
                return true;
            }

            if (ws == null || ws.State != WebSocketState.Open || _sessionCts == null)
            {
                errorDetail = "ws_recv_not_open";
                return false;
            }

            if (_inflightReceiveBuffer == null)
            {
                _inflightReceiveBuffer = new byte[16384];
            }

            var frameSw = Stopwatch.StartNew();

            using (var ms = new MemoryStream(16384))
            {
                while (true)
                {
                    int remMs = timeoutMs - (int)frameSw.ElapsedMilliseconds;
                    if (!abortOnTimeout && ms.Length > 0 && remMs < 150)
                    {
                        // Mid-frame continuation during drain: grant a short 150ms grace to finish EndOfMessage
                        remMs = 150;
                    }
                    if (remMs <= 2)
                    {
                        if (!abortOnTimeout && ms.Length == 0)
                        {
                            timedOutSoft = true;
                            return false;
                        }
                        try { ws.Abort(); } catch { }
                        errorDetail = "ws_recv_timeout";
                        return false;
                    }

                    if (_inflightReceiveTask == null)
                    {
                        try
                        {
                            var seg = new ArraySegment<byte>(_inflightReceiveBuffer);
                            _inflightReceiveTask = ws.ReceiveAsync(seg, _sessionCts.Token);
                        }
                        catch (Exception ex)
                        {
                            int ignoredStatus;
                            bool ignoredAuth;
                            errorDetail = ExtractWebSocketExceptionDetail(ex, out ignoredStatus, out ignoredAuth);
                            return false;
                        }
                    }

                    WebSocketReceiveResult res;
                    try
                    {
                        bool finished = _inflightReceiveTask.Wait(remMs, cancel);
                        if (!finished)
                        {
                            if (!abortOnTimeout && ms.Length == 0)
                            {
                                timedOutSoft = true;
                                return false;
                            }
                            try { ws.Abort(); } catch { }
                            errorDetail = "ws_recv_timeout";
                            return false;
                        }
                        res = _inflightReceiveTask.Result;
                        _inflightReceiveTask = null;
                    }
                    catch (OperationCanceledException)
                    {
                        if (cancel.IsCancellationRequested)
                        {
                            errorDetail = "cancelled";
                        }
                        else
                        {
                            _inflightReceiveTask = null;
                            errorDetail = "ws_recv_cancelled";
                        }
                        return false;
                    }
                    catch (Exception ex)
                    {
                        _inflightReceiveTask = null;
                        int ignoredStatus;
                        bool ignoredAuth;
                        errorDetail = ExtractWebSocketExceptionDetail(ex, out ignoredStatus, out ignoredAuth);
                        return false;
                    }

                    if (res == null)
                    {
                        errorDetail = "ws_recv_null";
                        return false;
                    }

                    if (res.MessageType == WebSocketMessageType.Close)
                    {
                        closedByPeer = true;
                        closeStatus = res.CloseStatus.HasValue ? res.CloseStatus.Value : WebSocketCloseStatus.NormalClosure;
                        closeDesc = res.CloseStatusDescription ?? string.Empty;
                        return false;
                    }

                    if (res.Count > 0)
                    {
                        if (ms.Length + res.Count > MaxWsMessageBytes)
                        {
                            try { ws.Abort(); } catch { }
                            errorDetail = "ws_frame_too_large";
                            return false;
                        }
                        ms.Write(_inflightReceiveBuffer, 0, res.Count);
                    }

                    if (res.EndOfMessage)
                    {
                        if (ms.Length == 0)
                        {
                            return true;
                        }

                        // Google BidiGenerateContent commonly sends UTF-8 JSON in BOTH Text AND Binary frames
                        string decoded = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length).Trim();
                        if (decoded.Length > 0 && decoded[0] == '{')
                        {
                            frameJson = decoded;
                        }
                        return true;
                    }
                }
            }
        }

        private void SetActiveWebSocket(ClientWebSocket ws, string model, string keyEntryId, string apiKey, string fingerprint)
        {
            var newCts = new CancellationTokenSource();
            lock (_wsSwapLock)
            {
                _ws = ws;
                _sessionCts = newCts;
                _inflightReceiveTask = null;
                _prefetchedFrames.Clear();
                _activeModel = model;
                _activeKeyId = keyEntryId;
                _activeApiKey = apiKey;
                _sessionFingerprint = fingerprint;
                _syncedTurnCount = 0;
                _warmTurnSteps = 0;
                _goAwayReceived = false;
                _pendingToolCallIds = new List<string>();
                _pendingToolCallNames = new List<string>();
            }
        }

        private void AbortActiveWebSocketImmediate()
        {
            ClientWebSocket toAbort;
            CancellationTokenSource ctsToCancel;
            lock (_wsSwapLock)
            {
                toAbort = _ws;
                ctsToCancel = _sessionCts;
            }
            if (ctsToCancel != null)
            {
                try { ctsToCancel.Cancel(); } catch { }
            }
            if (toAbort != null)
            {
                try { toAbort.Abort(); } catch { }
            }
        }

        private void CloseSessionLocked()
        {
            ClientWebSocket oldWs;
            CancellationTokenSource oldCts;
            lock (_wsSwapLock)
            {
                oldWs = _ws;
                oldCts = _sessionCts;
                _ws = null;
                _sessionCts = null;
                _inflightReceiveTask = null;
                _prefetchedFrames.Clear();
                _activeModel = null;
                _activeKeyId = null;
                _activeApiKey = null;
                _sessionFingerprint = null;
                _syncedTurnCount = 0;
                _warmTurnSteps = 0;
                _goAwayReceived = false;
                _pendingToolCallIds = new List<string>();
                _pendingToolCallNames = new List<string>();
            }

            if (oldCts != null)
            {
                try { oldCts.Cancel(); } catch { }
            }
            DisposeWebSocketQuietly(oldWs);
            if (oldCts != null)
            {
                try { oldCts.Dispose(); } catch { }
            }
        }

        private static void DisposeWebSocketQuietly(ClientWebSocket ws)
        {
            if (ws == null) return;
            try
            {
                if (ws.State == WebSocketState.Open || ws.State == WebSocketState.CloseReceived)
                {
                    ws.Abort();
                }
            }
            catch { }
            try { ws.Dispose(); } catch { }
        }

        private bool IsModelCooledDown(string model)
        {
            ulong now = NativeMethods.GetTickCount64();
            lock (_cooldownLock)
            {
                ulong untilMs;
                return _modelCooldownUntilMs.TryGetValue(model, out untilMs) && now < untilMs;
            }
        }

        private void RecordModelCooldown(string model, ulong durationMs)
        {
            if (string.IsNullOrEmpty(model)) return;
            ulong now = NativeMethods.GetTickCount64();
            lock (_cooldownLock)
            {
                _modelCooldownUntilMs[model] = now + durationMs;
            }
        }

        private bool IsAuthDisabledForKey(string apiKey)
        {
            if (string.IsNullOrEmpty(apiKey)) return false;
            lock (_cooldownLock)
            {
                return _authFailedKeys.Contains(apiKey);
            }
        }

        private void RecordAuthFailureForKey(string apiKey)
        {
            if (string.IsNullOrEmpty(apiKey)) return;
            lock (_cooldownLock)
            {
                _authFailedKeys.Add(apiKey);
            }
        }

        private List<LiveKeyCandidate> ResolveCandidateKeysForModel(string fallbackApiKey, string model)
        {
            var result = new List<LiveKeyCandidate>();
            var seenKeys = new HashSet<string>(StringComparer.Ordinal);
            bool fallbackOwnedByVault = false;

            try
            {
                List<ProviderKeyEntry> healthy = ProviderVault.GetActiveHealthyKeys(ProviderVault.ProviderGemini, model);
                if (healthy != null)
                {
                    for (int i = 0; i < healthy.Count; i++)
                    {
                        ProviderKeyEntry e = healthy[i];
                        if (e == null || string.IsNullOrWhiteSpace(e.ApiKey)) continue;
                        string keyVal = e.ApiKey.Trim();
                        SecurityPolicy.RegisterRuntimeSecret(keyVal);
                        if (IsAuthDisabledForKey(keyVal)) continue;
                        if (seenKeys.Add(keyVal))
                        {
                            result.Add(new LiveKeyCandidate(e.Id, keyVal));
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(fallbackApiKey))
                {
                    string trimmedFallback = fallbackApiKey.Trim();
                    if (!seenKeys.Contains(trimmedFallback))
                    {
                        List<ProviderKeyEntry> allEntries = ProviderVault.LoadEntries();
                        if (allEntries != null)
                        {
                            for (int i = 0; i < allEntries.Count; i++)
                            {
                                ProviderKeyEntry e = allEntries[i];
                                if (e != null &&
                                    string.Equals(e.Provider, ProviderVault.ProviderGemini, StringComparison.OrdinalIgnoreCase) &&
                                    !string.IsNullOrWhiteSpace(e.ApiKey) &&
                                    string.Equals(e.ApiKey.Trim(), trimmedFallback, StringComparison.Ordinal))
                                {
                                    fallbackOwnedByVault = true;
                                    break;
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            if (!string.IsNullOrWhiteSpace(fallbackApiKey) && !fallbackOwnedByVault)
            {
                string trimmedFallback = fallbackApiKey.Trim();
                SecurityPolicy.RegisterRuntimeSecret(trimmedFallback);
                if (!IsAuthDisabledForKey(trimmedFallback) && seenKeys.Add(trimmedFallback))
                {
                    result.Add(new LiveKeyCandidate(null, trimmedFallback));
                }
            }

            return result;
        }

        private static void MarkVaultKeyCooldownSafe(string entryId, string model, int cooldownSec, string reason)
        {
            if (string.IsNullOrEmpty(entryId)) return;
            try
            {
                ProviderVault.MarkKeyModelCooldown(entryId, model, cooldownSec, reason);
            }
            catch { }
        }

        private static bool LooksLikeRateLimitError(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.IndexOf("429", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("RESOURCE_EXHAUSTED", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("Too Many Requests", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("quota", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("rate limit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("rate_limit", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool LooksLikeDailyQuotaError(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.IndexOf("PerDay", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("per_day", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("daily", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("GenerateRequestsPerDay", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool HasAnyModelTurn(List<object> contents)
        {
            if (contents == null || contents.Count == 0) return false;
            for (int i = 0; i < contents.Count; i++)
            {
                var msg = contents[i] as Dictionary<string, object>;
                if (msg == null) continue;
                string role = GetString(msg, "role");
                if (string.Equals(role, "model", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static Dictionary<string, object> BuildRestCandidateEnvelope(List<object> parts)
        {
            var content = new Dictionary<string, object>();
            content["role"] = "model";
            content["parts"] = parts;

            var cand = new Dictionary<string, object>();
            cand["content"] = content;
            cand["finishReason"] = "STOP";

            var candidates = new List<object>();
            candidates.Add(cand);

            var root = new Dictionary<string, object>();
            root["candidates"] = candidates;
            return root;
        }

        private static Dictionary<string, object> NormalizeFunctionCallDict(Dictionary<string, object> raw)
        {
            if (raw == null) return null;
            string name = GetString(raw, "name").Trim();
            if (string.IsNullOrEmpty(name)) return null;

            var fc = new Dictionary<string, object>();
            fc["name"] = name;

            string id = GetString(raw, "id").Trim();
            if (!string.IsNullOrEmpty(id))
            {
                fc["id"] = id;
            }

            Dictionary<string, object> args = GetDict(raw, "args");
            fc["args"] = args != null ? args : new Dictionary<string, object>();
            return fc;
        }

        private static Dictionary<string, object> CloneFunctionResponse(Dictionary<string, object> fr)
        {
            var copy = new Dictionary<string, object>();
            string name = GetString(fr, "name");
            if (!string.IsNullOrEmpty(name)) copy["name"] = name;

            string id = GetString(fr, "id");
            if (!string.IsNullOrEmpty(id)) copy["id"] = id;

            Dictionary<string, object> resp = GetDict(fr, "response");
            var respCopy = new Dictionary<string, object>();
            if (resp != null)
            {
                foreach (KeyValuePair<string, object> kv in resp)
                {
                    respCopy[kv.Key] = kv.Value;
                }
            }
            copy["response"] = respCopy;
            return copy;
        }

        private static string ComputeSetupFingerprint(string systemPrompt, List<object> tools)
        {
            ulong hash = 14695981039346656037UL;
            hash = MixFnv1a(hash, systemPrompt ?? string.Empty);
            hash = MixFnv1a(hash, "|TOOLS|");
            if (tools != null && tools.Count > 0)
            {
                try
                {
                    hash = MixFnv1a(hash, CreateSerializer().Serialize(tools));
                }
                catch
                {
                    hash = MixFnv1a(hash, tools.Count.ToString(CultureInfo.InvariantCulture));
                }
            }
            return hash.ToString("X16", CultureInfo.InvariantCulture);
        }

        private static ulong MixFnv1a(ulong hash, string text)
        {
            if (string.IsNullOrEmpty(text)) return hash;
            for (int i = 0; i < text.Length; i++)
            {
                hash ^= (ulong)text[i];
                hash *= 1099511628211UL;
            }
            return hash;
        }

        // Walks full exception chain (AggregateException -> WebSocketException -> WebException -> HttpWebResponse.StatusCode)
        // so .NET Framework 4.8 HTTP 400/401/403/404 handshake failures are accurately surfaced.
        internal static string ExtractWebSocketExceptionDetail(Exception rootEx, out int httpStatusCode, out bool isAuthError)
        {
            httpStatusCode = 0;
            isAuthError = false;
            if (rootEx == null) return string.Empty;

            var sb = new StringBuilder(256);
            var visited = new HashSet<Exception>();
            var queue = new Queue<Exception>();
            queue.Enqueue(rootEx);

            int steps = 0;
            while (queue.Count > 0 && steps < 16)
            {
                steps++;
                Exception cur = queue.Dequeue();
                if (cur == null || !visited.Add(cur)) continue;

                var aex = cur as AggregateException;
                if (aex != null)
                {
                    AggregateException flat = aex.Flatten();
                    for (int i = 0; i < flat.InnerExceptions.Count; i++)
                    {
                        queue.Enqueue(flat.InnerExceptions[i]);
                    }
                    continue;
                }

                var wex = cur as WebException;
                if (wex != null && wex.Response != null)
                {
                    var httpResp = wex.Response as HttpWebResponse;
                    if (httpResp != null)
                    {
                        try
                        {
                            int code = (int)httpResp.StatusCode;
                            if (code > 0 && httpStatusCode == 0)
                            {
                                httpStatusCode = code;
                            }
                        }
                        catch { }
                    }
                    try { wex.Response.Close(); } catch { }
                }

                string msg = cur.Message;
                if (!string.IsNullOrWhiteSpace(msg))
                {
                    if (sb.Length > 0) sb.Append(" | ");
                    sb.Append(msg.Trim());
                }

                if (cur.InnerException != null)
                {
                    queue.Enqueue(cur.InnerException);
                }
            }

            string combined = sb.ToString();
            if (httpStatusCode == 0 && !string.IsNullOrEmpty(combined))
            {
                Match m = HttpStatusCodeRegex.Match(combined);
                if (m.Success)
                {
                    int parsed;
                    if (int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                    {
                        httpStatusCode = parsed;
                    }
                }
            }

            if (httpStatusCode == 401 || httpStatusCode == 403 || LooksLikeAuthError(combined))
            {
                isAuthError = true;
            }

            if (httpStatusCode > 0)
            {
                string prefix = "HTTP " + httpStatusCode.ToString(CultureInfo.InvariantCulture);
                if (combined.IndexOf(prefix, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    combined = string.IsNullOrEmpty(combined) ? prefix : (prefix + " | " + combined);
                }
            }

            return combined;
        }

        private static bool IsPermanentCloseStatus(WebSocketCloseStatus status, string desc)
        {
            if (status == WebSocketCloseStatus.PolicyViolation ||
                status == WebSocketCloseStatus.InvalidPayloadData ||
                status == WebSocketCloseStatus.InvalidMessageType ||
                status == WebSocketCloseStatus.ProtocolError)
            {
                return true;
            }
            return LooksLikePermanentModelOrEndpointError(desc);
        }

        private static bool LooksLikeAuthError(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.IndexOf("401", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("403", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("Unauthorized", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("Forbidden", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("API key not valid", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("PERMISSION_DENIED", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("UNAUTHENTICATED", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool LooksLikePermanentModelOrEndpointError(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return LooksLikeAuthError(text) ||
                   text.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("not supported", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("404", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("400", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("Bad Request", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("invalid argument", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("bidiGenerateContent", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string ExtractServerErrorSummary(Dictionary<string, object> root)
        {
            if (root == null) return string.Empty;
            object errObj;
            if (!root.TryGetValue("error", out errObj) || errObj == null) return string.Empty;
            var errDict = errObj as Dictionary<string, object>;
            if (errDict != null)
            {
                string code = GetString(errDict, "code");
                string msg = GetString(errDict, "message");
                string status = GetString(errDict, "status");
                var parts = new List<string>(3);
                if (!string.IsNullOrEmpty(code)) parts.Add("HTTP " + code);
                if (!string.IsNullOrEmpty(status)) parts.Add(status);
                if (!string.IsNullOrEmpty(msg)) parts.Add(msg);
                if (parts.Count > 0) return string.Join(": ", parts.ToArray());
            }
            return errObj.ToString();
        }

        private static string ExtractTranscriptionText(Dictionary<string, object> parent, string key)
        {
            if (parent == null) return string.Empty;
            object obj;
            if (!parent.TryGetValue(key, out obj) || obj == null) return string.Empty;
            var str = obj as string;
            if (str != null) return str;
            var dict = obj as Dictionary<string, object>;
            if (dict != null)
            {
                return GetString(dict, "text");
            }
            return string.Empty;
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return null;
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return null;
            var exact = val as Dictionary<string, object>;
            if (exact != null) return exact;
            var nonGen = val as IDictionary;
            if (nonGen != null)
            {
                var copy = new Dictionary<string, object>(nonGen.Count);
                foreach (DictionaryEntry entry in nonGen)
                {
                    if (entry.Key != null)
                    {
                        copy[entry.Key.ToString()] = entry.Value;
                    }
                }
                return copy;
            }
            return null;
        }

        private static IList GetList(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return null;
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return null;
            return val as IList;
        }

        private static string GetString(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return string.Empty;
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return string.Empty;
            return val.ToString();
        }

        private static bool GetBool(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return false;
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return false;
            if (val is bool) return (bool)val;
            return string.Equals(val.ToString().Trim(), "true", StringComparison.OrdinalIgnoreCase);
        }

        private static string SanitizeError(string text, string secret)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            string cleaned = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (!string.IsNullOrEmpty(secret) && cleaned.IndexOf(secret, StringComparison.Ordinal) >= 0)
            {
                cleaned = cleaned.Replace(secret, "<REDACTED>");
            }
            cleaned = SecurityPolicy.ScrubSecretsForLog(cleaned);
            if (cleaned.Length > 200)
            {
                cleaned = cleaned.Substring(0, 200);
            }
            return cleaned;
        }

        private static JavaScriptSerializer CreateSerializer()
        {
            var js = new JavaScriptSerializer();
            js.MaxJsonLength = MaxJsonLengthBytes;
            return js;
        }
    }
}
