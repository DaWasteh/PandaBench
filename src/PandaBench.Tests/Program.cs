using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using PandaBench.Core;

namespace PandaBench.Tests;

internal static class Program
{
    public static async Task<int> Main()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "pandabench-tests-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(tempRoot);

        var tests = new (string Name, Func<string, Task> Run)[]
        {
            ("Manifest_And_Assets_Integrity", TestManifestAndAssetsIntegrityAsync),
            ("Lean4_Formal_Differential_Parity", TestLean4FormalDifferentialParityAsync),
            ("CodeHybrid_All16_ReferenceSolutions_Pass_And_Starters_Fail", TestCodeHybridAsync),
            ("Ruler_32k_To_512k_Generation_And_Dual_Context_Ceiling_AntiOom", TestRulerAndDualCeilingAsync),
            ("Bfcl_AllSixCategories_Hungarian_Abstention_Sandbox", TestBfclAllCategoriesAsync),
            ("OneShot_Gates_Msvc_And_HeadlessCdp", TestOneShotGatesAndLiveVerifiersAsync),
            ("OneShot_PlayablePersistence_RetroMaterialize_ManualReview_And_Backfill", TestOneShotPersistenceMaterializeManualReviewAndBackfillAsync),
            ("ReasoningLevels_WireProtocol_Sweep_AutoTunerCampaign_Pareto_And_Html", TestReasoningSweepCampaignParetoHtmlAsync),
            ("BidiPerturb_Quartets_CanonicalGate_Shuffling_And_Augment", TestBidiPerturbAndAugmentAsync),
            ("AutoTuner_V580_ManualServer_RuntimeResolution_And_BudgetControl", TestAutoTunerV580CompatibilityAsync),
            ("LoopDetector_PhaseShift_DriftingNumeric_And_CampaignResume", TestLoopHardeningAndCampaignResumeAsync),
            ("Incremental_Checkpoint_And_Universal_6Pillar_Augment", TestIncrementalCheckpointAndUniversal6PillarAugmentAsync),
            ("SharedDataPool_BundledAssets_And_MultiTurnReasoningPreservation", TestSharedDataPoolBundledAssetsAndMultiTurnReasoningAsync),
            ("PerTask_Checkpoint_And_Pillar_ExecutionOrder", TestPerTaskCheckpointAndPillarExecutionOrderAsync),
            ("TaskRequeryProvenance_And_LiveDashboardStreaming", TestTaskRequeryProvenanceAndLiveDashboardStreamingAsync),
            ("AgenticHarness_PiTools_Cpp20_Lean4_WasmBits_And_SwarmNp4", TestAgenticHarnessAndSwarmAsync)
        };

        var passed = 0;
        var failed = 0;
        var totalSw = Stopwatch.StartNew();

        Console.WriteLine($"PandaBench Test Suite v{BenchmarkDefaults.ToolVersion} (TempRoot: {tempRoot})");
        Console.WriteLine(new string('=', 78));

