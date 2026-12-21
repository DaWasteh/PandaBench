using System.Globalization;

namespace PandaBench.Core;

public enum ComparisonGroupBy
{
    Auto,
    ModelQuant,
    ModelQuantReasoning,
    ModelQuantKvCache,
    ModelQuantBackend,
    FullConfiguration
}

public enum ComparisonScope
{
    OfficialComparableOnly,
    CompleteRuns,
    AllRuns
}

public enum ComparisonAggregateMode
{
    Mean,
    Median,
    BestRun,
    LatestRun
}

public sealed record GroupedLeaderboardEntry
{
    public int Rank { get; init; }
    public string GroupKey { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string ModelFamily { get; init; } = string.Empty;
    public string Quant { get; init; } = ModelIdentity.UnknownQuant;
    public string Backend { get; init; } = ServerRuntimeInfo.UnknownValue;
    public string KvCacheKey { get; init; } = ServerRuntimeInfo.UnknownValue;
    public string EffectiveReasoningLevel { get; init; } = "default";
    public int? ServerContextSize { get; init; }
    public int? ModelNativeContextSize { get; init; }
    public int? EffectiveMaxContextSize { get; init; }
    public string ContextLimitReason { get; init; } = "unknown";
    public int RunCount { get; init; }
    public IReadOnlyList<string> RecordIds { get; init; } = Array.Empty<string>();
    public required ArchivedRunRecord RepresentativeRecord { get; init; }
    public long CompositeHarmonicBps { get; init; }
    public long CompositeArithmeticBps { get; init; }
    public long CompositeWilsonLowerBps { get; init; }
    public long CompositeWilsonUpperBps { get; init; }
    public long CodeHybridBps { get; init; }
    public long RulerCtxBps { get; init; }
    public long BfclToolsBps { get; init; }
    public long OneShotRepoBps { get; init; }
    public long BidiPerturbBps { get; init; }
    public bool HasBidiPerturb { get; init; }
    public long AgenticHarnessBps { get; init; }
    public bool HasAgenticHarness { get; init; }
    public Dictionary<int, long> RulerTiersBps { get; init; } = new();
    public int EffectiveContextK { get; init; }
    public int DegradationKneeK { get; init; }
    public long MeanThinkingTokensPerItem { get; init; }
    public long ThinkingTokenShareBps { get; init; }
    public long CompositeBpsPer1kThinkingTokens { get; init; }
    public double? MeanGenTokPerSec { get; init; }
    public double? MeanPrefillTokPerSec { get; init; }
    public long TotalDurationMs { get; init; }
    public int TotalRequeryCount { get; init; }
    public IReadOnlyList<string> RequeryAuditLog { get; init; } = Array.Empty<string>();
}

public sealed record PillarComparisonEntry
{
    public string PillarId { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public int SharedItems { get; init; }
    public int ExcludedSkippedItems { get; init; }
    public long MeanScoreABps { get; init; }
    public long MeanScoreBBps { get; init; }
    public long MeanDiffBps { get; init; }
    public int WinsA { get; init; }
    public int WinsB { get; init; }
    public int Ties { get; init; }
    public long CliffsDeltaBps { get; init; }
    public string CliffsMagnitude { get; init; } = "negligible";
    public long ExactSignPValueBps { get; init; }
    public long HolmAdjustedPValueBps { get; init; }
}

public sealed record PairedItemDiff
{
    public string ItemId { get; init; } = string.Empty;
    public string PillarId { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string Tier { get; init; } = string.Empty;
    public long ScoreABps { get; init; }
    public long ScoreBBps { get; init; }
    public long DiffBps { get; init; }
    public int ThinkingTokensA { get; init; }
    public int ThinkingTokensB { get; init; }
}

public sealed record PairedComparisonResult
{
    public string LabelA { get; init; } = string.Empty;
    public string LabelB { get; init; } = string.Empty;
    public string RecordIdA { get; init; } = string.Empty;
    public string RecordIdB { get; init; } = string.Empty;
    public int SharedExecutedItems { get; init; }
    public int ExcludedContextSkippedItems { get; init; }
    public long MeanScoreABps { get; init; }
    public long MeanScoreBBps { get; init; }
    public long MeanDiffBps { get; init; }
    public long Bootstrap95LowerBps { get; init; }
    public long Bootstrap95UpperBps { get; init; }
    public long CliffsDeltaBps { get; init; }
    public string CliffsMagnitude { get; init; } = "negligible";
    public int WinsA { get; init; }
    public int WinsB { get; init; }
    public int Ties { get; init; }
    public int PassAOnly { get; init; }
    public int PassBOnly { get; init; }
    public long ExactSignPValueBps { get; init; }
    public long CompositeHarmonicDiffBps { get; init; }
    public long MeanThinkingTokensA { get; init; }
    public long MeanThinkingTokensB { get; init; }
    public long MeanThinkingTokensDiff { get; init; }
    public IReadOnlyList<PillarComparisonEntry> PillarComparisons { get; init; } = Array.Empty<PillarComparisonEntry>();
    public IReadOnlyList<PairedItemDiff> ItemDiffs { get; init; } = Array.Empty<PairedItemDiff>();
    public string StatisticalVerdict { get; init; } = string.Empty;
}

public sealed record ReasoningLevelPoint
{
    public string ReasoningLevel { get; init; } = "default";
    public string DisplayLabel { get; init; } = "Default (Server)";
    public int RunCount { get; init; }
    public string RepresentativeRecordId { get; init; } = string.Empty;
    public long CompositeHarmonicBps { get; init; }
    public long CompositeArithmeticBps { get; init; }
    public long WilsonLowerBps { get; init; }
    public long WilsonUpperBps { get; init; }
    public long CodeHybridBps { get; init; }
    public long RulerCtxBps { get; init; }
    public long BfclToolsBps { get; init; }
    public long OneShotRepoBps { get; init; }
    public long BidiPerturbBps { get; init; }
    public bool HasBidiPerturb { get; init; }
    public long AgenticHarnessBps { get; init; }
    public bool HasAgenticHarness { get; init; }
    public long DeltaVsBaselineHarmonicBps { get; init; }
    public long DeltaVsPreviousHarmonicBps { get; init; }
    public long ExactSignPValueVsBaselineBps { get; init; }
    public long HolmAdjustedPValueVsBaselineBps { get; init; }
    public long CliffsDeltaVsBaselineBps { get; init; }
    public long MeanThinkingTokensPerItem { get; init; }
    public long ThinkingTokenShareBps { get; init; }
    public long CompositeHarmonicBpsPer1kThinkingTokens { get; init; }
    public long TotalDurationMs { get; init; }
    public int ThinkingLoopCount { get; init; }
    public int TruncatedInThinkingCount { get; init; }
    public bool IsParetoOptimal { get; init; }
    public bool IsRecommendedSweetSpot { get; init; }
}

public sealed record ReasoningScalingCohort
{
    public string CohortKey { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string ModelGroupKey { get; init; } = string.Empty;
    public string ModelFamily { get; init; } = string.Empty;
    public string Quant { get; init; } = ModelIdentity.UnknownQuant;
    public string Backend { get; init; } = ServerRuntimeInfo.UnknownValue;
    public string KvCacheKey { get; init; } = ServerRuntimeInfo.UnknownValue;
    public SuiteProfileKind SuiteProfile { get; init; } = SuiteProfileKind.OfficialFull;
    public string BaselineLevel { get; init; } = "default";
    public string SweetSpotLevel { get; init; } = "default";
    public string PeakScoreLevel { get; init; } = "default";
    public IReadOnlyList<ReasoningLevelPoint> Points { get; init; } = Array.Empty<ReasoningLevelPoint>();
}

/// <summary>
/// Grouping, scope filtering, leaderboard aggregation, Lean-4-exact paired comparison,
/// and reasoning-level Pareto frontier analysis over <see cref="ArchivedRunRecord"/> entries.
/// </summary>
public static class ComparisonReport
{
    private static readonly int[] CanonicalRulerTiers = [32_768, 65_536, 131_072, 262_144, 430_080, 524_288, 786_432, 1_048_576];

