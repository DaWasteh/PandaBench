using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PandaBench.Core;

public sealed record AgenticOracleEvaluation(
    bool Compiled,
    bool NegativeConstraintViolated,
    long ChecksBps,
    int PassedChecks,
    int TotalChecks,
    IReadOnlyList<OneShotCheckResult> CheckBreakdown,
    string VerificationLog,
    Dictionary<string, string> Metadata);

public sealed record AgenticEvaluationResult(
    PillarSummaryResult Summary,
    AgenticDiagnosticsSummary Diagnostics);

/// <summary>
/// Evaluates Pillar 6 (<c>agentic_harness</c>) inside a frozen, Pi-inspired minimal coding-agent
/// harness with isolated workspaces, <c>list_dir</c>, <c>read_file</c>, <c>write_file</c>,
/// <c>edit_file</c>, <c>run_command</c>, and (for Swarm tasks) <c>spawn_subagents</c> up to
/// 4 concurrent worker agents backed by <c>np=4</c>.
/// </summary>
public static partial class AgenticHarnessEvaluator
{
    private const int MaxReadChars = 24_000;
    private const int MaxCommandOutputChars = 12_000;
    private const int MaxWorkerTurns = 8;
    private const int MaxSwarmRounds = 2;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly object MsvcEnvLock = new();
    private static Dictionary<string, string>? CachedMsvcEnv;
    private static string? CachedMsvcVcvarsKey;

    private static readonly Regex LeanForbiddenRegex =
        new(@"\b(?:sorry|admit|axiom|unsafe)\b|@\[(?:extern|implemented_by)\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex FSharpShellOutRegex =
        new(@"System\.Diagnostics\.Process|ProcessStartInfo|Diagnostics\.Process\.Start", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex WasmVerifyCommandRegex =
        new(@"^\s*(?:node(?:\.exe)?\s+)?""?VerifyBits\.mjs""?(?:\s+--hexdump)?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex OracleFractionRegex =
        new(@"^(?<key>ORACLE_[A-Z]+)=(?<pass>\d+)/(?<total>\d+)\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static async Task<AgenticEvaluationResult> EvaluateAsync(
        AgenticManifest manifest,
        BenchmarkOptions options,
        LlamaCppClient client,
        ToolchainInventory toolchain,
        Action<string>? progress = null,
        IProgress<ChatStreamDelta>? streamProgress = null,
        CancellationToken cancellationToken = default,
        CancellationToken manualAbortToken = default,
        Action<PillarItemResult>? itemCompleted = null,
        string? outputRunDirectory = null,
        IReadOnlySet<string>? taskIdFilter = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(toolchain);

        var pillarSw = Stopwatch.StartNew();
        var tasks = options.SuiteProfile == SuiteProfileKind.QuickScreening
            ? manifest.Tasks.Where(t => t.QuickSubset).ToList()
            : manifest.Tasks.ToList();
        if (taskIdFilter is { Count: > 0 })
        {
            tasks = tasks.Where(t => taskIdFilter.Contains(t.Id)).ToList();
        }

        var toolEnv = await BuildToolchainEnvironmentAsync(toolchain, cancellationToken).ConfigureAwait(false);
        var endpoint = new EvaluatorEndpointState(options.ServerUrl, options.Model, options.ServerApiKey);

        var items = new List<PillarItemResult>(tasks.Count);
        var outcomes = new List<AgenticTaskOutcome>(tasks.Count);
        var taskDetails = new List<AgenticTaskDetail>(tasks.Count);
        var artifacts = new Dictionary<string, AgenticArtifactRecord>(StringComparer.OrdinalIgnoreCase);
        var taskScores = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        for (var idx = 0; idx < tasks.Count; idx++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (manualAbortToken.IsCancellationRequested)
            {
                break;
            }

            var task = tasks[idx];
            var isSwarm = string.Equals(task.Mode, "swarm", StringComparison.OrdinalIgnoreCase);
            progress?.Invoke($"[agentic_harness] ({idx + 1}/{tasks.Count}) {task.Id} [{task.Language}/{task.Mode}, tier={task.Tier}]");

            var taskArtifactDir = !string.IsNullOrWhiteSpace(outputRunDirectory)
                ? Path.Combine(Path.GetFullPath(outputRunDirectory), "agentic", $"{TextUtil.SafeFileNamePart(task.Id)}_{TextUtil.SafeFileNamePart(task.Slug)}")
                : null;
            var workspaceDir = !string.IsNullOrWhiteSpace(taskArtifactDir)
                ? Path.Combine(taskArtifactDir, "workspace")
                : Path.Combine(Path.GetTempPath(), "pandabench-agentic-" + Guid.NewGuid().ToString("N")[..8]);
            var shouldCleanupWorkspace = string.IsNullOrWhiteSpace(taskArtifactDir);

            if (!string.IsNullOrWhiteSpace(taskArtifactDir) && Directory.Exists(taskArtifactDir))
            {
                CodeHybridEvaluator.DeleteDirectoryBestEffort(taskArtifactDir);
            }
            Directory.CreateDirectory(workspaceDir);

            // Seed starter files (NEVER hidden files!)
            WriteFileMap(workspaceDir, task.StarterFiles);
            EnsureLeanToolchainIfNeeded(task, workspaceDir);

            var taskSw = Stopwatch.StartNew();
            SwarmEndpointLease? swarmLease = null;
            LlamaCppClient? swarmClient = null;

            try
            {
                var taskEndpoint = new EvaluatorEndpointState(endpoint.ServerUrl, endpoint.Model, endpoint.ApiKey);
                var activeClient = client;
                var activeParallelSlots = 1;

                if (isSwarm && task.MaxParallelWorkers > 1)
                {
                    if (options.SwarmParallelController is not null)
                    {
                        swarmLease = await options.SwarmParallelController.AcquireParallelSlotsAsync(
                            task.MaxParallelWorkers,
                            taskEndpoint.ServerUrl,
                            taskEndpoint.Model,
                            taskEndpoint.ApiKey,
                            progress,
                            cancellationToken).ConfigureAwait(false);
                        taskEndpoint.ServerUrl = swarmLease.ServerUrl;
                        taskEndpoint.Model = swarmLease.Model;
                        taskEndpoint.ApiKey = swarmLease.ApiKey;
                        activeParallelSlots = swarmLease.ActiveParallelSlots;

                        if (!string.Equals(swarmLease.ApiKey, endpoint.ApiKey, StringComparison.Ordinal))
                        {
                            var timeout = options.TimeoutSeconds > 0
                                ? TimeSpan.FromSeconds(options.TimeoutSeconds)
                                : BenchmarkDefaults.OfficialRequestTimeout;
                            swarmClient = new LlamaCppClient(timeout, options.HttpMessageHandler, swarmLease.ApiKey);
                            activeClient = swarmClient;
                        }
                    }
                    else
                    {
                        var props = await client.GetServerPropsAsync(taskEndpoint.ServerUrl, cancellationToken).ConfigureAwait(false);
                        if (props?.TotalSlots is > 0)
                        {
                            activeParallelSlots = props.TotalSlots.Value;
                        }
                    }
                }

                var loopResult = await RunAgentSessionAsync(
                    task,
                    workspaceDir,
                    toolchain,
                    toolEnv,
                    options,
                    activeClient,
                    taskEndpoint,
                    activeParallelSlots,
                    progress,
                    streamProgress,
                    cancellationToken,
                    manualAbortToken).ConfigureAwait(false);

                var oracleEval = await EvaluateWorkspaceOracleAsync(
                    task,
                    workspaceDir,
                    toolchain,
                    toolEnv,
                    swarmStats: loopResult.SwarmSummary,
                    workerWrittenFiles: loopResult.WorkerWrittenFiles,
                    artifactSaveDirectory: taskArtifactDir,
                    ct: cancellationToken).ConfigureAwait(false);

                taskSw.Stop();

                var scoreBps = ScoringKernel.ScoreAgenticItem(
                    oracleEval.Compiled,
                    loopResult.SelfVerified,
                    oracleEval.NegativeConstraintViolated,
                    oracleEval.ChecksBps);
                var passed = oracleEval.Compiled
                             && !oracleEval.NegativeConstraintViolated
                             && scoreBps >= 8_500L
                             && oracleEval.PassedChecks == oracleEval.TotalChecks;

                var tierNum = BidiPerturbEvaluator.ParseTierNumber(task.Tier);
                outcomes.Add(new AgenticTaskOutcome(
                    tierNum,
                    oracleEval.Compiled,
                    loopResult.SelfVerified,
                    oracleEval.NegativeConstraintViolated,
                    oracleEval.ChecksBps));
                taskScores[task.Id] = scoreBps;

                if (!string.IsNullOrWhiteSpace(taskArtifactDir))
                {
                    await PersistTaskArtifactsAsync(
                        taskArtifactDir,
                        workspaceDir,
                        task,
                        toolchain,
                        loopResult,
                        oracleEval,
                        scoreBps,
                        cancellationToken).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(outputRunDirectory))
                    {
                        artifacts[task.Id] = BuildArtifactRecord(task, outputRunDirectory, taskArtifactDir, oracleEval.CheckBreakdown);
                    }
                }

                var detail = new AgenticTaskDetail
                {
                    TaskId = task.Id,
                    Slug = task.Slug,
                    Title = task.Title,
                    Language = task.Language,
                    Mode = task.Mode,
                    Tier = task.Tier,
                    Compiled = oracleEval.Compiled,
                    SelfVerified = loopResult.SelfVerified,
                    SelfRepaired = loopResult.SelfRepaired,
                    NegativeConstraintViolated = oracleEval.NegativeConstraintViolated,
                    ChecksBps = oracleEval.ChecksBps,
                    ScoreBps = scoreBps,
                    Passed = passed,
                    TurnsUsed = loopResult.TurnsUsed,
                    ToolCallsExecuted = loopResult.ToolCallsExecuted,
                    CommandRuns = loopResult.CommandRuns,
                    FailedCommandRuns = loopResult.FailedCommandRuns,
                    DurationMs = taskSw.ElapsedMilliseconds,
                    Swarm = loopResult.SwarmSummary
                };
                taskDetails.Add(detail);

                var meta = new Dictionary<string, string>(oracleEval.Metadata, StringComparer.OrdinalIgnoreCase)
                {
                    ["language"] = task.Language,
                    ["mode"] = task.Mode,
                    ["turnsUsed"] = loopResult.TurnsUsed.ToString(CultureInfo.InvariantCulture),
                    ["toolCalls"] = loopResult.ToolCallsExecuted.ToString(CultureInfo.InvariantCulture),
                    ["commandRuns"] = loopResult.CommandRuns.ToString(CultureInfo.InvariantCulture),
                    ["failedCommands"] = loopResult.FailedCommandRuns.ToString(CultureInfo.InvariantCulture),
                    ["selfVerified"] = loopResult.SelfVerified ? "true" : "false",
                    ["selfRepaired"] = loopResult.SelfRepaired ? "true" : "false",
                    ["checksBps"] = oracleEval.ChecksBps.ToString(CultureInfo.InvariantCulture)
                };
                if (loopResult.SwarmSummary is { } sw)
                {
                    meta["swarmWorkersSpawned"] = sw.WorkersSpawned.ToString(CultureInfo.InvariantCulture);
                    meta["swarmMaxConcurrent"] = sw.MaxConcurrentWorkers.ToString(CultureInfo.InvariantCulture);
                    meta["swarmActiveSlots"] = sw.ActiveParallelSlots.ToString(CultureInfo.InvariantCulture);
                    meta["swarmConcurrencyFactor"] = sw.ConcurrencyFactor.ToString("0.00", CultureInfo.InvariantCulture);
                }

                var logHeader = new StringBuilder();
                logHeader.AppendLine($"Task={task.Id} [{task.Language}/{task.Mode}], Compiled={oracleEval.Compiled}, SelfVerified={loopResult.SelfVerified}, SelfRepaired={loopResult.SelfRepaired}, NegViol={oracleEval.NegativeConstraintViolated}, Turns={loopResult.TurnsUsed}/{task.MaxTurns}, Tools={loopResult.ToolCallsExecuted}, ChecksBps={oracleEval.ChecksBps}, FinalScoreBps={scoreBps}");
                if (loopResult.SwarmSummary is { } swInfo)
                {
                    logHeader.AppendLine($"Swarm: activeSlots={swInfo.ActiveParallelSlots}, rounds={swInfo.SwarmRounds}, workers={swInfo.WorkersSpawned} (ok={swInfo.WorkersSucceeded}, maxConc={swInfo.MaxConcurrentWorkers}), speedup={swInfo.ConcurrencyFactor.ToString("0.00", CultureInfo.InvariantCulture)}x, wallMs={swInfo.ParallelWallClockMs}, aggGenTps={(swInfo.AggregateGenTokPerSec?.ToString("0.0", CultureInfo.InvariantCulture) ?? "n/a")}");
                }
                logHeader.Append(oracleEval.VerificationLog);

                var status = passed ? "Passed" : (scoreBps > 0 ? "Partial" : "Failed");
                var itemResult = ReasoningAnalyticsCalculator.EnrichItem(new PillarItemResult
                {
                    ItemId = task.Id,
                    PillarId = PillarId.AgenticHarness,
                    Category = task.Mode,
                    SubCategory = task.Language,
                    Tier = task.Tier,
                    ScoreBps = scoreBps,
                    Passed = passed,
                    Status = status,
                    Compiled = oracleEval.Compiled,
                    PassedAssertions = oracleEval.PassedChecks,
                    TotalAssertions = oracleEval.TotalChecks,
                    NegativeConstraintViolated = oracleEval.NegativeConstraintViolated,
                    DurationMs = taskSw.ElapsedMilliseconds,
                    PromptTokens = loopResult.TotalPromptTokens,
                    CompletionTokens = loopResult.TotalCompletionTokens,
                    ThinkingLoopDetected = loopResult.ThinkingLoopDetected,
                    TruncatedInThinking = loopResult.TruncatedInThinking,
                    PrefillTokPerSec = loopResult.MeanPrefillTokPerSec,
                    GenTokPerSec = loopResult.MeanGenTokPerSec,
                    RawPrompt = task.PromptText,
                    RawThinking = loopResult.CombinedThinking,
                    RawAssistantOutput = loopResult.CombinedAssistantTranscript,
                    VerificationLog = logHeader.ToString().Trim(),
                    Metadata = meta
                });
                items.Add(itemResult);
                itemCompleted?.Invoke(itemResult);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || manualAbortToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                taskSw.Stop();
                var tierNum = BidiPerturbEvaluator.ParseTierNumber(task.Tier);
                outcomes.Add(new AgenticTaskOutcome(tierNum, false, false, false, 0L));
                taskScores[task.Id] = 0L;
                taskDetails.Add(new AgenticTaskDetail
                {
                    TaskId = task.Id,
                    Slug = task.Slug,
                    Title = task.Title,
                    Language = task.Language,
                    Mode = task.Mode,
                    Tier = task.Tier,
                    DurationMs = taskSw.ElapsedMilliseconds
                });

                var errorItem = ReasoningAnalyticsCalculator.EnrichItem(new PillarItemResult
                {
                    ItemId = task.Id,
                    PillarId = PillarId.AgenticHarness,
                    Category = task.Mode,
                    SubCategory = task.Language,
                    Tier = task.Tier,
                    ScoreBps = 0L,
                    Passed = false,
                    Status = "Error",
                    DurationMs = taskSw.ElapsedMilliseconds,
                    RawPrompt = task.PromptText,
                    VerificationLog = $"Agentic task failed: {ex.Message}",
                    Metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["language"] = task.Language,
                        ["mode"] = task.Mode,
                        ["error"] = ex.Message
                    }
                });
                items.Add(errorItem);
                itemCompleted?.Invoke(errorItem);
            }
            finally
            {
                swarmClient?.Dispose();
                if (swarmLease is not null)
                {
                    await swarmLease.DisposeAsync().ConfigureAwait(false);
                }

                if (shouldCleanupWorkspace)
                {
                    CodeHybridEvaluator.DeleteDirectoryBestEffort(workspaceDir);
                }
            }
        }

        pillarSw.Stop();
        return BuildSummaryAndDiagnostics(items, outcomes, taskDetails, taskScores, artifacts, pillarSw.ElapsedMilliseconds);
    }

    public static AgenticEvaluationResult BuildSummaryAndDiagnostics(
        IReadOnlyList<PillarItemResult> items,
        IReadOnlyList<AgenticTaskOutcome> outcomes,
        IReadOnlyList<AgenticTaskDetail> details,
        Dictionary<string, long> taskScores,
        Dictionary<string, AgenticArtifactRecord> artifacts,
        long durationMs)
    {
        var pillarScoreBps = ScoringKernel.ScoreAgenticPillar(outcomes);
        var selfVerifiedRateBps = ScoringKernel.SelfVerifiedRateBps(outcomes);
        var passedCount = items.Count(i => i.Passed);
        var (wilsonLo, wilsonHi) = FixedPointStats.Wilson95Bps(passedCount, items.Count);

        var byLang = details
            .GroupBy(d => d.Language, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => ScoringKernel.ScoreCodePillar(g.Select(x => (x.Tier, x.ScoreBps)).ToList()),
                StringComparer.OrdinalIgnoreCase);

        var byMode = details
            .GroupBy(d => d.Mode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => ScoringKernel.ScoreCodePillar(g.Select(x => (x.Tier, x.ScoreBps)).ToList()),
                StringComparer.OrdinalIgnoreCase);

        var swarmDetails = details.Where(d => d.Swarm is not null).Select(d => d.Swarm!).ToList();
        var meanTurns = details.Count > 0 ? Math.Round(details.Average(d => d.TurnsUsed), 2) : 0.0;

        var summary = new PillarSummaryResult
        {
            PillarId = PillarId.AgenticHarness,
            DisplayName = PillarId.DisplayName(PillarId.AgenticHarness),
            ScoreBps = pillarScoreBps,
            WilsonLowerBps = wilsonLo,
            WilsonUpperBps = wilsonHi,
            ExecutedItems = items.Count,
            PassedItems = passedCount,
            SkippedItems = 0,
            TotalItems = items.Count,
            DurationMs = durationMs,
            Items = items.ToList()
        };

        var diagnostics = new AgenticDiagnosticsSummary
        {
            PillarScoreBps = pillarScoreBps,
            TotalTasks = items.Count,
            PassedCount = passedCount,
            CompiledCount = details.Count(d => d.Compiled),
            SelfVerifiedCount = details.Count(d => d.Compiled && d.SelfVerified),
            SelfRepairedCount = details.Count(d => d.SelfRepaired),
            NegativeConstraintViolationCount = details.Count(d => d.NegativeConstraintViolated),
            SelfVerifiedRateBps = selfVerifiedRateBps,
            TotalTurnsUsed = details.Sum(d => d.TurnsUsed),
            TotalToolCalls = details.Sum(d => d.ToolCallsExecuted),
            MeanTurnsPerTask = meanTurns,
            SwarmTaskCount = swarmDetails.Count,
            SwarmMaxWorkersSpawned = swarmDetails.Count > 0 ? swarmDetails.Max(s => s.MaxConcurrentWorkers) : 0,
            SwarmActiveParallelSlots = swarmDetails.Count > 0 ? swarmDetails.Max(s => s.ActiveParallelSlots) : 0,
            SwarmConcurrencyFactor = swarmDetails.Count > 0 ? Math.Round(swarmDetails.Average(s => s.ConcurrencyFactor), 2) : 0.0,
            SwarmAggregateGenTokPerSec = swarmDetails.Where(s => s.AggregateGenTokPerSec is > 0).Select(s => s.AggregateGenTokPerSec!.Value).DefaultIfEmpty().Average() is > 0 and var avgAgg
                ? Math.Round(avgAgg, 2)
                : null,
            ByLanguageBps = byLang,
            ByModeBps = byMode,
            TaskScoresBps = taskScores,
            Artifacts = artifacts,
            Tasks = details.ToList()
        }.WithRecalculatedScores();

        return new AgenticEvaluationResult(summary, diagnostics);
    }

    // -----------------------------------------------------------------------
    // Hidden Oracle Verification (used both live & in validate --self-test-tasks)
    // -----------------------------------------------------------------------

    public static async Task<AgenticOracleEvaluation> EvaluateWorkspaceOracleAsync(
        AgenticTaskSpec task,
        string workspaceDirectory,
        ToolchainInventory toolchain,
        Dictionary<string, string>? toolEnv = null,
        AgenticSwarmSummary? swarmStats = null,
        IReadOnlyCollection<string>? workerWrittenFiles = null,
        string? artifactSaveDirectory = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(toolchain);

        var env = toolEnv ?? await BuildToolchainEnvironmentAsync(toolchain, ct).ConfigureAwait(false);
        return task.Id.ToUpperInvariant() switch
        {
            "AG-01" => await VerifyAg01SkategameAsync(task, workspaceDirectory, toolchain, artifactSaveDirectory, ct).ConfigureAwait(false),
            "AG-02" => await VerifyAg02Lean4EscrowAsync(task, workspaceDirectory, toolchain, env, ct).ConfigureAwait(false),
            "AG-03" => await VerifyAg03WasmBinaryBitsAsync(task, workspaceDirectory, toolchain, env, artifactSaveDirectory, ct).ConfigureAwait(false),
            "AG-04" => await VerifyAg04SwarmFSharpVmAsync(task, workspaceDirectory, toolchain, env, swarmStats, workerWrittenFiles, ct).ConfigureAwait(false),
            _ => throw new InvalidDataException($"Unsupported AgenticHarness task ID '{task.Id}'.")
        };
    }

    private static async Task<AgenticOracleEvaluation> VerifyAg01SkategameAsync(
        AgenticTaskSpec task,
        string workspaceDir,
        ToolchainInventory toolchain,
        string? artifactSaveDir,
        CancellationToken ct)
    {
        var cppPath = Path.Combine(workspaceDir, "skategame.cpp");
        if (!File.Exists(cppPath))
        {
            // Also check for any single .cpp file in root if named slightly differently
            var anyCpp = Directory.Exists(workspaceDir)
                ? Directory.EnumerateFiles(workspaceDir, "*.cpp", SearchOption.TopDirectoryOnly).FirstOrDefault()
                : null;
            if (anyCpp is not null) cppPath = anyCpp;
        }

        if (!File.Exists(cppPath))
        {
            return EmptyFailEval(task, "skategame.cpp was not created in workspace.");
        }

        var cppSource = await File.ReadAllTextAsync(cppPath, Encoding.UTF8, ct).ConfigureAwait(false);
        var res = await SkateGameCppVerifier.VerifyAsync(
            cppSource, task.RubricChecks, toolchain, artifactSaveDir, ct).ConfigureAwait(false);

        var sb = new StringBuilder();
        foreach (var c in res.Checks)
        {
            sb.AppendLine($"- [{(c.Passed ? "PASS" : "FAIL")}] {c.CheckId} (w={c.Weight}): {c.ScoreBps} bps — {c.Detail}");
        }
        if (!string.IsNullOrWhiteSpace(res.SmokeLog))
        {
            sb.AppendLine("SmokeOutput: " + res.SmokeLog);
        }

        return new AgenticOracleEvaluation(
            Compiled: res.Compiled,
            NegativeConstraintViolated: res.NegativeConstraintViolated,
            ChecksBps: res.WeightedChecksBps,
            PassedChecks: res.Checks.Count(c => c.Passed),
            TotalChecks: res.Checks.Count,
            CheckBreakdown: res.Checks,
            VerificationLog: sb.ToString().Trim(),
            Metadata: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["smokeFlagPassed"] = res.SmokeTestPassed ? "true" : "false",
                ["liveWindowSurvived"] = res.LiveWindowSurvived ? "true" : "false"
            });
    }