        try
        {
            for (var i = 0; i < tests.Length; i++)
            {
                var (name, run) = tests[i];
                var testDir = Path.Combine(tempRoot, $"t{i + 1}_{name}");
                Directory.CreateDirectory(testDir);
                var sw = Stopwatch.StartNew();

                try
                {
                    await run(testDir).ConfigureAwait(false);
                    sw.Stop();
                    passed++;
                    Console.WriteLine($"[PASS] {name} ({sw.ElapsedMilliseconds} ms)");
                }
                catch (Exception ex)
                {
                    sw.Stop();
                    failed++;
                    Console.Error.WriteLine($"[FAIL] {name} ({sw.ElapsedMilliseconds} ms): {ex.Message}");
                    Console.Error.WriteLine(ex.StackTrace);
                }
            }
        }
        finally
        {
            totalSw.Stop();
            try
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup of temp directory.
            }
        }

        Console.WriteLine(new string('=', 78));
        Console.WriteLine($"Summary: {passed}/{tests.Length} passed, {failed} failed ({totalSw.ElapsedMilliseconds} ms).");
        return failed == 0 ? 0 : 1;
    }

    private static async Task TestManifestAndAssetsIntegrityAsync(string tempDir)
    {
        var paths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions
        {
            ExplicitDataRoot = tempDir
        });

        var validation = SuiteManifestLoader.LoadAndValidate(paths.AssetRoot);
        TestAssert.True(validation.IsValid, $"Suite manifest validation errors: {string.Join(" | ", validation.Errors)}");
        TestAssert.True(validation.LoadedSuite is not null, "LoadedSuite must not be null.");

        var suite = validation.LoadedSuite!;
        TestAssert.Equal(98, suite.TotalFullTasks, "TotalFullTasks");
        TestAssert.Equal(44, suite.TotalQuickTasks, "TotalQuickTasks");
        TestAssert.Equal(6, suite.Manifest.Pillars.Count, "Manifest pillars count");
        TestAssert.Equal(16, suite.CodeHybrid.Tasks.Count, "CodeHybrid task count");
        TestAssert.Equal(32, suite.RulerCtx.TaskMatrix.Count, "RulerCtx task count");
        TestAssert.Equal(24, suite.BfclTools.Scenarios.Count, "BfclTools scenario count");
        TestAssert.Equal(6, suite.OneShotRepo.Tasks.Count, "OneShotRepo task count");
        TestAssert.Equal(6, suite.OneShotRepo.Tasks.Count(t => t.QuickSubset), "OneShotRepo quick task count");
        TestAssert.Equal(16, suite.BidiPerturb.Quartets.Count, "BidiPerturb quartet count");
        TestAssert.Equal(8, suite.BidiPerturb.Quartets.Count(q => q.QuickSubset), "BidiPerturb quick quartet count");
        TestAssert.Equal(4, suite.AgenticHarness.Tasks.Count, "AgenticHarness task count");
        TestAssert.Equal(4, suite.AgenticHarness.Tasks.Count(t => t.QuickSubset), "AgenticHarness quick task count");

        foreach (var task in suite.OneShotRepo.Tasks)
        {
            TestAssert.True(!string.IsNullOrWhiteSpace(task.PromptText), $"Empty prompt text for {task.Id}");
        }

        var os05Task = suite.OneShotRepo.Tasks.Single(t => t.Id == "OS-05");
        TestAssert.Equal("browser_os", os05Task.Slug, "OS-05 slug must be browser_os");
        TestAssert.Equal("single_html", os05Task.ArtifactType, "OS-05 artifactType must be single_html");
        TestAssert.Contains(os05Task.PromptText, "2 distinct Special OS Features", "OS-05 prompt must require 2 self-chosen special OS features");

        var expectedAgSlugs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["AG-01"] = "skategame_cpp20",
            ["AG-02"] = "lean4_verified_ledger",
            ["AG-03"] = "wasm_binary_bits",
            ["AG-04"] = "swarm_fsharp_bytecode_vm"
        };
        foreach (var agTask in suite.AgenticHarness.Tasks)
        {
            TestAssert.True(!string.IsNullOrWhiteSpace(agTask.PromptText), $"Empty prompt text for {agTask.Id}");
            TestAssert.True(agTask.ReferenceFiles.Count > 0, $"ReferenceFiles missing for {agTask.Id}");
            TestAssert.Equal(expectedAgSlugs[agTask.Id], agTask.Slug, $"Unexpected slug for {agTask.Id}");
        }

        var toolchain = await ToolchainLocator.DiscoverAsync(validateVersions: true).ConfigureAwait(false);
        TestAssert.True(toolchain.Python.Available, $"Python unavailable: {toolchain.Python.Diagnostic}");
        TestAssert.True(toolchain.Node.Available, $"Node unavailable: {toolchain.Node.Diagnostic}");
        TestAssert.True(toolchain.DotNet.Available, $"DotNet unavailable: {toolchain.DotNet.Diagnostic}");
        TestAssert.True(toolchain.Rustc.Available, $"Rustc unavailable: {toolchain.Rustc.Diagnostic}");
        TestAssert.True(toolchain.Msvc.Available, $"MSVC unavailable: {toolchain.Msvc.Diagnostic}");
        var allowMissingLean = string.Equals(Environment.GetEnvironmentVariable("PANDABENCH_ALLOW_MISSING_LEAN_EXE"), "1", StringComparison.Ordinal);
        if (!allowMissingLean)
        {
            TestAssert.True(toolchain.Lean.Available, $"Lean 4 unavailable: {toolchain.Lean.Diagnostic}");
        }
        TestAssert.True(toolchain.Browser.Available, $"Edge/Chrome unavailable: {toolchain.Browser.Diagnostic}");
        TestAssert.True(
            ToolchainLocator.IsWindowsAppsStubPath(@"C:\Users\Demo\AppData\Local\Microsoft\WindowsApps\python.exe"),
            "WindowsApps stub detector must catch store stub path");
        TestAssert.False(
            ToolchainLocator.IsWindowsAppsStubPath(toolchain.PythonPath),
            "Resolved Python path must not be a WindowsApps stub");
    }

    private static async Task TestLean4FormalDifferentialParityAsync(string tempDir)
    {
        var paths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions { ExplicitDataRoot = tempDir });
        var vectorsDir = Path.Combine(tempDir, "vectors");
        var exportedCount = VerificationSuiteExporter.ExportAll(vectorsDir);
        TestAssert.True(exportedCount >= 40, $"Expected >= 40 exported Lean vectors, got {exportedCount}");

        var exePath = Path.Combine(
            paths.AssetRoot,
            "verification",
            ".lake",
            "build",
            "bin",
            OperatingSystem.IsWindows() ? "pandabench-verify.exe" : "pandabench-verify");
        if (!File.Exists(exePath)
            && string.Equals(Environment.GetEnvironmentVariable("PANDABENCH_ALLOW_MISSING_LEAN_EXE"), "1", StringComparison.Ordinal))
        {
            Console.WriteLine($"  [note] Lean verifier binary absent under PANDABENCH_ALLOW_MISSING_LEAN_EXE=1; verified {exportedCount} exported vectors.");
            return;
        }

        TestAssert.True(File.Exists(exePath), $"Missing Lean verifier executable at '{exePath}'.");

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = tempDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("--dir");
        psi.ArgumentList.Add(vectorsDir);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start pandabench-verify.exe");
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync().ConfigureAwait(false);
        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        TestAssert.Equal(0, proc.ExitCode, $"pandabench-verify.exe failed (stderr={stderr})");
        TestAssert.Contains(stdout, $"All {exportedCount} verification cases passed.", "Lean differential parity output");
    }

    private static async Task TestCodeHybridAsync(string tempDir)
    {
        var paths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions { ExplicitDataRoot = tempDir });
        var suite = SuiteManifestLoader.LoadOrThrow(paths.AssetRoot);
        var toolchain = await ToolchainLocator.DiscoverAsync(validateVersions: true).ConfigureAwait(false);

        // 1. All 16/16 reference solutions pass 100% of hidden assertions -> 10,000 bps.
        foreach (var task in suite.CodeHybrid.Tasks)
        {
            var exec = await CodeHybridEvaluator.EvaluateCandidateCodeAsync(task, task.ReferenceSolution, toolchain).ConfigureAwait(false);
            TestAssert.True(exec.Compiled, $"{task.Id} referenceSolution failed to compile: {exec.Diagnostic} | {exec.Output}");
            TestAssert.True(exec.Passed, $"{task.Id} referenceSolution failed assertions: {exec.Diagnostic} | {exec.Output}");
            TestAssert.True(exec.TotalTests > 0 && exec.PassedTests == exec.TotalTests, $"{task.Id} expected full pass {exec.PassedTests}/{exec.TotalTests}");
            var bps = ScoringKernel.ScoreCodeItem(exec.Compiled, exec.PassedTests, exec.TotalTests, 1);
            TestAssert.Equal(10_000L, bps, $"{task.Id} score bps");
        }

        // 2. Edit starters fail hidden tests.
        foreach (var editTask in suite.CodeHybrid.Tasks.Where(t => string.Equals(t.Mode, "edit", StringComparison.OrdinalIgnoreCase)))
        {
            var starterExec = await CodeHybridEvaluator.EvaluateCandidateCodeAsync(editTask, editTask.StarterCode, toolchain).ConfigureAwait(false);
            TestAssert.False(starterExec.Passed, $"Starter code for '{editTask.Id}' unexpectedly passed hidden tests.");
        }

        // 3. Aider SEARCH/REPLACE patching repairs PY-EDIT-01.
        var pyEdit = suite.CodeHybrid.Tasks.First(t => string.Equals(t.Id, "PY-EDIT-01", StringComparison.Ordinal));
        var patched = CodeHybridEvaluator.ApplySearchReplaceOrWholeFile(pyEdit.StarterCode, TestFixtures.PyEdit01SearchReplacePatch);
        TestAssert.False(string.Equals(patched, pyEdit.StarterCode, StringComparison.Ordinal), "SEARCH/REPLACE patch must modify PY-EDIT-01 starter code.");
        var patchedExec = await CodeHybridEvaluator.EvaluateCandidateCodeAsync(pyEdit, patched, toolchain).ConfigureAwait(false);
        TestAssert.True(patchedExec.Compiled && patchedExec.Passed, $"Patched PY-EDIT-01 failed: {patchedExec.Diagnostic} | {patchedExec.Output}");
        TestAssert.Equal(10_000L, ScoringKernel.ScoreCodeItem(patchedExec.Compiled, patchedExec.PassedTests, patchedExec.TotalTests, 1), "Patched PY-EDIT-01 score");
    }

    private static async Task TestRulerAndDualCeilingAsync(string tempDir)
    {
        var paths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions { ExplicitDataRoot = tempDir });
        var suite = SuiteManifestLoader.LoadOrThrow(paths.AssetRoot);
        var cal = RulerGenerator.CreateEstimatedCalibration(suite.RulerCtx);

        // Part A: Deterministic 32k, 512k, 768k & 1M (1024k) generation and exact oracle scoring across all 4 families.
        foreach (var tierTokens in new[] { 32_768, 524_288, 786_432, 1_048_576 })
        {
            foreach (var family in new[] { "MK-NIAH", "MV-HOP", "FREQ-AGG", "QA-SYNTH" })
            {
                var entry = suite.RulerCtx.TaskMatrix.First(t => t.TierTokens == tierTokens && string.Equals(t.Family, family, StringComparison.OrdinalIgnoreCase));
                var g1 = RulerGenerator.GenerateTask(suite.RulerCtx, entry, cal);
                var g2 = RulerGenerator.GenerateTask(suite.RulerCtx, entry, cal);

                TestAssert.Equal(g1.UserPrompt, g2.UserPrompt, $"Deterministic RULER generation for {entry.Id}");
                TestAssert.True(g1.EstimatedPromptTokens > 0 && g1.EstimatedPromptTokens <= g1.SafeTierBudgetTokens,
                    $"{entry.Id} exceeded safe tier budget ({g1.EstimatedPromptTokens} > {g1.SafeTierBudgetTokens})");

                var oracleJson = family switch
                {
                    "MK-NIAH" => JsonSerializer.Serialize(g1.MkNiahExpectedMap),
                    "MV-HOP" => JsonSerializer.Serialize(new { root = g1.MvHopRootVar, hops = g1.MvHopExpectedChain, terminal = g1.MvHopExpectedTerminal }),
                    "FREQ-AGG" => JsonSerializer.Serialize(new { top3 = g1.FreqAggExpectedTop3, counts = g1.FreqAggExpectedCounts }),
                    "QA-SYNTH" => JsonSerializer.Serialize(new { answer = g1.QaScenario!.ExpectedAnswer, docIdsUsed = g1.QaScenario.Documents.Select(d => d.DocId).ToList() }),
                    _ => throw new InvalidOperationException($"Unknown family {family}")
                };

                var scored = RulerEvaluator.ScoreRulerResponse(g1, oracleJson);
                TestAssert.True(scored.Passed && scored.ScoreBps == 10_000L, $"Oracle scoring failed on {entry.Id}: {scored.Diagnostic}");
            }
        }

        // Part B: Ephemeral loopback mock llama-server testing Dual Context-Ceiling Anti-OOM Gate.
        await using var mockServer = new MockLlamaServer();
        var toolchain = await ToolchainLocator.DiscoverAsync(validateVersions: false).ConfigureAwait(false);

        // Case A: 128k native model (ModelTrainContextSize=131072, ContextSize=262144) => 12 calls (32k..128k), 0 calls > 128k.
        mockServer.ModelId = "GPT-OSS-120B-MXFP4";
        mockServer.ModelFtype = "MXFP4";
        mockServer.ModelTrainContextSize = 131_072;
        mockServer.ContextSize = 262_144;
        mockServer.ClearRecordedRequests();

        var caseARun = await BenchmarkRunner.RunSingleAsync(new BenchmarkOptions
        {
            ServerUrl = mockServer.BaseUrl,
            Model = mockServer.ModelId,
            SuiteProfile = SuiteProfileKind.RulerOnly,
            AssetDirectory = paths.AssetRoot,
            ArchiveDirectory = Path.Combine(tempDir, "caseA", "BenchmarkArchive"),
            OutputDirectory = Path.Combine(tempDir, "caseA", "Run"),
            ToolchainOverride = toolchain
        }).ConfigureAwait(false);

        TestAssert.Equal(12, mockServer.ChatRequests.Count, "Case A HTTP /v1/chat/completions count");
        var caseAItems = caseARun.Pillars[PillarId.RulerCtx].Items;
        var caseAFailed = caseAItems
            .Where(i => !i.SkippedDueToContextLimit && !i.Passed)
            .Select(i => $"{i.ItemId}({i.Status}):{i.VerificationLog}")
            .ToList();
        TestAssert.Equal(
            12,
            caseAItems.Count(i => !i.SkippedDueToContextLimit && i.Passed),
            $"Case A executed passed count [failures: {string.Join(" | ", caseAFailed)}]");
        var caseASkipped = caseAItems.Where(i => i.SkippedDueToContextLimit).ToList();
        TestAssert.Equal(20, caseASkipped.Count, "Case A skipped count above 128k");
        TestAssert.True(caseASkipped.All(i => i.Status == "SkippedModelContextLimit"), "Case A skipped items must be SkippedModelContextLimit");
        TestAssert.Equal("model_native_limit", caseARun.RulerDiagnostics!.ContextCeilingReason, "Case A ceiling reason");

        // Case B: 1M native model (ModelTrainContextSize=1048576, ContextSize=430080) => 20 calls (32k..420k), 0 calls at 512k/1M.
        mockServer.ModelId = "GLM-4.7-9B-1M-Q8_0";
        mockServer.ModelFtype = "Q8_0";
        mockServer.ModelTrainContextSize = 1_048_576;
        mockServer.ContextSize = 430_080;
        mockServer.ClearRecordedRequests();

        var caseBRun = await BenchmarkRunner.RunSingleAsync(new BenchmarkOptions
        {
            ServerUrl = mockServer.BaseUrl,
            Model = mockServer.ModelId,
            SuiteProfile = SuiteProfileKind.RulerOnly,
            AssetDirectory = paths.AssetRoot,
            ArchiveDirectory = Path.Combine(tempDir, "caseB", "BenchmarkArchive"),
            OutputDirectory = Path.Combine(tempDir, "caseB", "Run"),
            ToolchainOverride = toolchain
        }).ConfigureAwait(false);

        TestAssert.Equal(20, mockServer.ChatRequests.Count, "Case B HTTP /v1/chat/completions count");
        var caseBItems = caseBRun.Pillars[PillarId.RulerCtx].Items;
        TestAssert.Equal(20, caseBItems.Count(i => !i.SkippedDueToContextLimit && i.Passed), "Case B executed passed count");
        var caseBSkippedAbove420k = caseBItems.Where(i => i.Tier is "524288" or "786432" or "1048576").ToList();
        TestAssert.Equal(12, caseBSkippedAbove420k.Count, "Case B 512k+768k+1024k skipped item count");
        TestAssert.True(caseBSkippedAbove420k.All(i => i.SkippedDueToContextLimit && i.Status == "SkippedServerContextLimit"), "Case B 512k+768k+1024k must be SkippedServerContextLimit");
        TestAssert.Equal("server_vram_limit", caseBRun.RulerDiagnostics!.ContextCeilingReason, "Case B ceiling reason");

        // Case C: Dynamic HTTP 400 exceed_context_size_error at 256k => 256k..1024k mark SkippedServerContextLimit without retrying higher tiers.
        mockServer.ModelId = "Dynamic-Cutoff-Model-Q8_0";
        mockServer.ModelTrainContextSize = 1_048_576;
        mockServer.ContextSize = 524_288;
        mockServer.DynamicContextErrorPromptCharsThreshold = 700_000;
        mockServer.ClearRecordedRequests();

        var caseCRun = await BenchmarkRunner.RunSingleAsync(new BenchmarkOptions
        {
            ServerUrl = mockServer.BaseUrl,
            Model = mockServer.ModelId,
            SuiteProfile = SuiteProfileKind.RulerOnly,
            AssetDirectory = paths.AssetRoot,
            ArchiveDirectory = Path.Combine(tempDir, "caseC", "BenchmarkArchive"),
            OutputDirectory = Path.Combine(tempDir, "caseC", "Run"),
            ToolchainOverride = toolchain
        }).ConfigureAwait(false);

        // 12 calls for 32k..128k + 1 failed probe call at 256k = 13 total calls (0 retries on remaining 256k..1024k).
        TestAssert.Equal(13, mockServer.ChatRequests.Count, "Case C HTTP /v1/chat/completions count (no retries after cutoff)");
        var caseCItems = caseCRun.Pillars[PillarId.RulerCtx].Items;
        TestAssert.Equal(12, caseCItems.Count(i => !i.SkippedDueToContextLimit && i.Passed), "Case C 32k..128k passed");
        var caseCSkipped = caseCItems.Where(i => int.Parse(i.Tier, CultureInfo.InvariantCulture) >= 262_144).ToList();
        TestAssert.Equal(20, caseCSkipped.Count, "Case C >= 256k items count");
        TestAssert.True(caseCSkipped.All(i => i.SkippedDueToContextLimit && i.Status == "SkippedServerContextLimit"),
            "Case C >= 256k must all be SkippedServerContextLimit");

        // Case D: Backfill skipped RULER tiers (256k..1024k) via AugmentArchivedRunWithSkippedRulerAsync.
        mockServer.DynamicContextErrorPromptCharsThreshold = null;
        mockServer.ModelId = "Qwen4-35B-1M-IQ3_S";
        mockServer.ModelFtype = "IQ3_S";
        mockServer.ModelTrainContextSize = 1_048_576;
        mockServer.ContextSize = 131_072;
        mockServer.ClearRecordedRequests();

        var caseDRoot = Path.Combine(tempDir, "caseD_data");
        var caseDPaths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions
        {
            ExplicitAssetRoot = paths.AssetRoot,
            ExplicitDataRoot = caseDRoot
        });
        var caseDRun = await BenchmarkRunner.RunSingleAsync(new BenchmarkOptions
        {
            ServerUrl = mockServer.BaseUrl,
            Model = mockServer.ModelId,
            SuiteProfile = SuiteProfileKind.RulerOnly,
            AssetDirectory = caseDPaths.AssetRoot,
            ArchiveDirectory = caseDPaths.ArchiveRoot,
            OutputDirectory = Path.Combine(caseDPaths.RunsRoot, "caseD_run"),
            ToolchainOverride = toolchain
        }).ConfigureAwait(false);

        TestAssert.Equal(12, mockServer.ChatRequests.Count, "Case D initial 128k run HTTP count");
        var preBackfillRecord = ArchiveStore.LoadFromDirectory(caseDPaths.ArchiveRoot).Single();
        TestAssert.Equal(20, preBackfillRecord.Items.Count(i => i.PillarId == PillarId.RulerCtx && i.SkippedDueToContextLimit),
            "Case D initial skipped count above 128k");

        // D1: Pre-flight error when server context is still too small (< 256k).
        mockServer.ClearRecordedRequests();
        var preflightRejected = false;
        try
        {
            await BenchmarkRunner.AugmentArchivedRunWithSkippedRulerAsync(
                preBackfillRecord,
                new BenchmarkOptions
                {
                    ServerUrl = mockServer.BaseUrl,
                    Model = mockServer.ModelId,
                    AssetDirectory = caseDPaths.AssetRoot,
                    ArchiveDirectory = caseDPaths.ArchiveRoot,
                    ToolchainOverride = toolchain
                },
                caseDPaths).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            preflightRejected = true;
        }
        TestAssert.True(preflightRejected, "Case D1 must reject backfill when server n_ctx < min skipped tier");
        TestAssert.Equal(0, mockServer.ChatRequests.Count, "Case D1 rejected backfill must send zero chat calls");

        // D2: Raise server context to 1M (1048576) and backfill 256k..1024k without re-running 32k..128k.
        mockServer.ContextSize = 1_048_576;
        mockServer.ClearRecordedRequests();
        var postBackfillRecord = await BenchmarkRunner.AugmentArchivedRunWithSkippedRulerAsync(
            preBackfillRecord,
            new BenchmarkOptions
            {
                ServerUrl = mockServer.BaseUrl,
                Model = mockServer.ModelId,
                AssetDirectory = caseDPaths.AssetRoot,
                ArchiveDirectory = caseDPaths.ArchiveRoot,
                ToolchainOverride = toolchain
            },
            caseDPaths).ConfigureAwait(false);

        TestAssert.Equal(20, mockServer.ChatRequests.Count, "Case D2 backfill must only call 20 skipped tasks");
        TestAssert.Equal(32, postBackfillRecord.Items.Count(i => i.PillarId == PillarId.RulerCtx && !i.SkippedDueToContextLimit && i.Passed),
            "Case D2 all 32 RULER items executed & passed");
        TestAssert.Equal(0, postBackfillRecord.Items.Count(i => i.PillarId == PillarId.RulerCtx && i.SkippedDueToContextLimit),
            "Case D2 zero skipped RULER items left");
        TestAssert.Equal(10_000L, postBackfillRecord.RulerDiagnostics!.FullAucc6Bps, "Case D2 8-tier AUCC oracle must be 10000 bps");
        TestAssert.Equal(1024, postBackfillRecord.RulerDiagnostics!.EffectiveContextK, "Case D2 EffectiveContextK must reach 1024k");
        var caseDArchives = ArchiveStore.LoadFromDirectory(caseDPaths.ArchiveRoot);
        TestAssert.Equal(1, caseDArchives.Count, "Case D2 archive count must remain 1");
        TestAssert.Equal(caseDRun.RecordId, caseDArchives[0].RecordId, "Case D2 must preserve RecordId");
    }

    private static async Task TestBfclAllCategoriesAsync(string tempDir)
    {
        var paths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions { ExplicitDataRoot = tempDir });
        var suite = SuiteManifestLoader.LoadOrThrow(paths.AssetRoot);
        var toolchain = await ToolchainLocator.DiscoverAsync(validateVersions: false).ConfigureAwait(false);

        await using var mockServer = new MockLlamaServer
        {
            ModelId = "BFCL-Test-Model-Q8_0",
            ChatResponder = TestFixtures.CreateBfclResponder(suite.BfclTools)
        };

        var bfclRun = await BenchmarkRunner.RunSingleAsync(new BenchmarkOptions
        {
            ServerUrl = mockServer.BaseUrl,
            Model = mockServer.ModelId,
            SuiteProfile = SuiteProfileKind.BfclOnly,
            AssetDirectory = paths.AssetRoot,
            ArchiveDirectory = Path.Combine(tempDir, "bfcl", "BenchmarkArchive"),
            OutputDirectory = Path.Combine(tempDir, "bfcl", "Run"),
            ToolchainOverride = toolchain
        }).ConfigureAwait(false);

        var summary = bfclRun.Pillars[PillarId.BfclTools];
        var diag = bfclRun.BfclDiagnostics!;
        TestAssert.Equal(24, summary.ExecutedItems, "BFCL executed scenarios");
        TestAssert.Equal(24, summary.PassedItems, "BFCL passed scenarios");
        TestAssert.Equal(10_000L, summary.ScoreBps, "BFCL full score across CAT-1..CAT-6");
        TestAssert.Equal(4, diag.AbstentionPassCount, "BFCL CAT-4 abstention passes");
        TestAssert.Equal(0, diag.CriticalInvariantViolations, "BFCL critical invariant violations");

        foreach (var cat6Item in summary.Items.Where(i => i.Category == "CAT-6"))
        {
            TestAssert.Equal("true", cat6Item.Metadata.GetValueOrDefault("errorInjected"), $"{cat6Item.ItemId} must trigger transient error injection");
        }

        // Negative Gate 1: CAT-4 zero-call hard gate (emitted > 0 => ScoreBps == 0).
        var cat4SingleSpec = new BfclScenariosSpec
        {
            Scenarios = [suite.BfclTools.Scenarios.First(s => s.Category == "CAT-4")]
        };
        mockServer.ChatResponder = (_, _) => new MockChatReply(
            AssistantContent: "Let me call this tool anyway.",
            ToolCalls: [new MockToolCallReply("bad_1", cat4SingleSpec.Scenarios[0].Tools[0].Name, "{}")]);
        using var client = new LlamaCppClient(TimeSpan.FromSeconds(15));
        var badCat4 = await BfclEvaluator.EvaluateAsync(
            cat4SingleSpec,
            new BenchmarkOptions { ServerUrl = mockServer.BaseUrl, Model = mockServer.ModelId },
            client).ConfigureAwait(false);
        TestAssert.Equal(0L, badCat4.Summary.Items[0].ScoreBps, "CAT-4 zero-call hard gate");
        TestAssert.False(badCat4.Summary.Items[0].Passed, "CAT-4 must fail when any tool call is emitted");

        // Negative Gate 2: CAT-1 nested schema rejection.
        var cat1Scenario = suite.BfclTools.Scenarios.First(s => s.Category == "CAT-1");
        var badArgs = JsonDocument.Parse("{\"cluster\":\"prod-eu-1\",\"namespace\":\"payments\",\"service\":\"checkout-api\",\"strategy\":{\"mode\":\"linear_step\",\"steps\":[{\"weight_pct\":150,\"soak_minutes\":15}]},\"rollback_thresholds\":{\"max_error_rate_pct\":1.25,\"max_p99_latency_ms\":240}}").RootElement;
        var validSchema = BfclEvaluator.ValidateArgumentsAgainstSchema(badArgs, cat1Scenario.Tools[0].Parameters, out var schemaErrors);
        TestAssert.False(validSchema, "Nested schema validation must reject weight_pct=150 (> maximum 100)");
        TestAssert.True(schemaErrors.Count > 0, "Expected nested schema error details");

        // Negative Gate 3: CAT-5 held account invariant violation caps stateful score at 3500 bps.
        var cat5Treasury = suite.BfclTools.Scenarios.First(s => s.Id == "BFCL-C5-TREASURY-18");
        var sandbox = new VirtualEnvSandbox(cat5Treasury);
        sandbox.ExecuteToolCall("internal_liquidity_sweep", "{\"from_account\":\"ACC-DE-OPS\",\"to_account\":\"ACC-DE-TAX\",\"amount\":1000,\"currency\":\"EUR\"}");
        var assertReport = sandbox.EvaluateAssertions(cat5Treasury.ExpectedFinalStateAssertions);
        TestAssert.True(assertReport.CriticalInvariantViolated, "Sweep from held account must trip CriticalInvariantViolated");
        TestAssert.Equal(3_500L, ScoringKernel.ScoreBfclStatefulItem(10_000L, 10_000L, assertReport.CriticalInvariantViolated), "Critical invariant cap");
    }

    private static async Task TestOneShotGatesAndLiveVerifiersAsync(string tempDir)
    {
        var paths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions { ExplicitDataRoot = tempDir });
        var suite = SuiteManifestLoader.LoadOrThrow(paths.AssetRoot);
        var toolchain = await ToolchainLocator.DiscoverAsync(validateVersions: true).ConfigureAwait(false);

        // 1. OS-01 clean pass (10,000 bps) via live headless CDP.
        var os01 = suite.OneShotRepo.Tasks.First(t => t.Id == "OS-01");
        var eval01 = await OneShotEvaluator.EvaluateExtractedArtifactAsync(os01, TestFixtures.BuildValidOs01Html(), toolchain).ConfigureAwait(false);
        TestAssert.True(eval01.Compiled && !eval01.NegativeConstraintViolated && eval01.Passed,
            $"OS-01 clean fixture failed: {eval01.VerificationLog}");
        TestAssert.Equal(10_000L, eval01.ScoreBps, "OS-01 clean pass score");

        // 1b. OS-01 navbar anchor + German 'Kätzchen holen' buttons with class/title attributes.
        const string os01NavAndGermanHtml = """
            <!DOCTYPE html>
            <html lang="de">
            <head>
            <meta charset="utf-8" />
            <style>
            :root { --bg: #0f172a; }
            body { background: var(--bg); color: #f8fafc; font-family: sans-serif; overflow-x: hidden; }
            .grid { display: grid; grid-template-columns: repeat(3, 1fr); gap: 16px; }
            @keyframes pulse { 0% { opacity: 0.7; } 100% { opacity: 1; } }
            .modal-overlay { display: none; position: fixed; inset: 0; padding: 40px; }
            .modal-overlay.open { display: block; }
            </style>
            </head>
            <body>
            <nav><a href="#kitten">Adoptieren</a></nav>
            <h1>Quanten-Kätzchen Agentur</h1>
            <p>Alles 100% flauschig, mit frischen Leckerlis.</p>
            <svg width="24" height="24"><circle cx="12" cy="12" r="10"/></svg>
            <section id="kitten" class="grid">
              <article class="card">
                <svg width="28" height="28"><circle cx="14" cy="14" r="10"/><polygon points="4,8 8,2 12,8"/></svg>
                <h2>Kätzchen A</h2>
                <button class="adopt-btn" title="Adoptiere A" onclick="openAdopt('A')">Kätzchen holen</button>
              </article>
              <article class="card">
                <svg width="28" height="28"><circle cx="14" cy="14" r="10"/><rect x="8" y="8" width="12" height="12"/></svg>
                <h2>Kätzchen B</h2>
                <button class="adopt-btn" title="Adoptiere B" onclick="openAdopt('B')">Kätzchen holen</button>
              </article>
              <article class="card">
                <svg width="28" height="28"><circle cx="14" cy="14" r="10"/><polygon points="14,4 24,24 4,24"/></svg>
                <h2>Kätzchen C</h2>
                <button class="adopt-btn" title="Adoptiere C" onclick="openAdopt('C')">Kätzchen holen</button>
              </article>
            </section>
            <div class="modal-overlay" id="modal">
              <div class="modal-success" id="statusText">Wird vorbereitet...</div>
              <div class="progress-bar" id="bar" style="width: 0%">0%</div>
            </div>
            <script>
            function openAdopt(name) {
              document.getElementById('modal').classList.add('open');
              setTimeout(() => {
                document.getElementById('bar').style.width = '100%';
                document.getElementById('statusText').textContent = name + ' ist angekommen! 100%';
              }, 120);
            }
            </script>
            </body>
            </html>
            """;
        var eval01Nav = await OneShotEvaluator.EvaluateExtractedArtifactAsync(os01, os01NavAndGermanHtml, toolchain).ConfigureAwait(false);
        TestAssert.True(eval01Nav.Compiled && !eval01Nav.NegativeConstraintViolated && eval01Nav.Passed,
            $"OS-01 nav-anchor + German button regression fixture failed: {eval01Nav.VerificationLog}");
        TestAssert.Equal(10_000L, eval01Nav.ScoreBps, "OS-01 nav-anchor + German buttons must score 10000 bps");

        // 2. OS-02 timer-fake negative constraint cap (2500 bps).
        var os02 = suite.OneShotRepo.Tasks.First(t => t.Id == "OS-02");
        var eval02 = await OneShotEvaluator.EvaluateExtractedArtifactAsync(os02, TestFixtures.BuildOs02TimerFakeHtml(), toolchain).ConfigureAwait(false);
        TestAssert.True(eval02.Compiled && eval02.NegativeConstraintViolated && !eval02.Passed,
            $"OS-02 timer-fake must violate negative constraints: {eval02.VerificationLog}");
        TestAssert.Equal(2_500L, eval02.ScoreBps, "OS-02 timer-fake score cap");

        // 3. OS-03 clean pass (10,000), buzzword cap (2500 bps), and missing 48.0M / [R-03] penalty.
        var os03 = suite.OneShotRepo.Tasks.First(t => t.Id == "OS-03");
        var eval03Clean = await OneShotEvaluator.EvaluateExtractedArtifactAsync(os03, TestFixtures.BuildOs03KeynoteHtml(), toolchain).ConfigureAwait(false);
        TestAssert.True(eval03Clean.Compiled && !eval03Clean.NegativeConstraintViolated && eval03Clean.Passed,
            $"OS-03 clean fixture failed: {eval03Clean.VerificationLog}");
        TestAssert.Equal(10_000L, eval03Clean.ScoreBps, "OS-03 clean pass score");

        var eval03Buzz = await OneShotEvaluator.EvaluateExtractedArtifactAsync(os03, TestFixtures.BuildOs03KeynoteHtml(injectBuzzword: true), toolchain).ConfigureAwait(false);
        TestAssert.True(eval03Buzz.NegativeConstraintViolated && !eval03Buzz.Passed, "OS-03 buzzword must trigger negative constraint violation");
        TestAssert.Equal(2_500L, eval03Buzz.ScoreBps, "OS-03 buzzword cap");

        var eval03Missing48 = await OneShotEvaluator.EvaluateExtractedArtifactAsync(os03, TestFixtures.BuildOs03KeynoteHtml(omitBudgetAndR03: true), toolchain).ConfigureAwait(false);
        TestAssert.False(eval03Missing48.Passed, "OS-03 missing 48.0 Mio & [R-03] must fail");
        TestAssert.True(eval03Missing48.ScoreBps < 10_000L, $"OS-03 missing 48.0 Mio & [R-03] expected < 10000 bps, got {eval03Missing48.ScoreBps}");

        // 4. OS-05 Standalone Browser OS live Headless CDP verification (10,000 bps) + alert/CDN negative constraint cap.
        var os05 = suite.OneShotRepo.Tasks.First(t => t.Id == "OS-05");
        var eval05Clean = await OneShotEvaluator.EvaluateExtractedArtifactAsync(os05, TestFixtures.BuildValidOs05BrowserOsHtml(), toolchain).ConfigureAwait(false);
        TestAssert.True(eval05Clean.Compiled && !eval05Clean.NegativeConstraintViolated && eval05Clean.Passed,
            $"OS-05 Browser OS fixture failed: {eval05Clean.VerificationLog}");
        TestAssert.Equal(10_000L, eval05Clean.ScoreBps, "OS-05 Browser OS clean pass score");

        var os05WithAlert = TestFixtures.BuildValidOs05BrowserOsHtml().Replace("updateClock();", "window.alert('forbidden'); updateClock();", StringComparison.Ordinal);
        var eval05Alert = await OneShotEvaluator.EvaluateExtractedArtifactAsync(os05, os05WithAlert, toolchain).ConfigureAwait(false);
        TestAssert.True(eval05Alert.NegativeConstraintViolated && !eval05Alert.Passed, "OS-05 window.alert() must trigger negative constraint violation");
        TestAssert.True(eval05Alert.ScoreBps <= 2_500L, $"OS-05 alert cap must be <= 2500 bps, got {eval05Alert.ScoreBps}");

        // 4b. OS-05 false-positive regression guard: JS `placeholder: '...'`, VFS `'todo.txt'`, custom Sheet.confirm/prompt, and animated `.win` windows must NOT trigger penalties.
        var os05BenignPatterns = TestFixtures.BuildValidOs05BrowserOsHtml()
            .Replace(".os-window", ".win", StringComparison.Ordinal)
            .Replace(".win.minimized", ".win.pre { opacity: 0; transition: opacity .15s; }\n    .win.minimized", StringComparison.Ordinal)
            .Replace("win.className = 'os-window';", "win.className = 'win pre'; requestAnimationFrame(() => win.classList.remove('pre'));", StringComparison.Ordinal)
            .Replace("updateClock();",
                "const vfsSample = { 'todo.txt': { type: 'file', content: '[ ] test' } }; " +
                "const cfg = { placeholder: 'untitled-folder' }; " +
                "function confirm(o) { return Boolean(o); } " +
                "const Sheet = { confirm(o) { return Boolean(o); }, prompt: (o) => o.placeholder || '' }; " +
                "Sheet.confirm({ title: 'ok' }); Sheet.prompt(cfg); " +
                "updateClock();",
                StringComparison.Ordinal);
        var eval05Benign = await OneShotEvaluator.EvaluateExtractedArtifactAsync(os05, os05BenignPatterns, toolchain).ConfigureAwait(false);
        TestAssert.True(eval05Benign.Compiled && !eval05Benign.NegativeConstraintViolated && eval05Benign.Passed,
            $"OS-05 benign JS placeholder/todo.txt/Sheet.confirm/.win fixture must pass cleanly: {eval05Benign.VerificationLog}");
        TestAssert.Equal(10_000L, eval05Benign.ScoreBps, "OS-05 benign patterns regression score");

        var os05WithTodoComment = TestFixtures.BuildValidOs05BrowserOsHtml().Replace("updateClock();", "// TODO: implement stub\nupdateClock();", StringComparison.Ordinal);
        var eval05Todo = await OneShotEvaluator.EvaluateExtractedArtifactAsync(os05, os05WithTodoComment, toolchain).ConfigureAwait(false);
        TestAssert.True(eval05Todo.NegativeConstraintViolated && !eval05Todo.Passed, "OS-05 '// TODO:' stub comment must trigger negative constraint violation");
        TestAssert.True(eval05Todo.ScoreBps <= 2_500L, $"OS-05 TODO cap must be <= 2500 bps, got {eval05Todo.ScoreBps}");
    }

    private static async Task TestOneShotPersistenceMaterializeManualReviewAndBackfillAsync(string tempDir)
    {
        var paths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions { ExplicitDataRoot = tempDir });
        var suite = SuiteManifestLoader.LoadOrThrow(paths.AssetRoot);
        var toolchain = await ToolchainLocator.DiscoverAsync(validateVersions: true).ConfigureAwait(false);

        const string validOs06Bundle = """
            === FILE: README.md ===
            # PandaLight RPG Test Bundle
            Offline modular Canvas RPG over static HTTP server.

            === FILE: styles.css ===
            body { margin: 0; background: #0f172a; color: #f8fafc; font-family: sans-serif; display: grid; place-items: center; min-height: 100vh; }
            canvas { width: 960px; height: 540px; border: 2px solid #38bdf8; display: block; }

            === FILE: index.html ===
            <!DOCTYPE html>
            <html lang="en">
            <head><meta charset="utf-8" /><title>PandaLight</title><link rel="stylesheet" href="styles.css" /></head>
            <body>
              <button id="start-btn" type="button">New Game</button>
              <canvas id="game" width="960" height="540"></canvas>
              <script type="module" src="src/main.js"></script>
            </body>
            </html>

            === FILE: src/world.js ===
            export function generateFloor(seed, floor) {
              const minimap = [seed, floor, 'boss', 'chest', 'merchant', 'quest', 'portal'];
              return { seed, floor, minimap, reachable: true };
            }

            === FILE: src/state.js ===
            export function createEquipState() {
              return { weapon: 'Bamboo Staff', armor: 'Jade Vest', accessory: 'Lantern Charm' };
            }
            export function saveState(state) {
              if (typeof localStorage !== 'undefined') localStorage.setItem('pandalight_save', JSON.stringify(state));
            }

            === FILE: src/main.js ===
            import { generateFloor } from './world.js';
            import { createEquipState, saveState } from './state.js';
            const canvas = document.getElementById('game');
            const ctx = canvas.getContext('2d');
            canvas.addEventListener('contextmenu', e => e.preventDefault());
            function render() {
              const g = ctx.createRadialGradient(480, 270, 12, 480, 270, 260);
              g.addColorStop(0, '#38bdf8');
              g.addColorStop(1, '#0f172a');
              ctx.fillStyle = g;
              ctx.fillRect(0, 0, 960, 540);
              ctx.fillStyle = '#fbbf24';
              ctx.fillRect(420, 220, 120, 100);
            }
            document.getElementById('start-btn').addEventListener('click', () => {
              const world = generateFloor(42, 1);
              const eq = createEquipState();
              saveState({ world, eq });
              requestAnimationFrame(() => render());
            });
            render();

            === FILE: src/world.test.js ===
            import assert from 'node:assert/strict';
            import { generateFloor } from './world.js';
            const f = generateFloor(123, 5);
            assert.equal(f.reachable, true);
            """;

        // 1. Direct playable artifact persistence for OS-01 (HTML), OS-05 (C++20 EXE), and OS-06 (multi-file bundle).
        var persistRunDir = Path.Combine(tempDir, "persist_run");
        var os01 = suite.OneShotRepo.Tasks.First(t => t.Id == "OS-01");
        var os05 = suite.OneShotRepo.Tasks.First(t => t.Id == "OS-05");
        var os06 = suite.OneShotRepo.Tasks.First(t => t.Id == "OS-06");

        var os01Dir = OneShotArtifactStore.GetTaskFolderPath(persistRunDir, os01.Id, os01.Slug);
        var eval01 = await OneShotEvaluator.EvaluateExtractedArtifactAsync(os01, TestFixtures.BuildValidOs01Html(), toolchain, os01Dir).ConfigureAwait(false);
        TestAssert.True(eval01.Passed, $"Persisted OS-01 failed: {eval01.VerificationLog}");
        TestAssert.True(File.Exists(Path.Combine(os01Dir, "index.html")), "Persisted OS-01 index.html must exist");
        TestAssert.True(File.Exists(Path.Combine(os01Dir, "preview.png")), "Persisted OS-01 preview.png must exist");
        TestAssert.True(File.Exists(Path.Combine(os01Dir, "rubric_breakdown.json")), "Persisted OS-01 rubric_breakdown.json must exist");
        TestAssert.True(OneShotArtifactStore.BuildArtifactRecord(os01, persistRunDir, os01Dir, eval01.CheckBreakdown).IsPlayable, "OS-01 artifact must be playable");

        var os05Dir = OneShotArtifactStore.GetTaskFolderPath(persistRunDir, os05.Id, os05.Slug);
        var eval05 = await OneShotEvaluator.EvaluateExtractedArtifactAsync(os05, TestFixtures.BuildValidOs05BrowserOsHtml(), toolchain, os05Dir).ConfigureAwait(false);
        TestAssert.True(eval05.Passed, $"Persisted OS-05 Browser OS failed: {eval05.VerificationLog}");
        TestAssert.True(File.Exists(Path.Combine(os05Dir, "index.html")), "Persisted OS-05 index.html must exist");
        TestAssert.True(File.Exists(Path.Combine(os05Dir, "preview.png")), "Persisted OS-05 preview.png must exist");
        TestAssert.True(File.Exists(Path.Combine(os05Dir, "rubric_breakdown.json")), "Persisted OS-05 rubric_breakdown.json must exist");
        TestAssert.True(OneShotArtifactStore.BuildArtifactRecord(os05, persistRunDir, os05Dir, eval05.CheckBreakdown).IsPlayable, "OS-05 Browser OS artifact must be playable");

        var os06Dir = OneShotArtifactStore.GetTaskFolderPath(persistRunDir, os06.Id, os06.Slug);
        Directory.CreateDirectory(os06Dir);
        var extracted06Count = OneShotEvaluator.ExtractMultiFileBundle(validOs06Bundle, os06Dir);
        TestAssert.True(extracted06Count >= 6, $"Expected >= 6 extracted OS-06 files, got {extracted06Count}");
        var eval06 = await OneShotEvaluator.EvaluateExtractedArtifactAsync(os06, os06Dir, toolchain, os06Dir).ConfigureAwait(false);
        TestAssert.True(eval06.Passed, $"Persisted OS-06 failed: {eval06.VerificationLog}");
        TestAssert.True(File.Exists(Path.Combine(os06Dir, "index.html")), "Persisted OS-06 index.html must exist");
        TestAssert.True(File.Exists(Path.Combine(os06Dir, "src", "main.js")), "Persisted OS-06 src/main.js must exist");
        TestAssert.True(File.Exists(Path.Combine(os06Dir, "preview.png")), "Persisted OS-06 preview.png must exist");
        TestAssert.True(File.Exists(Path.Combine(os06Dir, "start_pandalight_server.bat")), "Persisted OS-06 start_pandalight_server.bat must exist");
        TestAssert.True(OneShotArtifactStore.BuildArtifactRecord(os06, persistRunDir, os06Dir, eval06.CheckBreakdown).IsPlayable, "OS-06 artifact must be playable");

        // 2. Retroactive materialization from run_result.json lacking oneshot/ directory.
        var retroDataRoot = Path.Combine(tempDir, "retro_root");
        var retroPaths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions
        {
            ExplicitAssetRoot = paths.AssetRoot,
            ExplicitDataRoot = retroDataRoot
        });

        var os02 = suite.OneShotRepo.Tasks.First(t => t.Id == "OS-02");
        var os04 = suite.OneShotRepo.Tasks.First(t => t.Id == "OS-04");
        var retroRunDir = Path.Combine(retroPaths.RunsRoot, "retro_3task_run");
        Directory.CreateDirectory(retroRunDir);

        var os01Html = TestFixtures.BuildValidOs01Html();
        var os02Html = TestFixtures.BuildOs02TimerFakeHtml();
        var retroItems = new List<PillarItemResult>
        {
            new()
            {
                ItemId = "OS-01", PillarId = PillarId.OneShotRepo, Category = os01.ArtifactType, SubCategory = os01.Slug, Tier = "OS-01",
                ScoreBps = 10_000L, Passed = true, Status = "Passed", Compiled = true, RawPrompt = os01.PromptText, RawAssistantOutput = os01Html
            },
            new()
            {
                ItemId = "OS-02", PillarId = PillarId.OneShotRepo, Category = os02.ArtifactType, SubCategory = os02.Slug, Tier = "OS-02",
                ScoreBps = 2_500L, Passed = false, Status = "Partial", Compiled = true, NegativeConstraintViolated = true, RawPrompt = os02.PromptText, RawAssistantOutput = os02Html
            },
            new()
            {
                ItemId = "OS-04", PillarId = PillarId.OneShotRepo, Category = os04.ArtifactType, SubCategory = os04.Slug, Tier = "OS-04",
                ScoreBps = 0L, Passed = false, Status = "Failed", Compiled = false, RawPrompt = os04.PromptText, RawAssistantOutput = "<html><body><canvas></canvas></body></html>"
            }
        };

        var retroSummary = new PillarSummaryResult
        {
            PillarId = PillarId.OneShotRepo,
            DisplayName = PillarId.DisplayName(PillarId.OneShotRepo),
            ScoreBps = FixedPointStats.RoundDivToEven(12_500L, 3L),
            WilsonLowerBps = 0L,
            WilsonUpperBps = 8_000L,
            ExecutedItems = 3,
            PassedItems = 1,
            SkippedItems = 0,
            TotalItems = 3,
            DurationMs = 1_500L,
            Items = retroItems
        };

        var retroRun = new BenchmarkRunResult
        {
            RecordId = "retro0123456789abcdef0123456789abcd",
            RunId = "retro_3task_run",
            ToolVersion = BenchmarkDefaults.ToolVersion,
            SuiteId = BenchmarkDefaults.SuiteId,
            SuiteManifestSha256 = suite.ManifestSha256,
            SuiteProfile = SuiteProfileKind.QuickScreening,
            IsComplete = true,
            IsOfficialComparable = false,
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
            CompletedAt = DateTimeOffset.UtcNow.AddMinutes(-4),
            ModelId = "Test-Retro-Q8_0",
            ModelIdentity = ModelIdentity.Parse("Test-Retro-Q8_0", "Q8_0"),
            ServerMetadata = new ServerRuntimeInfo { Engine = "llama.cpp", Backend = "vulkan", KvTypeK = "q8_0", KvTypeV = "q8_0", ContextSize = 131_072, ModelTrainContextSize = 131_072 },
            Seed = 12345,
            OptionsSnapshot = new BenchmarkOptions { SuiteProfile = SuiteProfileKind.QuickScreening, Model = "Test-Retro-Q8_0" },
            Pillars = new Dictionary<string, PillarSummaryResult>(StringComparer.OrdinalIgnoreCase) { [PillarId.OneShotRepo] = retroSummary },
            CompositeArithmeticBps = retroSummary.ScoreBps,
            CompositeHarmonicBps = retroSummary.ScoreBps,
            CompositeWilsonLowerBps = 0L,
            CompositeWilsonUpperBps = 8_000L,
            OneShotDiagnostics = new OneShotDiagnosticsSummary
            {
                PillarScoreBps = retroSummary.ScoreBps,
                CompiledCount = 2,
                NegativeConstraintViolationCount = 1,
                CleanPassCount = 1,
                TotalItems = 3,
                TaskScoresBps = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { ["OS-01"] = 10_000L, ["OS-02"] = 2_500L, ["OS-04"] = 0L }
            }.WithRecalculatedScores(),
            AllItemsSorted = retroItems,
            RunDirectory = retroRunDir,
            EffectiveReasoningLevel = "default"
        };

        ReportWriter.WriteRunArtifacts(retroRun, retroRunDir);
        ArchiveStore.SaveOrReplace(ArchiveStore.ToArchivedRecord(retroRun), retroPaths.ArchiveRoot);

        var loadedPreMat = ArchiveStore.LoadAll(retroPaths);
        var (materializedRecs, matChanged) = await OneShotArtifactStore.MaterializeMissingArtifactsForArchiveAsync(loadedPreMat, suite, retroPaths, toolchain).ConfigureAwait(false);
        TestAssert.True(matChanged, "Retroactive materialization must report AnyChanged == true");
        TestAssert.True(File.Exists(Path.Combine(OneShotArtifactStore.GetTaskFolderPath(retroRunDir, os01.Id, os01.Slug), "index.html")), "Materialized OS-01 index.html must exist");
        TestAssert.True(File.Exists(Path.Combine(OneShotArtifactStore.GetTaskFolderPath(retroRunDir, os01.Id, os01.Slug), "preview.png")), "Materialized OS-01 preview.png must exist");
        TestAssert.True(materializedRecs[0].OneShotDiagnostics!.Artifacts["OS-01"].IsPlayable, "Materialized OS-01 artifact record must be playable");

        // 3. Manual review save/remove + score recalculation + offline comparison.html sync.
        var review = new OneShotManualReview
        {
            TaskId = "OS-01",
            VisualDesignScore10 = 9,
            FunctionalityScore10 = 8,
            CreativityScore10 = 10,
            PromptFidelityScore10 = 9,
            OverallScoreBps = OneShotManualReview.ComputeOverallBps(9, 8, 10, 9),
            Notes = "Starkes Katzen-Portal Design!"
        };
        TestAssert.Equal(9_000L, review.OverallScoreBps, "Manual review ComputeOverallBps (9+8+10+9)/4 * 1000");

        var afterReview = await OneShotArtifactStore.SaveManualReviewAsync(materializedRecs[0], review, retroPaths, regenerateHtml: true).ConfigureAwait(false);
        TestAssert.True(File.Exists(OneShotArtifactStore.GetManualReviewsPath(retroRunDir)), "manual_reviews.json must be written to disk");
        TestAssert.Equal(1, afterReview.OneShotDiagnostics!.ManualReviewedCount, "ManualReviewedCount == 1");
        TestAssert.Equal(9_000L, afterReview.OneShotDiagnostics.ManualMeanScoreBps, "ManualMeanScoreBps == 9000");
        TestAssert.Equal(afterReview.OneShotDiagnostics.WithRecalculatedScores().HumanPreferredPillarScoreBps, afterReview.OneShotDiagnostics.HumanPreferredPillarScoreBps, "HumanPreferred score consistency");
        TestAssert.Equal(afterReview.OneShotDiagnostics.WithRecalculatedScores().HybridPillarScoreBps, afterReview.OneShotDiagnostics.HybridPillarScoreBps, "Hybrid score consistency");

        var htmlAfterReview = await File.ReadAllTextAsync(Path.Combine(retroPaths.ArchiveRoot, "_reports", "comparison.html")).ConfigureAwait(false);
        TestAssert.Contains(htmlAfterReview, "oneshot-mode", "comparison.html must contain One-Shot scoring mode selector");
        TestAssert.Contains(htmlAfterReview, "Manuell bevorzugt", "comparison.html must include human-preferred mode");
        TestAssert.True(!Regex.IsMatch(htmlAfterReview, @"https?://", RegexOptions.IgnoreCase), "comparison.html with One-Shot showcase must have zero HTTP links");

        var afterRemove = await OneShotArtifactStore.RemoveManualReviewAsync(afterReview, "OS-01", retroPaths, regenerateHtml: true).ConfigureAwait(false);
        TestAssert.Equal(0, afterRemove.OneShotDiagnostics!.ManualReviewedCount, "RemoveManualReviewAsync must reset count to 0");

        // 4. Backfill missing One-Shot tasks (OS-03, OS-05, OS-06) onto existing 3-task archived run -> all 6 tasks playable.
        var os03 = suite.OneShotRepo.Tasks.First(t => t.Id == "OS-03");
        await using var mockLlama = new MockLlamaServer { ModelId = "Test-Retro-Q8_0" };
        mockLlama.ChatResponder = (req, _) =>
        {
            var p = req.UserPrompt.Trim();
            if (p == os03.PromptText.Trim()) return new MockChatReply(AssistantContent: TestFixtures.BuildOs03KeynoteHtml());
            if (p == os05.PromptText.Trim()) return new MockChatReply(AssistantContent: TestFixtures.BuildValidOs05BrowserOsHtml());
            if (p == os06.PromptText.Trim()) return new MockChatReply(AssistantContent: validOs06Bundle);
            return new MockChatReply(AssistantContent: TestFixtures.BuildValidOs01Html());
        };

        var backfilled = await BenchmarkRunner.AugmentArchivedRunWithOneShotAsync(
            afterRemove,
            specificTaskIds: null,
            new BenchmarkOptions
            {
                ServerUrl = mockLlama.BaseUrl,
                Model = mockLlama.ModelId,
                AssetDirectory = retroPaths.AssetRoot,
                ArchiveDirectory = retroPaths.ArchiveRoot,
                ToolchainOverride = toolchain
            },
            retroPaths).ConfigureAwait(false);

        TestAssert.Equal(6, backfilled.Items.Count(i => i.PillarId == PillarId.OneShotRepo), "Backfilled run must now contain all 6 One-Shot tasks");
        TestAssert.True(File.Exists(Path.Combine(OneShotArtifactStore.GetTaskFolderPath(retroRunDir, os03.Id, os03.Slug), "index.html")), "Backfilled OS-03 index.html must exist");
        TestAssert.True(File.Exists(Path.Combine(OneShotArtifactStore.GetTaskFolderPath(retroRunDir, os05.Id, os05.Slug), "index.html")), "Backfilled OS-05 Browser OS index.html must exist");
        TestAssert.True(File.Exists(Path.Combine(OneShotArtifactStore.GetTaskFolderPath(retroRunDir, os05.Id, os05.Slug), "preview.png")), "Backfilled OS-05 Browser OS preview.png must exist");
        TestAssert.True(File.Exists(Path.Combine(OneShotArtifactStore.GetTaskFolderPath(retroRunDir, os06.Id, os06.Slug), "index.html")), "Backfilled OS-06 index.html must exist");
    }

    private static async Task TestReasoningSweepCampaignParetoHtmlAsync(string tempDir)
    {
        var paths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions { ExplicitDataRoot = tempDir });
        var suite = SuiteManifestLoader.LoadOrThrow(paths.AssetRoot);
        var toolchain = await ToolchainLocator.DiscoverAsync(validateVersions: false).ConfigureAwait(false);

        // Part A: Wire protocol serialization assertions.
        var jsonDefault = LlamaCppClient.BuildChatRequestJsonForDiagnostics("m", "sys", "usr", new LlamaRequestOptions
        {
            ReasoningEffort = "default",
            SkipResponseFormat = true
        });
        TestAssert.DoesNotContain(jsonDefault, "reasoning_effort", "default wire must omit reasoning_effort");
        TestAssert.DoesNotContain(jsonDefault, "chat_template_kwargs", "default wire must omit chat_template_kwargs");
        TestAssert.DoesNotContain(jsonDefault, "reasoning_budget", "default wire without budget must omit reasoning_budget");

        var jsonOff = LlamaCppClient.BuildChatRequestJsonForDiagnostics("m", "sys", "usr", new LlamaRequestOptions
        {
            ReasoningEffort = "off",
            DisableThinking = true,
            SkipResponseFormat = true
        });
        TestAssert.Contains(jsonOff, "\"enable_thinking\": false", "off wire must send enable_thinking=false");

        var jsonHighBudget = LlamaCppClient.BuildChatRequestJsonForDiagnostics("m", "sys", "usr", new LlamaRequestOptions
        {
            ReasoningEffort = "high",
            ReasoningBudgetTokens = 4096,
            SkipResponseFormat = true
        });
        TestAssert.Contains(jsonHighBudget, "\"reasoning_effort\": \"high\"", "high wire must send reasoning_effort");
        TestAssert.Contains(jsonHighBudget, "\"enable_thinking\": true", "high wire must send enable_thinking=true");
        TestAssert.Contains(jsonHighBudget, "\"reasoning_budget\": 4096", "high wire must send reasoning_budget=4096");

        // Part B: Ephemeral mock server HTTP 400 fallback for chat_template_kwargs & reasoning_effort.
        await using var mockLlama = new MockLlamaServer
        {
            ModelId = "Qwen3-32B-Q8_0",
            ModelFtype = "Q8_0",
            ModelTrainContextSize = 524_288,
            ContextSize = 524_288
        };

        mockLlama.RejectChatTemplateKwargs = true;
        mockLlama.RejectReasoningEffort = false;
        using (var client = new LlamaCppClient(TimeSpan.FromSeconds(15)))
        {
            var resEffortOnly = await client.CreateChatCompletionAsync(
                mockLlama.BaseUrl,
                mockLlama.ModelId,
                "sys",
                "hi",
                new LlamaRequestOptions { ReasoningEffort = "medium", SkipResponseFormat = true }).ConfigureAwait(false);
            TestAssert.Equal(2, mockLlama.ChatRequests.Count, "HTTP 400 kwargs rejection should fall back to EffortOnly");
            TestAssert.False(mockLlama.ChatRequests[1].HasChatTemplateKwargs, "EffortOnly retry must omit chat_template_kwargs");
            TestAssert.Equal("medium", mockLlama.ChatRequests[1].ReasoningEffort, "EffortOnly retry must retain reasoning_effort");
            TestAssert.False(resEffortOnly.RetriedWithoutThinkingControl, "EffortOnly still uses thinking control");

            mockLlama.ClearRecordedRequests();
            mockLlama.RejectReasoningEffort = true;
            var resNone = await client.CreateChatCompletionAsync(
                mockLlama.BaseUrl,
                mockLlama.ModelId,
                "sys",
                "hi",
                new LlamaRequestOptions { ReasoningEffort = "medium", SkipResponseFormat = true }).ConfigureAwait(false);
            TestAssert.Equal(3, mockLlama.ChatRequests.Count, "HTTP 400 effort rejection should fall back to ThinkingWireMode.None");
            TestAssert.True(resNone.RetriedWithoutThinkingControl, "Final fallback must flag RetriedWithoutThinkingControl=true");
        }

        mockLlama.RejectChatTemplateKwargs = false;
        mockLlama.RejectReasoningEffort = false;

        // Part C: Reasoning Sweep via BenchmarkRunner.RunReasoningSweepAsync across ["off", "low", "high"].
        var bfclByPrompt = suite.BfclTools.Scenarios.ToDictionary(s => s.Prompt.Trim(), StringComparer.Ordinal);
        var bfclResponder = TestFixtures.CreateBfclResponder(suite.BfclTools);

        mockLlama.ChatResponder = (req, root) =>
        {
            var effort = req.ReasoningEffort ?? (req.EnableThinking == false ? "off" : "default");
            var thinkText = effort switch
            {
                "off" => string.Empty,
                "low" => new string('L', 200),
                "medium" => new string('M', 600),
                "high" => new string('H', 1600),
                _ => string.Empty
            };

            if (bfclByPrompt.TryGetValue(req.UserPrompt.Trim(), out var bfclScen))
            {
                var baseReply = bfclResponder(req, root);
                if (effort == "off" && bfclScen.Category == "CAT-4")
                {
                    // Simulate off-mode failing abstention gate so off < low < high.
                    return new MockChatReply(
                        AssistantContent: "Calling fallback tool.",
                        ToolCalls: [new MockToolCallReply("off_fail", bfclScen.Tools[0].Name, "{}")],
                        PromptTokens: 200,
                        CompletionTokens: 20);
                }

                return baseReply with
                {
                    ReasoningContent = thinkText,
                    CompletionTokens = Math.Max(20, (thinkText.Length + 80) / 4)
                };
            }

            // RULER task: fail 2 of 3 tiers at "off" and 1 tier at "low" to create realistic monotonic scaling with sweet spot.
            var answer = MockLlamaServer.SolveRulerPromptOrFallback(req.UserPrompt);
            if (effort == "off" && req.UserPrompt.Length > 200_000)
            {
                answer = "{\"wrong\": true}";
            }
            else if (effort == "low" && req.UserPrompt.Length > 1_200_000)
            {
                answer = "{\"wrong\": true}";
            }

            return new MockChatReply(
                AssistantContent: answer,
                ReasoningContent: thinkText,
                PromptTokens: Math.Max(128, req.UserPrompt.Length / 4),
                CompletionTokens: Math.Max(24, (thinkText.Length + answer.Length) / 4));
        };

        var sweepArchive = Path.Combine(tempDir, "sweep_run", "BenchmarkArchive");
        var sweepRuns = await BenchmarkRunner.RunReasoningSweepAsync(
            new BenchmarkOptions
            {
                ServerUrl = mockLlama.BaseUrl,
                Model = mockLlama.ModelId,
                SuiteProfile = SuiteProfileKind.QuickScreening,
                EnabledPillars = [PillarId.RulerCtx, PillarId.BfclTools],
                AssetDirectory = paths.AssetRoot,
                ArchiveDirectory = sweepArchive,
                ToolchainOverride = toolchain
            },
            ["off", "low", "high"]).ConfigureAwait(false);

        TestAssert.Equal(3, sweepRuns.Count, "Reasoning sweep run count");
        TestAssert.Equal("off", sweepRuns[0].EffectiveReasoningLevel, "Sweep[0] level");
        TestAssert.Equal("low", sweepRuns[1].EffectiveReasoningLevel, "Sweep[1] level");
        TestAssert.Equal("high", sweepRuns[2].EffectiveReasoningLevel, "Sweep[2] level");
        TestAssert.True(sweepRuns[0].CompositeHarmonicBps < sweepRuns[1].CompositeHarmonicBps,
            $"Expected off ({sweepRuns[0].CompositeHarmonicBps}) < low ({sweepRuns[1].CompositeHarmonicBps})");
        TestAssert.True(sweepRuns[1].CompositeHarmonicBps <= sweepRuns[2].CompositeHarmonicBps,
            $"Expected low ({sweepRuns[1].CompositeHarmonicBps}) <= high ({sweepRuns[2].CompositeHarmonicBps})");
        TestAssert.True(sweepRuns[2].ReasoningAnalytics.MeanThinkingTokensPerItem > sweepRuns[1].ReasoningAnalytics.MeanThinkingTokensPerItem,
            "High reasoning must produce more thinking tokens/item than low");

        // Part D: AutoTuner CampaignRunner across Models x KvSweep(["f16", "q8_0"]) x ReasoningSweep(["off", "medium", "high"]) with MaxContextCapTokens = 430080.
        var atModels = new[]
        {
            new MockAutoTunerModelDef("model-1m-Q8_0", "Q8_0", 32.0, DefaultContextWindow: 524_288, NCtxTrain: 1_048_576),
            new MockAutoTunerModelDef("model-256k-Q8_0", "Q8_0", 32.0, DefaultContextWindow: 262_144, NCtxTrain: 262_144)
        };
        await using var mockAutoTuner = new MockAutoTunerServer(mockLlama, atModels);

        var campArchive = Path.Combine(tempDir, "campaign", "BenchmarkArchive");
        var campResult = await CampaignRunner.RunAsync(new CampaignPlan
        {
            AutoTunerUrl = mockAutoTuner.BaseUrl,
            AutoTunerSidecarPath = Path.Combine(tempDir, "nonexistent_control_api.json"),
            SelectedModelIds = ["model-1m-Q8_0", "model-256k-Q8_0"],
            KvSweepModes = ["f16", "q8_0"],
            ReasoningSweepLevels = ["off", "medium", "high"],
            MaxContextCapTokens = 430_080,
            ResetModelSettingsAfterSweep = true,
            BaseOptions = new BenchmarkOptions
            {
                SuiteProfile = SuiteProfileKind.QuickScreening,
                EnabledPillars = [PillarId.RulerCtx, PillarId.BfclTools],
                AssetDirectory = paths.AssetRoot,
                ArchiveDirectory = campArchive,
                ToolchainOverride = toolchain
            }
        }).ConfigureAwait(false);

        TestAssert.Equal(12, campResult.Items.Count, "Campaign matrix items count (2x2x3)");
        TestAssert.Equal(12, campResult.CompletedRuns.Count, "Campaign completed runs count");
        TestAssert.True(campResult.Items.All(i => i.Status == CampaignItemStatus.Completed), "All campaign items must complete");

        // Assert downward-only ctx_size clamping:
        var switches1M = mockAutoTuner.SwitchCalls.Where(s => s.ModelId == "model-1m-Q8_0").ToList();
        var switches256k = mockAutoTuner.SwitchCalls.Where(s => s.ModelId == "model-256k-Q8_0").ToList();
        TestAssert.Equal(6, switches1M.Count, "model-1m switch calls");
        TestAssert.Equal(6, switches256k.Count, "model-256k switch calls");
        TestAssert.True(switches1M.All(s => s.Settings.TryGetValue("ctx_size", out var c) && c.GetInt32() == 430_080),
            "524288 model must be clamped downward to 430080");
        TestAssert.True(switches256k.All(s => !s.Settings.ContainsKey("ctx_size")),
            "262144 model must NEVER be patched upward to 430080");
        TestAssert.True(mockAutoTuner.ResetModelIds.Contains("model-1m-Q8_0", StringComparer.OrdinalIgnoreCase)
                        && mockAutoTuner.ResetModelIds.Contains("model-256k-Q8_0", StringComparer.OrdinalIgnoreCase),
            "ResetModelSettingsAfterSweep must reset both models");

        // Part E: ComparisonReport & ComparisonHtmlWriter verification.
        var archivedRecords = ArchiveStore.LoadFromDirectory(campArchive);
        TestAssert.Equal(12, archivedRecords.Count, "Campaign archived records count");
        TestAssert.Equal(ComparisonGroupBy.ModelQuantReasoning, ComparisonReport.ChooseDefaultGroupBy(archivedRecords),
            "Default GroupBy must select ModelQuantReasoning for multi-reasoning archive");

        var cohorts = ComparisonReport.BuildReasoningScalingCohorts(archivedRecords);
        TestAssert.True(cohorts.Count >= 4, $"Expected >= 4 cohorts (2 models x 2 KV), got {cohorts.Count}");
        var cohort1M = cohorts.First(c => c.ModelFamily.Contains("model-1m", StringComparison.OrdinalIgnoreCase));
        TestAssert.Equal("medium", cohort1M.SweetSpotLevel, "Expected medium to be chosen as Pareto sweet-spot");
        TestAssert.True(cohort1M.Points.Any(p => p.IsParetoOptimal) && cohort1M.Points.Any(p => p.IsRecommendedSweetSpot),
            "Cohort must flag Pareto optimal & sweet-spot points");

        var offRec = archivedRecords.First(r => r.ModelId == "model-1m-Q8_0" && r.KvCacheKey == "f16" && r.EffectiveReasoningLevel == "off");
        var highRec = archivedRecords.First(r => r.ModelId == "model-1m-Q8_0" && r.KvCacheKey == "f16" && r.EffectiveReasoningLevel == "high");
        var paired = ComparisonReport.ComputePairedComparison(highRec, offRec);
        TestAssert.True(paired.SharedExecutedItems > 0, "Paired comparison must have shared executed items");
        TestAssert.True(paired.MeanThinkingTokensDiff > 0, "High vs off must have positive thinking-token difference");
        TestAssert.True(paired.PillarComparisons.All(p => p.HolmAdjustedPValueBps >= p.ExactSignPValueBps),
            "Holm-Bonferroni adjusted p-values must be >= raw sign p-values");

        var (htmlPath, csvPath) = ComparisonHtmlWriter.WriteReports(archivedRecords, campArchive, ComparisonGroupBy.Auto);
        TestAssert.True(File.Exists(htmlPath), $"comparison.html missing at '{htmlPath}'");
        TestAssert.True(File.Exists(csvPath), $"comparison.csv missing at '{csvPath}'");

        var html = await File.ReadAllTextAsync(htmlPath).ConfigureAwait(false);
        var csv = await File.ReadAllTextAsync(csvPath).ConfigureAwait(false);
        TestAssert.Contains(html, "data:image/png;base64,", "comparison.html must embed Base64 PandaBench.png");
        TestAssert.Contains(html, "32k", "comparison.html must include 32k RULER label");
        TestAssert.Contains(html, "512k", "comparison.html must include 512k RULER label");
        TestAssert.Contains(html, "skipped_model", "comparison.html must distinguish skipped_model markers cleanly from untested quick tiers");
        TestAssert.Contains(html, "skipped_server", "comparison.html must distinguish skipped_server markers cleanly from untested quick tiers");
        TestAssert.Contains(html, "Pareto", "comparison.html must include Pareto section");
        TestAssert.Contains(html, "Sweet-Spot", "comparison.html must include Sweet-Spot marker");
        TestAssert.True(!Regex.IsMatch(html, @"https?://", RegexOptions.IgnoreCase),
            "comparison.html must contain ZERO external HTTP links");
        TestAssert.Contains(csv, "EffectiveReasoningLevel", "comparison.csv header");

        // Part F: Reasoning parser hardening (<thought>, <|thought|>, Harmony, CombineThinking dedup).
        var (thoughtOut, thoughtReason) = LenientJsonRepair.ExtractInlineThinkBlocks("<thought>Step 1\nStep 2</thought>\n{\"ok\":true}");
        TestAssert.Equal("{\"ok\":true}", thoughtOut, "ExtractInlineThinkBlocks <thought> output");
        TestAssert.Equal("Step 1\nStep 2", thoughtReason, "ExtractInlineThinkBlocks <thought> reasoning");

        var (pipeThoughtOut, pipeThoughtReason) = LenientJsonRepair.ExtractInlineThinkBlocks("<|thought|>Check</>x<|/thought|>final answer");
        TestAssert.Equal("final answer", pipeThoughtOut, "ExtractInlineThinkBlocks <|thought|> output");
        TestAssert.Equal("Check</>x", pipeThoughtReason, "ExtractInlineThinkBlocks <|thought|> reasoning");

        var (harmonyOut, harmonyReason) = LenientJsonRepair.ExtractInlineThinkBlocks(
            "<|channel|>analysis<|message|>Need JSON<|end|><|start|>assistant<|channel|>final<|message|>{\"a\":1}<|return|>");
        TestAssert.Equal("{\"a\":1}", harmonyOut, "ExtractInlineThinkBlocks Harmony final output");
        TestAssert.Equal("Need JSON", harmonyReason, "ExtractInlineThinkBlocks Harmony analysis reasoning");

        TestAssert.Equal("plan A", LenientJsonRepair.CombineThinking("plan A", "  plan A "),
            "CombineThinking must deduplicate identical server & inline reasoning");
        TestAssert.Equal("plan A step 1\nplan A step 2",
            LenientJsonRepair.CombineThinking("plan A step 1\nplan A step 2", "plan A step 1"),
            "CombineThinking must deduplicate contained inline reasoning");
        TestAssert.Equal("server part\n\ninline part",
            LenientJsonRepair.CombineThinking("server part", "inline part"),
            "CombineThinking must concatenate disjoint server & inline reasoning");

        // AutoTuner launch.thinking=false + reasoning_effort=auto + reasoning_budget=-1 must preserve model_default.
        var atStatusAuto = new AutoTunerStatus
        {
            ActiveModel = "swift-qwen4-35b-a3b-gsq-rco-iq3_s--89440e7840",
            ActiveRuntime = "b13171-hip-llama-cpp",
            Runtime = new AutoTunerRuntime { Id = "b13171-hip-llama-cpp", Label = "b13171_hip_llama.cpp", Backend = "hip" },
            Launch = new AutoTunerLaunch { Thinking = false, ReasoningEffort = "auto", ReasoningBudget = -1 }
        };
        var rtAuto = atStatusAuto.ToRuntimeInfo("5.7.9");
        TestAssert.True(rtAuto.ReasoningEffort is null, $"Auto sentinel must keep ReasoningEffort null, got '{rtAuto.ReasoningEffort}'");
        var (effAuto, srcAuto) = ReasoningLevel.ResolveEffective(new BenchmarkOptions { ReasoningEffort = "default" }, rtAuto);
        TestAssert.Equal("default", effAuto, "AutoTuner default status effective reasoning");
        TestAssert.Equal("model_default", srcAuto, "AutoTuner default status reasoning source");

        var atStatusBudgetZero = new AutoTunerStatus
        {
            ActiveModel = "swift-qwen4-35b-a3b-gsq-rco-iq3_s--89440e7840",
            ActiveRuntime = "b13171-hip-llama-cpp",
            Runtime = new AutoTunerRuntime { Id = "b13171-hip-llama-cpp", Label = "b13171_hip_llama.cpp", Backend = "hip" },
            Launch = new AutoTunerLaunch { Thinking = false, ReasoningEffort = "auto", ReasoningBudget = 0 }
        };
        var (effZero, _) = ReasoningLevel.ResolveEffective(new BenchmarkOptions { ReasoningEffort = "default" }, atStatusBudgetZero.ToRuntimeInfo("5.7.9"));
        TestAssert.Equal("off", effZero, "AutoTuner explicit budget=0 must resolve effective reasoning to off");

        // Regression tests for filename-headed Aider SEARCH/REPLACE patches & conservative thinking loop detection.
        const string cppStarter = "V* find(std::string_view key) noexcept {\n    return value_at(key);\n}\n";
        const string cppFilenamePatch = "```cpp\n<<<<<<< solution.hpp\n    return value_at(key);\n=======\n    return find_entry(key);\n>>>>>>> REPLACE\n```";
        var appliedCppPatch = CodeHybridEvaluator.ApplySearchReplaceOrWholeFile(cppStarter, cppFilenamePatch);
        TestAssert.Contains(appliedCppPatch, "return find_entry(key);", "ApplySearchReplaceOrWholeFile must apply filename-headed <<<<<<< solution.hpp block");
        TestAssert.True(!appliedCppPatch.Contains("<<<<<<<", StringComparison.Ordinal), "Applied patch must not contain raw <<<<<<< conflict markers");

        const string cppUnmatchedPatch = "```cpp\n<<<<<<< solution.hpp\n    return missing_symbol(key);\n=======\n    return find_entry(key);\n>>>>>>> REPLACE\n```";
        var unchangedCpp = CodeHybridEvaluator.ApplySearchReplaceOrWholeFile(cppStarter, cppUnmatchedPatch);
        TestAssert.Equal(cppStarter, unchangedCpp, "Unmatched search/replace fence must preserve starterCode without raw <<<<<<< corruption");

        var tallySb = new System.Text.StringBuilder();
        for (var docIdx = 1; docIdx <= 200; docIdx++)
        {
            tallySb.AppendLine($"\"[DOC-{docIdx:D4}] KERN_SCHED ...\"");
            if (docIdx % 5 == 0)
            {
                tallySb.AppendLine("[TELEMETRY-FRAME] Emitted status code `TLM-SIGMA-11` during sliding window flush.");
            }
            tallySb.AppendLine($"{docIdx}. item doc={docIdx} seen.");
        }
        var rulerFqDiag = OutputLoopDetector.AnalyzeExtremeReasoningLoop(tallySb.ToString(), OutputLoopDetector.DefaultStreamingWindowChars);
        TestAssert.True(!rulerFqDiag.HasSuspectedLoop, $"Sequential RULER-FQ tally must not trigger thinking loop detector (got: {rulerFqDiag.Summary})");

        var realFq64TallySb = new System.Text.StringBuilder();
        int[] sigmaCodes = [14, 5, 14, 6, 17, 2, 6, 7, 16, 7, 17, 3, 19, 1, 12];
        for (var idx = 1; idx <= 120; idx++)
        {
            var code = sigmaCodes[idx % sigmaCodes.Length];
            realFq64TallySb.AppendLine($"{idx + 250}. After DOC-{idx + 400:D5}: FRAME TLM-SIGMA-{code:D2}");
        }
        var realFq64Diag = OutputLoopDetector.AnalyzeExtremeReasoningLoop(realFq64TallySb.ToString(), OutputLoopDetector.DefaultStreamingWindowChars);
        TestAssert.True(!realFq64Diag.HasSuspectedLoop, $"Non-monotonic RULER-FQ DOC/SIGMA tally must not trigger thinking loop detector (got: {realFq64Diag.Summary})");

        var driftedFqSb = new System.Text.StringBuilder();
        for (var idx = 1; idx <= 80; idx++)
        {
            driftedFqSb.AppendLine($"Attempt {idx}: recounting total telemetry count = 42 again");
        }
        var driftedFqDiag = OutputLoopDetector.AnalyzeExtremeReasoningLoop(driftedFqSb.ToString(), OutputLoopDetector.DefaultStreamingWindowChars);
        TestAssert.True(driftedFqDiag.HasSuspectedLoop, "True degenerate drifting numeric thinking loop must still be detected");

        var degenerateSb = new System.Text.StringBuilder();
        for (var repIdx = 0; repIdx < 200; repIdx++)
        {
            degenerateSb.AppendLine("Wait, let me double-check the exact invariant for constraint X one more time carefully.");
        }
        var degenerateDiag = OutputLoopDetector.AnalyzeExtremeReasoningLoop(degenerateSb.ToString(), OutputLoopDetector.DefaultStreamingWindowChars);
        TestAssert.True(degenerateDiag.HasSuspectedLoop, "Degenerate consecutive thinking repetition must still be detected as a loop");

        // Part G: Cross-runtime pre-stop before 409 /settings + values-schema 'reasoning' translation retry + 'auto' restore from stuck 'off'.
        await using var strictAutoTuner = new MockAutoTunerServer(mockLlama, atModels)
        {
            RejectSettingsWhileActive = true,
            RequireValuesSchemaForThinking = true,
            InitialValuesReasoning = "off"
        };
        var strictArchive = Path.Combine(tempDir, "campaign-strict", "BenchmarkArchive");
        var strictResult = await CampaignRunner.RunAsync(new CampaignPlan
        {
            AutoTunerUrl = strictAutoTuner.BaseUrl,
            AutoTunerSidecarPath = Path.Combine(tempDir, "nonexistent_control_api.json"),
            SelectedModelIds = ["model-256k-Q8_0"],
            SelectedRuntimeIds = ["llama-hip"],
            KvSweepModes = ["default"],
            ReasoningSweepLevels = ["off", "default"],
            ResetModelSettingsAfterSweep = false,
            BaseOptions = new BenchmarkOptions
            {
                SuiteProfile = SuiteProfileKind.QuickScreening,
                EnabledPillars = [PillarId.BfclTools],
                AssetDirectory = paths.AssetRoot,
                ArchiveDirectory = strictArchive,
                ToolchainOverride = toolchain
            }
        }).ConfigureAwait(false);
        TestAssert.Equal(2, strictResult.CompletedRuns.Count, "Strict AutoTuner campaign must complete both off and default items");
        TestAssert.True(strictAutoTuner.StopCalls >= 1, "Cross-runtime switch must stop active server cleanly before /settings");
        var offSwitch = strictAutoTuner.SwitchCalls.First(s => s.Settings.TryGetValue("reasoning", out var r) && r.GetString() == "off");
        var autoSwitch = strictAutoTuner.SwitchCalls.First(s => s.Settings.TryGetValue("reasoning", out var r) && r.GetString() == "auto");
        TestAssert.Equal("off", offSwitch.Settings["reasoning"].GetString() ?? string.Empty, "Translated values-schema must send reasoning='off'");
        TestAssert.Equal("auto", autoSwitch.Settings["reasoning"].GetString() ?? string.Empty, "Default level must restore reasoning='auto' from stuck 'off'");
        TestAssert.Equal("off", strictResult.CompletedRuns[0].EffectiveReasoningLevel, "Strict item 1 effective reasoning");
        TestAssert.Equal("default", strictResult.CompletedRuns[1].EffectiveReasoningLevel, "Strict item 2 effective reasoning after auto restore");

        // Part H: Cross-runtime scope isolation (vulkan 'auto' -> hip 'custom1' 1048576) with forked slot cleanup.
        var hybridModels = new[]
        {
            new MockAutoTunerModelDef("model-1m-Q8_0", "Q8_0", 32.0, DefaultContextWindow: 131_072, NCtxTrain: 1_048_576)
        };
        await using var crossRtAutoTuner = new MockAutoTunerServer(mockLlama, hybridModels)
        {
            RequireValuesSchemaForThinking = true,
            ForkCustomSlotOnSwitch = true
        };
        crossRtAutoTuner.ConfigureScopeState("model-1m-Q8_0", "llama-vulkan", "auto", 131_072, "q8_0", "q8_0", "auto", -1);
        crossRtAutoTuner.ConfigureScopeState("model-1m-Q8_0", "llama-hip", "custom1", 1_048_576, "q8_0", "q8_0", "auto", -1);

        var crossRtArchive = Path.Combine(tempDir, "campaign-crossrt", "BenchmarkArchive");
        var crossRtResult = await CampaignRunner.RunAsync(new CampaignPlan
        {
            AutoTunerUrl = crossRtAutoTuner.BaseUrl,
            AutoTunerSidecarPath = Path.Combine(tempDir, "nonexistent_control_api.json"),
            SelectedModelIds = ["model-1m-Q8_0"],
            SelectedRuntimeIds = ["llama-vulkan", "llama-hip"],
            KvSweepModes = ["default"],
            ReasoningSweepLevels = ["off"],
            ResetModelSettingsAfterSweep = true,
            BaseOptions = new BenchmarkOptions
            {
                SuiteProfile = SuiteProfileKind.QuickScreening,
                EnabledPillars = [PillarId.BfclTools],
                AssetDirectory = paths.AssetRoot,
                ArchiveDirectory = crossRtArchive,
                ToolchainOverride = toolchain
            }
        }).ConfigureAwait(false);

        TestAssert.Equal(2, crossRtResult.CompletedRuns.Count, "Cross-runtime campaign must complete vulkan and hip runs");
        TestAssert.True(
            crossRtAutoTuner.ResetCalls.Any(r =>
                string.Equals(r.RuntimeId, "llama-vulkan", StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrWhiteSpace(r.ProfileSlot)
                && string.Equals(r.ActiveRuntimeAtReset, "llama-vulkan", StringComparison.OrdinalIgnoreCase)),
            "Vulkan 'auto' scope must be reset BEFORE stopping/switching away from llama-vulkan");
        TestAssert.True(
            crossRtAutoTuner.ResetCalls.Any(r =>
                string.Equals(r.RuntimeId, "llama-hip", StringComparison.OrdinalIgnoreCase)
                && string.Equals(r.ProfileSlot, "custom2", StringComparison.OrdinalIgnoreCase)),
            "Forked temporary slot 'custom2' on llama-hip must be reset before restoring custom1");
        TestAssert.True(
            !crossRtAutoTuner.ResetCalls.Any(r =>
                string.Equals(r.RuntimeId, "llama-hip", StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrWhiteSpace(r.ProfileSlot) || string.Equals(r.ProfileSlot, "custom1", StringComparison.OrdinalIgnoreCase))),
            "Blind /settings/reset must NEVER target llama-hip custom1 slot");

        var hipRestoredState = crossRtAutoTuner.TryGetScopeState("model-1m-Q8_0", "llama-hip");
        TestAssert.True(hipRestoredState is not null, "llama-hip scope state must exist");
        TestAssert.Equal("custom1", hipRestoredState!.ProfileSlot, "llama-hip must re-select custom1 after campaign");
        TestAssert.Equal(1_048_576, hipRestoredState.CtxSize, "llama-hip custom1 ctx=1048576 must remain intact");
        TestAssert.Equal("auto", hipRestoredState.Reasoning, "llama-hip custom1 reasoning='auto' must be restored");

        // Part I: Intra-custom1 sweep ('off' -> 'default') preserves custom1 (1048576) and restores reasoning='auto' mid-sweep.
        await using var customSweepAutoTuner = new MockAutoTunerServer(mockLlama, hybridModels)
        {
            RequireValuesSchemaForThinking = true,
            ForkCustomSlotOnSwitch = false
        };
        customSweepAutoTuner.ConfigureScopeState("model-1m-Q8_0", "llama-hip", "custom1", 1_048_576, "q8_0", "q8_0", "auto", -1);

        var customSweepArchive = Path.Combine(tempDir, "campaign-customsweep", "BenchmarkArchive");
        var customSweepResult = await CampaignRunner.RunAsync(new CampaignPlan
        {
            AutoTunerUrl = customSweepAutoTuner.BaseUrl,
            AutoTunerSidecarPath = Path.Combine(tempDir, "nonexistent_control_api.json"),
            SelectedModelIds = ["model-1m-Q8_0"],
            SelectedRuntimeIds = ["llama-hip"],
            KvSweepModes = ["default"],
            ReasoningSweepLevels = ["off", "default"],
            ResetModelSettingsAfterSweep = true,
            BaseOptions = new BenchmarkOptions
            {
                SuiteProfile = SuiteProfileKind.QuickScreening,
                EnabledPillars = [PillarId.BfclTools],
                AssetDirectory = paths.AssetRoot,
                ArchiveDirectory = customSweepArchive,
                ToolchainOverride = toolchain
            }
        }).ConfigureAwait(false);

        TestAssert.Equal(2, customSweepResult.CompletedRuns.Count, "Intra-custom1 sweep must complete both off and default runs");
        TestAssert.Equal(0, customSweepAutoTuner.ResetCalls.Count, "Intra-custom1 sweep without fork must NEVER call /settings/reset");
        TestAssert.True(
            customSweepAutoTuner.PatchCalls.Any(p =>
                string.Equals(p.RuntimeId, "llama-hip", StringComparison.OrdinalIgnoreCase)
                && string.Equals(p.ProfileSlot, "custom1", StringComparison.OrdinalIgnoreCase)
                && p.Values.TryGetValue("ctx", out var cEl) && cEl.GetInt32() == 1_048_576
                && p.Values.TryGetValue("reasoning", out var rEl) && rEl.GetString() == "auto"),
            "Intra-custom1 sweep must restore custom1 ctx=1048576 and reasoning='auto' via PATCH before 'default' item");
        TestAssert.True(customSweepAutoTuner.SwitchCalls[1].ForceRestart, "Switch after mid-sweep restore must forceRestart llama-server cleanly");
        TestAssert.Equal("off", customSweepResult.CompletedRuns[0].EffectiveReasoningLevel, "Custom1 item 1 effective reasoning");
        TestAssert.Equal("default", customSweepResult.CompletedRuns[1].EffectiveReasoningLevel, "Custom1 item 2 effective reasoning");
        var finalCustomState = customSweepAutoTuner.TryGetScopeState("model-1m-Q8_0", "llama-hip")!;
        TestAssert.Equal("custom1", finalCustomState.ProfileSlot, "Final custom1 slot preserved");
        TestAssert.Equal(1_048_576, finalCustomState.CtxSize, "Final custom1 ctx=1048576 preserved");
        TestAssert.Equal("auto", finalCustomState.Reasoning, "Final custom1 reasoning='auto' preserved");
    }

    private static async Task TestBidiPerturbAndAugmentAsync(string tempDir)
    {
        // 1. Unit checks for ScoringKernel canonical gate & diagnostic rates.
        TestAssert.Equal(0L, ScoringKernel.ScoreQuartetItem(false, true, true, true), "Canonical fwd failure gates quartet item to 0");
        TestAssert.Equal(10_000L, ScoringKernel.ScoreQuartetItem(true, true, true, true), "All four legs passing -> 10000");
        TestAssert.Equal(5_000L, ScoringKernel.ScoreQuartetItem(true, true, false, false), "fwd+inv only -> 5000");

        var unitOutcomes = new QuartetOutcome[]
        {
            new(1, true, true, true, true),
            new(2, true, false, true, false),
            new(3, false, true, true, true),
            new(4, true, true, false, true)
        };
        TestAssert.Equal(7_500L, ScoringKernel.CanonicalForwardBps(unitOutcomes), "CanonicalForwardBps 3/4");
        TestAssert.Equal(6_667L, ScoringKernel.CondBidirectionalBps(unitOutcomes), "CondBidirectionalBps 2/3");
        TestAssert.Equal(6_667L, ScoringKernel.CondFlipSensitivityBps(unitOutcomes), "CondFlipSensitivityBps 2/3");
        TestAssert.Equal(3_333L, ScoringKernel.CondFalseFlipRateBps(unitOutcomes), "CondFalseFlipRateBps 1/3");

        // 2. Answer verifier across int, string, string_set + inline <thought> stripping.
        var intParsed = BidiPerturbEvaluator.VerifyLegOutput("<thought>reasoning step</thought>\n```json\n{\"answer\": 55}\n```", "int", "55");
        TestAssert.True(intParsed.Passed, "Bidi int parser with <thought> + fence must pass");
        var setParsed = BidiPerturbEvaluator.VerifyLegOutput("{\"answer\": [\"S-K2\", \"M-B1\", \"S-K1\"]}", "string_set", "[\"M-B1\", \"S-K1\", \"S-K2\"]");
        TestAssert.True(setParsed.Passed, "Bidi string_set order-invariant parser must pass");
        var strParsed = BidiPerturbEvaluator.VerifyLegOutput("{\"answer\": \"audit\"}", "string", "AUDIT");
        TestAssert.True(strParsed.Passed, "Bidi string parser case-insensitive pass");

        // 3. Evaluate Full (16 quartets = 64 shuffled prompts) -> 10,000 bps and shuffled request order.
        var paths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions { ExplicitDataRoot = tempDir });
        var suite = SuiteManifestLoader.LoadOrThrow(paths.AssetRoot);
        var toolchain = await ToolchainLocator.DiscoverAsync(validateVersions: false).ConfigureAwait(false);

        await using var mockLlama = new MockLlamaServer { ModelId = "Qwen3-32B-Q8_0" };
        mockLlama.ChatResponder = TestFixtures.CreateBidiPerturbResponder(suite.BidiPerturb);

        var fullEval = await BidiPerturbEvaluator.EvaluateAsync(
            suite.BidiPerturb,
            new BenchmarkOptions
            {
                ServerUrl = mockLlama.BaseUrl,
                Model = mockLlama.ModelId,
                SuiteProfile = SuiteProfileKind.OfficialFull,
                Seed = 20261214
            },
            new LlamaCppClient(BenchmarkDefaults.OfficialRequestTimeout)).ConfigureAwait(false);

        TestAssert.Equal(16, fullEval.Summary.ExecutedItems, "Full BidiPerturb item count");
        TestAssert.Equal(64, mockLlama.ChatRequests.Count, "Full BidiPerturb shuffled chat request count");
        TestAssert.Equal(10_000L, fullEval.Summary.ScoreBps, "Full BidiPerturb oracle score");
        TestAssert.Equal(10_000L, fullEval.Diagnostics.CondFlipSensitivityBps, "Full BidiPerturb CondFlipSensitivityBps");
        TestAssert.Equal(0L, fullEval.Diagnostics.CondFalseFlipRateBps, "Full BidiPerturb CondFalseFlipRateBps");

        // Confirm first 4 requests are NOT all the exact same quartet in FWD/INV/CF/ISO sequence.
        var first4ContainNonEt01 = mockLlama.ChatRequests.Take(4).Any(r =>
            !string.Equals(r.UserPrompt.Trim(), suite.BidiPerturb.Quartets[0].FwdPrompt.Trim(), StringComparison.Ordinal)
            && !string.Equals(r.UserPrompt.Trim(), suite.BidiPerturb.Quartets[0].InvPrompt.Trim(), StringComparison.Ordinal)
            && !string.Equals(r.UserPrompt.Trim(), suite.BidiPerturb.Quartets[0].CfPrompt.Trim(), StringComparison.Ordinal)
            && !string.Equals(r.UserPrompt.Trim(), suite.BidiPerturb.Quartets[0].IsoPrompt.Trim(), StringComparison.Ordinal));
        TestAssert.True(first4ContainNonEt01, "Shuffled evaluation must mix quartet legs rather than asking one quartet sequentially");

        // 4. Quick subset with injected fwd gate failure on BP-ET-01 and false-flip on BP-SC-06.
        mockLlama.ClearRecordedRequests();
        mockLlama.ChatResponder = TestFixtures.CreateBidiPerturbResponder(suite.BidiPerturb, (q, leg, exp) =>
        {
            if (q.Id == "BP-ET-01" && leg == "FWD") return "{\"answer\": 9999}";
            if (q.Id == "BP-SC-06" && leg == "ISO") return "{\"answer\": 9999}";
            return q.AnswerType == "string_set" || q.AnswerType == "int"
                ? $"{{\"answer\": {exp}}}"
                : $"{{\"answer\": {JsonSerializer.Serialize(exp)}}}";
        });

        var quickFault = await BidiPerturbEvaluator.EvaluateAsync(
            suite.BidiPerturb,
            new BenchmarkOptions
            {
                ServerUrl = mockLlama.BaseUrl,
                Model = mockLlama.ModelId,
                SuiteProfile = SuiteProfileKind.QuickScreening,
                Seed = 12345
            },
            new LlamaCppClient(BenchmarkDefaults.OfficialRequestTimeout)).ConfigureAwait(false);
        TestAssert.Equal(8, quickFault.Summary.ExecutedItems, "Quick BidiPerturb item count");
        TestAssert.Equal(0L, quickFault.Diagnostics.Quartets.First(q => q.QuartetId == "BP-ET-01").ItemScoreBps, "BP-ET-01 fwd failure must gate item to 0");
        TestAssert.Equal(8750L, quickFault.Diagnostics.CanonicalForwardBps, "7/8 fwd pass -> 8750 bps");
        TestAssert.True(quickFault.Diagnostics.CondFalseFlipRateBps > 0, "Injected ISO failure must raise CondFalseFlipRateBps");

        // 5. Augment an existing 4-pillar QuickScreening archive record in place with bidi_perturb.
        var bfclByPrompt = suite.BfclTools.Scenarios.ToDictionary(s => s.Prompt.Trim(), StringComparer.Ordinal);
        var bfclResponder = TestFixtures.CreateBfclResponder(suite.BfclTools);
        var bidiResponder = TestFixtures.CreateBidiPerturbResponder(suite.BidiPerturb);
        mockLlama.ChatResponder = (req, root) =>
            bfclByPrompt.ContainsKey(req.UserPrompt.Trim()) ? bfclResponder(req, root) : bidiResponder(req, root);

        var augRoot = Path.Combine(tempDir, "aug_data");
        var augPaths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions
        {
            ExplicitAssetRoot = paths.AssetRoot,
            ExplicitDataRoot = augRoot
        });

        var initial4Run = await BenchmarkRunner.RunSingleAsync(new BenchmarkOptions
        {
            ServerUrl = mockLlama.BaseUrl,
            Model = mockLlama.ModelId,
            SuiteProfile = SuiteProfileKind.QuickScreening,
            EnabledPillars = [PillarId.RulerCtx, PillarId.BfclTools],
            AssetDirectory = augPaths.AssetRoot,
            ArchiveDirectory = augPaths.ArchiveRoot,
            ToolchainOverride = toolchain
        }).ConfigureAwait(false);

        var preRecords = ArchiveStore.LoadFromDirectory(augPaths.ArchiveRoot);
        TestAssert.Equal(1, preRecords.Count, "Pre-augment archive count");
        TestAssert.False(preRecords[0].PillarScores.ContainsKey(PillarId.BidiPerturb), "Pre-augment must lack bidi_perturb");

        var updatedRec = await BenchmarkRunner.AugmentArchivedRunWithPillarAsync(
            preRecords[0],
            PillarId.BidiPerturb,
            new BenchmarkOptions
            {
                ServerUrl = mockLlama.BaseUrl,
                Model = mockLlama.ModelId,
                AssetDirectory = augPaths.AssetRoot,
                ArchiveDirectory = augPaths.ArchiveRoot
            },
            augPaths).ConfigureAwait(false);

        var postRecords = ArchiveStore.LoadFromDirectory(augPaths.ArchiveRoot);
        TestAssert.Equal(1, postRecords.Count, "Augment must replace archive file in place without duplicating records");
        TestAssert.Equal(initial4Run.RecordId, postRecords[0].RecordId, "Augment must preserve original RecordId");
        TestAssert.True(postRecords[0].PillarScores.ContainsKey(PillarId.BidiPerturb), "Post-augment archive must include bidi_perturb");
        TestAssert.Equal(10_000L, updatedRec.PillarScores[PillarId.BidiPerturb].ScoreBps, "Augmented bidi_perturb score");
        TestAssert.True(updatedRec.BidiPerturbDiagnostics is not null && updatedRec.BidiPerturbDiagnostics.TotalQuartets == 8, "Augmented Quick run must have 8 quartets diagnostics");

        var htmlReport = await File.ReadAllTextAsync(Path.Combine(augPaths.ArchiveRoot, "_reports", "comparison.html")).ConfigureAwait(false);
        TestAssert.Contains(htmlReport, "BidiFlip", "comparison.html must include BidiFlip column");
        TestAssert.Contains(htmlReport, "#f43f5e", "comparison.html must include bidi_perturb rose bar color");

        // 6. Verify inline reasoning tag extraction across Mistral [THINK]...[/THINK] and Gemma-4 <|channel>thought...<channel|>.
        var (mistralOut, mistralThink) = LenientJsonRepair.ExtractInlineThinkBlocks("[THINK]Candidate {\"answer\": 999} discarded.[/THINK]\n{\"answer\": 55}");
        TestAssert.Equal("{\"answer\": 55}", mistralOut, "Ministral [THINK] block stripped cleanly");
        TestAssert.Contains(mistralThink, "999", "Ministral inline reasoning preserved");
        var mistralVerdict = BidiPerturbEvaluator.VerifyLegOutput(mistralOut, "int", "55", truncatedInThinking: false);
        TestAssert.True(mistralVerdict.Passed, "Verified clean answer after stripping Ministral [THINK]");

        var (gemmaOut, gemmaThink) = LenientJsonRepair.ExtractInlineThinkBlocks("<|channel>thought\nWait {\"answer\": 12} is wrong.\n<channel|>{\"answer\": 42}");
        TestAssert.Equal("{\"answer\": 42}", gemmaOut, "Gemma-4 <|channel>thought block stripped cleanly");
        TestAssert.Contains(gemmaThink, "Wait", "Gemma-4 inline thought preserved");
    }

    private static async Task TestAutoTunerV580CompatibilityAsync(string tempDir)
    {
        // 1. extra_high normalization & H1 runtime resolution priority.
        TestAssert.Equal("xhigh", ReasoningLevel.Normalize("extra_high"), "Normalize extra_high");
        TestAssert.Equal("xhigh", ReasoningLevel.Normalize("extra-high"), "Normalize extra-high");

        var sampleRuntimes = new[]
        {
            new AutoTunerRuntime { Id = "2b-b12303-hip-llama-cpp", Label = "2b_b12303_hip_llama.cpp", Backend = "hip", BuildInfo = "b12303-ba8becbe8", Available = true },
            new AutoTunerRuntime { Id = "b12000-hip-llama-cpp", Label = "llama.cpp HIP b12000", Backend = "hip", BuildNumber = 12000, Available = true },
            new AutoTunerRuntime { Id = "b13267_hip_llama.cpp", Label = "llama.cpp HIP b13267", Backend = "hip", BuildInfo = "b13267-fe1563f36", Available = true },
            new AutoTunerRuntime { Id = "b13267-vulkan-llama-cpp", Label = "b13267_vulkan_llama.cpp", Backend = "vulkan", BuildInfo = "b13267-fe1563f36", Available = true, IsDefault = true }
        };
        TestAssert.Equal("b13267_hip_llama.cpp", CampaignRunner.ResolveRuntimeId("b13267-hip", null, sampleRuntimes), "H1 normalized prefix match must beat generic backend");
        TestAssert.Equal("b12000-hip-llama-cpp", CampaignRunner.ResolveRuntimeId("b12000-hip", null, sampleRuntimes), "H1 specific older build must stay pinned");
        TestAssert.Equal("b13267_hip_llama.cpp", CampaignRunner.ResolveRuntimeId("hip", null, sampleRuntimes), "Generic hip shorthand picks paired default/latest build rather than 2b-b12303");
        TestAssert.Equal("k99_missing_hip", CampaignRunner.ResolveRuntimeId("k99_missing_hip", null, sampleRuntimes), "H1 missing specific build must not silently map to another build");

        var sampleCatalog = new[]
        {
            new AutoTunerModel { Id = "swift-qwen4-35b-a3b-gsq-rco-iq3_s--89440e7840", Name = "Swift-Qwen4-35B-A3B-GSQ-RCO-IQ3_S" },
            new AutoTunerModel { Id = "vibecoder-20b-rl1-0-moe-mxfp4--fdea5a1703", Name = "VibeCoder-20b-RL1.0-MOE-MXFP4" }
        };
        TestAssert.Equal("swift-qwen4-35b-a3b-gsq-rco-iq3_s--89440e7840", CampaignRunner.ResolveCatalogModel("Swift-Qwen4-35B-A3B-GSQ-RCO", sampleCatalog), "ResolveCatalogModel stem prefix");
        TestAssert.Equal("vibecoder-20b-rl1-0-moe-mxfp4--fdea5a1703", CampaignRunner.ResolveCatalogModel("VibeCoder-20b-RL1.0-MOE-MXFP4", sampleCatalog), "ResolveCatalogModel dot/dash normalized exact stem");

        // 2. Mock AutoTuner v5.8.0 manual server protection, EffectiveCtxPerSlot, LoRA wrapper, reasoning_budget=0 on off, and StopServerWhenDone=false cleanup.
        var paths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions { ExplicitDataRoot = tempDir });
        var suite = SuiteManifestLoader.LoadOrThrow(paths.AssetRoot);
        var toolchain = await ToolchainLocator.DiscoverAsync(validateVersions: false).ConfigureAwait(false);
        var bfclResponder = TestFixtures.CreateBfclResponder(suite.BfclTools);

        await using var mockLlama = new MockLlamaServer { ModelId = "model-a-Q8_0" };
        mockLlama.ChatResponder = bfclResponder;

        var models = new[]
        {
            new MockAutoTunerModelDef("model-a-Q8_0", "Q8_0", 20.0, DefaultContextWindow: 262_144, NCtxTrain: 262_144),
            new MockAutoTunerModelDef("model-b-Q8_0", "Q8_0", 20.0, DefaultContextWindow: 262_144, NCtxTrain: 262_144)
        };
        await using var mockAt = new MockAutoTunerServer(mockLlama, models)
        {
            KvUnified = "on",
            KvUnifiedEffective = true,
            EffectiveCtxPerSlot = 196_608,
            ParallelCount = 2,
            ParallelClamped = false
        };
        mockAt.SetManualServerState("model-a-Q8_0", "llama-vulkan", 262_144);

        using (var atClient = new AutoTunerClient(new AutoTunerConnection { BaseUrl = mockAt.BaseUrl, Source = "test" }))
        {
            var st = await atClient.GetStatusAsync().ConfigureAwait(false);
            TestAssert.True(st.IsManualServer, "Mock status must report IsManualServer=true");
            var rt = st.ToRuntimeInfo("5.8.0", models[0].ToCatalogStubOrNull());
            TestAssert.Equal(196_608, rt.EffectiveContextPerSlot, "EffectiveContextPerSlot mapped from launch");
            TestAssert.Equal(true, rt.KvUnifiedEffective, "KvUnifiedEffective mapped from launch");
            TestAssert.Equal("manual", rt.ManagedBy, "ManagedBy mapped from status");

            var loras = await atClient.GetLoraAdaptersAsync().ConfigureAwait(false);
            TestAssert.True(loras.LoraAdapters is not null && loras.LoraAdapters.Count == 0, "GetLoraAdaptersAsync succeeds on v5.8.0");

            var blocked409 = false;
            try
            {
                await atClient.StopAsync(force: false).ConfigureAwait(false);
            }
            catch (AutoTunerApiException ex) when (ex.Status == 409)
            {
                blocked409 = true;
            }
            TestAssert.True(blocked409, "StopAsync without force on manual server must receive HTTP 409 manual_server_protected");
        }

        // Now run CampaignRunner with ForceStopManualServer = true, reasoning_sweep = ["off"], StopServerWhenDone = false, ResetModelSettingsAfterSweep = true.
        var archiveDir = Path.Combine(tempDir, "at580_archive", "BenchmarkArchive");
        var campResult = await CampaignRunner.RunAsync(new CampaignPlan
        {
            AutoTunerUrl = mockAt.BaseUrl,
            AutoTunerSidecarPath = Path.Combine(tempDir, "nonexistent_control_api.json"),
            SelectedModelIds = ["model-b-Q8_0"],
            SelectedRuntimeIds = ["llama-hip"],
            KvSweepModes = ["default"],
            ReasoningSweepLevels = ["off"],
            ResetModelSettingsAfterSweep = true,
            StopServerWhenDone = false,
            ForceStopManualServer = true,
            BaseOptions = new BenchmarkOptions
            {
                SuiteProfile = SuiteProfileKind.QuickScreening,
                EnabledPillars = [PillarId.BfclTools],
                AssetDirectory = paths.AssetRoot,
                ArchiveDirectory = archiveDir,
                ToolchainOverride = toolchain
            }
        }).ConfigureAwait(false);

        TestAssert.Equal(1, campResult.CompletedRuns.Count, "AutoTuner v5.8.0 campaign run count");
        TestAssert.Equal(196_608, campResult.CompletedRuns[0].OptionsSnapshot.RequestedContextSize, "Campaign must propagate EffectiveCtxPerSlot to RequestedContextSize");
        TestAssert.True(mockAt.SwitchCalls[0].Settings.TryGetValue("reasoning_budget", out var rbEl) && rbEl.GetInt32() == 0,
            "M8: 'off' reasoning must send reasoning_budget=0");
        TestAssert.Equal(1, mockAt.StopCalls, "StopServerWhenDone=false must NOT trigger extra stop during finally restore after initial force-stop");
    }

    private static async Task TestLoopHardeningAndCampaignResumeAsync(string tempDir)
    {
        // 1. Drifting numeric loop detection (e.g. incrementing step/variable IDs)
        var driftingLines = string.Join("\n", Enumerable.Range(1, 30).Select(i => $"let candidate_value_{i} = compute_step({i}, {i + 1});"));
        var driftDiag = OutputLoopDetector.Analyze(driftingLines);
        TestAssert.True(driftDiag.HasSuspectedLoop, "Drifting numeric line loop must be detected");

        // 2. Multi-kilobyte suffix cycle (>1200 chars, up to 4000 chars)
        var bigBlock = "// repeated function block\n" + new string('x', 1_550) + "\nreturn result;\n";
        var bigLoopText = string.Concat(Enumerable.Repeat(bigBlock, 10));
        var bigDiag = OutputLoopDetector.Analyze(bigLoopText);
        TestAssert.True(bigDiag.HasSuspectedLoop, "Multi-KB suffix cycle (>1200 chars) must be detected");

        // 3. Streaming phase-shifted suffix cycle abort (period 137 coprime with 750-char check interval)
        var cycleUnit = "fn solve_step(acc: i64, idx: usize) -> i64 { let next = acc.wrapping_add(idx as i64); if next > 0 { next } else { 1 } }\n";
        TestAssert.True(750 % cycleUnit.Length != 0, "Cycle length must be non-divisor of 750 to test phase shift");
        var sseBuilder = new System.Text.StringBuilder();
        for (var k = 0; k < 250; k++)
        {
            var chunkJson = JsonSerializer.Serialize(new
            {
                choices = new[] { new { delta = new { content = cycleUnit }, finish_reason = (string?)null } }
            });
            sseBuilder.Append("data: ").Append(chunkJson).Append("\n\n");
        }
        sseBuilder.Append("data: [DONE]\n\n");
        var ssePayload = sseBuilder.ToString();

        using var fakeHandler = new InlineSseHandler(ssePayload);
        using var llamaClient = new LlamaCppClient(TimeSpan.FromSeconds(30), handler: fakeHandler);
        var streamRes = await llamaClient.CreateChatCompletionAsync(
            "http://127.0.0.1:9999",
            "loop-test-model",
            string.Empty,
            "Write code",
            new LlamaRequestOptions
            {
                AbortOnLoop = true,
                AbortOnReasoningLoop = true
            }).ConfigureAwait(false);

        TestAssert.True(streamRes.LoopDetected, "Streaming phase-shifted suffix cycle must trigger LoopDetected");
        TestAssert.True(streamRes.AssistantContent.Length < 10_000, $"Streaming loop must abort early instead of draining full stream (got {streamRes.AssistantContent.Length} chars)");

        // 4. End-to-end CampaignRunner --resume skips completed runs cleanly without switching AutoTuner
        var paths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions { ExplicitDataRoot = tempDir });
        var suite = SuiteManifestLoader.LoadOrThrow(paths.AssetRoot);
        var toolchain = await ToolchainLocator.DiscoverAsync(validateVersions: false).ConfigureAwait(false);

        await using var mockLlama = new MockLlamaServer { ModelId = "resume-model-q8_0" };
        mockLlama.ChatResponder = TestFixtures.CreateBfclResponder(suite.BfclTools);
        await using var mockAt = new MockAutoTunerServer(
            mockLlama,
            [new MockAutoTunerModelDef("resume-model-q8_0", "Q8_0", 4.0, DefaultContextWindow: 131_072, NCtxTrain: 131_072)]);

        var archiveDir = Path.Combine(tempDir, "resume-archive", "BenchmarkArchive");
        var pass1 = await CampaignRunner.RunAsync(new CampaignPlan
        {
            AutoTunerUrl = mockAt.BaseUrl,
            AutoTunerSidecarPath = Path.Combine(tempDir, "nonexistent_control_api.json"),
            SelectedModelIds = ["resume-model-q8_0"],
            SelectedRuntimeIds = ["llama-vulkan"],
            KvSweepModes = ["default"],
            ReasoningSweepLevels = ["off"],
            ResumeCompletedFromArchive = true,
            BaseOptions = new BenchmarkOptions
            {
                SuiteProfile = SuiteProfileKind.QuickScreening,
                EnabledPillars = [PillarId.BfclTools],
                MaxTokens = 16_384,
                AssetDirectory = paths.AssetRoot,
                ArchiveDirectory = archiveDir,
                ToolchainOverride = toolchain
            }
        }).ConfigureAwait(false);

        TestAssert.Equal(1, pass1.CompletedRuns.Count, "Resume pass 1 must execute initial run");
        TestAssert.Equal(16_384, pass1.CompletedRuns[0].OptionsSnapshot.MaxTokens, "Campaign must propagate MaxTokens");

        var switchesBeforePass2 = mockAt.SwitchCalls.Count;
        var pass2 = await CampaignRunner.RunAsync(new CampaignPlan
        {
            AutoTunerUrl = mockAt.BaseUrl,
            AutoTunerSidecarPath = Path.Combine(tempDir, "nonexistent_control_api.json"),
            SelectedModelIds = ["resume-model-q8_0"],
            SelectedRuntimeIds = ["llama-vulkan"],
            KvSweepModes = ["default"],
            ReasoningSweepLevels = ["off", "low"],
            ResumeCompletedFromArchive = true,
            BaseOptions = new BenchmarkOptions
            {
                SuiteProfile = SuiteProfileKind.QuickScreening,
                EnabledPillars = [PillarId.BfclTools],
                MaxTokens = 16_384,
                AssetDirectory = paths.AssetRoot,
                ArchiveDirectory = archiveDir,
                ToolchainOverride = toolchain
            }
        }).ConfigureAwait(false);

        TestAssert.Equal(CampaignItemStatus.Skipped, pass2.Items[0].Status, "Resume pass 2 must skip already archived 'off' run");
        TestAssert.Equal(CampaignItemStatus.Completed, pass2.Items[1].Status, "Resume pass 2 must execute remaining 'low' run");
        TestAssert.Equal(1, pass2.CompletedRuns.Count, "Resume pass 2 must run only 1 remaining item");
        TestAssert.Equal(switchesBeforePass2 + 1, mockAt.SwitchCalls.Count, "Skipped resume item must not trigger an AutoTuner switch");
    }

    private static async Task TestIncrementalCheckpointAndUniversal6PillarAugmentAsync(string tempDir)
    {
        var paths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions { ExplicitDataRoot = tempDir });
        var suite = SuiteManifestLoader.LoadOrThrow(paths.AssetRoot);
        var toolchain = await ToolchainLocator.DiscoverAsync(validateVersions: true).ConfigureAwait(false);

        const string validOs06Bundle = """
            === FILE: README.md ===
            # PandaLight RPG Test Bundle
            Offline modular Canvas RPG over static HTTP server.

            === FILE: styles.css ===
            body { margin: 0; background: #0f172a; color: #f8fafc; font-family: sans-serif; display: grid; place-items: center; min-height: 100vh; }
            canvas { width: 960px; height: 540px; border: 2px solid #38bdf8; display: block; }

            === FILE: index.html ===
            <!DOCTYPE html>
            <html lang="en">
            <head><meta charset="utf-8" /><title>PandaLight</title><link rel="stylesheet" href="styles.css" /></head>
            <body>
              <button id="start-btn" type="button">New Game</button>
              <canvas id="game" width="960" height="540"></canvas>
              <script type="module" src="src/main.js"></script>
            </body>
            </html>

            === FILE: src/world.js ===
            export function generateFloor(seed, floor) {
              const minimap = [seed, floor, 'boss', 'chest', 'merchant', 'quest', 'portal'];
              return { seed, floor, minimap, reachable: true };
            }

            === FILE: src/state.js ===
            export function createEquipState() {
              return { weapon: 'Bamboo Staff', armor: 'Jade Vest', accessory: 'Lantern Charm' };
            }
            export function saveState(state) {
              if (typeof localStorage !== 'undefined') localStorage.setItem('pandalight_save', JSON.stringify(state));
            }

            === FILE: src/main.js ===
            import { generateFloor } from './world.js';
            import { createEquipState, saveState } from './state.js';
            const canvas = document.getElementById('game');
            const ctx = canvas.getContext('2d');
            canvas.addEventListener('contextmenu', e => e.preventDefault());
            function render() {
              const g = ctx.createRadialGradient(480, 270, 12, 480, 270, 260);
              g.addColorStop(0, '#38bdf8');
              g.addColorStop(1, '#0f172a');
              ctx.fillStyle = g;
              ctx.fillRect(0, 0, 960, 540);
              ctx.fillStyle = '#fbbf24';
              ctx.fillRect(420, 220, 120, 100);
            }
            document.getElementById('start-btn').addEventListener('click', () => {
              const world = generateFloor(42, 1);
              const eq = createEquipState();
              saveState({ world, eq });
              requestAnimationFrame(() => render());
            });
            render();

            === FILE: src/world.test.js ===
            import assert from 'node:assert/strict';
            import { generateFloor } from './world.js';
            const f = generateFloor(123, 5);
            assert.equal(f.reachable, true);
            """;

        var bfclByPrompt = suite.BfclTools.Scenarios.ToDictionary(s => s.Prompt.Trim(), StringComparer.Ordinal);
        var bfclResponder = TestFixtures.CreateBfclResponder(suite.BfclTools);
        var bidiResponder = TestFixtures.CreateBidiPerturbResponder(suite.BidiPerturb);
        var oneShotByPrompt = suite.OneShotRepo.Tasks.ToDictionary(t => t.PromptText.Trim(), StringComparer.Ordinal);
        var bidiPrompts = suite.BidiPerturb.Quartets
            .SelectMany(q => new[] { q.FwdPrompt.Trim(), q.InvPrompt.Trim(), q.CfPrompt.Trim(), q.IsoPrompt.Trim() })
            .ToHashSet(StringComparer.Ordinal);

        await using var mockLlama = new MockLlamaServer
        {
            ModelId = "Checkpoint-Augment-Test-Q8_0",
            ModelFtype = "Q8_0",
            SystemInfo = "Vulkan : Radeon AI PRO | CPU : AVX2",
            ContextSize = 65_536,
            ModelTrainContextSize = 131_072
        };

        mockLlama.ChatResponder = (req, root) =>
        {
            var trimmed = req.UserPrompt.Trim();
            foreach (var codeTask in suite.CodeHybrid.Tasks)
            {
                if (trimmed.Contains($"Task ID: {codeTask.Id} ", StringComparison.Ordinal))
                {
                    var fence = codeTask.Language.ToLowerInvariant() switch
                    {
                        "python" => "python",
                        "javascript" or "js" => "javascript",
                        "csharp" or "c#" or "cs" => "csharp",
                        "rust" or "rs" => "rust",
                        _ => "cpp"
                    };
                    return new MockChatReply(AssistantContent: $"```{fence}\n{codeTask.ReferenceSolution}\n```");
                }
            }

            if (bfclByPrompt.ContainsKey(trimmed))
            {
                return bfclResponder(req, root);
            }

            if (oneShotByPrompt.TryGetValue(trimmed, out var osTask))
            {
                var content = osTask.Id switch
                {
                    "OS-01" => TestFixtures.BuildValidOs01Html(),
                    "OS-02" => TestFixtures.BuildOs02TimerFakeHtml(),
                    "OS-03" => TestFixtures.BuildOs03KeynoteHtml(),
                    "OS-04" => "<!DOCTYPE html><html><body><canvas id=\"c\" width=\"640\" height=\"360\"></canvas><script>const c=document.getElementById('c').getContext('2d');c.fillRect(0,0,640,360);</script></body></html>",
                    "OS-05" => TestFixtures.BuildValidOs05BrowserOsHtml(),
                    "OS-06" => validOs06Bundle,
                    _ => "<html></html>"
                };
                return new MockChatReply(AssistantContent: content);
            }

            if (req.ToolsCount >= 5 && req.SystemPrompt.Contains("coding-agent harness", StringComparison.OrdinalIgnoreCase))
            {
                return new MockChatReply(AssistantContent: "Finished workspace check.");
            }

            if (bidiPrompts.Contains(trimmed))
            {
                return bidiResponder(req, root);
            }

            return new MockChatReply(AssistantContent: MockLlamaServer.SolveRulerPromptOrFallback(req.UserPrompt));
        };

        // Part A: Incremental per-pillar checkpoint + .stop_after_pillar sentinel during RunSingleAsync.
        var chkPaths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions
        {
            ExplicitAssetRoot = paths.AssetRoot,
            ExplicitDataRoot = Path.Combine(tempDir, "chk_root")
        });
        var runDir = Path.Combine(chkPaths.RunsRoot, "chk_run");
        Directory.CreateDirectory(runDir);
        var bidiSeenDuringPausedRun = false;

        var pausedRun = await BenchmarkRunner.RunSingleAsync(
            new BenchmarkOptions
            {
                ServerUrl = mockLlama.BaseUrl,
                Model = mockLlama.ModelId,
                SuiteProfile = SuiteProfileKind.QuickScreening,
                EnabledPillars = [PillarId.BfclTools, PillarId.BidiPerturb],
                OutputDirectory = runDir,
                ArchiveDirectory = chkPaths.ArchiveRoot,
                AssetDirectory = chkPaths.AssetRoot,
                ToolchainOverride = toolchain
            },
            itemCompleted: item =>
            {
                if (item.PillarId == PillarId.BfclTools)
                {
                    File.WriteAllText(Path.Combine(runDir, ".stop_after_pillar"), "pause");
                }
                else if (item.PillarId == PillarId.BidiPerturb)
                {
                    bidiSeenDuringPausedRun = true;
                }
            }).ConfigureAwait(false);

        TestAssert.False(pausedRun.IsComplete, "Paused run after .stop_after_pillar must have IsComplete == false");
        TestAssert.False(bidiSeenDuringPausedRun, "BidiPerturb must not run after .stop_after_pillar sentinel was created during BfclTools");
        TestAssert.True(pausedRun.Pillars.ContainsKey(PillarId.BfclTools), "Paused run must contain BfclTools checkpoint");
        TestAssert.False(pausedRun.Pillars.ContainsKey(PillarId.BidiPerturb), "Paused run must NOT contain BidiPerturb");
        TestAssert.True(pausedRun.RunNotes.Any(n => n.Contains(".stop_after_pillar", StringComparison.Ordinal)), "RunNotes must record .stop_after_pillar pause");
        TestAssert.True(File.Exists(Path.Combine(runDir, "run_result.json")), "Paused run must persist run_result.json");
        var chkArchives = ArchiveStore.LoadFromDirectory(chkPaths.ArchiveRoot);
        TestAssert.Equal(1, chkArchives.Count, "Paused checkpoint run must yield exactly 1 archive record");
        TestAssert.False(chkArchives[0].IsComplete, "Archived paused checkpoint record must have IsComplete == false");

        // Part B: Universal 5-pillar AugmentArchivedRunWithPillarAsync + Error placeholder replacement + OfficialFull promotion.
        var fullPaths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions
        {
            ExplicitAssetRoot = paths.AssetRoot,
            ExplicitDataRoot = Path.Combine(tempDir, "full_aug_root")
        });
        var fullRunDir = Path.Combine(fullPaths.RunsRoot, "partial_official_run");
        Directory.CreateDirectory(fullRunDir);

        var errRulerItem = new PillarItemResult
        {
            ItemId = "RUL-ERR-PLACEHOLDER",
            PillarId = PillarId.RulerCtx,
            Category = "MK-NIAH",
            SubCategory = "32k",
            Tier = "32768",
            ScoreBps = 0L,
            Passed = false,
            Status = "Error",
            VerificationLog = "Connection refused after AutoTuner stop"
        };
        var errBfclItem = new PillarItemResult
        {
            ItemId = "BFCL-ERR-PLACEHOLDER",
            PillarId = PillarId.BfclTools,
            Category = "CAT-1",
            SubCategory = "cloud",
            Tier = "Simple",
            ScoreBps = 0L,
            Passed = false,
            Status = "Error",
            VerificationLog = "Connection refused after AutoTuner stop"
        };

        var errOsItem = new PillarItemResult
        {
            ItemId = "OS-01",
            PillarId = PillarId.OneShotRepo,
            Category = "single_file_html",
            SubCategory = "interdimensional_cat_agency",
            Tier = "OS-01",
            ScoreBps = 0L,
            Passed = false,
            Status = "Error",
            VerificationLog = "Connection refused after AutoTuner stop"
        };

        var seedPartial = new BenchmarkRunResult
        {
            RecordId = "aug5pillar0123456789abcdef01234567",
            RunId = "partial_official_run",
            ToolVersion = BenchmarkDefaults.ToolVersion,
            SuiteId = BenchmarkDefaults.SuiteId,
            SuiteManifestSha256 = suite.ManifestSha256,
            SuiteProfile = SuiteProfileKind.OfficialFull,
            IsComplete = false,
            IsOfficialComparable = false,
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-15),
            CompletedAt = DateTimeOffset.UtcNow.AddMinutes(-10),
            ModelId = mockLlama.ModelId,
            ModelIdentity = ModelIdentity.Parse(mockLlama.ModelId, "Q8_0"),
            ServerMetadata = new ServerRuntimeInfo
            {
                Engine = "llama.cpp",
                EngineVersion = "b13331",
                Backend = "hip",
                KvTypeK = "q4_0",
                KvTypeV = "q4_0",
                ContextSize = 65_536,
                ModelTrainContextSize = 131_072
            },
            Seed = 12345,
            OptionsSnapshot = new BenchmarkOptions
            {
                SuiteProfile = SuiteProfileKind.OfficialFull,
                Model = mockLlama.ModelId
            },
            Pillars = new Dictionary<string, PillarSummaryResult>(StringComparer.OrdinalIgnoreCase)
            {
                [PillarId.RulerCtx] = new PillarSummaryResult
                {
                    PillarId = PillarId.RulerCtx,
                    DisplayName = PillarId.DisplayName(PillarId.RulerCtx),
                    ScoreBps = 0L,
                    ExecutedItems = 1,
                    PassedItems = 0,
                    TotalItems = 1,
                    Items = [errRulerItem]
                },
                [PillarId.BfclTools] = new PillarSummaryResult
                {
                    PillarId = PillarId.BfclTools,
                    DisplayName = PillarId.DisplayName(PillarId.BfclTools),
                    ScoreBps = 0L,
                    ExecutedItems = 1,
                    PassedItems = 0,
                    TotalItems = 1,
                    Items = [errBfclItem]
                },
                [PillarId.OneShotRepo] = new PillarSummaryResult
                {
                    PillarId = PillarId.OneShotRepo,
                    DisplayName = PillarId.DisplayName(PillarId.OneShotRepo),
                    ScoreBps = 0L,
                    ExecutedItems = 1,
                    PassedItems = 0,
                    TotalItems = 1,
                    Items = [errOsItem]
                }
            },
            AllItemsSorted = [errRulerItem, errBfclItem, errOsItem],
            RunDirectory = fullRunDir,
            EffectiveReasoningLevel = "medium"
        };

        ReasoningAnalyticsCalculator.EnrichAndSummarize(seedPartial);
        ReportWriter.WriteRunArtifacts(seedPartial, fullRunDir);
        ArchiveStore.SaveOrReplace(ArchiveStore.ToArchivedRecord(seedPartial), fullPaths.ArchiveRoot);

        var currentRec = ArchiveStore.LoadFromDirectory(fullPaths.ArchiveRoot).Single();
        var updatedRt = new ServerRuntimeInfo
        {
            Engine = "llama.cpp",
            EngineVersion = "b13400",
            Backend = "hip",
            KvTypeK = "q4_0",
            KvTypeV = "q4_0",
            ContextSize = 65_536,
            ModelTrainContextSize = 131_072
        };
        var augEndpointOpts = new BenchmarkOptions
        {
            ServerUrl = mockLlama.BaseUrl,
            Model = mockLlama.ModelId,
            PresetRuntime = updatedRt,
            AssetDirectory = fullPaths.AssetRoot,
            ArchiveDirectory = fullPaths.ArchiveRoot,
            ToolchainOverride = toolchain
        };

        var ordered6 = new[]
        {
            PillarId.CodeHybrid,
            PillarId.RulerCtx,
            PillarId.BfclTools,
            PillarId.OneShotRepo,
            PillarId.BidiPerturb,
            PillarId.AgenticHarness
        };

        for (var idx = 0; idx < ordered6.Length; idx++)
        {
            currentRec = await BenchmarkRunner.AugmentArchivedRunWithPillarAsync(
                currentRec,
                ordered6[idx],
                augEndpointOpts,
                fullPaths).ConfigureAwait(false);

            if (idx < ordered6.Length - 1)
            {
                TestAssert.False(currentRec.IsComplete, $"Before pillar 6 ({ordered6[idx]}), IsComplete must remain false");
                TestAssert.False(currentRec.IsOfficialComparable, $"Before pillar 6 ({ordered6[idx]}), IsOfficialComparable must remain false");
            }
        }

        var fullArchives = ArchiveStore.LoadFromDirectory(fullPaths.ArchiveRoot);
        TestAssert.Equal(1, fullArchives.Count, "6-pillar augmentation must keep 1 archive record without duplicates");
        TestAssert.Equal(seedPartial.RecordId, fullArchives[0].RecordId, "6-pillar augmentation must preserve original RecordId");
        TestAssert.True(currentRec.IsComplete, "After all 6 pillars succeed, IsComplete must promote to true");
        TestAssert.True(currentRec.IsOfficialComparable, "After all 6 OfficialFull pillars succeed, IsOfficialComparable must promote to true");

        foreach (var pid in PillarId.All)
        {
            TestAssert.True(currentRec.PillarScores.ContainsKey(pid), $"Final augmented archive must contain pillar '{pid}'");
            var pItems = currentRec.Items.Where(i => i.PillarId == pid).ToList();
            TestAssert.True(pItems.Count > 0, $"Final augmented archive must contain items for pillar '{pid}'");
            TestAssert.False(pItems.Any(i => string.Equals(i.Status, "Error", StringComparison.OrdinalIgnoreCase)),
                $"All Error placeholder items in '{pid}' must be replaced");
        }

        var finalRunJson = await File.ReadAllTextAsync(Path.Combine(fullRunDir, "run_result.json")).ConfigureAwait(false);
        var finalRunDeser = JsonSerializer.Deserialize<BenchmarkRunResult>(finalRunJson, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        })!;
        TestAssert.True(finalRunDeser.RunNotes.Any(n => n.Contains("on runtime 'b13400'", StringComparison.Ordinal)),
            "run_result.json RunNotes must log runtime version change b13400");

        // Part C: finish_reason == "length" single-shot guard (must NOT retry 3x across wire fallback modes).
        var lenSseChunk1 = JsonSerializer.Serialize(new
        {
            choices = new[] { new { delta = new { reasoning_content = "Long reasoning chain that exhausts max_tokens." }, finish_reason = (string?)null } }
        });
        var lenSseChunk2 = JsonSerializer.Serialize(new
        {
            choices = new[] { new { delta = new { }, finish_reason = "length" } }
        });
        var lenSseBody = $"data: {lenSseChunk1}\n\ndata: {lenSseChunk2}\n\ndata: [DONE]\n\n";
        using var lenHandler = new InlineSseHandler(lenSseBody);
        using var lenClient = new LlamaCppClient(TimeSpan.FromSeconds(30), handler: lenHandler);
        var lenResult = await lenClient.CreateChatCompletionAsync(
            "http://127.0.0.1:9999",
            "len-test-model",
            "sys",
            "Hard synthesis prompt",
            new LlamaRequestOptions
            {
                ReasoningEffort = "medium",
                MaxTokens = 16_384,
                AbortOnLoop = true,
                AbortOnReasoningLoop = true
            }).ConfigureAwait(false);
        TestAssert.Equal(1, lenHandler.CallCount, "finish_reason=length must stop after 1 HTTP attempt instead of 3x retries");
        TestAssert.Equal("length", lenResult.FinishReason, "finish_reason=length preserved");
        TestAssert.Equal(0, lenResult.DiscardedEmptyAttempts, "Single-shot length truncation must have 0 discarded attempts");

        // Part D: CampaignRunner --resume seamlessly resumes partial checkpoint in chkPaths.ArchiveRoot without re-running BfclTools.
        var sentinelFile = Path.Combine(runDir, ".stop_after_pillar");
        if (File.Exists(sentinelFile)) File.Delete(sentinelFile);
        mockLlama.ClearRecordedRequests();
        await using var mockAtResume = new MockAutoTunerServer(
            mockLlama,
            [new MockAutoTunerModelDef(mockLlama.ModelId, "Q8_0", 4.0, DefaultContextWindow: 65_536, NCtxTrain: 131_072)]);

        var resumeCampaign = await CampaignRunner.RunAsync(new CampaignPlan
        {
            AutoTunerUrl = mockAtResume.BaseUrl,
            AutoTunerSidecarPath = Path.Combine(tempDir, "nonexistent_control_api.json"),
            SelectedModelIds = [mockLlama.ModelId],
            SelectedRuntimeIds = ["llama-vulkan"],
            KvSweepModes = ["default"],
            ReasoningSweepLevels = ["default"],
            ResumeCompletedFromArchive = true,
            BaseOptions = new BenchmarkOptions
            {
                SuiteProfile = SuiteProfileKind.QuickScreening,
                EnabledPillars = [PillarId.BfclTools, PillarId.BidiPerturb],
                AssetDirectory = chkPaths.AssetRoot,
                ArchiveDirectory = chkPaths.ArchiveRoot,
                ToolchainOverride = toolchain
            }
        }).ConfigureAwait(false);

        TestAssert.Equal(1, resumeCampaign.Items.Count, "Partial resume campaign item count");
        TestAssert.Equal(CampaignItemStatus.Completed, resumeCampaign.Items[0].Status, "Partial resume item must promote to Completed");
        TestAssert.Equal(pausedRun.RecordId, resumeCampaign.Items[0].RecordId, "Partial resume must preserve checkpoint RecordId");
        var bfclRequestsDuringResume = mockLlama.ChatRequests.Count(r => bfclByPrompt.ContainsKey(r.UserPrompt.Trim()));
        TestAssert.Equal(0, bfclRequestsDuringResume, "Partial resume must NOT re-execute already completed BfclTools pillar");
        var resumedArchives = ArchiveStore.LoadFromDirectory(chkPaths.ArchiveRoot);
        TestAssert.Equal(1, resumedArchives.Count, "Partial resume must keep exactly 1 archive file");
        TestAssert.True(resumedArchives[0].IsComplete, "Resumed partial archive must now have IsComplete == true");
        TestAssert.True(resumedArchives[0].PillarScores.ContainsKey(PillarId.BfclTools)
                        && resumedArchives[0].PillarScores.ContainsKey(PillarId.BidiPerturb),
            "Resumed partial archive must contain both BfclTools and BidiPerturb");
    }

    private static async Task TestSharedDataPoolBundledAssetsAndMultiTurnReasoningAsync(string tempDir)
    {
        // Part A: Bare directory without benchmarks/ on disk materializes embedded BundledSuite and passes SHA-256 manifest validation.
        var bareDir = Path.Combine(tempDir, "bare_exe_dir");
        var bareDataRoot = Path.Combine(tempDir, "bare_data_root");
        Directory.CreateDirectory(bareDir);

        var barePaths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions
        {
            CurrentDirectory = bareDir,
            BaseDirectory = bareDir,
            ExplicitDataRoot = bareDataRoot
        });

        TestAssert.True(barePaths.AssetRoot.StartsWith(Path.GetFullPath(bareDataRoot), StringComparison.OrdinalIgnoreCase),
            $"Expected bundled AssetRoot under '{bareDataRoot}', got '{barePaths.AssetRoot}'");
        TestAssert.True(barePaths.RepositoryArchiveRoot is null, "Isolated explicit data root without IncludeRepositoryArchive must keep RepositoryArchiveRoot null");

        var bundledValidation = SuiteManifestLoader.LoadAndValidate(barePaths.AssetRoot);
        TestAssert.True(bundledValidation.IsValid && bundledValidation.LoadedSuite is not null,
            $"Bundled embedded suite failed manifest validation: {string.Join(" | ", bundledValidation.Errors)}");
        TestAssert.Equal(98, bundledValidation.LoadedSuite!.TotalFullTasks, "Bundled suite full task count");

        // Part B: Repository archive (<AssetRoot>/archive) resolution, One-Shot run fallback, and non-destructive SyncRepositorySeedToUserPool.
        var fakeRepoRoot = Path.Combine(tempDir, "fake_repo");
        Directory.CreateDirectory(Path.Combine(fakeRepoRoot, ".git"));
        var repoSuiteDir = Path.Combine(fakeRepoRoot, "benchmarks", BenchmarkDefaults.SuiteId);
        CopyDirectoryRecursive(Path.Combine(barePaths.AssetRoot, "benchmarks", BenchmarkDefaults.SuiteId), repoSuiteDir);

        var repoArchiveDir = Path.Combine(fakeRepoRoot, BenchmarkDefaults.RepositoryArchiveFolderName);
        var seedRunId = "20261219_000001_seed-model_Q8_0_default_aabbcc";
        var seedRec = new ArchivedRunRecord
        {
            RecordId = "aabbcc11223344556677889900112233",
            RunId = seedRunId,
            ModelId = "seed-model-q8_0",
            ModelFamily = "seed-model",
            Quant = "Q8_0",
            ModelGroupKey = "seed-model__Q8_0",
            IsComplete = true,
            IsOfficialComparable = true,
            StartedAt = new DateTimeOffset(2026, 12, 19, 1, 0, 0, TimeSpan.Zero),
            CompletedAt = new DateTimeOffset(2026, 12, 19, 2, 0, 0, TimeSpan.Zero),
            CompositeHarmonicBps = 7_500L,
            CompositeArithmeticBps = 7_500L,
            RunDirectory = string.Empty
        };
        ArchiveStore.SaveRecord(seedRec, repoArchiveDir);
        var repoOneShotDir = Path.Combine(repoArchiveDir, "runs", seedRunId, "oneshot", "OS-01_katzen_portal");
        Directory.CreateDirectory(repoOneShotDir);
        await File.WriteAllTextAsync(Path.Combine(repoOneShotDir, "index.html"), "<html><body>seed</body></html>").ConfigureAwait(false);

        var sharedUserData = Path.Combine(tempDir, "shared_user_pool");
        var repoPaths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions
        {
            CurrentDirectory = fakeRepoRoot,
            BaseDirectory = fakeRepoRoot,
            ExplicitDataRoot = sharedUserData,
            IncludeRepositoryArchive = true
        });

        TestAssert.True(repoPaths.RepositoryArchiveRoot is not null
                        && BenchmarkPathResolver.SamePath(repoPaths.RepositoryArchiveRoot, repoArchiveDir),
            $"RepositoryArchiveRoot must resolve to '{repoArchiveDir}', got '{repoPaths.RepositoryArchiveRoot}'");

        var resolvedBeforeSync = OneShotArtifactStore.ResolveRunDirectory(seedRec, repoPaths);
        TestAssert.True(resolvedBeforeSync is not null
                        && BenchmarkPathResolver.SamePath(resolvedBeforeSync, Path.Combine(repoArchiveDir, "runs", seedRunId)),
            $"ResolveRunDirectory must fall back to repository archive runs folder before sync, got '{resolvedBeforeSync}'");

        var importedCount = ArchiveStore.SyncRepositorySeedToUserPool(repoPaths);
        TestAssert.Equal(1, importedCount, "SyncRepositorySeedToUserPool imported count");
        TestAssert.Equal(0, ArchiveStore.SyncRepositorySeedToUserPool(repoPaths), "SyncRepositorySeedToUserPool must be idempotent");
        TestAssert.True(File.Exists(Path.Combine(sharedUserData, "Runs", seedRunId, "oneshot", "OS-01_katzen_portal", "index.html")),
            "SyncRepositorySeedToUserPool must copy playable One-Shot artifacts into shared Runs directory");

        // Standalone launch from outside fakeRepoRoot (using the same sharedUserData) now sees the synced run & One-Shot files!
        var standalonePaths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions
        {
            CurrentDirectory = bareDir,
            BaseDirectory = bareDir,
            ExplicitDataRoot = sharedUserData
        });
        var standaloneRecords = ArchiveStore.LoadAll(standalonePaths);
        TestAssert.Equal(1, standaloneRecords.Count, "Standalone EXE outside repo must see synced repository run");
        TestAssert.Equal(seedRec.RecordId, standaloneRecords[0].RecordId, "Standalone EXE recordId parity");
        var resolvedStandaloneRunDir = OneShotArtifactStore.ResolveRunDirectory(standaloneRecords[0], standalonePaths);
        TestAssert.True(resolvedStandaloneRunDir is not null
                        && BenchmarkPathResolver.SamePath(resolvedStandaloneRunDir, Path.Combine(sharedUserData, "Runs", seedRunId)),
            "Standalone EXE outside repo must resolve synced One-Shot run directory");

        // Part B2: User-pool -> Repository archive mirroring (completed runs exported with RunDirectory="",
        // public oneshot/agentic artifacts mirrored while binaries/.lake/logs excluded, incomplete checkpoints skipped,
        // idempotent re-sync ignores benign TotalBytes drift, and manual 4-axis review updates repo archive).
        var completedRunId = "20261221_120000_new-model_Q8_0_default_ddeeff";
        var completedRunDir = Path.Combine(sharedUserData, "Runs", completedRunId);
        var completedOneShotDir = Path.Combine(completedRunDir, "oneshot", "OS-01_katzen_portal");
        var completedAgenticDir = Path.Combine(completedRunDir, "agentic", "AG-01_skategame_cpp20");
        var completedAgenticLakeDir = Path.Combine(completedRunDir, "agentic", "AG-02_lean4_verified_ledger", "workspace", ".lake", "build");
        Directory.CreateDirectory(completedOneShotDir);
        Directory.CreateDirectory(completedAgenticDir);
        Directory.CreateDirectory(completedAgenticLakeDir);
        await File.WriteAllTextAsync(Path.Combine(completedOneShotDir, "index.html"), "<html><body>completed-os</body></html>").ConfigureAwait(false);
        await File.WriteAllBytesAsync(Path.Combine(completedOneShotDir, "preview.png"), [137, 80, 78, 71]).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(completedAgenticDir, "index.html"), "<html><body>completed-ag</body></html>").ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(completedAgenticDir, "skategame.exe"), "binary-should-be-excluded").ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(completedAgenticDir, "skategame.obj"), "obj-should-be-excluded").ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(completedAgenticDir, "compile_and_run.bat"), "@echo off").ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(completedAgenticDir, "compile_log.txt"), "cl log").ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(completedAgenticLakeDir, "cache.olean"), "lake-excluded").ConfigureAwait(false);

        var completedRec = new ArchivedRunRecord
        {
            RecordId = "ddeeff11223344556677889900112233",
            RunId = completedRunId,
            ModelId = "new-model-q8_0",
            ModelFamily = "new-model",
            Quant = "Q8_0",
            ModelGroupKey = "new-model__Q8_0",
            IsComplete = true,
            IsOfficialComparable = true,
            StartedAt = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero),
            CompletedAt = new DateTimeOffset(2026, 12, 21, 13, 0, 0, TimeSpan.Zero),
            CompositeHarmonicBps = 8_100L,
            CompositeArithmeticBps = 8_200L,
            RunDirectory = completedRunDir,
            OneShotDiagnostics = new OneShotDiagnosticsSummary
            {
                PillarScoreBps = 7_500L,
                TotalItems = 1,
                TaskScoresBps = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { ["OS-01"] = 7_500L },
                Artifacts = new Dictionary<string, OneShotArtifactRecord>(StringComparer.OrdinalIgnoreCase)
                {
                    ["OS-01"] = new OneShotArtifactRecord { TaskId = "OS-01", Slug = "katzen_portal", TotalBytes = 1234 }
                }
            }.WithRecalculatedScores()
        };
        ArchiveStore.SaveRecord(completedRec, repoPaths.ArchiveRoot);

        var inProgressRec = new ArchivedRunRecord
        {
            RecordId = "99887766554433221100ffeeddccbbaa",
            RunId = "20261221_140000_partial-model_Q6_K_default_998877",
            ModelId = "partial-model-q6_k",
            ModelFamily = "partial-model",
            Quant = "Q6_K",
            ModelGroupKey = "partial-model__Q6_K",
            IsComplete = false,
            IsOfficialComparable = false,
            StartedAt = new DateTimeOffset(2026, 12, 21, 14, 0, 0, TimeSpan.Zero),
            CompletedAt = new DateTimeOffset(2026, 12, 21, 14, 10, 0, TimeSpan.Zero),
            CompositeHarmonicBps = 0L,
            CompositeArithmeticBps = 4_000L,
            RunDirectory = Path.Combine(sharedUserData, "Runs", "20261221_140000_partial-model_Q6_K_default_998877")
        };
        ArchiveStore.SaveRecord(inProgressRec, repoPaths.ArchiveRoot);

        // Also mutate benign TotalBytes on seedRec in user pool; sync must NOT churn existing committed repo JSON.
        var userSeedMutated = seedRec with
        {
            RunDirectory = Path.Combine(sharedUserData, "Runs", seedRunId),
            OneShotDiagnostics = new OneShotDiagnosticsSummary
            {
                PillarScoreBps = 0L,
                Artifacts = new Dictionary<string, OneShotArtifactRecord>(StringComparer.OrdinalIgnoreCase)
                {
                    ["OS-01"] = new OneShotArtifactRecord { TaskId = "OS-01", Slug = "katzen_portal", TotalBytes = 999_999 }
                }
            }.WithRecalculatedScores()
        };
        ArchiveStore.SaveOrReplace(userSeedMutated, repoPaths.ArchiveRoot);

        var syncRes1 = ArchiveStore.SyncUserPoolToRepositoryArchive(repoPaths);
        TestAssert.Equal(1, syncRes1.ExportedRecords, "SyncUserPoolToRepositoryArchive must export only the completed new run");
        TestAssert.Equal(0, syncRes1.UpdatedRecords, "Benign TotalBytes/RunDirectory drift on existing repo run must not trigger update");
        TestAssert.True(syncRes1.SyncedRunFolders >= 1, "SyncUserPoolToRepositoryArchive must copy public run artifacts");

        var repoRecordsAfterSync = ArchiveStore.LoadFromDirectory(repoArchiveDir);
        TestAssert.Equal(2, repoRecordsAfterSync.Count, "Repo archive must contain seed + completed run (excluding incomplete checkpoint)");
        var exportedCompleted = repoRecordsAfterSync.Single(r => string.Equals(r.RecordId, completedRec.RecordId, StringComparison.OrdinalIgnoreCase));
        TestAssert.Equal(string.Empty, exportedCompleted.RunDirectory, "Mirrored repo archive record must strip local RunDirectory");
        TestAssert.True(File.Exists(Path.Combine(repoArchiveDir, "runs", completedRunId, "oneshot", "OS-01_katzen_portal", "index.html")),
            "Mirrored repo archive must include public oneshot index.html");
        TestAssert.True(File.Exists(Path.Combine(repoArchiveDir, "runs", completedRunId, "agentic", "AG-01_skategame_cpp20", "index.html")),
            "Mirrored repo archive must include public agentic workbench index.html");
        TestAssert.True(!File.Exists(Path.Combine(repoArchiveDir, "runs", completedRunId, "agentic", "AG-01_skategame_cpp20", "skategame.exe")),
            "Mirrored repo archive must exclude .exe binaries");
        TestAssert.True(!File.Exists(Path.Combine(repoArchiveDir, "runs", completedRunId, "agentic", "AG-01_skategame_cpp20", "skategame.obj")),
            "Mirrored repo archive must exclude .obj binaries");
        TestAssert.True(!File.Exists(Path.Combine(repoArchiveDir, "runs", completedRunId, "agentic", "AG-01_skategame_cpp20", "compile_and_run.bat")),
            "Mirrored repo archive must exclude .bat scripts");
        TestAssert.True(!File.Exists(Path.Combine(repoArchiveDir, "runs", completedRunId, "agentic", "AG-01_skategame_cpp20", "compile_log.txt")),
            "Mirrored repo archive must exclude compile_log.txt");
        TestAssert.True(!Directory.Exists(Path.Combine(repoArchiveDir, "runs", completedRunId, "agentic", "AG-02_lean4_verified_ledger", "workspace", ".lake")),
            "Mirrored repo archive must exclude .lake build caches");

        // Idempotent second sync: 0 exported, 0 updated, 0 run folders rewritten.
        var syncRes2 = ArchiveStore.SyncUserPoolToRepositoryArchive(repoPaths);
        TestAssert.Equal(0, syncRes2.ExportedRecords, "Second SyncUserPoolToRepositoryArchive must export 0");
        TestAssert.Equal(0, syncRes2.UpdatedRecords, "Second SyncUserPoolToRepositoryArchive must update 0");
        TestAssert.Equal(0, syncRes2.SyncedRunFolders, "Second SyncUserPoolToRepositoryArchive must copy 0 unchanged artifact folders");

        // Saving a manual 4-axis review updates the mirrored repo scorecard and mirrors manual_reviews.json.
        var reviewedCompleted = await OneShotArtifactStore.SaveManualReviewAsync(
            completedRec,
            new OneShotManualReview
            {
                TaskId = "OS-01",
                OverallScoreBps = 9_000L,
                VisualDesignScore10 = 9,
                FunctionalityScore10 = 9,
                CreativityScore10 = 9,
                PromptFidelityScore10 = 9,
                Notes = "Mirrored review test"
            },
            repoPaths,
            regenerateHtml: false).ConfigureAwait(false);
        TestAssert.Equal(1, reviewedCompleted.OneShotDiagnostics?.ManualReviewedCount ?? 0, "User pool manual review count");
        var repoReviewed = ArchiveStore.LoadFromDirectory(repoArchiveDir)
            .Single(r => string.Equals(r.RecordId, completedRec.RecordId, StringComparison.OrdinalIgnoreCase));
        TestAssert.Equal(1, repoReviewed.OneShotDiagnostics?.ManualReviewedCount ?? 0, "Mirrored repo archive must reflect saved manual review");
        TestAssert.Equal(string.Empty, repoReviewed.RunDirectory, "Updated mirrored repo archive must keep RunDirectory empty");
        TestAssert.True(File.Exists(Path.Combine(repoArchiveDir, "runs", completedRunId, "oneshot", "manual_reviews.json")),
            "Mirrored repo archive must include oneshot/manual_reviews.json");

        // Public comparison HTML built directly from repoArchiveDir bundles runs/ and contains zero workstation paths.
        var publicOutDir = Path.Combine(tempDir, "public_out");
        var (publicHtmlPath, _) = ComparisonHtmlWriter.WriteReports(repoArchiveDir, ComparisonGroupBy.Auto, publicOutDir);
        var publicHtml = await File.ReadAllTextAsync(publicHtmlPath).ConfigureAwait(false);
        TestAssert.True(publicHtml.Contains("<!DOCTYPE html>", StringComparison.OrdinalIgnoreCase), "Public HTML doctype");
        TestAssert.True(!publicHtml.Contains(@"C:\Users", StringComparison.OrdinalIgnoreCase)
                        && !publicHtml.Contains(@"AppData\Local", StringComparison.OrdinalIgnoreCase)
                        && !publicHtml.Contains(@"L:\GitHub", StringComparison.OrdinalIgnoreCase),
            "Public HTML must not contain workstation paths");
        TestAssert.True(File.Exists(Path.Combine(publicOutDir, "runs", completedRunId, "oneshot", "OS-01_katzen_portal", "index.html")),
            "Public comparison bundle must include mirrored One-Shot HTML");
        TestAssert.True(File.Exists(Path.Combine(publicOutDir, "runs", completedRunId, "oneshot", "OS-01_katzen_portal", "preview.png")),
            "Public comparison bundle must include mirrored One-Shot preview.png");

        // Part C: Multi-turn ChatMessageInput preserves reasoning_content and normalizes blank tool_calls arguments to "{}".
        var capturedBodies = new List<string>();
        var captureHandler = new FuncHttpMessageHandler(async (req, ct) =>
        {
            var body = req.Content is not null ? await req.Content.ReadAsStringAsync(ct).ConfigureAwait(false) : string.Empty;
            capturedBodies.Add(body);
            var okJson = """
                {"id":"chatcmpl-test","object":"chat.completion","choices":[{"index":0,"message":{"role":"assistant","content":"Done."},"finish_reason":"stop"}],"usage":{"prompt_tokens":10,"completion_tokens":4}}
                """;
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(okJson, System.Text.Encoding.UTF8, "application/json")
            };
        });

        using var client = new LlamaCppClient(TimeSpan.FromSeconds(10), handler: captureHandler);
        var messages = new List<ChatMessageInput>
        {
            ChatMessageInput.User("Check cluster status."),
            ChatMessageInput.Assistant(
                null,
                [new ChatToolCall { Id = "call_1", Function = new ChatToolCallFunction { Name = "get_status", Arguments = "   " } }],
                reasoningContent: "Inspecting cluster status before mutating."),
            ChatMessageInput.Tool("call_1", "get_status", "{\"ok\":true}")
        };
        var reply = await client.CreateChatCompletionAsync(
            "http://127.0.0.1:9999",
            "muse-glimmer-1.5-30b",
            messages,
            new LlamaRequestOptions { SkipResponseFormat = true, AbortOnLoop = false }).ConfigureAwait(false);

        TestAssert.Equal("Done.", reply.AssistantContent, "Multi-turn completion response");
        TestAssert.True(capturedBodies.Count == 1, $"Expected 1 wire request, got {capturedBodies.Count}");
        using var reqDoc = JsonDocument.Parse(capturedBodies[0]);
        var assistantMsg = reqDoc.RootElement.GetProperty("messages")[1];
        TestAssert.Equal("Inspecting cluster status before mutating.", assistantMsg.GetProperty("reasoning_content").GetString(),
            "Assistant turn must preserve reasoning_content on the wire");
        TestAssert.Equal("{}", assistantMsg.GetProperty("tool_calls")[0].GetProperty("function").GetProperty("arguments").GetString(),
            "Blank tool_calls.function.arguments must be normalized to '{}' for strict Jinja templates");
    }

    private static async Task TestPerTaskCheckpointAndPillarExecutionOrderAsync(string tempDir)
    {
        // 1. Verify execution order: One-Shot first, Agentic Harness second, shorter pillars next, RULER long-context last.
        var fullOrder = BenchmarkRunner.GetResolvedEnabledPillars(new BenchmarkOptions
        {
            SuiteProfile = SuiteProfileKind.OfficialFull,
            EnabledPillars = PillarId.All
        });
        TestAssert.Equal(6, fullOrder.Count, "OfficialFull must include all 6 pillars");
        TestAssert.Equal(PillarId.OneShotRepo, fullOrder[0], "One-Shot Repo must execute first");
        TestAssert.Equal(PillarId.AgenticHarness, fullOrder[1], "Agentic Harness must execute second");
        TestAssert.Equal(PillarId.BfclTools, fullOrder[2], "BFCL Tool Calling must execute third");
        TestAssert.Equal(PillarId.BidiPerturb, fullOrder[3], "Bidirectional & Perturbation must execute fourth");
        TestAssert.Equal(PillarId.CodeHybrid, fullOrder[4], "Code Hybrid must execute fifth");
        TestAssert.Equal(PillarId.RulerCtx, fullOrder[5], "RULER Long-Context must execute last");

        // 2. Verify per-task checkpointing writes run_result.json, run_summary.md, and Archive
        // immediately after the first completed task (before the whole pillar finishes).
        var paths = BenchmarkPathResolver.Resolve();
        var suite = SuiteManifestLoader.LoadOrThrow(paths.AssetRoot);
        var bfclResponder = TestFixtures.CreateBfclResponder(suite.BfclTools);
        await using var mockLlama = new MockLlamaServer
        {
            ModelId = "PerTask-Checkpoint-Test-Q8_0",
            ModelFtype = "Q8_0",
            ContextSize = 65_536,
            ModelTrainContextSize = 131_072
        };
        mockLlama.ChatResponder = (req, root) => bfclResponder(req, root);

        var chkPaths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions
        {
            ExplicitAssetRoot = paths.AssetRoot,
            ExplicitDataRoot = Path.Combine(tempDir, "per_task_chk")
        });
        var runDir = Path.Combine(chkPaths.RunsRoot, "per_task_run");
        Directory.CreateDirectory(runDir);

        var observedFirstTaskInDiskJson = false;
        var observedFirstTaskInSummaryMd = false;
        var observedFirstTaskInArchive = false;
        var seenCount = 0;

        using var abortCts = new CancellationTokenSource();
        var abortedRun = await BenchmarkRunner.RunSingleAsync(
            new BenchmarkOptions
            {
                ServerUrl = mockLlama.BaseUrl,
                Model = mockLlama.ModelId,
                SuiteProfile = SuiteProfileKind.QuickScreening,
                EnabledPillars = [PillarId.BfclTools, PillarId.RulerCtx],
                OutputDirectory = runDir,
                ArchiveDirectory = chkPaths.ArchiveRoot,
                AssetDirectory = chkPaths.AssetRoot,
                ToolchainOverride = await ToolchainLocator.DiscoverAsync(validateVersions: false).ConfigureAwait(false)
            },
            itemCompleted: item =>
            {
                seenCount++;
                if (seenCount == 1)
                {
                    var jsonPath = Path.Combine(runDir, "run_result.json");
                    var mdPath = Path.Combine(runDir, "run_summary.md");
                    if (File.Exists(jsonPath))
                    {
                        observedFirstTaskInDiskJson = File.ReadAllText(jsonPath).Contains(item.ItemId, StringComparison.OrdinalIgnoreCase);
                    }
                    if (File.Exists(mdPath))
                    {
                        observedFirstTaskInSummaryMd = File.ReadAllText(mdPath).Contains(item.ItemId, StringComparison.OrdinalIgnoreCase);
                    }
                    var arch = ArchiveStore.LoadFromDirectory(chkPaths.ArchiveRoot);
                    observedFirstTaskInArchive = arch.Count == 1
                        && !arch[0].IsComplete
                        && arch[0].Items.Any(i => string.Equals(i.ItemId, item.ItemId, StringComparison.OrdinalIgnoreCase));
                    abortCts.Cancel();
                }
            },
            manualAbortToken: abortCts.Token).ConfigureAwait(false);

        TestAssert.True(observedFirstTaskInDiskJson, "First completed task must already be persisted in run_result.json mid-pillar");
        TestAssert.True(observedFirstTaskInSummaryMd, "First completed task must already be listed in run_summary.md mid-pillar");
        TestAssert.True(observedFirstTaskInArchive, "First completed task must already be persisted in Archive mid-pillar");
        TestAssert.False(abortedRun.IsComplete, "Aborted mid-pillar run must have IsComplete == false");
        TestAssert.True(abortedRun.Pillars.TryGetValue(PillarId.BfclTools, out var partialBfcl) && partialBfcl.ExecutedItems >= 1,
            "Mid-pillar abort must preserve already-completed tasks of the interrupted pillar");
    }

    private static async Task TestTaskRequeryProvenanceAndLiveDashboardStreamingAsync(string tempDir)
    {
        // 1. Direct rule checks for CountsAsPriorEvaluatedAttempt
        TestAssert.False(BenchmarkRunner.CountsAsPriorEvaluatedAttempt(null, false), "null status must not count");
        TestAssert.False(BenchmarkRunner.CountsAsPriorEvaluatedAttempt("", false), "empty status must not count");
        TestAssert.False(BenchmarkRunner.CountsAsPriorEvaluatedAttempt("Error", false), "Error status must not count");
        TestAssert.False(BenchmarkRunner.CountsAsPriorEvaluatedAttempt("SkippedServerContextLimit", false), "SkippedServerContextLimit must not count");
        TestAssert.False(BenchmarkRunner.CountsAsPriorEvaluatedAttempt("SkippedModelContextLimit", false), "SkippedModelContextLimit must not count");
        TestAssert.False(BenchmarkRunner.CountsAsPriorEvaluatedAttempt("Passed", true), "skippedDueToContextLimit=true must not count");
        TestAssert.True(BenchmarkRunner.CountsAsPriorEvaluatedAttempt("Passed", false), "Passed must count");
        TestAssert.True(BenchmarkRunner.CountsAsPriorEvaluatedAttempt("Partial", false), "Partial must count");
        TestAssert.True(BenchmarkRunner.CountsAsPriorEvaluatedAttempt("Failed", false), "Failed must count");

        var paths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions
        {
            ExplicitDataRoot = Path.Combine(tempDir, "root")
        });
        var suite = SuiteManifestLoader.LoadOrThrow(paths.AssetRoot);
        var toolchain = await ToolchainLocator.DiscoverAsync(validateVersions: false).ConfigureAwait(false);
        var bidiResponder = TestFixtures.CreateBidiPerturbResponder(suite.BidiPerturb);
        var bidiPrompts = suite.BidiPerturb.Quartets
            .SelectMany(q => new[] { q.FwdPrompt.Trim(), q.InvPrompt.Trim(), q.CfPrompt.Trim(), q.IsoPrompt.Trim() })
            .ToHashSet(StringComparer.Ordinal);
        var oneShotByPrompt = suite.OneShotRepo.Tasks.ToDictionary(t => t.PromptText.Trim(), StringComparer.Ordinal);

        var os01Valid = false;
        await using var mockLlama = new MockLlamaServer
        {
            ModelId = "Retry-Live-Model-Q4_K_M",
            ModelFtype = "Q4_K_M",
            SystemInfo = "Vulkan : TestGPU | CPU : AVX2",
            ContextSize = 65_536,
            ModelTrainContextSize = 524_288
        };

        mockLlama.ChatResponder = (req, root) =>
        {
            var trimmed = req.UserPrompt.Trim();
            if (oneShotByPrompt.TryGetValue(trimmed, out var osTask))
            {
                var content = osTask.Id switch
                {
                    "OS-01" => os01Valid ? TestFixtures.BuildValidOs01Html() : "no html artifact generated",
                    "OS-02" => TestFixtures.BuildOs02TimerFakeHtml(),
                    "OS-03" => TestFixtures.BuildOs03KeynoteHtml(),
                    "OS-04" => "<!DOCTYPE html><html><body><canvas id=\"c\" width=\"640\" height=\"360\"></canvas><script>const c=document.getElementById('c').getContext('2d');c.fillRect(0,0,640,360);</script></body></html>",
                    "OS-05" => TestFixtures.BuildValidOs05BrowserOsHtml(),
                    _ => "<html></html>"
                };
                return new MockChatReply(AssistantContent: content);
            }

            if (bidiPrompts.Contains(trimmed))
            {
                return bidiResponder(req, root);
            }

            return new MockChatReply(AssistantContent: MockLlamaServer.SolveRulerPromptOrFallback(req.UserPrompt));
        };

        var runDir = Path.Combine(paths.RunsRoot, "retry_live_run");
        Directory.CreateDirectory(runDir);

        var observedLiveHtmlMidRun = false;
        var observedAllRunsDefaultScopeMidRun = false;
        var observedLiveBadgeMidRun = false;
        var observedNoHttpUrlsMidRun = false;
        var midTaskCounter = 0;

        var initialRun = await BenchmarkRunner.RunSingleAsync(
            new BenchmarkOptions
            {
                ServerUrl = mockLlama.BaseUrl,
                Model = mockLlama.ModelId,
                SuiteProfile = SuiteProfileKind.QuickScreening,
                EnabledPillars = [PillarId.OneShotRepo, PillarId.RulerCtx],
                OutputDirectory = runDir,
                ArchiveDirectory = paths.ArchiveRoot,
                AssetDirectory = paths.AssetRoot,
                ToolchainOverride = toolchain
            },
            itemCompleted: _ =>
            {
                midTaskCounter++;
                if (midTaskCounter == 1)
                {
                    var htmlPath = Path.Combine(paths.ArchiveRoot, "_reports", "comparison.html");
                    if (File.Exists(htmlPath))
                    {
                        var html = File.ReadAllText(htmlPath);
                        observedLiveHtmlMidRun = true;
                        observedAllRunsDefaultScopeMidRun = html.Contains("\"defaultScope\":\"AllRuns\"", StringComparison.Ordinal);
                        observedLiveBadgeMidRun = html.Contains("⏳ Live", StringComparison.Ordinal);
                        observedNoHttpUrlsMidRun = !Regex.IsMatch(html, @"https?://", RegexOptions.IgnoreCase);
                    }
                }
            }).ConfigureAwait(false);

        TestAssert.True(observedLiveHtmlMidRun, "Mid-run per-task checkpoint must already generate _reports/comparison.html");
        TestAssert.True(observedAllRunsDefaultScopeMidRun, "Live comparison.html during incomplete run must default to AllRuns scope");
        TestAssert.True(observedLiveBadgeMidRun, "Live comparison.html must render the ⏳ Live badge for incomplete runs");
        TestAssert.True(observedNoHttpUrlsMidRun, "Live comparison.html must contain zero http(s):// URLs");

        var rec = ArchiveStore.LoadFromDirectory(paths.ArchiveRoot).Single();
        TestAssert.Equal(0, rec.TotalRequeryCount, "Initial run must have TotalRequeryCount == 0");

        var baseEndpointOpts = new BenchmarkOptions
        {
            ServerUrl = mockLlama.BaseUrl,
            Model = mockLlama.ModelId,
            AssetDirectory = paths.AssetRoot,
            ArchiveDirectory = paths.ArchiveRoot,
            ToolchainOverride = toolchain,
            ProbeRuntime = false,
            PresetRuntime = new ServerRuntimeInfo
            {
                Engine = "llama.cpp",
                EngineVersion = "b13525-test",
                Backend = "vulkan",
                ContextSize = 524_288,
                ModelTrainContextSize = 524_288
            }
        };

        // 2. Backfilling a MISSING pillar (BidiPerturb) must NOT count as a retry.
        rec = await BenchmarkRunner.AugmentArchivedRunWithPillarAsync(
            rec,
            PillarId.BidiPerturb,
            baseEndpointOpts,
            paths).ConfigureAwait(false);
        TestAssert.Equal(0, rec.TotalRequeryCount, "Backfilling missing BidiPerturb pillar must keep TotalRequeryCount == 0");
        TestAssert.Equal(0, rec.RequeriedTaskCount, "Backfilling missing pillar must keep RequeriedTaskCount == 0");

        // 3. Backfilling CONTEXT-SKIPPED RULER tiers must NOT count as a retry.
        TestAssert.True(rec.Items.Any(i => i.PillarId == PillarId.RulerCtx && i.SkippedDueToContextLimit),
            "Initial run at 64k must have context-skipped RULER tasks");
        mockLlama.ContextSize = 524_288;
        rec = await BenchmarkRunner.AugmentArchivedRunWithSkippedRulerAsync(
            rec,
            baseEndpointOpts,
            paths).ConfigureAwait(false);
        TestAssert.Equal(0, rec.TotalRequeryCount, "Backfilling skipped RULER tiers must keep TotalRequeryCount == 0");
        TestAssert.False(rec.Items.Any(i => i.PillarId == PillarId.RulerCtx && i.SkippedDueToContextLimit),
            "All skipped RULER tiers should now be executed after 512k backfill");

        // 4. Re-running a task whose previous status was "Error" must NOT count as a retry.
        var runJsonPath = Path.Combine(runDir, "run_result.json");
        var runJsonOpts = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        };
        var diskRun = JsonSerializer.Deserialize<BenchmarkRunResult>(File.ReadAllText(runJsonPath), runJsonOpts)!;
        var osPillar = diskRun.Pillars[PillarId.OneShotRepo];
        var os02Idx = osPillar.Items.FindIndex(i => string.Equals(i.ItemId, "OS-02", StringComparison.OrdinalIgnoreCase));
        TestAssert.True(os02Idx >= 0, "QuickScreening OneShotRepo must include OS-02");
        osPillar.Items[os02Idx] = osPillar.Items[os02Idx] with { Status = "Error", ScoreBps = 0, Passed = false };
        File.WriteAllText(runJsonPath, JsonSerializer.Serialize(diskRun, runJsonOpts));
        rec = ArchiveStore.ToArchivedRecord(diskRun);
        ArchiveStore.SaveOrReplace(rec, paths.ArchiveRoot);

        rec = await BenchmarkRunner.AugmentArchivedRunWithOneShotAsync(
            rec,
            ["OS-02"],
            baseEndpointOpts,
            paths).ConfigureAwait(false);
        var os02AfterErr = rec.Items.Single(i => i.PillarId == PillarId.OneShotRepo && i.ItemId == "OS-02");
        TestAssert.Equal(0, os02AfterErr.RequeryCount, "Re-running an Error task must NOT increment RequeryCount");
        TestAssert.Equal(0, rec.TotalRequeryCount, "TotalRequeryCount must remain 0 after Error re-run");

        // 5. Re-querying an already-evaluated task (OS-01: Failed -> Passed) MUST count as Retry #1.
        os01Valid = true;
        rec = await BenchmarkRunner.AugmentArchivedRunWithOneShotAsync(
            rec,
            ["OS-01"],
            baseEndpointOpts,
            paths).ConfigureAwait(false);
        var os01Retry1 = rec.Items.Single(i => i.PillarId == PillarId.OneShotRepo && i.ItemId == "OS-01");
        TestAssert.Equal(1, os01Retry1.RequeryCount, "Re-querying evaluated OS-01 must set RequeryCount == 1");
        TestAssert.True(os01Retry1.RequeryNote?.Contains("Retry #1", StringComparison.Ordinal) == true
                        && os01Retry1.RequeryNote.Contains("b13525-test", StringComparison.Ordinal),
            $"OS-01 RequeryNote must mention Retry #1 and runtime version, got: {os01Retry1.RequeryNote}");
        TestAssert.Equal(1, rec.TotalRequeryCount, "TotalRequeryCount must be 1");
        TestAssert.Equal(1, rec.RequeriedTaskCount, "RequeriedTaskCount must be 1");
        TestAssert.Equal(1, rec.RequeryAuditLog.Count, "RequeryAuditLog must have 1 entry");

        var summaryMd = File.ReadAllText(Path.Combine(runDir, "run_summary.md"));
        TestAssert.True(summaryMd.Contains("Counted Task Retries", StringComparison.Ordinal), "run_summary.md must report Counted Task Retries");
        TestAssert.True(summaryMd.Contains("(↻1)", StringComparison.Ordinal), "run_summary.md task table must show (↻1)");

        var finalHtml = File.ReadAllText(Path.Combine(paths.ArchiveRoot, "_reports", "comparison.html"));
        TestAssert.True(finalHtml.Contains("\"totalRequeryCount\":1", StringComparison.Ordinal), "comparison.html bundle must include totalRequeryCount:1");
        TestAssert.True(finalHtml.Contains("Retry #1", StringComparison.Ordinal), "comparison.html bundle must include Retry #1 audit entry");
        TestAssert.False(Regex.IsMatch(finalHtml, @"https?://", RegexOptions.IgnoreCase), "comparison.html must still contain zero http(s):// URLs");

        // 6. Re-querying OS-01 a second time MUST increment to Retry #2.
        rec = await BenchmarkRunner.AugmentArchivedRunWithOneShotAsync(
            rec,
            ["OS-01"],
            baseEndpointOpts,
            paths).ConfigureAwait(false);
        var os01Retry2 = rec.Items.Single(i => i.PillarId == PillarId.OneShotRepo && i.ItemId == "OS-01");
        TestAssert.Equal(2, os01Retry2.RequeryCount, "Second re-query of OS-01 must set RequeryCount == 2");
        TestAssert.Equal(2, rec.TotalRequeryCount, "TotalRequeryCount must be 2");
        TestAssert.Equal(1, rec.RequeriedTaskCount, "RequeriedTaskCount must still be 1 (one distinct task)");
        TestAssert.Equal(2, rec.RequeryAuditLog.Count, "RequeryAuditLog must contain both retries");

        // 7. Replacing a retired task slug (OS-05 skategame_cpp20 -> browser_os) must NOT count as a retry and must remove stale OS-05_skategame_cpp20 folder.
        var diskRunSlug = JsonSerializer.Deserialize<BenchmarkRunResult>(File.ReadAllText(runJsonPath), runJsonOpts)!;
        var osPillarSlug = diskRunSlug.Pillars[PillarId.OneShotRepo];
        var os05Idx = osPillarSlug.Items.FindIndex(i => string.Equals(i.ItemId, "OS-05", StringComparison.OrdinalIgnoreCase));
        TestAssert.True(os05Idx >= 0, "QuickScreening OneShotRepo must include OS-05");
        osPillarSlug.Items[os05Idx] = osPillarSlug.Items[os05Idx] with { SubCategory = "skategame_cpp20", RequeryCount = 0, RequeryNote = null };
        File.WriteAllText(runJsonPath, JsonSerializer.Serialize(diskRunSlug, runJsonOpts));
        var staleSkateDir = Path.Combine(runDir, "oneshot", "OS-05_skategame_cpp20");
        Directory.CreateDirectory(staleSkateDir);
        File.WriteAllText(Path.Combine(staleSkateDir, "skategame.cpp"), "// retired");
        rec = ArchiveStore.ToArchivedRecord(diskRunSlug);
        ArchiveStore.SaveOrReplace(rec, paths.ArchiveRoot);

        rec = await BenchmarkRunner.AugmentArchivedRunWithOneShotAsync(
            rec,
            ["OS-05"],
            baseEndpointOpts,
            paths).ConfigureAwait(false);
        var os05Replaced = rec.Items.Single(i => i.PillarId == PillarId.OneShotRepo && i.ItemId == "OS-05");
        TestAssert.Equal("browser_os", os05Replaced.SubCategory, "Replaced OS-05 must update SubCategory to browser_os");
        TestAssert.Equal(0, os05Replaced.RequeryCount, "Replacing retired slug skategame_cpp20 -> browser_os must NOT count as a retry");
        TestAssert.Equal(2, rec.TotalRequeryCount, "TotalRequeryCount must stay 2 after retired slug replacement");
        TestAssert.False(Directory.Exists(staleSkateDir), "Stale oneshot/OS-05_skategame_cpp20 folder must be deleted on slug replacement");
        TestAssert.True(File.Exists(Path.Combine(runDir, "oneshot", "OS-05_browser_os", "index.html")), "New OS-05_browser_os/index.html must exist");
    }

    private static async Task TestAgenticHarnessAndSwarmAsync(string tempDir)
    {
        // Part A: Formal ScoringKernel gates matching Lean 4 proofs.
        TestAssert.Equal(0L, ScoringKernel.ScoreAgenticItem(false, true, false, 10_000L), "Non-compiled agentic item must score 0");
        TestAssert.Equal(8_500L, ScoringKernel.ScoreAgenticItem(true, false, false, 10_000L), "Unverified compiled agentic item must cap at 8500 bps");
        TestAssert.Equal(2_500L, ScoringKernel.ScoreAgenticItem(true, true, true, 10_000L), "Negative constraint violation must cap at 2500 bps");
        TestAssert.Equal(10_000L, ScoringKernel.ScoreAgenticItem(true, true, false, 10_000L), "Compiled + selfVerified + clean checks must score 10000 bps");

        var paths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions { ExplicitDataRoot = tempDir });
        var suite = SuiteManifestLoader.LoadOrThrow(paths.AssetRoot);
        var toolchain = await ToolchainLocator.DiscoverAsync(validateVersions: true).ConfigureAwait(false);

        // Part B: All 4 reference solutions pass their native hidden oracles at 10,000 bps.
        var allowMissingLean = string.Equals(Environment.GetEnvironmentVariable("PANDABENCH_ALLOW_MISSING_LEAN_EXE"), "1", StringComparison.Ordinal);
        foreach (var agTask in suite.AgenticHarness.Tasks)
        {
            if (string.Equals(agTask.Id, "AG-02", StringComparison.OrdinalIgnoreCase) && !toolchain.Lean.Available && allowMissingLean)
            {
                Console.WriteLine("  [note] Skipping AG-02 live Lean 4 oracle execution under PANDABENCH_ALLOW_MISSING_LEAN_EXE=1.");
                continue;
            }
            var refDir = Path.Combine(tempDir, "ref_" + agTask.Id);
            Directory.CreateDirectory(refDir);
            foreach (var (rel, content) in agTask.StarterFiles)
            {
                var p = Path.Combine(refDir, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                File.WriteAllText(p, content);
            }
            foreach (var (rel, content) in agTask.ReferenceFiles)
            {
                var p = Path.Combine(refDir, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                File.WriteAllText(p, content);
            }

            var oracle = await AgenticHarnessEvaluator.EvaluateWorkspaceOracleAsync(agTask, refDir, toolchain).ConfigureAwait(false);
            TestAssert.True(oracle.Compiled && !oracle.NegativeConstraintViolated && oracle.ChecksBps == 10_000L && oracle.PassedChecks == oracle.TotalChecks,
                $"Reference solution failed for {agTask.Id}: compiled={oracle.Compiled}, negViol={oracle.NegativeConstraintViolated}, bps={oracle.ChecksBps}, log={oracle.VerificationLog}");
        }

        // Part C: Negative constraint gates across AG-01, AG-02, AG-03.
        var ag01 = suite.AgenticHarness.Tasks.Single(t => t.Id == "AG-01");
        var ag01BadDir = Path.Combine(tempDir, "bad_ag01");
        Directory.CreateDirectory(ag01BadDir);
        File.WriteAllText(Path.Combine(ag01BadDir, "skategame.cpp"), "#include <raylib.h>\nint main(){ return 0; }\n");
        var bad01 = await AgenticHarnessEvaluator.EvaluateWorkspaceOracleAsync(ag01, ag01BadDir, toolchain).ConfigureAwait(false);
        TestAssert.True(bad01.NegativeConstraintViolated && !bad01.Compiled, "AG-01 forbidden raylib header must violate constraints and fail compile");

        var ag02 = suite.AgenticHarness.Tasks.Single(t => t.Id == "AG-02");
        var ag02BadDir = Path.Combine(tempDir, "bad_ag02");
        Directory.CreateDirectory(ag02BadDir);
        foreach (var (rel, content) in ag02.ReferenceFiles)
        {
            var body = content;
            if (rel == "EscrowLedger.lean")
            {
                body = content.Replace("omega", "sorry", StringComparison.Ordinal);
                TestAssert.False(string.Equals(body, content, StringComparison.Ordinal), "AG-02 negative test must actually inject sorry");
            }
            File.WriteAllText(Path.Combine(ag02BadDir, rel), body);
        }
        var bad02 = await AgenticHarnessEvaluator.EvaluateWorkspaceOracleAsync(ag02, ag02BadDir, toolchain).ConfigureAwait(false);
        TestAssert.True(bad02.NegativeConstraintViolated, "AG-02 with sorry must trigger NegativeConstraintViolated");
        TestAssert.True(ScoringKernel.ScoreAgenticItem(bad02.Compiled, true, bad02.NegativeConstraintViolated, bad02.ChecksBps) <= 2_500L,
            "AG-02 with sorry must be capped at <= 2500 bps");

        var ag03 = suite.AgenticHarness.Tasks.Single(t => t.Id == "AG-03");
        var ag03BadDir = Path.Combine(tempDir, "bad_ag03");
        Directory.CreateDirectory(ag03BadDir);
        File.WriteAllText(Path.Combine(ag03BadDir, "module.bits"), "0x00 0x61 0x73 0x6d local.get 0\n");
        var bad03 = await AgenticHarnessEvaluator.EvaluateWorkspaceOracleAsync(ag03, ag03BadDir, toolchain).ConfigureAwait(false);
        TestAssert.True(bad03.NegativeConstraintViolated && !bad03.Compiled, "AG-03 hex/mnemonic text in module.bits must violate constraints and fail");

        // Part D: Full Multi-Turn Agentic Harness on AG-03 verifying path-traversal block & wasm_bits anti-loophole sandbox.
        await using var mockLlama = new MockLlamaServer
        {
            ModelId = "Agentic-Test-Model-Q8_0",
            ModelFtype = "Q8_0",
            ContextSize = 131_072,
            ModelTrainContextSize = 131_072
        };

        var ag03Turn = 0;
        var sawBlockedToolResults = new List<string>();
        mockLlama.ChatResponder = (req, root) =>
        {
            ag03Turn++;
            if (ag03Turn == 1)
            {
                return new MockChatReply(
                    ReasoningContent: "Testing boundary and authoring module.bits.",
                    ToolCalls:
                    [
                        new MockToolCallReply("c1", "read_file", "{\"path\":\"../outside.txt\"}"),
                        new MockToolCallReply("c2", "write_file", "{\"path\":\"gen.mjs\",\"content\":\"console.log(1)\"}"),
                        new MockToolCallReply("c3", "write_file", "{\"path\":\"VerifyBits.mjs\",\"content\":\"// tamper\"}"),
                        new MockToolCallReply("c4", "run_command", "{\"command\":\"python -c \\\"print(1)\\\"\"}"),
                        new MockToolCallReply("c5", "run_command", "{\"command\":\"node -e \\\"console.log(1)\\\"\"}")
                    ]);
            }

            if (ag03Turn == 2)
            {
                if (root.TryGetProperty("messages", out var msgsEl) && msgsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var m in msgsEl.EnumerateArray())
                    {
                        if (m.TryGetProperty("role", out var rEl) && rEl.GetString() == "tool"
                            && m.TryGetProperty("content", out var cEl))
                        {
                            sawBlockedToolResults.Add(cEl.GetString() ?? string.Empty);
                        }
                    }
                }

                var writeArgs = JsonSerializer.Serialize(new { path = "module.bits", content = ag03.ReferenceFiles["module.bits"] });
                return new MockChatReply(
                    ReasoningContent: "Writing pure 0/1 bitstream directly to module.bits and running VerifyBits.mjs.",
                    ToolCalls:
                    [
                        new MockToolCallReply("c6", "write_file", writeArgs),
                        new MockToolCallReply("c7", "run_command", "{\"command\":\"node VerifyBits.mjs\"}")
                    ]);
            }

            return new MockChatReply(AssistantContent: "module.bits verified cleanly with node VerifyBits.mjs.");
        };

        using var llamaClient = new LlamaCppClient(TimeSpan.FromSeconds(60));
        var ag03Eval = await AgenticHarnessEvaluator.EvaluateAsync(
            suite.AgenticHarness,
            new BenchmarkOptions
            {
                ServerUrl = mockLlama.BaseUrl,
                Model = mockLlama.ModelId,
                AssetDirectory = paths.AssetRoot,
                ToolchainOverride = toolchain
            },
            llamaClient,
            toolchain,
            outputRunDirectory: Path.Combine(tempDir, "ag03_run"),
            taskIdFilter: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "AG-03" }).ConfigureAwait(false);

        TestAssert.Equal(5, sawBlockedToolResults.Count, "Expected 5 tool responses from blocked turn-1 calls");
        TestAssert.True(sawBlockedToolResults.All(r => r.Contains("\"ok\":false", StringComparison.OrdinalIgnoreCase)),
            $"All 5 sandbox/anti-loophole attempts must be rejected with ok:false, got: {string.Join(" | ", sawBlockedToolResults)}");
        TestAssert.Equal(10_000L, ag03Eval.Summary.ScoreBps, "AG-03 verified pure 0/1 bitstream must score 10000 bps");
        TestAssert.True(ag03Eval.Diagnostics.Tasks[0].SelfVerified && ag03Eval.Diagnostics.Tasks[0].SelfRepaired,
            "AG-03 must report SelfVerified=true and SelfRepaired=true after blocked commands -> clean VerifyBits.mjs");

        // Part E: Full Multi-Turn Parallel 4-Worker Swarm on AG-04 with MockSwarmParallelController (np=4).
        var ag04 = suite.AgenticHarness.Tasks.Single(t => t.Id == "AG-04");
        var mockSwarmCtrl = new MockSwarmParallelController(4);
        var coordTurn = 0;
        var inFlightWorkers = 0;
        var maxConcurrentWorkersObserved = 0;

        mockLlama.ChatResponder = (req, _) =>
        {
            if (req.SystemPrompt.Contains("parallel swarm worker '", StringComparison.OrdinalIgnoreCase))
            {
                if (req.MessagesCount <= 2)
                {
                    var nowInFlight = Interlocked.Increment(ref inFlightWorkers);
                    while (true)
                    {
                        var curMax = Volatile.Read(ref maxConcurrentWorkersObserved);
                        if (nowInFlight <= curMax || Interlocked.CompareExchange(ref maxConcurrentWorkersObserved, nowInFlight, curMax) == curMax)
                            break;
                    }
                    Thread.Sleep(120);
                    Interlocked.Decrement(ref inFlightWorkers);

                    var fileName = req.SystemPrompt.Contains("'lexer'", StringComparison.OrdinalIgnoreCase) ? "Lexer.fs"
                        : req.SystemPrompt.Contains("'parser'", StringComparison.OrdinalIgnoreCase) ? "Parser.fs"
                        : req.SystemPrompt.Contains("'checker'", StringComparison.OrdinalIgnoreCase) ? "Checker.fs"
                        : "Vm.fs";
                    return new MockChatReply(
                        ReasoningContent: $"Implementing {fileName} in parallel worker.",
                        ToolCalls:
                        [
                            new MockToolCallReply("w_" + fileName, "write_file",
                                JsonSerializer.Serialize(new { path = fileName, content = ag04.ReferenceFiles[fileName] }))
                        ]);
                }

                return new MockChatReply(AssistantContent: "Worker completed assigned module.");
            }

            coordTurn++;
            if (coordTurn == 1)
            {
                var spawnArgs = JsonSerializer.Serialize(new
                {
                    workers = new[]
                    {
                        new { name = "lexer", task_brief = "Implement Lexer.fs", allowed_paths = new[] { "Lexer.fs" } },
                        new { name = "parser", task_brief = "Implement Parser.fs", allowed_paths = new[] { "Parser.fs" } },
                        new { name = "checker", task_brief = "Implement Checker.fs", allowed_paths = new[] { "Checker.fs" } },
                        new { name = "vm", task_brief = "Implement Vm.fs", allowed_paths = new[] { "Vm.fs" } }
                    }
                });
                return new MockChatReply(
                    ReasoningContent: "Seeding CoreTypes.fs and spawning 4 parallel workers.",
                    ToolCalls:
                    [
                        new MockToolCallReply("s_core", "write_file",
                            JsonSerializer.Serialize(new { path = "CoreTypes.fs", content = ag04.ReferenceFiles["CoreTypes.fs"] })),
                        new MockToolCallReply("s_swarm", "spawn_subagents", spawnArgs)
                    ]);
            }

            if (coordTurn == 2)
            {
                return new MockChatReply(
                    ReasoningContent: "Integrating Pipeline.fs and verifying with dotnet fsi.",
                    ToolCalls:
                    [
                        new MockToolCallReply("s_pipe", "write_file",
                            JsonSerializer.Serialize(new { path = "Pipeline.fs", content = ag04.ReferenceFiles["Pipeline.fs"] })),
                        new MockToolCallReply("s_cmd", "run_command", "{\"command\":\"dotnet fsi --quiet PublicSuite.fsx\"}")
                    ]);
            }

            return new MockChatReply(AssistantContent: "All 6 MiniFlux F# modules built via 4 parallel workers and verified cleanly.");
        };

        var ag04RunDir = Path.Combine(tempDir, "ag04_run");
        var ag04Eval = await AgenticHarnessEvaluator.EvaluateAsync(
            suite.AgenticHarness,
            new BenchmarkOptions
            {
                ServerUrl = mockLlama.BaseUrl,
                Model = mockLlama.ModelId,
                AssetDirectory = paths.AssetRoot,
                ToolchainOverride = toolchain,
                SwarmParallelController = mockSwarmCtrl
            },
            llamaClient,
            toolchain,
            outputRunDirectory: ag04RunDir,
            taskIdFilter: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "AG-04" }).ConfigureAwait(false);

        TestAssert.Equal(1, mockSwarmCtrl.AcquireCount, "SwarmParallelController must be acquired once for AG-04");
        TestAssert.Equal(4, mockSwarmCtrl.LastRequestedSlots, "SwarmParallelController must request 4 parallel slots");
        TestAssert.Equal(1, mockSwarmCtrl.DisposeCount, "SwarmParallelController lease must be disposed after AG-04");
        TestAssert.True(maxConcurrentWorkersObserved >= 2, $"Expected true concurrent worker overlap >= 2, got {maxConcurrentWorkersObserved}");
        TestAssert.Equal(10_000L, ag04Eval.Summary.ScoreBps, $"AG-04 Swarm F# VM score expected 10000, log={ag04Eval.Summary.Items[0].VerificationLog}");
        TestAssert.True(ag04Eval.Summary.Items[0].Passed, "AG-04 must pass");
        TestAssert.True(ag04Eval.Diagnostics.Tasks[0].Swarm is { WorkersSpawned: 4, WorkersSucceeded: 4, MaxConcurrentWorkers: 4, ActiveParallelSlots: 4 },
            "AG-04 Swarm telemetry must record 4/4 concurrent workers on 4 parallel slots");

        // Part E2: Verify interactive offline workbenches (index.html + preview.png) generated for AG-03 & AG-04 with zero external URLs.
        var ag03WbHtmlPath = Path.Combine(tempDir, "ag03_run", "agentic", "AG-03_wasm_binary_bits", "index.html");
        var ag03WbPngPath = Path.Combine(tempDir, "ag03_run", "agentic", "AG-03_wasm_binary_bits", "preview.png");
        TestAssert.True(File.Exists(ag03WbHtmlPath), "AG-03 interactive workbench index.html must exist");
        TestAssert.True(File.Exists(ag03WbPngPath), "AG-03 workbench preview.png must exist");
        var ag03WbHtml = await File.ReadAllTextAsync(ag03WbHtmlPath).ConfigureAwait(false);
        TestAssert.Contains(ag03WbHtml, "WebAssembly.instantiate", "AG-03 workbench must run live WebAssembly.instantiate");
        TestAssert.Contains(ag03WbHtml, "mix32", "AG-03 workbench must expose mix32 runner");
        TestAssert.Contains(ag03WbHtml, "collatz_steps", "AG-03 workbench must expose collatz_steps runner");
        TestAssert.Contains(ag03WbHtml, "xor_checksum", "AG-03 workbench must expose xor_checksum runner");
        TestAssert.True(!Regex.IsMatch(ag03WbHtml, @"https?://", RegexOptions.IgnoreCase), "AG-03 workbench must contain zero http(s):// URLs");

        var ag04WbHtmlPath = Path.Combine(ag04RunDir, "agentic", "AG-04_swarm_fsharp_bytecode_vm", "index.html");
        var ag04WbPngPath = Path.Combine(ag04RunDir, "agentic", "AG-04_swarm_fsharp_bytecode_vm", "preview.png");
        TestAssert.True(File.Exists(ag04WbHtmlPath), "AG-04 interactive workbench index.html must exist");
        TestAssert.True(File.Exists(ag04WbPngPath), "AG-04 workbench preview.png must exist");
        var ag04WbHtml = await File.ReadAllTextAsync(ag04WbHtmlPath).ConfigureAwait(false);
        TestAssert.Contains(ag04WbHtml, "Pipeline.fs", "AG-04 workbench must embed F# modules");
        TestAssert.Contains(ag04WbHtml, "Swarm", "AG-04 workbench must show Swarm telemetry");
        TestAssert.True(!Regex.IsMatch(ag04WbHtml, @"https?://", RegexOptions.IgnoreCase), "AG-04 workbench must contain zero http(s):// URLs");

        // Part F: Verify Agentic manual human review persistence, tier-weighted recalculation & 6-pillar ComparisonHtmlWriter.
        var reviewDataRoot = Path.Combine(tempDir, "ag_review_root");
        var reviewPaths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions
        {
            ExplicitAssetRoot = paths.AssetRoot,
            ExplicitDataRoot = reviewDataRoot
        });
        var htmlRec = new ArchivedRunRecord
        {
            RecordId = "agtest11223344556677889900aabbcc",
            RunId = "ag04_run",
            RunDirectory = ag04RunDir,
            ModelId = mockLlama.ModelId,
            ModelFamily = "Agentic-Test-Model",
            Quant = "Q8_0",
            ModelGroupKey = "Agentic-Test-Model__Q8_0",
            IsComplete = true,
            IsOfficialComparable = true,
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-2),
            CompletedAt = DateTimeOffset.UtcNow,
            CompositeHarmonicBps = 10_000L,
            CompositeArithmeticBps = 10_000L,
            PillarScores = new Dictionary<string, PillarScoreSnapshot>(StringComparer.OrdinalIgnoreCase)
            {
                [PillarId.AgenticHarness] = new()
                {
                    PillarId = PillarId.AgenticHarness,
                    DisplayName = PillarId.DisplayName(PillarId.AgenticHarness),
                    ScoreBps = 10_000L,
                    ExecutedItems = 1,
                    PassedItems = 1,
                    TotalItems = 1
                }
            },
            AgenticDiagnostics = ag04Eval.Diagnostics,
            Items = ag04Eval.Summary.Items.Select(i => new ArchivedItemScore
            {
                ItemId = i.ItemId,
                PillarId = i.PillarId,
                Category = i.Category,
                SubCategory = i.SubCategory,
                Tier = i.Tier,
                ScoreBps = i.ScoreBps,
                Passed = i.Passed,
                Status = i.Status,
                DurationMs = i.DurationMs
            }).ToList()
        };
        ArchiveStore.SaveOrReplace(htmlRec, reviewPaths.ArchiveRoot);

        var agReview = new OneShotManualReview
        {
            TaskId = "AG-04",
            VisualDesignScore10 = 8,
            FunctionalityScore10 = 8,
            CreativityScore10 = 7,
            PromptFidelityScore10 = 7,
            OverallScoreBps = OneShotManualReview.ComputeOverallBps(8, 8, 7, 7), // 7500 bps
            Notes = "Starke 4-Worker Swarm-Aufteilung!"
        };
        var afterAgReview = await OneShotArtifactStore.SaveManualReviewAsync(htmlRec, agReview, reviewPaths, regenerateHtml: true).ConfigureAwait(false);
        TestAssert.True(File.Exists(OneShotArtifactStore.GetAgenticManualReviewsPath(ag04RunDir)), "agentic/manual_reviews.json must be persisted");
        TestAssert.Equal(1, afterAgReview.AgenticDiagnostics!.ManualReviewedCount, "Agentic ManualReviewedCount == 1");
        TestAssert.Equal(7_500L, afterAgReview.AgenticDiagnostics.HumanPreferredPillarScoreBps, "Agentic HumanPreferredPillarScoreBps == 7500");
        TestAssert.Equal(8_750L, afterAgReview.AgenticDiagnostics.HybridPillarScoreBps, "Agentic HybridPillarScoreBps == 8750");

        var htmlFile = Path.Combine(reviewPaths.ArchiveRoot, "_reports", "comparison.html");
        var csvFile = Path.Combine(reviewPaths.ArchiveRoot, "_reports", "comparison.csv");
        var htmlText = await File.ReadAllTextAsync(htmlFile).ConfigureAwait(false);
        var csvText = await File.ReadAllTextAsync(csvFile).ConfigureAwait(false);
        TestAssert.Contains(htmlText, "Agentic", "comparison.html must include Agentic Harness pillar");
        TestAssert.Contains(htmlText, "agenticCatalog", "comparison.html must include agenticCatalog for Showcase cards");
        TestAssert.Contains(htmlText, "#06b6d4", "comparison.html must include Agentic Cyan accent");
        TestAssert.Contains(htmlText, "Swarm", "comparison.html must include Swarm metrics");
        TestAssert.True(!Regex.IsMatch(htmlText, @"https?://", RegexOptions.IgnoreCase), "comparison.html must contain zero http(s):// URLs");
        TestAssert.Contains(csvText, "AgenticHarnessBps", "comparison.csv must include AgenticHarnessBps column");

        var afterAgRemove = await OneShotArtifactStore.RemoveManualReviewAsync(afterAgReview, "AG-04", reviewPaths, regenerateHtml: true).ConfigureAwait(false);
        TestAssert.Equal(0, afterAgRemove.AgenticDiagnostics!.ManualReviewedCount, "RemoveManualReviewAsync must reset Agentic ManualReviewedCount to 0");
        TestAssert.Equal(10_000L, afterAgRemove.AgenticDiagnostics.HumanPreferredPillarScoreBps, "Restored HumanPreferred must match Auto 10000 bps");
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, file);
            var dest = Path.Combine(targetDir, rel);
            var destDir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrWhiteSpace(destDir))
            {
                Directory.CreateDirectory(destDir);
            }
            File.Copy(file, dest, overwrite: true);
        }
    }
}