    public static ComparisonGroupBy ChooseDefaultGroupBy(IReadOnlyList<ArchivedRunRecord> records)
    {
        if (records is null || records.Count == 0)
        {
            return ComparisonGroupBy.ModelQuant;
        }

        var hasMultiReasoning = records
            .GroupBy(r => string.IsNullOrWhiteSpace(r.ModelGroupKey) ? r.ModelId : r.ModelGroupKey, StringComparer.OrdinalIgnoreCase)
            .Any(g => g.Select(r => ReasoningLevel.Normalize(r.EffectiveReasoningLevel))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count() >= 2);

        return hasMultiReasoning
            ? ComparisonGroupBy.ModelQuantReasoning
            : ComparisonGroupBy.ModelQuant;
    }

    public static IReadOnlyList<ArchivedRunRecord> FilterByScope(
        IReadOnlyList<ArchivedRunRecord> records,
        ComparisonScope scope)
    {
        if (records is null || records.Count == 0)
        {
            return Array.Empty<ArchivedRunRecord>();
        }

        return scope switch
        {
            ComparisonScope.OfficialComparableOnly => records
                .Where(r => !r.IsHistoricalImport && r.IsOfficialComparable)
                .ToList(),
            ComparisonScope.CompleteRuns => records
                .Where(r => !r.IsHistoricalImport && r.IsComplete)
                .ToList(),
            _ => records.ToList()
        };
    }

