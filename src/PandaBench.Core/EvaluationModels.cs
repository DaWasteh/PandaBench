using System.Text.Json.Serialization;

namespace PandaBench.Core;

public static class PillarId
{
    public const string CodeHybrid = "code_hybrid";
    public const string RulerCtx = "ruler_ctx";
    public const string BfclTools = "bfcl_tools";
    public const string OneShotRepo = "oneshot_repo";

    public static readonly IReadOnlyList<string> All =
    [
        CodeHybrid,
        RulerCtx,
        BfclTools,
        OneShotRepo
    ];

    public static string DisplayName(string pillarId) => pillarId switch
    {
        CodeHybrid => "Code Hybrid",
        RulerCtx => "RULER Long-Context",
        BfclTools => "BFCL Tool Calling",
        OneShotRepo => "One-Shot Repo",
        _ => pillarId
    };
}

public enum SuiteProfileKind
{
    OfficialFull,
    QuickScreening,
    CodeOnly,
    RulerOnly,
    BfclOnly,
    OneShotOnly,
    Custom
}

public sealed record BenchmarkOptions
{
    public string ServerUrl { get; init; } = BenchmarkDefaults.DefaultServerUrl;
    public string? ServerApiKey { get; init; }
    public string Model { get; init; } = string.Empty;
    public SuiteProfileKind SuiteProfile { get; init; } = SuiteProfileKind.OfficialFull;
    public IReadOnlyList<string> EnabledPillars { get; init; } = PillarId.All;

    public IReadOnlyList<int> RulerTiers { get; init; } =
        [32768, 65536, 131072, 262144, 430080, 524288];

    public IReadOnlyList<int> QuickRulerTiers { get; init; } =
        [32768, 131072, 430080];

    public int RulerHeadroomTokens { get; init; } = BenchmarkDefaults.DefaultRulerHeadroomTokens;
    public int MaxTokens { get; init; } = BenchmarkDefaults.DefaultMaxTokens;
    public int TimeoutSeconds { get; init; } = BenchmarkDefaults.OfficialRequestTimeoutSeconds;
    public int Seed { get; init; } = BenchmarkDefaults.DefaultSeed;
    public int Repeats { get; init; } = 1;
    public int ServerCrashRetries { get; init; } = BenchmarkDefaults.DefaultServerCrashRetries;
    public bool SkipResponseFormat { get; init; } = true;
    public bool DisableThinking { get; init; }
    public string ReasoningEffort { get; init; } = "default";
    public bool AbortOnLoop { get; init; } = true;
    public bool AbortOnReasoningLoop { get; init; } = true;
    public string? QuantOverride { get; init; }
    public string? OutputDirectory { get; init; }
    public string? ArchiveDirectory { get; init; }
    public string? KvSweepOverride { get; init; }
    public int? RequestedContextSize { get; init; }
    public SamplerOverrides? Sampling { get; init; }
    public bool ProbeRuntime { get; init; } = true;
    public RuntimeOverride? RuntimeOverride { get; init; }
    public ServerRuntimeInfo? PresetRuntime { get; init; }
    public string CampaignId { get; init; } = string.Empty;
    public string CampaignItemLabel { get; init; } = string.Empty;

    [JsonIgnore]
    public IServerCrashRecoveryHandler? ServerCrashRecoveryHandler { get; init; }

    public LlamaRequestOptions ToLlamaRequestOptions() => new()
    {
        Seed = Seed,
        MaxTokens = MaxTokens,
        Timeout = TimeSpan.FromSeconds(TimeoutSeconds > 0 ? TimeoutSeconds : BenchmarkDefaults.OfficialRequestTimeoutSeconds),
        ReasoningEffort = ReasoningEffort,
        DisableThinking = DisableThinking,
        SkipResponseFormat = SkipResponseFormat,
        AbortOnLoop = AbortOnLoop,
        AbortOnReasoningLoop = AbortOnReasoningLoop,
        Sampling = Sampling
    };
}

