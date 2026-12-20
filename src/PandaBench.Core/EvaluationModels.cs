using System.Globalization;
using System.Text.Json.Serialization;

namespace PandaBench.Core;

public static class ReasoningLevel
{
    public static readonly IReadOnlyList<string> SelectableLevels = ["default", "off", "minimal", "low", "medium", "high", "xhigh"];
    public static readonly IReadOnlyList<string> SweepLevelsOrder = ["off", "minimal", "low", "medium", "high", "xhigh"];
    public static readonly IReadOnlyList<string> DefaultSweepLevels = ["off", "low", "medium", "high", "xhigh"];

    public static string Normalize(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim().ToLowerInvariant();
        if (trimmed.Length == 0 || trimmed is "auto" or "server" or "standard" or "default")
        {
            return "default";
        }

        return trimmed switch
        {
            "none" or "false" or "disabled" or "0" or "off" or "no-think" or "nothink" or "budget:0" => "off",
            "min" or "minimal" => "minimal",
            "low" => "low",
            "med" or "medium" => "medium",
            "high" => "high",
            "xhigh" or "x-high" or "extra_high" or "extra-high" or "very_high" or "max" or "ultra" => "xhigh",
            _ => trimmed
        };
    }

    public static int Rank(string? level) => Normalize(level) switch
    {
        "off" => 0,
        "minimal" => 1,
        "low" => 2,
        "medium" => 3,
        "high" => 4,
        "xhigh" => 5,
        "default" => 10,
        _ => 20
    };

    public static string DisplayLabel(string? level)
    {
        var normalized = Normalize(level);
        return normalized switch
        {
            "off" => "Off (Kein Thinking)",
            "minimal" => "Minimal",
            "low" => "Low",
            "medium" => "Medium",
            "high" => "High",
            "xhigh" => "XHigh (Max)",
            "default" => "Default (Server)",
            "on" => "On",
            _ when normalized.StartsWith("budget:", StringComparison.Ordinal)
                   && int.TryParse(normalized["budget:".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var budget)
                => budget == 0
                    ? "Off (Kein Thinking)"
                    : $"Budget ({budget.ToString("N0", CultureInfo.InvariantCulture)} tok)",
            _ => normalized
        };
    }

    public static string FormatDisplayLabel(string? level, int? budgetTokens)
    {
        var baseLabel = DisplayLabel(level);
        if (budgetTokens is > 0
            && !string.Equals(Normalize(level), "off", StringComparison.Ordinal)
            && !baseLabel.StartsWith("Budget (", StringComparison.Ordinal))
        {
            return $"{baseLabel} ({budgetTokens.Value.ToString("N0", CultureInfo.InvariantCulture)} tok)";
        }

        return baseLabel;
    }

    public static IReadOnlyList<string> ParseSweepCsv(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv))
        {
            return Array.Empty<string>();
        }

        try
        {
            var tokens = csv.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tokens.Length == 0)
            {
                return Array.Empty<string>();
            }

            var unique = new List<(string Level, int Order)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < tokens.Length; i++)
            {
                var normalized = Normalize(tokens[i]);
                if (seen.Add(normalized))
                {
                    unique.Add((normalized, i));
                }
            }

            return unique
                .OrderBy(x => Rank(x.Level))
                .ThenBy(x => x.Order)
                .Select(x => x.Level)
                .ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public static (string EffectiveLevel, string Source) ResolveEffective(BenchmarkOptions options, ServerRuntimeInfo? runtime)
    {
        ArgumentNullException.ThrowIfNull(options);

        var requested = Normalize(options.ReasoningEffort);
        if (!options.DisableThinking
            && string.Equals(requested, "default", StringComparison.Ordinal)
            && options.ReasoningBudgetTokens == 0)
        {
            return ("off", "request_budget");
        }

        var (effort, source) = ServerRuntimeProbe.ResolveEffectiveReasoningEffort(
            options.ReasoningEffort,
            options.DisableThinking,
            runtime);

        var normalized = Normalize(effort);
        if (!options.DisableThinking
            && string.Equals(requested, "default", StringComparison.Ordinal)
            && options.ReasoningBudgetTokens is > 0
            && source is "model_default" or "server_budget")
        {
            return ($"budget:{options.ReasoningBudgetTokens.Value}", "request_budget");
        }

        return (normalized, source);
    }
}