    public static IReadOnlyList<GroupedLeaderboardEntry> BuildLeaderboard(
        IReadOnlyList<ArchivedRunRecord> records,
        ComparisonGroupBy groupBy = ComparisonGroupBy.Auto,
        ComparisonScope scope = ComparisonScope.CompleteRuns,
        ComparisonAggregateMode aggregateMode = ComparisonAggregateMode.Mean)
    {
        var scoped = FilterByScope(records, scope);
        if (scoped.Count == 0)
        {
            return Array.Empty<GroupedLeaderboardEntry>();
        }

        var resolvedGroupBy = groupBy == ComparisonGroupBy.Auto
            ? ChooseDefaultGroupBy(scoped)
            : groupBy;

        var grouped = scoped.GroupBy(r => BuildGroupKey(r, resolvedGroupBy), StringComparer.OrdinalIgnoreCase);
        var entries = new List<GroupedLeaderboardEntry>();

        foreach (var group in grouped)
        {
            var runs = group.OrderByDescending(r => r.CompletedAt).ThenBy(r => r.RecordId, StringComparer.OrdinalIgnoreCase).ToList();
            var rep = SelectRepresentative(runs, aggregateMode);
            var sourceRuns = aggregateMode switch
            {
                ComparisonAggregateMode.BestRun => [rep],
                ComparisonAggregateMode.LatestRun => [runs[0]],
                _ => runs
            };

            var compHarmonic = AggregateBps(sourceRuns.Select(r => r.CompositeHarmonicBps).ToList(), aggregateMode);
            var compArithmetic = AggregateBps(sourceRuns.Select(r => r.CompositeArithmeticBps).ToList(), aggregateMode);
            var wilsonLo = AggregateBps(sourceRuns.Select(r => r.CompositeWilsonLowerBps).ToList(), aggregateMode);
            var wilsonHi = AggregateBps(sourceRuns.Select(r => r.CompositeWilsonUpperBps).ToList(), aggregateMode);

            var codeBps = AggregatePillarScore(sourceRuns, PillarId.CodeHybrid, aggregateMode);
            var rulerBps = AggregatePillarScore(sourceRuns, PillarId.RulerCtx, aggregateMode);
            var bfclBps = AggregatePillarScore(sourceRuns, PillarId.BfclTools, aggregateMode);
            var oneshotBps = AggregatePillarScore(sourceRuns, PillarId.OneShotRepo, aggregateMode);
            var hasBidi = sourceRuns.Any(HasBidiPerturbPillar);
            var bidiBps = hasBidi ? AggregatePillarScore(sourceRuns, PillarId.BidiPerturb, aggregateMode) : 0L;
            var hasAgentic = sourceRuns.Any(HasAgenticHarnessPillar);
            var agenticBps = hasAgentic ? AggregatePillarScore(sourceRuns, PillarId.AgenticHarness, aggregateMode) : 0L;

            var rulerTiers = new Dictionary<int, long>();
            foreach (var tier in CanonicalRulerTiers)
            {
                var tierVals = sourceRuns
                    .Select(r => GetRulerTierScore(r, tier))
                    .Where(v => v.HasValue)
                    .Select(v => v!.Value)
                    .ToList();
                rulerTiers[tier] = tierVals.Count > 0 ? AggregateBps(tierVals, aggregateMode) : 0L;
            }

            var s32 = rulerTiers.GetValueOrDefault(32_768);
            var s64 = rulerTiers.GetValueOrDefault(65_536);
            var s128 = rulerTiers.GetValueOrDefault(131_072);
            var s256 = rulerTiers.GetValueOrDefault(262_144);
            var s420 = rulerTiers.GetValueOrDefault(430_080);
            var s512 = rulerTiers.GetValueOrDefault(524_288);
            var s768 = rulerTiers.GetValueOrDefault(786_432);
            var s1024 = rulerTiers.GetValueOrDefault(1_048_576);
            var has768 = sourceRuns.Any(r => r.RulerDiagnostics?.Tiers.Any(t => t.TierTokens == 786_432) == true);
            var has1024 = sourceRuns.Any(r => r.RulerDiagnostics?.Tiers.Any(t => t.TierTokens == 1_048_576) == true);

            var effCtxK = sourceRuns.Any(r => r.RulerDiagnostics is not null)
                ? ((has768 && has1024)
                    ? ScoringKernel.EffectiveContextK8(s32, s64, s128, s256, s420, s512, s768, s1024)
                    : has1024
                        ? ScoringKernel.EffectiveContextK7(s32, s64, s128, s256, s420, s512, s1024)
                        : ScoringKernel.EffectiveContextK6(s32, s64, s128, s256, s420, s512))
                : 0;
            var kneeK = sourceRuns.Any(r => r.RulerDiagnostics is not null)
                ? ((has768 && has1024)
                    ? ScoringKernel.DegradationKneeK8(s32, s64, s128, s256, s420, s512, s768, s1024)
                    : has1024
                        ? ScoringKernel.DegradationKneeK7(s32, s64, s128, s256, s420, s512, s1024)
                        : ScoringKernel.DegradationKneeK6(s32, s64, s128, s256, s420, s512))
                : 0;

            var meanThinkTok = AggregateLong(sourceRuns.Select(r => r.ReasoningAnalytics.MeanThinkingTokensPerItem).ToList(), aggregateMode);
            var thinkShareBps = AggregateBps(sourceRuns.Select(r => r.ReasoningAnalytics.ThinkingTokenShareBps).ToList(), aggregateMode);
            var bpsPer1k = meanThinkTok > 0
                ? FixedPointStats.RoundDivToEven(compHarmonic * 1_000L, meanThinkTok)
                : 0L;

            var genVals = sourceRuns.Where(r => r.MeanGenTokPerSec is > 0).Select(r => r.MeanGenTokPerSec!.Value).ToList();
            var prefillVals = sourceRuns.Where(r => r.MeanPrefillTokPerSec is > 0).Select(r => r.MeanPrefillTokPerSec!.Value).ToList();

            var distinctBackends = runs.Select(r => r.Backend).Where(b => !string.IsNullOrWhiteSpace(b)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var distinctKvs = runs.Select(r => r.KvCacheKey).Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var distinctReasons = runs.Select(r => ReasoningLevel.Normalize(r.EffectiveReasoningLevel)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var backend = distinctBackends.Count == 1 ? distinctBackends[0] : (distinctBackends.Count > 1 ? "mixed" : rep.Backend);
            var kvKey = distinctKvs.Count == 1 ? distinctKvs[0] : (distinctKvs.Count > 1 ? "mixed" : rep.KvCacheKey);
            var effReason = distinctReasons.Count == 1 ? distinctReasons[0] : (distinctReasons.Count > 1 ? "mixed" : rep.EffectiveReasoningLevel);

            entries.Add(new GroupedLeaderboardEntry
            {
                GroupKey = group.Key,
                DisplayName = $"{rep.ModelFamily} ({rep.Quant})",
                ModelFamily = rep.ModelFamily,
                Quant = rep.Quant,
                Backend = backend,
                KvCacheKey = kvKey,
                EffectiveReasoningLevel = effReason,
                ServerContextSize = rep.ServerContextSize,
                ModelNativeContextSize = rep.ModelNativeContextSize,
                EffectiveMaxContextSize = rep.EffectiveMaxContextSize,
                ContextLimitReason = rep.ContextLimitReason,
                RunCount = runs.Count,
                RecordIds = runs.Select(r => r.RecordId).ToList(),
                RepresentativeRecord = rep,
                CompositeHarmonicBps = compHarmonic,
                CompositeArithmeticBps = compArithmetic,
                CompositeWilsonLowerBps = wilsonLo,
                CompositeWilsonUpperBps = wilsonHi,
                CodeHybridBps = codeBps,
                RulerCtxBps = rulerBps,
                BfclToolsBps = bfclBps,
                OneShotRepoBps = oneshotBps,
                BidiPerturbBps = bidiBps,
                HasBidiPerturb = hasBidi,
                AgenticHarnessBps = agenticBps,
                HasAgenticHarness = hasAgentic,
                RulerTiersBps = rulerTiers,
                EffectiveContextK = effCtxK,
                DegradationKneeK = kneeK,
                MeanThinkingTokensPerItem = meanThinkTok,
                ThinkingTokenShareBps = thinkShareBps,
                CompositeBpsPer1kThinkingTokens = bpsPer1k,
                MeanGenTokPerSec = genVals.Count > 0 ? Math.Round(AggregateDouble(genVals, aggregateMode), 2) : null,
                MeanPrefillTokPerSec = prefillVals.Count > 0 ? Math.Round(AggregateDouble(prefillVals, aggregateMode), 2) : null,
                TotalDurationMs = AggregateLong(sourceRuns.Select(r => r.TotalDurationMs).ToList(), aggregateMode),
                TotalRequeryCount = sourceRuns.Sum(r => r.TotalRequeryCount),
                RequeryAuditLog = sourceRuns
                    .SelectMany(r => r.RequeryAuditLog ?? Array.Empty<string>())
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Distinct(StringComparer.Ordinal)
                    .ToList()
            });
        }

        var ordered = entries
            .OrderByDescending(e => e.CompositeHarmonicBps)
            .ThenByDescending(e => e.CompositeArithmeticBps)
            .ThenBy(e => e.MeanThinkingTokensPerItem)
            .ThenBy(e => e.GroupKey, StringComparer.OrdinalIgnoreCase)
            .ToList();

        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i] = ordered[i] with { Rank = i + 1 };
        }

        return ordered;
    }

