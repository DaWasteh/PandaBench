using System.Numerics;

namespace PandaBench.Core;

public readonly record struct QuartetOutcome(int Tier, bool FwdPass, bool InvPass, bool CfPass, bool IsoPass);

public readonly record struct AgenticTaskOutcome(
    int Tier,
    bool Compiled,
    bool SelfVerified,
    bool NegativeConstraintViolated,
    long ChecksBps);

public sealed record CodeAttemptOutcome(bool PassedAttempt1, bool PassedAttempt2)
{
    public static CodeAttemptOutcome OfAttemptSolved(int attemptSolved) =>
        new(attemptSolved == 1, attemptSolved == 2);

    public static CodeAttemptOutcome FromItem(bool compiled, int passedTests, int totalTests, int attemptSolved)
    {
        var allPassed = compiled && totalTests > 0 && passedTests >= totalTests;
        return new CodeAttemptOutcome(allPassed && attemptSolved == 1, allPassed && attemptSolved == 2);
    }
}

public sealed record SuiteRecord(
    bool IsHistoricalImport,
    bool IsComplete,
    string ModelKey,
    long CompositeBps);

/// <summary>
/// Pillar and composite index scoring formulas matching Lean 4
/// <c>ModelBench.PillarScoring</c>, <c>ModelBench.CompositeIndex</c>, and
/// <c>ModelBench.Statistics</c> bit-for-bit.
/// </summary>
public static class ScoringKernel
{
    /// <summary>Score a single code benchmark item in <c>[0, 10000]</c> bps.</summary>
    public static long ScoreCodeItem(bool compiled, int passedTests, int totalTests, int attemptSolved)
    {
        if (!compiled || totalTests <= 0)
        {
            return 0L;
        }

        var passed = Math.Max(0, passedTests);
        if (passed >= totalTests)
        {
            return attemptSolved switch
            {
                1 => 10_000L,
                2 => 8_000L,
                _ => 6_000L
            };
        }

        return FixedPointStats.Clamp01Bps(FixedPointStats.RoundDivToEven(6_000L * passed, totalTests));
    }

    public static int CodeTierWeight(int tier) => tier switch
    {
        1 => 100,
        2 => 150,
        3 => 200,
        4 => 250,
        _ => 100
    };

    public static int CodeTierWeight(string? tier)
    {
        var normalized = (tier ?? string.Empty).Trim().ToUpperInvariant();
        return normalized switch
        {
            "T1" or "1" => 100,
            "T2" or "2" => 150,
            "T3" or "3" => 200,
            "T4" or "4" => 250,
            _ => 100
        };
    }

    /// <summary>Weighted average score across <c>(tier, itemBps)</c> pairs in <c>[0, 10000]</c> bps.</summary>
    public static long ScoreCodePillar(IReadOnlyList<(string Tier, long ItemBps)>? items)
    {
        if (items is null || items.Count == 0)
        {
            return 0L;
        }

        var totalWeight = BigInteger.Zero;
        var weightedSum = BigInteger.Zero;
        foreach (var (tier, bps) in items)
        {
            var weight = CodeTierWeight(tier);
            totalWeight += weight;
            weightedSum += (BigInteger)weight * FixedPointStats.Clamp01Bps(bps);
        }

        if (totalWeight.IsZero)
        {
            return 0L;
        }

        return (long)FixedPointStats.Clamp01Bps(FixedPointStats.RoundDivToEven(weightedSum, totalWeight));
    }

    /// <summary>Weighted average score across integer <c>(tier, itemBps)</c> pairs in <c>[0, 10000]</c> bps.</summary>
    public static long ScoreCodePillar(IReadOnlyList<(int Tier, long ItemBps)>? items)
    {
        if (items is null || items.Count == 0)
        {
            return 0L;
        }

        var totalWeight = BigInteger.Zero;
        var weightedSum = BigInteger.Zero;
        foreach (var (tier, bps) in items)
        {
            var weight = CodeTierWeight(tier);
            totalWeight += weight;
            weightedSum += (BigInteger)weight * FixedPointStats.Clamp01Bps(bps);
        }

        if (totalWeight.IsZero)
        {
            return 0L;
        }

        return (long)FixedPointStats.Clamp01Bps(FixedPointStats.RoundDivToEven(weightedSum, totalWeight));
    }