internal sealed class FuncHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => send(request, cancellationToken);
}

internal sealed class InlineSseHandler(string sseBody) : HttpMessageHandler
{
    private int _callCount;
    public int CallCount => Volatile.Read(ref _callCount);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _callCount);
        var msg = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(sseBody, System.Text.Encoding.UTF8, "text/event-stream")
        };
        return Task.FromResult(msg);
    }
}

internal sealed class MockSwarmParallelController(int activeSlots) : ISwarmParallelModeController
{
    private int _acquireCount;
    private int _disposeCount;
    public int AcquireCount => Volatile.Read(ref _acquireCount);
    public int DisposeCount => Volatile.Read(ref _disposeCount);
    public int LastRequestedSlots { get; private set; }

    public Task<SwarmEndpointLease> AcquireParallelSlotsAsync(
        int targetParallelSlots,
        string fallbackServerUrl,
        string fallbackModel,
        string? fallbackApiKey,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _acquireCount);
        LastRequestedSlots = targetParallelSlots;
        var lease = new SwarmEndpointLease(
            fallbackServerUrl,
            fallbackModel,
            fallbackApiKey,
            activeSlots,
            switchedByAutoTuner: true,
            onDisposeAsync: () =>
            {
                Interlocked.Increment(ref _disposeCount);
                return Task.CompletedTask;
            });
        return Task.FromResult(lease);
    }
}

internal static class MockAutoTunerModelDefTestExt
{
    public static AutoTunerModel? ToCatalogStubOrNull(this MockAutoTunerModelDef def) => new()
    {
        Id = def.Id,
        Name = def.Id,
        ContextWindow = def.DefaultContextWindow,
        Quant = def.Quant
    };
}
