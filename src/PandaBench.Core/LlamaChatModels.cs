using System.Text.Json;
using System.Text.Json.Serialization;

namespace PandaBench.Core;

public sealed record ChatToolCallFunction
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("arguments")]
    public string Arguments { get; init; } = "{}";
}

public sealed record ChatToolCall
{
    [JsonPropertyName("index")]
    public int Index { get; init; }

    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; init; } = "function";

    [JsonPropertyName("function")]
    public ChatToolCallFunction Function { get; init; } = new();
}

public sealed record ChatMessageInput
{
    [JsonPropertyName("role")]
    public string Role { get; init; } = "user";

    [JsonPropertyName("content")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Content { get; init; }

    [JsonPropertyName("tool_calls")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ChatToolCall>? ToolCalls { get; init; }

    [JsonPropertyName("tool_call_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ToolCallId { get; init; }

    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }

    [JsonPropertyName("reasoning_content")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReasoningContent { get; init; }

    public static ChatMessageInput System(string content) => new() { Role = "system", Content = content };

    public static ChatMessageInput User(string content) => new() { Role = "user", Content = content };

    public static ChatMessageInput Assistant(
        string? content,
        IReadOnlyList<ChatToolCall>? toolCalls = null,
        string? reasoningContent = null) => new()
    {
        Role = "assistant",
        Content = content,
        ToolCalls = toolCalls is { Count: > 0 } ? toolCalls : null,
        ReasoningContent = string.IsNullOrWhiteSpace(reasoningContent) ? null : reasoningContent
    };

    public static ChatMessageInput Tool(string toolCallId, string? name, string content) => new()
    {
        Role = "tool",
        ToolCallId = toolCallId,
        Name = string.IsNullOrWhiteSpace(name) ? null : name,
        Content = content
    };
}

/// <summary>
/// Explicit sampling overrides. When null or when individual properties are null,
/// PandaBench omits them on the wire so server / AutoTuner tuning is preserved verbatim.
/// </summary>
public sealed record SamplerOverrides
{
    public double? Temperature { get; init; }
    public double? TopP { get; init; }
    public int? TopK { get; init; }
    public double? MinP { get; init; }
    public double? RepeatPenalty { get; init; }
    public double? PresencePenalty { get; init; }
    public double? FrequencyPenalty { get; init; }
    public double? TypicalP { get; init; }

    [JsonIgnore]
    public bool HasAny =>
        Temperature.HasValue
        || TopP.HasValue
        || TopK.HasValue
        || MinP.HasValue
        || RepeatPenalty.HasValue
        || PresencePenalty.HasValue
        || FrequencyPenalty.HasValue
        || TypicalP.HasValue;
}

public sealed record LlamaRequestOptions
{
    public int Seed { get; init; } = BenchmarkDefaults.DefaultSeed;
    public int MaxTokens { get; init; } = BenchmarkDefaults.DefaultMaxTokens;
    public TimeSpan Timeout { get; init; } = BenchmarkDefaults.OfficialRequestTimeout;
    public string? ReasoningEffort { get; init; }
    public bool DisableThinking { get; init; }
    public int? ReasoningBudgetTokens { get; init; }
    public bool SkipResponseFormat { get; init; }
    public bool AbortOnLoop { get; init; } = true;
    public bool AbortOnReasoningLoop { get; init; } = true;
    public long MaxStreamRawBytes { get; init; } = RunStreamSink.DefaultMaxRawBytes;
    public int MaxStreamChannelChars { get; init; } = RunStreamSink.DefaultMaxChannelChars;
    public IReadOnlyList<JsonElement>? Tools { get; init; }
    public string? ToolChoice { get; init; }
    public SamplerOverrides? Sampling { get; init; }
}

public sealed record ServerModelInfo(
    string Id,
    string? OwnedBy,
    int? ContextSize,
    string? Ftype,
    int? TrainContextSize = null);

public sealed record ServerPropsInfo(
    string? BuildInfo,
    string? SystemInfo,
    string? ModelPath,
    string? ModelAlias,
    string? ModelFtype,
    int? ContextSize,
    int? TotalSlots,
    string? KvTypeK,
    string? KvTypeV,
    string? FlashAttention,
    string? ReasoningFormat,
    int? ReasoningBudget,
    string? ReasoningEffort,
    string? SamplerSettings);

public sealed record ChatCompletionResult
{
    public string AssistantContent { get; init; } = string.Empty;
    public string ReasoningContent { get; init; } = string.Empty;
    public IReadOnlyList<ChatToolCall> ToolCalls { get; init; } = Array.Empty<ChatToolCall>();

    /// <summary><c>"native"</c>, <c>"text_fallback"</c>, or <c>"none"</c>.</summary>
    public string ToolCallSource { get; init; } = "none";

    public string RawResponse { get; init; } = string.Empty;
    public long RawResponseChars { get; init; }
    public string? RawResponsePath { get; init; }
    public string? ResponsePath { get; init; }
    public string? ReasoningPath { get; init; }
    public string RequestJson { get; init; } = string.Empty;
    public string FinishReason { get; init; } = string.Empty;
    public int? PromptTokens { get; init; }
    public int? CompletionTokens { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StageTimingsTelemetry? Timings { get; init; }

    public bool LoopDetected { get; init; }
    public bool LoopDetectedInReasoning { get; init; }
    public string LoopDiagnosticsSummary { get; init; } = string.Empty;
    public bool SafetyCapReached { get; init; }
    public string SafetyCapReason { get; init; } = string.Empty;
    public bool ManuallyStopped { get; init; }
    public bool UsedResponseFormat { get; init; }
    public bool RetriedWithoutResponseFormat { get; init; }
    public bool UsedThinkingControl { get; init; }
    public bool RetriedWithoutThinkingControl { get; init; }
    public int DiscardedEmptyAttempts { get; init; }
    public string? ServerFailureKind { get; init; }
    public string? StreamErrorDetail { get; init; }
}

public enum ChatStreamDeltaKind
{
    AttemptStart,
    Reasoning,
    Content,
    ToolCall,
    LoopDetected,
    ServerCrashRecovery
}

public sealed record ChatStreamDelta
{
    public ChatStreamDeltaKind Kind { get; init; }
    public string Text { get; init; } = string.Empty;
    public string AttemptLabel { get; init; } = string.Empty;
    public int AttemptIndex { get; init; }
    public int AttemptCount { get; init; }

    public static ChatStreamDelta AttemptStart(string label, int index, int count) => new()
    {
        Kind = ChatStreamDeltaKind.AttemptStart,
        AttemptLabel = label,
        AttemptIndex = index,
        AttemptCount = count
    };

    public static ChatStreamDelta Reasoning(string text) => new()
    {
        Kind = ChatStreamDeltaKind.Reasoning,
        Text = text
    };

    public static ChatStreamDelta Content(string text) => new()
    {
        Kind = ChatStreamDeltaKind.Content,
        Text = text
    };

    public static ChatStreamDelta ToolCall(string text) => new()
    {
        Kind = ChatStreamDeltaKind.ToolCall,
        Text = text
    };

    public static ChatStreamDelta LoopDetected(string text) => new()
    {
        Kind = ChatStreamDeltaKind.LoopDetected,
        Text = text
    };

    public static ChatStreamDelta ServerCrashRecovery(string text) => new()
    {
        Kind = ChatStreamDeltaKind.ServerCrashRecovery,
        Text = text
    };
}