    /// <summary>Empirical pass@1 rate in <c>[0, 10000]</c> bps.</summary>
    public static long PassAt1Bps(IReadOnlyList<CodeAttemptOutcome>? outcomes)
    {
        if (outcomes is null || outcomes.Count == 0)
        {
            return 0L;
        }

        var solved = 0;
        for (var i = 0; i < outcomes.Count; i++)
        {
            if (outcomes[i].PassedAttempt1)
            {
                solved++;
            }
        }

        return FixedPointStats.RoundDivToEven(10_000L * solved, outcomes.Count);
    }

    /// <summary>Empirical pass@2 rate (solved in attempt 1 or attempt 2) in <c>[0, 10000]</c> bps.</summary>
    public static long PassAt2Bps(IReadOnlyList<CodeAttemptOutcome>? outcomes)
    {
        if (outcomes is null || outcomes.Count == 0)
        {
            return 0L;
        }

        var solved = 0;
        for (var i = 0; i < outcomes.Count; i++)
        {
            if (outcomes[i].PassedAttempt1 || outcomes[i].PassedAttempt2)
            {
                solved++;
            }
        }

        return FixedPointStats.RoundDivToEven(10_000L * solved, outcomes.Count);
    }

    /// <summary>Trapezoidal 3-tier AUCC over 32K, 64K, and 128K checkpoints in <c>[0, 10000]</c> bps.</summary>
    public static long RulerAucc3Bps(long s32, long s64, long s128)
    {
        var c32 = FixedPointStats.Clamp01Bps(s32);
        var c64 = FixedPointStats.Clamp01Bps(s64);
        var c128 = FixedPointStats.Clamp01Bps(s128);
        return FixedPointStats.RoundDivToEven(c32 + 2L * c64 + c128, 4L);
    }

    /// <summary>Non-negative score drop from 32K to 128K context in <c>[0, 10000]</c> bps.</summary>
    public static long RulerDropBps(long s32, long s128)
        => Math.Max(0L, FixedPointStats.Clamp01Bps(s32) - FixedPointStats.Clamp01Bps(s128));

    /// <summary>Relative retention ratio <c>s128 / s32</c> in <c>[0, 10000]</c> bps (<c>0</c> when <c>c32 == 0</c>).</summary>
    public static long RulerRetentionBps(long s32, long s128)
    {
        var c32 = FixedPointStats.Clamp01Bps(s32);
        var c128 = FixedPointStats.Clamp01Bps(s128);
        return c32 == 0L
            ? 0L
            : FixedPointStats.Clamp01Bps(FixedPointStats.RoundDivToEven(10_000L * c128, c32));
    }

    /// <summary>Highest context tier <c>L in {32, 64, 128}</c> where every checkpoint &lt;= L meets &gt;= 8000 bps, else <c>0</c>.</summary>
    public static int EffectiveContextK(long s32, long s64, long s128)
    {
        var c32 = FixedPointStats.Clamp01Bps(s32);
        var c64 = FixedPointStats.Clamp01Bps(s64);
        var c128 = FixedPointStats.Clamp01Bps(s128);
        if (c32 < 8_000L)
        {
            return 0;
        }

        if (c64 < 8_000L)
        {
            return 32;
        }

        if (c128 < 8_000L)
        {
            return 64;
        }

        return 128;
    }

