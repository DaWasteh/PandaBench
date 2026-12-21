using System.Globalization;
using System.Text;
using PandaBench.Core;

namespace PandaBench.Cli;

internal static class Program
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        using var cts = new CancellationTokenSource();
        using var manualAbortCts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            if (!manualAbortCts.IsCancellationRequested)
            {
                manualAbortCts.Cancel();
                Console.Error.WriteLine();
                Console.Error.WriteLine("[Ctrl+C] Graceful stop requested — saving completed pillars cleanly (press Ctrl+C again to force abort)...");
            }
            else
            {
                cts.Cancel();
                Console.Error.WriteLine();
                Console.Error.WriteLine("[Ctrl+C x2] Force abort requested.");
            }
        };

        ParsedCliArgs parsed;
        try
        {
            parsed = CliArgsParser.Parse(args);
        }
        catch (CliUsageException ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            Console.Error.WriteLine("Run 'pandabench --help' for usage.");
            return 2;
        }

        if (parsed.ShowVersion)
        {
            Console.WriteLine($"PandaBench CLI v{BenchmarkDefaults.ToolVersion} (MIT)");
            return 0;
        }

        if (parsed.ShowHelp)
        {
            PrintHelp(parsed.Command);
            return 0;
        }

        if (string.IsNullOrWhiteSpace(parsed.Command))
        {
            PrintHelp(null);
            return 2;
        }

        try
        {
            return parsed.Command switch
            {
                "validate" => await RunValidateAsync(parsed, cts.Token).ConfigureAwait(false),
                "models" => await RunModelsAsync(parsed, cts.Token).ConfigureAwait(false),
                "run" => await RunBenchmarkAsync(parsed, cts.Token, manualAbortCts.Token).ConfigureAwait(false),
                "autotuner" => await RunAutoTunerAsync(parsed, cts.Token).ConfigureAwait(false),
                "campaign" => await RunCampaignAsync(parsed, cts.Token, manualAbortCts.Token).ConfigureAwait(false),
                "archive-list" => RunArchiveList(parsed),
                "archive-sync" => RunArchiveSync(parsed),
                "stats-compare" => RunStatsCompare(parsed),
                "compare" => await RunCompareAsync(parsed, cts.Token).ConfigureAwait(false),
                "augment-pillar" => await RunAugmentPillarAsync(parsed, cts.Token, manualAbortCts.Token).ConfigureAwait(false),
                "export-verification-suite" => RunExportVerificationSuite(parsed),
                "seed-demo-archive" => RunSeedDemoArchive(parsed),
                _ => throw new CliUsageException($"Unknown subcommand '{parsed.Command}'.")
            };
        }
        catch (CliUsageException ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 2;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Operation cancelled.");
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunValidateAsync(ParsedCliArgs args, CancellationToken ct)
    {
        var paths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions
        {
            ExplicitAssetRoot = args.GetString("asset-root"),
            ExplicitDataRoot = args.GetString("data-root")
        });

        Console.WriteLine($"PandaBench CLI v{BenchmarkDefaults.ToolVersion} (MIT)");
        Console.WriteLine($"Asset Root : {paths.AssetRoot}");
        Console.WriteLine($"Data Root  : {paths.DataRoot}");
        Console.WriteLine($"Manifest   : {paths.SuiteManifestPath}");

        var validation = SuiteManifestLoader.LoadAndValidate(paths.AssetRoot);
        Console.WriteLine($"Manifest SHA-256 : {validation.ManifestSha256}");

        if (!validation.IsValid || validation.LoadedSuite is null)
        {
            Console.Error.WriteLine("Suite Manifest Validation: FAILED");
            foreach (var err in validation.Errors)
            {
                Console.Error.WriteLine($"  - {err}");
            }

            return 1;
        }

        var suite = validation.LoadedSuite;
        Console.WriteLine($"Suite Validation : OK ({suite.Manifest.Version}, {suite.TotalFullTasks} full / {suite.TotalQuickTasks} quick tasks, weights={suite.Manifest.WeightRatio})");
        foreach (var pillar in suite.Manifest.Pillars)
        {
            Console.WriteLine($"  - {pillar.Id,-14} weight={pillar.Weight.ToString("0.00", Inv)}  full={pillar.FullCount,2}  quick={pillar.QuickCount,2}  sha256={pillar.Sha256[..12]}...");
        }

        var toolchain = await ToolchainLocator.DiscoverAsync(validateVersions: true, cancellationToken: ct).ConfigureAwait(false);
        Console.WriteLine();
        Console.WriteLine("Toolchain Discovery:");
        foreach (var tool in toolchain.AllTools)
        {
            var badge = tool.Available ? "OK" : tool.Status.ToString().ToUpperInvariant();
            var ver = string.IsNullOrWhiteSpace(tool.Version) ? "-" : tool.Version;
            var path = string.IsNullOrWhiteSpace(tool.Path) ? tool.Diagnostic : tool.Path;
            Console.WriteLine($"  - {tool.Name,-8} [{badge,-11}] {ver} | {path}");
        }

        var leanVerifierPath = Path.Combine(paths.AssetRoot, "verification", ".lake", "build", "bin",
            OperatingSystem.IsWindows() ? "pandabench-verify.exe" : "pandabench-verify");
        Console.WriteLine($"  - lean-exe [{(File.Exists(leanVerifierPath) ? "OK" : "MISSING"),-11}] {leanVerifierPath}");

        if (!args.HasOption("self-test-tasks"))
        {
            return 0;
        }

        Console.WriteLine();
        Console.WriteLine("Running --self-test-tasks...");
        var allOk = true;

        // 1. Run all 16/16 code_hybrid reference solutions natively.
        Console.WriteLine($"[1/5] Code Hybrid reference solutions ({suite.CodeHybrid.Tasks.Count} tasks):");
        var codePassed = 0;
        foreach (var task in suite.CodeHybrid.Tasks)
        {
            ct.ThrowIfCancellationRequested();
            var exec = await CodeHybridEvaluator.EvaluateCandidateCodeAsync(task, task.ReferenceSolution, toolchain, ct).ConfigureAwait(false);
            var ok = exec.Compiled && exec.Passed;
            if (ok) codePassed++;
            else allOk = false;
            Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {task.Id,-12} ({task.Language,-10}) {exec.PassedTests}/{exec.TotalTests} ({exec.DurationMs} ms) - {exec.Diagnostic}");
        }

        Console.WriteLine($"  Code Hybrid summary: {codePassed}/{suite.CodeHybrid.Tasks.Count} passed.");

        // 2. Verify RULER deterministic generation across 32k..512k.
        Console.WriteLine($"[2/5] RULER deterministic generation across 32k..512k ({suite.RulerCtx.TaskMatrix.Count} tasks):");
        var cal = RulerGenerator.CreateEstimatedCalibration(suite.RulerCtx);
        var rulerPassed = 0;
        foreach (var entry in suite.RulerCtx.TaskMatrix)
        {
            ct.ThrowIfCancellationRequested();
            var gen = RulerGenerator.GenerateTask(suite.RulerCtx, entry, cal);
            var withinBudget = gen.EstimatedPromptTokens > 0 && gen.EstimatedPromptTokens <= gen.SafeTierBudgetTokens;
            var hasTruth = entry.Family.ToUpperInvariant() switch
            {
                "MK-NIAH" => gen.MkNiahExpectedMap is { Count: >= 4 },
                "MV-HOP" => !string.IsNullOrWhiteSpace(gen.MvHopExpectedTerminal),
                "FREQ-AGG" => gen.FreqAggExpectedTop3 is { Count: 3 },
                "QA-SYNTH" => gen.QaScenario is not null,
                _ => false
            };

            var ok = withinBudget && hasTruth;
            if (ok) rulerPassed++;
            else allOk = false;

            if (!ok || entry.TierTokens is 32_768 or 524_288)
            {
                Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {entry.Id,-14} ({entry.Family,-8} @ {ServerRuntimeInfo.FormatContextSize(entry.TierTokens),4}) est={gen.EstimatedPromptTokens}/{gen.SafeTierBudgetTokens} tok");
            }
        }

        Console.WriteLine($"  RULER generation summary: {rulerPassed}/{suite.RulerCtx.TaskMatrix.Count} valid.");

        // 3. Verify BFCL sandbox scenarios load cleanly.
        Console.WriteLine($"[3/5] BFCL scenarios & VirtualEnvSandbox ({suite.BfclTools.Scenarios.Count} scenarios):");
        var bfclLoaded = 0;
        foreach (var scenario in suite.BfclTools.Scenarios)
        {
            var toolDefs = scenario.Tools.Select(t => t.ToOpenAiToolDefinition()).ToList();
            var sandboxOk = true;
            if (scenario.Category is "CAT-5" or "CAT-6")
            {
                var sandbox = new VirtualEnvSandbox(scenario);
                sandboxOk = sandbox.CurrentState.Count > 0 && scenario.ExpectedFinalStateAssertions is { Count: > 0 };
            }

            if (toolDefs.Count > 0 && sandboxOk)
            {
                bfclLoaded++;
            }
            else
            {
                allOk = false;
                Console.Error.WriteLine($"  [FAIL] {scenario.Id} invalid tool definitions or sandbox state.");
            }
        }

        Console.WriteLine($"  BFCL summary: {bfclLoaded}/{suite.BfclTools.Scenarios.Count} scenarios + sandboxes loaded cleanly.");

        // 4. Verify Bidirectional & Perturbation Quartets (parse/normalizer self-check + scoring kernel bounds).
        Console.WriteLine($"[4/5] Bidirectional & Perturbation Quartets ({suite.BidiPerturb.Quartets.Count} quartets / {suite.BidiPerturb.Quartets.Count * 4} prompts):");
        var bidiOk = 0;
        var allPassOutcomes = new List<QuartetOutcome>(suite.BidiPerturb.Quartets.Count);
        foreach (var q in suite.BidiPerturb.Quartets)
        {
            var fwdJson = $"{{\"answer\": {(q.AnswerType == "int" || q.AnswerType == "string_set" ? q.ExpectedFwd : $"\"{q.ExpectedFwd}\"")}}}";
            var cfJson = $"{{\"answer\": {(q.AnswerType == "int" || q.AnswerType == "string_set" ? q.ExpectedCf : $"\"{q.ExpectedCf}\"")}}}";
            var fwdCheck = BidiPerturbEvaluator.VerifyLegOutput(fwdJson, q.AnswerType, q.ExpectedFwd);
            var cfShouldFailFwd = BidiPerturbEvaluator.VerifyLegOutput(cfJson, q.AnswerType, q.ExpectedFwd);
            var ok = fwdCheck.Passed && !cfShouldFailFwd.Passed;
            if (ok) bidiOk++;
            else
            {
                allOk = false;
                Console.Error.WriteLine($"  [FAIL] {q.Id} answer parser self-check failed.");
            }

            allPassOutcomes.Add(new QuartetOutcome(BidiPerturbEvaluator.ParseTierNumber(q.Tier), true, true, true, true));
        }

        var fullBidiScore = ScoringKernel.ScoreQuartetPillar(allPassOutcomes);
        if (fullBidiScore != 10_000L)
        {
            allOk = false;
            Console.Error.WriteLine($"  [FAIL] Expected all-pass quartet score 10000 bps, got {fullBidiScore}.");
        }

        Console.WriteLine($"  BidiPerturb summary: {bidiOk}/{suite.BidiPerturb.Quartets.Count} quartets verified (FullScore={FmtPct(fullBidiScore)}).");

        // 5. Verify Agentic Harness reference solutions natively (C++20, Lean 4, F# Datalog, F# MiniFlux VM).
        Console.WriteLine($"[5/5] Agentic Harness reference solutions ({suite.AgenticHarness.Tasks.Count} tasks):");
        var agenticPassed = 0;
        var utf8NoBom = new UTF8Encoding(false);
        foreach (var task in suite.AgenticHarness.Tasks)
        {
            ct.ThrowIfCancellationRequested();
            var tmpDir = Path.Combine(Path.GetTempPath(), $"pandabench-ag-selftest-{task.Id}-{Guid.NewGuid():N}"[..36]);
            Directory.CreateDirectory(tmpDir);
            try
            {
                foreach (var (relPath, content) in task.StarterFiles)
                {
                    var full = Path.Combine(tmpDir, relPath.Replace('/', Path.DirectorySeparatorChar));
                    var parent = Path.GetDirectoryName(full);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    File.WriteAllText(full, content, utf8NoBom);
                }
                foreach (var (relPath, content) in task.ReferenceFiles)
                {
                    var full = Path.Combine(tmpDir, relPath.Replace('/', Path.DirectorySeparatorChar));
                    var parent = Path.GetDirectoryName(full);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    File.WriteAllText(full, content, utf8NoBom);
                }

                var eval = await AgenticHarnessEvaluator.EvaluateWorkspaceOracleAsync(task, tmpDir, toolchain, ct: ct).ConfigureAwait(false);
                var ok = eval.Compiled && !eval.NegativeConstraintViolated && eval.ChecksBps == 10_000L;
                if (ok) agenticPassed++;
                else allOk = false;
                Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {task.Id,-6} ({task.Language,-6}/{task.Mode,-12}) {eval.PassedChecks}/{eval.TotalChecks} ({FmtPct(eval.ChecksBps)})");
                if (!ok)
                {
                    Console.Error.WriteLine($"         {eval.VerificationLog.Replace('\n', ' ')}");
                }
            }
            finally
            {
                try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true); } catch { }
            }
        }

        Console.WriteLine($"  Agentic Harness summary: {agenticPassed}/{suite.AgenticHarness.Tasks.Count} passed.");
        return allOk ? 0 : 1;
    }

    private static async Task<int> RunModelsAsync(ParsedCliArgs args, CancellationToken ct)
    {
        var serverUrl = (args.GetString("server") ?? BenchmarkDefaults.DefaultServerUrl).Trim();
        if (string.IsNullOrWhiteSpace(serverUrl))
        {
            throw new CliUsageException("Option '--server' cannot be empty.");
        }

        var apiKey = args.GetString("api-key");

        using var client = new LlamaCppClient(BenchmarkDefaults.ModelListTimeout, apiKey: apiKey);
        using var probe = new ServerRuntimeProbe(apiKey: apiKey);

        var entries = await client.GetModelEntriesAsync(serverUrl, ct).ConfigureAwait(false);
        var runtime = await probe.ProbeAsync(serverUrl, inspectLocalProcess: true, cancellationToken: ct).ConfigureAwait(false);
        var (resolvedReasoning, reasonSource) = ReasoningLevel.ResolveEffective(new BenchmarkOptions(), runtime);

        Console.WriteLine($"Server   : {serverUrl}");
        Console.WriteLine($"Engine   : {runtime.Engine} {(string.IsNullOrWhiteSpace(runtime.EngineVersion) ? string.Empty : runtime.EngineVersion)}");
        Console.WriteLine($"Backend  : {RuntimeKeys.DisplayBackend(runtime.Backend)} ({runtime.BackendSource})");
        if (runtime.Devices.Count > 0)
        {
            Console.WriteLine($"Devices  : {string.Join(", ", runtime.Devices)}");
        }

        Console.WriteLine($"KV Cache : {runtime.KvCacheKey} (FA={runtime.FlashAttention ?? "unknown"})");
        Console.WriteLine($"Context  : Active={FmtCtx(runtime.ContextSize)} | Train={FmtCtx(runtime.ModelTrainContextSize)} | Effective={FmtCtx(runtime.EffectiveTestableContextSize)} ({runtime.ContextLimitReason})");
        Console.WriteLine($"Reasoning: {ReasoningLevel.DisplayLabel(resolvedReasoning)} [{resolvedReasoning}] (source={reasonSource})");
        Console.WriteLine();

        if (entries.Count == 0)
        {
            Console.WriteLine("No models reported by server.");
            return 0;
        }

        var rows = new List<string[]>();
        foreach (var entry in entries)
        {
            var identity = ModelIdentity.Parse(entry.Id, serverFtype: entry.Ftype ?? runtime.ModelFtype, modelPath: runtime.ModelPath);
            var trainCtx = entry.TrainContextSize ?? runtime.EffectiveModelMaxContextSize;
            var activeCtx = entry.ContextSize ?? runtime.ContextSize;
            var effCtx = (activeCtx, trainCtx) switch
            {
                (int s, int m) => Math.Min(s, m),
                (int s, null) => s,
                (null, int m) => m,
                _ => (int?)null
            };
            var reason = (activeCtx, trainCtx) switch
            {
                (int s, int m) when m < s => "model_native_limit",
                (int s, int m) when s < m => "server_vram_limit",
                (int _, int _) => "matched",
                (int _, null) => "server_only",
                (null, int _) => "model_only",
                _ => runtime.ContextLimitReason
            };

            rows.Add(
            [
                entry.Id,
                identity.Quant,
                FmtCtx(trainCtx),
                FmtCtx(activeCtx),
                FmtCtx(effCtx),
                reason,
                runtime.KvCacheKey,
                runtime.Backend,
                resolvedReasoning
            ]);
        }

        PrintTable(
            ["Model ID", "Quant", "Train Ctx", "Active Ctx", "Eff. Ctx", "Limit Reason", "KV", "Backend", "Reasoning"],
            rows);
        return 0;
    }

    private static async Task<int> RunBenchmarkAsync(ParsedCliArgs args, CancellationToken ct, CancellationToken manualAbortToken)
    {
        var model = args.RequireString("model");
        var serverUrl = (args.GetString("server") ?? BenchmarkDefaults.DefaultServerUrl).Trim();
        if (string.IsNullOrWhiteSpace(serverUrl))
        {
            throw new CliUsageException("Option '--server' cannot be empty.");
        }

        var profile = args.HasOption("profile")
            ? ParsedCliArgs.ParseProfile(args.RequireString("profile"), allowPillarOnly: true)
            : SuiteProfileKind.OfficialFull;

        var defaultOpts = new BenchmarkOptions();
        var enabledPillars = args.HasOption("pillars")
            ? ParsedCliArgs.ParsePillarsCsv(args.RequireString("pillars"))
            : defaultOpts.EnabledPillars;

        var reasoningEffort = args.HasOption("reasoning-effort")
            ? ParsedCliArgs.ParseSingleReasoningEffort(args.RequireString("reasoning-effort"))
            : "default";

        var reasoningSweep = args.HasOption("reasoning-sweep")
            ? ParsedCliArgs.ParseReasoningSweepCsv(args.RequireString("reasoning-sweep"))
            : null;

        int? reasoningBudget = args.GetInt("reasoning-budget");
        if (reasoningBudget is < 0)
        {
            throw new CliUsageException("Option '--reasoning-budget' must be >= 0.");
        }

        IReadOnlyList<int>? customTiers = args.HasOption("ruler-tiers")
            ? ParsedCliArgs.ParseRulerTiersCsv(args.RequireString("ruler-tiers"))
            : null;

        var repeats = args.GetInt("repeats") ?? 1;
        if (repeats < 1)
        {
            throw new CliUsageException("Option '--repeats' must be >= 1.");
        }

        var seed = args.GetInt("seed") ?? BenchmarkDefaults.DefaultSeed;
        var maxTokens = args.GetInt("max-tokens") ?? BenchmarkDefaults.DefaultMaxTokens;
        var timeoutSec = args.GetInt("timeout") ?? BenchmarkDefaults.OfficialRequestTimeoutSeconds;
        if (timeoutSec <= 0)
        {
            throw new CliUsageException("Option '--timeout' must be > 0.");
        }

        var apiKey = args.GetString("api-key");
        var quant = args.GetString("quant");
        var dataRoot = args.GetString("data-root");
        var assetRoot = args.GetString("asset-root");

        string? archiveDir = null;
        if (!string.IsNullOrWhiteSpace(dataRoot))
        {
            archiveDir = Path.Combine(Path.GetFullPath(dataRoot), BenchmarkDefaults.DefaultArchiveFolderName);
        }

        var options = new BenchmarkOptions
        {
            ServerUrl = serverUrl,
            ServerApiKey = apiKey,
            Model = model,
            SuiteProfile = profile,
            EnabledPillars = enabledPillars,
            RulerTiers = customTiers ?? defaultOpts.RulerTiers,
            QuickRulerTiers = customTiers ?? defaultOpts.QuickRulerTiers,
            ReasoningEffort = reasoningEffort,
            DisableThinking = string.Equals(reasoningEffort, "off", StringComparison.Ordinal),
            ReasoningBudgetTokens = reasoningBudget,
            ReasoningSweepLevels = reasoningSweep,
            Repeats = repeats,
            Seed = seed,
            MaxTokens = maxTokens,
            TimeoutSeconds = timeoutSec,
            QuantOverride = quant,
            AssetDirectory = assetRoot,
            ArchiveDirectory = archiveDir
        };

        void Progress(string msg) => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {msg}");

        IReadOnlyList<BenchmarkRunResult> results = reasoningSweep is { Count: > 0 }
            ? await BenchmarkRunner.RunReasoningSweepAsync(options, reasoningSweep, progress: Progress, itemCompleted: PrintCompletedTask, cancellationToken: ct, manualAbortToken: manualAbortToken).ConfigureAwait(false)
            : await BenchmarkRunner.RunWithRepeatsAsync(options, progress: Progress, itemCompleted: PrintCompletedTask, cancellationToken: ct, manualAbortToken: manualAbortToken).ConfigureAwait(false);

        Console.WriteLine();
        PrintRunResultsTable(results);
        return results.Count > 0 && results.All(r => r.IsComplete) ? 0 : 1;
    }

    private static async Task<int> RunAutoTunerAsync(ParsedCliArgs args, CancellationToken ct)
    {
        var url = args.GetString("url");
        var token = args.GetString("token");
        var conn = AutoTunerDiscovery.Discover(url, token);
        if (conn is null)
        {
            Console.Error.WriteLine("Could not discover AutoTuner control API URL. Provide --url or ensure control_api.json is present.");
            return 1;
        }

        using var client = new AutoTunerClient(conn);
        var health = await client.GetHealthAsync(ct).ConfigureAwait(false);
        var status = await client.GetStatusAsync(ct).ConfigureAwait(false);
        var models = await client.GetModelsAsync(ct).ConfigureAwait(false);
        var runtimes = await client.GetRuntimesAsync(ct).ConfigureAwait(false);

        Console.WriteLine($"AutoTuner URL    : {conn.BaseUrl} (source={conn.Source})");
        Console.WriteLine($"Version          : {health.Version} ({health.Service}, status={health.Status})");
        Console.WriteLine($"Active Status    : {status.Status}{(status.IsManualServer ? " [manual]" : string.Empty)} | ManagedBy={status.ManagedBy ?? "-"} | ActiveModel={status.ActiveModel ?? "—"} | Runtime={status.ActiveRuntime ?? "—"} | Backend={status.BackendUrl ?? "—"}");
        if (status.Model?.NCtxTrain is > 0 || status.Launch?.CtxSize is > 0 || status.Launch?.EffectiveCtxPerSlot is > 0)
        {
            var effPerSlot = status.Launch?.EffectiveCtxPerSlot is > 0 ? $" (per-slot={FmtCtx(status.Launch.EffectiveCtxPerSlot)})" : string.Empty;
            var kvu = status.Launch?.KvUnified ?? "-";
            var kvuEff = status.Launch?.KvUnifiedEffective is bool b ? (b ? "on" : "off") : "-";
            var par = status.Launch?.Parallel?.ToString(Inv) ?? "-";
            var parClamp = status.Launch?.ParallelClamped == true ? " [clamped]" : string.Empty;
            Console.WriteLine($"Active Context   : Launch n_ctx={FmtCtx(status.Launch?.CtxSize)}{effPerSlot} | kv_unified={kvu} (eff={kvuEff}) | parallel={par}{parClamp} | Model n_ctx_train={FmtCtx(status.Model?.NCtxTrain)}");
        }

        if (status.Memory is not null)
        {
            Console.WriteLine($"Memory / VRAM    : {status.Memory.FormatSummary()}");
        }

        Console.WriteLine();
        Console.WriteLine($"Available Models ({models.Count}):");
        var modelRows = models.Select(m =>
        {
            int? nCtxTrain = null;
            if (status.Model is not null && string.Equals(status.Model.Id, m.Id, StringComparison.OrdinalIgnoreCase))
            {
                nCtxTrain = status.Model.NCtxTrain ?? status.Model.ContextLength;
            }

            if (nCtxTrain is null && !string.IsNullOrWhiteSpace(m.Path) && File.Exists(m.Path))
            {
                nCtxTrain = GgufMetadataInspector.InspectModelContextLength(m.Path);
            }

            return new[]
            {
                m.Id,
                m.Quant ?? "-",
                m.ParamsB.HasValue ? $"{m.ParamsB.Value.ToString("0.0", Inv)}B" : "-",
                FmtCtx(m.ContextWindow > 0 ? m.ContextWindow : null),
                FmtCtx(nCtxTrain),
                m.Reasoning ? "yes" : "no",
                m.Runnable ? "yes" : $"no ({m.UnavailableReason})"
            };
        }).ToList();
        PrintTable(["Model ID", "Quant", "ParamsB", "ContextWindow", "NCtxTrain", "Reasoning", "Runnable"], modelRows);

        Console.WriteLine();
        Console.WriteLine($"Available Runtimes ({runtimes.Count}):");
        var rtRows = runtimes.Select(r => new[]
        {
            r.Id,
            r.DisplayLabel,
            r.Backend,
            r.BuildInfo ?? r.Build ?? "-",
            r.IsDefault ? "yes" : "no",
            r.Available ? "yes" : $"no ({r.UnavailableReason})"
        }).ToList();
        PrintTable(["Runtime ID", "Label", "Backend", "Build", "Default", "Available"], rtRows);

        return 0;
    }

    private static async Task<int> RunCampaignAsync(ParsedCliArgs args, CancellationToken ct, CancellationToken manualAbortToken)
    {
        var atUrl = args.GetString("autotuner-url");
        var atToken = args.GetString("token");

        var conn = AutoTunerDiscovery.Discover(atUrl, atToken)
            ?? throw new InvalidOperationException("Could not discover AutoTuner control API URL. Provide --autotuner-url or configure control_api.json.");

        IReadOnlyList<string> selectedModels;
        var rawModels = args.GetString("models");
        if (string.IsNullOrWhiteSpace(rawModels) || string.Equals(rawModels.Trim(), "all", StringComparison.OrdinalIgnoreCase))
        {
            using var probeClient = new AutoTunerClient(conn);
            var catalog = await probeClient.GetModelsAsync(ct).ConfigureAwait(false);
            selectedModels = catalog.Where(m => m.Runnable).Select(m => m.Id).ToList();
            if (selectedModels.Count == 0)
            {
                throw new InvalidOperationException("AutoTuner returned zero runnable models for '--models all'.");
            }
        }
        else
        {
            selectedModels = rawModels
                .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (selectedModels.Count == 0)
            {
                throw new CliUsageException("Option '--models' cannot be empty.");
            }
        }

        IReadOnlyList<string> selectedRuntimes = args.HasOption("runtimes")
            ? args.RequireString("runtimes")
                .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList()
            : Array.Empty<string>();

        IReadOnlyList<string> kvSweep = args.HasOption("kv-sweep")
            ? args.RequireString("kv-sweep")
                .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList()
            : ["default"];

        IReadOnlyList<string> reasoningSweep = args.HasOption("reasoning-sweep")
            ? ParsedCliArgs.ParseReasoningSweepCsv(args.RequireString("reasoning-sweep"))
            : ["default"];

        int? reasoningBudget = args.GetInt("reasoning-budget");
        if (reasoningBudget is < 0)
        {
            throw new CliUsageException("Option '--reasoning-budget' must be >= 0.");
        }

        int? maxCtxCap = args.GetContextTokens("max-ctx-cap");
        var maxTokens = args.GetInt("max-tokens") ?? BenchmarkDefaults.DefaultMaxTokens;
        var timeoutSeconds = args.GetInt("timeout") ?? BenchmarkDefaults.OfficialRequestTimeoutSeconds;
        var profile = args.HasOption("profile")
            ? ParsedCliArgs.ParseProfile(args.RequireString("profile"), allowPillarOnly: true)
            : SuiteProfileKind.OfficialFull;
        var enabledPillars = args.HasOption("pillars")
            ? ParsedCliArgs.ParsePillarsCsv(args.RequireString("pillars"))
            : PillarId.All;

        var repeats = args.GetInt("repeats") ?? 1;
        if (repeats < 1)
        {
            throw new CliUsageException("Option '--repeats' must be >= 1.");
        }

        var dataRoot = args.GetString("data-root");
        var assetRoot = args.GetString("asset-root");
        var archiveDir = !string.IsNullOrWhiteSpace(dataRoot)
            ? Path.Combine(Path.GetFullPath(dataRoot), BenchmarkDefaults.DefaultArchiveFolderName)
            : null;

        var plan = new CampaignPlan
        {
            AutoTunerUrl = conn.BaseUrl,
            AutoTunerToken = conn.Token,
            SelectedModelIds = selectedModels,
            SelectedRuntimeIds = selectedRuntimes,
            KvSweepModes = kvSweep,
            ReasoningSweepLevels = reasoningSweep,
            ReasoningBudgetTokens = reasoningBudget,
            MaxContextCapTokens = maxCtxCap,
            Repeats = repeats,
            ForceRestartOnSwitch = args.HasOption("force-restart"),
            ResetModelSettingsAfterSweep = !args.HasOption("no-reset"),
            StopServerWhenDone = args.HasOption("stop-when-done"),
            ForceStopManualServer = args.HasOption("force-stop"),
            ResumeCompletedFromArchive = args.HasOption("resume"),
            BaseOptions = new BenchmarkOptions
            {
                SuiteProfile = profile,
                EnabledPillars = enabledPillars,
                MaxTokens = maxTokens,
                TimeoutSeconds = timeoutSeconds,
                AssetDirectory = assetRoot,
                ArchiveDirectory = archiveDir
            }
        };

        var result = await CampaignRunner.RunAsync(
            plan,
            progress: msg => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {msg}"),
            itemCompleted: PrintCompletedTask,
            cancellationToken: ct,
            manualAbortToken: manualAbortToken).ConfigureAwait(false);

        Console.WriteLine();
        Console.WriteLine($"Campaign ID : {result.CampaignId}");
        Console.WriteLine($"Completed   : {result.CompletedRuns.Count}/{result.Items.Count} items (aborted={result.WasAborted})");
        Console.WriteLine();

        var rows = result.Items.Select(item => new[]
        {
            $"{item.Index}/{item.TotalCount}",
            item.ModelId,
            string.IsNullOrWhiteSpace(item.RuntimeId) ? "default" : item.RuntimeId,
            item.KvMode,
            item.ReasoningLevel,
            $"#{item.RepeatIndex}",
            item.Status,
            item.Status == CampaignItemStatus.Completed ? FmtPct(item.CompositeHarmonicBps) : "-",
            item.Status == CampaignItemStatus.Completed ? item.ReasoningTokensPerItem.ToString(Inv) : "-",
            item.EffectiveContextK > 0 ? $"{item.EffectiveContextK}k" : "-",
            FmtDuration(item.DurationMs),
            string.IsNullOrWhiteSpace(item.RecordId) ? "-" : item.RecordId[..Math.Min(8, item.RecordId.Length)]
        }).ToList();

        PrintTable(["#", "Model", "Runtime", "KV", "Reasoning", "Rep", "Status", "Harmonic", "Think/Item", "Eff.Ctx", "Duration", "RecordId"], rows);

        var anyFailed = result.Items.Any(i => string.Equals(i.Status, CampaignItemStatus.Failed, StringComparison.OrdinalIgnoreCase));
        return result.WasAborted || anyFailed ? 1 : 0;
    }

    private static int RunArchiveList(ParsedCliArgs args)
    {
        var groupBy = args.HasOption("group-by")
            ? ParsedCliArgs.ParseGroupBy(args.RequireString("group-by"))
            : ComparisonGroupBy.Auto;

        var scope = args.HasOption("scope")
            ? ParsedCliArgs.ParseScope(args.RequireString("scope"))
            : ComparisonScope.CompleteRuns;

        var aggregate = args.HasOption("aggregate")
            ? ParsedCliArgs.ParseAggregate(args.RequireString("aggregate"))
            : ComparisonAggregateMode.Mean;

        var reasoningFilter = args.HasOption("reasoning")
            ? ParsedCliArgs.ParseSingleReasoningEffort(args.RequireString("reasoning"))
            : null;

        var dataRoot = args.GetString("data-root");
        var warnings = new List<string>();
        var records = LoadArchiveRecords(dataRoot, out var paths, warnings);
        foreach (var w in warnings)
        {
            Console.Error.WriteLine($"Warning: {w}");
        }

        if (!string.IsNullOrWhiteSpace(reasoningFilter))
        {
            records = records
                .Where(r => string.Equals(ReasoningLevel.Normalize(r.EffectiveReasoningLevel), reasoningFilter, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var effectiveGroupBy = groupBy == ComparisonGroupBy.Auto
            ? ComparisonReport.ChooseDefaultGroupBy(ComparisonReport.FilterByScope(records, scope))
            : groupBy;

        var leaderboard = ComparisonReport.BuildLeaderboard(records, effectiveGroupBy, scope, aggregate);

        Console.WriteLine($"Archive Root : {paths.ArchiveRoot}");
        Console.WriteLine($"Records      : {records.Count} | Scope={scope} | GroupBy={effectiveGroupBy} | Aggregate={aggregate}");
        Console.WriteLine();

        if (leaderboard.Count == 0)
        {
            Console.WriteLine("No matching archive entries found.");
            return 0;
        }

        var rows = leaderboard.Select(e => new[]
        {
            $"#{e.Rank}",
            e.TotalRequeryCount > 0 ? $"{e.ModelFamily} (↻{e.TotalRequeryCount})" : e.ModelFamily,
            e.Quant,
            RuntimeKeys.DisplayBackend(e.Backend),
            e.KvCacheKey,
            e.EffectiveReasoningLevel,
            FmtPct(e.CompositeHarmonicBps),
            FmtPct(e.CompositeArithmeticBps),
            FmtPct(e.CodeHybridBps),
            FmtPct(e.RulerCtxBps),
            FmtPct(e.BfclToolsBps),
            FmtPct(e.OneShotRepoBps),
            e.HasBidiPerturb ? FmtPct(e.BidiPerturbBps) : "—",
            e.HasAgenticHarness ? FmtPct(e.AgenticHarnessBps) : "—",
            $"{e.EffectiveContextK}k",
            e.MeanThinkingTokensPerItem.ToString(Inv),
            e.RepresentativeRecord.RecordId[..Math.Min(8, e.RepresentativeRecord.RecordId.Length)]
        }).ToList();

        PrintTable(
            ["Rank", "Model", "Quant", "Backend", "KV", "Reasoning", "Harmonic", "Arithm.", "Code", "RULER", "BFCL", "OneShot", "BidiFlip", "Agentic", "Eff.Ctx", "Think/Item", "RecordId"],
            rows);
        return 0;
    }

    private static int RunArchiveSync(ParsedCliArgs args)
    {
        var dataRoot = args.GetString("data-root");
        var assetRoot = args.GetString("asset-root");
        var paths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions
        {
            ExplicitAssetRoot = assetRoot,
            ExplicitDataRoot = dataRoot,
            IncludeRepositoryArchive = true
        });

        Console.WriteLine($"User Archive Root : {paths.ArchiveRoot}");
        Console.WriteLine($"Repo Archive Root : {paths.RepositoryArchiveRoot ?? "(none — not a Git checkout)"}");

        if (string.IsNullOrWhiteSpace(paths.RepositoryArchiveRoot))
        {
            Console.WriteLine("No Git repository archive found for this launch location.");
            return 0;
        }

        var warnings = new List<string>();
        var importedToPool = ArchiveStore.SyncRepositorySeedToUserPool(paths, warnings);
        var exportedToRepo = ArchiveStore.SyncUserPoolToRepositoryArchive(paths, warnings);

        foreach (var w in warnings)
        {
            Console.Error.WriteLine($"Warning: {w}");
        }

        Console.WriteLine($"Repo -> User Pool : {importedToPool} record(s) imported");
        Console.WriteLine($"User Pool -> Repo : {exportedToRepo.ExportedRecords} exported, {exportedToRepo.UpdatedRecords} updated, {exportedToRepo.SyncedRunFolders} run artifact folder(s) synced");
        return 0;
    }

    private static int RunStatsCompare(ParsedCliArgs args)
    {
        var prefixA = args.RequireString("a");
        var prefixB = args.RequireString("b");
        var dataRoot = args.GetString("data-root");

        var warnings = new List<string>();
        var records = LoadArchiveRecords(dataRoot, out _, warnings);
        foreach (var w in warnings)
        {
            Console.Error.WriteLine($"Warning: {w}");
        }

        var recA = ResolveUniqueRecord(records, prefixA, "--a");
        var recB = ResolveUniqueRecord(records, prefixB, "--b");

        var paired = ComparisonReport.ComputePairedComparison(recA, recB);

        Console.WriteLine($"A : {paired.LabelA} [{paired.RecordIdA}]");
        Console.WriteLine($"B : {paired.LabelB} [{paired.RecordIdB}]");
        Console.WriteLine($"Shared Executed Items : {paired.SharedExecutedItems} (Excluded Ctx-Skipped: {paired.ExcludedContextSkippedItems})");
        Console.WriteLine();
        Console.WriteLine($"Verdict            : {paired.StatisticalVerdict}");
        Console.WriteLine($"Composite Harmonic : A={FmtPct(recA.CompositeHarmonicBps)} | B={FmtPct(recB.CompositeHarmonicBps)} | Diff={(paired.CompositeHarmonicDiffBps / 100.0).ToString("+0.00;-0.00;0.00", Inv)} pp");
        Console.WriteLine($"Paired Item Mean   : A={FmtPct(paired.MeanScoreABps)} | B={FmtPct(paired.MeanScoreBBps)} | Diff={(paired.MeanDiffBps / 100.0).ToString("+0.00;-0.00;0.00", Inv)} pp");
        Console.WriteLine($"95% Bootstrap CI   : [{(paired.Bootstrap95LowerBps / 100.0).ToString("+0.00;-0.00;0.00", Inv)}, {(paired.Bootstrap95UpperBps / 100.0).ToString("+0.00;-0.00;0.00", Inv)}] pp");
        Console.WriteLine($"Exact Sign Test    : p={(paired.ExactSignPValueBps / 10_000.0).ToString("0.0000", Inv)} (Wins A/B/Tie = {paired.WinsA}/{paired.WinsB}/{paired.Ties}; PassAOnly={paired.PassAOnly}, PassBOnly={paired.PassBOnly})");
        Console.WriteLine($"Cliff's Delta      : {(paired.CliffsDeltaBps / 10_000.0).ToString("+0.000;-0.000;0.000", Inv)} ({paired.CliffsMagnitude})");
        Console.WriteLine($"Thinking Tokens    : A={paired.MeanThinkingTokensA} tok/item | B={paired.MeanThinkingTokensB} tok/item | Diff={paired.MeanThinkingTokensDiff:+#;-#;0} tok/item");
        Console.WriteLine();

        var pRows = paired.PillarComparisons.Select(p => new[]
        {
            p.DisplayName,
            $"{p.SharedItems} ({p.ExcludedSkippedItems})",
            FmtPct(p.MeanScoreABps),
            FmtPct(p.MeanScoreBBps),
            $"{(p.MeanDiffBps / 100.0).ToString("+0.00;-0.00;0.00", Inv)} pp",
            $"{p.WinsA}/{p.WinsB}/{p.Ties}",
            $"{(p.CliffsDeltaBps / 10_000.0).ToString("+0.000;-0.000;0.000", Inv)} ({p.CliffsMagnitude})",
            (p.ExactSignPValueBps / 10_000.0).ToString("0.0000", Inv),
            (p.HolmAdjustedPValueBps / 10_000.0).ToString("0.0000", Inv)
        }).ToList();

        PrintTable(["Pillar", "Shared(Skip)", "Mean A", "Mean B", "Diff", "W/L/T", "Cliff's δ", "Sign p", "Holm p"], pRows);
        return 0;
    }

    private static async Task<int> RunCompareAsync(ParsedCliArgs args, CancellationToken ct)
    {
        var groupBy = args.HasOption("group-by")
            ? ParsedCliArgs.ParseGroupBy(args.RequireString("group-by"))
            : ComparisonGroupBy.Auto;

        var dataRoot = args.GetString("data-root");
        var explicitArchive = args.GetString("archive");
        var explicitOut = args.GetString("out");
        var warnings = new List<string>();
        var paths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions
        {
            ExplicitDataRoot = dataRoot
        });

        List<ArchivedRunRecord> records;
        string archiveRoot;
        if (!string.IsNullOrWhiteSpace(explicitArchive))
        {
            archiveRoot = Path.GetFullPath(explicitArchive);
            records = ArchiveStore.LoadFromDirectory(archiveRoot, warnings).ToList();
        }
        else
        {
            records = LoadArchiveRecords(dataRoot, out paths, warnings).ToList();
            archiveRoot = paths.ArchiveRoot;
        }

        foreach (var w in warnings)
        {
            Console.Error.WriteLine($"Warning: {w}");
        }

        if (!args.HasOption("no-materialize") && string.IsNullOrWhiteSpace(explicitArchive) && records.Count > 0)
        {
            var validation = SuiteManifestLoader.LoadAndValidate(paths.AssetRoot);
            if (validation.IsValid && validation.LoadedSuite is { } suite)
            {
                var (updated, anyChanged) = await OneShotArtifactStore.MaterializeMissingArtifactsForArchiveAsync(
                    records,
                    suite,
                    paths,
                    progress: msg => Console.WriteLine($"  [oneshot] {msg}"),
                    ct: ct).ConfigureAwait(false);
                records = updated.ToList();
                if (anyChanged)
                {
                    Console.WriteLine("One-Shot artifacts & screenshots synchronized.");
                }
            }
        }

        var (htmlPath, csvPath) = ComparisonHtmlWriter.WriteReports(records, archiveRoot, groupBy, explicitOut);
        Console.WriteLine($"Records processed : {records.Count}");
        Console.WriteLine($"Comparison HTML   : {htmlPath}");
        Console.WriteLine($"Comparison CSV    : {csvPath}");
        return 0;
    }

    private static int RunExportVerificationSuite(ParsedCliArgs args)
    {
        var outDir = Path.GetFullPath(args.RequireString("out"));
        var count = VerificationSuiteExporter.ExportAll(outDir);
        Console.WriteLine($"Exported {count} Lean 4 differential verification vectors to '{outDir}'.");
        return 0;
    }

    private static int RunSeedDemoArchive(ParsedCliArgs args)
    {
        var dataRoot = args.RequireString("data-root");
        var paths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions
        {
            ExplicitAssetRoot = args.GetString("asset-root")
        });

        var summary = DemoArchiveSeeder.Seed(dataRoot, paths);
        var records = ArchiveStore.LoadFromDirectory(summary.ArchiveRoot);
        var cohorts = ComparisonReport.BuildReasoningScalingCohorts(records);

        Console.WriteLine($"Seeded {summary.Runs.Count} deterministic demo runs into:");
        Console.WriteLine($"  DataRoot    : {summary.DataRoot}");
        Console.WriteLine($"  ArchiveRoot : {summary.ArchiveRoot}");
        Console.WriteLine($"  RunsRoot    : {summary.RunsRoot}");
        Console.WriteLine($"  HTML Report : {summary.HtmlPath}");
        Console.WriteLine($"  CSV Report  : {summary.CsvPath}");
        Console.WriteLine();

        PrintRunResultsTable(summary.Runs);

        if (cohorts.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine($"Reasoning Scaling Cohorts ({cohorts.Count}):");
            foreach (var c in cohorts)
            {
                Console.WriteLine($"  - {c.DisplayName}: SweetSpot={c.SweetSpotLevel}, Peak={c.PeakScoreLevel}, Levels={string.Join(" -> ", c.Points.Select(p => $"{p.ReasoningLevel}:{FmtPct(p.CompositeHarmonicBps)}"))}");
            }
        }

        return 0;
    }

    private static void PrintCompletedTask(PillarItemResult item)
    {
        var score = item.SkippedDueToContextLimit ? "SKIP" : FmtPct(item.ScoreBps);
        var checks = item.TotalAssertions > 0 ? $" ({item.PassedAssertions}/{item.TotalAssertions})" : string.Empty;
        var think = item.EstimatedThinkingTokens > 0 ? $" | Think {item.EstimatedThinkingTokens.ToString("N0", Inv)} tok" : string.Empty;
        var retry = item.RequeryCount > 0 ? $" | Retry #{item.RequeryCount}" : string.Empty;
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] [TASK] {item.PillarId}/{item.ItemId} | {item.Status} | {score}{checks} | {FmtDuration(item.DurationMs)}{think}{retry}");
    }

    private static List<string> ParseRequestedAugmentPillars(string? rawPillar, out bool isMissingMode)
    {
        var raw = string.IsNullOrWhiteSpace(rawPillar) ? "missing" : rawPillar.Trim();
        var tokens = raw.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            isMissingMode = true;
            return PillarId.ExecutionOrder.ToList();
        }

        isMissingMode = false;
        var resolved = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var tok in tokens)
        {
            var lower = tok.Trim().ToLowerInvariant();
            if (lower is "missing" or "all-missing" or "allmissing")
            {
                isMissingMode = true;
                foreach (var p in PillarId.ExecutionOrder)
                {
                    if (seen.Add(p)) resolved.Add(p);
                }
                continue;
            }

            if (lower == "all")
            {
                foreach (var p in PillarId.ExecutionOrder)
                {
                    if (seen.Add(p)) resolved.Add(p);
                }
                continue;
            }

            try
            {
                var canonical = BenchmarkRunner.NormalizePillarIdOrThrow(tok);
                if (seen.Add(canonical)) resolved.Add(canonical);
            }
            catch (NotSupportedException ex)
            {
                throw new CliUsageException(ex.Message);
            }
        }

        return resolved;
    }

    private static async Task<int> RunAugmentPillarAsync(ParsedCliArgs args, CancellationToken ct, CancellationToken manualAbortToken)
    {
        var requestedPillars = ParseRequestedAugmentPillars(args.GetString("pillar"), out _);
        var overwrite = args.HasOption("overwrite");
        var skippedOnly = args.HasOption("skipped-only");
        var rescoreSaved = args.HasOption("rescore-saved");
        var tasksCsv = args.GetString("tasks");
        var explicitTaskIds = string.IsNullOrWhiteSpace(tasksCsv)
            ? null
            : tasksCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        var explicitRuntime = args.GetString("runtime");

        var recordPrefix = args.GetString("record");
        var allMissing = args.HasOption("all-missing");
        if (string.IsNullOrWhiteSpace(recordPrefix) && !allMissing)
        {
            throw new CliUsageException("Specify either '--record <idOrPrefix>' or '--all-missing'.");
        }

        var dataRoot = args.GetString("data-root");
        var assetRoot = args.GetString("asset-root");
        var paths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions
        {
            ExplicitAssetRoot = assetRoot,
            ExplicitDataRoot = dataRoot
        });

        var suite = SuiteManifestLoader.LoadOrThrow(paths.AssetRoot);
        var warnings = new List<string>();
        var allRecords = !string.IsNullOrWhiteSpace(dataRoot)
            ? ArchiveStore.LoadFromDirectory(paths.ArchiveRoot, warnings)
            : ArchiveStore.LoadAll(paths, warnings);
        foreach (var w in warnings)
        {
            Console.Error.WriteLine($"Warning: {w}");
        }

        List<string> ResolvePillarsForRecord(ArchivedRunRecord r)
        {
            if (overwrite || explicitTaskIds is { Count: > 0 })
            {
                return requestedPillars.ToList();
            }

            var expCounts = BenchmarkRunner.GetExpectedPillarCounts(suite, r.SuiteProfile);
            return requestedPillars.Where(pid =>
                BenchmarkRunner.IsPillarMissingOrErrored(r, pid, expCounts)
                || (skippedOnly
                    && string.Equals(pid, PillarId.RulerCtx, StringComparison.OrdinalIgnoreCase)
                    && r.Items.Any(i => string.Equals(i.PillarId, PillarId.RulerCtx, StringComparison.OrdinalIgnoreCase)
                                        && (i.SkippedDueToContextLimit || string.Equals(i.Status, "Error", StringComparison.OrdinalIgnoreCase))))
            ).ToList();
        }

        List<(ArchivedRunRecord Record, List<string> Pillars)> targets;
        if (!string.IsNullOrWhiteSpace(recordPrefix))
        {
            var rec = ResolveUniqueRecord(allRecords, recordPrefix, "--record");
            targets = [(rec, ResolvePillarsForRecord(rec))];
        }
        else
        {
            targets = allRecords
                .Where(r => !r.IsHistoricalImport)
                .Select(r => (Record: r, Pillars: ResolvePillarsForRecord(r)))
                .Where(x => x.Pillars.Count > 0)
                .OrderBy(x => x.Record.StartedAt)
                .ToList();
        }

        if (targets.Count == 0 || targets.All(t => t.Pillars.Count == 0))
        {
            Console.WriteLine($"No matching archived runs require augmentation for [{string.Join(", ", requestedPillars)}].");
            return 0;
        }

        if (rescoreSaved)
        {
            if (requestedPillars.Count != 1
                || (!string.Equals(requestedPillars[0], PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(requestedPillars[0], PillarId.AgenticHarness, StringComparison.OrdinalIgnoreCase)))
            {
                throw new CliUsageException("'--rescore-saved' is supported with '--pillar oneshot_repo' or '--pillar agentic_harness'.");
            }

            var isAgenticRebuild = string.Equals(requestedPillars[0], PillarId.AgenticHarness, StringComparison.OrdinalIgnoreCase);
            Console.WriteLine(isAgenticRebuild
                ? $"Rebuilding saved Agentic Workbenches offline for {targets.Count} archived run(s) (zero LLM calls)..."
                : $"Re-scoring saved One-Shot artifacts offline for {targets.Count} archived run(s) (zero LLM calls)...");
            foreach (var (rec0, _) in targets)
            {
                ct.ThrowIfCancellationRequested();
                Console.WriteLine($"=== {(isAgenticRebuild ? "Rebuilding workbenches" : "Rescoring")} {rec0.RecordId[..Math.Min(8, rec0.RecordId.Length)]}: {rec0.ModelId} ({rec0.Backend}) ===");
                if (isAgenticRebuild)
                {
                    var rebuilt = await BenchmarkRunner.RebuildSavedAgenticWorkbenchesAsync(
                        rec0,
                        explicitTaskIds,
                        paths,
                        progress: msg => Console.WriteLine($"  [{DateTime.Now:HH:mm:ss}] {msg}"),
                        cancellationToken: ct).ConfigureAwait(false);
                    Console.WriteLine($"  => Rebuilt Agentic workbenches for {rebuilt.RecordId[..Math.Min(8, rebuilt.RecordId.Length)]}: Agentic={FmtPct(rebuilt.PillarScores[PillarId.AgenticHarness].ScoreBps)} | Harmonic={FmtPct(rebuilt.CompositeHarmonicBps)}");
                }
                else
                {
                    var rescored = await BenchmarkRunner.RescoreSavedOneShotTasksAsync(
                        rec0,
                        explicitTaskIds,
                        paths,
                        progress: msg => Console.WriteLine($"  [{DateTime.Now:HH:mm:ss}] {msg}"),
                        itemCompleted: PrintCompletedTask,
                        cancellationToken: ct).ConfigureAwait(false);
                    Console.WriteLine($"  => Saved {rescored.RecordId[..Math.Min(8, rescored.RecordId.Length)]}: One-Shot={FmtPct(rescored.PillarScores[PillarId.OneShotRepo].ScoreBps)} | Harmonic={FmtPct(rescored.CompositeHarmonicBps)} | Retries={rescored.TotalRequeryCount}");
                }
            }

            return 0;
        }

        var maxTokens = args.GetInt("max-tokens") ?? BenchmarkDefaults.DefaultMaxTokens;
        var timeoutSeconds = args.GetInt("timeout") ?? BenchmarkDefaults.OfficialRequestTimeoutSeconds;
        var directServer = args.GetString("server");
        var directApiKey = args.GetString("api-key");

        Console.WriteLine($"Augmenting {targets.Count} archived run(s) across pillar selection [{string.Join(", ", requestedPillars)}] (overwrite={overwrite})...");
        var updatedCount = 0;

        if (!string.IsNullOrWhiteSpace(directServer))
        {
            var endpointUrl = AutoTunerDiscovery.NormalizeBaseUrl(directServer);
            using var probe = new ServerRuntimeProbe(apiKey: directApiKey);
            var runtime = await probe.ProbeAsync(endpointUrl, inspectLocalProcess: true, cancellationToken: ct).ConfigureAwait(false);

            foreach (var (rec0, pillarsForRec) in targets)
            {
                ct.ThrowIfCancellationRequested();
                if (manualAbortToken.IsCancellationRequested) break;
                var currentRec = rec0;
                Console.WriteLine($"=== Augmenting {currentRec.RecordId[..Math.Min(8, currentRec.RecordId.Length)]}: {currentRec.ModelId} ({currentRec.Backend}, {currentRec.EffectiveReasoningLevel}) -> [{string.Join(", ", pillarsForRec)}] ===");
                var opts = new BenchmarkOptions
                {
                    ServerUrl = endpointUrl,
                    ServerApiKey = directApiKey,
                    Model = currentRec.ModelId,
                    PresetRuntime = runtime,
                    MaxTokens = maxTokens,
                    TimeoutSeconds = timeoutSeconds,
                    AssetDirectory = paths.AssetRoot,
                    ArchiveDirectory = paths.ArchiveRoot
                };

                foreach (var pid in pillarsForRec)
                {
                    ct.ThrowIfCancellationRequested();
                    if (manualAbortToken.IsCancellationRequested) break;
                    if (explicitTaskIds is { Count: > 0 }
                        && string.Equals(pid, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase))
                    {
                        currentRec = await BenchmarkRunner.AugmentArchivedRunWithOneShotAsync(
                            currentRec,
                            explicitTaskIds,
                            opts,
                            paths,
                            progress: msg => Console.WriteLine($"  [{DateTime.Now:HH:mm:ss}] {msg}"),
                            itemCompleted: PrintCompletedTask,
                            cancellationToken: ct,
                            manualAbortToken: manualAbortToken).ConfigureAwait(false);
                    }
                    else if (string.Equals(pid, PillarId.RulerCtx, StringComparison.OrdinalIgnoreCase)
                        && (skippedOnly || explicitTaskIds is { Count: > 0 }))
                    {
                        currentRec = await BenchmarkRunner.AugmentArchivedRunWithSkippedRulerAsync(
                            currentRec,
                            opts,
                            paths,
                            progress: msg => Console.WriteLine($"  [{DateTime.Now:HH:mm:ss}] {msg}"),
                            itemCompleted: PrintCompletedTask,
                            cancellationToken: ct,
                            manualAbortToken: manualAbortToken,
                            specificTaskIds: explicitTaskIds).ConfigureAwait(false);
                    }
                    else
                    {
                        currentRec = await BenchmarkRunner.AugmentArchivedRunWithPillarAsync(
                            currentRec,
                            pid,
                            opts,
                            paths,
                            progress: msg => Console.WriteLine($"  [{DateTime.Now:HH:mm:ss}] {msg}"),
                            itemCompleted: PrintCompletedTask,
                            cancellationToken: ct,
                            manualAbortToken: manualAbortToken,
                            overwriteAll: overwrite).ConfigureAwait(false);
                    }

                    Console.WriteLine($"  => Saved {currentRec.RecordId[..Math.Min(8, currentRec.RecordId.Length)]}: {PillarId.DisplayName(pid)}={FmtPct(currentRec.PillarScores[pid].ScoreBps)} | Harmonic={FmtPct(currentRec.CompositeHarmonicBps)} | Complete={currentRec.IsComplete}");
                }

                updatedCount++;
            }

            Console.WriteLine($"Augmented {updatedCount}/{targets.Count} archived run(s).");
            return 0;
        }

        // AutoTuner orchestration mode: resolve runtime (explicit --runtime or generic Backend shorthand),
        // apply requested reasoning/kv overrides, run all requested pillars in one model session, and restore cleanly.
        var atUrl = args.GetString("autotuner-url");
        var atToken = args.GetString("token");
        var conn = AutoTunerDiscovery.Discover(atUrl, atToken)
            ?? throw new InvalidOperationException("Provide '--server <url>' or ensure AutoTuner is running/discoverable.");
        var stopWhenDone = args.HasOption("stop-when-done");
        var forceStop = args.HasOption("force-stop");

        using var atClient = new AutoTunerClient(conn);
        var health = await atClient.GetHealthAsync(ct).ConfigureAwait(false);
        var models = await atClient.GetModelsAsync(ct).ConfigureAwait(false);
        var runtimes = await atClient.GetRuntimesAsync(ct).ConfigureAwait(false);
        var modelById = models.ToDictionary(m => m.Id, m => m, StringComparer.OrdinalIgnoreCase);

        var groups = targets
            .Select(x =>
            {
                var r = x.Record;
                var atModelId = BenchmarkRunner.TryReadAutoTunerModelIdFromRunDirectory(r.RunDirectory);
                if (string.IsNullOrWhiteSpace(atModelId) || !modelById.ContainsKey(atModelId))
                {
                    atModelId = CampaignRunner.ResolveCatalogModel(r.ModelId, models);
                }

                var runtimeKey = !string.IsNullOrWhiteSpace(explicitRuntime)
                    ? explicitRuntime.Trim()
                    : RuntimeKeys.NormalizeBackend(r.Backend);
                if (runtimeKey == ServerRuntimeInfo.UnknownValue)
                {
                    runtimeKey = r.Backend;
                }

                return (Record: r, Pillars: x.Pillars, AutoTunerModelId: atModelId, RuntimeKey: runtimeKey, Reason: ReasoningLevel.Normalize(r.EffectiveReasoningLevel));
            })
            .GroupBy(x => (x.AutoTunerModelId, x.RuntimeKey, x.Reason))
            .OrderBy(g => g.Key.AutoTunerModelId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Key.RuntimeKey, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => string.Equals(g.Key.Reason, "default", StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(g => ReasoningLevel.Rank(g.Key.Reason))
            .ToList();

        var restoreActions = new List<(string ModelId, string? RuntimeId, string? ProfileSlot, string? Mode, bool? Thinking, Dictionary<string, object?> Values, bool AllowRestore)>();
        try
        {
            foreach (var grp in groups)
            {
                ct.ThrowIfCancellationRequested();
                if (manualAbortToken.IsCancellationRequested) break;
                var rep = grp.First().Record;
                modelById.TryGetValue(grp.Key.AutoTunerModelId, out var catalogModel);
                var targetRuntimeId = CampaignRunner.ResolveRuntimeId(
                    grp.Key.RuntimeKey,
                    catalogModel,
                    runtimes);

                var liveStatus = await atClient.GetStatusAsync(ct).ConfigureAwait(false);
                if ((liveStatus.IsReady || !string.IsNullOrWhiteSpace(liveStatus.ActiveModel))
                    && (!string.Equals(liveStatus.ActiveModel, grp.Key.AutoTunerModelId, StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(liveStatus.ActiveRuntime, targetRuntimeId, StringComparison.OrdinalIgnoreCase)))
                {
                    if (liveStatus.IsManualServer && !forceStop)
                    {
                        throw new InvalidOperationException(
                            $"AutoTuner has a manual GUI server running ('{liveStatus.ActiveModel}', managed_by=manual). Stop it or pass '--force-stop'.");
                    }

                    await atClient.StopAsync(force: forceStop, ct).ConfigureAwait(false);
                }

                AutoTunerSettingsSnapshot? baselineSnap = null;
                try
                {
                    baselineSnap = await atClient.GetSettingsAsync(grp.Key.AutoTunerModelId, targetRuntimeId, cancellationToken: ct).ConfigureAwait(false);
                }
                catch (AutoTunerApiException ex) when (ex.Status == 409)
                {
                    var st = await atClient.GetStatusAsync(ct).ConfigureAwait(false);
                    if (st.IsManualServer && !forceStop)
                    {
                        throw new InvalidOperationException("AutoTuner /settings blocked by manual GUI server (pass '--force-stop').", ex);
                    }
                    await atClient.StopAsync(force: forceStop, ct).ConfigureAwait(false);
                    baselineSnap = await atClient.GetSettingsAsync(grp.Key.AutoTunerModelId, targetRuntimeId, cancellationToken: ct).ConfigureAwait(false);
                }

                Dictionary<string, object?>? switchSettings = null;
                if (string.Equals(grp.Key.Reason, "off", StringComparison.Ordinal))
                {
                    switchSettings = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["thinking"] = false,
                        ["reasoning_effort"] = "off",
                        ["reasoning_budget"] = 0
                    };
                }
                else if (grp.Key.Reason is "minimal" or "low" or "medium" or "high" or "xhigh")
                {
                    switchSettings = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["thinking"] = true,
                        ["reasoning_effort"] = grp.Key.Reason
                    };
                    if (rep.ReasoningBudgetTokens is >= 0)
                    {
                        switchSettings["reasoning_budget"] = rep.ReasoningBudgetTokens.Value;
                    }
                }

                if (switchSettings is not null && baselineSnap is not null)
                {
                    var capturedValues = new Dictionary<string, object?>(StringComparer.Ordinal);
                    if (baselineSnap.Values is not null)
                    {
                        foreach (var k in new[] { "ctx", "ctx_size", "cache_k", "kv_type_k", "cache_v", "kv_type_v", "reasoning", "reasoning_effort", "think_budget", "reasoning_budget" })
                        {
                            if (baselineSnap.Values.TryGetValue(k, out var vel))
                            {
                                capturedValues[k] = vel.ValueKind switch
                                {
                                    System.Text.Json.JsonValueKind.String => vel.GetString(),
                                    System.Text.Json.JsonValueKind.Number => vel.TryGetInt64(out var l) ? l : vel.GetDouble(),
                                    System.Text.Json.JsonValueKind.True => true,
                                    System.Text.Json.JsonValueKind.False => false,
                                    _ => null
                                };
                            }
                        }
                    }

                    bool? capturedThinking = null;
                    if (baselineSnap.LaunchOptions is not null
                        && baselineSnap.LaunchOptions.TryGetValue("thinking", out var launchThinkEl)
                        && (launchThinkEl.ValueKind == System.Text.Json.JsonValueKind.True
                            || launchThinkEl.ValueKind == System.Text.Json.JsonValueKind.False))
                    {
                        capturedThinking = launchThinkEl.GetBoolean();
                    }

                    if (!string.IsNullOrWhiteSpace(baselineSnap.ProfileSlot)
                        && baselineSnap.ProfileSlot.StartsWith("custom", StringComparison.OrdinalIgnoreCase))
                    {
                        capturedValues.TryAdd("reasoning", "auto");
                        capturedValues.TryAdd("think_budget", -1);
                        capturedThinking ??= true;
                    }
                    var rtMatches = string.IsNullOrWhiteSpace(baselineSnap.RuntimeId)
                        || string.Equals(baselineSnap.RuntimeId, targetRuntimeId, StringComparison.OrdinalIgnoreCase);
                    restoreActions.Add((grp.Key.AutoTunerModelId, targetRuntimeId, baselineSnap.ProfileSlot, baselineSnap.Mode, capturedThinking, capturedValues, rtMatches));
                }

                Console.WriteLine($"=== Switching AutoTuner -> {grp.Key.AutoTunerModelId} ({targetRuntimeId}, reason={grp.Key.Reason}) ===");
                var switchStatus = await atClient.SwitchAsync(
                    grp.Key.AutoTunerModelId,
                    targetRuntimeId,
                    TimeSpan.FromMinutes(15),
                    progress: msg => Console.WriteLine($"  [{DateTime.Now:HH:mm:ss}] {msg}"),
                    cancellationToken: ct,
                    settings: switchSettings).ConfigureAwait(false);

                var endpointUrl = AutoTunerDiscovery.NormalizeBaseUrl(switchStatus.BackendUrl!);
                var endpointModel = new[] { switchStatus.Alias, switchStatus.ActiveModel, switchStatus.Model?.Id, rep.ModelId }
                    .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))!.Trim();
                var presetRuntime = switchStatus.ToRuntimeInfo(health.Version, catalogModel);
                var crashHandler = new AutoTunerServerCrashRecoveryHandler(
                    atClient,
                    grp.Key.AutoTunerModelId,
                    targetRuntimeId,
                    switchSettings,
                    TimeSpan.FromMinutes(15),
                    health.Version,
                    catalogModel);
                var swarmController = new AutoTunerSwarmParallelController(
                    atClient,
                    grp.Key.AutoTunerModelId,
                    targetRuntimeId,
                    switchSettings,
                    TimeSpan.FromMinutes(15),
                    restoreRunningBaselineOnDispose: !stopWhenDone || grp.Count() > 1);

                foreach (var entry in grp)
                {
                    var currentRec = entry.Record;
                    ct.ThrowIfCancellationRequested();
                    if (manualAbortToken.IsCancellationRequested) break;
                    Console.WriteLine($"  Augmenting {currentRec.RecordId[..Math.Min(8, currentRec.RecordId.Length)]} ({currentRec.ModelFamily} {currentRec.Quant} · {currentRec.Backend} · {currentRec.EffectiveReasoningLevel}) -> [{string.Join(", ", entry.Pillars)}]...");
                    var opts = new BenchmarkOptions
                    {
                        ServerUrl = endpointUrl,
                        ServerApiKey = switchStatus.BackendApiKey,
                        Model = endpointModel,
                        PresetRuntime = presetRuntime,
                        ServerCrashRecoveryHandler = crashHandler,
                        SwarmParallelController = swarmController,
                        MaxTokens = maxTokens,
                        TimeoutSeconds = timeoutSeconds,
                        AssetDirectory = paths.AssetRoot,
                        ArchiveDirectory = paths.ArchiveRoot
                    };

                    foreach (var pid in entry.Pillars)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (manualAbortToken.IsCancellationRequested) break;
                        if (explicitTaskIds is { Count: > 0 }
                            && string.Equals(pid, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase))
                        {
                            currentRec = await BenchmarkRunner.AugmentArchivedRunWithOneShotAsync(
                                currentRec,
                                explicitTaskIds,
                                opts,
                                paths,
                                progress: msg => Console.WriteLine($"    [{DateTime.Now:HH:mm:ss}] {msg}"),
                                itemCompleted: PrintCompletedTask,
                                cancellationToken: ct,
                                manualAbortToken: manualAbortToken).ConfigureAwait(false);
                        }
                        else if (string.Equals(pid, PillarId.RulerCtx, StringComparison.OrdinalIgnoreCase)
                            && (skippedOnly || explicitTaskIds is { Count: > 0 }))
                        {
                            currentRec = await BenchmarkRunner.AugmentArchivedRunWithSkippedRulerAsync(
                                currentRec,
                                opts,
                                paths,
                                progress: msg => Console.WriteLine($"    [{DateTime.Now:HH:mm:ss}] {msg}"),
                                itemCompleted: PrintCompletedTask,
                                cancellationToken: ct,
                                manualAbortToken: manualAbortToken,
                                specificTaskIds: explicitTaskIds).ConfigureAwait(false);
                        }
                        else
                        {
                            currentRec = await BenchmarkRunner.AugmentArchivedRunWithPillarAsync(
                                currentRec,
                                pid,
                                opts,
                                paths,
                                progress: msg => Console.WriteLine($"    [{DateTime.Now:HH:mm:ss}] {msg}"),
                                itemCompleted: PrintCompletedTask,
                                cancellationToken: ct,
                                manualAbortToken: manualAbortToken,
                                overwriteAll: overwrite).ConfigureAwait(false);
                        }

                        Console.WriteLine($"  => Saved {currentRec.RecordId[..Math.Min(8, currentRec.RecordId.Length)]}: {PillarId.DisplayName(pid)}={FmtPct(currentRec.PillarScores[pid].ScoreBps)} | Harmonic={FmtPct(currentRec.CompositeHarmonicBps)} | Complete={currentRec.IsComplete}");
                    }

                    updatedCount++;
                }
            }
        }
        finally
        {
            using var cleanupCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            if (stopWhenDone)
            {
                try
                {
                    await atClient.StopAsync(force: forceStop, cleanupCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    // Ignore best-effort cleanup failure.
                }
            }

            foreach (var r in restoreActions)
            {
                if (!r.AllowRestore) continue;
                try
                {
                    if (!string.IsNullOrWhiteSpace(r.ProfileSlot) && r.ProfileSlot.StartsWith("custom", StringComparison.OrdinalIgnoreCase))
                    {
                        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["profile_slot"] = r.ProfileSlot,
                            ["values"] = r.Values,
                            ["restart"] = false,
                            ["runtime_id"] = r.RuntimeId
                        };
                        if (r.Thinking is bool origThinking) payload["thinking"] = origThinking;
                        if (!string.IsNullOrWhiteSpace(r.Mode)) payload["mode"] = r.Mode;
                        await atClient.UpdateSettingsAsync(r.ModelId, payload, restart: false, cancellationToken: cleanupCts.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        await atClient.ResetSettingsAsync(r.ModelId, restart: false, profileSlot: null, cancellationToken: cleanupCts.Token, runtimeId: r.RuntimeId).ConfigureAwait(false);
                    }
                }
                catch
                {
                    // Best-effort baseline restore.
                }
            }
        }

        Console.WriteLine($"Augmented {updatedCount}/{targets.Count} archived run(s).");
        return 0;
    }

    private static IReadOnlyList<ArchivedRunRecord> LoadArchiveRecords(
        string? explicitDataRoot,
        out BenchmarkPathSet paths,
        List<string> warnings)
    {
        var resolvedDataRoot = BenchmarkPathResolver.ResolveDataRoot(explicitDataRoot);
        var archiveRoot = Path.Combine(resolvedDataRoot, BenchmarkDefaults.DefaultArchiveFolderName);
        var runsRoot = Path.Combine(resolvedDataRoot, "Runs");
        var settingsFile = Path.Combine(resolvedDataRoot, "settings.json");

        string assetRoot;
        try
        {
            var fullPaths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions
            {
                ExplicitDataRoot = explicitDataRoot
            });
            paths = fullPaths;
            assetRoot = fullPaths.AssetRoot;
        }
        catch (DirectoryNotFoundException)
        {
            // Archive read-only inspection can still proceed even if launched away from benchmark assets.
            assetRoot = resolvedDataRoot;
            paths = new BenchmarkPathSet
            {
                AssetRoot = assetRoot,
                DataRoot = resolvedDataRoot,
                RunsRoot = runsRoot,
                ArchiveRoot = archiveRoot,
                SettingsFile = settingsFile
            };
        }

        if (string.IsNullOrWhiteSpace(explicitDataRoot) && !string.IsNullOrWhiteSpace(paths.RepositoryArchiveRoot))
        {
            ArchiveStore.SyncRepositorySeedToUserPool(paths, warnings);
            ArchiveStore.SyncUserPoolToRepositoryArchive(paths, warnings);
        }

        return !string.IsNullOrWhiteSpace(explicitDataRoot)
            ? ArchiveStore.LoadFromDirectory(paths.ArchiveRoot, warnings)
            : ArchiveStore.LoadAll(paths, warnings);
    }

    private static ArchivedRunRecord ResolveUniqueRecord(
        IReadOnlyList<ArchivedRunRecord> records,
        string prefixOrId,
        string flagName)
    {
        var needle = prefixOrId.Trim();
        var exact = records.Where(r => string.Equals(r.RecordId, needle, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count == 1)
        {
            return exact[0];
        }

        var matches = records
            .Where(r => r.RecordId.StartsWith(needle, StringComparison.OrdinalIgnoreCase)
                        || r.RunId.StartsWith(needle, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matches.Count == 0)
        {
            throw new InvalidOperationException($"No archived run matched '{needle}' for '{flagName}'.");
        }

        if (matches.Count > 1)
        {
            var preview = string.Join(", ", matches.Take(5).Select(m => m.RecordId[..Math.Min(10, m.RecordId.Length)]));
            throw new InvalidOperationException($"Prefix '{needle}' for '{flagName}' is ambiguous ({matches.Count} matches: {preview}...). Provide more characters.");
        }

        return matches[0];
    }

    private static void PrintRunResultsTable(IReadOnlyList<BenchmarkRunResult> results)
    {
        if (results.Count == 0)
        {
            Console.WriteLine("No runs completed.");
            return;
        }

        var rows = results.Select(r =>
        {
            var code = r.Pillars.TryGetValue(PillarId.CodeHybrid, out var c) ? FmtPct(c.ScoreBps) : "-";
            var ruler = r.Pillars.TryGetValue(PillarId.RulerCtx, out var ru) ? FmtPct(ru.ScoreBps) : "-";
            var bfcl = r.Pillars.TryGetValue(PillarId.BfclTools, out var b) ? FmtPct(b.ScoreBps) : "-";
            var oneshot = r.Pillars.TryGetValue(PillarId.OneShotRepo, out var o) ? FmtPct(o.ScoreBps) : "-";
            var bidi = r.Pillars.TryGetValue(PillarId.BidiPerturb, out var bd) ? FmtPct(bd.ScoreBps) : "-";
            var agentic = r.Pillars.TryGetValue(PillarId.AgenticHarness, out var ag) ? FmtPct(ag.ScoreBps) : "-";

            var rulerDiag = r.RulerDiagnostics is { } rd
                ? $"{FmtPct(rd.FullAucc6Bps)}/{rd.EffectiveContextK}k/{(rd.DegradationKneeK > 0 ? rd.DegradationKneeK + "k" : "none")}"
                : "-";

            var durationMs = Math.Max(r.ReasoningAnalytics.TotalDurationMs, (long)(r.CompletedAt - r.StartedAt).TotalMilliseconds);
            return new[]
            {
                r.ModelIdentity.DisplayLabel,
                r.ServerMetadata.KvCacheKey,
                r.EffectiveReasoningLevel,
                FmtPct(r.CompositeHarmonicBps),
                FmtPct(r.CompositeArithmeticBps),
                $"{code} | {ruler} | {bfcl} | {oneshot} | {bidi} | {agentic}",
                rulerDiag,
                r.ReasoningAnalytics.MeanThinkingTokensPerItem.ToString(Inv),
                FmtDuration(durationMs),
                r.RecordId[..Math.Min(8, r.RecordId.Length)]
            };
        }).ToList();

        PrintTable(
            ["Model", "KV", "Reasoning", "Harmonic", "Arithm.", "6 Pillars (Code|RUL|BFCL|1S|Bidi|Ag)", "RULER AUCC/Eff.Ctx/Knee", "Think-Tok/Task", "Duration", "RecordId"],
            rows);
    }

    private static void PrintTable(IReadOnlyList<string> headers, IReadOnlyList<string[]> rows)
    {
        var widths = new int[headers.Count];
        for (var i = 0; i < headers.Count; i++)
        {
            widths[i] = headers[i].Length;
        }

        foreach (var row in rows)
        {
            for (var i = 0; i < Math.Min(headers.Count, row.Length); i++)
            {
                widths[i] = Math.Max(widths[i], row[i].Length);
            }
        }

        string FormatRow(IReadOnlyList<string> cells)
        {
            var sb = new StringBuilder();
            for (var i = 0; i < headers.Count; i++)
            {
                if (i > 0) sb.Append("  ");
                var val = i < cells.Count ? cells[i] : string.Empty;
                sb.Append(val.PadRight(widths[i]));
            }

            return sb.ToString();
        }

        Console.WriteLine(FormatRow(headers));
        Console.WriteLine(string.Join("  ", widths.Select(w => new string('-', w))));
        foreach (var row in rows)
        {
            Console.WriteLine(FormatRow(row));
        }
    }

    private static string FmtPct(long bps) => $"{(bps / 100.0).ToString("0.00", Inv)}%";

    private static string FmtCtx(int? tokens) => ServerRuntimeInfo.FormatContextSize(tokens);

    private static string FmtDuration(long ms)
    {
        if (ms < 1_000) return $"{ms}ms";
        if (ms < 60_000) return $"{(ms / 1000.0).ToString("0.0", Inv)}s";
        var ts = TimeSpan.FromMilliseconds(ms);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}h{ts.Minutes:D2}m{ts.Seconds:D2}s"
            : $"{ts.Minutes}m{ts.Seconds:D2}s";
    }

    private static void PrintHelp(string? subcommand)
    {
        Console.WriteLine($"PandaBench CLI v{BenchmarkDefaults.ToolVersion} (MIT)");
        Console.WriteLine("Scientific 6-pillar local LLM benchmark suite (Code Hybrid, RULER 32k-1M, BFCL Tools, One-Shot Repo, Bidi & Perturbation, Agentic Harness).");
        Console.WriteLine();

        if (!string.IsNullOrWhiteSpace(subcommand))
        {
            switch (subcommand.ToLowerInvariant())
            {
                case "validate":
                    Console.WriteLine("Usage: pandabench validate [--self-test-tasks] [--asset-root <dir>] [--data-root <dir>]");
                    return;
                case "models":
                    Console.WriteLine("Usage: pandabench models [--server <url>] [--api-key <key>]");
                    return;
                case "run":
                    Console.WriteLine("Usage: pandabench run --server <url> --model <id> [--profile full|quick|code|ruler|bfcl|oneshot|bidi|agentic]");
                    Console.WriteLine("         [--reasoning-effort default|off|minimal|low|medium|high|xhigh] [--reasoning-sweep off,low,medium,high,xhigh]");
                    Console.WriteLine("         [--reasoning-budget <int>] [--ruler-tiers 32k,64k,128k,256k,420k,512k,768k,1024k] [--repeats <n>]");
                    Console.WriteLine("         [--seed <n>] [--max-tokens <n>] [--timeout <sec>] [--api-key <key>] [--quant <str>] [--data-root <dir>]");
                    return;
                case "autotuner":
                    Console.WriteLine("Usage: pandabench autotuner [--url <url>] [--token <tok>]");
                    return;
                case "campaign":
                    Console.WriteLine("Usage: pandabench campaign [--autotuner-url <url>] [--token <tok>] [--models <id1,id2|all>] [--runtimes <rt1,rt2>]");
                    Console.WriteLine("         [--kv-sweep default,f16,q8_0,q4_0] [--reasoning-sweep off,low,medium,high,xhigh] [--reasoning-budget <int>]");
                    Console.WriteLine("         [--max-ctx-cap <tokens>] [--max-tokens <n>] [--timeout <sec>] [--profile full|quick] [--repeats <n>]");
                    Console.WriteLine("         [--resume] [--force-restart] [--no-reset] [--stop-when-done] [--force-stop] [--data-root <dir>]");
                    return;
                case "archive-list":
                    Console.WriteLine("Usage: pandabench archive-list [--group-by auto|model|reasoning|kv|backend|full] [--scope official|complete|all]");
                    Console.WriteLine("         [--aggregate mean|median|best|latest] [--reasoning <level>] [--data-root <dir>]");
                    return;
                case "archive-sync":
                    Console.WriteLine("Usage: pandabench archive-sync [--asset-root <dir>] [--data-root <dir>]");
                    return;
                case "stats-compare":
                    Console.WriteLine("Usage: pandabench stats-compare --a <recordIdOrPrefix> --b <recordIdOrPrefix> [--data-root <dir>]");
                    return;
                case "compare":
                    Console.WriteLine("Usage: pandabench compare [--group-by auto|model|reasoning|kv|backend|full] [--no-materialize] [--archive <dir>] [--out <dir>] [--data-root <dir>]");
                    return;
                case "augment-pillar":
                    Console.WriteLine("Usage: pandabench augment-pillar [--pillar code_hybrid,ruler_ctx,bfcl_tools,oneshot_repo,bidi_perturb,agentic_harness|missing|all] (--record <id> | --all-missing) [--tasks OS-05] [--skipped-only] [--overwrite] [--rescore-saved] [--server <url> | --autotuner-url <url> [--runtime <id|hip|vulkan>]] [--max-tokens <n>] [--timeout <sec>] [--stop-when-done] [--force-stop] [--data-root <dir>]");
                    return;
                case "export-verification-suite":
                    Console.WriteLine("Usage: pandabench export-verification-suite --out <dir>");
                    return;
                case "seed-demo-archive":
                    Console.WriteLine("Usage: pandabench seed-demo-archive --data-root <dir>");
                    return;
            }
        }

        Console.WriteLine("Commands:");
        Console.WriteLine("  validate [--self-test-tasks]              Validate suite SHA-256 manifest, toolchains, and reference tasks");
        Console.WriteLine("  models [--server <url>] [--api-key <k>]   Probe llama-server models, contexts, KV cache, and reasoning");
        Console.WriteLine("  run --server <url> --model <id> [opts]    Execute benchmark run or reasoning-level sweep");
        Console.WriteLine("  autotuner [--url <url>] [--token <t>]     Discover AutoTuner v5.8.x status, VRAM, models, and runtimes");
        Console.WriteLine("  campaign [opts]                           Orchestrate AutoTuner matrix sweep (Models x Runtimes x KV x Reasoning)");
        Console.WriteLine("  archive-list [opts]                       Display leaderboard from archived runs");
        Console.WriteLine("  archive-sync [opts]                       Sync completed runs bidirectionally between %LOCALAPPDATA% and repo archive/");
        Console.WriteLine("  stats-compare --a <id> --b <id> [opts]    Lean-4 paired statistical comparison between two runs");
        Console.WriteLine("  compare [opts]                            Generate offline self-contained comparison.html and comparison.csv");
        Console.WriteLine("  augment-pillar [opts]                     Backfill missing/errored pillars (code, ruler, bfcl, oneshot, bidi, agentic) onto archived runs");
        Console.WriteLine("  export-verification-suite --out <dir>     Export Lean 4 differential verification vectors");
        Console.WriteLine("  seed-demo-archive --data-root <dir>       Seed isolated deterministic demo archive for UI/report inspection");
        Console.WriteLine();
        Console.WriteLine("Exit codes: 0=success, 1=failure, 2=usage/argument error.");
    }
}