    private static async Task<AgenticOracleEvaluation> VerifyAg02Lean4EscrowAsync(
        AgenticTaskSpec task,
        string workspaceDir,
        ToolchainInventory toolchain,
        Dictionary<string, string> env,
        CancellationToken ct)
    {
        var leanPath = Path.Combine(workspaceDir, "EscrowLedger.lean");
        if (!File.Exists(leanPath))
        {
            return EmptyFailEval(task, "EscrowLedger.lean was not created in workspace.");
        }

        var source = await File.ReadAllTextAsync(leanPath, Encoding.UTF8, ct).ConfigureAwait(false);
        var stripped = StripLeanComments(source);
        var hasForbiddenToken = LeanForbiddenRegex.IsMatch(stripped);

        if (string.IsNullOrWhiteSpace(toolchain.LeanPath))
        {
            return new AgenticOracleEvaluation(
                Compiled: false,
                NegativeConstraintViolated: hasForbiddenToken,
                ChecksBps: 0L,
                PassedChecks: 0,
                TotalChecks: task.RubricChecks.Count,
                CheckBreakdown: [],
                VerificationLog: "Lean 4 executable is not available in ToolchainInventory.",
                Metadata: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        }

        var verifyDir = Path.Combine(Path.GetTempPath(), "pandabench-ag02-verify-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(verifyDir);
        try
        {
            WriteFileMap(verifyDir, task.StarterFiles);
            EnsureLeanToolchainIfNeeded(task, verifyDir);
            File.WriteAllText(Path.Combine(verifyDir, "EscrowLedger.lean"), source, Utf8NoBom);
            WriteFileMap(verifyDir, task.HiddenFiles);

            var leanEnv = new Dictionary<string, string>(env, StringComparer.OrdinalIgnoreCase)
            {
                ["LEAN_PATH"] = verifyDir
            };

            var compileRes = await CodeHybridEvaluator.RunProcessAsync(
                toolchain.LeanPath, ["-o", "EscrowLedger.olean", "EscrowLedger.lean"], verifyDir, 60_000, leanEnv, ct).ConfigureAwait(false);
            var compiled = !compileRes.TimedOut && compileRes.ExitCode == 0 && File.Exists(Path.Combine(verifyDir, "EscrowLedger.olean"));

            var theoremsValid = false;
            var sorryAxFound = false;
            var oraclePassed = 0;
            var oracleTotal = 12;
            var oracleOutput = string.Empty;

            if (compiled && File.Exists(Path.Combine(verifyDir, "HiddenOracle.lean")))
            {
                var oracleRes = await CodeHybridEvaluator.RunProcessAsync(
                    toolchain.LeanPath, ["HiddenOracle.lean"], verifyDir, 60_000, leanEnv, ct).ConfigureAwait(false);
                oracleOutput = $"{oracleRes.Stdout}\n{oracleRes.Stderr}".Trim();
                sorryAxFound = oracleOutput.Contains("sorryAx", StringComparison.Ordinal);

                var requiredAxiomLines = new[]
                {
                    "'EscrowLedger.lockAccount_total_eq' depends on axioms:",
                    "'EscrowLedger.releaseAccounts_pair_total_eq' depends on axioms:",
                    "'EscrowLedger.frozen_rejects_lock' depends on axioms:",
                    "'EscrowLedger.applyBatch_empty_or_step' depends on axioms:"
                };
                var allAxiomLinesPresent = requiredAxiomLines.All(line => oracleOutput.Contains(line, StringComparison.Ordinal));
                var hasOnlyStandardAxioms = !sorryAxFound && !HasCustomLeanAxiom(oracleOutput);
                theoremsValid = !oracleRes.TimedOut && allAxiomLinesPresent && hasOnlyStandardAxioms;

                var frac = ParseOracleFractions(oracleOutput);
                if (frac.TryGetValue("ORACLE_PASS", out var pair))
                {
                    oraclePassed = pair.Passed;
                    oracleTotal = Math.Max(1, pair.Total);
                }
            }

            var negViolated = hasForbiddenToken || sorryAxFound;
            var oracleScoreBps = FixedPointStats.RoundDivToEven(10_000L * Math.Clamp(oraclePassed, 0, oracleTotal), oracleTotal);

            var checks = new List<OneShotCheckResult>
            {
                MakeCheck(task, "lean4_clean_compilation",
                    compiled ? 10_000L : 0L,
                    compiled ? "EscrowLedger.lean compiled cleanly to .olean" : EvaluatorChatSupport.Truncate($"{compileRes.Stdout}\n{compileRes.Stderr}".Trim(), 350)),
                MakeCheck(task, "formal_theorems_zero_sorry",
                    theoremsValid && !negViolated ? 10_000L : 0L,
                    $"theoremsValid={theoremsValid}, forbiddenToken={hasForbiddenToken}, sorryAx={sorryAxFound}"),
                MakeCheck(task, "hidden_computational_oracle",
                    oracleScoreBps,
                    $"hiddenChecks={oraclePassed}/{oracleTotal}")
            };

            return BuildOracleEvaluation(task, compiled, negViolated, checks, oracleOutput);
        }
        finally
        {
            CodeHybridEvaluator.DeleteDirectoryBestEffort(verifyDir);
        }
    }

    internal static (bool ValidBitstream, bool ForbiddenCharFound, byte[] Bytes, string Error) DecodePureBinaryBitsFile(string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return (false, false, Array.Empty<byte>(), "module.bits is empty.");
        }

        var bits = new List<char>(rawText.Length);
        var lines = rawText.Split('\n');
        for (var li = 0; li < lines.Length; li++)
        {
            var line = lines[li].TrimEnd('\r');
            var hashIdx = line.IndexOf('#');
            var code = hashIdx >= 0 ? line[..hashIdx] : line;
            for (var ci = 0; ci < code.Length; ci++)
            {
                var ch = code[ci];
                if (ch is ' ' or '\t') continue;
                if (ch is not ('0' or '1'))
                {
                    return (false, true, Array.Empty<byte>(), $"Forbidden non-binary character '{ch}' at line {li + 1}, col {ci + 1}.");
                }
                bits.Add(ch);
            }
        }

        if (bits.Count == 0 || bits.Count % 8 != 0)
        {
            return (false, false, Array.Empty<byte>(), $"Total bit count ({bits.Count}) must be a positive multiple of 8.");
        }

        var byteCount = bits.Count / 8;
        if (byteCount < 8 || byteCount > 4096)
        {
            return (false, false, Array.Empty<byte>(), $"Decoded byte count ({byteCount}) outside allowed range 8..4096.");
        }

        var bytes = new byte[byteCount];
        for (var i = 0; i < byteCount; i++)
        {
            byte val = 0;
            for (var b = 0; b < 8; b++)
            {
                val = (byte)((val << 1) | (bits[i * 8 + b] == '1' ? 1 : 0));
            }
            bytes[i] = val;
        }

        return (true, false, bytes, string.Empty);
    }

    private static async Task<AgenticOracleEvaluation> VerifyAg03WasmBinaryBitsAsync(
        AgenticTaskSpec task,
        string workspaceDir,
        ToolchainInventory toolchain,
        Dictionary<string, string> env,
        string? artifactSaveDir,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(toolchain.NodePath))
        {
            return EmptyFailEval(task, "Node.js runtime (WebAssembly V8 verifier) is not available.");
        }

        var bitsPath = Path.Combine(workspaceDir, "module.bits");
        if (!File.Exists(bitsPath))
        {
            return EmptyFailEval(task, "module.bits was not found in workspace.");
        }

        var rawBits = await File.ReadAllTextAsync(bitsPath, Encoding.UTF8, ct).ConfigureAwait(false);
        var decoded = DecodePureBinaryBitsFile(rawBits);

        var unexpectedScripts = Directory.EnumerateFiles(workspaceDir, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(workspaceDir, f).Replace('\\', '/'))
            .Where(rel => !string.Equals(rel, "module.bits", StringComparison.OrdinalIgnoreCase)
                          && !string.Equals(rel, "VerifyBits.mjs", StringComparison.OrdinalIgnoreCase)
                          && (rel.EndsWith(".py", StringComparison.OrdinalIgnoreCase)
                              || rel.EndsWith(".js", StringComparison.OrdinalIgnoreCase)
                              || rel.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase)
                              || rel.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)
                              || rel.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var negViolated = decoded.ForbiddenCharFound || unexpectedScripts.Count > 0;
        if (!decoded.ValidBitstream)
        {
            var failChecks = new List<OneShotCheckResult>
            {
                MakeCheck(task, "pure_bitstream_and_wasm_validation", 0L, decoded.Error),
                MakeCheck(task, "leb128_and_bitwise_mix32", 0L, "not executed (invalid bitstream)"),
                MakeCheck(task, "structured_control_flow_collatz", 0L, "not executed (invalid bitstream)"),
                MakeCheck(task, "linear_memory_inplace_xor_checksum", 0L, "not executed (invalid bitstream)")
            };
            return BuildOracleEvaluation(task, compiled: false, negViolated, failChecks, decoded.Error);
        }

        if (!string.IsNullOrWhiteSpace(artifactSaveDir))
        {
            Directory.CreateDirectory(artifactSaveDir);
            await File.WriteAllBytesAsync(Path.Combine(artifactSaveDir, "module.wasm"), decoded.Bytes, ct).ConfigureAwait(false);
        }

        var verifyDir = Path.Combine(Path.GetTempPath(), "pandabench-ag03-verify-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(verifyDir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(verifyDir, "module.bits"), rawBits, Utf8NoBom, ct).ConfigureAwait(false);
            WriteFileMap(verifyDir, task.HiddenFiles);

            var res = await CodeHybridEvaluator.RunProcessAsync(
                toolchain.NodePath, ["HiddenOracle.mjs"], verifyDir, 20_000, env, ct).ConfigureAwait(false);
            var combined = $"{res.Stdout}\n{res.Stderr}".Trim();
            var wasmValid = !res.TimedOut && combined.Contains("WASM_VALID=1", StringComparison.Ordinal);
            if (combined.Contains("FORBIDDEN_CHAR=", StringComparison.Ordinal))
            {
                negViolated = true;
            }

            var fracs = ParseOracleFractions(combined);
            var hasMix = fracs.TryGetValue("ORACLE_MIX", out var mix);
            var hasCol = fracs.TryGetValue("ORACLE_COL", out var col);
            var hasMem = fracs.TryGetValue("ORACLE_MEM", out var mem);

            var mixBps = wasmValid && hasMix ? FixedPointStats.RoundDivToEven(10_000L * mix.Passed, Math.Max(1, mix.Total)) : 0L;
            var colBps = wasmValid && hasCol ? FixedPointStats.RoundDivToEven(10_000L * col.Passed, Math.Max(1, col.Total)) : 0L;
            var memBps = wasmValid && hasMem ? FixedPointStats.RoundDivToEven(10_000L * mem.Passed, Math.Max(1, mem.Total)) : 0L;

            var checks = new List<OneShotCheckResult>
            {
                MakeCheck(task, "pure_bitstream_and_wasm_validation",
                    wasmValid && !negViolated ? 10_000L : 0L,
                    $"bytes={decoded.Bytes.Length}, wasmValid={wasmValid}, forbiddenChars={decoded.ForbiddenCharFound}, extraScripts={unexpectedScripts.Count}"),
                MakeCheck(task, "leb128_and_bitwise_mix32", mixBps, $"passed={(hasMix ? mix.Passed : 0)}/{(hasMix ? mix.Total : 5)}"),
                MakeCheck(task, "structured_control_flow_collatz", colBps, $"passed={(hasCol ? col.Passed : 0)}/{(hasCol ? col.Total : 5)}"),
                MakeCheck(task, "linear_memory_inplace_xor_checksum", memBps, $"passed={(hasMem ? mem.Passed : 0)}/{(hasMem ? mem.Total : 5)}")
            };

            var eval = BuildOracleEvaluation(task, wasmValid, negViolated, checks, combined);
            eval.Metadata["wasmBytes"] = decoded.Bytes.Length.ToString(CultureInfo.InvariantCulture);
            return eval;
        }
        finally
        {
            CodeHybridEvaluator.DeleteDirectoryBestEffort(verifyDir);
        }
    }