public sealed record PillarItemResult
{
    public string ItemId { get; init; } = string.Empty;
    public string PillarId { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string SubCategory { get; init; } = string.Empty;
    public string Tier { get; init; } = string.Empty;
    public long ScoreBps { get; init; }
    public bool Passed { get; init; }

    /// <summary><c>"Passed" | "Partial" | "Failed" | "SkippedContextLimit" | "SkippedServerContextLimit" | "SkippedModelContextLimit" | "Error"</c></summary>
    public string Status { get; init; } = "Failed";

    public bool SkippedDueToContextLimit { get; init; }
    public bool Attempt1Passed { get; init; }
    public bool Attempt2Passed { get; init; }
    public bool Compiled { get; init; }
    public int PassedAssertions { get; init; }
    public int TotalAssertions { get; init; }
    public bool NegativeConstraintViolated { get; init; }
    public long DurationMs { get; init; }
    public int? PromptTokens { get; init; }
    public int? CompletionTokens { get; init; }
    public double? PrefillTokPerSec { get; init; }
    public double? GenTokPerSec { get; init; }
    public double? DraftAcceptanceRate { get; init; }
    public string RawPrompt { get; init; } = string.Empty;
    public string RawThinking { get; init; } = string.Empty;
    public string RawAssistantOutput { get; init; } = string.Empty;
    public string VerificationLog { get; init; } = string.Empty;
    public long[]? DepthQuartiles { get; init; }
    public Dictionary<string, string> Metadata { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record RulerTierStats
{
    public int TierTokens { get; init; }
    public string Label { get; init; } = string.Empty;
    public int ExecutedCount { get; init; }
    public int SkippedContextLimitCount { get; init; }
    public long MeanScoreBps { get; init; }
    public long MkNiahBps { get; init; }
    public long MvHopBps { get; init; }
    public long FreqAggBps { get; init; }
    public long QaSynthBps { get; init; }
    public double? MeanPrefillTokPerSec { get; init; }
    public double? MeanGenTokPerSec { get; init; }
}

public sealed record RulerDiagnosticsSummary
{
    public IReadOnlyList<RulerTierStats> Tiers { get; init; } = Array.Empty<RulerTierStats>();
    public long FullAucc6Bps { get; init; }
    public long UpTo420kAuccBps { get; init; }
    public long Working100kPlusBps { get; init; }
    public long MeasuredWithinCtxAuccBps { get; init; }
    public long Drop32kToMaxBps { get; init; }
    public long RetentionMaxVs32kBps { get; init; }
    public int EffectiveContextK { get; init; }
    public int DegradationKneeK { get; init; }
    public int? ServerContextSize { get; init; }
    public int? ModelNativeContextSize { get; init; }
    public int? EffectiveMaxContextSize { get; init; }
    public string ContextCeilingReason { get; init; } = "unknown";
    public int MaxEvaluatedTierTokens { get; init; }
    public long[] DepthQuartilesBps { get; init; } = [0, 0, 0, 0];

    /// <summary><c>"exact_tokenize" | "estimated"</c></summary>
    public string TokenCalibrationMode { get; init; } = "estimated";
}

public sealed record CodeHybridDiagnosticsSummary
{
    public long PillarScoreBps { get; init; }
    public long PassAt1Bps { get; init; }
    public long PassAt2Bps { get; init; }
    public int CompiledCount { get; init; }
    public int SelfRepairedCount { get; init; }
    public int TotalItems { get; init; }
    public Dictionary<string, long> ByLanguageBps { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, long> ByTierBps { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record BfclDiagnosticsSummary
{
    public long PillarScoreBps { get; init; }
    public int NativeToolCallItems { get; init; }
    public int TextFallbackToolCallItems { get; init; }
    public int AbstentionPassCount { get; init; }
    public int AbstentionTotalCount { get; init; }
    public int CriticalInvariantViolations { get; init; }
    public Dictionary<string, long> ByCategoryBps { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, long> ByDomainBps { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record OneShotDiagnosticsSummary
{
    public long PillarScoreBps { get; init; }
    public int CompiledCount { get; init; }
    public int NegativeConstraintViolationCount { get; init; }
    public int CleanPassCount { get; init; }
    public int TotalItems { get; init; }
    public Dictionary<string, long> TaskScoresBps { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record PillarSummaryResult
{
    public string PillarId { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public long ScoreBps { get; init; }
    public long WilsonLowerBps { get; init; }
    public long WilsonUpperBps { get; init; }
    public int ExecutedItems { get; init; }
    public int PassedItems { get; init; }
    public int SkippedItems { get; init; }
    public int TotalItems { get; init; }
    public long DurationMs { get; init; }
    public List<PillarItemResult> Items { get; init; } = [];
}

public sealed class BenchmarkRunResult
{
    public string RecordId { get; init; } = Guid.NewGuid().ToString("N");
    public string RunId { get; init; } = string.Empty;
    public string ToolVersion { get; init; } = BenchmarkDefaults.ToolVersion;
    public string SuiteId { get; init; } = BenchmarkDefaults.SuiteId;
    public string SuiteManifestSha256 { get; init; } = string.Empty;
    public SuiteProfileKind SuiteProfile { get; init; } = SuiteProfileKind.OfficialFull;
    public bool IsComplete { get; set; }
    public bool IsOfficialComparable { get; set; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset CompletedAt { get; set; }
    public string ModelId { get; init; } = string.Empty;
    public ModelIdentityInfo ModelIdentity { get; init; } = new();
    public ServerRuntimeInfo ServerMetadata { get; set; } = new();
    public int Seed { get; init; } = BenchmarkDefaults.DefaultSeed;
    public BenchmarkOptions OptionsSnapshot { get; init; } = new();
    public Dictionary<string, PillarSummaryResult> Pillars { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public long CompositeArithmeticBps { get; set; }
    public long CompositeHarmonicBps { get; set; }
    public long CompositeWilsonLowerBps { get; set; }
    public long CompositeWilsonUpperBps { get; set; }
    public RulerDiagnosticsSummary? RulerDiagnostics { get; set; }
    public CodeHybridDiagnosticsSummary? CodeDiagnostics { get; set; }
    public BfclDiagnosticsSummary? BfclDiagnostics { get; set; }
    public OneShotDiagnosticsSummary? OneShotDiagnostics { get; set; }
    public List<PillarItemResult> AllItemsSorted { get; init; } = [];
    public string RunDirectory { get; set; } = string.Empty;
    public List<string> RunNotes { get; init; } = [];
    public int ServerCrashCount { get; set; }
    public int ServerCrashRetriesUsed { get; set; }

    public SuiteRecord ToSuiteRecord(bool isHistoricalImport = false)
        => new(isHistoricalImport, IsComplete, ModelIdentity.GroupKey, CompositeHarmonicBps);
}