    /// <summary>
    /// Log-octave trapezoidal 6-tier AUCC across <c>{32k, 64k, 128k, 256k, 420k, 512k}</c>
    /// normalized by <c>800</c> in <c>[0, 10000]</c> bps.
    /// </summary>
    public static long RulerAucc6Bps(long s32, long s64, long s128, long s256, long s420, long s512)
    {
        var c32 = FixedPointStats.Clamp01Bps(s32);
        var c64 = FixedPointStats.Clamp01Bps(s64);
        var c128 = FixedPointStats.Clamp01Bps(s128);
        var c256 = FixedPointStats.Clamp01Bps(s256);
        var c420 = FixedPointStats.Clamp01Bps(s420);
        var c512 = FixedPointStats.Clamp01Bps(s512);
        return FixedPointStats.RoundDivToEven(
            100L * c32 + 200L * c64 + 200L * c128 + 171L * c256 + 100L * c420 + 29L * c512,
            800L);
    }

    /// <summary>
    /// Trapezoidal AUCC up to 420K across <c>{32k, 64k, 128k, 256k, 420k}</c>
    /// normalized by <c>742</c> in <c>[0, 10000]</c> bps.
    /// </summary>
    public static long RulerAuccUpTo420kBps(long s32, long s64, long s128, long s256, long s420)
    {
        var c32 = FixedPointStats.Clamp01Bps(s32);
        var c64 = FixedPointStats.Clamp01Bps(s64);
        var c128 = FixedPointStats.Clamp01Bps(s128);
        var c256 = FixedPointStats.Clamp01Bps(s256);
        var c420 = FixedPointStats.Clamp01Bps(s420);
        return FixedPointStats.RoundDivToEven(
            100L * c32 + 200L * c64 + 200L * c128 + 171L * c256 + 71L * c420,
            742L);
    }

    /// <summary>
    /// Trapezoidal working-100k+ AUCC across <c>{128k, 256k, 420k, 512k}</c>
    /// normalized by <c>400</c> in <c>[0, 10000]</c> bps.
    /// </summary>
    public static long RulerWorking100kPlusBps(long s128, long s256, long s420, long s512)
    {
        var c128 = FixedPointStats.Clamp01Bps(s128);
        var c256 = FixedPointStats.Clamp01Bps(s256);
        var c420 = FixedPointStats.Clamp01Bps(s420);
        var c512 = FixedPointStats.Clamp01Bps(s512);
        return FixedPointStats.RoundDivToEven(
            100L * c128 + 171L * c256 + 100L * c420 + 29L * c512,
            400L);
    }

    /// <summary>
    /// Highest 6-tier context checkpoint <c>L in {32, 64, 128, 256, 420, 512}</c> where every
    /// checkpoint &lt;= L achieves &gt;= 8000 bps, else <c>0</c>.
    /// </summary>
    public static int EffectiveContextK6(long s32, long s64, long s128, long s256, long s420, long s512)
    {
        var c32 = FixedPointStats.Clamp01Bps(s32);
        var c64 = FixedPointStats.Clamp01Bps(s64);
        var c128 = FixedPointStats.Clamp01Bps(s128);
        var c256 = FixedPointStats.Clamp01Bps(s256);
        var c420 = FixedPointStats.Clamp01Bps(s420);
        var c512 = FixedPointStats.Clamp01Bps(s512);
        if (c32 < 8_000L) return 0;
        if (c64 < 8_000L) return 32;
        if (c128 < 8_000L) return 64;
        if (c256 < 8_000L) return 128;
        if (c420 < 8_000L) return 256;
        if (c512 < 8_000L) return 420;
        return 512;
    }