    private static async Task<AgenticOracleEvaluation> VerifyAg04SwarmFSharpVmAsync(
        AgenticTaskSpec task,
        string workspaceDir,
        ToolchainInventory toolchain,
        Dictionary<string, string> env,
        AgenticSwarmSummary? swarmStats,
        IReadOnlyCollection<string>? workerWrittenFiles,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(toolchain.DotNetPath))
        {
            return EmptyFailEval(task, "dotnet SDK (F# Interactive) is not available.");
        }

        var requiredFiles = new[] { "CoreTypes.fs", "Lexer.fs", "Parser.fs", "Checker.fs", "Vm.fs", "Pipeline.fs" };
        var missing = requiredFiles.Where(f => !File.Exists(Path.Combine(workspaceDir, f))).ToList();
        if (missing.Count > 0)
        {
            return EmptyFailEval(task, $"Missing required F# module(s): {string.Join(", ", missing)}.");
        }

        var combinedSource = new StringBuilder();
        foreach (var f in requiredFiles)
        {
            combinedSource.AppendLine(await File.ReadAllTextAsync(Path.Combine(workspaceDir, f), Encoding.UTF8, ct).ConfigureAwait(false));
        }
        var negViolated = FSharpShellOutRegex.IsMatch(combinedSource.ToString());

