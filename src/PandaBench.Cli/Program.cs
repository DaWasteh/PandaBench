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
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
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
                "run" => await RunBenchmarkAsync(parsed, cts.Token).ConfigureAwait(false),
                "autotuner" => await RunAutoTunerAsync(parsed, cts.Token).ConfigureAwait(false),
                "campaign" => await RunCampaignAsync(parsed, cts.Token).ConfigureAwait(false),
                "archive-list" => RunArchiveList(parsed),
                "stats-compare" => RunStatsCompare(parsed),
                "compare" => RunCompare(parsed),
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
        Console.WriteLine($"[1/3] Code Hybrid reference solutions ({suite.CodeHybrid.Tasks.Count} tasks):");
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
        Console.WriteLine($"[2/3] RULER deterministic generation across 32k..512k ({suite.RulerCtx.TaskMatrix.Count} tasks):");
        var cal = RulerGenerator.CreateEstimatedCalibration(suite.RulerCtx);
        var rulerPassed = 0;
        foreach (var entry in suite.RulerCtx.TaskMatrix)
        {
            ct.ThrowIfCancellationRequested();
            var gen = RulerGenerator.GenerateTask(suite.RulerCtx, entry, cal);
            var withinBudget = gen.EstimatedPromptTokens > 0 && gen.EstimatedPromptTokens <= gen.SafeTierBudgetTokens;
            var hasTruth = entry.Family.ToUpperInvariant() switch
            {
                "MK-NIAH" => gen.MkNiahExpectedMap is { Count: 4 },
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
        Console.WriteLine($"[3/3] BFCL scenarios & VirtualEnvSandbox ({suite.BfclTools.Scenarios.Count} scenarios):");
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

    private static async Task<int> RunBenchmarkAsync(ParsedCliArgs args, CancellationToken ct)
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

        var defaultOpts = new BenchmarkOptions();
        var options = new BenchmarkOptions
        {
            ServerUrl = serverUrl,
            ServerApiKey = apiKey,
            Model = model,
            SuiteProfile = profile,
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
            ? await BenchmarkRunner.RunReasoningSweepAsync(options, reasoningSweep, progress: Progress, cancellationToken: ct).ConfigureAwait(false)
            : await BenchmarkRunner.RunWithRepeatsAsync(options, progress: Progress, cancellationToken: ct).ConfigureAwait(false);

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
        Console.WriteLine($"Active Status    : {status.Status} | ActiveModel={status.ActiveModel ?? "—"} | Runtime={status.ActiveRuntime ?? "—"} | Backend={status.BackendUrl ?? "—"}");
        if (status.Model?.NCtxTrain is > 0 || status.Launch?.CtxSize is > 0)
        {
            Console.WriteLine($"Active Context   : Launch n_ctx={FmtCtx(status.Launch?.CtxSize)} | Model n_ctx_train={FmtCtx(status.Model?.NCtxTrain)}");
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

    private static async Task<int> RunCampaignAsync(ParsedCliArgs args, CancellationToken ct)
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
        var profile = args.HasOption("profile")
            ? ParsedCliArgs.ParseProfile(args.RequireString("profile"), allowPillarOnly: true)
            : SuiteProfileKind.OfficialFull;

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
            BaseOptions = new BenchmarkOptions
            {
                SuiteProfile = profile,
                AssetDirectory = assetRoot,
                ArchiveDirectory = archiveDir
            }
        };

        var result = await CampaignRunner.RunAsync(
            plan,
            progress: msg => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {msg}"),
            cancellationToken: ct).ConfigureAwait(false);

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
            e.ModelFamily,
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
            $"{e.EffectiveContextK}k",
            e.MeanThinkingTokensPerItem.ToString(Inv),
            e.RepresentativeRecord.RecordId[..Math.Min(8, e.RepresentativeRecord.RecordId.Length)]
        }).ToList();

        PrintTable(
            ["Rank", "Model", "Quant", "Backend", "KV", "Reasoning", "Harmonic", "Arithm.", "Code", "RULER", "BFCL", "OneShot", "Eff.Ctx", "Think/Item", "RecordId"],
            rows);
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

    private static int RunCompare(ParsedCliArgs args)
    {
        var groupBy = args.HasOption("group-by")
            ? ParsedCliArgs.ParseGroupBy(args.RequireString("group-by"))
            : ComparisonGroupBy.Auto;

        var dataRoot = args.GetString("data-root");
        var warnings = new List<string>();
        var records = LoadArchiveRecords(dataRoot, out var paths, warnings);
        foreach (var w in warnings)
        {
            Console.Error.WriteLine($"Warning: {w}");
        }

        var (htmlPath, csvPath) = ComparisonHtmlWriter.WriteReports(records, paths.ArchiveRoot, groupBy);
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
                $"{code} | {ruler} | {bfcl} | {oneshot}",
                rulerDiag,
                r.ReasoningAnalytics.MeanThinkingTokensPerItem.ToString(Inv),
                FmtDuration(durationMs),
                r.RecordId[..Math.Min(8, r.RecordId.Length)]
            };
        }).ToList();

        PrintTable(
            ["Model", "KV", "Reasoning", "Harmonic", "Arithm.", "4 Pillars (Code|RUL|BFCL|1S)", "RULER AUCC/Eff.Ctx/Knee", "Think-Tok/Task", "Duration", "RecordId"],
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
        Console.WriteLine("Scientific multi-pillar local LLM benchmark suite (Code Hybrid, RULER 32k-512k, BFCL Tools, One-Shot Repo).");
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
                    Console.WriteLine("Usage: pandabench run --server <url> --model <id> [--profile full|quick|code|ruler|bfcl|oneshot]");
                    Console.WriteLine("         [--reasoning-effort default|off|minimal|low|medium|high|xhigh] [--reasoning-sweep off,low,medium,high,xhigh]");
                    Console.WriteLine("         [--reasoning-budget <int>] [--ruler-tiers 32k,64k,128k,256k,420k,512k] [--repeats <n>]");
                    Console.WriteLine("         [--seed <n>] [--max-tokens <n>] [--timeout <sec>] [--api-key <key>] [--quant <str>] [--data-root <dir>]");
                    return;
                case "autotuner":
                    Console.WriteLine("Usage: pandabench autotuner [--url <url>] [--token <tok>]");
                    return;
                case "campaign":
                    Console.WriteLine("Usage: pandabench campaign [--autotuner-url <url>] [--token <tok>] [--models <id1,id2|all>] [--runtimes <rt1,rt2>]");
                    Console.WriteLine("         [--kv-sweep default,f16,q8_0,q4_0] [--reasoning-sweep off,low,medium,high,xhigh] [--reasoning-budget <int>]");
                    Console.WriteLine("         [--max-ctx-cap <tokens>] [--profile full|quick] [--repeats <n>] [--force-restart] [--no-reset] [--stop-when-done] [--data-root <dir>]");
                    return;
                case "archive-list":
                    Console.WriteLine("Usage: pandabench archive-list [--group-by auto|model|reasoning|kv|backend|full] [--scope official|complete|all]");
                    Console.WriteLine("         [--aggregate mean|median|best|latest] [--reasoning <level>] [--data-root <dir>]");
                    return;
                case "stats-compare":
                    Console.WriteLine("Usage: pandabench stats-compare --a <recordIdOrPrefix> --b <recordIdOrPrefix> [--data-root <dir>]");
                    return;
                case "compare":
                    Console.WriteLine("Usage: pandabench compare [--group-by auto|model|reasoning|kv|backend|full] [--data-root <dir>]");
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
        Console.WriteLine("  autotuner [--url <url>] [--token <t>]     Discover AutoTuner v5.7.x status, VRAM, models, and runtimes");
        Console.WriteLine("  campaign [opts]                           Orchestrate AutoTuner matrix sweep (Models x Runtimes x KV x Reasoning)");
        Console.WriteLine("  archive-list [opts]                       Display leaderboard from archived runs");
        Console.WriteLine("  stats-compare --a <id> --b <id> [opts]    Lean-4 paired statistical comparison between two runs");
        Console.WriteLine("  compare [opts]                            Generate offline self-contained comparison.html and comparison.csv");
        Console.WriteLine("  export-verification-suite --out <dir>     Export Lean 4 differential verification vectors");
        Console.WriteLine("  seed-demo-archive --data-root <dir>       Seed isolated deterministic demo archive for UI/report inspection");
        Console.WriteLine();
        Console.WriteLine("Exit codes: 0=success, 1=failure, 2=usage/argument error.");
    }
}
