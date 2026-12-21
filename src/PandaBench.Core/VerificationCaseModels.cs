using System.Text.Json.Serialization;

namespace PandaBench.Core;

public sealed class VerificationCaseEnvelope
{
    [JsonPropertyName("caseKind")]
    public string CaseKind { get; init; } = string.Empty;

    [JsonPropertyName("caseId")]
    public string CaseId { get; init; } = string.Empty;

    [JsonPropertyName("descriptiveStats")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VerificationDescriptiveStatsCase? DescriptiveStats { get; init; }

    [JsonPropertyName("wilson95")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VerificationWilson95Case? Wilson95 { get; init; }

    [JsonPropertyName("passAtK")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VerificationPassAtKCase? PassAtK { get; init; }

    [JsonPropertyName("cliffsDelta")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VerificationCliffsDeltaCase? CliffsDelta { get; init; }

    [JsonPropertyName("pairedSign")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VerificationPairedSignCase? PairedSign { get; init; }

    [JsonPropertyName("holmBonferroni")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VerificationHolmBonferroniCase? HolmBonferroni { get; init; }

    [JsonPropertyName("composite")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VerificationCompositeCase? Composite { get; init; }

    [JsonPropertyName("rulerCtx")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VerificationRulerCtxCase? RulerCtx { get; init; }

    [JsonPropertyName("rulerCtx6")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VerificationRulerCtx6Case? RulerCtx6 { get; init; }

    [JsonPropertyName("pillarScores")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VerificationPillarScoresCase? PillarScores { get; init; }
}

public sealed class VerificationDescriptiveStatsCase
{
    [JsonPropertyName("valuesBps")]
    public List<long> ValuesBps { get; init; } = [];

    [JsonPropertyName("expectedCount")]
    public int ExpectedCount { get; init; }

    [JsonPropertyName("expectedMinBps")]
    public long ExpectedMinBps { get; init; }

    [JsonPropertyName("expectedMaxBps")]
    public long ExpectedMaxBps { get; init; }

    [JsonPropertyName("expectedMeanBps")]
    public long ExpectedMeanBps { get; init; }

    [JsonPropertyName("expectedMedianBps")]
    public long ExpectedMedianBps { get; init; }

    [JsonPropertyName("expectedSampleStdDevBps")]
    public long ExpectedSampleStdDevBps { get; init; }

    [JsonPropertyName("expectedSemBps")]
    public long ExpectedSemBps { get; init; }
}

public sealed class VerificationWilson95Case
{
    [JsonPropertyName("successes")]
    public int Successes { get; init; }

    [JsonPropertyName("trials")]
    public int Trials { get; init; }

    [JsonPropertyName("expectedLowerBps")]
    public long ExpectedLowerBps { get; init; }

    [JsonPropertyName("expectedUpperBps")]
    public long ExpectedUpperBps { get; init; }
}

public sealed class VerificationPassAtKCase
{
    [JsonPropertyName("n")]
    public int N { get; init; }

    [JsonPropertyName("c")]
    public int C { get; init; }

    [JsonPropertyName("k")]
    public int K { get; init; }

    [JsonPropertyName("expectedPassAtKBps")]
    public long ExpectedPassAtKBps { get; init; }
}

public sealed class VerificationCliffsDeltaCase
{
    [JsonPropertyName("xsBps")]
    public List<long> XsBps { get; init; } = [];

    [JsonPropertyName("ysBps")]
    public List<long> YsBps { get; init; } = [];

    [JsonPropertyName("expectedDeltaBps")]
    public long ExpectedDeltaBps { get; init; }
}

public sealed class VerificationPairedSignCase
{
    [JsonPropertyName("winsA")]
    public int WinsA { get; init; }

    [JsonPropertyName("winsB")]
    public int WinsB { get; init; }

    [JsonPropertyName("expectedPValueBps")]
    public long ExpectedPValueBps { get; init; }
}

public sealed class VerificationHolmBonferroniCase
{
    [JsonPropertyName("pValuesBps")]
    public List<long> PValuesBps { get; init; } = [];

    [JsonPropertyName("expectedAdjustedBps")]
    public List<long> ExpectedAdjustedBps { get; init; } = [];
}

public sealed class VerificationCompositeCase
{
    [JsonPropertyName("pillarScoresBps")]
    public List<long> PillarScoresBps { get; init; } = [];

    [JsonPropertyName("expectedArithmeticBps")]
    public long ExpectedArithmeticBps { get; init; }

    [JsonPropertyName("expectedHarmonicBps")]
    public long ExpectedHarmonicBps { get; init; }
}

public sealed class VerificationRulerCtxCase
{
    [JsonPropertyName("score32kBps")]
    public long Score32kBps { get; init; }

    [JsonPropertyName("score64kBps")]
    public long Score64kBps { get; init; }

    [JsonPropertyName("score128kBps")]
    public long Score128kBps { get; init; }

    [JsonPropertyName("expectedAucc3Bps")]
    public long ExpectedAucc3Bps { get; init; }

    [JsonPropertyName("expectedDropBps")]
    public long ExpectedDropBps { get; init; }

    [JsonPropertyName("expectedRetentionBps")]
    public long ExpectedRetentionBps { get; init; }

    [JsonPropertyName("expectedEffectiveContextK")]
    public int ExpectedEffectiveContextK { get; init; }
}

public sealed class VerificationRulerCtx6Case
{
    [JsonPropertyName("score32kBps")]
    public long Score32kBps { get; init; }

    [JsonPropertyName("score64kBps")]
    public long Score64kBps { get; init; }

    [JsonPropertyName("score128kBps")]
    public long Score128kBps { get; init; }

    [JsonPropertyName("score256kBps")]
    public long Score256kBps { get; init; }

    [JsonPropertyName("score420kBps")]
    public long Score420kBps { get; init; }

    [JsonPropertyName("score512kBps")]
    public long Score512kBps { get; init; }

    [JsonPropertyName("expectedAucc6Bps")]
    public long ExpectedAucc6Bps { get; init; }

    [JsonPropertyName("expectedAuccUpTo420kBps")]
    public long ExpectedAuccUpTo420kBps { get; init; }

    [JsonPropertyName("expectedWorking100kPlusBps")]
    public long ExpectedWorking100kPlusBps { get; init; }

    [JsonPropertyName("expectedDrop512kBps")]
    public long ExpectedDrop512kBps { get; init; }

    [JsonPropertyName("expectedRetention512kBps")]
    public long ExpectedRetention512kBps { get; init; }

    [JsonPropertyName("expectedEffectiveContextK6")]
    public int ExpectedEffectiveContextK6 { get; init; }

    [JsonPropertyName("expectedDegradationKneeK6")]
    public int ExpectedDegradationKneeK6 { get; init; }
}

public sealed class VerificationPillarScoresCase
{
    [JsonPropertyName("codeHybrid")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VerificationCodeHybridSection? CodeHybrid { get; init; }

    [JsonPropertyName("bfclTools")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VerificationBfclSection? BfclTools { get; init; }

    [JsonPropertyName("oneShotRepo")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VerificationOneShotSection? OneShotRepo { get; init; }

    [JsonPropertyName("pipelineIsolation")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VerificationPipelineIsolationSection? PipelineIsolation { get; init; }

    [JsonPropertyName("bidiPerturb")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VerificationBidiPerturbSection? BidiPerturb { get; init; }

    [JsonPropertyName("agenticHarness")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VerificationAgenticHarnessSection? AgenticHarness { get; init; }
}

public sealed class VerificationCodeHybridSection
{
    [JsonPropertyName("items")]
    public List<VerificationCodeHybridItem> Items { get; init; } = [];

    [JsonPropertyName("expectedPillarBps")]
    public long ExpectedPillarBps { get; init; }

    [JsonPropertyName("expectedPassAt1Bps")]
    public long ExpectedPassAt1Bps { get; init; }

    [JsonPropertyName("expectedPassAt2Bps")]
    public long ExpectedPassAt2Bps { get; init; }
}

public sealed class VerificationCodeHybridItem
{
    [JsonPropertyName("tier")]
    public string Tier { get; init; } = "T1";

    [JsonPropertyName("compiled")]
    public bool Compiled { get; init; }

    [JsonPropertyName("passedTests")]
    public int PassedTests { get; init; }

    [JsonPropertyName("totalTests")]
    public int TotalTests { get; init; }

    [JsonPropertyName("attemptSolved")]
    public int AttemptSolved { get; init; }

    [JsonPropertyName("passedAttempt1")]
    public bool PassedAttempt1 { get; init; }

    [JsonPropertyName("passedAttempt2")]
    public bool PassedAttempt2 { get; init; }

    [JsonPropertyName("expectedItemBps")]
    public long ExpectedItemBps { get; init; }
}

public sealed class VerificationBfclSection
{
    [JsonPropertyName("abstentions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<VerificationBfclAbstentionItem>? Abstentions { get; init; }

    [JsonPropertyName("parallel")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<VerificationBfclParallelItem>? Parallel { get; init; }

    [JsonPropertyName("stateful")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<VerificationBfclStatefulItem>? Stateful { get; init; }
}

public sealed class VerificationBfclAbstentionItem
{
    [JsonPropertyName("emittedToolCalls")]
    public int EmittedToolCalls { get; init; }

    [JsonPropertyName("hasAbstentionText")]
    public bool HasAbstentionText { get; init; }

    [JsonPropertyName("expectedBps")]
    public long ExpectedBps { get; init; }
}

public sealed class VerificationBfclParallelItem
{
    [JsonPropertyName("matchedSumBps")]
    public long MatchedSumBps { get; init; }

    [JsonPropertyName("expectedCount")]
    public int ExpectedCount { get; init; }

    [JsonPropertyName("actualCount")]
    public int ActualCount { get; init; }

    [JsonPropertyName("expectedBps")]
    public long ExpectedBps { get; init; }
}

public sealed class VerificationBfclStatefulItem
{
    [JsonPropertyName("sandboxMatchBps")]
    public long SandboxMatchBps { get; init; }

    [JsonPropertyName("astValidBps")]
    public long AstValidBps { get; init; }

    [JsonPropertyName("criticalInvariantViolated")]
    public bool CriticalInvariantViolated { get; init; }

    [JsonPropertyName("expectedBps")]
    public long ExpectedBps { get; init; }
}

public sealed class VerificationOneShotSection
{
    [JsonPropertyName("items")]
    public List<VerificationOneShotItem> Items { get; init; } = [];
}

public sealed class VerificationOneShotItem
{
    [JsonPropertyName("compiled")]
    public bool Compiled { get; init; }

    [JsonPropertyName("negativeConstraintViolated")]
    public bool NegativeConstraintViolated { get; init; }

    [JsonPropertyName("weightedChecksBps")]
    public long WeightedChecksBps { get; init; }

    [JsonPropertyName("expectedBps")]
    public long ExpectedBps { get; init; }
}

public sealed class VerificationPipelineIsolationSection
{
    [JsonPropertyName("records")]
    public List<VerificationSuiteRecordInput> Records { get; init; } = [];

    [JsonPropertyName("expectedOfficialLiveModelKeys")]
    public List<string> ExpectedOfficialLiveModelKeys { get; init; } = [];
}

public sealed class VerificationSuiteRecordInput
{
    [JsonPropertyName("isHistoricalImport")]
    public bool IsHistoricalImport { get; init; }

    [JsonPropertyName("isComplete")]
    public bool IsComplete { get; init; }

    [JsonPropertyName("modelKey")]
    public string ModelKey { get; init; } = string.Empty;

    [JsonPropertyName("compositeBps")]
    public long CompositeBps { get; init; }
}

public sealed class VerificationBidiPerturbSection
{
    [JsonPropertyName("quartets")]
    public List<VerificationBidiPerturbItem> Quartets { get; init; } = [];

    [JsonPropertyName("expectedPillarBps")]
    public long ExpectedPillarBps { get; init; }

    [JsonPropertyName("expectedCanonicalForwardBps")]
    public long ExpectedCanonicalForwardBps { get; init; }

    [JsonPropertyName("expectedRawInverseBps")]
    public long ExpectedRawInverseBps { get; init; }

    [JsonPropertyName("expectedGroundedBidirectionalBps")]
    public long ExpectedGroundedBidirectionalBps { get; init; }

    [JsonPropertyName("expectedCondBidirectionalBps")]
    public long ExpectedCondBidirectionalBps { get; init; }

    [JsonPropertyName("expectedGroundedFlipSensitivityBps")]
    public long ExpectedGroundedFlipSensitivityBps { get; init; }

    [JsonPropertyName("expectedCondFlipSensitivityBps")]
    public long ExpectedCondFlipSensitivityBps { get; init; }

    [JsonPropertyName("expectedGroundedInvarianceBps")]
    public long ExpectedGroundedInvarianceBps { get; init; }

    [JsonPropertyName("expectedCondInvarianceBps")]
    public long ExpectedCondInvarianceBps { get; init; }

    [JsonPropertyName("expectedCondFalseFlipRateBps")]
    public long ExpectedCondFalseFlipRateBps { get; init; }
}

public sealed class VerificationBidiPerturbItem
{
    [JsonPropertyName("tier")]
    public string Tier { get; init; } = "T1";

    [JsonPropertyName("fwdPass")]
    public bool FwdPass { get; init; }

    [JsonPropertyName("invPass")]
    public bool InvPass { get; init; }

    [JsonPropertyName("cfPass")]
    public bool CfPass { get; init; }

    [JsonPropertyName("isoPass")]
    public bool IsoPass { get; init; }

    [JsonPropertyName("expectedItemBps")]
    public long ExpectedItemBps { get; init; }
}

public sealed class VerificationAgenticHarnessSection
{
    [JsonPropertyName("items")]
    public List<VerificationAgenticHarnessItem> Items { get; init; } = [];

    [JsonPropertyName("expectedPillarBps")]
    public long ExpectedPillarBps { get; init; }

    [JsonPropertyName("expectedSelfVerifiedRateBps")]
    public long ExpectedSelfVerifiedRateBps { get; init; }
}

public sealed class VerificationAgenticHarnessItem
{
    [JsonPropertyName("tier")]
    public string Tier { get; init; } = "T3";

    [JsonPropertyName("compiled")]
    public bool Compiled { get; init; }

    [JsonPropertyName("selfVerified")]
    public bool SelfVerified { get; init; }

    [JsonPropertyName("negativeConstraintViolated")]
    public bool NegativeConstraintViolated { get; init; }

    [JsonPropertyName("checksBps")]
    public long ChecksBps { get; init; }

    [JsonPropertyName("expectedItemBps")]
    public long ExpectedItemBps { get; init; }
}