public static class PillarId
{
    public const string CodeHybrid = "code_hybrid";
    public const string RulerCtx = "ruler_ctx";
    public const string BfclTools = "bfcl_tools";
    public const string OneShotRepo = "oneshot_repo";
    public const string BidiPerturb = "bidi_perturb";

    public static readonly IReadOnlyList<string> All =
    [
        CodeHybrid,
        RulerCtx,
        BfclTools,
        OneShotRepo,
        BidiPerturb
    ];

    /// <summary>
    /// Default execution order: One-Shot tasks first, then shortest pillars (BFCL, Bidi),
    /// then longer coding tasks, and RULER long-context last.
    /// </summary>
    public static readonly IReadOnlyList<string> ExecutionOrder =
    [
        OneShotRepo,
        BfclTools,
        BidiPerturb,
        CodeHybrid,
        RulerCtx
    ];

    public static string DisplayName(string pillarId) => pillarId switch
    {
        CodeHybrid => "Code Hybrid",
        RulerCtx => "RULER Long-Context",
        BfclTools => "BFCL Tool Calling",
        OneShotRepo => "One-Shot Repo",
        BidiPerturb => "Bidirectional & Perturbation",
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
    BidiPerturbOnly,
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
        [32768, 65536, 131072, 262144, 430080, 524288, 786432, 1048576];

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
    public int? ReasoningBudgetTokens { get; init; }
    public IReadOnlyList<string>? ReasoningSweepLevels { get; init; }
    public bool AbortOnLoop { get; init; } = true;
    public bool AbortOnReasoningLoop { get; init; } = true;
    public string? QuantOverride { get; init; }
    public string? AssetDirectory { get; init; }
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

    [JsonIgnore]
    public HttpMessageHandler? HttpMessageHandler { get; init; }

    [JsonIgnore]
    public ToolchainInventory? ToolchainOverride { get; init; }

    public LlamaRequestOptions ToLlamaRequestOptions() => new()
    {
        Seed = Seed,
        MaxTokens = MaxTokens,
        Timeout = TimeSpan.FromSeconds(TimeoutSeconds > 0 ? TimeoutSeconds : BenchmarkDefaults.OfficialRequestTimeoutSeconds),
        ReasoningEffort = ReasoningEffort,
        DisableThinking = DisableThinking,
        ReasoningBudgetTokens = ReasoningBudgetTokens,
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
    public int ThinkingChars { get; init; }
    public int EstimatedThinkingTokens { get; init; }
    public int EstimatedAnswerTokens { get; init; }
    public bool ThinkingLoopDetected { get; init; }
    public bool TruncatedInThinking { get; init; }
    public double? PrefillTokPerSec { get; init; }
    public double? GenTokPerSec { get; init; }
    public double? DraftAcceptanceRate { get; init; }
    public string RawPrompt { get; init; } = string.Empty;
    public string RawThinking { get; init; } = string.Empty;
    public string RawAssistantOutput { get; init; } = string.Empty;
    public string VerificationLog { get; init; } = string.Empty;
    public long[]? DepthQuartiles { get; init; }
    public int RequeryCount { get; init; }
    public string? RequeryNote { get; init; }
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

public sealed record OneShotManualReview
{
    public string TaskId { get; init; } = string.Empty;
    public int VisualDesignScore10 { get; init; }
    public int FunctionalityScore10 { get; init; }
    public int CreativityScore10 { get; init; }
    public int PromptFidelityScore10 { get; init; }
    public long OverallScoreBps { get; init; }
    public string Notes { get; init; } = string.Empty;
    public DateTimeOffset ReviewedAt { get; init; } = DateTimeOffset.UtcNow;

    public static long ComputeOverallBps(int visual10, int func10, int creative10, int fidelity10)
    {
        var sum = Math.Clamp(visual10, 0, 10)
                  + Math.Clamp(func10, 0, 10)
                  + Math.Clamp(creative10, 0, 10)
                  + Math.Clamp(fidelity10, 0, 10);
        return FixedPointStats.Clamp01Bps(FixedPointStats.RoundDivToEven(sum * 1_000L, 4L));
    }
}

public sealed record OneShotArtifactRecord
{
    public string TaskId { get; init; } = string.Empty;
    public string Slug { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string ArtifactType { get; init; } = string.Empty;
    public string RelativeFolderPath { get; init; } = string.Empty;
    public string RelativeEntryPath { get; init; } = string.Empty;
    public string RelativeSourcePath { get; init; } = string.Empty;
    public string RelativePreviewImagePath { get; init; } = string.Empty;
    public bool IsPlayable { get; init; }
    public int FileCount { get; init; }
    public long TotalBytes { get; init; }
    public IReadOnlyList<OneShotCheckResult> RubricBreakdown { get; init; } = Array.Empty<OneShotCheckResult>();
}

public sealed record OneShotDiagnosticsSummary
{
    public long PillarScoreBps { get; init; }
    public int CompiledCount { get; init; }
    public int NegativeConstraintViolationCount { get; init; }
    public int CleanPassCount { get; init; }
    public int TotalItems { get; init; }
    public Dictionary<string, long> TaskScoresBps { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, OneShotArtifactRecord> Artifacts { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, OneShotManualReview> ManualReviews { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public int ManualReviewedCount { get; init; }
    public long? ManualMeanScoreBps { get; init; }
    public long HumanPreferredPillarScoreBps { get; init; }
    public long HybridPillarScoreBps { get; init; }

    public OneShotDiagnosticsSummary WithRecalculatedScores()
    {
        var taskKeys = TaskScoresBps.Keys
            .Concat(ManualReviews.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (taskKeys.Count == 0)
        {
            return this with
            {
                ManualReviewedCount = 0,
                ManualMeanScoreBps = null,
                HumanPreferredPillarScoreBps = PillarScoreBps,
                HybridPillarScoreBps = PillarScoreBps
            };
        }

        var manualScores = new List<long>();
        var humanPrefScores = new List<long>(taskKeys.Count);
        var hybridScores = new List<long>(taskKeys.Count);

        foreach (var id in taskKeys)
        {
            var hasAuto = TaskScoresBps.TryGetValue(id, out var autoBps);
            if (!hasAuto) autoBps = 0L;
            autoBps = FixedPointStats.Clamp01Bps(autoBps);

            if (ManualReviews.TryGetValue(id, out var rev))
            {
                var manBps = FixedPointStats.Clamp01Bps(rev.OverallScoreBps);
                manualScores.Add(manBps);
                humanPrefScores.Add(manBps);
                hybridScores.Add(hasAuto
                    ? FixedPointStats.RoundDivToEven(autoBps + manBps, 2L)
                    : manBps);
            }
            else
            {
                humanPrefScores.Add(autoBps);
                hybridScores.Add(autoBps);
            }
        }

        long? manualMean = manualScores.Count > 0
            ? FixedPointStats.RoundDivToEven(manualScores.Sum(), manualScores.Count)
            : null;
        var humanPref = FixedPointStats.RoundDivToEven(humanPrefScores.Sum(), humanPrefScores.Count);
        var hybrid = FixedPointStats.RoundDivToEven(hybridScores.Sum(), hybridScores.Count);

        return this with
        {
            ManualReviewedCount = manualScores.Count,
            ManualMeanScoreBps = manualMean,
            HumanPreferredPillarScoreBps = humanPref,
            HybridPillarScoreBps = hybrid
        };
    }
}

public sealed record BidiPerturbQuartetDetail
{
    public string QuartetId { get; init; } = string.Empty;
    public string Domain { get; init; } = string.Empty;
    public string Tier { get; init; } = "T1";
    public string AnswerType { get; init; } = "int";
    public bool FwdPass { get; init; }
    public bool InvPass { get; init; }
    public bool CfPass { get; init; }
    public bool IsoPass { get; init; }
    public long ItemScoreBps { get; init; }
    public string ExpectedFwd { get; init; } = string.Empty;
    public string? ActualFwd { get; init; }
    public string ExpectedInv { get; init; } = string.Empty;
    public string? ActualInv { get; init; }
    public string ExpectedCf { get; init; } = string.Empty;
    public string? ActualCf { get; init; }
    public string ExpectedIso { get; init; } = string.Empty;
    public string? ActualIso { get; init; }
}

public sealed record BidiPerturbDiagnosticsSummary
{
    public long PillarScoreBps { get; init; }
    public int TotalQuartets { get; init; }
    public int FullPassCount { get; init; }
    public int CanonicalForwardPassCount { get; init; }
    public long CanonicalForwardBps { get; init; }
    public long RawInverseBps { get; init; }
    public long GroundedBidirectionalBps { get; init; }
    public long CondBidirectionalBps { get; init; }
    public long GroundedFlipSensitivityBps { get; init; }
    public long CondFlipSensitivityBps { get; init; }
    public long GroundedInvarianceBps { get; init; }
    public long CondInvarianceBps { get; init; }
    public long CondFalseFlipRateBps { get; init; }
    public Dictionary<string, long> ByDomainBps { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, long> ByTierBps { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<BidiPerturbQuartetDetail> Quartets { get; init; } = Array.Empty<BidiPerturbQuartetDetail>();
}

public sealed record ReasoningAnalyticsSummary
{
    public string RequestedReasoningLevel { get; init; } = "default";
    public string EffectiveReasoningLevel { get; init; } = "default";
    public string ReasoningSource { get; init; } = "model_default";
    public int? ReasoningBudgetTokens { get; init; }
    public int ExecutedItemCount { get; init; }
    public int ThinkingActiveItemCount { get; init; }
    public long ThinkingActiveRateBps { get; init; }
    public long TotalThinkingChars { get; init; }
    public long TotalEstimatedThinkingTokens { get; init; }
    public long TotalEstimatedAnswerTokens { get; init; }
    public long MeanThinkingTokensPerItem { get; init; }
    public long ThinkingTokenShareBps { get; init; }

    /// <summary>
    /// Composite harmonic score in basis points per 1,000 average thinking tokens per executed item
    /// (<c>RoundDivToEven(CompositeHarmonicBps * 1000, MeanThinkingTokensPerItem)</c>), comparable across Quick vs Full profiles.
    /// </summary>
    public long CompositeHarmonicBpsPer1kThinkingTokens { get; init; }

    public int ThinkingLoopCount { get; init; }
    public int TruncatedInThinkingCount { get; init; }
    public long TotalDurationMs { get; init; }
    public Dictionary<string, long> MeanThinkingTokensByPillar { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, long> ThinkingShareBpsByPillar { get; init; } = new(StringComparer.OrdinalIgnoreCase);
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
    public BidiPerturbDiagnosticsSummary? BidiPerturbDiagnostics { get; set; }
    public List<PillarItemResult> AllItemsSorted { get; init; } = [];
    public string RunDirectory { get; set; } = string.Empty;
    public List<string> RunNotes { get; init; } = [];
    public int ServerCrashCount { get; set; }
    public int ServerCrashRetriesUsed { get; set; }
    public int RequeriedTaskCount { get; set; }
    public int TotalRequeryCount { get; set; }
    public List<string> RequeryAuditLog { get; init; } = [];
    public string EffectiveReasoningLevel { get; set; } = "default";
    public ReasoningAnalyticsSummary ReasoningAnalytics { get; set; } = new();

    public SuiteRecord ToSuiteRecord(bool isHistoricalImport = false)
        => new(isHistoricalImport, IsComplete, ModelIdentity.GroupKey, CompositeHarmonicBps);
}