    public static PairedComparisonResult ComputePairedComparison(
        ArchivedRunRecord a,
        ArchivedRunRecord b,
        string? labelA = null,
        string? labelB = null)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        var resolvedLabelA = string.IsNullOrWhiteSpace(labelA)
            ? $"{a.ModelFamily} ({a.Quant}) [{a.EffectiveReasoningLevel}]"
            : labelA.Trim();
        var resolvedLabelB = string.IsNullOrWhiteSpace(labelB)
            ? $"{b.ModelFamily} ({b.Quant}) [{b.EffectiveReasoningLevel}]"
            : labelB.Trim();

        var bByKey = new Dictionary<(string PillarId, string ItemId), ArchivedItemScore>();
        foreach (var itemB in b.Items)
        {
            bByKey[(itemB.PillarId.ToLowerInvariant(), itemB.ItemId.ToLowerInvariant())] = itemB;
        }

        var excludedSkipped = 0;
        var winsA = 0;
        var winsB = 0;
        var ties = 0;
        var passAOnly = 0;
        var passBOnly = 0;

        var scoresA = new List<long>();
        var scoresB = new List<long>();
        var diffs = new List<long>();
        var thinkA = new List<int>();
        var thinkB = new List<int>();
        var itemDiffs = new List<PairedItemDiff>();

        var pillarBuckets = new Dictionary<string, (int Excluded, List<ArchivedItemScore> A, List<ArchivedItemScore> B)>(StringComparer.OrdinalIgnoreCase);

        foreach (var itemA in a.Items)
        {
            var key = (itemA.PillarId.ToLowerInvariant(), itemA.ItemId.ToLowerInvariant());
            if (!bByKey.TryGetValue(key, out var itemB))
            {
                continue;
            }

            if (!pillarBuckets.TryGetValue(itemA.PillarId, out var bucket))
            {
                bucket = (0, [], []);
            }

            if (itemA.SkippedDueToContextLimit || itemB.SkippedDueToContextLimit)
            {
                excludedSkipped++;
                bucket.Excluded++;
                pillarBuckets[itemA.PillarId] = bucket;
                continue;
            }

            bucket.A.Add(itemA);
            bucket.B.Add(itemB);
            pillarBuckets[itemA.PillarId] = bucket;

            var sA = FixedPointStats.Clamp01Bps(itemA.ScoreBps);
            var sB = FixedPointStats.Clamp01Bps(itemB.ScoreBps);
            var diff = sA - sB;

            if (diff > 0) winsA++;
            else if (diff < 0) winsB++;
            else ties++;

            if (itemA.Passed && !itemB.Passed) passAOnly++;
            if (!itemA.Passed && itemB.Passed) passBOnly++;

            scoresA.Add(sA);
            scoresB.Add(sB);
            diffs.Add(diff);
            thinkA.Add(itemA.EstimatedThinkingTokens);
            thinkB.Add(itemB.EstimatedThinkingTokens);

            itemDiffs.Add(new PairedItemDiff
            {
                ItemId = itemA.ItemId,
                PillarId = itemA.PillarId,
                Category = itemA.Category,
                Tier = itemA.Tier,
                ScoreABps = sA,
                ScoreBBps = sB,
                DiffBps = diff,
                ThinkingTokensA = itemA.EstimatedThinkingTokens,
                ThinkingTokensB = itemB.EstimatedThinkingTokens
            });
        }