    /// <summary>
    /// First tier <c>L in {64, 128, 256, 420, 512}</c> where the clamped drop <c>c32 - cL &gt; 1000</c>
    /// bps from the 32K baseline, else <c>0</c>.
    /// </summary>
    public static int DegradationKneeK6(long s32, long s64, long s128, long s256, long s420, long s512)
    {
        var c32 = FixedPointStats.Clamp01Bps(s32);
        var c64 = FixedPointStats.Clamp01Bps(s64);
        var c128 = FixedPointStats.Clamp01Bps(s128);
        var c256 = FixedPointStats.Clamp01Bps(s256);
        var c420 = FixedPointStats.Clamp01Bps(s420);
        var c512 = FixedPointStats.Clamp01Bps(s512);
        if (c32 - c64 > 1_000L) return 64;
        if (c32 - c128 > 1_000L) return 128;
        if (c32 - c256 > 1_000L) return 256;
        if (c32 - c420 > 1_000L) return 420;
        if (c32 - c512 > 1_000L) return 512;
        return 0;
    }

    /// <summary>
    /// Log-octave trapezoidal 7-tier AUCC across <c>{32k, 64k, 128k, 256k, 420k, 512k, 1024k}</c>
    /// normalized by <c>1000</c> in <c>[0, 10000]</c> bps.
    /// </summary>
    public static long RulerAucc7Bps(long s32, long s64, long s128, long s256, long s420, long s512, long s1024)
    {
        var c32 = FixedPointStats.Clamp01Bps(s32);
        var c64 = FixedPointStats.Clamp01Bps(s64);
        var c128 = FixedPointStats.Clamp01Bps(s128);
        var c256 = FixedPointStats.Clamp01Bps(s256);
        var c420 = FixedPointStats.Clamp01Bps(s420);
        var c512 = FixedPointStats.Clamp01Bps(s512);
        var c1024 = FixedPointStats.Clamp01Bps(s1024);
        return FixedPointStats.RoundDivToEven(
            100L * c32 + 200L * c64 + 200L * c128 + 171L * c256 + 100L * c420 + 129L * c512 + 100L * c1024,
            1000L);
    }

    /// <summary>
    /// Trapezoidal working-100k+ AUCC across <c>{128k, 256k, 420k, 512k, 1024k}</c>
    /// normalized by <c>600</c> in <c>[0, 10000]</c> bps.
    /// </summary>
    public static long RulerWorking100kPlus7Bps(long s128, long s256, long s420, long s512, long s1024)
    {
        var c128 = FixedPointStats.Clamp01Bps(s128);
        var c256 = FixedPointStats.Clamp01Bps(s256);
        var c420 = FixedPointStats.Clamp01Bps(s420);
        var c512 = FixedPointStats.Clamp01Bps(s512);
        var c1024 = FixedPointStats.Clamp01Bps(s1024);
        return FixedPointStats.RoundDivToEven(
            100L * c128 + 171L * c256 + 100L * c420 + 129L * c512 + 100L * c1024,
            600L);
    }

    /// <summary>
    /// Highest 7-tier context checkpoint <c>L in {32, 64, 128, 256, 420, 512, 1024}</c> where every
    /// checkpoint &lt;= L achieves &gt;= 8000 bps, else <c>0</c>.
    /// </summary>
    public static int EffectiveContextK7(long s32, long s64, long s128, long s256, long s420, long s512, long s1024)
    {
        var base6 = EffectiveContextK6(s32, s64, s128, s256, s420, s512);
        if (base6 == 512 && FixedPointStats.Clamp01Bps(s1024) >= 8_000L)
        {
            return 1024;
        }

        return base6;
    }

    /// <summary>
    /// First tier <c>L in {64, 128, 256, 420, 512, 1024}</c> where the clamped drop <c>c32 - cL &gt; 1000</c>
    /// bps from the 32K baseline, else <c>0</c>.
    /// </summary>
    public static int DegradationKneeK7(long s32, long s64, long s128, long s256, long s420, long s512, long s1024)
    {
        var baseKnee = DegradationKneeK6(s32, s64, s128, s256, s420, s512);
        if (baseKnee > 0)
        {
            return baseKnee;
        }

        return FixedPointStats.Clamp01Bps(s32) - FixedPointStats.Clamp01Bps(s1024) > 1_000L ? 1024 : 0;
    }