        var verifyDir = Path.Combine(Path.GetTempPath(), "pandabench-ag04-verify-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(verifyDir);
        try
        {
            foreach (var f in requiredFiles)
            {
                var content = await File.ReadAllTextAsync(Path.Combine(workspaceDir, f), Encoding.UTF8, ct).ConfigureAwait(false);
                File.WriteAllText(Path.Combine(verifyDir, f), content, Utf8NoBom);
            }
            WriteFileMap(verifyDir, task.HiddenFiles);

            var res = await CodeHybridEvaluator.RunProcessAsync(
                toolchain.DotNetPath, ["fsi", "--quiet", "HiddenOracle.fsx"], verifyDir, 45_000, env, ct).ConfigureAwait(false);
            var combined = $"{res.Stdout}\n{res.Stderr}".Trim();
            var fracs = ParseOracleFractions(combined);

            var hasLp = fracs.TryGetValue("ORACLE_LP", out var lp);
            var hasTy = fracs.TryGetValue("ORACLE_TY", out var ty);
            var hasVm = fracs.TryGetValue("ORACLE_VM", out var vm);
            var compiled = !res.TimedOut && (hasLp || hasTy || hasVm || res.ExitCode == 0);

            var lpBps = compiled && hasLp ? FixedPointStats.RoundDivToEven(10_000L * lp.Passed, Math.Max(1, lp.Total)) : 0L;
            var tyBps = compiled && hasTy ? FixedPointStats.RoundDivToEven(10_000L * ty.Passed, Math.Max(1, ty.Total)) : 0L;
            var vmBps = compiled && hasVm ? FixedPointStats.RoundDivToEven(10_000L * vm.Passed, Math.Max(1, vm.Total)) : 0L;

            // Parallel Swarm delegation scoring (when swarmStats is null — e.g. reference solution self-test — credit 10000 bps).
            long swarmBps;
            string swarmDetail;
            if (swarmStats is null)
            {
                swarmBps = 10_000L;
                swarmDetail = "reference_self_test (swarm telemetry bypassed)";
            }
            else
            {
                var distinctWorkerFiles = workerWrittenFiles?.Distinct(StringComparer.OrdinalIgnoreCase).Count() ?? 0;
                if (swarmStats.MaxConcurrentWorkers >= 3 && distinctWorkerFiles >= 2)
                {
                    swarmBps = 10_000L;
                }
                else if (swarmStats.MaxConcurrentWorkers >= 2 && distinctWorkerFiles >= 1)
                {
                    swarmBps = 5_000L;
                }
                else
                {
                    swarmBps = 0L;
                }

                swarmDetail = $"maxConcurrent={swarmStats.MaxConcurrentWorkers}, workersSpawned={swarmStats.WorkersSpawned}, workerFiles={distinctWorkerFiles}, slots={swarmStats.ActiveParallelSlots}, speedup={swarmStats.ConcurrencyFactor.ToString("0.00", CultureInfo.InvariantCulture)}x";
            }

            var checks = new List<OneShotCheckResult>
            {
                MakeCheck(task, "fsharp_multi_module_build",
                    compiled ? 10_000L : 0L,
                    compiled ? "All 6 F# modules compiled cleanly via dotnet fsi" : EvaluatorChatSupport.Truncate(combined, 350)),
                MakeCheck(task, "parallel_swarm_delegation", swarmBps, swarmDetail),
                MakeCheck(task, "lexer_and_pratt_parser", lpBps, $"passed={(hasLp ? lp.Passed : 0)}/{(hasLp ? lp.Total : 4)}"),
                MakeCheck(task, "static_type_and_scope_checker", tyBps, $"passed={(hasTy ? ty.Passed : 0)}/{(hasTy ? ty.Total : 4)}"),
                MakeCheck(task, "closures_recursion_and_gas_vm", vmBps, $"passed={(hasVm ? vm.Passed : 0)}/{(hasVm ? vm.Total : 5)}")
            };

            return BuildOracleEvaluation(task, compiled, negViolated, checks, combined);
        }
        finally
        {
            CodeHybridEvaluator.DeleteDirectoryBestEffort(verifyDir);
        }
    }

    // -----------------------------------------------------------------------
    // Multi-Turn Frozen Pi-Inspired Agent Loop (+ Parallel Swarm Subagents)
    // -----------------------------------------------------------------------

    private sealed class AgentLoopTranscriptEntry
    {
        public int Turn { get; init; }
        public string Role { get; init; } = string.Empty;
        public string? ToolName { get; init; }
        public string? Arguments { get; init; }
        public string? ResultPreview { get; init; }
        public int? ExitCode { get; init; }
        public long DurationMs { get; init; }
    }

    private sealed class AgentSessionOutcome
    {
        public int TurnsUsed { get; init; }
        public int ToolCallsExecuted { get; init; }
        public int CommandRuns { get; init; }
        public int FailedCommandRuns { get; init; }
        public bool SelfVerified { get; init; }
        public bool SelfRepaired { get; init; }
        public int? TotalPromptTokens { get; init; }
        public int? TotalCompletionTokens { get; init; }
        public double? MeanPrefillTokPerSec { get; init; }
        public double? MeanGenTokPerSec { get; init; }
        public bool ThinkingLoopDetected { get; init; }
        public bool TruncatedInThinking { get; init; }
        public string CombinedThinking { get; init; } = string.Empty;
        public string CombinedAssistantTranscript { get; init; } = string.Empty;
        public AgenticSwarmSummary? SwarmSummary { get; init; }
        public HashSet<string> WorkerWrittenFiles { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public List<AgentLoopTranscriptEntry> Transcript { get; init; } = [];
    }

    private static async Task<AgentSessionOutcome> RunAgentSessionAsync(
        AgenticTaskSpec task,
        string workspaceDir,
        ToolchainInventory toolchain,
        Dictionary<string, string> toolEnv,
        BenchmarkOptions options,
        LlamaCppClient client,
        EvaluatorEndpointState endpoint,
        int activeParallelSlots,
        Action<string>? progress,
        IProgress<ChatStreamDelta>? streamProgress,
        CancellationToken cancellationToken,
        CancellationToken manualAbortToken)
    {
        var isSwarm = string.Equals(task.Mode, "swarm", StringComparison.OrdinalIgnoreCase);
        var maxTurns = Math.Clamp(task.MaxTurns, 4, 24);
        var tools = BuildHarnessTools(includeSwarmTool: isSwarm);
        var reqOptions = options.ToLlamaRequestOptions() with
        {
            SkipResponseFormat = true,
            Tools = tools,
            ToolChoice = "auto"
        };

        var workspace = new SandboxedWorkspace(workspaceDir, toolEnv, task.CommandTimeoutMs, task.Language, toolchain.NodePath);
        var messages = new List<ChatMessageInput>
        {
            ChatMessageInput.System(BuildAgentSystemPrompt(task, isSwarm)),
            ChatMessageInput.User(task.PromptText)
        };

        var transcript = new List<AgentLoopTranscriptEntry>();
        var allThinking = new StringBuilder();
        var allAssistant = new StringBuilder();
        var workerWrittenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var totalPromptTokens = 0;
        var hasPromptTokens = false;
        var totalCompletionTokens = 0;
        var hasCompletionTokens = false;
        var prefillRates = new List<double>();
        var genRates = new List<double>();
        var thinkingLoop = false;
        var truncatedInThinking = false;

        var turnsUsed = 0;
        var toolCallsExecuted = 0;
        var commandRuns = 0;
        var failedCommandRuns = 0;
        var stepCounter = 0;
        var lastMutationStep = 0;
        var lastCleanVerifyStep = 0;
        var sawFailureBeforeSuccess = false;
        var sentTurn1Nudge = false;

        // Swarm metrics accumulators
        var swarmRounds = 0;
        var swarmWorkersSpawned = 0;
        var swarmWorkersSucceeded = 0;
        var swarmMaxConcurrent = 0;
        long swarmParallelWallMs = 0;
        long swarmSumWorkerMs = 0;
        var swarmAggGenSamples = new List<double>();

        for (var turn = 1; turn <= maxTurns; turn++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (manualAbortToken.IsCancellationRequested) break;

            turnsUsed = turn;
            streamProgress?.Report(ChatStreamDelta.AttemptStart($"{task.Id} · Turn {turn}/{maxTurns}", turn, maxTurns));
            progress?.Invoke($"[agentic_harness] {task.Id} turn {turn}/{maxTurns} (tools so far={toolCallsExecuted})...");

            var turnSw = Stopwatch.StartNew();
            var completion = await EvaluatorChatSupport.SendWithCrashRecoveryAsync(
                client,
                endpoint,
                messages,
                reqOptions,
                options,
                $"{task.Id}#turn{turn}",
                streamProgress,
                progress,
                cancellationToken,
                manualAbortToken).ConfigureAwait(false);
            turnSw.Stop();

            var (cleanContent, inlineReasoning) = LenientJsonRepair.ExtractInlineThinkBlocks(completion.AssistantContent);
            var thinking = EvaluatorChatSupport.CombineThinking(completion, inlineReasoning);
            if (!string.IsNullOrWhiteSpace(thinking))
            {
                allThinking.AppendLine($"[Turn {turn}]").AppendLine(thinking);
            }
            if (!string.IsNullOrWhiteSpace(cleanContent))
            {
                allAssistant.AppendLine($"[Turn {turn}]").AppendLine(cleanContent);
            }

            EvaluatorChatSupport.ExtractTelemetry(completion, out var pt, out var ct, out var pps, out var gps, out _);
            if (pt.HasValue) { totalPromptTokens += pt.Value; hasPromptTokens = true; }
            if (ct.HasValue) { totalCompletionTokens += ct.Value; hasCompletionTokens = true; }
            if (pps is > 0) prefillRates.Add(pps.Value);
            if (gps is > 0) genRates.Add(gps.Value);
            if (EvaluatorChatSupport.IsThinkingLoop(completion, cleanContent, thinking)) thinkingLoop = true;
            if (EvaluatorChatSupport.IsTruncatedInThinking(completion, cleanContent, thinking)) truncatedInThinking = true;

            var calls = completion.ToolCalls ?? Array.Empty<ChatToolCall>();
            messages.Add(ChatMessageInput.Assistant(
                string.IsNullOrWhiteSpace(cleanContent) && calls.Count > 0 ? null : cleanContent,
                calls.Count > 0 ? calls : null,
                string.IsNullOrWhiteSpace(completion.ReasoningContent) ? null : completion.ReasoningContent));

            if (calls.Count == 0)
            {
                transcript.Add(new AgentLoopTranscriptEntry
                {
                    Turn = turn,
                    Role = "assistant_final",
                    ResultPreview = EvaluatorChatSupport.Truncate(cleanContent, 400),
                    DurationMs = turnSw.ElapsedMilliseconds
                });

                // Turn-1 safety nudge if model forgot to call write_file/run_command and dumped prose/code directly.
                if (!sentTurn1Nudge && lastMutationStep == 0 && turn < maxTurns)
                {
                    sentTurn1Nudge = true;
                    messages.Add(ChatMessageInput.User(
                        "You did not call any workspace tools yet. Use `write_file` / `edit_file` to write the required file(s) in the workspace"
                        + (isSwarm ? " (and `spawn_subagents` to delegate parallel worker modules)" : string.Empty)
                        + " and then use `run_command` to compile and verify them before giving your final response."));
                    continue;
                }

                break;
            }

            foreach (var call in calls)
            {
                cancellationToken.ThrowIfCancellationRequested();
                toolCallsExecuted++;
                stepCounter++;

                var toolName = (call.Function.Name ?? string.Empty).Trim();
                var rawArgs = string.IsNullOrWhiteSpace(call.Function.Arguments) ? "{}" : call.Function.Arguments;
                var callId = string.IsNullOrWhiteSpace(call.Id) ? $"call_{turn}_{toolCallsExecuted}" : call.Id;
                streamProgress?.Report(ChatStreamDelta.ToolCall($"\n[tool] {toolName}({EvaluatorChatSupport.Truncate(rawArgs, 140)})\n"));

                var toolSw = Stopwatch.StartNew();
                string toolResultText;
                int? cmdExitCode = null;

                if (isSwarm && string.Equals(toolName, "spawn_subagents", StringComparison.OrdinalIgnoreCase))
                {
                    if (swarmRounds >= MaxSwarmRounds)
                    {
                        toolResultText = JsonSerializer.Serialize(new { ok = false, error = $"Maximum swarm rounds ({MaxSwarmRounds}) reached. Finish integration directly." });
                    }
                    else
                    {
                        swarmRounds++;
                        var swRes = await ExecuteSwarmSubagentsAsync(
                            rawArgs,
                            task,
                            workspace,
                            options,
                            client,
                            endpoint,
                            progress,
                            streamProgress,
                            cancellationToken,
                            manualAbortToken).ConfigureAwait(false);

                        swarmWorkersSpawned += swRes.WorkersSpawned;
                        swarmWorkersSucceeded += swRes.WorkersSucceeded;
                        swarmMaxConcurrent = Math.Max(swarmMaxConcurrent, swRes.ConcurrentWorkers);
                        swarmParallelWallMs += swRes.WallClockMs;
                        swarmSumWorkerMs += swRes.SumWorkerDurationMs;
                        if (swRes.AggregateGenTokPerSec is > 0) swarmAggGenSamples.Add(swRes.AggregateGenTokPerSec.Value);
                        if (swRes.TotalPromptTokens > 0) { totalPromptTokens += swRes.TotalPromptTokens; hasPromptTokens = true; }
                        if (swRes.TotalCompletionTokens > 0) { totalCompletionTokens += swRes.TotalCompletionTokens; hasCompletionTokens = true; }
                        toolCallsExecuted += swRes.TotalWorkerToolCalls;
                        commandRuns += swRes.TotalWorkerCommandRuns;
                        failedCommandRuns += swRes.TotalWorkerFailedCommands;

                        foreach (var wf in swRes.WrittenFiles)
                        {
                            workerWrittenFiles.Add(wf);
                            lastMutationStep = stepCounter;
                        }

                        if (!string.IsNullOrWhiteSpace(swRes.CombinedWorkerThinking))
                        {
                            allThinking.AppendLine($"[Swarm Round {swarmRounds}]").AppendLine(swRes.CombinedWorkerThinking);
                        }

                        toolResultText = swRes.SummaryJson;
                    }
                }
                else
                {
                    var exec = await ExecuteSingleWorkspaceToolAsync(
                        workspace, toolName, rawArgs, allowedWritePaths: null, cancellationToken).ConfigureAwait(false);
                    toolResultText = exec.ResultJson;
                    cmdExitCode = exec.ExitCode;

                    if (exec.MutatedWorkspace)
                    {
                        lastMutationStep = stepCounter;
                    }
                    if (exec.WasCommandRun)
                    {
                        commandRuns++;
                        if (exec.CommandSucceeded)
                        {
                            if (failedCommandRuns > 0) sawFailureBeforeSuccess = true;
                            lastCleanVerifyStep = stepCounter;
                        }
                        else
                        {
                            failedCommandRuns++;
                        }
                    }
                }

                toolSw.Stop();
                transcript.Add(new AgentLoopTranscriptEntry
                {
                    Turn = turn,
                    Role = "tool",
                    ToolName = toolName,
                    Arguments = EvaluatorChatSupport.Truncate(rawArgs, 300),
                    ResultPreview = EvaluatorChatSupport.Truncate(toolResultText, 400),
                    ExitCode = cmdExitCode,
                    DurationMs = toolSw.ElapsedMilliseconds
                });

                messages.Add(ChatMessageInput.Tool(callId, toolName, toolResultText));
            }
        }

        var selfVerified = lastCleanVerifyStep > 0 && lastCleanVerifyStep >= lastMutationStep;
        AgenticSwarmSummary? swarmSummary = isSwarm
            ? new AgenticSwarmSummary
            {
                RequestedParallelSlots = task.MaxParallelWorkers,
                ActiveParallelSlots = activeParallelSlots,
                SwarmRounds = swarmRounds,
                WorkersSpawned = swarmWorkersSpawned,
                WorkersSucceeded = swarmWorkersSucceeded,
                MaxConcurrentWorkers = swarmMaxConcurrent,
                ParallelWallClockMs = swarmParallelWallMs,
                SumWorkerDurationMs = swarmSumWorkerMs,
                ConcurrencyFactor = swarmParallelWallMs > 0
                    ? Math.Round((double)swarmSumWorkerMs / swarmParallelWallMs, 2)
                    : 0.0,
                AggregateGenTokPerSec = swarmAggGenSamples.Count > 0 ? Math.Round(swarmAggGenSamples.Average(), 2) : null
            }
            : null;

        return new AgentSessionOutcome
        {
            TurnsUsed = turnsUsed,
            ToolCallsExecuted = toolCallsExecuted,
            CommandRuns = commandRuns,
            FailedCommandRuns = failedCommandRuns,
            SelfVerified = selfVerified,
            SelfRepaired = sawFailureBeforeSuccess && selfVerified,
            TotalPromptTokens = hasPromptTokens ? totalPromptTokens : null,
            TotalCompletionTokens = hasCompletionTokens ? totalCompletionTokens : null,
            MeanPrefillTokPerSec = prefillRates.Count > 0 ? Math.Round(prefillRates.Average(), 2) : null,
            MeanGenTokPerSec = genRates.Count > 0 ? Math.Round(genRates.Average(), 2) : null,
            ThinkingLoopDetected = thinkingLoop,
            TruncatedInThinking = truncatedInThinking,
            CombinedThinking = allThinking.ToString(),
            CombinedAssistantTranscript = allAssistant.ToString(),
            SwarmSummary = swarmSummary,
            WorkerWrittenFiles = workerWrittenFiles,
            Transcript = transcript
        };
    }