        var sharedCount = scoresA.Count;
        var meanA = sharedCount > 0 ? FixedPointStats.Summarize(scoresA).MeanBps : 0L;
        var meanB = sharedCount > 0 ? FixedPointStats.Summarize(scoresB).MeanBps : 0L;
        var meanDiff = sharedCount > 0 ? FixedPointStats.RoundDivToEven(diffs.Sum(), sharedCount) : 0L;
        var (bootLo, bootHi) = FixedPointStats.PairedBootstrapMeanDiff95Bps(diffs);
        var cliffsDelta = FixedPointStats.CliffsDeltaBps(scoresA, scoresB);
        var cliffsMag = FixedPointStats.InterpretCliffsDelta(cliffsDelta);
        var exactP = FixedPointStats.ExactPairedSignPValueBps(winsA, winsB);

        var meanThinkA = sharedCount > 0 ? FixedPointStats.RoundDivToEven(thinkA.Sum(x => (long)x), sharedCount) : 0L;
        var meanThinkB = sharedCount > 0 ? FixedPointStats.RoundDivToEven(thinkB.Sum(x => (long)x), sharedCount) : 0L;

        var rawPillars = new List<PillarComparisonEntry>();
        foreach (var pid in EnumeratePillarsInOrder(pillarBuckets.Keys))
        {
            var (pExcluded, listA, listB) = pillarBuckets[pid];
            var pCount = listA.Count;
            var pScoresA = listA.Select(x => FixedPointStats.Clamp01Bps(x.ScoreBps)).ToList();
            var pScoresB = listB.Select(x => FixedPointStats.Clamp01Bps(x.ScoreBps)).ToList();
            var pDiffs = new List<long>(pCount);
            var pwA = 0;
            var pwB = 0;
            var pTies = 0;
            for (var i = 0; i < pCount; i++)
            {
                var d = pScoresA[i] - pScoresB[i];
                pDiffs.Add(d);
                if (d > 0) pwA++;
                else if (d < 0) pwB++;
                else pTies++;
            }

            var pMeanA = pCount > 0 ? FixedPointStats.Summarize(pScoresA).MeanBps : 0L;
            var pMeanB = pCount > 0 ? FixedPointStats.Summarize(pScoresB).MeanBps : 0L;
            var pMeanDiff = pCount > 0 ? FixedPointStats.RoundDivToEven(pDiffs.Sum(), pCount) : 0L;
            var pCliffs = FixedPointStats.CliffsDeltaBps(pScoresA, pScoresB);
            var pRawP = FixedPointStats.ExactPairedSignPValueBps(pwA, pwB);

            rawPillars.Add(new PillarComparisonEntry
            {
                PillarId = pid,
                DisplayName = PillarId.DisplayName(pid),
                SharedItems = pCount,
                ExcludedSkippedItems = pExcluded,
                MeanScoreABps = pMeanA,
                MeanScoreBBps = pMeanB,
                MeanDiffBps = pMeanDiff,
                WinsA = pwA,
                WinsB = pwB,
                Ties = pTies,
                CliffsDeltaBps = pCliffs,
                CliffsMagnitude = FixedPointStats.InterpretCliffsDelta(pCliffs),
                ExactSignPValueBps = pRawP,
                HolmAdjustedPValueBps = pRawP
            });
        }

        var holmAdjusted = FixedPointStats.HolmBonferroniBps(rawPillars.Select(p => p.ExactSignPValueBps).ToList());
        var finalPillars = new List<PillarComparisonEntry>(rawPillars.Count);
        for (var i = 0; i < rawPillars.Count; i++)
        {
            finalPillars.Add(rawPillars[i] with { HolmAdjustedPValueBps = holmAdjusted[i] });
        }

        var inv = CultureInfo.InvariantCulture;
        string verdict;
        if (sharedCount == 0)
        {
            verdict = "Insufficient shared executed items for paired inference.";
        }
        else if (exactP <= 500)
        {
            var direction = meanDiff > 0 ? resolvedLabelA : (meanDiff < 0 ? resolvedLabelB : "tied");
            verdict = $"Statistically significant difference favoring {direction} (diff={(meanDiff / 100.0).ToString("+0.00;-0.00;0.00", inv)} pp, 95% CI [{(bootLo / 100.0).ToString("0.00", inv)}, {(bootHi / 100.0).ToString("0.00", inv)}], p={(exactP / 10_000.0).ToString("0.0000", inv)}, Cliff's δ={(cliffsDelta / 10_000.0).ToString("+0.00;-0.00;0.00", inv)} [{cliffsMag}]).";
        }
        else
        {
            verdict = $"No statistically significant paired difference at α=0.05 (diff={(meanDiff / 100.0).ToString("+0.00;-0.00;0.00", inv)} pp, 95% CI [{(bootLo / 100.0).ToString("0.00", inv)}, {(bootHi / 100.0).ToString("0.00", inv)}], p={(exactP / 10_000.0).ToString("0.0000", inv)}, Cliff's δ={(cliffsDelta / 10_000.0).ToString("+0.00;-0.00;0.00", inv)} [{cliffsMag}]).";
        }