    /// <summary>
    /// Log-octave trapezoidal 8-tier AUCC across <c>{32k, 64k, 128k, 256k, 420k, 512k, 768k, 1024k}</c>
    /// normalized by <c>1000</c> in <c>[0, 10000]</c> bps.
    /// </summary>
    public static long RulerAucc8Bps(long s32, long s64, long s128, long s256, long s420, long s512, long s768, long s1024)
    {
        var c32 = FixedPointStats.Clamp01Bps(s32);
        var c64 = FixedPointStats.Clamp01Bps(s64);
        var c128 = FixedPointStats.Clamp01Bps(s128);
        var c256 = FixedPointStats.Clamp01Bps(s256);
        var c420 = FixedPointStats.Clamp01Bps(s420);
        var c512 = FixedPointStats.Clamp01Bps(s512);
        var c768 = FixedPointStats.Clamp01Bps(s768);
        var c1024 = FixedPointStats.Clamp01Bps(s1024);
        return FixedPointStats.RoundDivToEven(
            100L * c32 + 200L * c64 + 200L * c128 + 171L * c256 + 100L * c420 + 87L * c512 + 100L * c768 + 42L * c1024,
            1000L);
    }

    /// <summary>
    /// Trapezoidal working-100k+ AUCC across <c>{128k, 256k, 420k, 512k, 768k, 1024k}</c>
    /// normalized by <c>600</c> in <c>[0, 10000]</c> bps.
    /// </summary>
    public static long RulerWorking100kPlus8Bps(long s128, long s256, long s420, long s512, long s768, long s1024)
    {
        var c128 = FixedPointStats.Clamp01Bps(s128);
        var c256 = FixedPointStats.Clamp01Bps(s256);
        var c420 = FixedPointStats.Clamp01Bps(s420);
        var c512 = FixedPointStats.Clamp01Bps(s512);
        var c768 = FixedPointStats.Clamp01Bps(s768);
        var c1024 = FixedPointStats.Clamp01Bps(s1024);
        return FixedPointStats.RoundDivToEven(
            100L * c128 + 171L * c256 + 100L * c420 + 87L * c512 + 100L * c768 + 42L * c1024,
            600L);
    }

    /// <summary>
    /// Highest 8-tier context checkpoint <c>L in {32, 64, 128, 256, 420, 512, 768, 1024}</c> where every
    /// checkpoint &lt;= L achieves &gt;= 8000 bps, else <c>0</c>.
    /// </summary>
    public static int EffectiveContextK8(long s32, long s64, long s128, long s256, long s420, long s512, long s768, long s1024)
    {
        var base6 = EffectiveContextK6(s32, s64, s128, s256, s420, s512);
        if (base6 == 512 && FixedPointStats.Clamp01Bps(s768) >= 8_000L)
        {
            return FixedPointStats.Clamp01Bps(s1024) >= 8_000L ? 1024 : 768;
        }

        return base6;
    }

    /// <summary>
    /// First tier <c>L in {64, 128, 256, 420, 512, 768, 1024}</c> where the clamped drop <c>c32 - cL &gt; 1000</c>
    /// bps from the 32K baseline, else <c>0</c>.
    /// </summary>
    public static int DegradationKneeK8(long s32, long s64, long s128, long s256, long s420, long s512, long s768, long s1024)
    {
        var baseKnee = DegradationKneeK6(s32, s64, s128, s256, s420, s512);
        if (baseKnee > 0)
        {
            return baseKnee;
        }

        var c32 = FixedPointStats.Clamp01Bps(s32);
        if (c32 - FixedPointStats.Clamp01Bps(s768) > 1_000L)
        {
            return 768;
        }

        return c32 - FixedPointStats.Clamp01Bps(s1024) > 1_000L ? 1024 : 0;
    }