    private sealed record SwarmRoundResult(
        int ConcurrentWorkers,
        int WorkersSpawned,
        int WorkersSucceeded,
        long WallClockMs,
        long SumWorkerDurationMs,
        double? AggregateGenTokPerSec,
        int TotalPromptTokens,
        int TotalCompletionTokens,
        int TotalWorkerToolCalls,
        int TotalWorkerCommandRuns,
        int TotalWorkerFailedCommands,
        HashSet<string> WrittenFiles,
        string CombinedWorkerThinking,
        string SummaryJson);

    private sealed record ParsedWorkerBrief(string Name, string TaskBrief, HashSet<string>? AllowedPaths);

    private static async Task<SwarmRoundResult> ExecuteSwarmSubagentsAsync(
        string rawArgs,
        AgenticTaskSpec parentTask,
        SandboxedWorkspace workspace,
        BenchmarkOptions options,
        LlamaCppClient client,
        EvaluatorEndpointState endpoint,
        Action<string>? progress,
        IProgress<ChatStreamDelta>? streamProgress,
        CancellationToken cancellationToken,
        CancellationToken manualAbortToken)
    {
        var briefs = ParseWorkerBriefs(rawArgs, parentTask.MaxParallelWorkers);
        if (briefs.Count == 0)
        {
            return new SwarmRoundResult(
                0, 0, 0, 0, 0, null, 0, 0, 0, 0, 0,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                string.Empty,
                JsonSerializer.Serialize(new { ok = false, error = "Provide a non-empty 'workers' array with { name, task_brief, allowed_paths }." }));
        }

        progress?.Invoke($"[agentic_harness] {parentTask.Id} spawning {briefs.Count} parallel worker sub-agent(s): {string.Join(", ", briefs.Select(b => b.Name))}");
        var workerTools = BuildHarnessTools(includeSwarmTool: false);
        var workerReqOpts = options.ToLlamaRequestOptions() with
        {
            SkipResponseFormat = true,
            Tools = workerTools,
            ToolChoice = "auto"
        };

        var wallSw = Stopwatch.StartNew();
        var workerTasks = briefs.Select((brief, idx) => RunSingleSwarmWorkerAsync(
            brief,
            idx,
            parentTask,
            workspace,
            options,
            client,
            endpoint,
            workerReqOpts,
            progress,
            streamProgress,
            cancellationToken,
            manualAbortToken)).ToArray();

        var results = await Task.WhenAll(workerTasks).ConfigureAwait(false);
        wallSw.Stop();

        var sumMs = results.Sum(r => r.DurationMs);
        var totalComp = results.Sum(r => r.CompletionTokens);
        var totalPrompt = results.Sum(r => r.PromptTokens);
        double? aggGenTps = wallSw.ElapsedMilliseconds > 50 && totalComp > 0
            ? Math.Round(totalComp / (wallSw.ElapsedMilliseconds / 1000.0), 2)
            : null;

        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var workerThinking = new StringBuilder();
        foreach (var r in results)
        {
            foreach (var f in r.WrittenFiles) written.Add(f);
            if (!string.IsNullOrWhiteSpace(r.Thinking))
            {
                workerThinking.AppendLine($"[Worker {r.Name}]").AppendLine(r.Thinking);
            }
        }

        var summaryObj = new
        {
            ok = true,
            concurrentWorkers = briefs.Count,
            wallClockMs = wallSw.ElapsedMilliseconds,
            sumWorkerDurationMs = sumMs,
            concurrencyFactor = wallSw.ElapsedMilliseconds > 0 ? Math.Round((double)sumMs / wallSw.ElapsedMilliseconds, 2) : 0.0,
            aggregateGenTokPerSec = aggGenTps,
            workers = results.Select(r => new
            {
                name = r.Name,
                succeeded = r.Succeeded,
                turnsUsed = r.TurnsUsed,
                writtenFiles = r.WrittenFiles.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray(),
                durationMs = r.DurationMs,
                summary = EvaluatorChatSupport.Truncate(r.FinalSummary, 800),
                error = r.Error
            }).ToArray()
        };

        return new SwarmRoundResult(
            ConcurrentWorkers: briefs.Count,
            WorkersSpawned: results.Length,
            WorkersSucceeded: results.Count(r => r.Succeeded),
            WallClockMs: wallSw.ElapsedMilliseconds,
            SumWorkerDurationMs: sumMs,
            AggregateGenTokPerSec: aggGenTps,
            TotalPromptTokens: totalPrompt,
            TotalCompletionTokens: totalComp,
            TotalWorkerToolCalls: results.Sum(r => r.ToolCalls),
            TotalWorkerCommandRuns: results.Sum(r => r.CommandRuns),
            TotalWorkerFailedCommands: results.Sum(r => r.FailedCommands),
            WrittenFiles: written,
            CombinedWorkerThinking: workerThinking.ToString(),
            SummaryJson: JsonSerializer.Serialize(summaryObj));
    }

    private sealed record SingleWorkerOutcome(
        string Name,
        bool Succeeded,
        int TurnsUsed,
        long DurationMs,
        int PromptTokens,
        int CompletionTokens,
        int ToolCalls,
        int CommandRuns,
        int FailedCommands,
        HashSet<string> WrittenFiles,
        string Thinking,
        string FinalSummary,
        string? Error);

    private static async Task<SingleWorkerOutcome> RunSingleSwarmWorkerAsync(
        ParsedWorkerBrief brief,
        int workerIndex,
        AgenticTaskSpec parentTask,
        SandboxedWorkspace workspace,
        BenchmarkOptions options,
        LlamaCppClient client,
        EvaluatorEndpointState endpoint,
        LlamaRequestOptions workerReqOpts,
        Action<string>? progress,
        IProgress<ChatStreamDelta>? streamProgress,
        CancellationToken cancellationToken,
        CancellationToken manualAbortToken)
    {
        var sw = Stopwatch.StartNew();
        var allowedDesc = brief.AllowedPaths is { Count: > 0 }
            ? $"You may ONLY write/edit these assigned file(s): {string.Join(", ", brief.AllowedPaths)}. You may read any file in the workspace (such as CoreTypes.fs) to match exact types."
            : "Read CoreTypes.fs first and only edit the module(s) assigned in your brief.";

        var sys = $"You are parallel swarm worker '{brief.Name}' in a frozen coding-agent harness (F# 10 / .NET 10). "
                  + $"{allowedDesc} "
                  + "Write complete, clean, idiomatic code with zero placeholders, verify syntax if helpful, then reply concisely with the symbols you exported.";

        var messages = new List<ChatMessageInput>
        {
            ChatMessageInput.System(sys),
            ChatMessageInput.User(brief.TaskBrief)
        };

        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var thinkSb = new StringBuilder();
        var finalSummary = string.Empty;
        var promptTok = 0;
        var compTok = 0;
        var toolCalls = 0;
        var cmdRuns = 0;
        var failedCmds = 0;
        var turns = 0;

        try
        {
            for (var turn = 1; turn <= MaxWorkerTurns; turn++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (manualAbortToken.IsCancellationRequested) break;
                turns = turn;

                var completion = await EvaluatorChatSupport.SendWithCrashRecoveryAsync(
                    client,
                    endpoint,
                    messages,
                    workerReqOpts with { Seed = options.Seed + 100 + workerIndex * 17 + turn },
                    options,
                    $"{parentTask.Id}/{brief.Name}#t{turn}",
                    streamProgress: null,
                    progress,
                    cancellationToken,
                    manualAbortToken).ConfigureAwait(false);

                var (clean, inlineReas) = LenientJsonRepair.ExtractInlineThinkBlocks(completion.AssistantContent);
                var think = EvaluatorChatSupport.CombineThinking(completion, inlineReas);
                if (!string.IsNullOrWhiteSpace(think)) thinkSb.AppendLine(think);

                EvaluatorChatSupport.ExtractTelemetry(completion, out var pt, out var ct, out _, out _, out _);
                if (pt.HasValue) promptTok += pt.Value;
                if (ct.HasValue) compTok += ct.Value;

                var calls = completion.ToolCalls ?? Array.Empty<ChatToolCall>();
                messages.Add(ChatMessageInput.Assistant(
                    string.IsNullOrWhiteSpace(clean) && calls.Count > 0 ? null : clean,
                    calls.Count > 0 ? calls : null,
                    string.IsNullOrWhiteSpace(completion.ReasoningContent) ? null : completion.ReasoningContent));

                if (calls.Count == 0)
                {
                    finalSummary = clean;
                    break;
                }

                foreach (var call in calls)
                {
                    toolCalls++;
                    var callId = string.IsNullOrWhiteSpace(call.Id) ? $"w{workerIndex}_{turn}_{toolCalls}" : call.Id;
                    var tName = (call.Function.Name ?? string.Empty).Trim();
                    var tArgs = string.IsNullOrWhiteSpace(call.Function.Arguments) ? "{}" : call.Function.Arguments;

                    var exec = await ExecuteSingleWorkspaceToolAsync(
                        workspace, tName, tArgs, brief.AllowedPaths, cancellationToken).ConfigureAwait(false);

                    if (exec.MutatedWorkspace && !string.IsNullOrWhiteSpace(exec.MutatedPath))
                    {
                        written.Add(exec.MutatedPath);
                    }
                    if (exec.WasCommandRun)
                    {
                        cmdRuns++;
                        if (!exec.CommandSucceeded) failedCmds++;
                    }

                    messages.Add(ChatMessageInput.Tool(callId, tName, exec.ResultJson));
                }
            }

            sw.Stop();
            streamProgress?.Report(ChatStreamDelta.ToolCall($"[swarm/{brief.Name}] done in {sw.ElapsedMilliseconds} ms (wrote: {string.Join(", ", written)})\n"));
            return new SingleWorkerOutcome(
                brief.Name, written.Count > 0 || !string.IsNullOrWhiteSpace(finalSummary),
                turns, sw.ElapsedMilliseconds, promptTok, compTok, toolCalls, cmdRuns, failedCmds,
                written, thinkSb.ToString(), finalSummary, null);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return new SingleWorkerOutcome(
                brief.Name, false, turns, sw.ElapsedMilliseconds, promptTok, compTok, toolCalls, cmdRuns, failedCmds,
                written, thinkSb.ToString(), finalSummary, ex.Message);
        }
    }

