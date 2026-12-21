using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using PandaBench.Core;

namespace PandaBench.Cli;

internal static class DemoArchiveSeeder
{
    internal sealed record SeededArchiveSummary(
        string DataRoot,
        string ArchiveRoot,
        string RunsRoot,
        string HtmlPath,
        string CsvPath,
        IReadOnlyList<BenchmarkRunResult> Runs);

    private sealed record SeedRunSpec(
        string ModelId,
        string Backend,
        string KvMode,
        string FlashAttention,
        int ModelTrainContext,
        bool? RopeScaling,
        double? RopeScaleFactor,
        int ServerContext,
        string ReasoningLevel,
        long TargetCodeBps,
        long[] RulerTierTargetBps,
        long TargetBfclBps,
        long TargetOneShotBps,
        int TargetThinkTokPerItem,
        double MeanGenTps,
        double MeanPrefillTps,
        bool IncludeTruncatedInThinking = false,
        int TimeOffsetHours = 0);

    public static void ValidateSafeDataRoot(string dataRoot, BenchmarkPathSet paths)
    {
        if (string.IsNullOrWhiteSpace(dataRoot))
        {
            throw new CliUsageException("Option '--data-root' is required for 'seed-demo-archive'.");
        }

        var fullTarget = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot));
        var fullAsset = Path.TrimEndingDirectorySeparator(Path.GetFullPath(paths.AssetRoot));
        var tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));

        if (IsSameOrDescendant(fullTarget, fullAsset))
        {
            throw new CliUsageException(
                $"SAFETY GUARD: Refusing to seed demo archive inside or equal to repository/asset root '{fullAsset}'. Specify an external directory (e.g. '%TEMP%\\pandabench-demo').");
        }

        // Also block any ancestor directory containing PandaBench.slnx or .git around AssetRoot.
        var assetWalk = new DirectoryInfo(fullAsset);
        while (assetWalk is not null)
        {
            var hasGit = Directory.Exists(Path.Combine(assetWalk.FullName, ".git")) || File.Exists(Path.Combine(assetWalk.FullName, ".git"));
            var hasSln = File.Exists(Path.Combine(assetWalk.FullName, "PandaBench.slnx"));
            if ((hasGit || hasSln) && IsSameOrDescendant(fullTarget, assetWalk.FullName))
            {
                throw new CliUsageException(
                    $"SAFETY GUARD: Refusing to seed demo archive inside repository root '{assetWalk.FullName}'. Specify an external directory outside the repository.");
            }

            if (hasGit || hasSln)
            {
                break;
            }

            assetWalk = assetWalk.Parent;
        }

        var inTempTree = IsSameOrDescendant(fullTarget, tempRoot);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var fullUserProfile = string.IsNullOrWhiteSpace(userProfile)
            ? string.Empty
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(userProfile));
        var dir = new DirectoryInfo(fullTarget);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "PandaBench.slnx"))
                || BenchmarkPathResolver.IsAssetRoot(dir.FullName))
            {
                throw new CliUsageException(
                    $"SAFETY GUARD: Refusing to seed demo archive under repository directory '{dir.FullName}'. Use an isolated directory outside the repository.");
            }

            var hasGit = Directory.Exists(Path.Combine(dir.FullName, ".git")) || File.Exists(Path.Combine(dir.FullName, ".git"));
            if (hasGit)
            {
                // On Windows, a user-level dotfiles repo such as %USERPROFILE%\.git sits above %TEMP% and .gemini;
                // ignore .git on the user profile root (or strictly above %TEMP%) when targeting outside %USERPROFILE%\Desktop/repo,
                // while still rejecting any git repository anywhere else.
                var normalizedDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir.FullName));
                var isUserProfileDotfiles = !string.IsNullOrEmpty(fullUserProfile)
                    && string.Equals(normalizedDir, fullUserProfile, StringComparison.OrdinalIgnoreCase);
                var strictlyAboveTemp = inTempTree
                    && IsSameOrDescendant(tempRoot, dir.FullName)
                    && !IsSameOrDescendant(dir.FullName, tempRoot);
                if (!strictlyAboveTemp && !isUserProfileDotfiles)
                {
                    throw new CliUsageException(
                        $"SAFETY GUARD: Refusing to seed demo archive under repository directory '{dir.FullName}'. Use an isolated directory outside the repository.");
                }
            }

            dir = dir.Parent;
        }
    }

    public static SeededArchiveSummary Seed(string dataRoot, BenchmarkPathSet resolvedAssetPaths)
    {
        ValidateSafeDataRoot(dataRoot, resolvedAssetPaths);

        var validation = SuiteManifestLoader.LoadAndValidate(resolvedAssetPaths.AssetRoot);
        if (!validation.IsValid || validation.LoadedSuite is null)
        {
            throw new InvalidOperationException(
                $"Cannot seed demo archive because suite manifest validation failed: {string.Join(" | ", validation.Errors)}");
        }

        var suite = validation.LoadedSuite;
        var fullDataRoot = Path.GetFullPath(dataRoot);
        var archiveRoot = Path.Combine(fullDataRoot, BenchmarkDefaults.DefaultArchiveFolderName);
        var runsRoot = Path.Combine(fullDataRoot, "Runs");
        Directory.CreateDirectory(archiveRoot);
        Directory.CreateDirectory(runsRoot);

        var specs = BuildDemoSpecs();
        var baseTime = new DateTimeOffset(2026, 12, 13, 8, 0, 0, TimeSpan.Zero);
        var createdRuns = new List<BenchmarkRunResult>(specs.Count);

        foreach (var spec in specs)
        {
            var run = BuildSeededRun(suite, spec, baseTime.AddHours(spec.TimeOffsetHours), runsRoot);
            ReportWriter.WriteRunArtifacts(run, run.RunDirectory);
            ArchiveStore.Save(run, archiveRoot);
            createdRuns.Add(run);
        }

        var allRecords = ArchiveStore.LoadFromDirectory(archiveRoot);
        var (htmlPath, csvPath) = ComparisonHtmlWriter.WriteReports(allRecords, archiveRoot, ComparisonGroupBy.Auto);

        return new SeededArchiveSummary(fullDataRoot, archiveRoot, runsRoot, htmlPath, csvPath, createdRuns);
    }

    private static List<SeedRunSpec> BuildDemoSpecs()
    {
        // Note: Qwen3-235B-A22B-Q4_K_XL has native 262144 with 2x YaRN RopeScaleFactor => 524288 effective ceiling.
        // Progression across 6 reasoning levels:
        //   off (~68%), minimal (~74%), low (~81%), medium (~89.5% Sweet-Spot), high (~90.4% Peak), xhigh (~90.1% + 1 TruncatedInThinking)
        // Plus q4_0 KV sweep run showing RULER degradation knee at 256k/420k.
        return
        [
            new(
                ModelId: "Qwen3-235B-A22B-Q4_K_XL",
                Backend: "vulkan",
                KvMode: "q8_0",
                FlashAttention: "on",
                ModelTrainContext: 262_144,
                RopeScaling: true,
                RopeScaleFactor: 2.0,
                ServerContext: 524_288,
                ReasoningLevel: "off",
                TargetCodeBps: 7_200,
                RulerTierTargetBps: [8_600, 8_100, 7_500, 6_800, 5_900, 5_100],
                TargetBfclBps: 6_700,
                TargetOneShotBps: 6_400,
                TargetThinkTokPerItem: 0,
                MeanGenTps: 31.4,
                MeanPrefillTps: 412.0,
                TimeOffsetHours: 0),

            new(
                ModelId: "Qwen3-235B-A22B-Q4_K_XL",
                Backend: "vulkan",
                KvMode: "q8_0",
                FlashAttention: "on",
                ModelTrainContext: 262_144,
                RopeScaling: true,
                RopeScaleFactor: 2.0,
                ServerContext: 524_288,
                ReasoningLevel: "minimal",
                TargetCodeBps: 7_800,
                RulerTierTargetBps: [9_000, 8_500, 8_000, 7_400, 6_600, 5_800],
                TargetBfclBps: 7_300,
                TargetOneShotBps: 6_900,
                TargetThinkTokPerItem: 180,
                MeanGenTps: 30.8,
                MeanPrefillTps: 410.0,
                TimeOffsetHours: 1),

            new(
                ModelId: "Qwen3-235B-A22B-Q4_K_XL",
                Backend: "vulkan",
                KvMode: "q8_0",
                FlashAttention: "on",
                ModelTrainContext: 262_144,
                RopeScaling: true,
                RopeScaleFactor: 2.0,
                ServerContext: 524_288,
                ReasoningLevel: "low",
                TargetCodeBps: 8_400,
                RulerTierTargetBps: [9_300, 9_000, 8_600, 8_000, 7_300, 6_600],
                TargetBfclBps: 8_100,
                TargetOneShotBps: 7_700,
                TargetThinkTokPerItem: 420,
                MeanGenTps: 30.1,
                MeanPrefillTps: 408.5,
                TimeOffsetHours: 2),

            new(
                ModelId: "Qwen3-235B-A22B-Q4_K_XL",
                Backend: "vulkan",
                KvMode: "q8_0",
                FlashAttention: "on",
                ModelTrainContext: 262_144,
                RopeScaling: true,
                RopeScaleFactor: 2.0,
                ServerContext: 524_288,
                ReasoningLevel: "medium",
                TargetCodeBps: 9_200,
                RulerTierTargetBps: [9_600, 9_400, 9_100, 8_800, 8_400, 8_100],
                TargetBfclBps: 9_000,
                TargetOneShotBps: 8_700,
                TargetThinkTokPerItem: 850,
                MeanGenTps: 29.6,
                MeanPrefillTps: 405.0,
                TimeOffsetHours: 3),

            new(
                ModelId: "Qwen3-235B-A22B-Q4_K_XL",
                Backend: "vulkan",
                KvMode: "q8_0",
                FlashAttention: "on",
                ModelTrainContext: 262_144,
                RopeScaling: true,
                RopeScaleFactor: 2.0,
                ServerContext: 524_288,
                ReasoningLevel: "high",
                TargetCodeBps: 9_350,
                RulerTierTargetBps: [9_700, 9_450, 9_200, 8_900, 8_500, 8_200],
                TargetBfclBps: 9_100,
                TargetOneShotBps: 8_800,
                TargetThinkTokPerItem: 1_900,
                MeanGenTps: 28.9,
                MeanPrefillTps: 402.0,
                TimeOffsetHours: 4),

            new(
                ModelId: "Qwen3-235B-A22B-Q4_K_XL",
                Backend: "vulkan",
                KvMode: "q8_0",
                FlashAttention: "on",
                ModelTrainContext: 262_144,
                RopeScaling: true,
                RopeScaleFactor: 2.0,
                ServerContext: 524_288,
                ReasoningLevel: "xhigh",
                TargetCodeBps: 9_300,
                RulerTierTargetBps: [9_700, 9_400, 9_150, 8_850, 8_450, 8_150],
                TargetBfclBps: 9_150,
                TargetOneShotBps: 8_750,
                TargetThinkTokPerItem: 3_600,
                MeanGenTps: 28.4,
                MeanPrefillTps: 398.0,
                IncludeTruncatedInThinking: true,
                TimeOffsetHours: 5),

            // KV-Cache q4_0 sweep showing RULER degradation knee at 256k/420k
            new(
                ModelId: "Qwen3-235B-A22B-Q4_K_XL",
                Backend: "vulkan",
                KvMode: "q4_0",
                FlashAttention: "on",
                ModelTrainContext: 262_144,
                RopeScaling: true,
                RopeScaleFactor: 2.0,
                ServerContext: 524_288,
                ReasoningLevel: "medium",
                TargetCodeBps: 9_100,
                RulerTierTargetBps: [9_400, 9_000, 8_600, 7_700, 5_600, 3_900],
                TargetBfclBps: 8_900,
                TargetOneShotBps: 8_550,
                TargetThinkTokPerItem: 860,
                MeanGenTps: 32.5,
                MeanPrefillTps: 428.0,
                TimeOffsetHours: 6),

            // Model 2: GPT-OSS-120B-MXFP4 (cuda, f16, n_ctx_train=131072 [128k native], server n_ctx=262144)
            new(
                ModelId: "GPT-OSS-120B-MXFP4",
                Backend: "cuda",
                KvMode: "f16",
                FlashAttention: "on",
                ModelTrainContext: 131_072,
                RopeScaling: null,
                RopeScaleFactor: null,
                ServerContext: 262_144,
                ReasoningLevel: "medium",
                TargetCodeBps: 8_700,
                RulerTierTargetBps: [9_500, 9_100, 8_700, 0, 0, 0],
                TargetBfclBps: 8_600,
                TargetOneShotBps: 8_300,
                TargetThinkTokPerItem: 740,
                MeanGenTps: 68.5,
                MeanPrefillTps: 1_450.0,
                TimeOffsetHours: 7),

            // Model 3: GLM-4.7-9B-1M-Q8_0 (vulkan, q8_0, n_ctx_train=1048576 [1M], server n_ctx=430080 [420k VRAM cap])
            new(
                ModelId: "GLM-4.7-9B-1M-Q8_0",
                Backend: "vulkan",
                KvMode: "q8_0",
                FlashAttention: "on",
                ModelTrainContext: 1_048_576,
                RopeScaling: null,
                RopeScaleFactor: null,
                ServerContext: 430_080,
                ReasoningLevel: "low",
                TargetCodeBps: 7_400,
                RulerTierTargetBps: [9_000, 8_700, 8_300, 7_800, 7_100, 0],
                TargetBfclBps: 7_300,
                TargetOneShotBps: 7_100,
                TargetThinkTokPerItem: 310,
                MeanGenTps: 52.0,
                MeanPrefillTps: 790.0,
                TimeOffsetHours: 8),

            new(
                ModelId: "GLM-4.7-9B-1M-Q8_0",
                Backend: "vulkan",
                KvMode: "q8_0",
                FlashAttention: "on",
                ModelTrainContext: 1_048_576,
                RopeScaling: null,
                RopeScaleFactor: null,
                ServerContext: 430_080,
                ReasoningLevel: "medium",
                TargetCodeBps: 8_100,
                RulerTierTargetBps: [9_300, 9_100, 8_800, 8_400, 8_100, 0],
                TargetBfclBps: 8_000,
                TargetOneShotBps: 7_800,
                TargetThinkTokPerItem: 640,
                MeanGenTps: 50.4,
                MeanPrefillTps: 785.0,
                TimeOffsetHours: 9),

            new(
                ModelId: "GLM-4.7-9B-1M-Q8_0",
                Backend: "vulkan",
                KvMode: "q8_0",
                FlashAttention: "on",
                ModelTrainContext: 1_048_576,
                RopeScaling: null,
                RopeScaleFactor: null,
                ServerContext: 430_080,
                ReasoningLevel: "high",
                TargetCodeBps: 8_200,
                RulerTierTargetBps: [9_350, 9_150, 8_850, 8_450, 8_150, 0],
                TargetBfclBps: 8_050,
                TargetOneShotBps: 7_850,
                TargetThinkTokPerItem: 1_450,
                MeanGenTps: 49.1,
                MeanPrefillTps: 780.0,
                TimeOffsetHours: 10)
        ];
    }

    private static BenchmarkRunResult BuildSeededRun(
        LoadedSuite suite,
        SeedRunSpec spec,
        DateTimeOffset startedAt,
        string runsRoot)
    {
        var signature = $"{spec.ModelId}|{spec.Backend}|{spec.KvMode}|{spec.ReasoningLevel}|{spec.ServerContext}";
        var recordId = DeterministicHex32(signature);
        var id6 = recordId[..6];

        var identity = ModelIdentity.Parse(spec.ModelId);
        var runtime = new ServerRuntimeInfo
        {
            Engine = "llama.cpp",
            EngineVersion = "b5420-demo",
            Backend = spec.Backend,
            BackendSource = "autotuner",
            BackendDetail = spec.Backend == "cuda" ? "RTX PRO 6000 Blackwell" : "AMD Radeon AI Max+ 395",
            Devices = [spec.Backend == "cuda" ? "NVIDIA CUDA GPU0" : "AMD Vulkan0"],
            ModelAlias = spec.ModelId,
            ModelFtype = identity.Quant,
            ContextSize = spec.ServerContext,
            ModelTrainContextSize = spec.ModelTrainContext,
            RopeScaling = spec.RopeScaling,
            RopeScaleFactor = spec.RopeScaleFactor,
            KvTypeK = spec.KvMode,
            KvTypeV = spec.KvMode,
            FlashAttention = spec.FlashAttention,
            ReasoningEffort = spec.ReasoningLevel
        };

        var options = new BenchmarkOptions
        {
            ServerUrl = "http://127.0.0.1:1234",
            Model = spec.ModelId,
            SuiteProfile = SuiteProfileKind.OfficialFull,
            EnabledPillars = PillarId.All,
            ReasoningEffort = spec.ReasoningLevel,
            DisableThinking = string.Equals(spec.ReasoningLevel, "off", StringComparison.Ordinal),
            KvSweepOverride = spec.KvMode,
            RequestedContextSize = spec.ServerContext,
            PresetRuntime = runtime
        };

        var runId = string.Join("_",
            startedAt.ToUniversalTime().ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture),
            TextUtil.SafeFileNamePart(identity.Family),
            TextUtil.SafeFileNamePart(identity.Quant),
            TextUtil.SafeFileNamePart(spec.ReasoningLevel),
            id6);
        var runDir = Path.Combine(runsRoot, runId);
        Directory.CreateDirectory(runDir);

        var (codeSummary, codeDiag) = BuildCodePillar(suite.CodeHybrid, spec);
        var (rulerSummary, rulerDiag) = BuildRulerPillar(suite.RulerCtx, spec, runtime);
        var (bfclSummary, bfclDiag) = BuildBfclPillar(suite.BfclTools, spec);
        var (oneshotSummary, oneshotDiag) = BuildOneShotPillar(suite.OneShotRepo, spec, runDir);
        var (bidiSummary, bidiDiag) = BuildBidiPillar(suite.BidiPerturb, spec);
        var (agenticSummary, agenticDiag) = BuildAgenticPillar(suite.AgenticHarness, spec);

        var pillars = new Dictionary<string, PillarSummaryResult>(StringComparer.OrdinalIgnoreCase)
        {
            [PillarId.CodeHybrid] = codeSummary,
            [PillarId.RulerCtx] = rulerSummary,
            [PillarId.BfclTools] = bfclSummary,
            [PillarId.OneShotRepo] = oneshotSummary,
            [PillarId.BidiPerturb] = bidiSummary,
            [PillarId.AgenticHarness] = agenticSummary
        };

        var compInputs = new List<long>
        {
            codeSummary.ScoreBps,
            rulerSummary.ScoreBps,
            bfclSummary.ScoreBps,
            oneshotSummary.ScoreBps,
            bidiSummary.ScoreBps,
            agenticSummary.ScoreBps
        };

        var compArith = ScoringKernel.ArithmeticCompositeBps(compInputs);
        var compHarm = ScoringKernel.HarmonicCompositeBps(compInputs);
        var totalExecuted = pillars.Values.Sum(p => p.ExecutedItems);
        var totalPassed = pillars.Values.Sum(p => p.PassedItems);
        var (wilsonLo, wilsonHi) = FixedPointStats.Wilson95Bps(totalPassed, totalExecuted);

        var allSorted = new List<PillarItemResult>();
        foreach (var pid in PillarId.All)
        {
            allSorted.AddRange(pillars[pid].Items);
        }

        var totalDurationMs = pillars.Values.Sum(p => p.DurationMs);
        var run = new BenchmarkRunResult
        {
            RecordId = recordId,
            RunId = runId,
            ToolVersion = BenchmarkDefaults.ToolVersion,
            SuiteId = BenchmarkDefaults.SuiteId,
            SuiteManifestSha256 = suite.ManifestSha256,
            SuiteProfile = SuiteProfileKind.OfficialFull,
            IsComplete = true,
            IsOfficialComparable = true,
            StartedAt = startedAt,
            CompletedAt = startedAt.AddMilliseconds(totalDurationMs),
            ModelId = spec.ModelId,
            ModelIdentity = identity,
            ServerMetadata = runtime,
            Seed = BenchmarkDefaults.DefaultSeed,
            OptionsSnapshot = options,
            Pillars = pillars,
            CompositeArithmeticBps = compArith,
            CompositeHarmonicBps = compHarm,
            CompositeWilsonLowerBps = wilsonLo,
            CompositeWilsonUpperBps = wilsonHi,
            CodeDiagnostics = codeDiag,
            RulerDiagnostics = rulerDiag,
            BfclDiagnostics = bfclDiag,
            OneShotDiagnostics = oneshotDiag,
            BidiPerturbDiagnostics = bidiDiag,
            AgenticDiagnostics = agenticDiag,
            AllItemsSorted = allSorted,
            RunDirectory = runDir,
            RunNotes =
            [
                "Synthetic deterministic demo run generated by 'pandabench seed-demo-archive'.",
                $"Reasoning: effective='{spec.ReasoningLevel}' (source=request_reasoning_effort)"
            ],
            EffectiveReasoningLevel = spec.ReasoningLevel
        };

        ReasoningAnalyticsCalculator.EnrichAndSummarize(run);
        return run;
    }

    private static (PillarSummaryResult Summary, CodeHybridDiagnosticsSummary Diagnostics) BuildCodePillar(
        CodeHybridSpec specData,
        SeedRunSpec spec)
    {
        var items = new List<PillarItemResult>(specData.Tasks.Count);
        var tierPairs = new List<(string Tier, long ItemBps)>(specData.Tasks.Count);
        var outcomes = new List<CodeAttemptOutcome>(specData.Tasks.Count);

        var passThresholdIdx = (int)Math.Round(specData.Tasks.Count * (spec.TargetCodeBps / 10_000.0));
        var compiledCount = 0;
        var selfRepairedCount = 0;
        var passedCount = 0;

        for (var i = 0; i < specData.Tasks.Count; i++)
        {
            var t = specData.Tasks[i];
            var isTruncatedItem = spec.IncludeTruncatedInThinking && i == specData.Tasks.Count - 1;

            bool compiled;
            int passedTests;
            int totalTests = 6;
            int attemptSolved;

            if (isTruncatedItem)
            {
                compiled = false;
                passedTests = 0;
                attemptSolved = 0;
            }
            else if (i < passThresholdIdx - 1)
            {
                compiled = true;
                passedTests = totalTests;
                attemptSolved = 1;
            }
            else if (i < passThresholdIdx && string.Equals(t.Mode, "edit", StringComparison.OrdinalIgnoreCase))
            {
                compiled = true;
                passedTests = totalTests;
                attemptSolved = 2;
                selfRepairedCount++;
            }
            else if (i == passThresholdIdx)
            {
                compiled = true;
                passedTests = 4;
                attemptSolved = 0;
            }
            else
            {
                compiled = true;
                passedTests = 2;
                attemptSolved = 0;
            }

            var scoreBps = ScoringKernel.ScoreCodeItem(compiled, passedTests, totalTests, attemptSolved);
            var passed = compiled && passedTests == totalTests;
            if (compiled) compiledCount++;
            if (passed) passedCount++;

            var item = CreatePillarItem(
                itemId: t.Id,
                pillarId: PillarId.CodeHybrid,
                category: t.Mode,
                subCategory: t.Language,
                tier: t.Tier,
                scoreBps: scoreBps,
                passed: passed,
                compiled: compiled,
                passedAssertions: passedTests,
                totalAssertions: totalTests,
                promptTokens: 1_250,
                answerTokens: isTruncatedItem ? 0 : 280,
                thinkTokens: isTruncatedItem ? 4_096 : spec.TargetThinkTokPerItem,
                durationMs: 1_200 + spec.TargetThinkTokPerItem * 4L,
                spec: spec,
                promptText: t.Specification,
                truncatedInThinking: isTruncatedItem,
                attempt1Passed: attemptSolved == 1,
                attempt2Passed: attemptSolved == 2);

            items.Add(item);
            tierPairs.Add((t.Tier, scoreBps));
            outcomes.Add(CodeAttemptOutcome.FromItem(compiled, passedTests, totalTests, attemptSolved));
        }

        var pillarScore = ScoringKernel.ScoreCodePillar(tierPairs);
        var (wLo, wHi) = FixedPointStats.Wilson95Bps(passedCount, items.Count);
        var duration = items.Sum(x => x.DurationMs);

        var summary = new PillarSummaryResult
        {
            PillarId = PillarId.CodeHybrid,
            DisplayName = PillarId.DisplayName(PillarId.CodeHybrid),
            ScoreBps = pillarScore,
            WilsonLowerBps = wLo,
            WilsonUpperBps = wHi,
            ExecutedItems = items.Count,
            PassedItems = passedCount,
            SkippedItems = 0,
            TotalItems = items.Count,
            DurationMs = duration,
            Items = items
        };

        var diag = new CodeHybridDiagnosticsSummary
        {
            PillarScoreBps = pillarScore,
            PassAt1Bps = ScoringKernel.PassAt1Bps(outcomes),
            PassAt2Bps = ScoringKernel.PassAt2Bps(outcomes),
            CompiledCount = compiledCount,
            SelfRepairedCount = selfRepairedCount,
            TotalItems = items.Count,
            ByLanguageBps = items.GroupBy(x => x.SubCategory, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => ScoringKernel.ScoreCodePillar(g.Select(x => (x.Tier, x.ScoreBps)).ToList()), StringComparer.OrdinalIgnoreCase),
            ByTierBps = items.GroupBy(x => x.Tier, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => ScoringKernel.ScoreCodePillar(g.Select(x => (x.Tier, x.ScoreBps)).ToList()), StringComparer.OrdinalIgnoreCase)
        };

        return (summary, diag);
    }

    private static (PillarSummaryResult Summary, RulerDiagnosticsSummary Diagnostics) BuildRulerPillar(
        RulerSpec rulerSpec,
        SeedRunSpec spec,
        ServerRuntimeInfo runtime)
    {
        var canonicalTiers = new[] { 32_768, 65_536, 131_072, 262_144, 430_080, 524_288 };
        var modelMax = runtime.EffectiveModelMaxContextSize;
        var serverMax = runtime.ContextSize;

        var items = new List<PillarItemResult>(rulerSpec.TaskMatrix.Count);
        for (var i = 0; i < rulerSpec.TaskMatrix.Count; i++)
        {
            var entry = rulerSpec.TaskMatrix[i];
            var tierLabel = ServerRuntimeInfo.FormatContextSize(entry.TierTokens);
            var tierIdx = Array.IndexOf(canonicalTiers, entry.TierTokens);
            if (tierIdx < 0) tierIdx = 0;

            if (modelMax is int mMax && entry.TierTokens > mMax)
            {
                items.Add(new PillarItemResult
                {
                    ItemId = entry.Id,
                    PillarId = PillarId.RulerCtx,
                    Category = entry.Family,
                    SubCategory = tierLabel,
                    Tier = entry.TierTokens.ToString(CultureInfo.InvariantCulture),
                    ScoreBps = 0L,
                    Passed = false,
                    Status = "SkippedModelContextLimit",
                    SkippedDueToContextLimit = true,
                    VerificationLog = $"Tier {entry.TierTokens:N0} exceeds model native context limit {mMax:N0}."
                });
                continue;
            }

            if (serverMax is int sMax && entry.TierTokens > sMax)
            {
                items.Add(new PillarItemResult
                {
                    ItemId = entry.Id,
                    PillarId = PillarId.RulerCtx,
                    Category = entry.Family,
                    SubCategory = tierLabel,
                    Tier = entry.TierTokens.ToString(CultureInfo.InvariantCulture),
                    ScoreBps = 0L,
                    Passed = false,
                    Status = "SkippedServerContextLimit",
                    SkippedDueToContextLimit = true,
                    VerificationLog = $"Tier {entry.TierTokens:N0} exceeds server context limit {sMax:N0}."
                });
                continue;
            }

            var targetTierBps = spec.RulerTierTargetBps[tierIdx];
            var familyOffset = entry.Family switch
            {
                "MK-NIAH" => +150L,
                "MV-HOP" => +50L,
                "FREQ-AGG" => -100L,
                _ => -100L
            };
            var itemScore = FixedPointStats.Clamp01Bps(targetTierBps + familyOffset);
            var passed = itemScore >= 8_000L;
            var quartiles = string.Equals(entry.Family, "MK-NIAH", StringComparison.OrdinalIgnoreCase)
                ? new[] { itemScore, itemScore, FixedPointStats.Clamp01Bps(itemScore - 200), itemScore }
                : null;

            var item = CreatePillarItem(
                itemId: entry.Id,
                pillarId: PillarId.RulerCtx,
                category: entry.Family,
                subCategory: tierLabel,
                tier: entry.TierTokens.ToString(CultureInfo.InvariantCulture),
                scoreBps: itemScore,
                passed: passed,
                compiled: true,
                passedAssertions: passed ? 4 : 2,
                totalAssertions: 4,
                promptTokens: entry.TierTokens - 4_096,
                answerTokens: 90,
                thinkTokens: spec.TargetThinkTokPerItem,
                durationMs: 2_000 + entry.TierTokens / 40L + spec.TargetThinkTokPerItem * 3L,
                spec: spec,
                promptText: $"[Synthetic RULER {entry.Family} @ {tierLabel}]",
                depthQuartiles: quartiles);

            items.Add(item);
        }

        var diag = RulerEvaluator.SummarizeDiagnostics(rulerSpec, items, runtime, "exact_tokenize");
        var executed = items.Count(x => !x.SkippedDueToContextLimit);
        var skipped = items.Count(x => x.SkippedDueToContextLimit);
        var passedCount = items.Count(x => !x.SkippedDueToContextLimit && x.Passed);
        var (wLo, wHi) = FixedPointStats.Wilson95Bps(passedCount, executed);

        var summary = new PillarSummaryResult
        {
            PillarId = PillarId.RulerCtx,
            DisplayName = PillarId.DisplayName(PillarId.RulerCtx),
            ScoreBps = diag.FullAucc6Bps,
            WilsonLowerBps = wLo,
            WilsonUpperBps = wHi,
            ExecutedItems = executed,
            PassedItems = passedCount,
            SkippedItems = skipped,
            TotalItems = items.Count,
            DurationMs = items.Sum(x => x.DurationMs),
            Items = items
        };

        return (summary, diag);
    }

    private static (PillarSummaryResult Summary, BfclDiagnosticsSummary Diagnostics) BuildBfclPillar(
        BfclScenariosSpec bfclSpec,
        SeedRunSpec spec)
    {
        var items = new List<PillarItemResult>(bfclSpec.Scenarios.Count);
        var abstentionPass = 0;
        var abstentionTotal = 0;
        var passedCount = 0;

        for (var i = 0; i < bfclSpec.Scenarios.Count; i++)
        {
            var s = bfclSpec.Scenarios[i];
            var jitter = ((i % 4) - 1) * 200L;
            var score = FixedPointStats.Clamp01Bps(spec.TargetBfclBps + jitter);
            if (score >= 9_200L)
            {
                score = 10_000L;
            }

            if (string.Equals(s.Category, "CAT-4", StringComparison.OrdinalIgnoreCase))
            {
                abstentionTotal++;
                var passAbs = spec.TargetBfclBps >= 7_000L || i % 2 == 0;
                score = passAbs ? 10_000L : 0L;
                if (passAbs) abstentionPass++;
            }

            var passed = score >= 8_500L;
            if (passed) passedCount++;

            var item = CreatePillarItem(
                itemId: s.Id,
                pillarId: PillarId.BfclTools,
                category: s.Category,
                subCategory: s.Domain,
                tier: s.CategoryName,
                scoreBps: score,
                passed: passed,
                compiled: true,
                passedAssertions: passed ? 1 : 0,
                totalAssertions: 1,
                promptTokens: 850,
                answerTokens: 120,
                thinkTokens: spec.TargetThinkTokPerItem,
                durationMs: 900 + spec.TargetThinkTokPerItem * 3L,
                spec: spec,
                promptText: s.Prompt);

            items.Add(item);
        }

        var pillarScore = FixedPointStats.RoundDivToEven(items.Sum(x => x.ScoreBps), items.Count);
        var (wLo, wHi) = FixedPointStats.Wilson95Bps(passedCount, items.Count);

        var summary = new PillarSummaryResult
        {
            PillarId = PillarId.BfclTools,
            DisplayName = PillarId.DisplayName(PillarId.BfclTools),
            ScoreBps = pillarScore,
            WilsonLowerBps = wLo,
            WilsonUpperBps = wHi,
            ExecutedItems = items.Count,
            PassedItems = passedCount,
            SkippedItems = 0,
            TotalItems = items.Count,
            DurationMs = items.Sum(x => x.DurationMs),
            Items = items
        };

        var diag = new BfclDiagnosticsSummary
        {
            PillarScoreBps = pillarScore,
            NativeToolCallItems = items.Count - abstentionTotal,
            TextFallbackToolCallItems = 0,
            AbstentionPassCount = abstentionPass,
            AbstentionTotalCount = abstentionTotal,
            CriticalInvariantViolations = 0,
            ByCategoryBps = items.GroupBy(x => x.Category, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => FixedPointStats.RoundDivToEven(g.Sum(x => x.ScoreBps), g.Count()), StringComparer.OrdinalIgnoreCase),
            ByDomainBps = items.GroupBy(x => x.SubCategory, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => FixedPointStats.RoundDivToEven(g.Sum(x => x.ScoreBps), g.Count()), StringComparer.OrdinalIgnoreCase)
        };

        return (summary, diag);
    }

    private static (PillarSummaryResult Summary, OneShotDiagnosticsSummary Diagnostics) BuildOneShotPillar(
        OneShotManifest manifest,
        SeedRunSpec spec,
        string runDir)
    {
        var items = new List<PillarItemResult>(manifest.Tasks.Count);
        var taskScores = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var artifacts = new Dictionary<string, OneShotArtifactRecord>(StringComparer.OrdinalIgnoreCase);
        var manualReviews = new Dictionary<string, OneShotManualReview>(StringComparer.OrdinalIgnoreCase);
        var cleanPass = 0;

        for (var i = 0; i < manifest.Tasks.Count; i++)
        {
            var t = manifest.Tasks[i];
            var jitter = ((i % 3) - 1) * 150L;
            var score = FixedPointStats.Clamp01Bps(spec.TargetOneShotBps + jitter);
            var passed = score >= 8_500L;
            if (passed) cleanPass++;
            taskScores[t.Id] = score;

            var taskDir = OneShotArtifactStore.GetTaskFolderPath(runDir, t.Id, t.Slug);
            Directory.CreateDirectory(taskDir);

            var checkBreakdown = t.RubricChecks.Select(rc => new OneShotCheckResult(
                rc.Id,
                rc.Name,
                rc.Weight,
                passed ? 10_000L : 7_500L,
                passed,
                passed ? "Demo check passed" : "Demo partial score")).ToList();

            if (string.Equals(t.ArtifactType, "cpp20_win32", StringComparison.OrdinalIgnoreCase))
            {
                File.WriteAllText(Path.Combine(taskDir, "skategame.cpp"),
                    $"// Demo C++20 Artifact for {t.Title} ({spec.ModelId})\n#include <windows.h>\nint WINAPI WinMain(HINSTANCE, HINSTANCE, LPSTR, int) {{ return 0; }}\n",
                    new UTF8Encoding(false));
            }
            else
            {
                File.WriteAllText(Path.Combine(taskDir, "index.html"),
                    $"<!DOCTYPE html><html lang=\"de\"><head><meta charset=\"utf-8\"><title>{t.Title}</title><style>body{{margin:0;background:#0f172a;color:#f8fafc;font-family:sans-serif;display:grid;place-items:center;min-height:100vh}}</style></head><body><main><h1>{t.Title}</h1><p>{spec.ModelId} ({spec.ReasoningLevel}) · Auto {(score / 100.0):0.0}%</p></main></body></html>",
                    new UTF8Encoding(false));
            }
            OneShotEvaluator.PersistAuxiliaryTaskFiles(taskDir, t, checkBreakdown);
            artifacts[t.Id] = OneShotArtifactStore.BuildArtifactRecord(t, runDir, taskDir, checkBreakdown);

            if (string.Equals(spec.ReasoningLevel, "medium", StringComparison.OrdinalIgnoreCase) && i < 3)
            {
                var v = Math.Clamp((int)(score / 1000L), 5, 10);
                var f = Math.Clamp(v - (i == 1 ? 1 : 0), 4, 10);
                var c = Math.Clamp(v, 5, 10);
                var p = Math.Clamp(v, 5, 10);
                manualReviews[t.Id] = new OneShotManualReview
                {
                    TaskId = t.Id,
                    VisualDesignScore10 = v,
                    FunctionalityScore10 = f,
                    CreativityScore10 = c,
                    PromptFidelityScore10 = p,
                    OverallScoreBps = OneShotManualReview.ComputeOverallBps(v, f, c, p),
                    Notes = $"Demo-Bewertung ({t.Id}): stimmiges Layout, solide Umsetzung."
                };
            }

            var item = CreatePillarItem(
                itemId: t.Id,
                pillarId: PillarId.OneShotRepo,
                category: t.ArtifactType,
                subCategory: t.Slug,
                tier: t.Id,
                scoreBps: score,
                passed: passed,
                compiled: true,
                passedAssertions: passed ? t.RubricChecks.Count : Math.Max(1, t.RubricChecks.Count - 1),
                totalAssertions: Math.Max(1, t.RubricChecks.Count),
                promptTokens: 1_900,
                answerTokens: 1_800,
                thinkTokens: spec.TargetThinkTokPerItem,
                durationMs: 4_500 + spec.TargetThinkTokPerItem * 5L,
                spec: spec,
                promptText: t.PromptText);

            items.Add(item);
        }

        if (manualReviews.Count > 0)
        {
            OneShotArtifactStore.SaveManualReviews(runDir, manualReviews);
        }

        var pillarScore = FixedPointStats.RoundDivToEven(items.Sum(x => x.ScoreBps), items.Count);
        var (wLo, wHi) = FixedPointStats.Wilson95Bps(cleanPass, items.Count);

        var summary = new PillarSummaryResult
        {
            PillarId = PillarId.OneShotRepo,
            DisplayName = PillarId.DisplayName(PillarId.OneShotRepo),
            ScoreBps = pillarScore,
            WilsonLowerBps = wLo,
            WilsonUpperBps = wHi,
            ExecutedItems = items.Count,
            PassedItems = cleanPass,
            SkippedItems = 0,
            TotalItems = items.Count,
            DurationMs = items.Sum(x => x.DurationMs),
            Items = items
        };

        var diag = new OneShotDiagnosticsSummary
        {
            PillarScoreBps = pillarScore,
            CompiledCount = items.Count,
            NegativeConstraintViolationCount = 0,
            CleanPassCount = cleanPass,
            TotalItems = items.Count,
            TaskScoresBps = taskScores,
            Artifacts = artifacts,
            ManualReviews = manualReviews
        }.WithRecalculatedScores();

        return (summary, diag);
    }

    private static (PillarSummaryResult Summary, BidiPerturbDiagnosticsSummary Diagnostics) BuildBidiPillar(
        BidiPerturbSpec bidiSpec,
        SeedRunSpec spec)
    {
        var items = new List<PillarItemResult>(bidiSpec.Quartets.Count);
        var details = new List<BidiPerturbQuartetDetail>(bidiSpec.Quartets.Count);
        var outcomes = new List<QuartetOutcome>(bidiSpec.Quartets.Count);

        var targetBps = FixedPointStats.RoundDivToEven(spec.TargetCodeBps + spec.TargetBfclBps, 2L);
        var thresholdIdx = (int)Math.Round(bidiSpec.Quartets.Count * (targetBps / 10_000.0));

        for (var i = 0; i < bidiSpec.Quartets.Count; i++)
        {
            var q = bidiSpec.Quartets[i];
            var tierInt = BidiPerturbEvaluator.ParseTierNumber(q.Tier);
            var fullPass = i < thresholdIdx;
            var fwd = fullPass || (i == thresholdIdx && targetBps >= 6_000L);
            var inv = fullPass || (fwd && i % 2 == 0);
            var cf = fullPass || (fwd && i % 3 == 0);
            var iso = fullPass || (fwd && (i % 2 == 1 || targetBps >= 7_500L));

            var itemBps = ScoringKernel.ScoreQuartetItem(fwd, inv, cf, iso);
            var passed = fwd && inv && cf && iso;
            var passedAssertions = (fwd ? 1 : 0) + (inv ? 1 : 0) + (cf ? 1 : 0) + (iso ? 1 : 0);

            outcomes.Add(new QuartetOutcome(tierInt, fwd, inv, cf, iso));
            details.Add(new BidiPerturbQuartetDetail
            {
                QuartetId = q.Id,
                Domain = q.Domain,
                Tier = q.Tier,
                AnswerType = q.AnswerType,
                FwdPass = fwd,
                InvPass = inv,
                CfPass = cf,
                IsoPass = iso,
                ItemScoreBps = itemBps,
                ExpectedFwd = q.ExpectedFwd,
                ActualFwd = fwd ? q.ExpectedFwd : "0",
                ExpectedInv = q.ExpectedInv,
                ActualInv = inv ? q.ExpectedInv : "0",
                ExpectedCf = q.ExpectedCf,
                ActualCf = cf ? q.ExpectedCf : q.ExpectedFwd,
                ExpectedIso = q.ExpectedIso,
                ActualIso = iso ? q.ExpectedIso : "0"
            });

            items.Add(CreatePillarItem(
                itemId: q.Id,
                pillarId: PillarId.BidiPerturb,
                category: q.Domain,
                subCategory: q.Title,
                tier: q.Tier,
                scoreBps: itemBps,
                passed: passed,
                compiled: true,
                passedAssertions: passedAssertions,
                totalAssertions: 4,
                promptTokens: 640,
                answerTokens: 160,
                thinkTokens: spec.TargetThinkTokPerItem,
                durationMs: 1_200 + spec.TargetThinkTokPerItem * 4L,
                spec: spec,
                promptText: q.FwdPrompt));
        }

        var pillarScore = ScoringKernel.ScoreQuartetPillar(outcomes);
        var passCount = items.Count(x => x.Passed);
        var (wLo, wHi) = FixedPointStats.Wilson95Bps(passCount, items.Count);

        var byDomain = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var grp in details.Select((d, idx) => (Detail: d, Outcome: outcomes[idx])).GroupBy(x => x.Detail.Domain, StringComparer.OrdinalIgnoreCase))
        {
            byDomain[grp.Key] = ScoringKernel.ScoreQuartetPillar(grp.Select(x => x.Outcome).ToList());
        }

        var byTier = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var grp in details.Select((d, idx) => (Detail: d, Outcome: outcomes[idx])).GroupBy(x => x.Detail.Tier, StringComparer.OrdinalIgnoreCase))
        {
            byTier[grp.Key] = ScoringKernel.ScoreQuartetPillar(grp.Select(x => x.Outcome).ToList());
        }

        var summary = new PillarSummaryResult
        {
            PillarId = PillarId.BidiPerturb,
            DisplayName = PillarId.DisplayName(PillarId.BidiPerturb),
            ScoreBps = pillarScore,
            WilsonLowerBps = wLo,
            WilsonUpperBps = wHi,
            ExecutedItems = items.Count,
            PassedItems = passCount,
            SkippedItems = 0,
            TotalItems = items.Count,
            DurationMs = items.Sum(x => x.DurationMs),
            Items = items
        };

        var diag = new BidiPerturbDiagnosticsSummary
        {
            PillarScoreBps = pillarScore,
            TotalQuartets = details.Count,
            FullPassCount = details.Count(d => d.FwdPass && d.InvPass && d.CfPass && d.IsoPass),
            CanonicalForwardPassCount = details.Count(d => d.FwdPass),
            CanonicalForwardBps = ScoringKernel.CanonicalForwardBps(outcomes),
            RawInverseBps = ScoringKernel.RawInverseBps(outcomes),
            GroundedBidirectionalBps = ScoringKernel.GroundedBidirectionalBps(outcomes),
            CondBidirectionalBps = ScoringKernel.CondBidirectionalBps(outcomes),
            GroundedFlipSensitivityBps = ScoringKernel.GroundedFlipSensitivityBps(outcomes),
            CondFlipSensitivityBps = ScoringKernel.CondFlipSensitivityBps(outcomes),
            GroundedInvarianceBps = ScoringKernel.GroundedInvarianceBps(outcomes),
            CondInvarianceBps = ScoringKernel.CondInvarianceBps(outcomes),
            CondFalseFlipRateBps = ScoringKernel.CondFalseFlipRateBps(outcomes),
            ByDomainBps = byDomain,
            ByTierBps = byTier,
            Quartets = details
        };

        return (summary, diag);
    }

    private static (PillarSummaryResult Summary, AgenticDiagnosticsSummary Diagnostics) BuildAgenticPillar(
        AgenticManifest manifest,
        SeedRunSpec spec)
    {
        var items = new List<PillarItemResult>(manifest.Tasks.Count);
        var outcomes = new List<AgenticTaskOutcome>(manifest.Tasks.Count);
        var details = new List<AgenticTaskDetail>(manifest.Tasks.Count);
        var taskScores = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        var baseBps = FixedPointStats.RoundDivToEven(spec.TargetCodeBps + spec.TargetOneShotBps, 2L);
        var totalTurns = 0;
        var totalTools = 0;
        AgenticSwarmSummary? swarmSummary = null;

        for (var i = 0; i < manifest.Tasks.Count; i++)
        {
            var t = manifest.Tasks[i];
            var tierNum = t.Tier.Equals("T4", StringComparison.OrdinalIgnoreCase) ? 4 : 3;
            var offset = i switch { 0 => 200L, 1 => -300L, 2 => 100L, _ => -150L };
            var checksBps = FixedPointStats.Clamp01Bps(baseBps + offset);
            var compiled = checksBps >= 5_500L;
            var selfVerified = checksBps >= 7_200L;
            var scoreBps = ScoringKernel.ScoreAgenticItem(compiled, selfVerified, false, checksBps);
            var passed = compiled && scoreBps >= 8_500L;
            var turns = t.Mode == "swarm" ? 5 : 6 + i;
            var tools = t.Mode == "swarm" ? 14 : 9 + i * 2;
            totalTurns += turns;
            totalTools += tools;
            taskScores[t.Id] = scoreBps;

            AgenticSwarmSummary? taskSwarm = null;
            if (string.Equals(t.Mode, "swarm", StringComparison.OrdinalIgnoreCase))
            {
                taskSwarm = new AgenticSwarmSummary
                {
                    RequestedParallelSlots = t.MaxParallelWorkers,
                    ActiveParallelSlots = 4,
                    SwarmRounds = 1,
                    WorkersSpawned = 4,
                    WorkersSucceeded = passed ? 4 : 3,
                    MaxConcurrentWorkers = 4,
                    ParallelWallClockMs = 24_000,
                    SumWorkerDurationMs = 63_600,
                    ConcurrencyFactor = 2.65,
                    AggregateGenTokPerSec = Math.Round(spec.MeanGenTps * 2.4, 2)
                };
                swarmSummary = taskSwarm;
            }

            outcomes.Add(new AgenticTaskOutcome(tierNum, compiled, selfVerified, false, checksBps));
            details.Add(new AgenticTaskDetail
            {
                TaskId = t.Id,
                Slug = t.Slug,
                Title = t.Title,
                Language = t.Language,
                Mode = t.Mode,
                Tier = t.Tier,
                Compiled = compiled,
                SelfVerified = selfVerified,
                SelfRepaired = i % 2 == 1,
                NegativeConstraintViolated = false,
                ChecksBps = checksBps,
                ScoreBps = scoreBps,
                Passed = passed,
                TurnsUsed = turns,
                ToolCallsExecuted = tools,
                CommandRuns = 3,
                FailedCommandRuns = i % 2 == 1 ? 1 : 0,
                DurationMs = 9_500 + spec.TargetThinkTokPerItem * 6L,
                Swarm = taskSwarm
            });

            items.Add(CreatePillarItem(
                itemId: t.Id,
                pillarId: PillarId.AgenticHarness,
                category: t.Mode,
                subCategory: t.Language,
                tier: t.Tier,
                scoreBps: scoreBps,
                passed: passed,
                compiled: compiled,
                passedAssertions: passed ? t.RubricChecks.Count : Math.Max(1, t.RubricChecks.Count - 1),
                totalAssertions: Math.Max(1, t.RubricChecks.Count),
                promptTokens: 2_800,
                answerTokens: 1_400,
                thinkTokens: spec.TargetThinkTokPerItem,
                durationMs: 9_500 + spec.TargetThinkTokPerItem * 6L,
                spec: spec,
                promptText: t.PromptText));
        }

        var pillarScore = ScoringKernel.ScoreAgenticPillar(outcomes);
        var passCount = items.Count(x => x.Passed);
        var (wLo, wHi) = FixedPointStats.Wilson95Bps(passCount, items.Count);

        var byLang = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var grp in details.Select((d, idx) => (Detail: d, Outcome: outcomes[idx])).GroupBy(x => x.Detail.Language, StringComparer.OrdinalIgnoreCase))
        {
            byLang[grp.Key] = ScoringKernel.ScoreAgenticPillar(grp.Select(x => x.Outcome).ToList());
        }

        var byMode = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var grp in details.Select((d, idx) => (Detail: d, Outcome: outcomes[idx])).GroupBy(x => x.Detail.Mode, StringComparer.OrdinalIgnoreCase))
        {
            byMode[grp.Key] = ScoringKernel.ScoreAgenticPillar(grp.Select(x => x.Outcome).ToList());
        }

        var summary = new PillarSummaryResult
        {
            PillarId = PillarId.AgenticHarness,
            DisplayName = PillarId.DisplayName(PillarId.AgenticHarness),
            ScoreBps = pillarScore,
            WilsonLowerBps = wLo,
            WilsonUpperBps = wHi,
            ExecutedItems = items.Count,
            PassedItems = passCount,
            SkippedItems = 0,
            TotalItems = items.Count,
            DurationMs = items.Sum(x => x.DurationMs),
            Items = items
        };

        var diag = new AgenticDiagnosticsSummary
        {
            PillarScoreBps = pillarScore,
            TotalTasks = details.Count,
            PassedCount = passCount,
            CompiledCount = details.Count(d => d.Compiled),
            SelfVerifiedCount = details.Count(d => d.SelfVerified),
            SelfRepairedCount = details.Count(d => d.SelfRepaired),
            NegativeConstraintViolationCount = 0,
            SelfVerifiedRateBps = ScoringKernel.SelfVerifiedRateBps(outcomes),
            TotalTurnsUsed = totalTurns,
            TotalToolCalls = totalTools,
            MeanTurnsPerTask = details.Count > 0 ? Math.Round(details.Average(d => d.TurnsUsed), 2) : 0.0,
            SwarmTaskCount = swarmSummary is not null ? 1 : 0,
            SwarmMaxWorkersSpawned = swarmSummary?.MaxConcurrentWorkers ?? 0,
            SwarmActiveParallelSlots = swarmSummary?.ActiveParallelSlots ?? 0,
            SwarmConcurrencyFactor = swarmSummary?.ConcurrencyFactor ?? 0.0,
            SwarmAggregateGenTokPerSec = swarmSummary?.AggregateGenTokPerSec,
            ByLanguageBps = byLang,
            ByModeBps = byMode,
            TaskScoresBps = taskScores,
            Tasks = details
        };

        return (summary, diag);
    }

    private static PillarItemResult CreatePillarItem(
        string itemId,
        string pillarId,
        string category,
        string subCategory,
        string tier,
        long scoreBps,
        bool passed,
        bool compiled,
        int passedAssertions,
        int totalAssertions,
        int promptTokens,
        int answerTokens,
        int thinkTokens,
        long durationMs,
        SeedRunSpec spec,
        string promptText,
        bool truncatedInThinking = false,
        bool attempt1Passed = false,
        bool attempt2Passed = false,
        long[]? depthQuartiles = null)
    {
        var rawThinking = thinkTokens > 0
            ? BuildFillerText($"[reasoning:{spec.ReasoningLevel}:{itemId}] ", thinkTokens * 4)
            : string.Empty;
        var rawAnswer = answerTokens > 0
            ? BuildFillerText($"{{\"item\":\"{itemId}\",\"status\":\"ok\"}} ", answerTokens * 4)
            : string.Empty;

        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["seededDemo"] = "true",
            ["finishReason"] = truncatedInThinking ? "length" : "stop"
        };
        if (truncatedInThinking)
        {
            metadata["truncatedInThinking"] = "true";
        }

        return ReasoningAnalyticsCalculator.EnrichItem(new PillarItemResult
        {
            ItemId = itemId,
            PillarId = pillarId,
            Category = category,
            SubCategory = subCategory,
            Tier = tier,
            ScoreBps = scoreBps,
            Passed = passed,
            Status = passed ? "Passed" : (scoreBps > 0 ? "Partial" : "Failed"),
            Attempt1Passed = attempt1Passed || passed,
            Attempt2Passed = attempt2Passed,
            Compiled = compiled,
            PassedAssertions = passedAssertions,
            TotalAssertions = totalAssertions,
            DurationMs = durationMs,
            PromptTokens = promptTokens,
            CompletionTokens = thinkTokens + answerTokens,
            TruncatedInThinking = truncatedInThinking,
            PrefillTokPerSec = spec.MeanPrefillTps,
            GenTokPerSec = spec.MeanGenTps,
            RawPrompt = promptText,
            RawThinking = rawThinking,
            RawAssistantOutput = rawAnswer,
            VerificationLog = truncatedInThinking
                ? $"Truncated in thinking after {thinkTokens} tokens (finish_reason=length)."
                : $"Demo verification score={scoreBps} bps.",
            DepthQuartiles = depthQuartiles,
            Metadata = metadata
        });
    }

    private static string BuildFillerText(string unit, int targetLength)
    {
        if (targetLength <= 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(targetLength + unit.Length);
        while (sb.Length < targetLength)
        {
            sb.Append(unit);
        }

        return sb.ToString(0, targetLength);
    }

    private static string DeterministicHex32(string input)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("pandabench-demo-seed:" + input));
        return Convert.ToHexStringLower(hash.AsSpan(0, 16));
    }

    private static bool IsSameOrDescendant(string candidate, string parent)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(candidate, parent, cmp))
        {
            return true;
        }

        var parentWithSep = parent + Path.DirectorySeparatorChar;
        return candidate.StartsWith(parentWithSep, cmp);
    }
}