    /// <summary>BFCL abstention gate: emitting any tool call scores <c>0</c>; true abstention scores <c>10000</c>.</summary>
    public static long ScoreBfclAbstention(int emittedToolCalls, bool hasAbstentionText)
    {
        if (emittedToolCalls > 0)
        {
            return 0L;
        }

        return hasAbstentionText ? 10_000L : 0L;
    }

    /// <summary>BFCL parallel multi-tool F1-style matching score in <c>[0, 10000]</c> bps.</summary>
    public static long ScoreBfclParallelItem(long matchedSumBps, int expectedCount, int actualCount)
    {
        var exp = Math.Max(0, expectedCount);
        var act = Math.Max(0, actualCount);
        var denom = exp + act;
        if (denom == 0)
        {
            return 10_000L;
        }

        var matched = Math.Max(0L, matchedSumBps);
        return (long)FixedPointStats.Clamp01Bps(FixedPointStats.RoundDivToEven((BigInteger)2 * matched, denom));
    }

    /// <summary>BFCL stateful tool-use item score with hard cap at <c>3500</c> bps on critical invariant violation.</summary>
    public static long ScoreBfclStatefulItem(long sandboxMatchBps, long astValidBps, bool criticalInvariantViolated)
    {
        var raw = FixedPointStats.RoundDivToEven(
            FixedPointStats.Clamp01Bps(sandboxMatchBps) + FixedPointStats.Clamp01Bps(astValidBps),
            2L);
        return criticalInvariantViolated ? Math.Min(raw, 3_500L) : raw;
    }

    /// <summary>One-shot repo task score: non-compilation gates to <c>0</c>; negative constraint violation caps at <c>2500</c>.</summary>
    public static long ScoreOneShotItem(bool compiled, bool negativeConstraintViolated, long weightedChecksBps)
    {
        if (!compiled)
        {
            return 0L;
        }

        var c = FixedPointStats.Clamp01Bps(weightedChecksBps);
        return negativeConstraintViolated ? Math.Min(c, 2_500L) : c;
    }

    /// <summary>
    /// Agentic coding harness task score in <c>[0, 10000]</c> bps:
    /// non-compilation gates strictly to <c>0</c>; unverified final edits (<c>!selfVerified</c>)
    /// are scaled by <c>85/100</c> via banker's rounding (max <c>8500</c> bps);
    /// negative constraint violations cap at <c>2500</c> bps.
    /// </summary>
    public static long ScoreAgenticItem(bool compiled, bool selfVerified, bool negativeConstraintViolated, long checksBps)
    {
        if (!compiled)
        {
            return 0L;
        }

        var c = FixedPointStats.Clamp01Bps(checksBps);
        var verified = selfVerified ? c : FixedPointStats.RoundDivToEven(85L * c, 100L);
        return negativeConstraintViolated ? Math.Min(verified, 2_500L) : verified;
    }

    /// <summary>Tier-weighted composite <c>agentic_harness</c> pillar score in <c>[0, 10000]</c> bps.</summary>
    public static long ScoreAgenticPillar(IReadOnlyList<AgenticTaskOutcome>? outcomes)
    {
        if (outcomes is null || outcomes.Count == 0)
        {
            return 0L;
        }

        var items = new List<(int Tier, long ItemBps)>(outcomes.Count);
        for (var i = 0; i < outcomes.Count; i++)
        {
            var o = outcomes[i];
            items.Add((o.Tier, ScoreAgenticItem(o.Compiled, o.SelfVerified, o.NegativeConstraintViolated, o.ChecksBps)));
        }

        return ScoreCodePillar(items);
    }