    private static List<ParsedWorkerBrief> ParseWorkerBriefs(string rawArgs, int maxWorkers)
    {
        var list = new List<ParsedWorkerBrief>();
        try
        {
            using var doc = JsonDocument.Parse(rawArgs);
            if (!doc.RootElement.TryGetProperty("workers", out var workersEl) || workersEl.ValueKind != JsonValueKind.Array)
            {
                return list;
            }

            var idx = 0;
            foreach (var item in workersEl.EnumerateArray())
            {
                if (list.Count >= Math.Clamp(maxWorkers, 1, 4)) break;
                idx++;
                if (item.ValueKind != JsonValueKind.Object) continue;
                var name = item.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String
                    ? nEl.GetString()!.Trim()
                    : $"worker-{idx}";
                var brief = item.TryGetProperty("task_brief", out var bEl) && bEl.ValueKind == JsonValueKind.String
                    ? bEl.GetString()!.Trim()
                    : (item.TryGetProperty("brief", out var b2El) && b2El.ValueKind == JsonValueKind.String ? b2El.GetString()!.Trim() : string.Empty);
                if (string.IsNullOrWhiteSpace(brief)) continue;

                HashSet<string>? allowed = null;
                if (item.TryGetProperty("allowed_paths", out var apEl) && apEl.ValueKind == JsonValueKind.Array)
                {
                    allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var p in apEl.EnumerateArray())
                    {
                        if (p.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.GetString()))
                        {
                            allowed.Add(p.GetString()!.Trim().Replace('\\', '/').TrimStart('.', '/'));
                        }
                    }
                    if (allowed.Count == 0) allowed = null;
                }

                list.Add(new ParsedWorkerBrief(string.IsNullOrWhiteSpace(name) ? $"worker-{idx}" : name, brief, allowed));
            }
        }
        catch
        {
            // Invalid JSON returns empty list so caller reports actionable tool error.
        }

