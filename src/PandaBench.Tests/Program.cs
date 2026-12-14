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
            ("ReasoningLevels_WireProtocol_Sweep_AutoTunerCampaign_Pareto_And_Html", TestReasoningSweepCampaignParetoHtmlAsync)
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
        TestAssert.Equal(70, suite.TotalFullTasks, "TotalFullTasks");
        TestAssert.Equal(29, suite.TotalQuickTasks, "TotalQuickTasks");
        TestAssert.Equal(4, suite.Manifest.Pillars.Count, "Manifest pillars count");
        TestAssert.Equal(16, suite.CodeHybrid.Tasks.Count, "CodeHybrid task count");
        TestAssert.Equal(24, suite.RulerCtx.TaskMatrix.Count, "RulerCtx task count");
        TestAssert.Equal(24, suite.BfclTools.Scenarios.Count, "BfclTools scenario count");
        TestAssert.Equal(6, suite.OneShotRepo.Tasks.Count, "OneShotRepo task count");

        foreach (var task in suite.OneShotRepo.Tasks)
        {
            TestAssert.True(!string.IsNullOrWhiteSpace(task.PromptText), $"Empty prompt text for {task.Id}");
        }

        var toolchain = await ToolchainLocator.DiscoverAsync(validateVersions: true).ConfigureAwait(false);
        TestAssert.True(toolchain.Python.Available, $"Python unavailable: {toolchain.Python.Diagnostic}");
        TestAssert.True(toolchain.Node.Available, $"Node unavailable: {toolchain.Node.Diagnostic}");
        TestAssert.True(toolchain.DotNet.Available, $"DotNet unavailable: {toolchain.DotNet.Diagnostic}");
        TestAssert.True(toolchain.Rustc.Available, $"Rustc unavailable: {toolchain.Rustc.Diagnostic}");
        TestAssert.True(toolchain.Msvc.Available, $"MSVC unavailable: {toolchain.Msvc.Diagnostic}");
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

        // Part A: Deterministic 32k & 512k generation and exact oracle scoring across all 4 families.
        foreach (var tierTokens in new[] { 32_768, 524_288 })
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
        TestAssert.Equal(12, caseASkipped.Count, "Case A skipped count above 128k");
        TestAssert.True(caseASkipped.All(i => i.Status == "SkippedModelContextLimit"), "Case A skipped items must be SkippedModelContextLimit");
        TestAssert.Equal("model_native_limit", caseARun.RulerDiagnostics!.ContextCeilingReason, "Case A ceiling reason");

        // Case B: 1M native model (ModelTrainContextSize=1048576, ContextSize=430080) => 20 calls (32k..420k), 0 calls at 512k.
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
        var caseB512Skipped = caseBItems.Where(i => i.Tier == "524288").ToList();
        TestAssert.Equal(4, caseB512Skipped.Count, "Case B 512k item count");
        TestAssert.True(caseB512Skipped.All(i => i.SkippedDueToContextLimit && i.Status == "SkippedServerContextLimit"), "Case B 512k must be SkippedServerContextLimit");
        TestAssert.Equal("server_vram_limit", caseBRun.RulerDiagnostics!.ContextCeilingReason, "Case B ceiling reason");

        // Case C: Dynamic HTTP 400 exceed_context_size_error at 256k => 256k, 420k, 512k mark SkippedServerContextLimit without retrying higher tiers.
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

        // 12 calls for 32k..128k + 1 failed probe call at 256k = 13 total calls (0 retries on remaining 256k/420k/512k).
        TestAssert.Equal(13, mockServer.ChatRequests.Count, "Case C HTTP /v1/chat/completions count (no retries after cutoff)");
        var caseCItems = caseCRun.Pillars[PillarId.RulerCtx].Items;
        TestAssert.Equal(12, caseCItems.Count(i => !i.SkippedDueToContextLimit && i.Passed), "Case C 32k..128k passed");
        var caseCSkipped = caseCItems.Where(i => int.Parse(i.Tier, CultureInfo.InvariantCulture) >= 262_144).ToList();
        TestAssert.Equal(12, caseCSkipped.Count, "Case C >= 256k items count");
        TestAssert.True(caseCSkipped.All(i => i.SkippedDueToContextLimit && i.Status == "SkippedServerContextLimit"),
            "Case C >= 256k must all be SkippedServerContextLimit");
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
            body { background: var(--bg); color: #f8fafc; font-family: sans-serif; }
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
              <button class="adopt-btn" title="Adoptiere A" onclick="openAdopt('A')">Kätzchen holen</button>
              <button class="adopt-btn" title="Adoptiere B" onclick="openAdopt('B')">Kätzchen holen</button>
              <button class="adopt-btn" title="Adoptiere C" onclick="openAdopt('C')">Kätzchen holen</button>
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

        // 4. OS-05 real MSVC C++20 compilation (10,000 bps) + forbidden header gate.
        var os05 = suite.OneShotRepo.Tasks.First(t => t.Id == "OS-05");
        var eval05Clean = await OneShotEvaluator.EvaluateExtractedArtifactAsync(os05, TestFixtures.BuildValidOs05Cpp20Source(), toolchain).ConfigureAwait(false);
        TestAssert.True(eval05Clean.Compiled && !eval05Clean.NegativeConstraintViolated && eval05Clean.Passed,
            $"OS-05 MSVC C++20 fixture failed: {eval05Clean.VerificationLog}");
        TestAssert.Equal(10_000L, eval05Clean.ScoreBps, "OS-05 clean MSVC pass score");

        var eval05Forbidden = await OneShotEvaluator.EvaluateExtractedArtifactAsync(os05, "#include <raylib.h>\nint main(){return 0;}", toolchain).ConfigureAwait(false);
        TestAssert.True(eval05Forbidden.NegativeConstraintViolated && !eval05Forbidden.Compiled, "OS-05 forbidden header must block compile & violate constraint");
        TestAssert.Equal(0L, eval05Forbidden.ScoreBps, "OS-05 forbidden header score");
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
    }
}
