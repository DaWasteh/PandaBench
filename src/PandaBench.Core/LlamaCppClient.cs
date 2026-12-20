using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PandaBench.Core;

/// <summary>
/// OpenAI-compatible HTTP/SSE client for <c>llama-server</c> supporting <c>/v1/models</c>,
/// <c>/props</c>, <c>/tokenize</c>, and <c>/v1/chat/completions</c> (single-turn &amp; multi-turn,
/// OpenAI <c>tools</c>, streamed <c>delta.tool_calls</c> reassembly, and XML/JSON fallback).
/// </summary>
public sealed partial class LlamaCppClient : IDisposable
{
    private const int LoopCheckMinimumChars = 1_500;
    private const int LoopCheckIntervalChars = 750;
    private const int LoopConfirmationChecksRequired = 4;
    private const int ReasoningLoopCheckMinimumChars = 12_000;
    private const int ReasoningLoopCheckIntervalChars = 2_000;
    private const int ReasoningLoopConfirmationChecksRequired = 4;
    private const int ReasoningSuffixCycleChecksRequired = 2;
    private const string LoopDetectedFinishReason = "loop_detected";
    private const string SafetyCapFinishReason = "stream_cap";
    private const string ManualAbortFinishReason = "manual_abort";

    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public LlamaCppClient(TimeSpan? timeout = null, HttpMessageHandler? handler = null, string? apiKey = null)
    {
        if (handler is null)
        {
            _httpClient = new HttpClient();
            _ownsClient = true;
        }
        else
        {
            _httpClient = new HttpClient(handler, disposeHandler: false);
        }

        _httpClient.Timeout = timeout ?? BenchmarkDefaults.OfficialRequestTimeout;
        _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            string.IsNullOrWhiteSpace(apiKey) ? "no-key" : apiKey.Trim());
    }

    public async Task<IReadOnlyList<string>> GetModelsAsync(string serverUrl, CancellationToken cancellationToken = default)
    {
        var entries = await GetModelEntriesAsync(serverUrl, cancellationToken).ConfigureAwait(false);
        return entries
            .Select(m => m.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(m => m, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<IReadOnlyList<ServerModelInfo>> GetModelEntriesAsync(string serverUrl, CancellationToken cancellationToken = default)
    {
        var endpoints = new[] { "/v1/models", "/models" };
        List<Exception> errors = [];

        foreach (var endpoint in endpoints)
        {
            try
            {
                using var response = await _httpClient.GetAsync(BuildUri(serverUrl, endpoint), cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode && response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                {
                    using var retry = new HttpClient { Timeout = _httpClient.Timeout };
                    using var retryResponse = await retry.GetAsync(BuildUri(serverUrl, endpoint), cancellationToken).ConfigureAwait(false);
                    if (!retryResponse.IsSuccessStatusCode)
                    {
                        errors.Add(new HttpRequestException($"GET {endpoint} failed with {(int)retryResponse.StatusCode} {retryResponse.ReasonPhrase}."));
                        continue;
                    }

                    var retryBody = await retryResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    return ParseModelEntries(retryBody);
                }

                if (!response.IsSuccessStatusCode)
                {
                    errors.Add(new HttpRequestException($"GET {endpoint} failed with {(int)response.StatusCode} {response.ReasonPhrase}."));
                    continue;
                }

                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return ParseModelEntries(body);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                errors.Add(ex);
            }
        }

        throw new InvalidOperationException(
            $"Could not fetch models from '{serverUrl}'. Is llama-server running on that URL? Errors: {string.Join(" | ", errors.Select(e => e.Message))}");
    }

    public async Task<int?> CountTokensAsync(string serverUrl, string model, string text, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        var requestJson = JsonSerializer.Serialize(new
        {
            model,
            content = text,
            add_special = false,
            parse_special = true
        }, JsonOptions);
        using var content = new StringContent(requestJson, Encoding.UTF8, "application/json");
        using var response = await _httpClient.PostAsync(BuildUri(serverUrl, "/tokenize"), content, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var responseText = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var document = JsonDocument.Parse(responseText);
            return document.RootElement.TryGetProperty("tokens", out var tokens) && tokens.ValueKind == JsonValueKind.Array
                ? tokens.GetArrayLength()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<ServerPropsInfo?> GetServerPropsAsync(string serverUrl, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _httpClient.GetAsync(BuildUri(serverUrl, "/props"), cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body))
            {
                return null;
            }

            using var document = JsonDocument.Parse(body);
            var observed = new ServerRuntimeProbe.ObservedFacts();
            ServerRuntimeProbe.ReadProps(document, observed);

            var root = document.RootElement;
            var systemInfo = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("system_info", out var sysEl) && sysEl.ValueKind == JsonValueKind.String
                ? sysEl.GetString()
                : null;

            return new ServerPropsInfo(
                observed.EngineVersion,
                systemInfo,
                observed.ModelPath,
                observed.ModelAlias,
                observed.ModelFtype,
                observed.ContextSize,
                observed.TotalSlots,
                RuntimeKeys.NormalizeKvType(observed.KvTypeK) ?? observed.KvTypeK,
                RuntimeKeys.NormalizeKvType(observed.KvTypeV) ?? observed.KvTypeV,
                RuntimeKeys.NormalizeFlashAttention(observed.FlashAttention) ?? observed.FlashAttention,
                observed.ReasoningFormat,
                observed.ReasoningBudget,
                observed.ReasoningEffort,
                observed.SamplerSettings);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }

    public async Task<int?> GetServerContextSizeAsync(string serverUrl, CancellationToken cancellationToken = default)
    {
        var endpoints = new[] { "/props", "/slots", "/v1/models" };
        foreach (var endpoint in endpoints)
        {
            var body = await TryGetOptionalBodyAsync(serverUrl, endpoint, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body))
            {
                continue;
            }

            try
            {
                var nCtx = ParseContextSize(body);
                if (nCtx is > 0)
                {
                    return nCtx;
                }
            }
            catch (JsonException)
            {
                // Best-effort diagnostics only.
            }
        }

        return null;
    }

    /// <summary>
    /// Queries <c>/v1/models</c>, <c>/models</c>, and <c>/props</c> for the model's native training context
    /// limit (<c>n_ctx_train</c> / <c>model_train_ctx</c> / <c>max_model_len</c>), without confusing active
    /// server slot <c>n_ctx</c> for native training context.
    /// </summary>
    public async Task<int?> GetModelTrainContextSizeAsync(
        string serverUrl,
        string? modelId = null,
        CancellationToken cancellationToken = default)
    {
        foreach (var endpoint in new[] { "/v1/models", "/models" })
        {
            var body = await TryGetOptionalBodyAsync(serverUrl, endpoint, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body))
            {
                continue;
            }

            try
            {
                var trainCtx = TryExtractModelTrainContextSize(body, modelId);
                if (trainCtx is > 0)
                {
                    return trainCtx;
                }
            }
            catch (JsonException)
            {
                // Best-effort diagnostics only.
            }
        }

        var propsBody = await TryGetOptionalBodyAsync(serverUrl, "/props", cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(propsBody))
        {
            try
            {
                var propsTrainCtx = TryExtractTrainContextSizeFromProps(propsBody);
                if (propsTrainCtx is > 0)
                {
                    return propsTrainCtx;
                }
            }
            catch (JsonException)
            {
                // Best-effort diagnostics only.
            }
        }

        return null;
    }

    public async Task<string?> GetModelFtypeAsync(string serverUrl, string? modelId, CancellationToken cancellationToken = default)
    {
        var endpoints = new[] { "/v1/models", "/models" };
        foreach (var endpoint in endpoints)
        {
            try
            {
                using var response = await _httpClient.GetAsync(BuildUri(serverUrl, endpoint), cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    continue;
                }

                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var ftype = TryExtractModelFtype(body, modelId);
                if (!string.IsNullOrWhiteSpace(ftype))
                {
                    return ftype;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                // Best-effort diagnostics only.
            }
        }

        return null;
    }

    public static string BuildChatRequestJsonForDiagnostics(
        string model,
        string systemPrompt,
        string userPrompt,
        LlamaRequestOptions options)
        => BuildChatRequestJsonForDiagnostics(
            model,
            [ChatMessageInput.System(systemPrompt), ChatMessageInput.User(userPrompt)],
            options);

    public static string BuildChatRequestJsonForDiagnostics(
        string model,
        IReadOnlyList<ChatMessageInput> messages,
        LlamaRequestOptions options)
    {
        var firstAttempt = BuildAttempts(options)[0];
        var request = BuildChatRequest(
            model,
            messages,
            options,
            firstAttempt.IncludeResponseFormat,
            firstAttempt.ThinkingMode,
            firstAttempt.IncludeReasoningBudget,
            firstAttempt.StripMessageReasoning,
            stream: options.AbortOnLoop);
        return JsonSerializer.Serialize(request, JsonOptions);
    }

    public Task<ChatCompletionResult> CreateChatCompletionAsync(
        string serverUrl,
        string model,
        string systemPrompt,
        string userPrompt,
        LlamaRequestOptions? options = null,
        IProgress<ChatStreamDelta>? streamProgress = null,
        CancellationToken cancellationToken = default,
        CancellationToken manualAbortToken = default,
        RunStreamSink? streamSink = null)
    {
        var messages = new List<ChatMessageInput>(2);
        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            messages.Add(ChatMessageInput.System(systemPrompt));
        }

        messages.Add(ChatMessageInput.User(userPrompt));
        return CreateChatCompletionAsync(
            serverUrl,
            model,
            messages,
            options,
            streamProgress,
            cancellationToken,
            manualAbortToken,
            streamSink);
    }

    public async Task<ChatCompletionResult> CreateChatCompletionAsync(
        string serverUrl,
        string model,
        IReadOnlyList<ChatMessageInput> messages,
        LlamaRequestOptions? options = null,
        IProgress<ChatStreamDelta>? streamProgress = null,
        CancellationToken cancellationToken = default,
        CancellationToken manualAbortToken = default,
        RunStreamSink? streamSink = null)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new ArgumentException("A model id is required.", nameof(model));
        }

        if (messages is null || messages.Count == 0)
        {
            throw new ArgumentException("At least one chat message is required.", nameof(messages));
        }

        options ??= new LlamaRequestOptions();
        var allowedToolNames = ExtractAllowedToolNames(options.Tools);
        var toolsProvided = options.Tools is { Count: > 0 };

        var errors = new List<string>();
        var failedModesWithoutResponseFormat = new HashSet<(ThinkingWireMode Mode, bool IncludeBudget, bool StripMessageReasoning)>();
        ChatCompletionResult? firstSuccessful = null;
        var hasMessageReasoning = messages.Any(m => !string.IsNullOrWhiteSpace(m.ReasoningContent));
        var attempts = BuildAttempts(options, hasMessageReasoning);
        var discardedCompletionTokens = 0;
        var discardedAttempts = 0;

        for (var i = 0; i < attempts.Count; i++)
        {
            var attempt = attempts[i];
            if (attempt.IncludeResponseFormat
                && failedModesWithoutResponseFormat.Contains((attempt.ThinkingMode, attempt.IncludeReasoningBudget, attempt.StripMessageReasoning)))
            {
                continue;
            }

            if (i > 0)
            {
                streamSink?.ResetForNewAttempt();
            }

            streamProgress?.Report(ChatStreamDelta.AttemptStart(attempt.Label, i, attempts.Count));

            var useStreaming = streamProgress is not null || options.AbortOnLoop || streamSink is not null;
            var request = BuildChatRequest(
                model,
                messages,
                options,
                attempt.IncludeResponseFormat,
                attempt.ThinkingMode,
                attempt.IncludeReasoningBudget,
                attempt.StripMessageReasoning,
                stream: useStreaming);

            var completion = useStreaming
                ? await PostChatCompletionStreamingAsync(
                    serverUrl,
                    request,
                    toolsProvided,
                    allowedToolNames,
                    streamProgress,
                    options.AbortOnLoop,
                    options.AbortOnReasoningLoop,
                    streamSink,
                    options.MaxStreamChannelChars,
                    cancellationToken,
                    manualAbortToken).ConfigureAwait(false)
                : await PostChatCompletionAsync(
                    serverUrl,
                    request,
                    toolsProvided,
                    allowedToolNames,
                    cancellationToken,
                    manualAbortToken).ConfigureAwait(false);

            if (!completion.Success)
            {
                errors.Add($"{attempt.Label}: {completion.Error}");
                if (!attempt.IncludeResponseFormat)
                {
                    failedModesWithoutResponseFormat.Add((attempt.ThinkingMode, attempt.IncludeReasoningBudget, attempt.StripMessageReasoning));
                }

                if (completion.IsServerCrash)
                {
                    throw new LlamaServerCrashException(
                        $"Chat completion failed. Attempts: {string.Join(" | ", errors)}",
                        completion.FailureKind ?? "transport_error",
                        completion.HttpStatusCode);
                }

                continue;
            }

            var result = completion.Result! with
            {
                UsedResponseFormat = attempt.IncludeResponseFormat,
                RetriedWithoutResponseFormat = attempt.RetriedWithoutResponseFormat,
                UsedThinkingControl = attempt.ThinkingMode != ThinkingWireMode.None || attempt.IncludeReasoningBudget,
                RetriedWithoutThinkingControl = attempt.RetriedWithoutThinkingControl
            };

            if (discardedAttempts > 0)
            {
                result = result with
                {
                    CompletionTokens = result.CompletionTokens + discardedCompletionTokens,
                    DiscardedEmptyAttempts = discardedAttempts
                };
            }

            firstSuccessful ??= result;
            if (result.LoopDetected
                || result.ManuallyStopped
                || result.SafetyCapReached
                || string.Equals(result.FinishReason, "stream_error", StringComparison.OrdinalIgnoreCase)
                || string.Equals(result.FinishReason, "length", StringComparison.OrdinalIgnoreCase))
            {
                return result;
            }

            if (!ReturnedOnlyReasoning(result))
            {
                return result;
            }

            discardedAttempts++;
            discardedCompletionTokens += result.CompletionTokens ?? 0;
            errors.Add($"{attempt.Label}: server returned empty assistant content with {result.ReasoningContent.Length} chars reasoning_content (finish_reason='{result.FinishReason}').");
        }

        if (firstSuccessful is not null)
        {
            return firstSuccessful;
        }

        throw new InvalidOperationException($"Chat completion failed. Attempts: {string.Join(" | ", errors)}");
    }

    private static IReadOnlyList<ChatRequestAttempt> BuildAttempts(LlamaRequestOptions options, bool hasMessageReasoning = false)
    {
        var attempts = new List<ChatRequestAttempt>();

        void Add(bool includeResponseFormat, ThinkingWireMode thinkingMode, bool includeReasoningBudget, bool explicitRetriedWithoutThinking, bool stripMessageReasoning = false)
        {
            if (attempts.Any(a => a.IncludeResponseFormat == includeResponseFormat
                                  && a.ThinkingMode == thinkingMode
                                  && a.IncludeReasoningBudget == includeReasoningBudget
                                  && a.StripMessageReasoning == stripMessageReasoning))
            {
                return;
            }

            var anyEarlierUsedResponseFormat = attempts.Any(a => a.IncludeResponseFormat);
            var anyEarlierUsedThinkingControl = attempts.Any(a => a.ThinkingMode != ThinkingWireMode.None || a.IncludeReasoningBudget);

            attempts.Add(new ChatRequestAttempt(
                includeResponseFormat,
                thinkingMode,
                includeReasoningBudget,
                RetriedWithoutResponseFormat: !includeResponseFormat && anyEarlierUsedResponseFormat,
                RetriedWithoutThinkingControl: explicitRetriedWithoutThinking && anyEarlierUsedThinkingControl,
                StripMessageReasoning: stripMessageReasoning));
        }

        var normalizedEffort = options.DisableThinking ? "off" : ReasoningLevel.Normalize(options.ReasoningEffort);
        var hasTools = options.Tools is { Count: > 0 };
        var includeResponseFormatStages = !options.SkipResponseFormat && !hasTools;

        var thinkingStages = new List<(ThinkingWireMode Mode, bool IncludeBudget, bool RetriedWithoutControl)>();
        if (string.Equals(normalizedEffort, "off", StringComparison.Ordinal))
        {
            thinkingStages.Add((ThinkingWireMode.DisableThinking, options.ReasoningBudgetTokens == 0, false));
            thinkingStages.Add((ThinkingWireMode.None, false, true));
        }
        else if (normalizedEffort is "minimal" or "low" or "medium" or "high" or "xhigh")
        {
            var hasPositiveBudget = options.ReasoningBudgetTokens is > 0;
            thinkingStages.Add((ThinkingWireMode.EffortWithTemplateKwargs, hasPositiveBudget, false));
            thinkingStages.Add((ThinkingWireMode.EffortOnly, hasPositiveBudget, false));
            thinkingStages.Add((ThinkingWireMode.None, false, true));
        }
        else
        {
            var hasBudget = options.ReasoningBudgetTokens is >= 0;
            thinkingStages.Add((ThinkingWireMode.None, hasBudget, false));
            if (hasBudget)
            {
                thinkingStages.Add((ThinkingWireMode.None, false, true));
            }
        }

        foreach (var (mode, includeBudget, retried) in thinkingStages)
        {
            Add(includeResponseFormat: false, mode, includeBudget, retried, stripMessageReasoning: false);
            if (includeResponseFormatStages)
            {
                Add(includeResponseFormat: true, mode, includeBudget, retried, stripMessageReasoning: false);
            }
        }

        if (hasMessageReasoning)
        {
            Add(includeResponseFormat: false, ThinkingWireMode.None, includeReasoningBudget: false, explicitRetriedWithoutThinking: true, stripMessageReasoning: true);
        }

        return attempts;
    }

    private static Dictionary<string, object?> BuildChatRequest(
        string model,
        IReadOnlyList<ChatMessageInput> messages,
        LlamaRequestOptions options,
        bool includeResponseFormat,
        ThinkingWireMode thinkingMode,
        bool includeReasoningBudget,
        bool stripMessageReasoning,
        bool stream)
    {
        var wireMessages = new List<Dictionary<string, object?>>(messages.Count);
        foreach (var msg in messages)
        {
            var item = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["role"] = msg.Role
            };

            if (msg.Content is not null)
            {
                item["content"] = msg.Content;
            }
            else if (msg.ToolCalls is not { Count: > 0 })
            {
                item["content"] = string.Empty;
            }

            if (!stripMessageReasoning && !string.IsNullOrWhiteSpace(msg.ReasoningContent))
            {
                item["reasoning_content"] = msg.ReasoningContent;
            }

            if (msg.ToolCalls is { Count: > 0 })
            {
                item["tool_calls"] = msg.ToolCalls.Select(tc => new
                {
                    id = tc.Id,
                    type = string.IsNullOrWhiteSpace(tc.Type) ? "function" : tc.Type,
                    function = new
                    {
                        name = tc.Function.Name,
                        arguments = string.IsNullOrWhiteSpace(tc.Function.Arguments) ? "{}" : tc.Function.Arguments
                    }
                }).ToList();
            }

            if (!string.IsNullOrWhiteSpace(msg.ToolCallId))
            {
                item["tool_call_id"] = msg.ToolCallId;
            }

            if (!string.IsNullOrWhiteSpace(msg.Name))
            {
                item["name"] = msg.Name;
            }

            wireMessages.Add(item);
        }

        // Intentionally omit sampling overrides (temperature, top_p, top_k, min_p, ...)
        // unless explicitly configured by the user via options.Sampling, so server/AutoTuner
        // per-model tuning is preserved verbatim. Only seed is always forwarded.
        var request = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["model"] = model,
            ["messages"] = wireMessages,
            ["seed"] = options.Seed
        };

        if (stream)
        {
            request["stream"] = true;
            request["stream_options"] = new { include_usage = true };
        }

        if (options.MaxTokens > 0)
        {
            request["max_tokens"] = options.MaxTokens;
        }

        if (options.Tools is { Count: > 0 })
        {
            request["tools"] = options.Tools;
            if (!string.IsNullOrWhiteSpace(options.ToolChoice))
            {
                var trimmedChoice = options.ToolChoice.Trim();
                if (trimmedChoice.StartsWith('{'))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(trimmedChoice);
                        request["tool_choice"] = doc.RootElement.Clone();
                    }
                    catch (JsonException)
                    {
                        request["tool_choice"] = trimmedChoice;
                    }
                }
                else
                {
                    request["tool_choice"] = trimmedChoice;
                }
            }
        }

        if (options.Sampling is { HasAny: true } s)
        {
            if (s.Temperature.HasValue) request["temperature"] = s.Temperature.Value;
            if (s.TopP.HasValue) request["top_p"] = s.TopP.Value;
            if (s.TopK.HasValue) request["top_k"] = s.TopK.Value;
            if (s.MinP.HasValue) request["min_p"] = s.MinP.Value;
            if (s.RepeatPenalty.HasValue) request["repeat_penalty"] = s.RepeatPenalty.Value;
            if (s.PresencePenalty.HasValue) request["presence_penalty"] = s.PresencePenalty.Value;
            if (s.FrequencyPenalty.HasValue) request["frequency_penalty"] = s.FrequencyPenalty.Value;
            if (s.TypicalP.HasValue) request["typical_p"] = s.TypicalP.Value;
        }

        if (includeResponseFormat && (options.Tools is null || options.Tools.Count == 0))
        {
            request["response_format"] = new { type = "json_object" };
        }

        switch (thinkingMode)
        {
            case ThinkingWireMode.DisableThinking:
                request["chat_template_kwargs"] = new { enable_thinking = false };
                if (includeReasoningBudget && options.ReasoningBudgetTokens == 0)
                {
                    request["reasoning_budget"] = 0;
                }
                break;

            case ThinkingWireMode.EffortWithTemplateKwargs:
                {
                    var effort = ReasoningLevel.Normalize(options.ReasoningEffort);
                    request["reasoning_effort"] = effort;
                    request["chat_template_kwargs"] = new
                    {
                        enable_thinking = true,
                        reasoning_effort = effort
                    };
                    if (includeReasoningBudget && options.ReasoningBudgetTokens is > 0)
                    {
                        request["reasoning_budget"] = options.ReasoningBudgetTokens.Value;
                    }
                    break;
                }

            case ThinkingWireMode.EffortOnly:
                {
                    var effort = ReasoningLevel.Normalize(options.ReasoningEffort);
                    request["reasoning_effort"] = effort;
                    if (includeReasoningBudget && options.ReasoningBudgetTokens is > 0)
                    {
                        request["reasoning_budget"] = options.ReasoningBudgetTokens.Value;
                    }
                    break;
                }

            case ThinkingWireMode.None:
                if (includeReasoningBudget && options.ReasoningBudgetTokens is >= 0)
                {
                    request["reasoning_budget"] = options.ReasoningBudgetTokens.Value;
                }
                break;
        }

        return request;
    }

    private sealed record ChatPostOutcome(
        bool Success,
        ChatCompletionResult? Result,
        string Error,
        bool IsServerCrash = false,
        string? FailureKind = null,
        int? HttpStatusCode = null);

    private async Task<ChatPostOutcome> PostChatCompletionAsync(
        string serverUrl,
        Dictionary<string, object?> request,
        bool toolsProvided,
        IReadOnlySet<string>? allowedToolNames,
        CancellationToken cancellationToken,
        CancellationToken manualAbortToken)
    {
        var requestJson = JsonSerializer.Serialize(request, JsonOptions);
        using var linkedCancellation = CreateLinkedCancellation(cancellationToken, manualAbortToken);
        var operationToken = linkedCancellation?.Token ?? cancellationToken;

        try
        {
            using var content = new StringContent(requestJson, Encoding.UTF8, "application/json");
            using var response = await _httpClient.PostAsync(BuildUri(serverUrl, "/v1/chat/completions"), content, operationToken).ConfigureAwait(false);
            var responseText = await response.Content.ReadAsStringAsync(operationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var isServerCrash = ServerCrashDiagnostics.IsRetryableServerStatus(response.StatusCode, responseText);
                var statusCode = (int)response.StatusCode;
                return new ChatPostOutcome(
                    false,
                    null,
                    $"HTTP {statusCode} {response.ReasonPhrase}: {TrimForError(responseText)}",
                    IsServerCrash: isServerCrash,
                    FailureKind: isServerCrash ? $"http_{statusCode}" : null,
                    HttpStatusCode: statusCode);
            }

            try
            {
                var extracted = ExtractChatMessageContent(responseText);
                var (resolvedCalls, toolCallSource) = ResolveFinalToolCalls(
                    extracted.ToolCalls,
                    extracted.AssistantContent,
                    toolsProvided,
                    allowedToolNames);

                return new ChatPostOutcome(true, new ChatCompletionResult
                {
                    AssistantContent = extracted.AssistantContent,
                    ReasoningContent = extracted.ReasoningContent,
                    ToolCalls = resolvedCalls,
                    ToolCallSource = toolCallSource,
                    FinishReason = extracted.FinishReason,
                    PromptTokens = extracted.PromptTokens,
                    CompletionTokens = extracted.CompletionTokens,
                    Timings = extracted.Timings,
                    RawResponse = responseText,
                    RequestJson = requestJson,
                    UsedResponseFormat = requestJson.Contains("response_format", StringComparison.Ordinal),
                    UsedThinkingControl = ContainsThinkingControlFields(requestJson),
                    RetriedWithoutResponseFormat = false,
                    RetriedWithoutThinkingControl = false
                }, string.Empty);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                return new ChatPostOutcome(false, null, $"Could not parse chat response: {ex.Message}. Raw: {TrimForError(responseText)}");
            }
        }
        catch (OperationCanceledException) when (IsManualAbort(manualAbortToken, cancellationToken))
        {
            return new ChatPostOutcome(true, CreateManualAbortResult(requestJson, string.Empty, string.Empty, string.Empty), string.Empty);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            var failureKind = ServerCrashDiagnostics.TryClassifyTransportException(ex, out var classified) ? classified : "connection_error";
            return new ChatPostOutcome(false, null, $"Request failed: {ex.Message}", IsServerCrash: true, FailureKind: failureKind);
        }
    }

    private async Task<ChatPostOutcome> PostChatCompletionStreamingAsync(
        string serverUrl,
        Dictionary<string, object?> request,
        bool toolsProvided,
        IReadOnlySet<string>? allowedToolNames,
        IProgress<ChatStreamDelta>? streamProgress,
        bool abortOnLoop,
        bool abortOnReasoningLoop,
        RunStreamSink? streamSink,
        int maxChannelChars,
        CancellationToken cancellationToken,
        CancellationToken manualAbortToken)
    {
        var requestJson = JsonSerializer.Serialize(request, JsonOptions);
        var contentBuilder = new StringBuilder();
        var reasoningBuilder = new StringBuilder();
        var rawBuilder = streamSink is null ? new StringBuilder() : null;
        var nonSseBuilder = new StringBuilder();
        var toolCallAccumulators = new Dictionary<int, ToolCallAccumulator>();
        var effectiveMaxChannelChars = maxChannelChars > 0 ? maxChannelChars : RunStreamSink.DefaultMaxChannelChars;
        var finishReason = string.Empty;
        int? promptTokens = null;
        int? completionTokens = null;
        StageTimingsTelemetry? timings = null;
        var loopDetected = false;
        var loopDetectedInReasoning = false;
        var loopDiagnosticsSummary = string.Empty;
        var safetyCapReached = false;
        var safetyCapReason = string.Empty;
        var sawSseData = false;
        var sawDoneMarker = false;
        string? serverFailureKind = null;
        string? streamErrorDetail = null;
        var loopState = new StreamLoopState(abortOnReasoningLoop);

        using var streamTimeout = _httpClient.Timeout == Timeout.InfiniteTimeSpan ? null : new CancellationTokenSource(_httpClient.Timeout);
        using var linkedCancellation = streamTimeout is null
            ? CreateLinkedCancellation(cancellationToken, manualAbortToken)
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, manualAbortToken, streamTimeout.Token);
        var operationToken = linkedCancellation?.Token ?? cancellationToken;

        try
        {
            using var content = new StringContent(requestJson, Encoding.UTF8, "application/json");
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, BuildUri(serverUrl, "/v1/chat/completions"))
            {
                Content = content
            };
            httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

            using var response = await _httpClient
                .SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, operationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(operationToken).ConfigureAwait(false);
                var isServerCrash = ServerCrashDiagnostics.IsRetryableServerStatus(response.StatusCode, errorBody);
                var statusCode = (int)response.StatusCode;
                return new ChatPostOutcome(
                    false,
                    null,
                    $"HTTP {statusCode} {response.ReasonPhrase}: {TrimForError(errorBody)}",
                    IsServerCrash: isServerCrash,
                    FailureKind: isServerCrash ? $"http_{statusCode}" : null,
                    HttpStatusCode: statusCode);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(operationToken).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);

            while (true)
            {
                string? line;
                if (!sawSseData)
                {
                    line = await reader.ReadLineAsync(operationToken).ConfigureAwait(false);
                }
                else
                {
                    using var chunkIdleCts = CancellationTokenSource.CreateLinkedTokenSource(operationToken);
                    chunkIdleCts.CancelAfter(TimeSpan.FromSeconds(BenchmarkDefaults.StreamInterChunkIdleTimeoutSeconds));
                    try
                    {
                        line = await reader.ReadLineAsync(chunkIdleCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!operationToken.IsCancellationRequested && chunkIdleCts.IsCancellationRequested)
                    {
                        response.Dispose();
                        var emittedChars = contentBuilder.Length + reasoningBuilder.Length;
                        return new ChatPostOutcome(
                            false,
                            null,
                            $"SSE token stream stalled for >{BenchmarkDefaults.StreamInterChunkIdleTimeoutSeconds}s mid-generation after emitting {emittedChars} chars (backend deadlock).",
                            IsServerCrash: true,
                            FailureKind: "stream_stall");
                    }
                }

                if (line is null)
                {
                    break;
                }

                operationToken.ThrowIfCancellationRequested();

                if (line.Length == 0 || line[0] == ':')
                {
                    continue;
                }

                if (!line.StartsWith("data:", StringComparison.Ordinal))
                {
                    var hasRaw = streamSink is not null ? streamSink.RawResponseChars > 0 : rawBuilder!.Length > 0;
                    if (!hasRaw && contentBuilder.Length == 0 && reasoningBuilder.Length == 0 && toolCallAccumulators.Count == 0)
                    {
                        nonSseBuilder.AppendLine(line);
                    }
                    continue;
                }

                var payload = line["data:".Length..].Trim();
                if (payload.Length == 0)
                {
                    continue;
                }

                if (string.Equals(payload, "[DONE]", StringComparison.Ordinal))
                {
                    sawDoneMarker = true;
                    break;
                }

                sawSseData = true;

                if (streamSink is not null)
                {
                    if (!streamSink.WriteRawPayloadLine(payload))
                    {
                        safetyCapReached = true;
                        safetyCapReason = streamSink.SafetyCapReason;
                        finishReason = SafetyCapFinishReason;
                        streamProgress?.Report(ChatStreamDelta.LoopDetected($"Safety cap reached: {safetyCapReason}"));
                        break;
                    }
                }
                else
                {
                    rawBuilder!.AppendLine(payload);
                }

                finishReason = ConsumeStreamChunk(
                    payload,
                    contentBuilder,
                    reasoningBuilder,
                    toolCallAccumulators,
                    streamSink,
                    effectiveMaxChannelChars,
                    finishReason,
                    streamProgress,
                    ref promptTokens,
                    ref completionTokens,
                    ref timings,
                    ref safetyCapReached,
                    ref safetyCapReason);
                if (safetyCapReached)
                {
                    finishReason = SafetyCapFinishReason;
                    streamProgress?.Report(ChatStreamDelta.LoopDetected($"Safety cap reached: {safetyCapReason}"));
                    break;
                }

                if (abortOnLoop && loopState.TryDetect(contentBuilder, reasoningBuilder, out var diagnosticsSummary, out var inReasoning))
                {
                    loopDetected = true;
                    loopDetectedInReasoning = inReasoning;
                    loopDiagnosticsSummary = diagnosticsSummary;
                    finishReason = LoopDetectedFinishReason;
                    streamProgress?.Report(ChatStreamDelta.LoopDetected(diagnosticsSummary));
                    break;
                }
            }

            if (sawSseData
                && !sawDoneMarker
                && string.IsNullOrWhiteSpace(finishReason)
                && !loopDetected
                && !safetyCapReached)
            {
                if (contentBuilder.Length == 0 && reasoningBuilder.Length == 0 && toolCallAccumulators.Count == 0)
                {
                    return new ChatPostOutcome(
                        false,
                        null,
                        "SSE stream ended unexpectedly before emitting any token or [DONE] (server likely crashed).",
                        IsServerCrash: true,
                        FailureKind: "stream_error");
                }

                finishReason = "stream_error";
                serverFailureKind = "stream_error";
                streamErrorDetail = "SSE stream ended unexpectedly before [DONE] or finish_reason (server likely crashed).";
            }
        }
        catch (OperationCanceledException) when (IsManualAbort(manualAbortToken, cancellationToken))
        {
            streamSink?.Flush();
            var abortedCalls = BuildAccumulatedToolCalls(toolCallAccumulators);
            var (resolvedCalls, toolCallSource) = ResolveFinalToolCalls(abortedCalls, contentBuilder.ToString(), toolsProvided, allowedToolNames);
            return new ChatPostOutcome(true, BuildStreamingResult(
                requestJson,
                contentBuilder,
                reasoningBuilder,
                resolvedCalls,
                toolCallSource,
                rawBuilder,
                streamSink,
                finishReason,
                loopDetected,
                loopDetectedInReasoning,
                loopDiagnosticsSummary,
                safetyCapReached,
                safetyCapReason,
                manuallyStopped: true,
                promptTokens: promptTokens,
                completionTokens: completionTokens,
                timings: timings), string.Empty);
        }
        catch (OperationCanceledException) when (streamTimeout?.IsCancellationRequested == true
                                                  && !cancellationToken.IsCancellationRequested
                                                  && !manualAbortToken.IsCancellationRequested)
        {
            if (contentBuilder.Length == 0 && reasoningBuilder.Length == 0 && toolCallAccumulators.Count == 0)
            {
                return new ChatPostOutcome(false, null, $"Streaming read exceeded the request timeout of {_httpClient.Timeout}.");
            }

            finishReason = "stream_timeout";
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or JsonException)
        {
            var isTransportCrash = ex is IOException or HttpRequestException;
            var classifiedKind = isTransportCrash
                ? (ServerCrashDiagnostics.TryClassifyTransportException(ex, out var classified) ? classified : "stream_error")
                : null;

            if (contentBuilder.Length == 0 && reasoningBuilder.Length == 0 && toolCallAccumulators.Count == 0)
            {
                return new ChatPostOutcome(
                    false,
                    null,
                    $"Streaming read failed: {ex.Message}",
                    IsServerCrash: isTransportCrash,
                    FailureKind: classifiedKind);
            }

            if (string.IsNullOrWhiteSpace(finishReason) || string.Equals(finishReason, "stop", StringComparison.OrdinalIgnoreCase))
            {
                finishReason = "stream_error";
                serverFailureKind = classifiedKind ?? "stream_error";
                streamErrorDetail = $"{ex.GetType().Name}: {ex.Message}";
            }
        }

        var rawReceivedChars = streamSink?.RawResponseChars ?? rawBuilder!.Length;
        if (rawReceivedChars == 0 && nonSseBuilder.Length > 0 && contentBuilder.Length == 0 && reasoningBuilder.Length == 0 && toolCallAccumulators.Count == 0)
        {
            try
            {
                var fallbackText = nonSseBuilder.ToString();
                var extracted = ExtractChatMessageContent(fallbackText);
                var (resolvedFallbackCalls, fallbackSource) = ResolveFinalToolCalls(
                    extracted.ToolCalls,
                    extracted.AssistantContent,
                    toolsProvided,
                    allowedToolNames);
                var trimmedFallback = fallbackText.TrimEnd();
                streamSink?.WriteRawText(trimmedFallback);
                return new ChatPostOutcome(true, new ChatCompletionResult
                {
                    AssistantContent = extracted.AssistantContent,
                    ReasoningContent = extracted.ReasoningContent,
                    ToolCalls = resolvedFallbackCalls,
                    ToolCallSource = fallbackSource,
                    FinishReason = extracted.FinishReason,
                    PromptTokens = extracted.PromptTokens,
                    CompletionTokens = extracted.CompletionTokens,
                    Timings = extracted.Timings,
                    RawResponse = streamSink is null ? trimmedFallback : string.Empty,
                    RawResponseChars = trimmedFallback.Length,
                    RawResponsePath = streamSink?.RawResponsePath,
                    ResponsePath = streamSink?.ResponsePath,
                    ReasoningPath = streamSink?.ReasoningPath,
                    RequestJson = requestJson,
                    UsedResponseFormat = requestJson.Contains("response_format", StringComparison.Ordinal),
                    UsedThinkingControl = ContainsThinkingControlFields(requestJson),
                    RetriedWithoutResponseFormat = false,
                    RetriedWithoutThinkingControl = false
                }, string.Empty);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                return new ChatPostOutcome(false, null, $"Could not parse non-SSE chat response: {ex.Message}. Raw: {TrimForError(nonSseBuilder.ToString())}");
            }
        }

        streamSink?.Flush();
        var nativeCalls = BuildAccumulatedToolCalls(toolCallAccumulators);
        var (finalToolCalls, finalSource) = ResolveFinalToolCalls(nativeCalls, contentBuilder.ToString(), toolsProvided, allowedToolNames);

        return new ChatPostOutcome(true, BuildStreamingResult(
            requestJson,
            contentBuilder,
            reasoningBuilder,
            finalToolCalls,
            finalSource,
            rawBuilder,
            streamSink,
            finishReason,
            loopDetected,
            loopDetectedInReasoning,
            loopDiagnosticsSummary,
            safetyCapReached,
            safetyCapReason,
            manuallyStopped: false,
            promptTokens: promptTokens,
            completionTokens: completionTokens,
            timings: timings,
            serverFailureKind: serverFailureKind,
            streamErrorDetail: streamErrorDetail), string.Empty);
    }

    private static ChatCompletionResult BuildStreamingResult(
        string requestJson,
        StringBuilder contentBuilder,
        StringBuilder reasoningBuilder,
        IReadOnlyList<ChatToolCall> toolCalls,
        string toolCallSource,
        StringBuilder? rawBuilder,
        RunStreamSink? streamSink,
        string finishReason,
        bool loopDetected,
        bool loopDetectedInReasoning,
        string loopDiagnosticsSummary,
        bool safetyCapReached,
        string safetyCapReason,
        bool manuallyStopped,
        int? promptTokens,
        int? completionTokens,
        StageTimingsTelemetry? timings = null,
        string? serverFailureKind = null,
        string? streamErrorDetail = null)
    {
        var inlineRaw = rawBuilder is null ? string.Empty : rawBuilder.ToString().TrimEnd();
        var rawChars = streamSink is not null ? streamSink.RawResponseChars : inlineRaw.Length;
        return new ChatCompletionResult
        {
            AssistantContent = contentBuilder.ToString(),
            ReasoningContent = reasoningBuilder.ToString(),
            ToolCalls = toolCalls,
            ToolCallSource = toolCallSource,
            FinishReason = manuallyStopped ? ManualAbortFinishReason : finishReason,
            PromptTokens = promptTokens,
            CompletionTokens = completionTokens,
            Timings = timings,
            LoopDetected = loopDetected,
            LoopDetectedInReasoning = loopDetectedInReasoning,
            LoopDiagnosticsSummary = loopDiagnosticsSummary,
            SafetyCapReached = safetyCapReached,
            SafetyCapReason = safetyCapReason,
            ManuallyStopped = manuallyStopped,
            RawResponse = inlineRaw,
            RawResponseChars = rawChars,
            RawResponsePath = streamSink?.RawResponsePath,
            ResponsePath = streamSink?.ResponsePath,
            ReasoningPath = streamSink?.ReasoningPath,
            RequestJson = requestJson,
            UsedResponseFormat = requestJson.Contains("response_format", StringComparison.Ordinal),
            UsedThinkingControl = ContainsThinkingControlFields(requestJson),
            RetriedWithoutResponseFormat = false,
            RetriedWithoutThinkingControl = false,
            ServerFailureKind = serverFailureKind,
            StreamErrorDetail = streamErrorDetail
        };
    }

    private static ChatCompletionResult CreateManualAbortResult(
        string requestJson,
        string assistantContent,
        string reasoningContent,
        string rawResponse)
    {
        return new ChatCompletionResult
        {
            AssistantContent = assistantContent,
            ReasoningContent = reasoningContent,
            FinishReason = ManualAbortFinishReason,
            ManuallyStopped = true,
            RawResponse = rawResponse,
            RequestJson = requestJson,
            UsedResponseFormat = requestJson.Contains("response_format", StringComparison.Ordinal),
            UsedThinkingControl = ContainsThinkingControlFields(requestJson),
            RetriedWithoutResponseFormat = false,
            RetriedWithoutThinkingControl = false
        };
    }

    private static bool ContainsThinkingControlFields(string requestJson)
        => requestJson.Contains("chat_template_kwargs", StringComparison.Ordinal)
           || requestJson.Contains("reasoning_effort", StringComparison.Ordinal)
           || requestJson.Contains("reasoning_budget", StringComparison.Ordinal);

    private static CancellationTokenSource? CreateLinkedCancellation(CancellationToken cancellationToken, CancellationToken manualAbortToken)
    {
        return manualAbortToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, manualAbortToken)
            : null;
    }

    private static bool IsManualAbort(CancellationToken manualAbortToken, CancellationToken globalCancellationToken)
        => manualAbortToken.IsCancellationRequested && !globalCancellationToken.IsCancellationRequested;

    private sealed class ToolCallAccumulator(int index)
    {
        public int Index { get; } = index;
        public StringBuilder Id { get; } = new();
        public string Type { get; set; } = "function";
        public StringBuilder FunctionName { get; } = new();
        public StringBuilder FunctionArguments { get; } = new();
    }

    private static string ConsumeStreamChunk(
        string payloadJson,
        StringBuilder contentBuilder,
        StringBuilder reasoningBuilder,
        Dictionary<int, ToolCallAccumulator> toolCallAccumulators,
        RunStreamSink? streamSink,
        int maxChannelChars,
        string finishReason,
        IProgress<ChatStreamDelta>? streamProgress,
        ref int? promptTokens,
        ref int? completionTokens,
        ref StageTimingsTelemetry? timings,
        ref bool safetyCapReached,
        ref string safetyCapReason)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payloadJson);
        }
        catch (JsonException)
        {
            return finishReason;
        }

        using (document)
        {
            var root = document.RootElement;
            ReadUsage(root, ref promptTokens, ref completionTokens);
            ReadTimings(root, ref timings);
            if (!root.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0)
            {
                return finishReason;
            }

            var firstChoice = choices[0];

            if (firstChoice.TryGetProperty("finish_reason", out var finishReasonElement) &&
                finishReasonElement.ValueKind == JsonValueKind.String)
            {
                var value = finishReasonElement.GetString();
                if (!string.IsNullOrEmpty(value))
                {
                    finishReason = value;
                }
            }

            if (!firstChoice.TryGetProperty("delta", out var deltaContainer))
            {
                return finishReason;
            }

            var contentPiece = deltaContainer.TryGetProperty("content", out var contentElement)
                ? ReadElementAsString(contentElement)
                : string.Empty;

            var reasoningPiece = string.Empty;
            if (deltaContainer.TryGetProperty("reasoning_content", out var reasoningElement))
            {
                reasoningPiece = ReadElementAsString(reasoningElement);
            }
            else if (deltaContainer.TryGetProperty("reasoning", out var altReasoningElement))
            {
                reasoningPiece = ReadElementAsString(altReasoningElement);
            }

            if (!string.IsNullOrEmpty(reasoningPiece))
            {
                if (streamSink is not null && !streamSink.WriteReasoningDelta(reasoningPiece))
                {
                    safetyCapReached = true;
                    safetyCapReason = streamSink.SafetyCapReason;
                    return finishReason;
                }

                if (reasoningBuilder.Length + reasoningPiece.Length > maxChannelChars)
                {
                    safetyCapReached = true;
                    safetyCapReason = $"reasoning trace exceeded safety cap ({maxChannelChars:N0} chars)";
                    return finishReason;
                }

                reasoningBuilder.Append(reasoningPiece);
                streamProgress?.Report(ChatStreamDelta.Reasoning(reasoningPiece));
            }

            if (!string.IsNullOrEmpty(contentPiece))
            {
                if (streamSink is not null && !streamSink.WriteContentDelta(contentPiece))
                {
                    safetyCapReached = true;
                    safetyCapReason = streamSink.SafetyCapReason;
                    return finishReason;
                }

                if (contentBuilder.Length + contentPiece.Length > maxChannelChars)
                {
                    safetyCapReached = true;
                    safetyCapReason = $"assistant content exceeded safety cap ({maxChannelChars:N0} chars)";
                    return finishReason;
                }

                contentBuilder.Append(contentPiece);
                streamProgress?.Report(ChatStreamDelta.Content(contentPiece));
            }

            if (deltaContainer.TryGetProperty("tool_calls", out var toolCallsDelta) && toolCallsDelta.ValueKind == JsonValueKind.Array)
            {
                foreach (var tcDelta in toolCallsDelta.EnumerateArray())
                {
                    if (tcDelta.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var idChunk = tcDelta.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                        ? idEl.GetString()
                        : null;

                    int index;
                    if (tcDelta.TryGetProperty("index", out var idxEl) && idxEl.TryGetInt32(out var parsedIdx) && parsedIdx >= 0)
                    {
                        index = parsedIdx;
                    }
                    else if (!string.IsNullOrEmpty(idChunk) && toolCallAccumulators.Count > 0)
                    {
                        var lastIndex = toolCallAccumulators.Keys.Max();
                        var lastAcc = toolCallAccumulators[lastIndex];
                        index = lastAcc.Id.Length > 0 && !string.Equals(lastAcc.Id.ToString(), idChunk, StringComparison.Ordinal)
                            ? lastIndex + 1
                            : lastIndex;
                    }
                    else
                    {
                        index = toolCallAccumulators.Count > 0 ? toolCallAccumulators.Keys.Max() : 0;
                    }

                    if (!toolCallAccumulators.TryGetValue(index, out var acc))
                    {
                        acc = new ToolCallAccumulator(index);
                        toolCallAccumulators[index] = acc;
                    }

                    if (!string.IsNullOrEmpty(idChunk))
                    {
                        if (acc.Id.Length == 0)
                        {
                            acc.Id.Append(idChunk);
                        }
                        else if (!string.Equals(acc.Id.ToString(), idChunk, StringComparison.Ordinal))
                        {
                            acc.Id.Append(idChunk);
                        }
                    }

                    if (tcDelta.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String)
                    {
                        var typeStr = typeEl.GetString();
                        if (!string.IsNullOrWhiteSpace(typeStr))
                        {
                            acc.Type = typeStr;
                        }
                    }

                    if (tcDelta.TryGetProperty("function", out var fnEl) && fnEl.ValueKind == JsonValueKind.Object)
                    {
                        if (fnEl.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String)
                        {
                            var nameChunk = nameEl.GetString();
                            if (!string.IsNullOrEmpty(nameChunk))
                            {
                                var currentName = acc.FunctionName.ToString();
                                if (currentName.Length == 0 || !string.Equals(currentName, nameChunk, StringComparison.Ordinal))
                                {
                                    acc.FunctionName.Append(nameChunk);
                                    streamProgress?.Report(ChatStreamDelta.ToolCall(nameChunk));
                                }
                            }
                        }

                        if (fnEl.TryGetProperty("arguments", out var argsEl))
                        {
                            var argsChunk = ReadElementAsString(argsEl);
                            if (!string.IsNullOrEmpty(argsChunk))
                            {
                                if (acc.FunctionArguments.Length + argsChunk.Length > maxChannelChars)
                                {
                                    safetyCapReached = true;
                                    safetyCapReason = $"tool_calls arguments exceeded safety cap ({maxChannelChars:N0} chars)";
                                    return finishReason;
                                }

                                acc.FunctionArguments.Append(argsChunk);
                                streamProgress?.Report(ChatStreamDelta.ToolCall(argsChunk));
                            }
                        }
                    }
                }
            }
        }

        return finishReason;
    }

    private static IReadOnlyList<ChatToolCall> BuildAccumulatedToolCalls(Dictionary<int, ToolCallAccumulator> accumulators)
    {
        if (accumulators.Count == 0)
        {
            return Array.Empty<ChatToolCall>();
        }

        var result = new List<ChatToolCall>(accumulators.Count);
        foreach (var (_, acc) in accumulators.OrderBy(kvp => kvp.Key))
        {
            var id = acc.Id.Length > 0 ? acc.Id.ToString() : $"call_{acc.Index}";
            var name = acc.FunctionName.ToString();
            var args = acc.FunctionArguments.Length > 0 ? acc.FunctionArguments.ToString() : "{}";
            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(args))
            {
                continue;
            }

            result.Add(new ChatToolCall
            {
                Index = acc.Index,
                Id = id,
                Type = acc.Type,
                Function = new ChatToolCallFunction
                {
                    Name = name,
                    Arguments = args
                }
            });
        }

        return result;
    }

    private static (
        string AssistantContent,
        string ReasoningContent,
        IReadOnlyList<ChatToolCall> ToolCalls,
        string FinishReason,
        int? PromptTokens,
        int? CompletionTokens,
        StageTimingsTelemetry? Timings) ExtractChatMessageContent(string responseText)
    {
        using var document = JsonDocument.Parse(responseText);
        var root = document.RootElement;
        int? promptTokens = null;
        int? completionTokens = null;
        StageTimingsTelemetry? timings = null;
        ReadUsage(root, ref promptTokens, ref completionTokens);
        ReadTimings(root, ref timings);

        if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
        {
            var firstChoice = choices[0];
            var finishReason = firstChoice.TryGetProperty("finish_reason", out var finishReasonElement)
                ? ReadElementAsString(finishReasonElement)
                : string.Empty;

            if (firstChoice.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object)
            {
                var assistantContent = message.TryGetProperty("content", out var content)
                    ? ReadElementAsString(content)
                    : string.Empty;

                var reasoningContent = string.Empty;
                if (message.TryGetProperty("reasoning_content", out var reasoning))
                {
                    reasoningContent = ReadElementAsString(reasoning);
                }
                else if (message.TryGetProperty("reasoning", out var altReasoning))
                {
                    reasoningContent = ReadElementAsString(altReasoning);
                }

                var toolCalls = ParseNativeMessageToolCalls(message);

                if (toolCalls.Count > 0
                    || !string.IsNullOrEmpty(assistantContent)
                    || !string.IsNullOrEmpty(reasoningContent)
                    || message.TryGetProperty("content", out _))
                {
                    return (assistantContent, reasoningContent, toolCalls, finishReason, promptTokens, completionTokens, timings);
                }
            }

            if (firstChoice.TryGetProperty("text", out var text))
            {
                return (ReadElementAsString(text), string.Empty, Array.Empty<ChatToolCall>(), finishReason, promptTokens, completionTokens, timings);
            }
        }

        if (root.TryGetProperty("content", out var directContent))
        {
            return (ReadElementAsString(directContent), string.Empty, Array.Empty<ChatToolCall>(), string.Empty, promptTokens, completionTokens, timings);
        }

        throw new InvalidOperationException("The response does not contain choices[0].message.content, reasoning_content, or tool_calls.");
    }

    private static IReadOnlyList<ChatToolCall> ParseNativeMessageToolCalls(JsonElement message)
    {
        if (!message.TryGetProperty("tool_calls", out var toolCallsEl) || toolCallsEl.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<ChatToolCall>();
        }

        var list = new List<ChatToolCall>();
        var idx = 0;
        foreach (var item in toolCallsEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                idx++;
                continue;
            }

            var index = item.TryGetProperty("index", out var indexEl) && indexEl.TryGetInt32(out var parsedIndex) ? parsedIndex : idx;
            var id = item.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                ? (idEl.GetString() ?? $"call_{index}")
                : $"call_{index}";
            var type = item.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String
                ? (typeEl.GetString() ?? "function")
                : "function";

            var fnName = string.Empty;
            var fnArgs = "{}";
            if (item.TryGetProperty("function", out var fnEl) && fnEl.ValueKind == JsonValueKind.Object)
            {
                if (fnEl.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String)
                {
                    fnName = nameEl.GetString() ?? string.Empty;
                }

                if (fnEl.TryGetProperty("arguments", out var argsEl))
                {
                    fnArgs = argsEl.ValueKind switch
                    {
                        JsonValueKind.String => argsEl.GetString() ?? "{}",
                        JsonValueKind.Object or JsonValueKind.Array => argsEl.GetRawText(),
                        _ => "{}"
                    };
                }
            }

            if (!string.IsNullOrWhiteSpace(fnName))
            {
                list.Add(new ChatToolCall
                {
                    Index = index,
                    Id = id,
                    Type = type,
                    Function = new ChatToolCallFunction
                    {
                        Name = fnName,
                        Arguments = fnArgs
                    }
                });
            }

            idx++;
        }

        return list;
    }

    private static (IReadOnlyList<ChatToolCall> ToolCalls, string Source) ResolveFinalToolCalls(
        IReadOnlyList<ChatToolCall> nativeCalls,
        string assistantContent,
        bool toolsProvided,
        IReadOnlySet<string>? allowedToolNames)
    {
        if (nativeCalls.Count > 0)
        {
            return (nativeCalls, "native");
        }

        var fallback = ExtractFallbackToolCalls(assistantContent, toolsProvided, allowedToolNames);
        if (fallback.Count > 0)
        {
            return (fallback, "text_fallback");
        }

        return (Array.Empty<ChatToolCall>(), "none");
    }

    /// <summary>
    /// Extracts fallback tool calls from XML tags (<c>&lt;tool_call&gt;</c>, <c>&lt;function_call&gt;</c>,
    /// Qwen <c>&lt;function=...&gt;&lt;parameter=...&gt;</c>) or bare JSON tool payloads when native
    /// <c>tool_calls</c> were not returned by the server. Ignores inline <c>&lt;think&gt;</c> reasoning.
    /// </summary>
    public static IReadOnlyList<ChatToolCall> ExtractFallbackToolCalls(
        string? assistantContent,
        bool allowBareJsonObjects = false,
        IReadOnlySet<string>? allowedToolNames = null)
    {
        if (string.IsNullOrWhiteSpace(assistantContent))
        {
            return Array.Empty<ChatToolCall>();
        }

        var (outputOnly, _) = LenientJsonRepair.ExtractInlineThinkBlocks(assistantContent);
        if (string.IsNullOrWhiteSpace(outputOnly))
        {
            return Array.Empty<ChatToolCall>();
        }

        var extracted = new List<ChatToolCall>();
        var tagMatches = ToolCallTagRegex().Matches(outputOnly);
        foreach (Match match in tagMatches)
        {
            var body = match.Groups["body"].Value.Trim();
            if (string.IsNullOrWhiteSpace(body))
            {
                continue;
            }

            var beforeCount = extracted.Count;
            TryExtractToolCallsFromJsonText(body, allowedToolNames, requireAllowedMatch: false, extracted);
            if (extracted.Count == beforeCount)
            {
                TryExtractXmlFunctionToolCalls(body, extracted);
            }
        }

        if (extracted.Count > 0)
        {
            return ReindexToolCalls(extracted);
        }

        // Direct Qwen3-style <function=...><parameter=...> blocks without outer <tool_call>.
        TryExtractXmlFunctionToolCalls(outputOnly, extracted);
        if (extracted.Count > 0)
        {
            return ReindexToolCalls(extracted);
        }

        if (allowBareJsonObjects)
        {
            foreach (var candidate in LenientJsonRepair.ExtractBalancedJsonCandidates(outputOnly))
            {
                TryExtractToolCallsFromJsonText(candidate, allowedToolNames, requireAllowedMatch: allowedToolNames is { Count: > 0 }, extracted);
                if (extracted.Count > 0)
                {
                    break;
                }
            }
        }

        return ReindexToolCalls(extracted);
    }

    private static void TryExtractToolCallsFromJsonText(
        string jsonText,
        IReadOnlySet<string>? allowedToolNames,
        bool requireAllowedMatch,
        List<ChatToolCall> target)
    {
        foreach (var candidate in new[] { jsonText }.Concat(LenientJsonRepair.ExtractBalancedJsonCandidates(jsonText)).Distinct(StringComparer.Ordinal))
        {
            using var doc = LenientJsonRepair.TryParseDocument(candidate, out _);
            if (doc is null)
            {
                continue;
            }

            var before = target.Count;
            ExtractFromJsonElement(doc.RootElement, allowedToolNames, requireAllowedMatch, target);
            if (target.Count > before)
            {
                return;
            }
        }
    }

    private static void ExtractFromJsonElement(
        JsonElement element,
        IReadOnlySet<string>? allowedToolNames,
        bool requireAllowedMatch,
        List<ChatToolCall> target)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                ExtractFromJsonElement(item, allowedToolNames, requireAllowedMatch, target);
            }

            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (element.TryGetProperty("tool_calls", out var nestedCalls) && nestedCalls.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in nestedCalls.EnumerateArray())
            {
                ExtractFromJsonElement(item, allowedToolNames, requireAllowedMatch, target);
            }

            return;
        }

        string? name = null;
        string? arguments = null;
        string? id = element.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;

        if (element.TryGetProperty("function", out var fnEl) && fnEl.ValueKind == JsonValueKind.Object)
        {
            name = fnEl.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString() : null;
            arguments = ReadArgumentsElement(fnEl, "arguments") ?? ReadArgumentsElement(fnEl, "parameters");
        }
        else if (element.TryGetProperty("name", out var directNameEl) && directNameEl.ValueKind == JsonValueKind.String)
        {
            name = directNameEl.GetString();
            arguments = ReadArgumentsElement(element, "arguments") ?? ReadArgumentsElement(element, "parameters");
            if (arguments is null && requireAllowedMatch)
            {
                return;
            }
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        if (requireAllowedMatch && allowedToolNames is { Count: > 0 } && !allowedToolNames.Contains(name))
        {
            return;
        }

        target.Add(new ChatToolCall
        {
            Index = target.Count,
            Id = string.IsNullOrWhiteSpace(id) ? $"call_fallback_{target.Count}" : id,
            Type = "function",
            Function = new ChatToolCallFunction
            {
                Name = name.Trim(),
                Arguments = string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments
            }
        });
    }

    private static string? ReadArgumentsElement(JsonElement obj, string propName)
    {
        if (!obj.TryGetProperty(propName, out var el))
        {
            return null;
        }

        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString() ?? "{}",
            JsonValueKind.Object or JsonValueKind.Array => el.GetRawText(),
            JsonValueKind.Null => "{}",
            _ => el.GetRawText()
        };
    }

    private static void TryExtractXmlFunctionToolCalls(string text, List<ChatToolCall> target)
    {
        foreach (Match fnMatch in XmlFunctionBlockRegex().Matches(text))
        {
            var name = fnMatch.Groups["name"].Value.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var body = fnMatch.Groups["body"].Value;
            var args = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (Match paramMatch in XmlParameterRegex().Matches(body))
            {
                var pName = paramMatch.Groups["pname"].Value.Trim();
                var pVal = paramMatch.Groups["pval"].Value.Trim();
                if (!string.IsNullOrWhiteSpace(pName))
                {
                    args[pName] = ParseXmlParameterValue(pVal);
                }
            }

            target.Add(new ChatToolCall
            {
                Index = target.Count,
                Id = $"call_fallback_{target.Count}",
                Type = "function",
                Function = new ChatToolCallFunction
                {
                    Name = name,
                    Arguments = JsonSerializer.Serialize(args)
                }
            });
        }
    }

    private static object? ParseXmlParameterValue(string raw)
    {
        if (raw.StartsWith('{') || raw.StartsWith('[') || raw is "true" or "false" or "null")
        {
            try
            {
                using var doc = JsonDocument.Parse(raw);
                return doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                // Fall back to string.
            }
        }

        if (long.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var l))
        {
            return l;
        }

        if (double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && double.IsFinite(d))
        {
            return d;
        }

        return raw;
    }

    private static IReadOnlyList<ChatToolCall> ReindexToolCalls(List<ChatToolCall> calls)
    {
        if (calls.Count == 0)
        {
            return Array.Empty<ChatToolCall>();
        }

        for (var i = 0; i < calls.Count; i++)
        {
            calls[i] = calls[i] with
            {
                Index = i,
                Id = string.IsNullOrWhiteSpace(calls[i].Id) ? $"call_fallback_{i}" : calls[i].Id
            };
        }

        return calls;
    }

    private static HashSet<string>? ExtractAllowedToolNames(IReadOnlyList<JsonElement>? tools)
    {
        if (tools is null || tools.Count == 0)
        {
            return null;
        }

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tool in tools)
        {
            if (tool.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (tool.TryGetProperty("function", out var fn)
                && fn.ValueKind == JsonValueKind.Object
                && fn.TryGetProperty("name", out var nameEl)
                && nameEl.ValueKind == JsonValueKind.String)
            {
                var name = nameEl.GetString();
                if (!string.IsNullOrWhiteSpace(name))
                {
                    set.Add(name.Trim());
                }
            }
            else if (tool.TryGetProperty("name", out var directNameEl) && directNameEl.ValueKind == JsonValueKind.String)
            {
                var name = directNameEl.GetString();
                if (!string.IsNullOrWhiteSpace(name))
                {
                    set.Add(name.Trim());
                }
            }
        }

        return set;
    }

    private static void ReadTimings(JsonElement root, ref StageTimingsTelemetry? timings)
    {
        if (!root.TryGetProperty("timings", out var t) || t.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        int? promptN = TryReadInt(t, "prompt_n");
        double? promptMs = TryReadDouble(t, "prompt_ms");
        double? promptPerSec = TryReadDouble(t, "prompt_per_second");
        int? predictedN = TryReadInt(t, "predicted_n");
        double? predictedMs = TryReadDouble(t, "predicted_ms");
        double? predictedPerSec = TryReadDouble(t, "predicted_per_second");
        int? cacheN = TryReadInt(t, "cache_n");
        int? draftN = TryReadInt(t, "draft_n");
        int? draftAccepted = TryReadInt(t, "draft_n_accepted");

        if (promptPerSec is null && promptN is > 0 && promptMs is > 0)
        {
            promptPerSec = Math.Round(promptN.Value / (promptMs.Value / 1000.0), 2);
        }

        if (predictedPerSec is null && predictedN is > 0 && predictedMs is > 0)
        {
            predictedPerSec = Math.Round(predictedN.Value / (predictedMs.Value / 1000.0), 2);
        }

        double? acceptRate = null;
        if (draftN is > 0 && draftAccepted is >= 0)
        {
            acceptRate = Math.Round(Math.Clamp((double)draftAccepted.Value / draftN.Value, 0.0, 1.0), 4);
        }

        if (promptN is null && predictedN is null && promptPerSec is null && predictedPerSec is null && draftN is null && cacheN is null)
        {
            return;
        }

        timings = new StageTimingsTelemetry
        {
            PromptN = promptN ?? timings?.PromptN,
            PromptMs = promptMs.HasValue ? Math.Round(promptMs.Value, 2) : timings?.PromptMs,
            PromptPerSecond = promptPerSec.HasValue ? Math.Round(promptPerSec.Value, 2) : timings?.PromptPerSecond,
            PredictedN = predictedN ?? timings?.PredictedN,
            PredictedMs = predictedMs.HasValue ? Math.Round(predictedMs.Value, 2) : timings?.PredictedMs,
            PredictedPerSecond = predictedPerSec.HasValue ? Math.Round(predictedPerSec.Value, 2) : timings?.PredictedPerSecond,
            CacheN = cacheN ?? timings?.CacheN,
            DraftN = draftN ?? timings?.DraftN,
            DraftNAccepted = draftAccepted ?? timings?.DraftNAccepted,
            DraftAcceptanceRate = acceptRate ?? timings?.DraftAcceptanceRate
        };

        static int? TryReadInt(JsonElement obj, string name)
        {
            if (!obj.TryGetProperty(name, out var prop))
            {
                return null;
            }

            return prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var value) ? value : null;
        }

        static double? TryReadDouble(JsonElement obj, string name)
        {
            if (!obj.TryGetProperty(name, out var prop))
            {
                return null;
            }

            return prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out var value) && double.IsFinite(value)
                ? value
                : null;
        }
    }

    private static void ReadUsage(JsonElement root, ref int? promptTokens, ref int? completionTokens)
    {
        if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (usage.TryGetProperty("prompt_tokens", out var prompt) && prompt.TryGetInt32(out var parsedPrompt))
        {
            promptTokens = parsedPrompt;
        }

        if (usage.TryGetProperty("completion_tokens", out var completion) && completion.TryGetInt32(out var parsedCompletion))
        {
            completionTokens = parsedCompletion;
        }
    }

    private static string ReadElementAsString(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
            JsonValueKind.String => element.GetString() ?? string.Empty,
            _ => element.GetRawText()
        };
    }

    private static bool ReturnedOnlyReasoning(ChatCompletionResult result)
        => result.ToolCalls.Count == 0
           && string.IsNullOrWhiteSpace(result.AssistantContent)
           && !string.IsNullOrWhiteSpace(result.ReasoningContent);

    private static string? TryExtractModelFtype(string body, string? requestedModelId)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var requested = (requestedModelId ?? string.Empty).Trim();
        JsonElement? fallback = null;

        foreach (var item in data.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var ftype = ReadMetaFtype(item);
            if (string.IsNullOrWhiteSpace(ftype))
            {
                continue;
            }

            fallback ??= item;

            if (item.TryGetProperty("id", out var idElement) &&
                idElement.ValueKind == JsonValueKind.String &&
                string.Equals(idElement.GetString(), requested, StringComparison.OrdinalIgnoreCase))
            {
                return ftype;
            }
        }

        if (fallback is JsonElement fb && fb.ValueKind == JsonValueKind.Object)
        {
            return ReadMetaFtype(fb);
        }

        return null;
    }

    private static string? ReadMetaFtype(JsonElement modelObject)
    {
        if (!modelObject.TryGetProperty("meta", out var meta) ||
            meta.ValueKind != JsonValueKind.Object ||
            !meta.TryGetProperty("ftype", out var ftype))
        {
            return null;
        }

        return ftype.ValueKind == JsonValueKind.String ? ftype.GetString() : null;
    }

    private async Task<string?> TryGetOptionalBodyAsync(string serverUrl, string endpoint, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClient.GetAsync(BuildUri(serverUrl, endpoint), cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }

            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                using var retry = new HttpClient { Timeout = _httpClient.Timeout };
                using var retryResponse = await retry.GetAsync(BuildUri(serverUrl, endpoint), cancellationToken).ConfigureAwait(false);
                if (retryResponse.IsSuccessStatusCode)
                {
                    return await retryResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // Best-effort diagnostics only.
        }

        return null;
    }

    internal static int? TryReadPositiveInt32(JsonElement obj, string propertyName)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(propertyName, out var el))
        {
            return null;
        }

        return el.ValueKind switch
        {
            JsonValueKind.Number when el.TryGetInt64(out var val) && val > 0 && val <= int.MaxValue => (int)val,
            JsonValueKind.String when int.TryParse(el.GetString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed) && parsed > 0 => parsed,
            _ => null
        };
    }

    internal static int? TryReadFirstPositiveInt32(JsonElement obj, params string[] propertyNames)
    {
        foreach (var name in propertyNames)
        {
            if (TryReadPositiveInt32(obj, name) is int value)
            {
                return value;
            }
        }

        return null;
    }

    private static int? TryExtractTrainContextSizeFromModelItem(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        int? fromMeta = null;
        if (item.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object)
        {
            fromMeta = TryReadFirstPositiveInt32(
                meta,
                "n_ctx_train",
                "model_train_ctx",
                "max_model_len",
                "max_position_embeddings",
                "context_length");
        }

        return fromMeta ?? TryReadFirstPositiveInt32(
            item,
            "n_ctx_train",
            "model_train_ctx",
            "max_model_len",
            "max_position_embeddings",
            "context_length");
    }

    private static int? TryExtractModelTrainContextSize(string body, string? requestedModelId)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var array = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
            ? data
            : root.ValueKind == JsonValueKind.Array
                ? root
                : default;

        if (array.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var requested = (requestedModelId ?? string.Empty).Trim();
        int? fallback = null;

        foreach (var item in array.EnumerateArray())
        {
            var trainCtx = TryExtractTrainContextSizeFromModelItem(item);
            if (!string.IsNullOrEmpty(requested)
                && item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty("id", out var idEl)
                && idEl.ValueKind == JsonValueKind.String
                && string.Equals(idEl.GetString(), requested, StringComparison.OrdinalIgnoreCase))
            {
                return trainCtx;
            }

            if (trainCtx is > 0)
            {
                fallback ??= trainCtx;
            }
        }

        return fallback;
    }

    private static int? TryExtractTrainContextSizeFromProps(string body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var direct = TryReadFirstPositiveInt32(
            root,
            "model_train_ctx",
            "n_ctx_train",
            "max_model_len",
            "max_position_embeddings",
            "context_length");
        if (direct is > 0)
        {
            return direct;
        }

        if (root.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object)
        {
            var fromMeta = TryReadFirstPositiveInt32(
                meta,
                "n_ctx_train",
                "model_train_ctx",
                "max_model_len",
                "max_position_embeddings",
                "context_length");
            if (fromMeta is > 0)
            {
                return fromMeta;
            }
        }

        if (root.TryGetProperty("default_generation_settings", out var settings) && settings.ValueKind == JsonValueKind.Object)
        {
            var fromSettings = TryReadFirstPositiveInt32(settings, "n_ctx_train", "model_train_ctx");
            if (fromSettings is > 0)
            {
                return fromSettings;
            }
        }

        return null;
    }

    private static IReadOnlyList<ServerModelInfo> ParseModelEntries(string body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var entries = new List<ServerModelInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddObject(JsonElement item)
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var idEl))
            {
                return;
            }

            var id = idEl.GetString();
            if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
            {
                return;
            }

            var ownedBy = item.TryGetProperty("owned_by", out var ownedEl) && ownedEl.ValueKind == JsonValueKind.String
                ? ownedEl.GetString()
                : null;
            int? nCtx = null;
            string? ftype = null;
            if (item.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object)
            {
                nCtx = TryReadPositiveInt32(meta, "n_ctx");

                if (meta.TryGetProperty("ftype", out var ftypeEl) && ftypeEl.ValueKind == JsonValueKind.String)
                {
                    ftype = ftypeEl.GetString();
                }
            }

            var trainCtx = TryExtractTrainContextSizeFromModelItem(item);
            entries.Add(new ServerModelInfo(id, ownedBy, nCtx, ftype, trainCtx));
        }

        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in data.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var s = item.GetString();
                    if (!string.IsNullOrWhiteSpace(s) && seen.Add(s))
                    {
                        entries.Add(new ServerModelInfo(s, null, null, null));
                    }
                }
                else
                {
                    AddObject(item);
                }
            }
        }
        else if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in root.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var s = item.GetString();
                    if (!string.IsNullOrWhiteSpace(s) && seen.Add(s))
                    {
                        entries.Add(new ServerModelInfo(s, null, null, null));
                    }
                }
                else
                {
                    AddObject(item);
                }
            }
        }

        return entries.OrderBy(e => e.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static int? ParseContextSize(string body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("default_generation_settings", out var settings)
                && TryReadPositiveInt32(settings, "n_ctx") is int settingsNCtx)
            {
                return settingsNCtx;
            }

            if (root.TryGetProperty("slots", out var slots) && slots.ValueKind == JsonValueKind.Array)
            {
                foreach (var slot in slots.EnumerateArray())
                {
                    if (TryReadPositiveInt32(slot, "n_ctx") is int slotCtx)
                    {
                        return slotCtx;
                    }
                }
            }

            if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object
                        && item.TryGetProperty("meta", out var meta)
                        && TryReadPositiveInt32(meta, "n_ctx") is int metaCtx)
                    {
                        return metaCtx;
                    }
                }
            }
        }

        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in root.EnumerateArray())
            {
                if (TryReadPositiveInt32(item, "n_ctx") is int slotCtx)
                {
                    return slotCtx;
                }
            }
        }

        return null;
    }

    private sealed class StreamLoopState(bool abortOnReasoningLoop)
    {
        private readonly ChannelLoopTracker _content = new(
            LoopCheckMinimumChars,
            LoopCheckIntervalChars,
            LoopConfirmationChecksRequired,
            OutputLoopDetector.DefaultStreamingWindowChars,
            conservativeReasoningMode: false);

        private readonly ChannelLoopTracker _reasoning = new(
            ReasoningLoopCheckMinimumChars,
            ReasoningLoopCheckIntervalChars,
            ReasoningLoopConfirmationChecksRequired,
            OutputLoopDetector.DefaultStreamingWindowChars,
            conservativeReasoningMode: true);

        public bool TryDetect(StringBuilder contentBuilder, StringBuilder reasoningBuilder, out string diagnosticsSummary, out bool inReasoning)
        {
            if (_content.TryDetect(contentBuilder, "assistant content", out diagnosticsSummary))
            {
                inReasoning = false;
                return true;
            }

            if (abortOnReasoningLoop
                && contentBuilder.Length == 0
                && _reasoning.TryDetect(reasoningBuilder, "reasoning_content (thinking)", out diagnosticsSummary))
            {
                inReasoning = true;
                return true;
            }

            diagnosticsSummary = string.Empty;
            inReasoning = false;
            return false;
        }

        private sealed class ChannelLoopTracker(
            int minimumChars,
            int intervalChars,
            int defaultRequiredChecks,
            int windowChars,
            bool conservativeReasoningMode)
        {
            private int _nextCheckAt = minimumChars;
            private int _consecutiveSuspicions;

            public bool TryDetect(StringBuilder builder, string label, out string diagnosticsSummary)
            {
                if (builder.Length < _nextCheckAt)
                {
                    diagnosticsSummary = string.Empty;
                    return false;
                }

                while (_nextCheckAt <= builder.Length)
                {
                    _nextCheckAt += intervalChars;
                }

                var tail = builder.Length <= windowChars
                    ? builder.ToString()
                    : builder.ToString(builder.Length - windowChars, windowChars);
                var diagnostics = conservativeReasoningMode
                    ? OutputLoopDetector.AnalyzeExtremeReasoningLoop(tail, windowChars)
                    : OutputLoopDetector.AnalyzeStreamingWindow(tail, windowChars);
                if (!diagnostics.HasSuspectedLoop)
                {
                    _consecutiveSuspicions = 0;
                    diagnosticsSummary = string.Empty;
                    return false;
                }

                var top = diagnostics.Repetitions.FirstOrDefault();
                // Count consecutive checks where a loop remains active instead of requiring
                // identical tail snippets, because suffix cycles rotate phase every intervalChars.
                _consecutiveSuspicions++;

                var isSuffixOrDriftingCycle = top?.Kind is "consecutive suffix cycle"
                    or "drifting numeric line loop"
                    or "extreme drifting numeric thinking loop";
                var requiredChecks = isSuffixOrDriftingCycle
                    ? Math.Min(defaultRequiredChecks, ReasoningSuffixCycleChecksRequired)
                    : defaultRequiredChecks;
                if (_consecutiveSuspicions < requiredChecks)
                {
                    diagnosticsSummary = string.Empty;
                    return false;
                }

                diagnosticsSummary = $"{label}: {diagnostics.Summary} (confirmed over {_consecutiveSuspicions} checks; total {builder.Length:N0} chars)";
                return true;
            }
        }
    }

    private enum ThinkingWireMode
    {
        None,
        DisableThinking,
        EffortWithTemplateKwargs,
        EffortOnly
    }

    private sealed record ChatRequestAttempt(
        bool IncludeResponseFormat,
        ThinkingWireMode ThinkingMode,
        bool IncludeReasoningBudget,
        bool RetriedWithoutResponseFormat,
        bool RetriedWithoutThinkingControl,
        bool StripMessageReasoning = false)
    {
        public string Label
        {
            get
            {
                var responseFormat = IncludeResponseFormat ? "with response_format" : "without response_format";
                var thinking = ThinkingMode switch
                {
                    ThinkingWireMode.DisableThinking => "with thinking disabled",
                    ThinkingWireMode.EffortWithTemplateKwargs => "with reasoning_effort + template kwargs",
                    ThinkingWireMode.EffortOnly => "with reasoning_effort only",
                    _ => IncludeReasoningBudget ? "with reasoning_budget only" : "without thinking control"
                };
                return StripMessageReasoning
                    ? $"{responseFormat}, {thinking}, without history reasoning_content"
                    : $"{responseFormat}, {thinking}";
            }
        }
    }

    private static Uri BuildUri(string serverUrl, string endpoint)
    {
        var baseUri = serverUrl.EndsWith('/') ? serverUrl : serverUrl + "/";
        return new Uri(new Uri(baseUri), endpoint.TrimStart('/'));
    }

    private static string TrimForError(string value)
    {
        const int maxLength = 1000;
        return value.Length <= maxLength ? value : value[..maxLength] + "...";
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _httpClient.Dispose();
        }
    }

    [GeneratedRegex(@"<(?:tool_call|function_call)\b[^>]*>(?<body>.*?)</(?:tool_call|function_call)>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex ToolCallTagRegex();

    [GeneratedRegex(@"<(?:function\s*=\s*(?<name>[^>\s]+)|invoke\s+name\s*=\s*[""'](?<name>[^""']+)[""'])\s*>(?<body>.*?)</(?:function|invoke)>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex XmlFunctionBlockRegex();

    [GeneratedRegex(@"<(?:parameter\s*=\s*(?<pname>[^>\s]+)|parameter\s+name\s*=\s*[""'](?<pname>[^""']+)[""'])\s*>(?<pval>.*?)</parameter>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex XmlParameterRegex();
}