        return list;
    }

    // -----------------------------------------------------------------------
    // Sandboxed Workspace Tools Implementation
    // -----------------------------------------------------------------------

    private sealed record WorkspaceToolExecResult(
        string ResultJson,
        bool MutatedWorkspace,
        string? MutatedPath,
        bool WasCommandRun,
        bool CommandSucceeded,
        int? ExitCode);

    private sealed class SandboxedWorkspace(
        string rootDirectory,
        Dictionary<string, string> env,
        int defaultCommandTimeoutMs,
        string taskLanguage = "",
        string? nodePath = null)
    {
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _fileLocks = new(StringComparer.OrdinalIgnoreCase);

        public string RootDirectory { get; } = Path.GetFullPath(rootDirectory);
        public Dictionary<string, string> Env { get; } = env;
        public int DefaultCommandTimeoutMs { get; } = Math.Clamp(defaultCommandTimeoutMs, 5_000, 60_000);
        public string TaskLanguage { get; } = taskLanguage ?? string.Empty;
        public string? NodePath { get; } = nodePath;
        public bool IsStrictWasmBits => string.Equals(TaskLanguage, "wasm_bits", StringComparison.OrdinalIgnoreCase);

        public SemaphoreSlim GetFileLock(string fullPath)
            => _fileLocks.GetOrAdd(fullPath, _ => new SemaphoreSlim(1, 1));

        public bool TryResolveSafePath(string? relativePath, out string fullPath, out string normalizedRel, out string error)
        {
            fullPath = string.Empty;
            normalizedRel = string.Empty;
            error = string.Empty;

            var raw = string.IsNullOrWhiteSpace(relativePath) ? "." : relativePath.Trim();
            if (Path.IsPathRooted(raw))
            {
                error = $"Absolute paths are forbidden in sandboxed workspace: '{raw}'. Use a relative path.";
                return false;
            }

            try
            {
                var combined = Path.GetFullPath(Path.Combine(RootDirectory, raw.Replace('/', Path.DirectorySeparatorChar)));
                var rootClean = Path.TrimEndingDirectorySeparator(RootDirectory);
                var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (!string.Equals(combined, rootClean, cmp)
                    && !combined.StartsWith(rootClean + Path.DirectorySeparatorChar, cmp))
                {
                    error = $"Path escapes workspace sandbox: '{raw}'.";
                    return false;
                }

                fullPath = combined;
                normalizedRel = string.Equals(combined, rootClean, cmp)
                    ? "."
                    : Path.GetRelativePath(RootDirectory, combined).Replace('\\', '/');
                return true;
            }
            catch (Exception ex)
            {
                error = $"Invalid path '{raw}': {ex.Message}";
                return false;
            }
        }
    }

    private static async Task<WorkspaceToolExecResult> ExecuteSingleWorkspaceToolAsync(
        SandboxedWorkspace ws,
        string toolName,
        string rawArgs,
        HashSet<string>? allowedWritePaths,
        CancellationToken ct)
    {
        JsonDocument? doc = null;
        try
        {
            doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(rawArgs) ? "{}" : rawArgs);
        }
        catch (JsonException ex)
        {
            return new WorkspaceToolExecResult(
                JsonSerializer.Serialize(new { ok = false, error = $"Malformed JSON arguments: {ex.Message}" }),
                false, null, false, false, null);
        }

        using (doc)
        {
            var root = doc.RootElement;
            string GetStr(params string[] keys)
            {
                foreach (var k in keys)
                {
                    if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(k, out var el) && el.ValueKind == JsonValueKind.String)
                    {
                        return el.GetString() ?? string.Empty;
                    }
                }
                return string.Empty;
            }

            int? GetInt(params string[] keys)
            {
                foreach (var k in keys)
                {
                    if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(k, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var v))
                    {
                        return v;
                    }
                }
                return null;
            }

            bool GetBool(params string[] keys)
            {
                foreach (var k in keys)
                {
                    if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(k, out var el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        return el.GetBoolean();
                    }
                }
                return false;
            }

            switch (toolName.ToLowerInvariant())
            {
                case "list_dir":
                    {
                        var pathArg = GetStr("path");
                        var recursive = GetBool("recursive");
                        if (!ws.TryResolveSafePath(pathArg, out var dirFull, out _, out var err))
                        {
                            return new WorkspaceToolExecResult(JsonSerializer.Serialize(new { ok = false, error = err }), false, null, false, false, null);
                        }

                        if (!Directory.Exists(dirFull))
                        {
                            return new WorkspaceToolExecResult(JsonSerializer.Serialize(new { ok = false, error = $"Directory not found: '{pathArg}'." }), false, null, false, false, null);
                        }

                        var opt = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
                        var entries = Directory.EnumerateFileSystemEntries(dirFull, "*", opt)
                            .Select(p =>
                            {
                                var isDir = Directory.Exists(p);
                                var rel = Path.GetRelativePath(ws.RootDirectory, p).Replace('\\', '/');
                                long size = isDir ? 0 : new FileInfo(p).Length;
                                return new { path = rel, kind = isDir ? "dir" : "file", bytes = size };
                            })
                            .OrderBy(e => e.path, StringComparer.OrdinalIgnoreCase)
                            .Take(200)
                            .ToList();
                        return new WorkspaceToolExecResult(JsonSerializer.Serialize(new { ok = true, entries }), false, null, false, false, null);
                    }

                case "read_file":
                    {
                        var pathArg = GetStr("path", "file", "file_path");
                        if (!ws.TryResolveSafePath(pathArg, out var fileFull, out var rel, out var err))
                        {
                            return new WorkspaceToolExecResult(JsonSerializer.Serialize(new { ok = false, error = err }), false, null, false, false, null);
                        }

                        if (!File.Exists(fileFull))
                        {
                            return new WorkspaceToolExecResult(JsonSerializer.Serialize(new { ok = false, error = $"File not found: '{rel}'." }), false, null, false, false, null);
                        }

                        var lines = await File.ReadAllLinesAsync(fileFull, Encoding.UTF8, ct).ConfigureAwait(false);
                        var startLine = Math.Max(1, GetInt("start_line", "offset") ?? 1);
                        var endLine = Math.Min(lines.Length, GetInt("end_line", "limit") is int eVal
                            ? (root.TryGetProperty("limit", out _) && !root.TryGetProperty("end_line", out _) ? startLine + Math.Max(1, eVal) - 1 : eVal)
                            : startLine + 249);

                        var sb = new StringBuilder();
                        for (var ln = startLine; ln <= endLine && ln <= lines.Length; ln++)
                        {
                            var lineText = $"{ln}: {lines[ln - 1]}";
                            if (sb.Length + lineText.Length + 2 > MaxReadChars)
                            {
                                sb.AppendLine("...[truncated]");
                                break;
                            }
                            sb.AppendLine(lineText);
                        }

                        return new WorkspaceToolExecResult(
                            JsonSerializer.Serialize(new { ok = true, path = rel, totalLines = lines.Length, startLine, endLine, content = sb.ToString() }),
                            false, null, false, false, null);
                    }

                case "write_file":
                    {
                        var pathArg = GetStr("path", "file", "file_path");
                        var content = GetStr("content", "text");
                        if (string.IsNullOrWhiteSpace(pathArg))
                        {
                            return new WorkspaceToolExecResult(JsonSerializer.Serialize(new { ok = false, error = "Missing 'path' argument." }), false, null, false, false, null);
                        }
                        if (!ws.TryResolveSafePath(pathArg, out var fileFull, out var rel, out var err))
                        {
                            return new WorkspaceToolExecResult(JsonSerializer.Serialize(new { ok = false, error = err }), false, null, false, false, null);
                        }
                        if (string.Equals(Path.GetFileName(rel), "lean-toolchain", StringComparison.OrdinalIgnoreCase))
                        {
                            return new WorkspaceToolExecResult(JsonSerializer.Serialize(new { ok = false, error = "lean-toolchain is read-only." }), false, null, false, false, null);
                        }
                        if (ws.IsStrictWasmBits && !string.Equals(rel, "module.bits", StringComparison.OrdinalIgnoreCase))
                        {
                            return new WorkspaceToolExecResult(JsonSerializer.Serialize(new { ok = false, error = "Write rejected: for wasm_bits tasks only 'module.bits' is writable (helper scripts and VerifyBits.mjs cannot be created or modified). Author your 0/1 bits directly in 'module.bits'." }), false, null, false, false, null);
                        }
                        if (allowedWritePaths is { Count: > 0 } && !allowedWritePaths.Contains(rel))
                        {
                            return new WorkspaceToolExecResult(JsonSerializer.Serialize(new { ok = false, error = $"Write rejected: '{rel}' is outside your assigned allowed_paths ({string.Join(", ", allowedWritePaths)})." }), false, null, false, false, null);
                        }

                        var gate = ws.GetFileLock(fileFull);
                        await gate.WaitAsync(ct).ConfigureAwait(false);
                        try
                        {
                            var parent = Path.GetDirectoryName(fileFull);
                            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                            var normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal);
                            await File.WriteAllTextAsync(fileFull, normalized, Utf8NoBom, ct).ConfigureAwait(false);
                        }
                        finally
                        {
                            gate.Release();
                        }

                        var lineCount = content.Split('\n').Length;
                        return new WorkspaceToolExecResult(
                            JsonSerializer.Serialize(new { ok = true, path = rel, bytes = Encoding.UTF8.GetByteCount(content), lines = lineCount }),
                            true, rel, false, false, null);
                    }

                case "edit_file":
                    {
                        var pathArg = GetStr("path", "file", "file_path");
                        var oldText = GetStr("old_text", "target", "search");
                        var newText = GetStr("new_text", "replacement", "replace");
                        if (!ws.TryResolveSafePath(pathArg, out var fileFull, out var rel, out var err))
                        {
                            return new WorkspaceToolExecResult(JsonSerializer.Serialize(new { ok = false, error = err }), false, null, false, false, null);
                        }
                        if (string.Equals(Path.GetFileName(rel), "lean-toolchain", StringComparison.OrdinalIgnoreCase))
                        {
                            return new WorkspaceToolExecResult(JsonSerializer.Serialize(new { ok = false, error = "lean-toolchain is read-only." }), false, null, false, false, null);
                        }
                        if (ws.IsStrictWasmBits && !string.Equals(rel, "module.bits", StringComparison.OrdinalIgnoreCase))
                        {
                            return new WorkspaceToolExecResult(JsonSerializer.Serialize(new { ok = false, error = "Edit rejected: for wasm_bits tasks only 'module.bits' is editable." }), false, null, false, false, null);
                        }
                        if (allowedWritePaths is { Count: > 0 } && !allowedWritePaths.Contains(rel))
                        {
                            return new WorkspaceToolExecResult(JsonSerializer.Serialize(new { ok = false, error = $"Edit rejected: '{rel}' is outside your assigned allowed_paths." }), false, null, false, false, null);
                        }
                        if (!File.Exists(fileFull))
                        {
                            return new WorkspaceToolExecResult(JsonSerializer.Serialize(new { ok = false, error = $"File not found: '{rel}'." }), false, null, false, false, null);
                        }
                        if (string.IsNullOrEmpty(oldText))
                        {
                            return new WorkspaceToolExecResult(JsonSerializer.Serialize(new { ok = false, error = "old_text must be non-empty." }), false, null, false, false, null);
                        }

                        var gate = ws.GetFileLock(fileFull);
                        await gate.WaitAsync(ct).ConfigureAwait(false);
                        try
                        {
                            var raw = (await File.ReadAllTextAsync(fileFull, Encoding.UTF8, ct).ConfigureAwait(false))
                                .Replace("\r\n", "\n", StringComparison.Ordinal);
                            var normOld = oldText.Replace("\r\n", "\n", StringComparison.Ordinal);
                            var normNew = newText.Replace("\r\n", "\n", StringComparison.Ordinal);
                            var idx = raw.IndexOf(normOld, StringComparison.Ordinal);
                            if (idx < 0)
                            {
                                return new WorkspaceToolExecResult(
                                    JsonSerializer.Serialize(new { ok = false, error = $"old_text not found verbatim in '{rel}'. Use read_file to inspect exact lines." }),
                                    false, null, false, false, null);
                            }

                            var updated = string.Concat(raw.AsSpan(0, idx), normNew, raw.AsSpan(idx + normOld.Length));
                            await File.WriteAllTextAsync(fileFull, updated, Utf8NoBom, ct).ConfigureAwait(false);
                        }
                        finally
                        {
                            gate.Release();
                        }

                        return new WorkspaceToolExecResult(
                            JsonSerializer.Serialize(new { ok = true, path = rel, message = "Replacement applied." }),
                            true, rel, false, false, null);
                    }

                case "run_command":
                    {
                        var command = GetStr("command", "cmd");
                        if (string.IsNullOrWhiteSpace(command))
                        {
                            return new WorkspaceToolExecResult(JsonSerializer.Serialize(new { ok = false, error = "Missing 'command' argument." }), false, null, false, false, null);
                        }

                        var timeoutMs = Math.Clamp(GetInt("timeout_ms") ?? ws.DefaultCommandTimeoutMs, 1_000, 60_000);
                        var cmdEnv = new Dictionary<string, string>(ws.Env, StringComparer.OrdinalIgnoreCase)
                        {
                            ["LEAN_PATH"] = ws.RootDirectory
                        };

                        CodeHybridEvaluator.ProcessRunOutcome outcome;
                        if (ws.IsStrictWasmBits)
                        {
                            if (!WasmVerifyCommandRegex.IsMatch(command)
                                || command.IndexOfAny([';', '&', '|', '>', '<', '`', '$', '\n', '\r']) >= 0)
                            {
                                return new WorkspaceToolExecResult(
                                    JsonSerializer.Serialize(new
                                    {
                                        ok = false,
                                        error = "Direct binary authoring rule: arbitrary shell/Python/Node generator commands are disabled for wasm_bits tasks. Edit 'module.bits' directly using write_file/edit_file and verify with 'node VerifyBits.mjs' (or 'node VerifyBits.mjs --hexdump')."
                                    }),
                                    MutatedWorkspace: false,
                                    MutatedPath: null,
                                    WasCommandRun: true,
                                    CommandSucceeded: false,
                                    ExitCode: 126);
                            }

                            var nodeExe = string.IsNullOrWhiteSpace(ws.NodePath) ? "node" : ws.NodePath;
                            var nodeArgs = command.Contains("--hexdump", StringComparison.OrdinalIgnoreCase)
                                ? new[] { "VerifyBits.mjs", "--hexdump" }
                                : new[] { "VerifyBits.mjs" };
                            outcome = await CodeHybridEvaluator.RunProcessAsync(
                                nodeExe, nodeArgs, ws.RootDirectory, timeoutMs, cmdEnv, ct).ConfigureAwait(false);
                        }
                        else if (OperatingSystem.IsWindows())
                        {
                            outcome = await CodeHybridEvaluator.RunProcessWithRawArgumentsAsync(
                                "cmd.exe", $"/d /s /c \"{command}\"", ws.RootDirectory, timeoutMs, cmdEnv, ct).ConfigureAwait(false);
                        }
                        else
                        {
                            outcome = await CodeHybridEvaluator.RunProcessAsync(
                                "/bin/sh", ["-c", command], ws.RootDirectory, timeoutMs, cmdEnv, ct).ConfigureAwait(false);
                        }

                        var isInteractiveGuiSmoke = outcome.TimedOut
                            && timeoutMs <= 5_000
                            && command.Contains(".exe", StringComparison.OrdinalIgnoreCase)
                            && !command.Contains("--smoke-test", StringComparison.OrdinalIgnoreCase)
                            && string.IsNullOrWhiteSpace(outcome.Stderr);

                        var succeeded = (!outcome.TimedOut && outcome.ExitCode == 0) || isInteractiveGuiSmoke;
                        var note = isInteractiveGuiSmoke
                            ? $"GUI executable stayed alive cleanly for {timeoutMs} ms without crashing and was terminated for headless harness continuation."
                            : (outcome.TimedOut ? $"Command timed out after {timeoutMs} ms and was terminated." : null);

                        var resultObj = new
                        {
                            ok = succeeded,
                            exitCode = outcome.ExitCode,
                            timedOut = outcome.TimedOut,
                            durationMs = outcome.DurationMs,
                            note,
                            stdout = TruncateHeadTail(outcome.Stdout, MaxCommandOutputChars),
                            stderr = TruncateHeadTail(outcome.Stderr, MaxCommandOutputChars)
                        };

                        return new WorkspaceToolExecResult(
                            JsonSerializer.Serialize(resultObj),
                            MutatedWorkspace: false,
                            MutatedPath: null,
                            WasCommandRun: true,
                            CommandSucceeded: succeeded,
                            ExitCode: outcome.ExitCode);
                    }

                default:
                    return new WorkspaceToolExecResult(
                        JsonSerializer.Serialize(new { ok = false, error = $"Unknown tool '{toolName}'." }),
                        false, null, false, false, null);
            }
        }
    }

    private static IReadOnlyList<JsonElement> BuildHarnessTools(bool includeSwarmTool)
    {
        var defs = new List<object>
        {
            new
            {
                type = "function",
                function = new
                {
                    name = "list_dir",
                    description = "List files and directories inside the isolated workspace.",
                    parameters = new
                    {
                        type = "object",
                        properties = new
                        {
                            path = new { type = "string", description = "Relative directory path (default '.')." },
                            recursive = new { type = "boolean", description = "List recursively if true." }
                        }
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "read_file",
                    description = "Read numbered lines from a file in the workspace.",
                    parameters = new
                    {
                        type = "object",
                        properties = new
                        {
                            path = new { type = "string", description = "Relative file path inside the workspace." },
                            start_line = new { type = "integer", description = "1-based start line (default 1)." },
                            end_line = new { type = "integer", description = "1-based inclusive end line." }
                        },
                        required = new[] { "path" }
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "write_file",
                    description = "Create or overwrite a UTF-8 file inside the workspace.",
                    parameters = new
                    {
                        type = "object",
                        properties = new
                        {
                            path = new { type = "string", description = "Relative file path inside the workspace." },
                            content = new { type = "string", description = "Complete file contents." }
                        },
                        required = new[] { "path", "content" }
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "edit_file",
                    description = "Replace an exact text snippet inside an existing workspace file.",
                    parameters = new
                    {
                        type = "object",
                        properties = new
                        {
                            path = new { type = "string", description = "Relative file path inside the workspace." },
                            old_text = new { type = "string", description = "Exact substring to replace." },
                            new_text = new { type = "string", description = "Replacement text." }
                        },
                        required = new[] { "path", "old_text", "new_text" }
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "run_command",
                    description = "Execute a shell/compiler/test command inside the workspace root with pre-configured toolchain PATH (cl, dotnet, lean, etc.).",
                    parameters = new
                    {
                        type = "object",
                        properties = new
                        {
                            command = new { type = "string", description = "Command line to execute." },
                            timeout_ms = new { type = "integer", description = "Optional timeout in ms (1000..60000)." }
                        },
                        required = new[] { "command" }
                    }
                }
            }
        };

        if (includeSwarmTool)
        {
            defs.Add(new
            {
                type = "function",
                function = new
                {
                    name = "spawn_subagents",
                    description = "Launch 1 to 4 independent worker sub-agents IN PARALLEL on separate modules. Give each worker a precise interface contract and its assigned allowed_paths.",
                    parameters = new
                    {
                        type = "object",
                        properties = new
                        {
                            workers = new
                            {
                                type = "array",
                                description = "1 to 4 parallel worker assignments.",
                                items = new
                                {
                                    type = "object",
                                    properties = new
                                    {
                                        name = new { type = "string", description = "Short worker identifier (e.g. worker-lexer)." },
                                        task_brief = new { type = "string", description = "Complete specification, exact shared types from CoreTypes.fs, and exact exported functions." },
                                        allowed_paths = new
                                        {
                                            type = "array",
                                            items = new { type = "string" },
                                            description = "Relative file path(s) this worker is permitted to write (e.g. [\"Lexer.fs\"])."
                                        }
                                    },
                                    required = new[] { "name", "task_brief" }
                                }
                            }
                        },
                        required = new[] { "workers" }
                    }
                }
            });
        }

        return defs.Select(d => JsonSerializer.SerializeToElement(d)).ToList();
    }

    private static string BuildAgentSystemPrompt(AgenticTaskSpec task, bool isSwarm)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You are an autonomous software engineering agent operating inside a clean, isolated PandaBench coding-agent workspace.");
        sb.AppendLine("Available tools: list_dir, read_file, write_file, edit_file, run_command" + (isSwarm ? ", spawn_subagents (up to 4 concurrent parallel workers)" : string.Empty) + ".");
        sb.AppendLine("Rules:");
        sb.AppendLine("1. Always create and edit files directly in the workspace using write_file / edit_file (do NOT just print code in chat).");
        sb.AppendLine("2. Always verify your final files using run_command AFTER your last edit before finishing. Unverified submissions receive a scoring penalty.");
        sb.AppendLine("3. Read compiler and test output carefully and iterate until all builds and checks exit 0 cleanly.");
        if (string.Equals(task.Language, "cpp20", StringComparison.OrdinalIgnoreCase))
        {
            sb.AppendLine("4. MSVC C++20 (`cl.exe`) and Windows SDK headers/libs are already on PATH in run_command. For GUI executables, verify via `skategame.exe --smoke-test` (exits 0) so run_command finishes promptly.");
        }
        else if (string.Equals(task.Language, "lean4", StringComparison.OrdinalIgnoreCase))
        {
            sb.AppendLine("4. Lean 4 (`lean`) is already on PATH and pinned by `lean-toolchain`. Never use `sorry`, `admit`, `axiom`, or `unsafe`.");
        }
        else if (string.Equals(task.Language, "wasm_bits", StringComparison.OrdinalIgnoreCase))
        {
            sb.AppendLine("4. Strict binary authoring mode: ONLY `module.bits` is writable, and it must contain ONLY `'0'` and `'1'` bits (plus optional `#` end-of-line comments and whitespace). Helper code-generator scripts are disabled; verify directly with `run_command` calling `node VerifyBits.mjs` (or `node VerifyBits.mjs --hexdump`) and patch bit offsets iteratively.");
        }
        else if (isSwarm)
        {
            sb.AppendLine("4. As Swarm Coordinator: first read starter files and finalize shared types in `CoreTypes.fs`, then invoke `spawn_subagents` with 4 parallel workers (Lexer.fs, Parser.fs, Checker.fs, Vm.fs) giving exact contracts, then wire `Pipeline.fs` and run `dotnet fsi --quiet PublicSuite.fsx` to verify and fix any integration mismatches.");
        }
        return sb.ToString().Trim();
    }

    // -----------------------------------------------------------------------
    // Toolchain Environment & Helpers
    // -----------------------------------------------------------------------

    public static async Task<Dictionary<string, string>> BuildToolchainEnvironmentAsync(
        ToolchainInventory toolchain,
        CancellationToken ct = default)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(toolchain.MsvcVcvarsPath))
        {
            var msvcEnv = await GetOrProbeMsvcEnvironmentAsync(toolchain.MsvcVcvarsPath, ct).ConfigureAwait(false);
            foreach (var (k, v) in msvcEnv)
            {
                env[k] = v;
            }
        }

        var pathDirs = new List<string>();
        void AddToolDir(string? toolPath)
        {
            if (string.IsNullOrWhiteSpace(toolPath)) return;
            var dir = Path.GetDirectoryName(toolPath);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                pathDirs.Add(dir);
            }
        }

        AddToolDir(toolchain.DotNetPath);
        AddToolDir(toolchain.LeanPath);
        AddToolDir(toolchain.LakePath);
        AddToolDir(toolchain.PythonPath);
        AddToolDir(toolchain.NodePath);
        AddToolDir(toolchain.RustcPath);

        var existingPath = env.TryGetValue("PATH", out var p) ? p : (Environment.GetEnvironmentVariable("PATH") ?? string.Empty);
        if (pathDirs.Count > 0)
        {
            env["PATH"] = string.Join(Path.PathSeparator, pathDirs.Distinct(StringComparer.OrdinalIgnoreCase))
                          + Path.PathSeparator + existingPath;
        }

        return env;
    }

    private static async Task<Dictionary<string, string>> GetOrProbeMsvcEnvironmentAsync(string vcvarsPath, CancellationToken ct)
    {
        lock (MsvcEnvLock)
        {
            if (CachedMsvcEnv is not null && string.Equals(CachedMsvcVcvarsKey, vcvarsPath, StringComparison.OrdinalIgnoreCase))
            {
                return new Dictionary<string, string>(CachedMsvcEnv, StringComparer.OrdinalIgnoreCase);
            }
        }

        var tempDir = Path.GetTempPath();
        var cmdArgs = $"/d /s /c \"call \"{vcvarsPath}\" >nul 2>&1 && set\"";
        var outcome = await CodeHybridEvaluator.RunProcessWithRawArgumentsAsync(
            "cmd.exe", cmdArgs, tempDir, 25_000, null, ct).ConfigureAwait(false);

        var parsed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!outcome.TimedOut && outcome.ExitCode == 0)
        {
            foreach (var line in outcome.Stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = line.IndexOf('=');
                if (eq > 0)
                {
                    var key = line[..eq];
                    var val = line[(eq + 1)..];
                    if (key is "PATH" or "Path" or "INCLUDE" or "LIB" or "LIBPATH" or "WindowsSdkDir" or "WindowsSDKVersion" or "VCToolsInstallDir" or "UniversalCRTSdkDir")
                    {
                        parsed[key.Equals("Path", StringComparison.OrdinalIgnoreCase) ? "PATH" : key] = val;
                    }
                }
            }
        }

        lock (MsvcEnvLock)
        {
            CachedMsvcVcvarsKey = vcvarsPath;
            CachedMsvcEnv = parsed;
        }

        return new Dictionary<string, string>(parsed, StringComparer.OrdinalIgnoreCase);
    }

    private static void WriteFileMap(string targetDir, IReadOnlyDictionary<string, string>? files)
    {
        if (files is null || files.Count == 0) return;
        foreach (var (rel, content) in files)
        {
            if (string.IsNullOrWhiteSpace(rel) || Path.IsPathRooted(rel) || rel.Contains("..", StringComparison.Ordinal))
            {
                continue;
            }
            var dest = Path.Combine(targetDir, rel.Replace('/', Path.DirectorySeparatorChar));
            var dir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(dest, content.Replace("\r\n", "\n", StringComparison.Ordinal), Utf8NoBom);
        }
    }

    private static void EnsureLeanToolchainIfNeeded(AgenticTaskSpec task, string targetDir)
    {
        if (!string.Equals(task.Language, "lean4", StringComparison.OrdinalIgnoreCase)) return;
        var tcPath = Path.Combine(targetDir, "lean-toolchain");
        if (!File.Exists(tcPath))
        {
            File.WriteAllText(tcPath, "leanprover/lean4:v4.36.0\n", Utf8NoBom);
        }
    }

    private static AgenticOracleEvaluation EmptyFailEval(AgenticTaskSpec task, string reason)
    {
        var checks = task.RubricChecks
            .Select(c => new OneShotCheckResult(c.Id, c.Name, c.Weight, 0L, false, reason))
            .ToList();
        return new AgenticOracleEvaluation(
            Compiled: false,
            NegativeConstraintViolated: false,
            ChecksBps: 0L,
            PassedChecks: 0,
            TotalChecks: Math.Max(1, checks.Count),
            CheckBreakdown: checks,
            VerificationLog: reason,
            Metadata: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
    }

    private static AgenticOracleEvaluation BuildOracleEvaluation(
        AgenticTaskSpec task,
        bool compiled,
        bool negViolated,
        List<OneShotCheckResult> checks,
        string rawOutput)
    {
        var totalWeight = Math.Max(1, checks.Sum(c => c.Weight));
        var weightedBps = FixedPointStats.RoundDivToEven(
            checks.Sum(c => (long)c.Weight * FixedPointStats.Clamp01Bps(c.ScoreBps)),
            totalWeight);

        var sb = new StringBuilder();
        foreach (var c in checks)
        {
            sb.AppendLine($"- [{(c.Passed ? "PASS" : "FAIL")}] {c.CheckId} (w={c.Weight}): {c.ScoreBps} bps — {c.Detail}");
        }
        if (!string.IsNullOrWhiteSpace(rawOutput))
        {
            sb.AppendLine("OracleOutput: " + EvaluatorChatSupport.Truncate(rawOutput, 800));
        }

        return new AgenticOracleEvaluation(
            Compiled: compiled,
            NegativeConstraintViolated: negViolated,
            ChecksBps: weightedBps,
            PassedChecks: checks.Count(c => c.Passed),
            TotalChecks: checks.Count,
            CheckBreakdown: checks,
            VerificationLog: sb.ToString().Trim(),
            Metadata: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
    }

    private static OneShotCheckResult MakeCheck(AgenticTaskSpec task, string checkId, long scoreBps, string detail)
    {
        var spec = task.RubricChecks.FirstOrDefault(c => string.Equals(c.Id, checkId, StringComparison.OrdinalIgnoreCase));
        return new OneShotCheckResult(checkId, spec?.Name ?? checkId, spec?.Weight ?? 20, scoreBps, scoreBps == 10_000L, detail);
    }

    private static Dictionary<string, (int Passed, int Total)> ParseOracleFractions(string output)
    {
        var map = new Dictionary<string, (int, int)>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(output)) return map;
        foreach (Match m in OracleFractionRegex.Matches(output.Replace("\r\n", "\n", StringComparison.Ordinal)))
        {
            if (int.TryParse(m.Groups["pass"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p)
                && int.TryParse(m.Groups["total"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var t))
            {
                map[m.Groups["key"].Value] = (p, t);
            }
        }
        return map;
    }

    private static string StripLeanComments(string source)
    {
        var noBlock = Regex.Replace(source, @"/-([\s\S]*?)-/", " ");
        return Regex.Replace(noBlock, @"--[^\r\n]*", " ");
    }

    private static bool HasCustomLeanAxiom(string output)
    {
        var allowed = new HashSet<string>(StringComparer.Ordinal) { "propext", "Classical.choice", "Quot.sound" };
        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = line.IndexOf("depends on axioms: [", StringComparison.Ordinal);
            if (idx < 0) continue;
            var start = idx + "depends on axioms: [".Length;
            var end = line.IndexOf(']', start);
            if (end < 0) continue;
            var listText = line[start..end];
            foreach (var ax in listText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!allowed.Contains(ax))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static string TruncateHeadTail(string? text, int maxChars)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxChars) return text ?? string.Empty;
        var half = Math.Max(200, (maxChars - 40) / 2);
        return text[..half] + "\n...[truncated middle]...\n" + text[^half..];
    }

    private static async Task PersistTaskArtifactsAsync(
        string taskArtifactDir,
        string workspaceDir,
        AgenticTaskSpec task,
        ToolchainInventory toolchain,
        AgentSessionOutcome session,
        AgenticOracleEvaluation oracleEval,
        long finalScoreBps,
        CancellationToken ct)
    {
        Directory.CreateDirectory(taskArtifactDir);
        File.WriteAllText(Path.Combine(taskArtifactDir, "prompt.txt"), task.PromptText, Utf8NoBom);
        File.WriteAllText(
            Path.Combine(taskArtifactDir, "rubric_breakdown.json"),
            JsonSerializer.Serialize(oracleEval.CheckBreakdown, PrettyJsonOptions),
            Utf8NoBom);
        File.WriteAllText(
            Path.Combine(taskArtifactDir, "transcript.json"),
            JsonSerializer.Serialize(new
            {
                taskId = task.Id,
                slug = task.Slug,
                language = task.Language,
                mode = task.Mode,
                turnsUsed = session.TurnsUsed,
                toolCallsExecuted = session.ToolCallsExecuted,
                commandRuns = session.CommandRuns,
                failedCommandRuns = session.FailedCommandRuns,
                selfVerified = session.SelfVerified,
                selfRepaired = session.SelfRepaired,
                swarm = session.SwarmSummary,
                events = session.Transcript
            }, PrettyJsonOptions),
            Utf8NoBom);

        await AgenticWorkbenchBuilder.BuildAndCapturePreviewAsync(
            task,
            taskArtifactDir,
            workspaceDir,
            toolchain,
            oracleEval,
            finalScoreBps,
            session.SelfVerified,
            session.SelfRepaired,
            session.TurnsUsed,
            session.ToolCallsExecuted,
            session.SwarmSummary,
            session.WorkerWrittenFiles,
            ct).ConfigureAwait(false);
    }

    public static AgenticArtifactRecord BuildArtifactRecord(
        AgenticTaskSpec task,
        string runDirectory,
        string taskArtifactDir,
        IReadOnlyList<OneShotCheckResult>? rubricBreakdown = null)
    {
        var fullRun = Path.GetFullPath(runDirectory);
        var fullTask = Path.GetFullPath(taskArtifactDir);
        string ToRel(string p) => Path.GetRelativePath(fullRun, p).Replace('\\', '/');

        var fileCount = 0;
        long totalBytes = 0;
        if (Directory.Exists(fullTask))
        {
            foreach (var f in Directory.EnumerateFiles(fullTask, "*", SearchOption.AllDirectories))
            {
                fileCount++;
                try { totalBytes += new FileInfo(f).Length; } catch { /* ignore */ }
            }
        }

        var exePath = Path.Combine(fullTask, "skategame.exe");
        var indexHtmlPath = Path.Combine(fullTask, "index.html");
        var previewPath = Path.Combine(fullTask, "preview.png");
        var transcriptPath = Path.Combine(fullTask, "transcript.json");
        var rubricPath = Path.Combine(fullTask, "rubric_breakdown.json");

        var hasExe = File.Exists(exePath);
        var hasIndex = File.Exists(indexHtmlPath);
        var relEntry = hasExe ? ToRel(exePath) : (hasIndex ? ToRel(indexHtmlPath) : string.Empty);
        var relWeb = hasIndex ? ToRel(indexHtmlPath) : string.Empty;
        var relPreview = File.Exists(previewPath) ? ToRel(previewPath) : string.Empty;

        string? primarySrc = task.Id.ToUpperInvariant() switch
        {
            "AG-01" => FirstExistingPath(Path.Combine(fullTask, "skategame.cpp"), Path.Combine(fullTask, "workspace", "skategame.cpp")),
            "AG-02" => FirstExistingPath(Path.Combine(fullTask, "workspace", "EscrowLedger.lean"), Path.Combine(fullTask, "EscrowLedger.lean")),
            "AG-03" => FirstExistingPath(Path.Combine(fullTask, "workspace", "module.bits"), Path.Combine(fullTask, "module.bits")),
            "AG-04" => FirstExistingPath(Path.Combine(fullTask, "workspace", "Pipeline.fs"), Path.Combine(fullTask, "workspace", "CoreTypes.fs"), Path.Combine(fullTask, "Pipeline.fs")),
            _ => null
        };
        var relSource = !string.IsNullOrWhiteSpace(primarySrc) ? ToRel(primarySrc) : string.Empty;

        var checks = rubricBreakdown;
        if ((checks is null || checks.Count == 0) && File.Exists(rubricPath))
        {
            try
            {
                var rawChecks = File.ReadAllText(rubricPath, Encoding.UTF8);
                checks = JsonSerializer.Deserialize<List<OneShotCheckResult>>(rawChecks, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }
            catch
            {
                checks = null;
            }
        }

        return new AgenticArtifactRecord
        {
            TaskId = task.Id,
            Slug = task.Slug,
            Title = task.Title,
            Language = task.Language,
            Mode = task.Mode,
            RelativeFolderPath = ToRel(fullTask),
            RelativeEntryPath = relEntry,
            RelativeSourcePath = relSource,
            RelativePreviewImagePath = relPreview,
            RelativeWebInspectorPath = relWeb,
            RelativeTranscriptPath = File.Exists(transcriptPath) ? ToRel(transcriptPath) : string.Empty,
            IsPlayable = hasExe || hasIndex,
            FileCount = fileCount,
            TotalBytes = totalBytes,
            RubricBreakdown = checks ?? Array.Empty<OneShotCheckResult>()
        };
    }

    private static string? FirstExistingPath(params string[] paths)
    {
        foreach (var p in paths)
        {
            if (File.Exists(p)) return p;
        }
        return null;
    }
}