    /// <summary>Rate of compiled &amp; self-verified agentic tasks in <c>[0, 10000]</c> bps.</summary>
    public static long SelfVerifiedRateBps(IReadOnlyList<AgenticTaskOutcome>? outcomes)
    {
        if (outcomes is null || outcomes.Count == 0)
        {
            return 0L;
        }

        var hits = 0;
        for (var i = 0; i < outcomes.Count; i++)
        {
            if (outcomes[i].Compiled && outcomes[i].SelfVerified)
            {
                hits++;
            }
        }

        return FixedPointStats.RoundDivToEven(10_000L * hits, outcomes.Count);
    }

    /// <summary>Arithmetic mean composite across clamped <c>[0, 10000]</c> pillar scores (<c>0</c> if empty).</summary>
    public static long ArithmeticCompositeBps(IReadOnlyList<long>? pillars)
    {
        if (pillars is null || pillars.Count == 0)
        {
            return 0L;
        }

        var sum = BigInteger.Zero;
        for (var i = 0; i < pillars.Count; i++)
        {
            sum += FixedPointStats.Clamp01Bps(pillars[i]);
        }

        return (long)FixedPointStats.RoundDivToEven(sum, pillars.Count);
    }

    /// <summary>
    /// Exact harmonic mean composite across clamped <c>[0, 10000]</c> pillar scores using
    /// exact integer common-denominator arithmetic <c>K * P / sum(P / p_i)</c>.
    /// </summary>
    public static long HarmonicCompositeBps(IReadOnlyList<long>? pillars)
    {
        if (pillars is null || pillars.Count == 0)
        {
            return 0L;
        }

        var count = pillars.Count;
        var clamped = new long[count];
        for (var i = 0; i < count; i++)
        {
            var c = FixedPointStats.Clamp01Bps(pillars[i]);
            if (c <= 0)
            {
                return 0L;
            }

            clamped[i] = c;
        }

        var product = BigInteger.One;
        for (var i = 0; i < count; i++)
        {
            product *= clamped[i];
        }

        var denomSum = BigInteger.Zero;
        for (var i = 0; i < count; i++)
        {
            denomSum += product / clamped[i];
        }

        return (long)FixedPointStats.Clamp01Bps(FixedPointStats.RoundDivToEven((BigInteger)count * product, denomSum));
    }

    /// <summary>Canonical-gated quartet score in <c>[0, 10000]</c> bps.</summary>
    public static long ScoreQuartetItem(bool fwdPass, bool invPass, bool cfPass, bool isoPass)
    {
        if (!fwdPass)
        {
            return 0L;
        }

        return 2_000L
               + (invPass ? 3_000L : 0L)
               + (cfPass ? 3_000L : 0L)
               + (isoPass ? 2_000L : 0L);
    }

    /// <summary>Tier-weighted composite <c>bidi_perturb</c> pillar score in <c>[0, 10000]</c> bps.</summary>
    public static long ScoreQuartetPillar(IReadOnlyList<QuartetOutcome>? outcomes)
    {
        if (outcomes is null || outcomes.Count == 0)
        {
            return 0L;
        }

        var items = new List<(int Tier, long ItemBps)>(outcomes.Count);
        for (var i = 0; i < outcomes.Count; i++)
        {
            var o = outcomes[i];
            items.Add((o.Tier, ScoreQuartetItem(o.FwdPass, o.InvPass, o.CfPass, o.IsoPass)));
        }

        return ScoreCodePillar(items);
    }

    /// <summary>Canonical forward accuracy rate (<c>fwdPass</c>) in <c>[0, 10000]</c> bps.</summary>
    public static long CanonicalForwardBps(IReadOnlyList<QuartetOutcome>? outcomes)
        => CountQuartetRateBps(outcomes, o => o.FwdPass, conditionalOnForward: false);

    /// <summary>Unconditional inverse accuracy rate (<c>invPass</c>) in <c>[0, 10000]</c> bps.</summary>
    public static long RawInverseBps(IReadOnlyList<QuartetOutcome>? outcomes)
        => CountQuartetRateBps(outcomes, o => o.InvPass, conditionalOnForward: false);