        return new PairedComparisonResult
        {
            LabelA = resolvedLabelA,
            LabelB = resolvedLabelB,
            RecordIdA = a.RecordId,
            RecordIdB = b.RecordId,
            SharedExecutedItems = sharedCount,
            ExcludedContextSkippedItems = excludedSkipped,
            MeanScoreABps = meanA,
            MeanScoreBBps = meanB,
            MeanDiffBps = meanDiff,
            Bootstrap95LowerBps = bootLo,
            Bootstrap95UpperBps = bootHi,
            CliffsDeltaBps = cliffsDelta,
            CliffsMagnitude = cliffsMag,
            WinsA = winsA,
            WinsB = winsB,
            Ties = ties,
            PassAOnly = passAOnly,
            PassBOnly = passBOnly,
            ExactSignPValueBps = exactP,
            CompositeHarmonicDiffBps = a.CompositeHarmonicBps - b.CompositeHarmonicBps,
            MeanThinkingTokensA = meanThinkA,
            MeanThinkingTokensB = meanThinkB,
            MeanThinkingTokensDiff = meanThinkA - meanThinkB,
            PillarComparisons = finalPillars,
            ItemDiffs = itemDiffs,
            StatisticalVerdict = verdict
        };
    }

    public static IReadOnlyList<ReasoningScalingCohort> BuildReasoningScalingCohorts(
        IReadOnlyList<ArchivedRunRecord> records)
    {
        if (records is null || records.Count == 0)
        {
            return Array.Empty<ReasoningScalingCohort>();
        }

        var cohorts = new List<ReasoningScalingCohort>();
        var cohortGroups = records.GroupBy(
            r => BuildCohortKey(r),
            StringComparer.OrdinalIgnoreCase);

        foreach (var cohortGroup in cohortGroups)
        {
            var levelGroups = cohortGroup
                .GroupBy(r => ReasoningLevel.Normalize(r.EffectiveReasoningLevel), StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => ReasoningLevel.Rank(g.Key))
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (levelGroups.Count < 2)
            {
                continue;
            }

            var baselineGroup = levelGroups[0];
            var baselineRuns = baselineGroup.OrderByDescending(r => r.CompletedAt).ToList();
            var baselineRep = baselineRuns[0];

            var rawPoints = new List<(ReasoningLevelPoint Point, ArchivedRunRecord Rep)>(levelGroups.Count);
            var nonBaselineRawPValues = new List<long>();
            var nonBaselineIndices = new List<int>();

            long? previousHarmonic = null;
            long baselineHarmonic = 0L;

            for (var idx = 0; idx < levelGroups.Count; idx++)
            {
                var lg = levelGroups[idx];
                var runs = lg.OrderByDescending(r => r.CompletedAt).ToList();
                var rep = runs[0];

                var compHarmonic = AggregateBps(runs.Select(r => r.CompositeHarmonicBps).ToList(), ComparisonAggregateMode.Mean);
                var compArith = AggregateBps(runs.Select(r => r.CompositeArithmeticBps).ToList(), ComparisonAggregateMode.Mean);
                var wilsonLo = AggregateBps(runs.Select(r => r.CompositeWilsonLowerBps).ToList(), ComparisonAggregateMode.Mean);
                var wilsonHi = AggregateBps(runs.Select(r => r.CompositeWilsonUpperBps).ToList(), ComparisonAggregateMode.Mean);

                var codeBps = AggregatePillarScore(runs, PillarId.CodeHybrid, ComparisonAggregateMode.Mean);
                var rulerBps = AggregatePillarScore(runs, PillarId.RulerCtx, ComparisonAggregateMode.Mean);
                var bfclBps = AggregatePillarScore(runs, PillarId.BfclTools, ComparisonAggregateMode.Mean);
                var oneshotBps = AggregatePillarScore(runs, PillarId.OneShotRepo, ComparisonAggregateMode.Mean);
                var hasBidi = runs.Any(HasBidiPerturbPillar);
                var bidiBps = hasBidi ? AggregatePillarScore(runs, PillarId.BidiPerturb, ComparisonAggregateMode.Mean) : 0L;
                var hasAgentic = runs.Any(HasAgenticHarnessPillar);
                var agenticBps = hasAgentic ? AggregatePillarScore(runs, PillarId.AgenticHarness, ComparisonAggregateMode.Mean) : 0L;

                var meanThinkTok = AggregateLong(runs.Select(r => r.ReasoningAnalytics.MeanThinkingTokensPerItem).ToList(), ComparisonAggregateMode.Mean);
                var thinkShareBps = AggregateBps(runs.Select(r => r.ReasoningAnalytics.ThinkingTokenShareBps).ToList(), ComparisonAggregateMode.Mean);
                var bpsPer1k = meanThinkTok > 0
                    ? FixedPointStats.RoundDivToEven(compHarmonic * 1_000L, meanThinkTok)
                    : 0L;
                var durationMs = AggregateLong(runs.Select(r => r.TotalDurationMs).ToList(), ComparisonAggregateMode.Mean);
                var loopCount = (int)AggregateLong(runs.Select(r => (long)r.ReasoningAnalytics.ThinkingLoopCount).ToList(), ComparisonAggregateMode.Mean);
                var truncCount = (int)AggregateLong(runs.Select(r => (long)r.ReasoningAnalytics.TruncatedInThinkingCount).ToList(), ComparisonAggregateMode.Mean);

                if (idx == 0)
                {
                    baselineHarmonic = compHarmonic;
                }

                var deltaBase = compHarmonic - baselineHarmonic;
                var deltaPrev = previousHarmonic.HasValue ? compHarmonic - previousHarmonic.Value : 0L;
                previousHarmonic = compHarmonic;

                long rawP = 10_000L;
                long cliffs = 0L;
                if (idx > 0)
                {
                    var paired = ComputePairedComparison(rep, baselineRep);
                    rawP = paired.ExactSignPValueBps;
                    cliffs = paired.CliffsDeltaBps;
                    nonBaselineRawPValues.Add(rawP);
                    nonBaselineIndices.Add(idx);
                }

                var point = new ReasoningLevelPoint
                {
                    ReasoningLevel = lg.Key,
                    DisplayLabel = ReasoningLevel.DisplayLabel(lg.Key),
                    RunCount = runs.Count,
                    RepresentativeRecordId = rep.RecordId,
                    CompositeHarmonicBps = compHarmonic,
                    CompositeArithmeticBps = compArith,
                    WilsonLowerBps = wilsonLo,
                    WilsonUpperBps = wilsonHi,
                    CodeHybridBps = codeBps,
                    RulerCtxBps = rulerBps,
                    BfclToolsBps = bfclBps,
                    OneShotRepoBps = oneshotBps,
                    BidiPerturbBps = bidiBps,
                    HasBidiPerturb = hasBidi,
                    AgenticHarnessBps = agenticBps,
                    HasAgenticHarness = hasAgentic,
                    DeltaVsBaselineHarmonicBps = deltaBase,
                    DeltaVsPreviousHarmonicBps = deltaPrev,
                    ExactSignPValueVsBaselineBps = rawP,
                    HolmAdjustedPValueVsBaselineBps = rawP,
                    CliffsDeltaVsBaselineBps = cliffs,
                    MeanThinkingTokensPerItem = meanThinkTok,
                    ThinkingTokenShareBps = thinkShareBps,
                    CompositeHarmonicBpsPer1kThinkingTokens = bpsPer1k,
                    TotalDurationMs = durationMs,
                    ThinkingLoopCount = loopCount,
                    TruncatedInThinkingCount = truncCount
                };

                rawPoints.Add((point, rep));
            }

            var holmAdjusted = FixedPointStats.HolmBonferroniBps(nonBaselineRawPValues);
            var points = rawPoints.Select(x => x.Point).ToList();
            for (var h = 0; h < nonBaselineIndices.Count; h++)
            {
                var pIdx = nonBaselineIndices[h];
                points[pIdx] = points[pIdx] with { HolmAdjustedPValueVsBaselineBps = holmAdjusted[h] };
            }

            // Pareto optimality across (minimize MeanThinkingTokensPerItem, maximize CompositeHarmonicBps).
            for (var i = 0; i < points.Count; i++)
            {
                var candidate = points[i];
                var dominated = false;
                for (var j = 0; j < points.Count; j++)
                {
                    if (i == j) continue;
                    var other = points[j];
                    if (DominatesOnPareto(other, candidate))
                    {
                        dominated = true;
                        break;
                    }
                }

                if (!dominated)
                {
                    points[i] = candidate with { IsParetoOptimal = true };
                }
            }

            var paretoPoints = points.Where(p => p.IsParetoOptimal).ToList();
            if (paretoPoints.Count == 0)
            {
                paretoPoints = points.ToList();
            }

            var maxScore = paretoPoints.Max(p => p.CompositeHarmonicBps);
            var peakPoint = paretoPoints
                .OrderByDescending(p => p.CompositeHarmonicBps)
                .ThenBy(p => p.MeanThinkingTokensPerItem)
                .ThenBy(p => ReasoningLevel.Rank(p.ReasoningLevel))
                .First();

            var sweetCandidates = paretoPoints
                .Where(p => p.CompositeHarmonicBps >= maxScore - 200L)
                .OrderBy(p => p.MeanThinkingTokensPerItem)
                .ThenBy(p => ReasoningLevel.Rank(p.ReasoningLevel))
                .ThenByDescending(p => p.CompositeHarmonicBps)
                .ToList();

            var sweetSpot = sweetCandidates.Count > 0
                ? sweetCandidates[0]
                : (paretoPoints
                    .Where(p => p.CompositeHarmonicBps >= maxScore - 250L)
                    .OrderByDescending(p => p.CompositeHarmonicBpsPer1kThinkingTokens)
                    .ThenBy(p => p.MeanThinkingTokensPerItem)
                    .FirstOrDefault() ?? peakPoint);

            for (var i = 0; i < points.Count; i++)
            {
                if (string.Equals(points[i].ReasoningLevel, sweetSpot.ReasoningLevel, StringComparison.OrdinalIgnoreCase))
                {
                    points[i] = points[i] with { IsRecommendedSweetSpot = true };
                }
            }

            var firstRep = rawPoints[0].Rep;
            cohorts.Add(new ReasoningScalingCohort
            {
                CohortKey = cohortGroup.Key,
                DisplayName = $"{firstRep.ModelFamily} ({firstRep.Quant}) · {RuntimeKeys.DisplayBackend(firstRep.Backend)} · kv={firstRep.KvCacheKey}",
                ModelGroupKey = firstRep.ModelGroupKey,
                ModelFamily = firstRep.ModelFamily,
                Quant = firstRep.Quant,
                Backend = firstRep.Backend,
                KvCacheKey = firstRep.KvCacheKey,
                SuiteProfile = firstRep.SuiteProfile,
                BaselineLevel = baselineGroup.Key,
                SweetSpotLevel = sweetSpot.ReasoningLevel,
                PeakScoreLevel = peakPoint.ReasoningLevel,
                Points = points
            });
        }

        return cohorts
            .OrderByDescending(c => c.Points.Max(p => p.CompositeHarmonicBps))
            .ThenBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool DominatesOnPareto(ReasoningLevelPoint q, ReasoningLevelPoint p)
    {
        if (q.CompositeHarmonicBps >= p.CompositeHarmonicBps
            && q.MeanThinkingTokensPerItem <= p.MeanThinkingTokensPerItem)
        {
            if (q.CompositeHarmonicBps > p.CompositeHarmonicBps
                || q.MeanThinkingTokensPerItem < p.MeanThinkingTokensPerItem)
            {
                return true;
            }

            return ReasoningLevel.Rank(q.ReasoningLevel) < ReasoningLevel.Rank(p.ReasoningLevel);
        }

        return false;
    }

    private static string BuildGroupKey(ArchivedRunRecord r, ComparisonGroupBy groupBy)
    {
        var modelKey = string.IsNullOrWhiteSpace(r.ModelGroupKey) ? r.ModelId : r.ModelGroupKey;
        var reason = ReasoningLevel.Normalize(r.EffectiveReasoningLevel);
        return groupBy switch
        {
            ComparisonGroupBy.ModelQuant => modelKey,
            ComparisonGroupBy.ModelQuantReasoning => $"{modelKey}__reason={reason}",
            ComparisonGroupBy.ModelQuantKvCache => $"{modelKey}__kv={r.KvCacheKey}",
            ComparisonGroupBy.ModelQuantBackend => $"{modelKey}__backend={r.Backend}",
            ComparisonGroupBy.FullConfiguration => $"{modelKey}__{r.Engine}__{r.Backend}__kv={r.KvCacheKey}__ctx={r.ServerContextSize?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}__reason={reason}",
            _ => modelKey
        };
    }

    private static string BuildCohortKey(ArchivedRunRecord r)
    {
        var modelKey = string.IsNullOrWhiteSpace(r.ModelGroupKey) ? r.ModelId : r.ModelGroupKey;
        return $"{modelKey}__{r.Backend}__kv={r.KvCacheKey}__{r.SuiteProfile}";
    }

    private static ArchivedRunRecord SelectRepresentative(List<ArchivedRunRecord> runs, ComparisonAggregateMode mode)
    {
        if (mode == ComparisonAggregateMode.BestRun)
        {
            return runs
                .OrderByDescending(r => r.CompositeHarmonicBps)
                .ThenByDescending(r => r.CompletedAt)
                .First();
        }

        return runs
            .OrderByDescending(r => r.CompletedAt)
            .ThenByDescending(r => r.CompositeHarmonicBps)
            .First();
    }

    private static bool HasBidiPerturbPillar(ArchivedRunRecord run)
        => run.PillarScores.ContainsKey(PillarId.BidiPerturb) || run.BidiPerturbDiagnostics is not null;

    private static bool HasAgenticHarnessPillar(ArchivedRunRecord run)
        => run.PillarScores.ContainsKey(PillarId.AgenticHarness) || run.AgenticDiagnostics is not null;

    private static long AggregatePillarScore(
        List<ArchivedRunRecord> runs,
        string pillarId,
        ComparisonAggregateMode mode)
    {
        var vals = new List<long>();
        foreach (var r in runs)
        {
            if (r.PillarScores.TryGetValue(pillarId, out var snap))
            {
                vals.Add(snap.ScoreBps);
            }
        }

        return vals.Count > 0 ? AggregateBps(vals, mode) : 0L;
    }

    private static long? GetRulerTierScore(ArchivedRunRecord r, int tierTokens)
    {
        var tier = r.RulerDiagnostics?.Tiers.FirstOrDefault(t => t.TierTokens == tierTokens);
        if (tier is null || (tier.ExecutedCount == 0 && tier.SkippedContextLimitCount == 0))
        {
            return null;
        }

        return tier.ExecutedCount > 0 ? tier.MeanScoreBps : 0L;
    }

    private static long AggregateBps(IReadOnlyList<long> values, ComparisonAggregateMode mode)
    {
        if (values.Count == 0)
        {
            return 0L;
        }

        return mode switch
        {
            ComparisonAggregateMode.Median => FixedPointStats.Summarize(values).MedianBps,
            ComparisonAggregateMode.BestRun => FixedPointStats.Summarize(values).MaxBps,
            ComparisonAggregateMode.LatestRun => FixedPointStats.Clamp01Bps(values[0]),
            _ => FixedPointStats.Summarize(values).MeanBps
        };
    }

    private static long AggregateLong(IReadOnlyList<long> values, ComparisonAggregateMode mode)
    {
        if (values.Count == 0)
        {
            return 0L;
        }

        if (mode == ComparisonAggregateMode.LatestRun)
        {
            return values[0];
        }

        if (mode == ComparisonAggregateMode.BestRun)
        {
            return values[0];
        }

        if (mode == ComparisonAggregateMode.Median)
        {
            var sorted = values.OrderBy(v => v).ToArray();
            var n = sorted.Length;
            return n % 2 == 1
                ? sorted[n / 2]
                : FixedPointStats.RoundDivToEven(sorted[n / 2 - 1] + sorted[n / 2], 2L);
        }

        return FixedPointStats.RoundDivToEven(values.Sum(), values.Count);
    }

    private static double AggregateDouble(IReadOnlyList<double> values, ComparisonAggregateMode mode)
    {
        if (values.Count == 0)
        {
            return 0.0;
        }

        if (mode is ComparisonAggregateMode.LatestRun or ComparisonAggregateMode.BestRun)
        {
            return values[0];
        }

        if (mode == ComparisonAggregateMode.Median)
        {
            var sorted = values.OrderBy(v => v).ToArray();
            var n = sorted.Length;
            return n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2.0;
        }

        return values.Average();
    }

    private static IEnumerable<string> EnumeratePillarsInOrder(IEnumerable<string> keys)
    {
        var keySet = new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase);
        foreach (var p in PillarId.All)
        {
            if (keySet.Remove(p))
            {
                yield return p;
            }
        }

        foreach (var extra in keySet.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            yield return extra;
        }
    }
}
