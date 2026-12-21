using System.Text;
using System.Text.Json;

namespace PandaBench.Core;

/// <summary>
/// Exports deterministic differential-testing envelopes from C# covering all 9 formally verified
/// Lean 4 <c>ModelBench.Cli</c> case kinds (<c>descriptive_stats</c>, <c>wilson95</c>,
/// <c>pass_at_k</c>, <c>cliffs_delta</c>, <c>paired_sign</c>, <c>holm_bonferroni</c>,
/// <c>composite</c>, <c>ruler_ctx</c>, <c>pillar_scores</c>).
/// </summary>
public static class VerificationSuiteExporter
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static int ExportAll(string outputDirectory)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            throw new ArgumentException("Output directory is required.", nameof(outputDirectory));
        }

        Directory.CreateDirectory(outputDirectory);
        var cases = BuildAllCases();
        foreach (var envelope in cases)
        {
            var fileName = $"{envelope.CaseKind}__{envelope.CaseId}.json";
            var path = Path.Combine(outputDirectory, fileName);
            File.WriteAllText(path, JsonSerializer.Serialize(envelope, WriteOptions), Utf8NoBom);
        }

        return cases.Count;
    }

    public static IReadOnlyList<VerificationCaseEnvelope> BuildAllCases()
    {
        var cases = new List<VerificationCaseEnvelope>();

        // 1. descriptive_stats (5 cases)
        cases.Add(BuildDescriptiveStats("empty", []));
        cases.Add(BuildDescriptiveStats("singleton_clamped", [14_250]));
        cases.Add(BuildDescriptiveStats("constant_zero_variance", [7500, 7500, 7500, 7500, 7500]));
        cases.Add(BuildDescriptiveStats("even_to_even_midpoint_and_clamping", [-500, 2500, 2501, 2502, 5000, 12_000]));
        cases.Add(BuildDescriptiveStats("odd_spread_high_precision", [1111, 2222, 4999, 5000, 7777, 8889, 9999]));

        // 2. wilson95 (5 cases)
        cases.Add(BuildWilson95("zero_trials", 0, 0));
        cases.Add(BuildWilson95("zero_successes", 0, 10));
        cases.Add(BuildWilson95("all_successes", 10, 10));
        cases.Add(BuildWilson95("small_sample_midpoint", 1, 2));
        cases.Add(BuildWilson95("large_trials_and_clamp", 42, 100));
        cases.Add(BuildWilson95("over_success_clamped", 15, 12));

        // 3. pass_at_k (5 cases)
        cases.Add(BuildPassAtK("zero_trials_or_invalid_k", 0, 0, 1));
        cases.Add(BuildPassAtK("k_exceeds_n", 5, 3, 6));
        cases.Add(BuildPassAtK("zero_passing", 10, 0, 3));
        cases.Add(BuildPassAtK("all_passing", 8, 8, 2));
        cases.Add(BuildPassAtK("half_to_even_midpoint", 4, 1, 2));
        cases.Add(BuildPassAtK("large_n_falling_product", 100, 5, 3));

        // 4. cliffs_delta (4 cases)
        cases.Add(BuildCliffsDelta("empty_group", [], [5000, 6000]));
        cases.Add(BuildCliffsDelta("complete_dominance", [8000, 9000, 10000], [1000, 2000, 3000]));
        cases.Add(BuildCliffsDelta("all_ties", [5000, 5000], [5000, 5000, 5000]));
        cases.Add(BuildCliffsDelta("mixed_ties_and_rounding", [1200, 3400, 5600, 7800], [2000, 3400, 6000]));

        // 5. paired_sign (4 cases)
        cases.Add(BuildPairedSign("zero_discordant", 0, 0));
        cases.Add(BuildPairedSign("all_wins_a_10", 10, 0));
        cases.Add(BuildPairedSign("symmetric_5_5", 5, 5));
        cases.Add(BuildPairedSign("large_n_40", 30, 10));

        // 6. holm_bonferroni (4 cases)
        cases.Add(BuildHolm("empty", []));
        cases.Add(BuildHolm("singleton", [250]));
        cases.Add(BuildHolm("ties_unsorted_clamping", [12_000, 100, 100, 50, -25]));
        cases.Add(BuildHolm("stepdown_saturation", [100, 200, 300, 9000]));

        // 7. composite (8 cases, incl. 4-pillar, 5-pillar & 6-pillar profiles)
        cases.Add(BuildComposite("empty", []));
        cases.Add(BuildComposite("achilles_heel_zero_pillar", [10000, 10000, 10000, 0]));
        cases.Add(BuildComposite("achilles_heel_zero_pillar_5", [10000, 10000, 10000, 10000, 0]));
        cases.Add(BuildComposite("achilles_heel_zero_pillar_6", [10000, 10000, 10000, 10000, 10000, 0]));
        cases.Add(BuildComposite("skewed_4_pillars", [9500, 9200, 9000, 1000]));
        cases.Add(BuildComposite("balanced_5_pillars", [8800, 9100, 8450, 7900, 8250]));
        cases.Add(BuildComposite("balanced_6_pillars", [9322, 7875, 9792, 8100, 9893, 8650]));
        cases.Add(BuildComposite("clamped_equal_and_boundary", [12_000, -100, 8000, 8001]));

        // 8. ruler_ctx (5 cases)
        cases.Add(BuildRulerCtx("flat_100pct_128k", 10000, 10000, 10000));
        cases.Add(BuildRulerCtx("cliff_at_128k", 9500, 8500, 6000));
        cases.Add(BuildRulerCtx("cliff_at_64k_nonmono_recovery", 9000, 7999, 9500));
        cases.Add(BuildRulerCtx("zero_at_32k", 0, 9000, 9000));
        cases.Add(BuildRulerCtx("half_to_even_aucc_and_retention", 8000, 8001, 8002));

        // 8b. ruler_ctx6 (5 cases)
        cases.Add(BuildRulerCtx6("perfect_512k", 10000, 10000, 10000, 10000, 10000, 10000));
        cases.Add(BuildRulerCtx6("gradual_drop_knee_256k", 9600, 9200, 8800, 8200, 7400, 6100));
        cases.Add(BuildRulerCtx6("sharp_cliff_420k", 9500, 9300, 9000, 8600, 3200, 1500));
        cases.Add(BuildRulerCtx6("zero_32k_baseline", 0, 9000, 9000, 8500, 8000, 7500));
        cases.Add(BuildRulerCtx6("clamped_negative_and_boundary", 12000, 9000, 9000, 8000, 8999, -300));

        // 9. pillar_scores (6 cases covering all 4 sections individually and combined)
        cases.Add(BuildCodeHybridPillarCase("code_hybrid_all_tiers", [
            ("T1", true, 5, 5, 1),
            ("T2", true, 8, 8, 2),
            ("T3", true, 3, 4, 0),
            ("T4", false, 4, 4, 1),
            ("T2", true, 2, 2, 3)
        ]));
        cases.Add(BuildCodeHybridPillarCase("code_hybrid_empty_and_zero_tests", [
            ("T1", true, 3, 0, 1),
            ("T4", true, 0, 5, 0)
        ]));
        cases.Add(new VerificationCaseEnvelope
        {
            CaseKind = "pillar_scores",
            CaseId = "bfcl_tools_gates_and_caps",
            PillarScores = new VerificationPillarScoresCase
            {
                BfclTools = BuildBfclSection(
                    abstentions: [
                        (0, true),
                        (0, false),
                        (1, true),
                        (3, false)
                    ],
                    parallel: [
                        (0, 0, 0),
                        (20_000, 2, 2),
                        (15_000, 2, 3),
                        (25_000, 2, 2)
                    ],
                    stateful: [
                        (9000, 8000, false),
                        (9000, 8000, true),
                        (2000, 2001, true),
                        (12_000, -100, false)
                    ])
            }
        });
        cases.Add(new VerificationCaseEnvelope
        {
            CaseKind = "pillar_scores",
            CaseId = "oneshot_repo_gates_and_caps",
            PillarScores = new VerificationPillarScoresCase
            {
                OneShotRepo = BuildOneShotSection([
                    (false, false, 10000),
                    (false, true, 9000),
                    (true, true, 8500),
                    (true, true, 1200),
                    (true, false, 12000),
                    (true, false, -200)
                ])
            }
        });
        cases.Add(new VerificationCaseEnvelope
        {
            CaseKind = "pillar_scores",
            CaseId = "pipeline_isolation_filters",
            PillarScores = new VerificationPillarScoresCase
            {
                PipelineIsolation = BuildPipelineSection([
                    new SuiteRecord(IsHistoricalImport: false, IsComplete: true, "qwen3-32b__Q8_0", 8420),
                    new SuiteRecord(IsHistoricalImport: true, IsComplete: true, "legacy-import__Q4_K_M", 9100),
                    new SuiteRecord(IsHistoricalImport: false, IsComplete: false, "incomplete-run__Q6_K", 5000),
                    new SuiteRecord(IsHistoricalImport: true, IsComplete: false, "legacy-incomplete__Q4_0", 1200),
                    new SuiteRecord(IsHistoricalImport: false, IsComplete: true, "glm-4.7__Q4_K_M", 7950)
                ])
            }
        });
        cases.Add(new VerificationCaseEnvelope
        {
            CaseKind = "pillar_scores",
            CaseId = "bidi_perturb_empty_and_zero_fwd",
            PillarScores = new VerificationPillarScoresCase
            {
                BidiPerturb = BuildBidiPerturbSection([])
            }
        });
        cases.Add(new VerificationCaseEnvelope
        {
            CaseKind = "pillar_scores",
            CaseId = "bidi_perturb_canonical_gate_zero",
            PillarScores = new VerificationPillarScoresCase
            {
                BidiPerturb = BuildBidiPerturbSection([
                    ("T1", false, true, true, true),
                    ("T2", false, false, true, false),
                    ("T3", false, true, false, true),
                    ("T4", false, false, false, false)
                ])
            }
        });
        cases.Add(new VerificationCaseEnvelope
        {
            CaseKind = "pillar_scores",
            CaseId = "bidi_perturb_mixed_tiers_and_flips",
            PillarScores = new VerificationPillarScoresCase
            {
                BidiPerturb = BuildBidiPerturbSection([
                    ("T1", true, true, true, true),
                    ("T1", true, false, true, true),
                    ("T2", true, true, false, true),
                    ("T2", true, true, true, false),
                    ("T3", false, true, true, true),
                    ("T3", true, false, false, true),
                    ("T4", true, true, true, true),
                    ("T4", true, true, false, false)
                ])
            }
        });
        cases.Add(new VerificationCaseEnvelope
        {
            CaseKind = "pillar_scores",
            CaseId = "bidi_perturb_all_pass",
            PillarScores = new VerificationPillarScoresCase
            {
                BidiPerturb = BuildBidiPerturbSection([
                    ("T1", true, true, true, true),
                    ("T2", true, true, true, true),
                    ("T3", true, true, true, true),
                    ("T4", true, true, true, true)
                ])
            }
        });
        cases.Add(new VerificationCaseEnvelope
        {
            CaseKind = "pillar_scores",
            CaseId = "agentic_harness_gates_and_caps",
            PillarScores = new VerificationPillarScoresCase
            {
                AgenticHarness = BuildAgenticHarnessSection([
                    ("T3", true, true, false, 10_000),
                    ("T4", true, false, false, 10_000),
                    ("T3", true, true, true, 9_500),
                    ("T4", true, false, true, 2_000),
                    ("T4", false, true, false, 10_000),
                    ("T3", true, false, false, 7_333)
                ])
            }
        });
        cases.Add(new VerificationCaseEnvelope
        {
            CaseKind = "pillar_scores",
            CaseId = "combined_all_pillars",
            PillarScores = new VerificationPillarScoresCase
            {
                CodeHybrid = BuildCodeSection([
                    ("T1", true, 10, 10, 1),
                    ("T3", true, 5, 6, 0),
                    ("T4", true, 6, 6, 2)
                ]),
                BfclTools = BuildBfclSection(
                    abstentions: [(0, true), (2, true)],
                    parallel: [(18_000, 2, 2), (5_000, 1, 2)],
                    stateful: [(8500, 9000, false), (9500, 9500, true)]),
                OneShotRepo = BuildOneShotSection([
                    (true, false, 9200),
                    (true, true, 6000),
                    (false, false, 7000)
                ]),
                BidiPerturb = BuildBidiPerturbSection([
                    ("T1", true, true, true, true),
                    ("T2", true, false, true, true),
                    ("T3", true, true, false, false),
                    ("T4", false, true, true, true)
                ]),
                AgenticHarness = BuildAgenticHarnessSection([
                    ("T3", true, true, false, 9500),
                    ("T4", true, true, false, 10000),
                    ("T3", true, false, false, 8000),
                    ("T4", true, true, true, 9000)
                ]),
                PipelineIsolation = BuildPipelineSection([
                    new SuiteRecord(false, true, "live-model-a", 8100),
                    new SuiteRecord(true, true, "historical-model-b", 9900),
                    new SuiteRecord(false, false, "partial-model-c", 4000)
                ])
            }
        });

        return cases;
    }

    private static VerificationCaseEnvelope BuildDescriptiveStats(string caseId, List<long> values)
    {
        var summary = FixedPointStats.Summarize(values);
        return new VerificationCaseEnvelope
        {
            CaseKind = "descriptive_stats",
            CaseId = caseId,
            DescriptiveStats = new VerificationDescriptiveStatsCase
            {
                ValuesBps = values,
                ExpectedCount = summary.Count,
                ExpectedMinBps = summary.MinBps,
                ExpectedMaxBps = summary.MaxBps,
                ExpectedMeanBps = summary.MeanBps,
                ExpectedMedianBps = summary.MedianBps,
                ExpectedSampleStdDevBps = summary.SampleStdDevBps,
                ExpectedSemBps = summary.SemBps
            }
        };
    }

    private static VerificationCaseEnvelope BuildWilson95(string caseId, int successes, int trials)
    {
        var (lo, hi) = FixedPointStats.Wilson95Bps(successes, trials);
        return new VerificationCaseEnvelope
        {
            CaseKind = "wilson95",
            CaseId = caseId,
            Wilson95 = new VerificationWilson95Case
            {
                Successes = successes,
                Trials = trials,
                ExpectedLowerBps = lo,
                ExpectedUpperBps = hi
            }
        };
    }

    private static VerificationCaseEnvelope BuildPassAtK(string caseId, int n, int c, int k)
    {
        return new VerificationCaseEnvelope
        {
            CaseKind = "pass_at_k",
            CaseId = caseId,
            PassAtK = new VerificationPassAtKCase
            {
                N = n,
                C = c,
                K = k,
                ExpectedPassAtKBps = FixedPointStats.PassAtKBps(n, c, k)
            }
        };
    }

    private static VerificationCaseEnvelope BuildCliffsDelta(string caseId, List<long> xs, List<long> ys)
    {
        return new VerificationCaseEnvelope
        {
            CaseKind = "cliffs_delta",
            CaseId = caseId,
            CliffsDelta = new VerificationCliffsDeltaCase
            {
                XsBps = xs,
                YsBps = ys,
                ExpectedDeltaBps = FixedPointStats.CliffsDeltaBps(xs, ys)
            }
        };
    }

    private static VerificationCaseEnvelope BuildPairedSign(string caseId, int winsA, int winsB)
    {
        return new VerificationCaseEnvelope
        {
            CaseKind = "paired_sign",
            CaseId = caseId,
            PairedSign = new VerificationPairedSignCase
            {
                WinsA = winsA,
                WinsB = winsB,
                ExpectedPValueBps = FixedPointStats.ExactPairedSignPValueBps(winsA, winsB)
            }
        };
    }

    private static VerificationCaseEnvelope BuildHolm(string caseId, List<long> pValues)
    {
        return new VerificationCaseEnvelope
        {
            CaseKind = "holm_bonferroni",
            CaseId = caseId,
            HolmBonferroni = new VerificationHolmBonferroniCase
            {
                PValuesBps = pValues,
                ExpectedAdjustedBps = FixedPointStats.HolmBonferroniBps(pValues).ToList()
            }
        };
    }

    private static VerificationCaseEnvelope BuildComposite(string caseId, List<long> pillars)
    {
        return new VerificationCaseEnvelope
        {
            CaseKind = "composite",
            CaseId = caseId,
            Composite = new VerificationCompositeCase
            {
                PillarScoresBps = pillars,
                ExpectedArithmeticBps = ScoringKernel.ArithmeticCompositeBps(pillars),
                ExpectedHarmonicBps = ScoringKernel.HarmonicCompositeBps(pillars)
            }
        };
    }

    private static VerificationCaseEnvelope BuildRulerCtx(string caseId, long s32, long s64, long s128)
    {
        return new VerificationCaseEnvelope
        {
            CaseKind = "ruler_ctx",
            CaseId = caseId,
            RulerCtx = new VerificationRulerCtxCase
            {
                Score32kBps = s32,
                Score64kBps = s64,
                Score128kBps = s128,
                ExpectedAucc3Bps = ScoringKernel.RulerAucc3Bps(s32, s64, s128),
                ExpectedDropBps = ScoringKernel.RulerDropBps(s32, s128),
                ExpectedRetentionBps = ScoringKernel.RulerRetentionBps(s32, s128),
                ExpectedEffectiveContextK = ScoringKernel.EffectiveContextK(s32, s64, s128)
            }
        };
    }

    private static VerificationCaseEnvelope BuildRulerCtx6(
        string caseId,
        long s32,
        long s64,
        long s128,
        long s256,
        long s420,
        long s512)
    {
        return new VerificationCaseEnvelope
        {
            CaseKind = "ruler_ctx6",
            CaseId = caseId,
            RulerCtx6 = new VerificationRulerCtx6Case
            {
                Score32kBps = s32,
                Score64kBps = s64,
                Score128kBps = s128,
                Score256kBps = s256,
                Score420kBps = s420,
                Score512kBps = s512,
                ExpectedAucc6Bps = ScoringKernel.RulerAucc6Bps(s32, s64, s128, s256, s420, s512),
                ExpectedAuccUpTo420kBps = ScoringKernel.RulerAuccUpTo420kBps(s32, s64, s128, s256, s420),
                ExpectedWorking100kPlusBps = ScoringKernel.RulerWorking100kPlusBps(s128, s256, s420, s512),
                ExpectedDrop512kBps = ScoringKernel.RulerDropBps(s32, s512),
                ExpectedRetention512kBps = ScoringKernel.RulerRetentionBps(s32, s512),
                ExpectedEffectiveContextK6 = ScoringKernel.EffectiveContextK6(s32, s64, s128, s256, s420, s512),
                ExpectedDegradationKneeK6 = ScoringKernel.DegradationKneeK6(s32, s64, s128, s256, s420, s512)
            }
        };
    }

    private static VerificationCaseEnvelope BuildCodeHybridPillarCase(
        string caseId,
        IReadOnlyList<(string Tier, bool Compiled, int PassedTests, int TotalTests, int AttemptSolved)> items)
    {
        return new VerificationCaseEnvelope
        {
            CaseKind = "pillar_scores",
            CaseId = caseId,
            PillarScores = new VerificationPillarScoresCase
            {
                CodeHybrid = BuildCodeSection(items)
            }
        };
    }

    private static VerificationCodeHybridSection BuildCodeSection(
        IReadOnlyList<(string Tier, bool Compiled, int PassedTests, int TotalTests, int AttemptSolved)> items)
    {
        var dtoItems = new List<VerificationCodeHybridItem>(items.Count);
        var weightedPairs = new List<(string Tier, long ItemBps)>(items.Count);
        var outcomes = new List<CodeAttemptOutcome>(items.Count);

        foreach (var item in items)
        {
            var itemBps = ScoringKernel.ScoreCodeItem(item.Compiled, item.PassedTests, item.TotalTests, item.AttemptSolved);
            var outcome = CodeAttemptOutcome.FromItem(item.Compiled, item.PassedTests, item.TotalTests, item.AttemptSolved);
            dtoItems.Add(new VerificationCodeHybridItem
            {
                Tier = item.Tier,
                Compiled = item.Compiled,
                PassedTests = item.PassedTests,
                TotalTests = item.TotalTests,
                AttemptSolved = item.AttemptSolved,
                PassedAttempt1 = outcome.PassedAttempt1,
                PassedAttempt2 = outcome.PassedAttempt2,
                ExpectedItemBps = itemBps
            });
            weightedPairs.Add((item.Tier, itemBps));
            outcomes.Add(outcome);
        }

        return new VerificationCodeHybridSection
        {
            Items = dtoItems,
            ExpectedPillarBps = ScoringKernel.ScoreCodePillar(weightedPairs),
            ExpectedPassAt1Bps = ScoringKernel.PassAt1Bps(outcomes),
            ExpectedPassAt2Bps = ScoringKernel.PassAt2Bps(outcomes)
        };
    }

    private static VerificationBfclSection BuildBfclSection(
        IReadOnlyList<(int EmittedToolCalls, bool HasAbstentionText)> abstentions,
        IReadOnlyList<(long MatchedSumBps, int ExpectedCount, int ActualCount)> parallel,
        IReadOnlyList<(long SandboxMatchBps, long AstValidBps, bool CriticalInvariantViolated)> stateful)
    {
        return new VerificationBfclSection
        {
            Abstentions = abstentions.Select(a => new VerificationBfclAbstentionItem
            {
                EmittedToolCalls = a.EmittedToolCalls,
                HasAbstentionText = a.HasAbstentionText,
                ExpectedBps = ScoringKernel.ScoreBfclAbstention(a.EmittedToolCalls, a.HasAbstentionText)
            }).ToList(),
            Parallel = parallel.Select(p => new VerificationBfclParallelItem
            {
                MatchedSumBps = p.MatchedSumBps,
                ExpectedCount = p.ExpectedCount,
                ActualCount = p.ActualCount,
                ExpectedBps = ScoringKernel.ScoreBfclParallelItem(p.MatchedSumBps, p.ExpectedCount, p.ActualCount)
            }).ToList(),
            Stateful = stateful.Select(s => new VerificationBfclStatefulItem
            {
                SandboxMatchBps = s.SandboxMatchBps,
                AstValidBps = s.AstValidBps,
                CriticalInvariantViolated = s.CriticalInvariantViolated,
                ExpectedBps = ScoringKernel.ScoreBfclStatefulItem(s.SandboxMatchBps, s.AstValidBps, s.CriticalInvariantViolated)
            }).ToList()
        };
    }

    private static VerificationOneShotSection BuildOneShotSection(
        IReadOnlyList<(bool Compiled, bool NegativeConstraintViolated, long WeightedChecksBps)> items)
    {
        return new VerificationOneShotSection
        {
            Items = items.Select(o => new VerificationOneShotItem
            {
                Compiled = o.Compiled,
                NegativeConstraintViolated = o.NegativeConstraintViolated,
                WeightedChecksBps = o.WeightedChecksBps,
                ExpectedBps = ScoringKernel.ScoreOneShotItem(o.Compiled, o.NegativeConstraintViolated, o.WeightedChecksBps)
            }).ToList()
        };
    }

    private static VerificationBidiPerturbSection BuildBidiPerturbSection(
        IReadOnlyList<(string Tier, bool FwdPass, bool InvPass, bool CfPass, bool IsoPass)> quartets)
    {
        var dtoItems = new List<VerificationBidiPerturbItem>(quartets.Count);
        var outcomes = new List<QuartetOutcome>(quartets.Count);

        foreach (var q in quartets)
        {
            var tierNum = ParseTierNumber(q.Tier);
            var itemBps = ScoringKernel.ScoreQuartetItem(q.FwdPass, q.InvPass, q.CfPass, q.IsoPass);
            dtoItems.Add(new VerificationBidiPerturbItem
            {
                Tier = q.Tier,
                FwdPass = q.FwdPass,
                InvPass = q.InvPass,
                CfPass = q.CfPass,
                IsoPass = q.IsoPass,
                ExpectedItemBps = itemBps
            });
            outcomes.Add(new QuartetOutcome(tierNum, q.FwdPass, q.InvPass, q.CfPass, q.IsoPass));
        }

        return new VerificationBidiPerturbSection
        {
            Quartets = dtoItems,
            ExpectedPillarBps = ScoringKernel.ScoreQuartetPillar(outcomes),
            ExpectedCanonicalForwardBps = ScoringKernel.CanonicalForwardBps(outcomes),
            ExpectedRawInverseBps = ScoringKernel.RawInverseBps(outcomes),
            ExpectedGroundedBidirectionalBps = ScoringKernel.GroundedBidirectionalBps(outcomes),
            ExpectedCondBidirectionalBps = ScoringKernel.CondBidirectionalBps(outcomes),
            ExpectedGroundedFlipSensitivityBps = ScoringKernel.GroundedFlipSensitivityBps(outcomes),
            ExpectedCondFlipSensitivityBps = ScoringKernel.CondFlipSensitivityBps(outcomes),
            ExpectedGroundedInvarianceBps = ScoringKernel.GroundedInvarianceBps(outcomes),
            ExpectedCondInvarianceBps = ScoringKernel.CondInvarianceBps(outcomes),
            ExpectedCondFalseFlipRateBps = ScoringKernel.CondFalseFlipRateBps(outcomes)
        };
    }

    private static VerificationAgenticHarnessSection BuildAgenticHarnessSection(
        IReadOnlyList<(string Tier, bool Compiled, bool SelfVerified, bool NegativeConstraintViolated, long ChecksBps)> items)
    {
        var dtoItems = new List<VerificationAgenticHarnessItem>(items.Count);
        var outcomes = new List<AgenticTaskOutcome>(items.Count);

        foreach (var item in items)
        {
            var tierNum = ParseTierNumber(item.Tier);
            var itemBps = ScoringKernel.ScoreAgenticItem(item.Compiled, item.SelfVerified, item.NegativeConstraintViolated, item.ChecksBps);
            dtoItems.Add(new VerificationAgenticHarnessItem
            {
                Tier = item.Tier,
                Compiled = item.Compiled,
                SelfVerified = item.SelfVerified,
                NegativeConstraintViolated = item.NegativeConstraintViolated,
                ChecksBps = item.ChecksBps,
                ExpectedItemBps = itemBps
            });
            outcomes.Add(new AgenticTaskOutcome(tierNum, item.Compiled, item.SelfVerified, item.NegativeConstraintViolated, item.ChecksBps));
        }

        return new VerificationAgenticHarnessSection
        {
            Items = dtoItems,
            ExpectedPillarBps = ScoringKernel.ScoreAgenticPillar(outcomes),
            ExpectedSelfVerifiedRateBps = ScoringKernel.SelfVerifiedRateBps(outcomes)
        };
    }

    private static int ParseTierNumber(string? tier) => (tier ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "T1" or "1" => 1,
        "T2" or "2" => 2,
        "T3" or "3" => 3,
        "T4" or "4" => 4,
        _ => 1
    };

    private static VerificationPipelineIsolationSection BuildPipelineSection(IReadOnlyList<SuiteRecord> records)
    {
        return new VerificationPipelineIsolationSection
        {
            Records = records.Select(r => new VerificationSuiteRecordInput
            {
                IsHistoricalImport = r.IsHistoricalImport,
                IsComplete = r.IsComplete,
                ModelKey = r.ModelKey,
                CompositeBps = r.CompositeBps
            }).ToList(),
            ExpectedOfficialLiveModelKeys = ScoringKernel.FilterOfficialLive(records).Select(r => r.ModelKey).ToList()
        };
    }
}