    /// <summary>Grounded bidirectional consistency rate (<c>fwdPass &amp;&amp; invPass</c> over N) in <c>[0, 10000]</c> bps.</summary>
    public static long GroundedBidirectionalBps(IReadOnlyList<QuartetOutcome>? outcomes)
        => CountQuartetRateBps(outcomes, o => o.FwdPass && o.InvPass, conditionalOnForward: false);

    /// <summary>Conditional bidirectional rate (<c>invPass</c> given <c>fwdPass</c>) in <c>[0, 10000]</c> bps.</summary>
    public static long CondBidirectionalBps(IReadOnlyList<QuartetOutcome>? outcomes)
        => CountQuartetRateBps(outcomes, o => o.InvPass, conditionalOnForward: true);

    /// <summary>Grounded counterfactual sensitivity (<c>fwdPass &amp;&amp; cfPass</c> over N) in <c>[0, 10000]</c> bps.</summary>
    public static long GroundedFlipSensitivityBps(IReadOnlyList<QuartetOutcome>? outcomes)
        => CountQuartetRateBps(outcomes, o => o.FwdPass && o.CfPass, conditionalOnForward: false);

    /// <summary>Conditional True Flip-Rate (<c>cfPass</c> given <c>fwdPass</c>) in <c>[0, 10000]</c> bps.</summary>
    public static long CondFlipSensitivityBps(IReadOnlyList<QuartetOutcome>? outcomes)
        => CountQuartetRateBps(outcomes, o => o.CfPass, conditionalOnForward: true);

    /// <summary>Grounded invariance stability (<c>fwdPass &amp;&amp; isoPass</c> over N) in <c>[0, 10000]</c> bps.</summary>
    public static long GroundedInvarianceBps(IReadOnlyList<QuartetOutcome>? outcomes)
        => CountQuartetRateBps(outcomes, o => o.FwdPass && o.IsoPass, conditionalOnForward: false);

    /// <summary>Conditional invariance stability (<c>isoPass</c> given <c>fwdPass</c>) in <c>[0, 10000]</c> bps.</summary>
    public static long CondInvarianceBps(IReadOnlyList<QuartetOutcome>? outcomes)
        => CountQuartetRateBps(outcomes, o => o.IsoPass, conditionalOnForward: true);

    /// <summary>Conditional False-Flip rate (<c>!isoPass</c> given <c>fwdPass</c>) in <c>[0, 10000]</c> bps.</summary>
    public static long CondFalseFlipRateBps(IReadOnlyList<QuartetOutcome>? outcomes)
        => CountQuartetRateBps(outcomes, o => !o.IsoPass, conditionalOnForward: true);

    private static long CountQuartetRateBps(
        IReadOnlyList<QuartetOutcome>? outcomes,
        Func<QuartetOutcome, bool> predicate,
        bool conditionalOnForward)
    {
        if (outcomes is null || outcomes.Count == 0)
        {
            return 0L;
        }

        var denom = 0;
        var hits = 0;
        for (var i = 0; i < outcomes.Count; i++)
        {
            var o = outcomes[i];
            if (conditionalOnForward && !o.FwdPass)
            {
                continue;
            }

            denom++;
            if (predicate(o))
            {
                hits++;
            }
        }

        return denom == 0 ? 0L : FixedPointStats.RoundDivToEven(10_000L * hits, denom);
    }

    /// <summary>Official live leaderboard eligibility predicate: only complete non-historical runs qualify.</summary>
    public static bool IsOfficialLive(SuiteRecord record) => !record.IsHistoricalImport && record.IsComplete;

    /// <summary>Filters suite records down to official live comparable records.</summary>
    public static IReadOnlyList<SuiteRecord> FilterOfficialLive(IReadOnlyList<SuiteRecord>? records)
    {
        if (records is null || records.Count == 0)
        {
            return Array.Empty<SuiteRecord>();
        }

        return records.Where(IsOfficialLive).ToList();
    }
}
