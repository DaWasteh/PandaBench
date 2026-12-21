using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PandaBench.Core;

/// <summary>
/// Orchestrates single runs, multi-repeat runs, and reasoning-level sweeps across all enabled
/// PandaBench pillars, handling suite integrity verification, runtime probing, GGUF metadata
/// inspection, crash recovery accounting, artifact generation, archiving, and HTML reporting.
/// </summary>
public static class BenchmarkRunner
{
    public static async Task<BenchmarkRunResult> RunSingleAsync(
        BenchmarkOptions options,
        Action<string>? progress = null,
        IProgress<ChatStreamDelta>? streamProgress = null,
        Action<PillarItemResult>? itemCompleted = null,
        CancellationToken cancellationToken = default,
        CancellationToken manualAbortToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.Model))
        {
            throw new ArgumentException("BenchmarkOptions.Model is required.", nameof(options));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var explicitDataRoot = ResolveExplicitDataRoot(options);
        var paths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions
        {
            ExplicitAssetRoot = options.AssetDirectory,
            ExplicitDataRoot = explicitDataRoot
        });

        var archiveRoot = !string.IsNullOrWhiteSpace(options.ArchiveDirectory)
            ? Path.GetFullPath(options.ArchiveDirectory)
            : paths.ArchiveRoot;

        progress?.Invoke($"Validating suite manifest under '{paths.AssetRoot}'...");
        var suiteValidation = SuiteManifestLoader.LoadAndValidate(paths.AssetRoot);
        if (!suiteValidation.IsValid || suiteValidation.LoadedSuite is null)
        {
            throw new InvalidOperationException(
                $"Suite manifest validation failed: {string.Join(" | ", suiteValidation.Errors)}");
        }

        var suite = suiteValidation.LoadedSuite;
        var toolchain = options.ToolchainOverride
            ?? await ToolchainLocator.DiscoverAsync(validateVersions: true, cancellationToken: cancellationToken).ConfigureAwait(false);

        var requestTimeout = options.TimeoutSeconds > 0
            ? TimeSpan.FromSeconds(options.TimeoutSeconds)
            : BenchmarkDefaults.OfficialRequestTimeout;

        using var client = new LlamaCppClient(
            requestTimeout,
            handler: options.HttpMessageHandler,
            apiKey: options.ServerApiKey);

        ServerRuntimeInfo runtime;
        if (options.ProbeRuntime)
        {
            progress?.Invoke($"Probing runtime at {options.ServerUrl}...");
            using var probe = new ServerRuntimeProbe(
                handler: options.HttpMessageHandler,
                apiKey: options.ServerApiKey);
            runtime = await probe.ProbeAsync(
                options.ServerUrl,
                options.RuntimeOverride,
                options.PresetRuntime,
                inspectLocalProcess: options.HttpMessageHandler is null,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        else
        {
            runtime = options.PresetRuntime ?? new ServerRuntimeInfo();
        }

        runtime = ApplyRuntimeFallbacks(runtime, options);

        var modelIdentity = ModelIdentity.Parse(
            options.Model,
            options.QuantOverride,
            runtime.ModelFtype,
            runtime.ModelPath);

        var (effectiveReasoning, reasoningSource) = ReasoningLevel.ResolveEffective(options, runtime);

        var startedAt = DateTimeOffset.UtcNow;
        var recordId = Guid.NewGuid().ToString("N");
        var id6 = recordId[..6];
        var runId = string.Join("_",
            startedAt.ToUniversalTime().ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture),
            TextUtil.SafeFileNamePart(modelIdentity.Family),
            TextUtil.SafeFileNamePart(modelIdentity.Quant),
            TextUtil.SafeFileNamePart(effectiveReasoning),
            id6);

        var runDirectory = !string.IsNullOrWhiteSpace(options.OutputDirectory)
            ? Path.GetFullPath(options.OutputDirectory)
            : Path.Combine(paths.RunsRoot, runId);
        Directory.CreateDirectory(runDirectory);

        var enabledPillars = ResolveEnabledPillars(options);
        var expectedCounts = ComputeExpectedCounts(suite, options);

        var crashWrapper = options.ServerCrashRecoveryHandler is not null
            ? new CountingCrashRecoveryHandler(options.ServerCrashRecoveryHandler)
            : null;

        var evalOptions = crashWrapper is not null
            ? options with { ServerCrashRecoveryHandler = crashWrapper }
            : options;

        var pillars = new Dictionary<string, PillarSummaryResult>(StringComparer.OrdinalIgnoreCase);
        CodeHybridDiagnosticsSummary? codeDiagnostics = null;
        RulerDiagnosticsSummary? rulerDiagnostics = null;
        BfclDiagnosticsSummary? bfclDiagnostics = null;
        OneShotDiagnosticsSummary? oneShotDiagnostics = null;
        BidiPerturbDiagnosticsSummary? bidiPerturbDiagnostics = null;
        AgenticDiagnosticsSummary? agenticDiagnostics = null;
        var runNotes = new List<string>();

        if (!string.IsNullOrWhiteSpace(reasoningSource))
        {
            runNotes.Add($"Reasoning: effective='{effectiveReasoning}' (source={reasoningSource})");
        }

        var abortedManually = false;
        var stopSentinelPath = Path.Combine(runDirectory, ".stop_after_pillar");
        var inProgressItemsByPillar = new Dictionary<string, List<PillarItemResult>>(StringComparer.OrdinalIgnoreCase);

        void OnTaskCompleted(PillarItemResult item)
        {
            if (!inProgressItemsByPillar.TryGetValue(item.PillarId, out var list))
            {
                list = [];
                inProgressItemsByPillar[item.PillarId] = list;
            }

            UpsertItemById(list, item);

            var snapshotPillars = new Dictionary<string, PillarSummaryResult>(pillars, StringComparer.OrdinalIgnoreCase);
            var snapshotRulerDiag = rulerDiagnostics;
            var snapshotOneShotDiag = oneShotDiagnostics;

            if (string.Equals(item.PillarId, PillarId.RulerCtx, StringComparison.OrdinalIgnoreCase))
            {
                var rulerPartial = RulerEvaluator.BuildSummaryAndDiagnostics(
                    suite.RulerCtx,
                    list,
                    crashWrapper?.LatestUpdatedRuntime is { } latestRulerRt
                        ? ApplyRuntimeFallbacks(latestRulerRt, options)
                        : runtime,
                    durationMs: list.Sum(i => i.DurationMs));
                snapshotPillars[PillarId.RulerCtx] = rulerPartial.Summary;
                snapshotRulerDiag = rulerPartial.Diagnostics;
            }
            else
            {
                snapshotPillars[item.PillarId] = BuildPartialPillarSummary(item.PillarId, list);
                if (string.Equals(item.PillarId, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase))
                {
                    snapshotOneShotDiag = BuildPartialOneShotDiagnostics(suite.OneShotRepo, list, runDirectory, oneShotDiagnostics);
                }
            }

            var checkpointRuntime = crashWrapper?.LatestUpdatedRuntime is { } latestRt
                ? ApplyRuntimeFallbacks(latestRt, options)
                : runtime;
            var taskCheckpoint = BuildBenchmarkRunResult(
                recordId,
                runId,
                suite.ManifestSha256,
                startedAt,
                DateTimeOffset.UtcNow,
                options,
                modelIdentity,
                checkpointRuntime,
                effectiveReasoning,
                snapshotPillars,
                expectedCounts,
                enabledPillars,
                codeDiagnostics,
                snapshotRulerDiag,
                bfclDiagnostics,
                snapshotOneShotDiag,
                bidiPerturbDiagnostics,
                agenticDiagnostics,
                runDirectory,
                runNotes.ToList(),
                crashWrapper?.CrashCount ?? 0,
                crashWrapper?.RetriesUsed ?? 0,
                isFinal: false,
                abortedManually: false,
                cancellationRequested: false);
            try
            {
                ReportWriter.WriteRunArtifacts(taskCheckpoint, runDirectory);
                ArchiveStore.SaveOrReplace(ArchiveStore.ToArchivedRecord(taskCheckpoint), archiveRoot);
                TryWriteLiveComparisonReports(paths, archiveRoot, options.ArchiveDirectory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best-effort mid-run task checkpoint; final completion write persists the full run.
            }

            itemCompleted?.Invoke(item);
        }

        foreach (var pillarId in enabledPillars)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (manualAbortToken.IsCancellationRequested)
            {
                abortedManually = true;
                break;
            }

            if (File.Exists(stopSentinelPath))
            {
                abortedManually = true;
                runNotes.Add($"Paused cleanly before pillar '{pillarId}' via .stop_after_pillar sentinel.");
                break;
            }

            try
            {
                switch (pillarId)
                {
                    case PillarId.CodeHybrid:
                        {
                            var res = await CodeHybridEvaluator.EvaluateAsync(
                                suite.CodeHybrid,
                                evalOptions,
                                client,
                                toolchain,
                                progress,
                                streamProgress,
                                cancellationToken,
                                manualAbortToken,
                                OnTaskCompleted).ConfigureAwait(false);
                            pillars[PillarId.CodeHybrid] = res.Summary;
                            codeDiagnostics = res.Diagnostics;
                            break;
                        }

                    case PillarId.RulerCtx:
                        {
                            var res = await RulerEvaluator.EvaluateAsync(
                                suite.RulerCtx,
                                evalOptions,
                                client,
                                runtime,
                                progress,
                                streamProgress,
                                cancellationToken,
                                manualAbortToken,
                                OnTaskCompleted).ConfigureAwait(false);
                            pillars[PillarId.RulerCtx] = res.Summary;
                            rulerDiagnostics = res.Diagnostics;
                            break;
                        }

                    case PillarId.BfclTools:
                        {
                            var res = await BfclEvaluator.EvaluateAsync(
                                suite.BfclTools,
                                evalOptions,
                                client,
                                progress,
                                streamProgress,
                                cancellationToken,
                                manualAbortToken,
                                OnTaskCompleted).ConfigureAwait(false);
                            pillars[PillarId.BfclTools] = res.Summary;
                            bfclDiagnostics = res.Diagnostics;
                            break;
                        }

                    case PillarId.OneShotRepo:
                        {
                            var res = await OneShotEvaluator.EvaluateAsync(
                                suite.OneShotRepo,
                                evalOptions,
                                client,
                                toolchain,
                                progress,
                                streamProgress,
                                cancellationToken,
                                manualAbortToken,
                                OnTaskCompleted,
                                outputRunDirectory: runDirectory).ConfigureAwait(false);
                            pillars[PillarId.OneShotRepo] = res.Summary;
                            oneShotDiagnostics = res.Diagnostics;
                            break;
                        }

                    case PillarId.BidiPerturb:
                        {
                            var res = await BidiPerturbEvaluator.EvaluateAsync(
                                suite.BidiPerturb,
                                evalOptions,
                                client,
                                progress,
                                streamProgress,
                                cancellationToken,
                                manualAbortToken,
                                OnTaskCompleted).ConfigureAwait(false);
                            pillars[PillarId.BidiPerturb] = res.Summary;
                            bidiPerturbDiagnostics = res.Diagnostics;
                            break;
                        }

                    case PillarId.AgenticHarness:
                        {
                            var res = await AgenticHarnessEvaluator.EvaluateAsync(
                                suite.AgenticHarness,
                                evalOptions,
                                client,
                                toolchain,
                                progress,
                                streamProgress,
                                cancellationToken,
                                manualAbortToken,
                                OnTaskCompleted,
                                outputRunDirectory: runDirectory).ConfigureAwait(false);
                            pillars[PillarId.AgenticHarness] = res.Summary;
                            agenticDiagnostics = res.Diagnostics;
                            break;
                        }
                }

                if (pillars.Count > 0 && pillars.Count < enabledPillars.Count)
                {
                    var checkpointRuntime = crashWrapper?.LatestUpdatedRuntime is { } latestRt
                        ? ApplyRuntimeFallbacks(latestRt, options)
                        : runtime;
                    var checkpointResult = BuildBenchmarkRunResult(
                        recordId,
                        runId,
                        suite.ManifestSha256,
                        startedAt,
                        DateTimeOffset.UtcNow,
                        options,
                        modelIdentity,
                        checkpointRuntime,
                        effectiveReasoning,
                        pillars,
                        expectedCounts,
                        enabledPillars,
                        codeDiagnostics,
                        rulerDiagnostics,
                        bfclDiagnostics,
                        oneShotDiagnostics,
                        bidiPerturbDiagnostics,
                        agenticDiagnostics,
                        runDirectory,
                        runNotes.ToList(),
                        crashWrapper?.CrashCount ?? 0,
                        crashWrapper?.RetriesUsed ?? 0,
                        isFinal: false,
                        abortedManually: false,
                        cancellationRequested: false);
                    try
                    {
                        ReportWriter.WriteRunArtifacts(checkpointResult, runDirectory);
                        ArchiveStore.SaveOrReplace(ArchiveStore.ToArchivedRecord(checkpointResult), archiveRoot);
                        TryWriteLiveComparisonReports(paths, archiveRoot, options.ArchiveDirectory);
                        progress?.Invoke($"Checkpoint saved after pillar '{pillarId}' ({pillars.Count}/{enabledPillars.Count} pillars).");
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Best-effort mid-pillar checkpoint; final completion write persists the full run.
                    }
                }

                if (File.Exists(stopSentinelPath))
                {
                    abortedManually = true;
                    runNotes.Add($"Paused cleanly after pillar '{pillarId}' via .stop_after_pillar sentinel.");
                    break;
                }
            }
            catch (OperationCanceledException) when (manualAbortToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                abortedManually = true;
                if (!pillars.ContainsKey(pillarId)
                    && inProgressItemsByPillar.TryGetValue(pillarId, out var partialItems)
                    && partialItems.Count > 0)
                {
                    if (string.Equals(pillarId, PillarId.RulerCtx, StringComparison.OrdinalIgnoreCase))
                    {
                        var rulerPartial = RulerEvaluator.BuildSummaryAndDiagnostics(
                            suite.RulerCtx,
                            partialItems,
                            crashWrapper?.LatestUpdatedRuntime is { } latestRulerRt
                                ? ApplyRuntimeFallbacks(latestRulerRt, options)
                                : runtime,
                            durationMs: partialItems.Sum(i => i.DurationMs));
                        pillars[PillarId.RulerCtx] = rulerPartial.Summary;
                        rulerDiagnostics = rulerPartial.Diagnostics;
                    }
                    else
                    {
                        pillars[pillarId] = BuildPartialPillarSummary(pillarId, partialItems);
                        if (string.Equals(pillarId, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase))
                        {
                            oneShotDiagnostics = BuildPartialOneShotDiagnostics(suite.OneShotRepo, partialItems, runDirectory, oneShotDiagnostics);
                        }
                    }
                }
                runNotes.Add($"Manually aborted during pillar '{pillarId}'.");
                break;
            }
        }

        if (abortedManually || manualAbortToken.IsCancellationRequested)
        {
            abortedManually = true;
            if (!runNotes.Any(n => n.Contains("aborted", StringComparison.OrdinalIgnoreCase)
                                   || n.Contains("Paused cleanly", StringComparison.OrdinalIgnoreCase)))
            {
                runNotes.Add("Run was manually aborted before completion.");
            }
        }

        if (crashWrapper?.LatestUpdatedRuntime is { } recoveredRuntime)
        {
            runtime = ApplyRuntimeFallbacks(recoveredRuntime, options);
        }

        var completedAt = DateTimeOffset.UtcNow;
        var runResult = BuildBenchmarkRunResult(
            recordId,
            runId,
            suite.ManifestSha256,
            startedAt,
            completedAt,
            options,
            modelIdentity,
            runtime,
            effectiveReasoning,
            pillars,
            expectedCounts,
            enabledPillars,
            codeDiagnostics,
            rulerDiagnostics,
            bfclDiagnostics,
            oneShotDiagnostics,
            bidiPerturbDiagnostics,
            agenticDiagnostics,
            runDirectory,
            runNotes,
            crashWrapper?.CrashCount ?? 0,
            crashWrapper?.RetriesUsed ?? 0,
            isFinal: true,
            abortedManually: abortedManually,
            cancellationRequested: cancellationToken.IsCancellationRequested || manualAbortToken.IsCancellationRequested);

        progress?.Invoke($"Writing run artifacts to '{runDirectory}'...");
        ReportWriter.WriteRunArtifacts(runResult, runDirectory);

        progress?.Invoke($"Archiving run to '{archiveRoot}'...");
        var archivedRecord = ArchiveStore.ToArchivedRecord(runResult);
        ArchiveStore.SaveOrReplace(archivedRecord, archiveRoot);

        var useSharedPool = string.IsNullOrWhiteSpace(options.ArchiveDirectory)
                            || BenchmarkPathResolver.SamePath(archiveRoot, paths.ArchiveRoot);
        if (useSharedPool && archivedRecord.IsComplete)
        {
            ArchiveStore.MirrorRecordToRepositoryArchive(archivedRecord, paths, runDirectory);
        }

        var archiveRecords = useSharedPool
            ? ArchiveStore.LoadAll(paths)
            : ArchiveStore.LoadFromDirectory(archiveRoot);

        ComparisonHtmlWriter.WriteReports(archiveRecords, archiveRoot);
        return runResult;
    }

    private static BenchmarkRunResult BuildBenchmarkRunResult(
        string recordId,
        string runId,
        string suiteManifestSha256,
        DateTimeOffset startedAt,
        DateTimeOffset completedAt,
        BenchmarkOptions options,
        ModelIdentityInfo modelIdentity,
        ServerRuntimeInfo runtime,
        string effectiveReasoning,
        IReadOnlyDictionary<string, PillarSummaryResult> pillars,
        IReadOnlyDictionary<string, int> expectedCounts,
        IReadOnlyList<string> enabledPillars,
        CodeHybridDiagnosticsSummary? codeDiagnostics,
        RulerDiagnosticsSummary? rulerDiagnostics,
        BfclDiagnosticsSummary? bfclDiagnostics,
        OneShotDiagnosticsSummary? oneShotDiagnostics,
        BidiPerturbDiagnosticsSummary? bidiPerturbDiagnostics,
        AgenticDiagnosticsSummary? agenticDiagnostics,
        string runDirectory,
        List<string> runNotes,
        int serverCrashCount,
        int serverCrashRetriesUsed,
        bool isFinal,
        bool abortedManually,
        bool cancellationRequested)
    {
        var allRequestedComplete = isFinal
            && !abortedManually
            && !cancellationRequested
            && enabledPillars.Count > 0
            && enabledPillars.All(pid => IsPillarGenuineComplete(pillars, expectedCounts, pid));

        var isOfficialComparable = allRequestedComplete
            && options.SuiteProfile == SuiteProfileKind.OfficialFull
            && PillarId.All.All(pid => IsPillarGenuineComplete(pillars, expectedCounts, pid));

        List<long> compositeInputs;
        if (options.SuiteProfile == SuiteProfileKind.OfficialFull || PillarId.All.All(pid => pillars.ContainsKey(pid)))
        {
            compositeInputs = PillarId.All
                .Select(pid => pillars.TryGetValue(pid, out var p) ? p.ScoreBps : 0L)
                .ToList();
        }
        else
        {
            compositeInputs = enabledPillars
                .Where(pid => pillars.ContainsKey(pid))
                .Select(pid => pillars[pid].ScoreBps)
                .ToList();
        }

        var compositeArithmetic = ScoringKernel.ArithmeticCompositeBps(compositeInputs);
        var compositeHarmonic = ScoringKernel.HarmonicCompositeBps(compositeInputs);

        var totalExecuted = pillars.Values.Sum(p => p.ExecutedItems);
        var totalPassed = pillars.Values.Sum(p => p.PassedItems);
        var (wilsonLo, wilsonHi) = FixedPointStats.Wilson95Bps(totalPassed, totalExecuted);

        var allItemsSorted = new List<PillarItemResult>();
        foreach (var pid in PillarId.All)
        {
            if (pillars.TryGetValue(pid, out var summary))
            {
                allItemsSorted.AddRange(summary.Items);
            }
        }

        var runResult = new BenchmarkRunResult
        {
            RecordId = recordId,
            RunId = runId,
            ToolVersion = BenchmarkDefaults.ToolVersion,
            SuiteId = BenchmarkDefaults.SuiteId,
            SuiteManifestSha256 = suiteManifestSha256,
            SuiteProfile = options.SuiteProfile,
            IsComplete = allRequestedComplete,
            IsOfficialComparable = isOfficialComparable,
            StartedAt = startedAt,
            CompletedAt = completedAt,
            ModelId = options.Model,
            ModelIdentity = modelIdentity,
            ServerMetadata = runtime,
            Seed = options.Seed,
            OptionsSnapshot = options,
            Pillars = new Dictionary<string, PillarSummaryResult>(pillars, StringComparer.OrdinalIgnoreCase),
            CompositeArithmeticBps = compositeArithmetic,
            CompositeHarmonicBps = compositeHarmonic,
            CompositeWilsonLowerBps = wilsonLo,
            CompositeWilsonUpperBps = wilsonHi,
            RulerDiagnostics = rulerDiagnostics,
            CodeDiagnostics = codeDiagnostics,
            BfclDiagnostics = bfclDiagnostics,
            OneShotDiagnostics = oneShotDiagnostics,
            BidiPerturbDiagnostics = bidiPerturbDiagnostics,
            AgenticDiagnostics = agenticDiagnostics,
            AllItemsSorted = allItemsSorted,
            RunDirectory = runDirectory,
            RunNotes = runNotes,
            ServerCrashCount = serverCrashCount,
            ServerCrashRetriesUsed = serverCrashRetriesUsed,
            EffectiveReasoningLevel = effectiveReasoning
        };

        ReasoningAnalyticsCalculator.EnrichAndSummarize(runResult);
        return runResult;
    }

    private static bool IsPillarGenuineComplete(
        IReadOnlyDictionary<string, PillarSummaryResult> pillars,
        IReadOnlyDictionary<string, int> expectedCounts,
        string pillarId)
    {
        if (!pillars.TryGetValue(pillarId, out var summary)
            || !expectedCounts.TryGetValue(pillarId, out var expected))
        {
            return false;
        }

        if (summary.TotalItems != expected || (summary.ExecutedItems + summary.SkippedItems) != expected)
        {
            return false;
        }

        var nonSkipped = summary.Items.Where(i => !i.SkippedDueToContextLimit).ToList();
        return nonSkipped.Count == 0
               || nonSkipped.Any(i => !string.Equals(i.Status, "Error", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsSnapshotGenuineComplete(
        IReadOnlyDictionary<string, PillarScoreSnapshot> snapshots,
        IReadOnlyList<ArchivedItemScore> items,
        IReadOnlyDictionary<string, int> expectedCounts,
        string pillarId)
    {
        if (!snapshots.TryGetValue(pillarId, out var snap)
            || !expectedCounts.TryGetValue(pillarId, out var expected))
        {
            return false;
        }

        if (snap.TotalItems != expected || (snap.ExecutedItems + snap.SkippedItems) != expected)
        {
            return false;
        }

        var pItems = items.Where(i => string.Equals(i.PillarId, pillarId, StringComparison.OrdinalIgnoreCase)).ToList();
        if (pItems.Count == 0)
        {
            return false;
        }

        var nonSkipped = pItems.Where(i => !i.SkippedDueToContextLimit).ToList();
        return nonSkipped.Count == 0
               || nonSkipped.Any(i => !string.Equals(i.Status, "Error", StringComparison.OrdinalIgnoreCase));
    }

    public static Dictionary<string, int> GetExpectedPillarCounts(
        LoadedSuite suite,
        SuiteProfileKind profile,
        BenchmarkOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(suite);
        var effectiveOpts = (options ?? new BenchmarkOptions()) with { SuiteProfile = profile };
        return ComputeExpectedCounts(suite, effectiveOpts);
    }

    public static IReadOnlyList<string> GetResolvedEnabledPillars(BenchmarkOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return ResolveEnabledPillars(options);
    }

    public static bool IsPillarMissingOrErrored(
        ArchivedRunRecord rec,
        string pillarId,
        IReadOnlyDictionary<string, int>? expectedCounts = null)
    {
        ArgumentNullException.ThrowIfNull(rec);
        var pItems = rec.Items
            .Where(i => string.Equals(i.PillarId, pillarId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (!rec.PillarScores.TryGetValue(pillarId, out var snap) || snap.TotalItems == 0 || pItems.Count == 0)
        {
            return true;
        }

        if (expectedCounts is not null
            && expectedCounts.TryGetValue(pillarId, out var exp)
            && (snap.TotalItems < exp || (snap.ExecutedItems + snap.SkippedItems) < exp))
        {
            return true;
        }

        var nonSkipped = pItems.Where(i => !i.SkippedDueToContextLimit).ToList();
        if (nonSkipped.Count > 0 && nonSkipped.All(i => string.Equals(i.Status, "Error", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (string.Equals(pillarId, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase) && pItems.Count < 6)
        {
            return true;
        }

        if (string.Equals(pillarId, PillarId.AgenticHarness, StringComparison.OrdinalIgnoreCase) && pItems.Count < 4)
        {
            return true;
        }

        return false;
    }

    public static string NormalizePillarIdOrThrow(string pillarId)
    {
        var raw = (pillarId ?? string.Empty).Trim().ToLowerInvariant();
        return raw switch
        {
            "code" or "code_hybrid" or "codehybrid" => PillarId.CodeHybrid,
            "ruler" or "ruler_ctx" or "rulerctx" => PillarId.RulerCtx,
            "bfcl" or "bfcl_tools" or "bfcltools" => PillarId.BfclTools,
            "oneshot" or "oneshot_repo" or "oneshotrepo" or "one-shot" => PillarId.OneShotRepo,
            "bidi" or "bidi_perturb" or "bidiperturb" or "perturb" => PillarId.BidiPerturb,
            "agentic" or "agentic_harness" or "agenticharness" or "harness" => PillarId.AgenticHarness,
            _ => throw new NotSupportedException($"Unsupported pillar '{pillarId}'. Expected code_hybrid, ruler_ctx, bfcl_tools, oneshot_repo, bidi_perturb, or agentic_harness.")
        };
    }

    public static async Task<ArchivedRunRecord> AugmentArchivedRunWithPillarAsync(
        ArchivedRunRecord existingRecord,
        string pillarId,
        BenchmarkOptions endpointOptions,
        BenchmarkPathSet paths,
        Action<string>? progress = null,
        IProgress<ChatStreamDelta>? streamProgress = null,
        Action<PillarItemResult>? itemCompleted = null,
        CancellationToken cancellationToken = default,
        CancellationToken manualAbortToken = default,
        bool overwriteAll = false)
    {
        ArgumentNullException.ThrowIfNull(existingRecord);
        ArgumentNullException.ThrowIfNull(endpointOptions);
        ArgumentNullException.ThrowIfNull(paths);

        var canonicalPillarId = NormalizePillarIdOrThrow(pillarId);
        if (string.Equals(canonicalPillarId, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase))
        {
            var specificIds = overwriteAll
                ? SuiteManifestLoader.LoadOrThrow(paths.AssetRoot).OneShotRepo.Tasks.Select(t => t.Id).ToList()
                : null;
            return await AugmentArchivedRunWithOneShotAsync(
                existingRecord,
                specificTaskIds: specificIds,
                endpointOptions,
                paths,
                progress,
                streamProgress,
                itemCompleted,
                cancellationToken,
                manualAbortToken).ConfigureAwait(false);
        }

        var suite = SuiteManifestLoader.LoadOrThrow(paths.AssetRoot);
        var runResultJsonPath = !string.IsNullOrWhiteSpace(existingRecord.RunDirectory)
            ? Path.Combine(existingRecord.RunDirectory, "run_result.json")
            : null;
        BenchmarkRunResult? existingRunOnDisk = null;
        if (!string.IsNullOrWhiteSpace(runResultJsonPath) && File.Exists(runResultJsonPath))
        {
            var rawJson = File.ReadAllText(runResultJsonPath, Encoding.UTF8);
            existingRunOnDisk = JsonSerializer.Deserialize<BenchmarkRunResult>(rawJson, AugmentJsonOptions)
                ?? throw new InvalidDataException($"Could not deserialize '{runResultJsonPath}'.");
        }

        var normReason = ReasoningLevel.Normalize(existingRecord.EffectiveReasoningLevel);
        var targetProfile = existingRecord.SuiteProfile == SuiteProfileKind.QuickScreening
            ? SuiteProfileKind.QuickScreening
            : SuiteProfileKind.OfficialFull;

        var defaultOpts = new BenchmarkOptions();
        var augOptions = endpointOptions with
        {
            Model = !string.IsNullOrWhiteSpace(endpointOptions.Model) ? endpointOptions.Model : existingRecord.ModelId,
            SuiteProfile = targetProfile,
            RulerTiers = existingRunOnDisk?.OptionsSnapshot.RulerTiers is { Count: > 0 } rt ? rt : defaultOpts.RulerTiers,
            QuickRulerTiers = existingRunOnDisk?.OptionsSnapshot.QuickRulerTiers is { Count: > 0 } qrt ? qrt : defaultOpts.QuickRulerTiers,
            Seed = existingRecord.Seed,
            ReasoningEffort = normReason,
            DisableThinking = string.Equals(normReason, "off", StringComparison.Ordinal),
            ReasoningBudgetTokens = existingRecord.ReasoningBudgetTokens ?? endpointOptions.ReasoningBudgetTokens
        };

        var evalRuntime = augOptions.PresetRuntime;
        if (evalRuntime is null && augOptions.ProbeRuntime)
        {
            try
            {
                using var probe = new ServerRuntimeProbe(handler: augOptions.HttpMessageHandler, apiKey: augOptions.ServerApiKey);
                evalRuntime = await probe.ProbeAsync(
                    augOptions.ServerUrl,
                    augOptions.RuntimeOverride,
                    augOptions.PresetRuntime,
                    inspectLocalProcess: augOptions.HttpMessageHandler is null,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch when (!string.Equals(canonicalPillarId, PillarId.RulerCtx, StringComparison.OrdinalIgnoreCase))
            {
                evalRuntime = null;
            }
        }

        if (evalRuntime is not null)
        {
            evalRuntime = ApplyRuntimeFallbacks(evalRuntime, augOptions);
        }

        var requestTimeout = augOptions.TimeoutSeconds > 0
            ? TimeSpan.FromSeconds(augOptions.TimeoutSeconds)
            : BenchmarkDefaults.OfficialRequestTimeout;
        using var client = new LlamaCppClient(requestTimeout, augOptions.HttpMessageHandler, augOptions.ServerApiKey);

        PillarSummaryResult evalSummary;
        CodeHybridDiagnosticsSummary? newCodeDiag = null;
        RulerDiagnosticsSummary? newRulerDiag = null;
        BfclDiagnosticsSummary? newBfclDiag = null;
        BidiPerturbDiagnosticsSummary? newBidiDiag = null;
        AgenticDiagnosticsSummary? newAgenticDiag = null;

        var priorPillarItems = SnapshotPriorPillarItems(existingRunOnDisk, existingRecord, canonicalPillarId);
        var priorAuditLog = SnapshotPriorRequeryAuditLog(existingRunOnDisk, existingRecord);
        var augAuditEntries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var augCompletedItems = new List<PillarItemResult>();
        void OnAugmentTaskCompleted(PillarItemResult item)
        {
            var tracked = ApplyRequeryProvenance(item, priorPillarItems, evalRuntime, existingRecord, out var auditEntry);
            if (!string.IsNullOrWhiteSpace(auditEntry))
            {
                augAuditEntries[tracked.ItemId] = auditEntry;
            }

            UpsertItemById(augCompletedItems, tracked);
            if (existingRunOnDisk is not null)
            {
                var checkpointLog = MergeAuditLog(priorAuditLog, augAuditEntries.Values);
                PersistAugmentTaskCheckpoint(
                    existingRunOnDisk,
                    suite,
                    canonicalPillarId,
                    augCompletedItems,
                    evalRuntime,
                    existingRunOnDisk.RunDirectory,
                    paths,
                    paths.ArchiveRoot,
                    endpointOptions.ArchiveDirectory,
                    checkpointLog);
            }

            itemCompleted?.Invoke(tracked);
        }

        switch (canonicalPillarId)
        {
            case PillarId.CodeHybrid:
                {
                    var toolchain = augOptions.ToolchainOverride
                        ?? await ToolchainLocator.DiscoverAsync(validateVersions: true, cancellationToken: cancellationToken).ConfigureAwait(false);
                    var res = await CodeHybridEvaluator.EvaluateAsync(
                        suite.CodeHybrid,
                        augOptions,
                        client,
                        toolchain,
                        progress,
                        streamProgress,
                        cancellationToken,
                        manualAbortToken,
                        OnAugmentTaskCompleted).ConfigureAwait(false);
                    evalSummary = res.Summary;
                    newCodeDiag = res.Diagnostics;
                    break;
                }

            case PillarId.RulerCtx:
                {
                    var res = await RulerEvaluator.EvaluateAsync(
                        suite.RulerCtx,
                        augOptions,
                        client,
                        evalRuntime,
                        progress,
                        streamProgress,
                        cancellationToken,
                        manualAbortToken,
                        OnAugmentTaskCompleted).ConfigureAwait(false);
                    evalSummary = res.Summary;
                    newRulerDiag = res.Diagnostics;
                    break;
                }

            case PillarId.BfclTools:
                {
                    var res = await BfclEvaluator.EvaluateAsync(
                        suite.BfclTools,
                        augOptions,
                        client,
                        progress,
                        streamProgress,
                        cancellationToken,
                        manualAbortToken,
                        OnAugmentTaskCompleted).ConfigureAwait(false);
                    evalSummary = res.Summary;
                    newBfclDiag = res.Diagnostics;
                    break;
                }

            case PillarId.BidiPerturb:
                {
                    var res = await BidiPerturbEvaluator.EvaluateAsync(
                        suite.BidiPerturb,
                        augOptions,
                        client,
                        progress,
                        streamProgress,
                        cancellationToken,
                        manualAbortToken,
                        OnAugmentTaskCompleted).ConfigureAwait(false);
                    evalSummary = res.Summary;
                    newBidiDiag = res.Diagnostics;
                    break;
                }

            case PillarId.AgenticHarness:
                {
                    var toolchain = augOptions.ToolchainOverride
                        ?? await ToolchainLocator.DiscoverAsync(validateVersions: true, cancellationToken: cancellationToken).ConfigureAwait(false);
                    var agenticRunDir = OneShotArtifactStore.ResolveRunDirectory(existingRecord, paths);
                    if (string.IsNullOrWhiteSpace(agenticRunDir))
                    {
                        var folderName = !string.IsNullOrWhiteSpace(existingRecord.RunId) ? existingRecord.RunId : existingRecord.RecordId;
                        agenticRunDir = Path.Combine(paths.RunsRoot, folderName);
                    }
                    Directory.CreateDirectory(agenticRunDir);
                    var res = await AgenticHarnessEvaluator.EvaluateAsync(
                        suite.AgenticHarness,
                        augOptions,
                        client,
                        toolchain,
                        progress,
                        streamProgress,
                        cancellationToken,
                        manualAbortToken,
                        OnAugmentTaskCompleted,
                        outputRunDirectory: agenticRunDir).ConfigureAwait(false);
                    evalSummary = res.Summary;
                    var existingAgReviews = new Dictionary<string, OneShotManualReview>(
                        existingRecord.AgenticDiagnostics?.ManualReviews ?? new Dictionary<string, OneShotManualReview>(),
                        StringComparer.OrdinalIgnoreCase);
                    foreach (var (rk, rv) in OneShotArtifactStore.LoadAgenticManualReviews(agenticRunDir))
                    {
                        existingAgReviews[rk] = rv;
                    }
                    newAgenticDiag = (res.Diagnostics with { ManualReviews = existingAgReviews }).WithRecalculatedScores();
                    break;
                }

            default:
                throw new NotSupportedException($"Augmenting pillar '{canonicalPillarId}' is not supported.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        manualAbortToken.ThrowIfCancellationRequested();

        var trackedEvalItems = new List<PillarItemResult>(evalSummary.Items.Count);
        var finalAugAuditEntries = new List<string>();
        foreach (var item in evalSummary.Items)
        {
            var tracked = ApplyRequeryProvenance(item, priorPillarItems, evalRuntime, existingRecord, out var auditEntry);
            trackedEvalItems.Add(tracked);
            if (!string.IsNullOrWhiteSpace(auditEntry))
            {
                finalAugAuditEntries.Add(auditEntry);
            }
        }
        evalSummary = evalSummary with { Items = trackedEvalItems };
        var mergedAuditLog = MergeAuditLog(priorAuditLog, finalAugAuditEntries);

        var expectedCounts = ComputeExpectedCounts(suite, augOptions);
        var expTotal = expectedCounts.GetValueOrDefault(canonicalPillarId, evalSummary.TotalItems);
        if (evalSummary.TotalItems != expTotal || (evalSummary.ExecutedItems + evalSummary.SkippedItems) != expTotal)
        {
            throw new InvalidOperationException(
                $"Pillar '{canonicalPillarId}' augmentation incomplete ({evalSummary.ExecutedItems}+{evalSummary.SkippedItems}/{expTotal} items).");
        }

        var rtVer = !string.IsNullOrWhiteSpace(evalRuntime?.EngineVersion) ? evalRuntime.EngineVersion : null;
        var rtBackend = !string.IsNullOrWhiteSpace(evalRuntime?.Backend) && evalRuntime.Backend != ServerRuntimeInfo.UnknownValue
            ? evalRuntime.Backend
            : existingRecord.Backend;
        var runtimeDiffText = rtVer is not null && !string.Equals(rtVer, existingRecord.EngineVersion, StringComparison.OrdinalIgnoreCase)
            ? $" on runtime '{rtVer}' ({rtBackend}) [baseline={existingRecord.EngineVersion ?? "unknown"}]"
            : string.Empty;
        var augAuditNote = $"Augmented pillar '{canonicalPillarId}'{runtimeDiffText} on {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC (Score={evalSummary.ScoreBps} bps).";

        ArchivedRunRecord updatedRecord;
        if (existingRunOnDisk is not null)
        {
            var existingRun = existingRunOnDisk;
            var updatedPillars = new Dictionary<string, PillarSummaryResult>(existingRun.Pillars, StringComparer.OrdinalIgnoreCase)
            {
                [canonicalPillarId] = evalSummary
            };

            var compositeInputs = ResolveAugmentCompositeInputs(existingRun.SuiteProfile, updatedPillars);
            var compositeArith = ScoringKernel.ArithmeticCompositeBps(compositeInputs);
            var compositeHarm = ScoringKernel.HarmonicCompositeBps(compositeInputs);

            var totalExec = updatedPillars.Values.Sum(p => p.ExecutedItems);
            var totalPass = updatedPillars.Values.Sum(p => p.PassedItems);
            var (wilsonLo, wilsonHi) = FixedPointStats.Wilson95Bps(totalPass, totalExec);

            var sortedItems = new List<PillarItemResult>();
            foreach (var pid in PillarId.All)
            {
                if (updatedPillars.TryGetValue(pid, out var pSum))
                {
                    sortedItems.AddRange(pSum.Items);
                }
            }

            var notes = existingRun.RunNotes.ToList();
            notes.Add(augAuditNote);

            var resolvedSnapOpts = existingRun.OptionsSnapshot ?? augOptions;
            var targetPillars = ResolveEnabledPillars(resolvedSnapOpts with { SuiteProfile = existingRun.SuiteProfile });
            if (targetPillars.Count == 0)
            {
                targetPillars = PillarId.All.ToList();
            }

            var allTargetComplete = targetPillars.All(pid => IsPillarGenuineComplete(updatedPillars, expectedCounts, pid));
            var allFiveOfficialComplete = PillarId.All.All(pid => IsPillarGenuineComplete(updatedPillars, expectedCounts, pid));
            var hasErrorOnlyPillar = PillarId.All.Any(pid => updatedPillars.ContainsKey(pid) && !IsPillarGenuineComplete(updatedPillars, expectedCounts, pid));
            var updatedIsComplete = (allTargetComplete && !hasErrorOnlyPillar) || (existingRun.IsComplete && !hasErrorOnlyPillar);
            var updatedOfficial = existingRun.SuiteProfile == SuiteProfileKind.OfficialFull && allFiveOfficialComplete;
            var updatedServerMeta = string.IsNullOrWhiteSpace(existingRun.ServerMetadata.EngineVersion) && evalRuntime is not null
                ? evalRuntime
                : existingRun.ServerMetadata;

            var updatedRun = new BenchmarkRunResult
            {
                RecordId = existingRun.RecordId,
                RunId = existingRun.RunId,
                ToolVersion = BenchmarkDefaults.ToolVersion,
                SuiteId = existingRun.SuiteId,
                SuiteManifestSha256 = suite.ManifestSha256,
                SuiteProfile = existingRun.SuiteProfile,
                IsComplete = updatedIsComplete,
                IsOfficialComparable = updatedOfficial,
                StartedAt = existingRun.StartedAt,
                CompletedAt = updatedIsComplete && !existingRun.IsComplete ? DateTimeOffset.UtcNow : existingRun.CompletedAt,
                ModelId = existingRun.ModelId,
                ModelIdentity = existingRun.ModelIdentity,
                ServerMetadata = updatedServerMeta,
                Seed = existingRun.Seed,
                OptionsSnapshot = resolvedSnapOpts,
                Pillars = updatedPillars,
                CompositeArithmeticBps = compositeArith,
                CompositeHarmonicBps = compositeHarm,
                CompositeWilsonLowerBps = wilsonLo,
                CompositeWilsonUpperBps = wilsonHi,
                RulerDiagnostics = newRulerDiag ?? existingRun.RulerDiagnostics,
                CodeDiagnostics = newCodeDiag ?? existingRun.CodeDiagnostics,
                BfclDiagnostics = newBfclDiag ?? existingRun.BfclDiagnostics,
                OneShotDiagnostics = existingRun.OneShotDiagnostics,
                BidiPerturbDiagnostics = newBidiDiag ?? existingRun.BidiPerturbDiagnostics,
                AgenticDiagnostics = newAgenticDiag ?? existingRun.AgenticDiagnostics,
                AllItemsSorted = sortedItems,
                RunDirectory = existingRun.RunDirectory,
                RunNotes = notes,
                ServerCrashCount = existingRun.ServerCrashCount,
                ServerCrashRetriesUsed = existingRun.ServerCrashRetriesUsed,
                RequeriedTaskCount = sortedItems.Count(i => i.RequeryCount > 0),
                TotalRequeryCount = sortedItems.Sum(i => i.RequeryCount),
                RequeryAuditLog = mergedAuditLog,
                EffectiveReasoningLevel = existingRun.EffectiveReasoningLevel
            };

            ReasoningAnalyticsCalculator.EnrichAndSummarize(updatedRun);
            if (!string.IsNullOrWhiteSpace(updatedRun.RunDirectory) && Directory.Exists(updatedRun.RunDirectory))
            {
                ReportWriter.WriteRunArtifacts(updatedRun, updatedRun.RunDirectory);
            }

            updatedRecord = ArchiveStore.ToArchivedRecord(updatedRun);
        }
        else
        {
            updatedRecord = BuildAugmentedArchiveRecordDirect(
                existingRecord,
                evalSummary,
                newCodeDiag,
                newRulerDiag,
                newBfclDiag,
                newBidiDiag,
                newAgenticDiag,
                evalRuntime,
                expectedCounts,
                suite.ManifestSha256,
                mergedAuditLog);
        }

        ArchiveStore.SaveOrReplace(updatedRecord, paths.ArchiveRoot);

        var useSharedPoolPillar = string.IsNullOrWhiteSpace(endpointOptions.ArchiveDirectory)
                                  || BenchmarkPathResolver.SamePath(endpointOptions.ArchiveDirectory, paths.ArchiveRoot);
        if (useSharedPoolPillar)
        {
            ArchiveStore.MirrorRecordToRepositoryArchive(updatedRecord, paths, updatedRecord.RunDirectory);
        }

        var archiveRecords = useSharedPoolPillar
            ? ArchiveStore.LoadAll(paths)
            : ArchiveStore.LoadFromDirectory(paths.ArchiveRoot);
        ComparisonHtmlWriter.WriteReports(archiveRecords, paths.ArchiveRoot);
        return updatedRecord;
    }

    public static async Task<ArchivedRunRecord> AugmentArchivedRunWithSkippedRulerAsync(
        ArchivedRunRecord existingRecord,
        BenchmarkOptions endpointOptions,
        BenchmarkPathSet paths,
        Action<string>? progress = null,
        IProgress<ChatStreamDelta>? streamProgress = null,
        Action<PillarItemResult>? itemCompleted = null,
        CancellationToken cancellationToken = default,
        CancellationToken manualAbortToken = default,
        IReadOnlyList<string>? specificTaskIds = null)
    {
        ArgumentNullException.ThrowIfNull(existingRecord);
        ArgumentNullException.ThrowIfNull(endpointOptions);
        ArgumentNullException.ThrowIfNull(paths);

        var suite = SuiteManifestLoader.LoadOrThrow(paths.AssetRoot);
        var runDir = OneShotArtifactStore.ResolveRunDirectory(existingRecord, paths) ?? existingRecord.RunDirectory;
        var runResultJsonPath = !string.IsNullOrWhiteSpace(runDir)
            ? Path.Combine(runDir, "run_result.json")
            : null;
        BenchmarkRunResult? existingRunOnDisk = null;
        if (!string.IsNullOrWhiteSpace(runResultJsonPath) && File.Exists(runResultJsonPath))
        {
            var rawJson = File.ReadAllText(runResultJsonPath, Encoding.UTF8);
            existingRunOnDisk = JsonSerializer.Deserialize<BenchmarkRunResult>(rawJson, AugmentJsonOptions)
                ?? throw new InvalidDataException($"Could not deserialize '{runResultJsonPath}'.");
        }

        if (existingRunOnDisk is null)
        {
            throw new InvalidOperationException(
                "Für diesen Archiv-Lauf wurde keine vollständige run_result.json gefunden; RULER kann über 'augment-pillar' komplett neu erzeugt werden.");
        }

        var normReason = ReasoningLevel.Normalize(existingRecord.EffectiveReasoningLevel);
        var targetProfile = existingRecord.SuiteProfile == SuiteProfileKind.QuickScreening
            ? SuiteProfileKind.QuickScreening
            : SuiteProfileKind.OfficialFull;

        var defaultOpts = new BenchmarkOptions();
        var baseTiers = existingRunOnDisk.OptionsSnapshot.RulerTiers is { Count: > 0 } rt
            ? rt.Concat(suite.RulerCtx.Tiers.DefaultActiveTiers).Distinct().OrderBy(t => t).ToList()
            : suite.RulerCtx.Tiers.DefaultActiveTiers.OrderBy(t => t).ToList();
        var quickTiers = existingRunOnDisk.OptionsSnapshot.QuickRulerTiers is { Count: > 0 } qrt
            ? qrt
            : defaultOpts.QuickRulerTiers;
        var activeTierSet = targetProfile == SuiteProfileKind.QuickScreening
            ? quickTiers.ToHashSet()
            : baseTiers.ToHashSet();

        var existingItemsById = existingRunOnDisk.Pillars.TryGetValue(PillarId.RulerCtx, out var prevRuler)
            ? prevRuler.Items.ToDictionary(i => i.ItemId, StringComparer.OrdinalIgnoreCase)
            : existingRecord.Items
                .Where(i => string.Equals(i.PillarId, PillarId.RulerCtx, StringComparison.OrdinalIgnoreCase))
                .ToDictionary(i => i.ItemId, i => new PillarItemResult
                {
                    ItemId = i.ItemId,
                    PillarId = i.PillarId,
                    Category = i.Category,
                    SubCategory = i.SubCategory,
                    Tier = i.Tier,
                    ScoreBps = i.ScoreBps,
                    Passed = i.Passed,
                    Status = i.Status,
                    SkippedDueToContextLimit = i.SkippedDueToContextLimit
                }, StringComparer.OrdinalIgnoreCase);

        var targetTaskSet = specificTaskIds is { Count: > 0 }
            ? specificTaskIds.Where(s => !string.IsNullOrWhiteSpace(s)).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;
        var skippedTasks = targetTaskSet is not null
            ? suite.RulerCtx.TaskMatrix.Where(t => targetTaskSet.Contains(t.Id)).ToList()
            : suite.RulerCtx.TaskMatrix
                .Where(t => targetProfile == SuiteProfileKind.QuickScreening
                    ? (t.QuickSubset || (quickTiers.Count > 0 && activeTierSet.Contains(t.TierTokens)))
                    : activeTierSet.Contains(t.TierTokens))
                .Where(t => !existingItemsById.TryGetValue(t.Id, out var prev) || prev.SkippedDueToContextLimit)
                .ToList();
        if (skippedTasks.Count == 0)
        {
            return existingRecord;
        }

        baseTiers = baseTiers.Concat(skippedTasks.Select(t => t.TierTokens)).Distinct().OrderBy(t => t).ToList();

        var skippedIds = skippedTasks
            .Select(t => t.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var augOptions = endpointOptions with
        {
            Model = !string.IsNullOrWhiteSpace(endpointOptions.Model) ? endpointOptions.Model : existingRecord.ModelId,
            SuiteProfile = targetProfile,
            RulerTiers = baseTiers,
            QuickRulerTiers = quickTiers,
            Seed = existingRecord.Seed,
            ReasoningEffort = normReason,
            DisableThinking = string.Equals(normReason, "off", StringComparison.Ordinal),
            ReasoningBudgetTokens = existingRecord.ReasoningBudgetTokens ?? endpointOptions.ReasoningBudgetTokens
        };

        var evalRuntime = augOptions.PresetRuntime;
        if (evalRuntime is null && augOptions.ProbeRuntime)
        {
            using var probe = new ServerRuntimeProbe(handler: augOptions.HttpMessageHandler, apiKey: augOptions.ServerApiKey);
            evalRuntime = await probe.ProbeAsync(
                augOptions.ServerUrl,
                augOptions.RuntimeOverride,
                augOptions.PresetRuntime,
                inspectLocalProcess: augOptions.HttpMessageHandler is null,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        if (evalRuntime is not null)
        {
            evalRuntime = ApplyRuntimeFallbacks(evalRuntime, augOptions);
        }

        var minSkippedTier = skippedTasks.Min(t => t.TierTokens);
        if (evalRuntime?.EffectiveServerContextSize is int srvCtx && srvCtx < minSkippedTier)
        {
            throw new InvalidOperationException(
                $"Aktiver Server-Kontext ({ServerRuntimeInfo.FormatContextSize(srvCtx)} / {srvCtx:N0} Tok) ist kleiner als die kleinste übersprungene RULER-Stufe ({ServerRuntimeInfo.FormatContextSize(minSkippedTier)} / {minSkippedTier:N0} Tok). Bitte das Modell zuerst mit höherem n_ctx laden und erneut versuchen.");
        }

        if (evalRuntime?.EffectiveModelMaxContextSize is int modCtx && modCtx < minSkippedTier)
        {
            throw new InvalidOperationException(
                $"Modell-Kontextlimit ({ServerRuntimeInfo.FormatContextSize(modCtx)} / {modCtx:N0} Tok) ist kleiner als die kleinste übersprungene RULER-Stufe ({ServerRuntimeInfo.FormatContextSize(minSkippedTier)} / {minSkippedTier:N0} Tok).");
        }

        var requestTimeout = augOptions.TimeoutSeconds > 0
            ? TimeSpan.FromSeconds(augOptions.TimeoutSeconds)
            : BenchmarkDefaults.OfficialRequestTimeout;
        using var client = new LlamaCppClient(requestTimeout, augOptions.HttpMessageHandler, augOptions.ServerApiKey);

        var priorRulerItems = SnapshotPriorPillarItems(existingRunOnDisk, existingRecord, PillarId.RulerCtx);
        var priorRulerAuditLog = SnapshotPriorRequeryAuditLog(existingRunOnDisk, existingRecord);
        var liveRulerAuditEntries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var liveRulerItems = existingRunOnDisk.Pillars.TryGetValue(PillarId.RulerCtx, out var initRuler)
            ? initRuler.Items.ToList()
            : [];
        void OnSkippedRulerTaskCompleted(PillarItemResult item)
        {
            var tracked = ApplyRequeryProvenance(item, priorRulerItems, evalRuntime, existingRecord, out var auditEntry);
            if (!string.IsNullOrWhiteSpace(auditEntry))
            {
                liveRulerAuditEntries[tracked.ItemId] = auditEntry;
            }

            UpsertItemById(liveRulerItems, tracked);
            PersistAugmentTaskCheckpoint(
                existingRunOnDisk,
                suite,
                PillarId.RulerCtx,
                liveRulerItems,
                evalRuntime,
                runDir,
                paths,
                paths.ArchiveRoot,
                endpointOptions.ArchiveDirectory,
                MergeAuditLog(priorRulerAuditLog, liveRulerAuditEntries.Values));
            itemCompleted?.Invoke(tracked);
        }

        var evalResult = await RulerEvaluator.EvaluateAsync(
            suite.RulerCtx,
            augOptions,
            client,
            evalRuntime,
            progress,
            streamProgress,
            cancellationToken,
            manualAbortToken,
            OnSkippedRulerTaskCompleted,
            itemIdFilter: skippedIds).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        manualAbortToken.ThrowIfCancellationRequested();

        var taskOrder = suite.RulerCtx.TaskMatrix
            .Select((t, idx) => (t, idx))
            .OrderBy(x => x.t.TierTokens)
            .ThenBy(x => x.idx)
            .Select((x, orderIdx) => (x.t.Id, orderIdx))
            .ToDictionary(x => x.Id, x => x.orderIdx, StringComparer.OrdinalIgnoreCase);

        var mergedById = new Dictionary<string, PillarItemResult>(StringComparer.OrdinalIgnoreCase);
        if (existingRunOnDisk.Pillars.TryGetValue(PillarId.RulerCtx, out var existingRulerSummary))
        {
            foreach (var it in existingRulerSummary.Items)
            {
                mergedById[it.ItemId] = it;
            }
        }
        var rulerFinalAuditEntries = new List<string>();
        foreach (var it in evalResult.Summary.Items)
        {
            var tracked = ApplyRequeryProvenance(it, priorRulerItems, evalRuntime, existingRecord, out var auditEntry);
            mergedById[tracked.ItemId] = tracked;
            if (!string.IsNullOrWhiteSpace(auditEntry))
            {
                rulerFinalAuditEntries.Add(auditEntry);
            }
        }
        var mergedRulerAuditLog = MergeAuditLog(priorRulerAuditLog, rulerFinalAuditEntries);

        var mergedItems = mergedById.Values
            .OrderBy(i => taskOrder.GetValueOrDefault(i.ItemId, int.MaxValue))
            .ThenBy(i => i.ItemId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var updatedServerMeta = existingRunOnDisk.ServerMetadata;
        if (evalRuntime is not null)
        {
            var prevCtx = updatedServerMeta.EffectiveServerContextSize ?? 0;
            var nextCtx = evalRuntime.EffectiveServerContextSize ?? 0;
            updatedServerMeta = CloneServerRuntime(
                updatedServerMeta,
                contextSizeOverride: nextCtx > prevCtx && evalRuntime.ContextSize is > 0 ? evalRuntime.ContextSize : updatedServerMeta.ContextSize,
                effectiveContextPerSlotOverride: nextCtx > prevCtx ? evalRuntime.EffectiveContextPerSlot : updatedServerMeta.EffectiveContextPerSlot,
                modelTrainContextSizeOverride: updatedServerMeta.ModelTrainContextSize is > 0 ? updatedServerMeta.ModelTrainContextSize : evalRuntime.ModelTrainContextSize,
                engineVersionOverride: string.IsNullOrWhiteSpace(updatedServerMeta.EngineVersion) ? evalRuntime.EngineVersion : updatedServerMeta.EngineVersion);
        }

        var calibrationMode = !string.IsNullOrWhiteSpace(evalResult.Diagnostics.TokenCalibrationMode)
            ? evalResult.Diagnostics.TokenCalibrationMode
            : (existingRunOnDisk.RulerDiagnostics?.TokenCalibrationMode ?? "estimated");

        var mergedRuler = RulerEvaluator.BuildSummaryAndDiagnostics(
            suite.RulerCtx,
            mergedItems,
            updatedServerMeta,
            calibrationMode,
            dynamicServerCutoff: null,
            durationMs: mergedItems.Sum(i => i.DurationMs));

        var updatedPillars = new Dictionary<string, PillarSummaryResult>(existingRunOnDisk.Pillars, StringComparer.OrdinalIgnoreCase)
        {
            [PillarId.RulerCtx] = mergedRuler.Summary
        };

        var compositeInputs = ResolveAugmentCompositeInputs(existingRunOnDisk.SuiteProfile, updatedPillars);
        var compositeArith = ScoringKernel.ArithmeticCompositeBps(compositeInputs);
        var compositeHarm = ScoringKernel.HarmonicCompositeBps(compositeInputs);

        var totalExec = updatedPillars.Values.Sum(p => p.ExecutedItems);
        var totalPass = updatedPillars.Values.Sum(p => p.PassedItems);
        var (wilsonLo, wilsonHi) = FixedPointStats.Wilson95Bps(totalPass, totalExec);

        var sortedItems = new List<PillarItemResult>();
        foreach (var pid in PillarId.All)
        {
            if (updatedPillars.TryGetValue(pid, out var pSum))
            {
                sortedItems.AddRange(pSum.Items);
            }
        }

        var executedTierLabels = skippedTasks
            .OrderBy(t => t.TierTokens)
            .Select(t => ServerRuntimeInfo.FormatContextSize(t.TierTokens))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var notes = existingRunOnDisk.RunNotes.ToList();
        notes.Add($"Augmented skipped RULER tiers [{string.Join(",", executedTierLabels)}] on {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC (Full AUCC-6={mergedRuler.Diagnostics.FullAucc6Bps} bps).");

        var expectedCounts = ComputeExpectedCounts(suite, augOptions);
        var resolvedSnapOpts = (existingRunOnDisk.OptionsSnapshot ?? augOptions) with
        {
            RulerTiers = baseTiers,
            QuickRulerTiers = quickTiers
        };
        var targetPillars = ResolveEnabledPillars(resolvedSnapOpts with { SuiteProfile = existingRunOnDisk.SuiteProfile });
        if (targetPillars.Count == 0)
        {
            targetPillars = PillarId.All.ToList();
        }

        var allTargetComplete = targetPillars.All(pid => IsPillarGenuineComplete(updatedPillars, expectedCounts, pid));
        var allFiveOfficialComplete = PillarId.All.All(pid => IsPillarGenuineComplete(updatedPillars, expectedCounts, pid));
        var hasErrorOnlyPillar = PillarId.All.Any(pid => updatedPillars.ContainsKey(pid) && !IsPillarGenuineComplete(updatedPillars, expectedCounts, pid));
        var updatedIsComplete = (allTargetComplete && !hasErrorOnlyPillar) || (existingRunOnDisk.IsComplete && !hasErrorOnlyPillar);
        var updatedOfficial = existingRunOnDisk.SuiteProfile == SuiteProfileKind.OfficialFull && allFiveOfficialComplete;

        var updatedRun = new BenchmarkRunResult
        {
            RecordId = existingRunOnDisk.RecordId,
            RunId = existingRunOnDisk.RunId,
            ToolVersion = BenchmarkDefaults.ToolVersion,
            SuiteId = existingRunOnDisk.SuiteId,
            SuiteManifestSha256 = suite.ManifestSha256,
            SuiteProfile = existingRunOnDisk.SuiteProfile,
            IsComplete = updatedIsComplete,
            IsOfficialComparable = updatedOfficial,
            StartedAt = existingRunOnDisk.StartedAt,
            CompletedAt = updatedIsComplete && !existingRunOnDisk.IsComplete ? DateTimeOffset.UtcNow : existingRunOnDisk.CompletedAt,
            ModelId = existingRunOnDisk.ModelId,
            ModelIdentity = existingRunOnDisk.ModelIdentity,
            ServerMetadata = updatedServerMeta,
            Seed = existingRunOnDisk.Seed,
            OptionsSnapshot = resolvedSnapOpts,
            Pillars = updatedPillars,
            CompositeArithmeticBps = compositeArith,
            CompositeHarmonicBps = compositeHarm,
            CompositeWilsonLowerBps = wilsonLo,
            CompositeWilsonUpperBps = wilsonHi,
            RulerDiagnostics = mergedRuler.Diagnostics,
            CodeDiagnostics = existingRunOnDisk.CodeDiagnostics,
            BfclDiagnostics = existingRunOnDisk.BfclDiagnostics,
            OneShotDiagnostics = existingRunOnDisk.OneShotDiagnostics,
            BidiPerturbDiagnostics = existingRunOnDisk.BidiPerturbDiagnostics,
            AgenticDiagnostics = existingRunOnDisk.AgenticDiagnostics,
            AllItemsSorted = sortedItems,
            RunDirectory = existingRunOnDisk.RunDirectory,
            RunNotes = notes,
            ServerCrashCount = existingRunOnDisk.ServerCrashCount,
            ServerCrashRetriesUsed = existingRunOnDisk.ServerCrashRetriesUsed,
            RequeriedTaskCount = sortedItems.Count(i => i.RequeryCount > 0),
            TotalRequeryCount = sortedItems.Sum(i => i.RequeryCount),
            RequeryAuditLog = mergedRulerAuditLog,
            EffectiveReasoningLevel = existingRunOnDisk.EffectiveReasoningLevel
        };

        ReasoningAnalyticsCalculator.EnrichAndSummarize(updatedRun);
        var resolvedRunDir = !string.IsNullOrWhiteSpace(updatedRun.RunDirectory) ? updatedRun.RunDirectory : runDir;
        if (!string.IsNullOrWhiteSpace(resolvedRunDir) && Directory.Exists(resolvedRunDir))
        {
            ReportWriter.WriteRunArtifacts(updatedRun, resolvedRunDir);
        }

        var updatedRecord = ArchiveStore.ToArchivedRecord(updatedRun);
        ArchiveStore.SaveOrReplace(updatedRecord, paths.ArchiveRoot);

        var useSharedPoolRuler = string.IsNullOrWhiteSpace(endpointOptions.ArchiveDirectory)
                                 || BenchmarkPathResolver.SamePath(endpointOptions.ArchiveDirectory, paths.ArchiveRoot);
        if (useSharedPoolRuler)
        {
            ArchiveStore.MirrorRecordToRepositoryArchive(updatedRecord, paths, resolvedRunDir);
        }

        var archiveRecords = useSharedPoolRuler
            ? ArchiveStore.LoadAll(paths)
            : ArchiveStore.LoadFromDirectory(paths.ArchiveRoot);
        ComparisonHtmlWriter.WriteReports(archiveRecords, paths.ArchiveRoot);
        return updatedRecord;
    }

    public static async Task<ArchivedRunRecord> AugmentArchivedRunWithOneShotAsync(
        ArchivedRunRecord existingRecord,
        IReadOnlyList<string>? specificTaskIds,
        BenchmarkOptions endpointOptions,
        BenchmarkPathSet paths,
        Action<string>? progress = null,
        IProgress<ChatStreamDelta>? streamProgress = null,
        Action<PillarItemResult>? itemCompleted = null,
        CancellationToken cancellationToken = default,
        CancellationToken manualAbortToken = default)
    {
        ArgumentNullException.ThrowIfNull(existingRecord);
        ArgumentNullException.ThrowIfNull(endpointOptions);
        ArgumentNullException.ThrowIfNull(paths);

        var suite = SuiteManifestLoader.LoadOrThrow(paths.AssetRoot);
        var existingOneShotIds = existingRecord.Items
            .Where(i => string.Equals(i.PillarId, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(i.Status, "Error", StringComparison.OrdinalIgnoreCase))
            .Select(i => i.ItemId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var targetTaskIds = specificTaskIds is { Count: > 0 }
            ? specificTaskIds.Where(s => !string.IsNullOrWhiteSpace(s)).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : suite.OneShotRepo.Tasks.Select(t => t.Id).Where(id => !existingOneShotIds.Contains(id)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (targetTaskIds.Count == 0)
        {
            return existingRecord;
        }

        var runDir = OneShotArtifactStore.ResolveRunDirectory(existingRecord, paths);
        if (string.IsNullOrWhiteSpace(runDir))
        {
            var folderName = !string.IsNullOrWhiteSpace(existingRecord.RunId) ? existingRecord.RunId : existingRecord.RecordId;
            runDir = Path.Combine(paths.RunsRoot, folderName);
        }
        Directory.CreateDirectory(runDir);

        // Remove stale retired One-Shot task folders whose slug changed (e.g., OS-05_skategame_cpp20 -> OS-05_browser_os).
        var oneShotRootDir = OneShotArtifactStore.GetOneShotRootPath(runDir);
        if (Directory.Exists(oneShotRootDir))
        {
            foreach (var spec in suite.OneShotRepo.Tasks.Where(t => targetTaskIds.Contains(t.Id)))
            {
                var expectedFolderName = OneShotArtifactStore.GetTaskFolderName(spec.Id, spec.Slug);
                var prefix = TextUtil.SafeFileNamePart(spec.Id) + "_";
                foreach (var dir in Directory.EnumerateDirectories(oneShotRootDir))
                {
                    var name = Path.GetFileName(dir);
                    if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(name, expectedFolderName, StringComparison.OrdinalIgnoreCase))
                    {
                        CodeHybridEvaluator.DeleteDirectoryBestEffort(dir);
                    }
                }
            }
        }

        var toolchain = endpointOptions.ToolchainOverride
            ?? await ToolchainLocator.DiscoverAsync(validateVersions: true, cancellationToken: cancellationToken).ConfigureAwait(false);
        var normReason = ReasoningLevel.Normalize(existingRecord.EffectiveReasoningLevel);
        var augOptions = endpointOptions with
        {
            Model = !string.IsNullOrWhiteSpace(endpointOptions.Model) ? endpointOptions.Model : existingRecord.ModelId,
            SuiteProfile = SuiteProfileKind.OfficialFull,
            Seed = existingRecord.Seed,
            ReasoningEffort = normReason,
            DisableThinking = string.Equals(normReason, "off", StringComparison.Ordinal),
            ReasoningBudgetTokens = existingRecord.ReasoningBudgetTokens ?? endpointOptions.ReasoningBudgetTokens
        };

        var requestTimeout = augOptions.TimeoutSeconds > 0
            ? TimeSpan.FromSeconds(augOptions.TimeoutSeconds)
            : BenchmarkDefaults.OfficialRequestTimeout;
        using var client = new LlamaCppClient(requestTimeout, augOptions.HttpMessageHandler, augOptions.ServerApiKey);

        var evalRuntime = augOptions.PresetRuntime;
        if (augOptions.ProbeRuntime)
        {
            try
            {
                using var probe = new ServerRuntimeProbe(handler: augOptions.HttpMessageHandler, apiKey: augOptions.ServerApiKey);
                evalRuntime = await probe.ProbeAsync(
                    augOptions.ServerUrl,
                    augOptions.RuntimeOverride,
                    augOptions.PresetRuntime,
                    inspectLocalProcess: augOptions.HttpMessageHandler is null,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                evalRuntime ??= augOptions.PresetRuntime;
            }
        }

        if (evalRuntime is not null)
        {
            evalRuntime = ApplyRuntimeFallbacks(evalRuntime, augOptions);
        }

        var runResultJsonPath = Path.Combine(runDir, "run_result.json");
        BenchmarkRunResult? liveOneShotBaseRun = null;
        if (File.Exists(runResultJsonPath))
        {
            try
            {
                var baseJson = File.ReadAllText(runResultJsonPath, Encoding.UTF8);
                liveOneShotBaseRun = JsonSerializer.Deserialize<BenchmarkRunResult>(baseJson, AugmentJsonOptions);
            }
            catch
            {
                liveOneShotBaseRun = null;
            }
        }

        var priorOneShotItems = SnapshotPriorPillarItems(liveOneShotBaseRun, existingRecord, PillarId.OneShotRepo);
        var priorOneShotAuditLog = SnapshotPriorRequeryAuditLog(liveOneShotBaseRun, existingRecord);
        var liveOneShotAuditEntries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var liveOneShotItems = liveOneShotBaseRun?.Pillars.TryGetValue(PillarId.OneShotRepo, out var initOneShot) == true
            ? initOneShot.Items.ToList()
            : [];
        void OnOneShotTaskCompleted(PillarItemResult item)
        {
            var tracked = ApplyRequeryProvenance(item, priorOneShotItems, evalRuntime, existingRecord, out var auditEntry);
            if (!string.IsNullOrWhiteSpace(auditEntry))
            {
                liveOneShotAuditEntries[tracked.ItemId] = auditEntry;
            }

            UpsertItemById(liveOneShotItems, tracked);
            if (liveOneShotBaseRun is not null)
            {
                PersistAugmentTaskCheckpoint(
                    liveOneShotBaseRun,
                    suite,
                    PillarId.OneShotRepo,
                    liveOneShotItems,
                    evalRuntime,
                    runDir,
                    paths,
                    paths.ArchiveRoot,
                    endpointOptions.ArchiveDirectory,
                    MergeAuditLog(priorOneShotAuditLog, liveOneShotAuditEntries.Values));
            }

            itemCompleted?.Invoke(tracked);
        }

        var evalResult = await OneShotEvaluator.EvaluateAsync(
            suite.OneShotRepo,
            augOptions,
            client,
            toolchain,
            progress,
            streamProgress,
            cancellationToken,
            manualAbortToken,
            OnOneShotTaskCompleted,
            outputRunDirectory: runDir,
            taskIdFilter: targetTaskIds).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        manualAbortToken.ThrowIfCancellationRequested();

        var trackedOneShotItems = new List<PillarItemResult>(evalResult.Summary.Items.Count);
        var finalOneShotAuditEntries = new List<string>();
        foreach (var it in evalResult.Summary.Items)
        {
            var tracked = ApplyRequeryProvenance(it, priorOneShotItems, evalRuntime, existingRecord, out var auditEntry);
            trackedOneShotItems.Add(tracked);
            if (!string.IsNullOrWhiteSpace(auditEntry))
            {
                finalOneShotAuditEntries.Add(auditEntry);
            }
        }
        evalResult = evalResult with { Summary = evalResult.Summary with { Items = trackedOneShotItems } };
        var mergedOneShotAuditLog = MergeAuditLog(priorOneShotAuditLog, finalOneShotAuditEntries);

        var taskOrder = suite.OneShotRepo.Tasks
            .Select((t, idx) => (t.Id, idx))
            .ToDictionary(x => x.Id, x => x.idx, StringComparer.OrdinalIgnoreCase);

        var diskReviews = OneShotArtifactStore.LoadManualReviews(runDir);
        ArchivedRunRecord updatedRecord;

        if (File.Exists(runResultJsonPath))
        {
            var rawJson = File.ReadAllText(runResultJsonPath, Encoding.UTF8);
            var existingRun = JsonSerializer.Deserialize<BenchmarkRunResult>(rawJson, AugmentJsonOptions)
                ?? throw new InvalidDataException($"Could not deserialize '{runResultJsonPath}'.");

            var mergedById = new Dictionary<string, PillarItemResult>(StringComparer.OrdinalIgnoreCase);
            if (existingRun.Pillars.TryGetValue(PillarId.OneShotRepo, out var prevSummary))
            {
                foreach (var it in prevSummary.Items) mergedById[it.ItemId] = it;
            }
            foreach (var it in evalResult.Summary.Items)
            {
                mergedById[it.ItemId] = it;
            }

            var mergedItems = mergedById.Values
                .OrderBy(i => taskOrder.GetValueOrDefault(i.ItemId, int.MaxValue))
                .ThenBy(i => i.ItemId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var cleanPassCount = mergedItems.Count(i => i.Passed);
            var compiledCount = mergedItems.Count(i => i.Compiled);
            var negViolCount = mergedItems.Count(i => i.NegativeConstraintViolated);
            var pillarScoreBps = mergedItems.Count > 0
                ? FixedPointStats.RoundDivToEven(mergedItems.Sum(i => i.ScoreBps), mergedItems.Count)
                : 0L;
            var (wLo, wHi) = FixedPointStats.Wilson95Bps(cleanPassCount, mergedItems.Count);

            var mergedSummary = new PillarSummaryResult
            {
                PillarId = PillarId.OneShotRepo,
                DisplayName = PillarId.DisplayName(PillarId.OneShotRepo),
                ScoreBps = pillarScoreBps,
                WilsonLowerBps = wLo,
                WilsonUpperBps = wHi,
                ExecutedItems = mergedItems.Count,
                PassedItems = cleanPassCount,
                SkippedItems = 0,
                TotalItems = mergedItems.Count,
                DurationMs = mergedItems.Sum(i => i.DurationMs),
                Items = mergedItems
            };

            var mergedArtifacts = new Dictionary<string, OneShotArtifactRecord>(
                existingRun.OneShotDiagnostics?.Artifacts ?? new Dictionary<string, OneShotArtifactRecord>(),
                StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in evalResult.Diagnostics.Artifacts)
            {
                mergedArtifacts[k] = v;
            }

            var mergedReviews = new Dictionary<string, OneShotManualReview>(
                existingRun.OneShotDiagnostics?.ManualReviews ?? new Dictionary<string, OneShotManualReview>(),
                StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in diskReviews)
            {
                mergedReviews[k] = v;
            }

            var mergedTaskScores = mergedItems.ToDictionary(i => i.ItemId, i => i.ScoreBps, StringComparer.OrdinalIgnoreCase);
            var mergedDiag = new OneShotDiagnosticsSummary
            {
                PillarScoreBps = pillarScoreBps,
                CompiledCount = compiledCount,
                NegativeConstraintViolationCount = negViolCount,
                CleanPassCount = cleanPassCount,
                TotalItems = mergedItems.Count,
                TaskScoresBps = mergedTaskScores,
                Artifacts = mergedArtifacts,
                ManualReviews = mergedReviews
            }.WithRecalculatedScores();

            var updatedPillars = new Dictionary<string, PillarSummaryResult>(existingRun.Pillars, StringComparer.OrdinalIgnoreCase)
            {
                [PillarId.OneShotRepo] = mergedSummary
            };
            var compositeInputs = ResolveAugmentCompositeInputs(existingRun.SuiteProfile, updatedPillars);
            var compositeArith = ScoringKernel.ArithmeticCompositeBps(compositeInputs);
            var compositeHarm = ScoringKernel.HarmonicCompositeBps(compositeInputs);

            var totalExec = updatedPillars.Values.Sum(p => p.ExecutedItems);
            var totalPass = updatedPillars.Values.Sum(p => p.PassedItems);
            var (cWilsonLo, cWilsonHi) = FixedPointStats.Wilson95Bps(totalPass, totalExec);

            var sortedItems = new List<PillarItemResult>();
            foreach (var pid in PillarId.All)
            {
                if (updatedPillars.TryGetValue(pid, out var pSum))
                {
                    sortedItems.AddRange(pSum.Items);
                }
            }

            var notes = existingRun.RunNotes.ToList();
            var osRtVer = !string.IsNullOrWhiteSpace(evalRuntime?.EngineVersion)
                ? evalRuntime.EngineVersion
                : (!string.IsNullOrWhiteSpace(evalRuntime?.AutoTunerRuntimeId) ? evalRuntime.AutoTunerRuntimeId : null);
            var osRtBackend = !string.IsNullOrWhiteSpace(evalRuntime?.Backend) && evalRuntime.Backend != ServerRuntimeInfo.UnknownValue
                ? evalRuntime.Backend
                : existingRecord.Backend;
            var osRtDiff = osRtVer is not null && !string.Equals(osRtVer, existingRun.ServerMetadata.EngineVersion, StringComparison.OrdinalIgnoreCase)
                ? $" on runtime '{osRtVer}' ({osRtBackend})"
                : string.Empty;
            notes.Add($"Augmented One-Shot tasks [{string.Join(",", targetTaskIds.OrderBy(x => x))}]{osRtDiff} on {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC (Score={pillarScoreBps} bps).");

            var osExpectedCounts = ComputeExpectedCounts(suite, augOptions);
            var osResolvedSnapOpts = existingRun.OptionsSnapshot ?? augOptions;
            var osTargetPillars = ResolveEnabledPillars(osResolvedSnapOpts with { SuiteProfile = existingRun.SuiteProfile });
            if (osTargetPillars.Count == 0)
            {
                osTargetPillars = PillarId.All.ToList();
            }

            var allTargetComplete = osTargetCompleteCheck(osTargetPillars, updatedPillars, osExpectedCounts);
            var allFiveOfficialComplete = PillarId.All.All(pid => IsPillarGenuineComplete(updatedPillars, osExpectedCounts, pid));
            var hasErrorOnlyPillar = PillarId.All.Any(pid => updatedPillars.ContainsKey(pid) && !IsPillarGenuineComplete(updatedPillars, osExpectedCounts, pid));
            var updatedIsComplete = (allTargetComplete && !hasErrorOnlyPillar) || (existingRun.IsComplete && !hasErrorOnlyPillar);
            var updatedOfficial = existingRun.SuiteProfile == SuiteProfileKind.OfficialFull && allFiveOfficialComplete;

            static bool osTargetCompleteCheck(
                IReadOnlyList<string> targetList,
                IReadOnlyDictionary<string, PillarSummaryResult> map,
                IReadOnlyDictionary<string, int> expMap)
                => targetList.All(pid => IsPillarGenuineComplete(map, expMap, pid));
            var updatedRun = new BenchmarkRunResult
            {
                RecordId = existingRun.RecordId,
                RunId = existingRun.RunId,
                ToolVersion = BenchmarkDefaults.ToolVersion,
                SuiteId = existingRun.SuiteId,
                SuiteManifestSha256 = suite.ManifestSha256,
                SuiteProfile = existingRun.SuiteProfile,
                IsComplete = updatedIsComplete,
                IsOfficialComparable = updatedOfficial,
                StartedAt = existingRun.StartedAt,
                CompletedAt = updatedIsComplete && !existingRun.IsComplete ? DateTimeOffset.UtcNow : existingRun.CompletedAt,
                ModelId = existingRun.ModelId,
                ModelIdentity = existingRun.ModelIdentity,
                ServerMetadata = existingRun.ServerMetadata,
                Seed = existingRun.Seed,
                OptionsSnapshot = osResolvedSnapOpts,
                Pillars = updatedPillars,
                CompositeArithmeticBps = compositeArith,
                CompositeHarmonicBps = compositeHarm,
                CompositeWilsonLowerBps = cWilsonLo,
                CompositeWilsonUpperBps = cWilsonHi,
                RulerDiagnostics = existingRun.RulerDiagnostics,
                CodeDiagnostics = existingRun.CodeDiagnostics,
                BfclDiagnostics = existingRun.BfclDiagnostics,
                OneShotDiagnostics = mergedDiag,
                BidiPerturbDiagnostics = existingRun.BidiPerturbDiagnostics,
                AgenticDiagnostics = existingRun.AgenticDiagnostics,
                AllItemsSorted = sortedItems,
                RunDirectory = runDir,
                RunNotes = notes,
                ServerCrashCount = existingRun.ServerCrashCount,
                ServerCrashRetriesUsed = existingRun.ServerCrashRetriesUsed,
                RequeriedTaskCount = sortedItems.Count(i => i.RequeryCount > 0),
                TotalRequeryCount = sortedItems.Sum(i => i.RequeryCount),
                RequeryAuditLog = mergedOneShotAuditLog,
                EffectiveReasoningLevel = existingRun.EffectiveReasoningLevel
            };

            ReasoningAnalyticsCalculator.EnrichAndSummarize(updatedRun);
            ReportWriter.WriteRunArtifacts(updatedRun, runDir);
            updatedRecord = ArchiveStore.ToArchivedRecord(updatedRun);
        }
        else
        {
            var osDirectExpectedCounts = ComputeExpectedCounts(suite, augOptions);
            updatedRecord = BuildAugmentedOneShotArchiveRecordDirect(existingRecord, evalResult, suite.ManifestSha256, runDir, diskReviews, taskOrder, osDirectExpectedCounts, mergedOneShotAuditLog);
        }

        ArchiveStore.SaveOrReplace(updatedRecord, paths.ArchiveRoot);
        var useSharedPoolOneShot = string.IsNullOrWhiteSpace(endpointOptions.ArchiveDirectory)
                                   || BenchmarkPathResolver.SamePath(endpointOptions.ArchiveDirectory, paths.ArchiveRoot);
        if (useSharedPoolOneShot)
        {
            ArchiveStore.MirrorRecordToRepositoryArchive(updatedRecord, paths, runDir);
        }

        var archiveRecords = useSharedPoolOneShot
            ? ArchiveStore.LoadAll(paths)
            : ArchiveStore.LoadFromDirectory(paths.ArchiveRoot);
        ComparisonHtmlWriter.WriteReports(archiveRecords, paths.ArchiveRoot);
        return updatedRecord;
    }

    /// <summary>
    /// Re-evaluates already-saved One-Shot artifacts on disk offline (zero LLM calls) using the
    /// current verifiers, preserving original generation telemetry and <see cref="PillarItemResult.RequeryCount"/>.
    /// </summary>
    public static async Task<ArchivedRunRecord> RescoreSavedOneShotTasksAsync(
        ArchivedRunRecord existingRecord,
        IReadOnlyCollection<string>? specificTaskIds,
        BenchmarkPathSet paths,
        Action<string>? progress = null,
        Action<PillarItemResult>? itemCompleted = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(existingRecord);
        ArgumentNullException.ThrowIfNull(paths);

        var validation = SuiteManifestLoader.LoadAndValidate(paths.AssetRoot);
        if (!validation.IsValid || validation.LoadedSuite is null)
        {
            throw new InvalidOperationException("Suite manifest validation failed: " + string.Join("; ", validation.Errors));
        }

        var suite = validation.LoadedSuite;
        var runDir = OneShotArtifactStore.ResolveRunDirectory(existingRecord, paths);
        if (string.IsNullOrWhiteSpace(runDir) || !Directory.Exists(runDir))
        {
            throw new DirectoryNotFoundException($"Could not locate run directory for record '{existingRecord.RecordId}'.");
        }

        var runResultJsonPath = Path.Combine(runDir, "run_result.json");
        if (!File.Exists(runResultJsonPath))
        {
            throw new FileNotFoundException($"Saved run_result.json not found at '{runResultJsonPath}'.", runResultJsonPath);
        }

        var rawJson = File.ReadAllText(runResultJsonPath, Encoding.UTF8);
        var existingRun = JsonSerializer.Deserialize<BenchmarkRunResult>(rawJson, AugmentJsonOptions)
            ?? throw new InvalidDataException($"Could not deserialize '{runResultJsonPath}'.");

        var targetIds = specificTaskIds is { Count: > 0 }
            ? specificTaskIds.Where(s => !string.IsNullOrWhiteSpace(s)).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : suite.OneShotRepo.Tasks.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var toolchain = await ToolchainLocator.DiscoverAsync(validateVersions: true, cancellationToken: cancellationToken).ConfigureAwait(false);
        var mergedById = new Dictionary<string, PillarItemResult>(StringComparer.OrdinalIgnoreCase);
        if (existingRun.Pillars.TryGetValue(PillarId.OneShotRepo, out var prevSummary))
        {
            foreach (var it in prevSummary.Items) mergedById[it.ItemId] = it;
        }

        var mergedArtifacts = new Dictionary<string, OneShotArtifactRecord>(
            existingRun.OneShotDiagnostics?.Artifacts ?? new Dictionary<string, OneShotArtifactRecord>(),
            StringComparer.OrdinalIgnoreCase);

        var rescoredIds = new List<string>();
        foreach (var spec in suite.OneShotRepo.Tasks.Where(t => targetIds.Contains(t.Id)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!mergedById.TryGetValue(spec.Id, out var prevItem))
            {
                continue;
            }

            var taskDir = OneShotArtifactStore.GetTaskFolderPath(runDir, spec.Id, spec.Slug);
            string artifactInput;
            if (string.Equals(spec.ArtifactType, "multifile_html", StringComparison.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(taskDir))
                {
                    throw new DirectoryNotFoundException($"Saved multi-file artifact directory missing: '{taskDir}'.");
                }
                artifactInput = taskDir;
            }
            else
            {
                var entryFile = string.Equals(spec.ArtifactType, "cpp20_win32", StringComparison.OrdinalIgnoreCase)
                    ? Path.Combine(taskDir, "skategame.cpp")
                    : Path.Combine(taskDir, "index.html");
                if (!File.Exists(entryFile))
                {
                    throw new FileNotFoundException($"Saved artifact entry file missing: '{entryFile}'.", entryFile);
                }
                artifactInput = File.ReadAllText(entryFile, Encoding.UTF8);
            }

            progress?.Invoke($"Re-scoring saved {spec.Id} ({spec.Slug}) offline...");
            var eval = await OneShotEvaluator.EvaluateExtractedArtifactAsync(
                spec,
                artifactInput,
                toolchain,
                artifactSaveDirectory: taskDir,
                ct: cancellationToken).ConfigureAwait(false);

            var status = eval.Passed
                ? "Passed"
                : eval.ScoreBps > 0
                    ? "Partial"
                    : "Failed";

            var mergedMeta = new Dictionary<string, string>(prevItem.Metadata, StringComparer.OrdinalIgnoreCase);
            foreach (var (mk, mv) in eval.Metadata)
            {
                mergedMeta[mk] = mv;
            }
            mergedMeta["offlineRescoredAtUtc"] = DateTimeOffset.UtcNow.ToString("O");

            var updatedItem = prevItem with
            {
                Category = spec.ArtifactType,
                SubCategory = spec.Slug,
                ScoreBps = eval.ScoreBps,
                Passed = eval.Passed,
                Status = status,
                Compiled = eval.Compiled,
                PassedAssertions = eval.PassedChecks,
                TotalAssertions = eval.TotalChecks,
                NegativeConstraintViolated = eval.NegativeConstraintViolated,
                VerificationLog = eval.VerificationLog,
                Metadata = mergedMeta
            };

            mergedById[spec.Id] = updatedItem;
            mergedArtifacts[spec.Id] = OneShotArtifactStore.BuildArtifactRecord(spec, runDir, taskDir, eval.CheckBreakdown);
            rescoredIds.Add(spec.Id);
            itemCompleted?.Invoke(updatedItem);
        }

        if (rescoredIds.Count == 0)
        {
            return existingRecord;
        }

        var taskOrder = suite.OneShotRepo.Tasks
            .Select((t, idx) => (t.Id, idx))
            .ToDictionary(x => x.Id, x => x.idx, StringComparer.OrdinalIgnoreCase);

        var mergedItems = mergedById.Values
            .OrderBy(i => taskOrder.GetValueOrDefault(i.ItemId, int.MaxValue))
            .ThenBy(i => i.ItemId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var cleanPassCount = mergedItems.Count(i => i.Passed);
        var compiledCount = mergedItems.Count(i => i.Compiled);
        var negViolCount = mergedItems.Count(i => i.NegativeConstraintViolated);
        var pillarScoreBps = mergedItems.Count > 0
            ? FixedPointStats.RoundDivToEven(mergedItems.Sum(i => i.ScoreBps), mergedItems.Count)
            : 0L;
        var (wLo, wHi) = FixedPointStats.Wilson95Bps(cleanPassCount, mergedItems.Count);

        var mergedSummary = new PillarSummaryResult
        {
            PillarId = PillarId.OneShotRepo,
            DisplayName = PillarId.DisplayName(PillarId.OneShotRepo),
            ScoreBps = pillarScoreBps,
            WilsonLowerBps = wLo,
            WilsonUpperBps = wHi,
            ExecutedItems = mergedItems.Count,
            PassedItems = cleanPassCount,
            SkippedItems = 0,
            TotalItems = mergedItems.Count,
            DurationMs = mergedItems.Sum(i => i.DurationMs),
            Items = mergedItems
        };

        var diskReviews = OneShotArtifactStore.LoadManualReviews(runDir);
        var mergedReviews = new Dictionary<string, OneShotManualReview>(
            existingRun.OneShotDiagnostics?.ManualReviews ?? new Dictionary<string, OneShotManualReview>(),
            StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in diskReviews)
        {
            mergedReviews[k] = v;
        }

        var mergedDiag = new OneShotDiagnosticsSummary
        {
            PillarScoreBps = pillarScoreBps,
            CompiledCount = compiledCount,
            NegativeConstraintViolationCount = negViolCount,
            CleanPassCount = cleanPassCount,
            TotalItems = mergedItems.Count,
            TaskScoresBps = mergedItems.ToDictionary(i => i.ItemId, i => i.ScoreBps, StringComparer.OrdinalIgnoreCase),
            Artifacts = mergedArtifacts,
            ManualReviews = mergedReviews
        }.WithRecalculatedScores();

        var updatedPillars = new Dictionary<string, PillarSummaryResult>(existingRun.Pillars, StringComparer.OrdinalIgnoreCase)
        {
            [PillarId.OneShotRepo] = mergedSummary
        };
        var compositeInputs = ResolveAugmentCompositeInputs(existingRun.SuiteProfile, updatedPillars);
        var compositeArith = ScoringKernel.ArithmeticCompositeBps(compositeInputs);
        var compositeHarm = ScoringKernel.HarmonicCompositeBps(compositeInputs);

        var totalExec = updatedPillars.Values.Sum(p => p.ExecutedItems);
        var totalPass = updatedPillars.Values.Sum(p => p.PassedItems);
        var (cWilsonLo, cWilsonHi) = FixedPointStats.Wilson95Bps(totalPass, totalExec);

        var sortedItems = new List<PillarItemResult>();
        foreach (var pid in PillarId.All)
        {
            if (updatedPillars.TryGetValue(pid, out var pSum))
            {
                sortedItems.AddRange(pSum.Items);
            }
        }

        var notes = existingRun.RunNotes.ToList();
        notes.Add($"Rescored saved One-Shot artifact(s) [{string.Join(",", rescoredIds)}] offline (zero LLM calls, Score={pillarScoreBps} bps) on {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC.");

        var updatedRun = new BenchmarkRunResult
        {
            RecordId = existingRun.RecordId,
            RunId = existingRun.RunId,
            ToolVersion = BenchmarkDefaults.ToolVersion,
            SuiteId = existingRun.SuiteId,
            SuiteManifestSha256 = suite.ManifestSha256,
            SuiteProfile = existingRun.SuiteProfile,
            IsComplete = existingRun.IsComplete,
            IsOfficialComparable = existingRun.IsOfficialComparable,
            StartedAt = existingRun.StartedAt,
            CompletedAt = existingRun.CompletedAt,
            ModelId = existingRun.ModelId,
            ModelIdentity = existingRun.ModelIdentity,
            ServerMetadata = existingRun.ServerMetadata,
            Seed = existingRun.Seed,
            OptionsSnapshot = existingRun.OptionsSnapshot,
            Pillars = updatedPillars,
            CompositeArithmeticBps = compositeArith,
            CompositeHarmonicBps = compositeHarm,
            CompositeWilsonLowerBps = cWilsonLo,
            CompositeWilsonUpperBps = cWilsonHi,
            RulerDiagnostics = existingRun.RulerDiagnostics,
            CodeDiagnostics = existingRun.CodeDiagnostics,
            BfclDiagnostics = existingRun.BfclDiagnostics,
            OneShotDiagnostics = mergedDiag,
            BidiPerturbDiagnostics = existingRun.BidiPerturbDiagnostics,
            AgenticDiagnostics = existingRun.AgenticDiagnostics,
            AllItemsSorted = sortedItems,
            RunDirectory = runDir,
            RunNotes = notes,
            ServerCrashCount = existingRun.ServerCrashCount,
            ServerCrashRetriesUsed = existingRun.ServerCrashRetriesUsed,
            RequeriedTaskCount = sortedItems.Count(i => i.RequeryCount > 0),
            TotalRequeryCount = sortedItems.Sum(i => i.RequeryCount),
            RequeryAuditLog = existingRun.RequeryAuditLog.ToList(),
            EffectiveReasoningLevel = existingRun.EffectiveReasoningLevel
        };

        ReasoningAnalyticsCalculator.EnrichAndSummarize(updatedRun);
        ReportWriter.WriteRunArtifacts(updatedRun, runDir);
        var updatedRecord = ArchiveStore.ToArchivedRecord(updatedRun);
        ArchiveStore.SaveOrReplace(updatedRecord, paths.ArchiveRoot);
        ArchiveStore.MirrorRecordToRepositoryArchive(updatedRecord, paths, runDir);
        ComparisonHtmlWriter.WriteReports(ArchiveStore.LoadAll(paths), paths.ArchiveRoot);
        return updatedRecord;
    }

    /// <summary>
    /// Rebuilds the offline interactive HTML Workbenches (<c>index.html</c>) and headless <c>preview.png</c>
    /// thumbnails for saved Agentic Harness tasks (<c>AG-01</c>.. <c>AG-04</c>) without re-querying any LLM
    /// or altering scores.
    /// </summary>
    public static async Task<ArchivedRunRecord> RebuildSavedAgenticWorkbenchesAsync(
        ArchivedRunRecord existingRecord,
        IReadOnlyCollection<string>? specificTaskIds,
        BenchmarkPathSet paths,
        Action<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(existingRecord);
        ArgumentNullException.ThrowIfNull(paths);

        var validation = SuiteManifestLoader.LoadAndValidate(paths.AssetRoot);
        if (!validation.IsValid || validation.LoadedSuite is null)
        {
            throw new InvalidOperationException("Suite manifest validation failed: " + string.Join("; ", validation.Errors));
        }

        var suite = validation.LoadedSuite;
        var runDir = OneShotArtifactStore.ResolveRunDirectory(existingRecord, paths);
        if (string.IsNullOrWhiteSpace(runDir) || !Directory.Exists(runDir))
        {
            throw new DirectoryNotFoundException($"Could not locate run directory for record '{existingRecord.RecordId}'.");
        }

        var runResultJsonPath = Path.Combine(runDir, "run_result.json");
        if (!File.Exists(runResultJsonPath))
        {
            throw new FileNotFoundException($"Saved run_result.json not found at '{runResultJsonPath}'.", runResultJsonPath);
        }

        var rawJson = File.ReadAllText(runResultJsonPath, Encoding.UTF8);
        var existingRun = JsonSerializer.Deserialize<BenchmarkRunResult>(rawJson, AugmentJsonOptions)
            ?? throw new InvalidDataException($"Could not deserialize '{runResultJsonPath}'.");

        var targetIds = specificTaskIds is { Count: > 0 }
            ? specificTaskIds.Where(s => !string.IsNullOrWhiteSpace(s)).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : suite.AgenticHarness.Tasks.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var toolchain = await ToolchainLocator.DiscoverAsync(validateVersions: true, cancellationToken: cancellationToken).ConfigureAwait(false);
        var itemsById = existingRun.Pillars.TryGetValue(PillarId.AgenticHarness, out var agSummary)
            ? agSummary.Items.ToDictionary(i => i.ItemId, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, PillarItemResult>(StringComparer.OrdinalIgnoreCase);

        static int ParseIntMeta(IReadOnlyDictionary<string, string> meta, string key, int fallback = 0)
            => meta.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;
        static bool ParseBoolMeta(IReadOnlyDictionary<string, string> meta, string key)
            => meta.TryGetValue(key, out var v) && bool.TryParse(v, out var b) && b;

        foreach (var spec in suite.AgenticHarness.Tasks.Where(t => targetIds.Contains(t.Id)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!itemsById.TryGetValue(spec.Id, out var prevItem))
            {
                continue;
            }

            var taskDir = OneShotArtifactStore.GetAgenticTaskFolderPath(runDir, spec.Id, spec.Slug);
            var wsDir = Path.Combine(taskDir, "workspace");
            if (!Directory.Exists(taskDir))
            {
                continue;
            }

            var meta = prevItem.Metadata;
            var selfVerified = ParseBoolMeta(meta, "selfVerified");
            var selfRepaired = ParseBoolMeta(meta, "selfRepaired");
            var turnsUsed = ParseIntMeta(meta, "turnsUsed");
            var toolCallsExecuted = ParseIntMeta(meta, "toolCalls", ParseIntMeta(meta, "toolCallsExecuted"));

            string[] workerFiles = meta.TryGetValue("workerWrittenFiles", out var wfCsv) && !string.IsNullOrWhiteSpace(wfCsv)
                ? wfCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : Array.Empty<string>();

            AgenticSwarmSummary? swarmSummary = null;
            if (string.Equals(spec.Mode, "swarm", StringComparison.OrdinalIgnoreCase))
            {
                var diag = existingRun.AgenticDiagnostics;
                swarmSummary = new AgenticSwarmSummary
                {
                    RequestedParallelSlots = spec.MaxParallelWorkers,
                    ActiveParallelSlots = diag?.SwarmActiveParallelSlots > 0 ? diag.SwarmActiveParallelSlots : ParseIntMeta(meta, "activeParallelSlots", spec.MaxParallelWorkers),
                    WorkersSpawned = diag?.SwarmMaxWorkersSpawned > 0 ? diag.SwarmMaxWorkersSpawned : ParseIntMeta(meta, "workersSpawned"),
                    WorkersSucceeded = ParseIntMeta(meta, "workersSucceeded", diag?.SwarmMaxWorkersSpawned ?? 0),
                    MaxConcurrentWorkers = ParseIntMeta(meta, "maxConcurrentWorkers", diag?.SwarmMaxWorkersSpawned ?? 0),
                    ConcurrencyFactor = diag?.SwarmConcurrencyFactor ?? 0,
                    AggregateGenTokPerSec = diag?.SwarmAggregateGenTokPerSec
                };
            }

            progress?.Invoke($"Rebuilding offline workbench for {spec.Id} ({spec.Slug})...");
            var oracleStub = new AgenticOracleEvaluation(
                prevItem.Compiled,
                prevItem.NegativeConstraintViolated,
                prevItem.ScoreBps,
                prevItem.PassedAssertions,
                prevItem.TotalAssertions,
                CheckBreakdown: null!,
                prevItem.VerificationLog,
                meta);

            await AgenticWorkbenchBuilder.BuildAndCapturePreviewAsync(
                spec,
                taskDir,
                wsDir,
                toolchain,
                oracleStub,
                prevItem.ScoreBps,
                selfVerified,
                selfRepaired,
                turnsUsed,
                toolCallsExecuted,
                swarmSummary,
                workerFiles,
                cancellationToken).ConfigureAwait(false);
        }

        ArchiveStore.MirrorRecordToRepositoryArchive(existingRecord, paths, runDir);
        ComparisonHtmlWriter.WriteReports(ArchiveStore.LoadAll(paths), paths.ArchiveRoot);
        return existingRecord;
    }

    private static ArchivedRunRecord BuildAugmentedOneShotArchiveRecordDirect(
        ArchivedRunRecord existing,
        OneShotEvaluationResult evalResult,
        string manifestSha,
        string runDir,
        Dictionary<string, OneShotManualReview> diskReviews,
        Dictionary<string, int> taskOrder,
        IReadOnlyDictionary<string, int> expectedCounts,
        List<string> requeryAuditLog)
    {
        var mergedItemsById = existing.Items
            .Where(i => string.Equals(i.PillarId, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(i => i.ItemId, StringComparer.OrdinalIgnoreCase);

        foreach (var item in evalResult.Summary.Items)
        {
            mergedItemsById[item.ItemId] = new ArchivedItemScore
            {
                ItemId = item.ItemId,
                PillarId = item.PillarId,
                Category = item.Category,
                SubCategory = item.SubCategory,
                Tier = item.Tier,
                ScoreBps = item.ScoreBps,
                Passed = item.Passed,
                Status = item.Status,
                SkippedDueToContextLimit = item.SkippedDueToContextLimit,
                DurationMs = item.DurationMs,
                PromptTokens = item.PromptTokens,
                CompletionTokens = item.CompletionTokens,
                ThinkingChars = item.ThinkingChars,
                EstimatedThinkingTokens = item.EstimatedThinkingTokens,
                EstimatedAnswerTokens = item.EstimatedAnswerTokens,
                ThinkingLoopDetected = item.ThinkingLoopDetected,
                TruncatedInThinking = item.TruncatedInThinking,
                GenTokPerSec = item.GenTokPerSec,
                PrefillTokPerSec = item.PrefillTokPerSec,
                RequeryCount = item.RequeryCount,
                RequeryNote = item.RequeryNote
            };
        }

        var mergedOneShotItems = mergedItemsById.Values
            .OrderBy(i => taskOrder.GetValueOrDefault(i.ItemId, int.MaxValue))
            .ThenBy(i => i.ItemId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var passedCount = mergedOneShotItems.Count(i => i.Passed);
        var pillarScoreBps = mergedOneShotItems.Count > 0
            ? FixedPointStats.RoundDivToEven(mergedOneShotItems.Sum(i => i.ScoreBps), mergedOneShotItems.Count)
            : 0L;
        var (wLo, wHi) = FixedPointStats.Wilson95Bps(passedCount, mergedOneShotItems.Count);

        var snapshots = new Dictionary<string, PillarScoreSnapshot>(existing.PillarScores, StringComparer.OrdinalIgnoreCase)
        {
            [PillarId.OneShotRepo] = new PillarScoreSnapshot
            {
                PillarId = PillarId.OneShotRepo,
                DisplayName = PillarId.DisplayName(PillarId.OneShotRepo),
                ScoreBps = pillarScoreBps,
                WilsonLowerBps = wLo,
                WilsonUpperBps = wHi,
                ExecutedItems = mergedOneShotItems.Count,
                PassedItems = passedCount,
                SkippedItems = 0,
                TotalItems = mergedOneShotItems.Count,
                DurationMs = mergedOneShotItems.Sum(i => i.DurationMs)
            }
        };

        var compositeInputs = (existing.SuiteProfile == SuiteProfileKind.OfficialFull || PillarId.All.All(snapshots.ContainsKey))
            ? PillarId.All.Select(pid => snapshots.TryGetValue(pid, out var p) ? p.ScoreBps : 0L).ToList()
            : PillarId.All.Where(snapshots.ContainsKey).Select(pid => snapshots[pid].ScoreBps).ToList();

        var compArith = ScoringKernel.ArithmeticCompositeBps(compositeInputs);
        var compHarm = ScoringKernel.HarmonicCompositeBps(compositeInputs);

        var allItems = existing.Items
            .Where(i => !string.Equals(i.PillarId, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase))
            .ToList();
        allItems.AddRange(mergedOneShotItems);

        var executed = allItems.Where(i => !i.SkippedDueToContextLimit).ToList();
        var (cWLo, cWHi) = FixedPointStats.Wilson95Bps(executed.Count(i => i.Passed), executed.Count);

        var mergedArtifacts = new Dictionary<string, OneShotArtifactRecord>(
            existing.OneShotDiagnostics?.Artifacts ?? new Dictionary<string, OneShotArtifactRecord>(),
            StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in evalResult.Diagnostics.Artifacts) mergedArtifacts[k] = v;

        var mergedReviews = new Dictionary<string, OneShotManualReview>(
            existing.OneShotDiagnostics?.ManualReviews ?? new Dictionary<string, OneShotManualReview>(),
            StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in diskReviews) mergedReviews[k] = v;

        var mergedDiag = new OneShotDiagnosticsSummary
        {
            PillarScoreBps = pillarScoreBps,
            CompiledCount = Math.Max(existing.OneShotDiagnostics?.CompiledCount ?? 0, evalResult.Diagnostics.CompiledCount),
            NegativeConstraintViolationCount = (existing.OneShotDiagnostics?.NegativeConstraintViolationCount ?? 0) + evalResult.Diagnostics.NegativeConstraintViolationCount,
            CleanPassCount = passedCount,
            TotalItems = mergedOneShotItems.Count,
            TaskScoresBps = mergedOneShotItems.ToDictionary(i => i.ItemId, i => i.ScoreBps, StringComparer.OrdinalIgnoreCase),
            Artifacts = mergedArtifacts,
            ManualReviews = mergedReviews
        }.WithRecalculatedScores();

        var allGenuineComplete = PillarId.All.All(pid => IsSnapshotGenuineComplete(snapshots, allItems, expectedCounts, pid));
        var hasErrorOnlyPillar = PillarId.All.Any(pid => snapshots.ContainsKey(pid) && !IsSnapshotGenuineComplete(snapshots, allItems, expectedCounts, pid));
        var updatedIsComplete = allGenuineComplete || (existing.IsComplete && !hasErrorOnlyPillar);
        var updatedOfficial = existing.SuiteProfile == SuiteProfileKind.OfficialFull && allGenuineComplete;

        return existing with
        {
            SuiteManifestSha256 = manifestSha,
            RunDirectory = runDir,
            IsComplete = updatedIsComplete,
            IsOfficialComparable = updatedOfficial,
            CompletedAt = updatedIsComplete && !existing.IsComplete ? DateTimeOffset.UtcNow : existing.CompletedAt,
            CompositeArithmeticBps = compArith,
            CompositeHarmonicBps = compHarm,
            CompositeWilsonLowerBps = cWLo,
            CompositeWilsonUpperBps = cWHi,
            PillarScores = snapshots,
            OneShotDiagnostics = mergedDiag,
            RequeriedTaskCount = allItems.Count(i => i.RequeryCount > 0),
            TotalRequeryCount = allItems.Sum(i => i.RequeryCount),
            RequeryAuditLog = requeryAuditLog,
            Items = allItems
        };
    }

    public static async Task<ArchivedRunRecord> AugmentArchivedRunWithAgenticAsync(
        ArchivedRunRecord existingRecord,
        IReadOnlyList<string>? specificTaskIds,
        BenchmarkOptions endpointOptions,
        BenchmarkPathSet paths,
        Action<string>? progress = null,
        IProgress<ChatStreamDelta>? streamProgress = null,
        Action<PillarItemResult>? itemCompleted = null,
        CancellationToken cancellationToken = default,
        CancellationToken manualAbortToken = default)
    {
        ArgumentNullException.ThrowIfNull(existingRecord);
        ArgumentNullException.ThrowIfNull(endpointOptions);
        ArgumentNullException.ThrowIfNull(paths);

        var suite = SuiteManifestLoader.LoadOrThrow(paths.AssetRoot);
        var existingAgIds = existingRecord.Items
            .Where(i => string.Equals(i.PillarId, PillarId.AgenticHarness, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(i.Status, "Error", StringComparison.OrdinalIgnoreCase))
            .Select(i => i.ItemId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var targetTaskIds = specificTaskIds is { Count: > 0 }
            ? specificTaskIds.Where(s => !string.IsNullOrWhiteSpace(s)).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : suite.AgenticHarness.Tasks.Select(t => t.Id).Where(id => !existingAgIds.Contains(id)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (targetTaskIds.Count == 0)
        {
            return existingRecord;
        }

        var runDir = OneShotArtifactStore.ResolveRunDirectory(existingRecord, paths);
        if (string.IsNullOrWhiteSpace(runDir))
        {
            var folderName = !string.IsNullOrWhiteSpace(existingRecord.RunId) ? existingRecord.RunId : existingRecord.RecordId;
            runDir = Path.Combine(paths.RunsRoot, folderName);
        }
        Directory.CreateDirectory(runDir);

        var toolchain = endpointOptions.ToolchainOverride
            ?? await ToolchainLocator.DiscoverAsync(validateVersions: true, cancellationToken: cancellationToken).ConfigureAwait(false);
        var normReason = ReasoningLevel.Normalize(existingRecord.EffectiveReasoningLevel);
        var augOptions = endpointOptions with
        {
            Model = !string.IsNullOrWhiteSpace(endpointOptions.Model) ? endpointOptions.Model : existingRecord.ModelId,
            SuiteProfile = existingRecord.SuiteProfile,
            Seed = existingRecord.Seed,
            ReasoningEffort = normReason,
            DisableThinking = string.Equals(normReason, "off", StringComparison.Ordinal),
            ReasoningBudgetTokens = existingRecord.ReasoningBudgetTokens ?? endpointOptions.ReasoningBudgetTokens
        };

        var requestTimeout = augOptions.TimeoutSeconds > 0
            ? TimeSpan.FromSeconds(augOptions.TimeoutSeconds)
            : BenchmarkDefaults.OfficialRequestTimeout;
        using var client = new LlamaCppClient(requestTimeout, augOptions.HttpMessageHandler, augOptions.ServerApiKey);

        var evalRuntime = augOptions.PresetRuntime;
        if (augOptions.ProbeRuntime)
        {
            try
            {
                using var probe = new ServerRuntimeProbe(handler: augOptions.HttpMessageHandler, apiKey: augOptions.ServerApiKey);
                evalRuntime = await probe.ProbeAsync(
                    augOptions.ServerUrl,
                    augOptions.RuntimeOverride,
                    augOptions.PresetRuntime,
                    inspectLocalProcess: augOptions.HttpMessageHandler is null,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                evalRuntime ??= augOptions.PresetRuntime;
            }
        }
        if (evalRuntime is not null)
        {
            evalRuntime = ApplyRuntimeFallbacks(evalRuntime, augOptions);
        }

        var runResultJsonPath = Path.Combine(runDir, "run_result.json");
        BenchmarkRunResult? existingRun = null;
        if (File.Exists(runResultJsonPath))
        {
            try
            {
                existingRun = JsonSerializer.Deserialize<BenchmarkRunResult>(File.ReadAllText(runResultJsonPath, Encoding.UTF8), AugmentJsonOptions);
            }
            catch
            {
                existingRun = null;
            }
        }

        var priorAgItems = SnapshotPriorPillarItems(existingRun, existingRecord, PillarId.AgenticHarness);
        var priorAuditLog = SnapshotPriorRequeryAuditLog(existingRun, existingRecord);
        var liveAuditEntries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var liveAgItems = existingRun?.Pillars.TryGetValue(PillarId.AgenticHarness, out var initAg) == true
            ? initAg.Items.ToList()
            : [];
        void OnAgTaskCompleted(PillarItemResult item)
        {
            var tracked = ApplyRequeryProvenance(item, priorAgItems, evalRuntime, existingRecord, out var auditEntry);
            if (!string.IsNullOrWhiteSpace(auditEntry))
            {
                liveAuditEntries[tracked.ItemId] = auditEntry;
            }
            UpsertItemById(liveAgItems, tracked);
            if (existingRun is not null)
            {
                PersistAugmentTaskCheckpoint(
                    existingRun,
                    suite,
                    PillarId.AgenticHarness,
                    liveAgItems,
                    evalRuntime,
                    runDir,
                    paths,
                    paths.ArchiveRoot,
                    endpointOptions.ArchiveDirectory,
                    MergeAuditLog(priorAuditLog, liveAuditEntries.Values));
            }
            itemCompleted?.Invoke(tracked);
        }

        var evalResult = await AgenticHarnessEvaluator.EvaluateAsync(
            suite.AgenticHarness,
            augOptions,
            client,
            toolchain,
            progress,
            streamProgress,
            cancellationToken,
            manualAbortToken,
            OnAgTaskCompleted,
            outputRunDirectory: runDir,
            taskIdFilter: targetTaskIds).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        manualAbortToken.ThrowIfCancellationRequested();

        var trackedNewItems = new List<PillarItemResult>(evalResult.Summary.Items.Count);
        var finalAuditEntries = new List<string>();
        foreach (var item in evalResult.Summary.Items)
        {
            var tracked = ApplyRequeryProvenance(item, priorAgItems, evalRuntime, existingRecord, out var auditEntry);
            trackedNewItems.Add(tracked);
            if (!string.IsNullOrWhiteSpace(auditEntry)) finalAuditEntries.Add(auditEntry);
        }
        var mergedAuditLog = MergeAuditLog(priorAuditLog, finalAuditEntries);

        var taskOrder = suite.AgenticHarness.Tasks
            .Select((t, i) => (t.Id, i))
            .ToDictionary(x => x.Id, x => x.i, StringComparer.OrdinalIgnoreCase);
        var diskReviews = OneShotArtifactStore.LoadAgenticManualReviews(runDir);

        var mergedDetailsById = (existingRun?.AgenticDiagnostics?.Tasks ?? existingRecord.AgenticDiagnostics?.Tasks ?? Array.Empty<AgenticTaskDetail>())
            .ToDictionary(d => d.TaskId, StringComparer.OrdinalIgnoreCase);
        foreach (var d in evalResult.Diagnostics.Tasks) mergedDetailsById[d.TaskId] = d;
        var mergedDetails = mergedDetailsById.Values
            .OrderBy(d => taskOrder.GetValueOrDefault(d.TaskId, int.MaxValue))
            .ThenBy(d => d.TaskId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var mergedArtifacts = new Dictionary<string, AgenticArtifactRecord>(
            existingRun?.AgenticDiagnostics?.Artifacts ?? existingRecord.AgenticDiagnostics?.Artifacts ?? new Dictionary<string, AgenticArtifactRecord>(),
            StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in evalResult.Diagnostics.Artifacts) mergedArtifacts[k] = v;

        var mergedReviews = new Dictionary<string, OneShotManualReview>(
            existingRun?.AgenticDiagnostics?.ManualReviews ?? existingRecord.AgenticDiagnostics?.ManualReviews ?? new Dictionary<string, OneShotManualReview>(),
            StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in diskReviews) mergedReviews[k] = v;

        var mergedOutcomes = mergedDetails
            .Select(d => new AgenticTaskOutcome(
                BidiPerturbEvaluator.ParseTierNumber(d.Tier),
                d.Compiled,
                d.SelfVerified,
                d.NegativeConstraintViolated,
                d.ChecksBps))
            .ToList();

        ArchivedRunRecord updatedRecord;
        if (existingRun is not null)
        {
            var mergedItemsById = existingRun.Pillars.TryGetValue(PillarId.AgenticHarness, out var prevAgPillar)
                ? prevAgPillar.Items.ToDictionary(i => i.ItemId, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, PillarItemResult>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in trackedNewItems) mergedItemsById[item.ItemId] = item;
            var mergedItems = mergedItemsById.Values
                .OrderBy(i => taskOrder.GetValueOrDefault(i.ItemId, int.MaxValue))
                .ThenBy(i => i.ItemId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var mergedTaskScores = mergedItems.ToDictionary(i => i.ItemId, i => i.ScoreBps, StringComparer.OrdinalIgnoreCase);
            var rebuilt = AgenticHarnessEvaluator.BuildSummaryAndDiagnostics(
                mergedItems,
                mergedOutcomes,
                mergedDetails,
                mergedTaskScores,
                mergedArtifacts,
                mergedItems.Sum(i => i.DurationMs));
            var mergedDiag = (rebuilt.Diagnostics with { ManualReviews = mergedReviews }).WithRecalculatedScores();

            var updatedPillars = new Dictionary<string, PillarSummaryResult>(existingRun.Pillars, StringComparer.OrdinalIgnoreCase)
            {
                [PillarId.AgenticHarness] = rebuilt.Summary
            };
            var compositeInputs = ResolveAugmentCompositeInputs(existingRun.SuiteProfile, updatedPillars);
            var compositeArith = ScoringKernel.ArithmeticCompositeBps(compositeInputs);
            var compositeHarm = ScoringKernel.HarmonicCompositeBps(compositeInputs);

            var totalExec = updatedPillars.Values.Sum(p => p.ExecutedItems);
            var totalPass = updatedPillars.Values.Sum(p => p.PassedItems);
            var (cWilsonLo, cWilsonHi) = FixedPointStats.Wilson95Bps(totalPass, totalExec);

            var sortedItems = new List<PillarItemResult>();
            foreach (var pid in PillarId.All)
            {
                if (updatedPillars.TryGetValue(pid, out var pSum)) sortedItems.AddRange(pSum.Items);
            }

            var notes = existingRun.RunNotes.ToList();
            notes.Add($"Augmented Agentic tasks [{string.Join(",", targetTaskIds.OrderBy(x => x))}] on {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC (Score={rebuilt.Summary.ScoreBps} bps).");

            var expCounts = ComputeExpectedCounts(suite, augOptions);
            var resolvedSnapOpts = existingRun.OptionsSnapshot ?? augOptions;
            var targetPillars = ResolveEnabledPillars(resolvedSnapOpts with { SuiteProfile = existingRun.SuiteProfile });
            if (targetPillars.Count == 0) targetPillars = PillarId.All.ToList();

            var allTargetComplete = targetPillars.All(pid => IsPillarGenuineComplete(updatedPillars, expCounts, pid));
            var allOfficialComplete = PillarId.All.All(pid => IsPillarGenuineComplete(updatedPillars, expCounts, pid));
            var hasErrorOnly = PillarId.All.Any(pid => updatedPillars.ContainsKey(pid) && !IsPillarGenuineComplete(updatedPillars, expCounts, pid));
            var updatedIsComplete = (allTargetComplete && !hasErrorOnly) || (existingRun.IsComplete && !hasErrorOnly);
            var updatedOfficial = existingRun.SuiteProfile == SuiteProfileKind.OfficialFull && allOfficialComplete;

            var updatedRun = new BenchmarkRunResult
            {
                RecordId = existingRun.RecordId,
                RunId = existingRun.RunId,
                ToolVersion = BenchmarkDefaults.ToolVersion,
                SuiteId = existingRun.SuiteId,
                SuiteManifestSha256 = suite.ManifestSha256,
                SuiteProfile = existingRun.SuiteProfile,
                IsComplete = updatedIsComplete,
                IsOfficialComparable = updatedOfficial,
                StartedAt = existingRun.StartedAt,
                CompletedAt = updatedIsComplete && !existingRun.IsComplete ? DateTimeOffset.UtcNow : existingRun.CompletedAt,
                ModelId = existingRun.ModelId,
                ModelIdentity = existingRun.ModelIdentity,
                ServerMetadata = existingRun.ServerMetadata,
                Seed = existingRun.Seed,
                OptionsSnapshot = resolvedSnapOpts,
                Pillars = updatedPillars,
                CompositeArithmeticBps = compositeArith,
                CompositeHarmonicBps = compositeHarm,
                CompositeWilsonLowerBps = cWilsonLo,
                CompositeWilsonUpperBps = cWilsonHi,
                RulerDiagnostics = existingRun.RulerDiagnostics,
                CodeDiagnostics = existingRun.CodeDiagnostics,
                BfclDiagnostics = existingRun.BfclDiagnostics,
                OneShotDiagnostics = existingRun.OneShotDiagnostics,
                BidiPerturbDiagnostics = existingRun.BidiPerturbDiagnostics,
                AgenticDiagnostics = mergedDiag,
                AllItemsSorted = sortedItems,
                RunDirectory = runDir,
                RunNotes = notes,
                ServerCrashCount = existingRun.ServerCrashCount,
                ServerCrashRetriesUsed = existingRun.ServerCrashRetriesUsed,
                RequeriedTaskCount = sortedItems.Count(i => i.RequeryCount > 0),
                TotalRequeryCount = sortedItems.Sum(i => i.RequeryCount),
                RequeryAuditLog = mergedAuditLog,
                EffectiveReasoningLevel = existingRun.EffectiveReasoningLevel
            };

            ReasoningAnalyticsCalculator.EnrichAndSummarize(updatedRun);
            ReportWriter.WriteRunArtifacts(updatedRun, runDir);
            updatedRecord = ArchiveStore.ToArchivedRecord(updatedRun);
        }
        else
        {
            var mergedItemsById = existingRecord.Items
                .Where(i => string.Equals(i.PillarId, PillarId.AgenticHarness, StringComparison.OrdinalIgnoreCase))
                .ToDictionary(i => i.ItemId, StringComparer.OrdinalIgnoreCase);
            foreach (var item in trackedNewItems)
            {
                mergedItemsById[item.ItemId] = new ArchivedItemScore
                {
                    ItemId = item.ItemId,
                    PillarId = item.PillarId,
                    Category = item.Category,
                    SubCategory = item.SubCategory,
                    Tier = item.Tier,
                    ScoreBps = item.ScoreBps,
                    Passed = item.Passed,
                    Status = item.Status,
                    DurationMs = item.DurationMs,
                    PromptTokens = item.PromptTokens,
                    CompletionTokens = item.CompletionTokens,
                    ThinkingChars = item.ThinkingChars,
                    EstimatedThinkingTokens = item.EstimatedThinkingTokens,
                    EstimatedAnswerTokens = item.EstimatedAnswerTokens,
                    ThinkingLoopDetected = item.ThinkingLoopDetected,
                    TruncatedInThinking = item.TruncatedInThinking,
                    GenTokPerSec = item.GenTokPerSec,
                    PrefillTokPerSec = item.PrefillTokPerSec,
                    RequeryCount = item.RequeryCount,
                    RequeryNote = item.RequeryNote
                };
            }

            var mergedAgItems = mergedItemsById.Values
                .OrderBy(i => taskOrder.GetValueOrDefault(i.ItemId, int.MaxValue))
                .ThenBy(i => i.ItemId, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var pillarScoreBps = ScoringKernel.ScoreAgenticPillar(mergedOutcomes);
            var passedCount = mergedAgItems.Count(i => i.Passed);
            var (wLo, wHi) = FixedPointStats.Wilson95Bps(passedCount, mergedAgItems.Count);
            var snapshots = new Dictionary<string, PillarScoreSnapshot>(existingRecord.PillarScores, StringComparer.OrdinalIgnoreCase)
            {
                [PillarId.AgenticHarness] = new PillarScoreSnapshot
                {
                    PillarId = PillarId.AgenticHarness,
                    DisplayName = PillarId.DisplayName(PillarId.AgenticHarness),
                    ScoreBps = pillarScoreBps,
                    WilsonLowerBps = wLo,
                    WilsonUpperBps = wHi,
                    ExecutedItems = mergedAgItems.Count,
                    PassedItems = passedCount,
                    SkippedItems = 0,
                    TotalItems = mergedAgItems.Count,
                    DurationMs = mergedAgItems.Sum(i => i.DurationMs)
                }
            };
            var compositeInputs = (existingRecord.SuiteProfile == SuiteProfileKind.OfficialFull || PillarId.All.All(snapshots.ContainsKey))
                ? PillarId.All.Select(pid => snapshots.TryGetValue(pid, out var p) ? p.ScoreBps : 0L).ToList()
                : PillarId.All.Where(snapshots.ContainsKey).Select(pid => snapshots[pid].ScoreBps).ToList();

            var allItems = existingRecord.Items
                .Where(i => !string.Equals(i.PillarId, PillarId.AgenticHarness, StringComparison.OrdinalIgnoreCase))
                .ToList();
            allItems.AddRange(mergedAgItems);
            var exec = allItems.Where(i => !i.SkippedDueToContextLimit).ToList();
            var (cWLo, cWHi) = FixedPointStats.Wilson95Bps(exec.Count(i => i.Passed), exec.Count);

            var rebuilt = AgenticHarnessEvaluator.BuildSummaryAndDiagnostics(
                trackedNewItems,
                mergedOutcomes,
                mergedDetails,
                mergedAgItems.ToDictionary(i => i.ItemId, i => i.ScoreBps, StringComparer.OrdinalIgnoreCase),
                mergedArtifacts,
                mergedAgItems.Sum(i => i.DurationMs));
            var mergedDiag = (rebuilt.Diagnostics with { ManualReviews = mergedReviews }).WithRecalculatedScores();

            var expCounts = ComputeExpectedCounts(suite, augOptions);
            var allGenComp = PillarId.All.All(pid => IsSnapshotGenuineComplete(snapshots, allItems, expCounts, pid));
            var hasErrOnly = PillarId.All.Any(pid => snapshots.ContainsKey(pid) && !IsSnapshotGenuineComplete(snapshots, allItems, expCounts, pid));
            var updatedIsComplete = allGenComp || (existingRecord.IsComplete && !hasErrOnly);
            var updatedOfficial = existingRecord.SuiteProfile == SuiteProfileKind.OfficialFull && allGenComp;

            updatedRecord = existingRecord with
            {
                SuiteManifestSha256 = suite.ManifestSha256,
                RunDirectory = runDir,
                IsComplete = updatedIsComplete,
                IsOfficialComparable = updatedOfficial,
                CompletedAt = updatedIsComplete && !existingRecord.IsComplete ? DateTimeOffset.UtcNow : existingRecord.CompletedAt,
                CompositeArithmeticBps = ScoringKernel.ArithmeticCompositeBps(compositeInputs),
                CompositeHarmonicBps = ScoringKernel.HarmonicCompositeBps(compositeInputs),
                CompositeWilsonLowerBps = cWLo,
                CompositeWilsonUpperBps = cWHi,
                PillarScores = snapshots,
                AgenticDiagnostics = mergedDiag,
                RequeriedTaskCount = allItems.Count(i => i.RequeryCount > 0),
                TotalRequeryCount = allItems.Sum(i => i.RequeryCount),
                RequeryAuditLog = mergedAuditLog,
                Items = allItems
            };
        }

        ArchiveStore.SaveOrReplace(updatedRecord, paths.ArchiveRoot);
        var useSharedPoolAgentic = string.IsNullOrWhiteSpace(endpointOptions.ArchiveDirectory)
                                   || BenchmarkPathResolver.SamePath(endpointOptions.ArchiveDirectory, paths.ArchiveRoot);
        if (useSharedPoolAgentic)
        {
            ArchiveStore.MirrorRecordToRepositoryArchive(updatedRecord, paths, runDir);
        }

        var archiveRecords = useSharedPoolAgentic
            ? ArchiveStore.LoadAll(paths)
            : ArchiveStore.LoadFromDirectory(paths.ArchiveRoot);
        ComparisonHtmlWriter.WriteReports(archiveRecords, paths.ArchiveRoot);
        return updatedRecord;
    }

    internal static bool TryLoadRunResult(string? runDirectory, out BenchmarkRunResult? runResult)
    {
        runResult = null;
        if (string.IsNullOrWhiteSpace(runDirectory))
        {
            return false;
        }

        try
        {
            var runResultPath = Path.Combine(runDirectory, "run_result.json");
            if (!File.Exists(runResultPath))
            {
                return false;
            }

            var raw = File.ReadAllText(runResultPath, Encoding.UTF8);
            runResult = JsonSerializer.Deserialize<BenchmarkRunResult>(raw, AugmentJsonOptions);
            return runResult is not null;
        }
        catch
        {
            return false;
        }
    }

    public static string? TryReadAutoTunerModelIdFromRunDirectory(string? runDirectory)
    {
        if (string.IsNullOrWhiteSpace(runDirectory))
        {
            return null;
        }

        try
        {
            var runResultPath = Path.Combine(runDirectory, "run_result.json");
            if (!File.Exists(runResultPath))
            {
                return null;
            }

            var raw = File.ReadAllText(runResultPath, Encoding.UTF8);
            var existingRun = JsonSerializer.Deserialize<BenchmarkRunResult>(raw, AugmentJsonOptions);
            return string.IsNullOrWhiteSpace(existingRun?.ServerMetadata?.AutoTunerModelId)
                ? null
                : existingRun.ServerMetadata.AutoTunerModelId.Trim();
        }
        catch
        {
            return null;
        }
    }

    private static readonly JsonSerializerOptions AugmentJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static List<long> ResolveAugmentCompositeInputs(
        SuiteProfileKind suiteProfile,
        IReadOnlyDictionary<string, PillarSummaryResult> pillars)
    {
        if (suiteProfile == SuiteProfileKind.OfficialFull || PillarId.All.All(pillars.ContainsKey))
        {
            return PillarId.All
                .Select(pid => pillars.TryGetValue(pid, out var p) ? p.ScoreBps : 0L)
                .ToList();
        }

        return PillarId.All
            .Where(pillars.ContainsKey)
            .Select(pid => pillars[pid].ScoreBps)
            .ToList();
    }

    private static ArchivedRunRecord BuildAugmentedArchiveRecordDirect(
        ArchivedRunRecord existing,
        PillarSummaryResult evalSummary,
        CodeHybridDiagnosticsSummary? newCodeDiag,
        RulerDiagnosticsSummary? newRulerDiag,
        BfclDiagnosticsSummary? newBfclDiag,
        BidiPerturbDiagnosticsSummary? newBidiDiag,
        AgenticDiagnosticsSummary? newAgenticDiag,
        ServerRuntimeInfo? evalRuntime,
        IReadOnlyDictionary<string, int> expectedCounts,
        string manifestSha,
        List<string> requeryAuditLog)
    {
        var snapshots = new Dictionary<string, PillarScoreSnapshot>(existing.PillarScores, StringComparer.OrdinalIgnoreCase)
        {
            [evalSummary.PillarId] = new PillarScoreSnapshot
            {
                PillarId = evalSummary.PillarId,
                DisplayName = evalSummary.DisplayName,
                ScoreBps = evalSummary.ScoreBps,
                WilsonLowerBps = evalSummary.WilsonLowerBps,
                WilsonUpperBps = evalSummary.WilsonUpperBps,
                ExecutedItems = evalSummary.ExecutedItems,
                PassedItems = evalSummary.PassedItems,
                SkippedItems = evalSummary.SkippedItems,
                TotalItems = evalSummary.TotalItems,
                DurationMs = evalSummary.DurationMs
            }
        };

        var compositeInputs = (existing.SuiteProfile == SuiteProfileKind.OfficialFull || PillarId.All.All(snapshots.ContainsKey))
            ? PillarId.All.Select(pid => snapshots.TryGetValue(pid, out var p) ? p.ScoreBps : 0L).ToList()
            : PillarId.All.Where(snapshots.ContainsKey).Select(pid => snapshots[pid].ScoreBps).ToList();

        var compArith = ScoringKernel.ArithmeticCompositeBps(compositeInputs);
        var compHarm = ScoringKernel.HarmonicCompositeBps(compositeInputs);

        var items = existing.Items
            .Where(i => !string.Equals(i.PillarId, evalSummary.PillarId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        items.AddRange(evalSummary.Items.Select(item => new ArchivedItemScore
        {
            ItemId = item.ItemId,
            PillarId = item.PillarId,
            Category = item.Category,
            SubCategory = item.SubCategory,
            Tier = item.Tier,
            ScoreBps = item.ScoreBps,
            Passed = item.Passed,
            Status = item.Status,
            SkippedDueToContextLimit = item.SkippedDueToContextLimit,
            DurationMs = item.DurationMs,
            PromptTokens = item.PromptTokens,
            CompletionTokens = item.CompletionTokens,
            ThinkingChars = item.ThinkingChars,
            EstimatedThinkingTokens = item.EstimatedThinkingTokens,
            EstimatedAnswerTokens = item.EstimatedAnswerTokens,
            ThinkingLoopDetected = item.ThinkingLoopDetected,
            TruncatedInThinking = item.TruncatedInThinking,
            GenTokPerSec = item.GenTokPerSec,
            PrefillTokPerSec = item.PrefillTokPerSec,
            RequeryCount = item.RequeryCount,
            RequeryNote = item.RequeryNote
        }));

        var executed = items.Where(i => !i.SkippedDueToContextLimit).ToList();
        var (wilsonLo, wilsonHi) = FixedPointStats.Wilson95Bps(executed.Count(i => i.Passed), executed.Count);

        var thinkChars = executed.Sum(i => (long)i.ThinkingChars);
        var thinkTok = executed.Sum(i => (long)i.EstimatedThinkingTokens);
        var ansTok = executed.Sum(i => (long)i.EstimatedAnswerTokens);
        var meanThink = executed.Count > 0 ? FixedPointStats.RoundDivToEven(thinkTok, executed.Count) : 0L;
        var shareBps = (thinkTok + ansTok) > 0 ? FixedPointStats.RoundDivToEven(10_000L * thinkTok, thinkTok + ansTok) : 0L;
        var bpsPer1k = meanThink > 0 ? FixedPointStats.RoundDivToEven(compHarm * 1_000L, meanThink) : 0L;

        var meanByPillar = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var shareByPillar = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var grp in executed.GroupBy(i => i.PillarId, StringComparer.OrdinalIgnoreCase))
        {
            var gList = grp.ToList();
            var pt = gList.Sum(i => (long)i.EstimatedThinkingTokens);
            var pa = gList.Sum(i => (long)i.EstimatedAnswerTokens);
            meanByPillar[grp.Key] = FixedPointStats.RoundDivToEven(pt, gList.Count);
            shareByPillar[grp.Key] = (pt + pa) > 0 ? FixedPointStats.RoundDivToEven(10_000L * pt, pt + pa) : 0L;
        }

        var totalDuration = snapshots.Values.Sum(s => s.DurationMs);
        var analytics = new ReasoningAnalyticsSummary
        {
            RequestedReasoningLevel = existing.ReasoningAnalytics.RequestedReasoningLevel,
            EffectiveReasoningLevel = existing.ReasoningAnalytics.EffectiveReasoningLevel,
            ReasoningSource = existing.ReasoningAnalytics.ReasoningSource,
            ReasoningBudgetTokens = existing.ReasoningAnalytics.ReasoningBudgetTokens,
            ExecutedItemCount = executed.Count,
            ThinkingActiveItemCount = executed.Count(i => i.ThinkingChars > 0),
            ThinkingActiveRateBps = executed.Count > 0 ? FixedPointStats.RoundDivToEven(10_000L * executed.Count(i => i.ThinkingChars > 0), executed.Count) : 0L,
            TotalThinkingChars = thinkChars,
            TotalEstimatedThinkingTokens = thinkTok,
            TotalEstimatedAnswerTokens = ansTok,
            MeanThinkingTokensPerItem = meanThink,
            ThinkingTokenShareBps = shareBps,
            CompositeHarmonicBpsPer1kThinkingTokens = bpsPer1k,
            ThinkingLoopCount = executed.Count(i => i.ThinkingLoopDetected),
            TruncatedInThinkingCount = executed.Count(i => i.TruncatedInThinking),
            TotalDurationMs = totalDuration,
            MeanThinkingTokensByPillar = meanByPillar,
            ThinkingShareBpsByPillar = shareByPillar
        };

        var ppsVals = executed.Where(i => i.PrefillTokPerSec is > 0).Select(i => i.PrefillTokPerSec!.Value).ToList();
        var gpsVals = executed.Where(i => i.GenTokPerSec is > 0).Select(i => i.GenTokPerSec!.Value).ToList();

        var allGenuineComplete = PillarId.All.All(pid => IsSnapshotGenuineComplete(snapshots, items, expectedCounts, pid));
        var hasErrorOnlyPillar = PillarId.All.Any(pid => snapshots.ContainsKey(pid) && !IsSnapshotGenuineComplete(snapshots, items, expectedCounts, pid));
        var updatedIsComplete = allGenuineComplete || (existing.IsComplete && !hasErrorOnlyPillar);
        var updatedOfficial = existing.SuiteProfile == SuiteProfileKind.OfficialFull && allGenuineComplete;

        return new ArchivedRunRecord
        {
            SchemaVersion = BenchmarkDefaults.SchemaVersion,
            RecordId = existing.RecordId,
            RunId = existing.RunId,
            ToolVersion = BenchmarkDefaults.ToolVersion,
            SuiteId = existing.SuiteId,
            SuiteManifestSha256 = manifestSha,
            SuiteProfile = existing.SuiteProfile,
            IsHistoricalImport = existing.IsHistoricalImport,
            IsComplete = updatedIsComplete,
            IsOfficialComparable = updatedOfficial,
            StartedAt = existing.StartedAt,
            CompletedAt = updatedIsComplete && !existing.IsComplete ? DateTimeOffset.UtcNow : existing.CompletedAt,
            ModelId = existing.ModelId,
            ModelFamily = existing.ModelFamily,
            Quant = existing.Quant,
            QuantMethod = existing.QuantMethod,
            ModelGroupKey = existing.ModelGroupKey,
            Engine = existing.Engine,
            EngineVersion = string.IsNullOrWhiteSpace(existing.EngineVersion) ? evalRuntime?.EngineVersion : existing.EngineVersion,
            Backend = existing.Backend,
            KvCacheKey = existing.KvCacheKey,
            FlashAttention = existing.FlashAttention,
            ServerContextSize = existing.ServerContextSize,
            ModelNativeContextSize = existing.ModelNativeContextSize,
            EffectiveMaxContextSize = existing.EffectiveMaxContextSize,
            ContextLimitReason = existing.ContextLimitReason,
            RequestedReasoningLevel = existing.RequestedReasoningLevel,
            EffectiveReasoningLevel = existing.EffectiveReasoningLevel,
            ReasoningSource = existing.ReasoningSource,
            ReasoningBudgetTokens = existing.ReasoningBudgetTokens,
            Seed = existing.Seed,
            CompositeArithmeticBps = compArith,
            CompositeHarmonicBps = compHarm,
            CompositeWilsonLowerBps = wilsonLo,
            CompositeWilsonUpperBps = wilsonHi,
            PillarScores = snapshots,
            RulerDiagnostics = newRulerDiag ?? existing.RulerDiagnostics,
            CodeDiagnostics = newCodeDiag ?? existing.CodeDiagnostics,
            BfclDiagnostics = newBfclDiag ?? existing.BfclDiagnostics,
            OneShotDiagnostics = existing.OneShotDiagnostics,
            BidiPerturbDiagnostics = newBidiDiag ?? existing.BidiPerturbDiagnostics,
            AgenticDiagnostics = newAgenticDiag ?? existing.AgenticDiagnostics,
            ReasoningAnalytics = analytics,
            MeanPrefillTokPerSec = ppsVals.Count > 0 ? Math.Round(ppsVals.Average(), 2) : null,
            MeanGenTokPerSec = gpsVals.Count > 0 ? Math.Round(gpsVals.Average(), 2) : null,
            TotalDurationMs = totalDuration,
            RunDirectory = existing.RunDirectory,
            CampaignId = existing.CampaignId,
            CampaignItemLabel = existing.CampaignItemLabel,
            RequeriedTaskCount = items.Count(i => i.RequeryCount > 0),
            TotalRequeryCount = items.Sum(i => i.RequeryCount),
            RequeryAuditLog = requeryAuditLog,
            Items = items
        };
    }

    public static async Task<IReadOnlyList<BenchmarkRunResult>> RunWithRepeatsAsync(
        BenchmarkOptions options,
        Func<bool>? shouldStopAfterCurrentRun = null,
        Action<string>? progress = null,
        IProgress<ChatStreamDelta>? streamProgress = null,
        Action<PillarItemResult>? itemCompleted = null,
        CancellationToken cancellationToken = default,
        CancellationToken manualAbortToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var repeats = Math.Max(1, options.Repeats);
        var sharedToolchain = options.ToolchainOverride
            ?? await ToolchainLocator.DiscoverAsync(validateVersions: true, cancellationToken: cancellationToken).ConfigureAwait(false);

        var results = new List<BenchmarkRunResult>(repeats);
        for (var repeat = 1; repeat <= repeats; repeat++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (manualAbortToken.IsCancellationRequested)
            {
                break;
            }

            if (repeat > 1 && shouldStopAfterCurrentRun?.Invoke() == true)
            {
                progress?.Invoke("Stopping repeat sequence as requested after previous run.");
                break;
            }

            if (repeats > 1)
            {
                progress?.Invoke($"=== Repeat {repeat}/{repeats} for {options.Model} ===");
            }

            var perRunOutputDir = !string.IsNullOrWhiteSpace(options.OutputDirectory) && repeats > 1
                ? Path.Combine(Path.GetFullPath(options.OutputDirectory), $"repeat_{repeat:D2}")
                : options.OutputDirectory;

            var runOptions = options with
            {
                ToolchainOverride = sharedToolchain,
                OutputDirectory = perRunOutputDir
            };

            var runResult = await RunSingleAsync(
                runOptions,
                progress,
                streamProgress,
                itemCompleted,
                cancellationToken,
                manualAbortToken).ConfigureAwait(false);
            results.Add(runResult);

            if (manualAbortToken.IsCancellationRequested || shouldStopAfterCurrentRun?.Invoke() == true)
            {
                break;
            }
        }

        return results;
    }

    public static async Task<IReadOnlyList<BenchmarkRunResult>> RunReasoningSweepAsync(
        BenchmarkOptions baseOptions,
        IReadOnlyList<string> reasoningLevels,
        Func<bool>? shouldStopAfterCurrentRun = null,
        Action<string>? progress = null,
        IProgress<ChatStreamDelta>? streamProgress = null,
        Action<PillarItemResult>? itemCompleted = null,
        CancellationToken cancellationToken = default,
        CancellationToken manualAbortToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseOptions);

        var normalizedLevels = NormalizeSweepLevels(reasoningLevels);
        var sharedToolchain = baseOptions.ToolchainOverride
            ?? await ToolchainLocator.DiscoverAsync(validateVersions: true, cancellationToken: cancellationToken).ConfigureAwait(false);

        var allResults = new List<BenchmarkRunResult>();
        for (var idx = 0; idx < normalizedLevels.Count; idx++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (manualAbortToken.IsCancellationRequested)
            {
                break;
            }

            if (idx > 0 && shouldStopAfterCurrentRun?.Invoke() == true)
            {
                progress?.Invoke("Stopping reasoning sweep after completed run as requested.");
                break;
            }

            var level = normalizedLevels[idx];
            progress?.Invoke($"=== Reasoning Sweep ({idx + 1}/{normalizedLevels.Count}): {ReasoningLevel.DisplayLabel(level)} [{level}] ===");

            var levelOutputDir = !string.IsNullOrWhiteSpace(baseOptions.OutputDirectory) && normalizedLevels.Count > 1
                ? Path.Combine(Path.GetFullPath(baseOptions.OutputDirectory), $"reasoning_{TextUtil.SafeFileNamePart(level)}")
                : baseOptions.OutputDirectory;

            var levelOptions = baseOptions with
            {
                ReasoningEffort = level,
                DisableThinking = string.Equals(level, "off", StringComparison.Ordinal),
                ToolchainOverride = sharedToolchain,
                OutputDirectory = levelOutputDir
            };

            var repeatRuns = await RunWithRepeatsAsync(
                levelOptions,
                shouldStopAfterCurrentRun,
                progress,
                streamProgress,
                itemCompleted,
                cancellationToken,
                manualAbortToken).ConfigureAwait(false);

            allResults.AddRange(repeatRuns);

            if (manualAbortToken.IsCancellationRequested || shouldStopAfterCurrentRun?.Invoke() == true)
            {
                break;
            }
        }

        return allResults;
    }

    private static IReadOnlyList<string> NormalizeSweepLevels(IReadOnlyList<string>? levels)
    {
        if (levels is null || levels.Count == 0)
        {
            return ReasoningLevel.DefaultSweepLevels;
        }

        var unique = new List<(string Level, int Order)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < levels.Count; i++)
        {
            var norm = ReasoningLevel.Normalize(levels[i]);
            if (seen.Add(norm))
            {
                unique.Add((norm, i));
            }
        }

        if (unique.Count == 0)
        {
            return ReasoningLevel.DefaultSweepLevels;
        }

        return unique
            .OrderBy(x => ReasoningLevel.Rank(x.Level))
            .ThenBy(x => x.Order)
            .Select(x => x.Level)
            .ToList();
    }

    internal static string? ResolveExplicitDataRoot(BenchmarkOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.ArchiveDirectory))
        {
            var fullArchive = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.ArchiveDirectory));
            var leaf = Path.GetFileName(fullArchive);
            if (string.Equals(leaf, BenchmarkDefaults.DefaultArchiveFolderName, StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetDirectoryName(fullArchive) ?? fullArchive;
            }

            return Path.GetDirectoryName(fullArchive) ?? fullArchive;
        }

        if (!string.IsNullOrWhiteSpace(options.OutputDirectory)
            && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(BenchmarkPathResolver.DataRootEnvironmentVariable)))
        {
            var fullOut = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.OutputDirectory));
            return Path.GetDirectoryName(fullOut) ?? fullOut;
        }

        return null;
    }

    private static ServerRuntimeInfo ApplyRuntimeFallbacks(ServerRuntimeInfo runtime, BenchmarkOptions options)
    {
        var modelTrainCtx = runtime.ModelTrainContextSize;
        if (modelTrainCtx is not > 0
            && !string.IsNullOrWhiteSpace(runtime.ModelPath)
            && File.Exists(runtime.ModelPath))
        {
            modelTrainCtx = GgufMetadataInspector.InspectModelContextLength(runtime.ModelPath);
        }

        var contextSize = runtime.ContextSize is > 0
            ? runtime.ContextSize
            : (options.RequestedContextSize is > 0 ? options.RequestedContextSize : null);

        var kvK = runtime.KvTypeK;
        var kvV = runtime.KvTypeV;
        if (string.IsNullOrWhiteSpace(kvK)
            && !string.IsNullOrWhiteSpace(options.KvSweepOverride)
            && !string.Equals(options.KvSweepOverride, "default", StringComparison.OrdinalIgnoreCase))
        {
            var normalizedKv = RuntimeKeys.NormalizeKvType(options.KvSweepOverride) ?? options.KvSweepOverride.Trim().ToLowerInvariant();
            kvK = normalizedKv;
            kvV ??= normalizedKv;
        }

        if (modelTrainCtx == runtime.ModelTrainContextSize
            && contextSize == runtime.ContextSize
            && string.Equals(kvK, runtime.KvTypeK, StringComparison.Ordinal)
            && string.Equals(kvV, runtime.KvTypeV, StringComparison.Ordinal))
        {
            return runtime;
        }

        return CloneServerRuntime(
            runtime,
            contextSizeOverride: contextSize,
            modelTrainContextSizeOverride: modelTrainCtx,
            kvKOverride: kvK,
            kvVOverride: kvV);
    }

    private static ServerRuntimeInfo CloneServerRuntime(
        ServerRuntimeInfo runtime,
        int? contextSizeOverride = null,
        int? effectiveContextPerSlotOverride = null,
        int? modelTrainContextSizeOverride = null,
        string? engineVersionOverride = null,
        string? kvKOverride = null,
        string? kvVOverride = null)
    {
        return new ServerRuntimeInfo
        {
            Engine = runtime.Engine,
            EngineVersion = engineVersionOverride ?? runtime.EngineVersion,
            Backend = runtime.Backend,
            BackendSource = runtime.BackendSource,
            BackendDetail = runtime.BackendDetail,
            Devices = runtime.Devices,
            ServerBinary = runtime.ServerBinary,
            RuntimeLabel = runtime.RuntimeLabel,
            ProcessId = runtime.ProcessId,
            CommandLine = runtime.CommandLine,
            ModelPath = runtime.ModelPath,
            ModelAlias = runtime.ModelAlias,
            ModelFtype = runtime.ModelFtype,
            ContextSize = contextSizeOverride ?? runtime.ContextSize,
            EffectiveContextPerSlot = effectiveContextPerSlotOverride ?? runtime.EffectiveContextPerSlot,
            ModelTrainContextSize = modelTrainContextSizeOverride ?? runtime.ModelTrainContextSize,
            RopeScaling = runtime.RopeScaling,
            RopeScaleFactor = runtime.RopeScaleFactor,
            AutoTunerModelContextWindow = runtime.AutoTunerModelContextWindow,
            GpuLayers = runtime.GpuLayers,
            Threads = runtime.Threads,
            BatchThreads = runtime.BatchThreads,
            BatchSize = runtime.BatchSize,
            UBatchSize = runtime.UBatchSize,
            Parallel = runtime.Parallel,
            ParallelClamped = runtime.ParallelClamped,
            KvTypeK = kvKOverride ?? runtime.KvTypeK,
            KvTypeV = kvVOverride ?? runtime.KvTypeV,
            KvUnified = runtime.KvUnified,
            KvUnifiedEffective = runtime.KvUnifiedEffective,
            ManagedBy = runtime.ManagedBy,
            FlashAttention = runtime.FlashAttention,
            SpecType = runtime.SpecType,
            DrafterMode = runtime.DrafterMode,
            DraftNMax = runtime.DraftNMax,
            DraftNMin = runtime.DraftNMin,
            DraftGpuLayers = runtime.DraftGpuLayers,
            DraftPMin = runtime.DraftPMin,
            DraftDevice = runtime.DraftDevice,
            PleShard = runtime.PleShard,
            EngramQuant = runtime.EngramQuant,
            EngramSource = runtime.EngramSource,
            EngramFile = runtime.EngramFile,
            LoraAdapters = runtime.LoraAdapters,
            LoraInitWithoutApply = runtime.LoraInitWithoutApply,
            ReasoningEffort = runtime.ReasoningEffort,
            ReasoningBudget = runtime.ReasoningBudget,
            ReasoningFormat = runtime.ReasoningFormat,
            ReasoningPreserve = runtime.ReasoningPreserve,
            ReasoningBudgetMessage = runtime.ReasoningBudgetMessage,
            ExpertUsedCount = runtime.ExpertUsedCount,
            IndexerTopK = runtime.IndexerTopK,
            YarnAttnFactor = runtime.YarnAttnFactor,
            LoadMode = runtime.LoadMode,
            NCpuMoe = runtime.NCpuMoe,
            MoeCacheMib = runtime.MoeCacheMib,
            MoeCacheHostMib = runtime.MoeCacheHostMib,
            ChatTemplateKwargs = runtime.ChatTemplateKwargs,
            SamplerSettings = runtime.SamplerSettings,
            DraftModel = runtime.DraftModel,
            MmProj = runtime.MmProj,
            Environment = runtime.Environment,
            AutoTunerVersion = runtime.AutoTunerVersion,
            AutoTunerModelId = runtime.AutoTunerModelId,
            AutoTunerRuntimeId = runtime.AutoTunerRuntimeId,
            AutoTunerProfile = runtime.AutoTunerProfile,
            AutoTunerPerformanceTarget = runtime.AutoTunerPerformanceTarget,
            ProbedAt = runtime.ProbedAt,
            ProbeNotes = runtime.ProbeNotes
        };
    }

    private static void UpsertItemById(List<PillarItemResult> items, PillarItemResult item)
    {
        var idx = items.FindIndex(x => string.Equals(x.ItemId, item.ItemId, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            items[idx] = item;
        }
        else
        {
            items.Add(item);
        }
    }

    private static PillarSummaryResult BuildPartialPillarSummary(string pillarId, IReadOnlyList<PillarItemResult> items)
    {
        var executed = items.Where(i => !i.SkippedDueToContextLimit).ToList();
        var skipped = items.Count - executed.Count;
        var passed = executed.Count(i => i.Passed);
        var scoreBps = executed.Count > 0
            ? FixedPointStats.RoundDivToEven(executed.Sum(i => i.ScoreBps), executed.Count)
            : 0L;
        var (wilsonLo, wilsonHi) = FixedPointStats.Wilson95Bps(passed, executed.Count);

        return new PillarSummaryResult
        {
            PillarId = pillarId,
            DisplayName = PillarId.DisplayName(pillarId),
            ScoreBps = scoreBps,
            WilsonLowerBps = wilsonLo,
            WilsonUpperBps = wilsonHi,
            ExecutedItems = executed.Count,
            PassedItems = passed,
            SkippedItems = skipped,
            TotalItems = items.Count,
            DurationMs = items.Sum(i => i.DurationMs),
            Items = items.ToList()
        };
    }

    private static OneShotDiagnosticsSummary BuildPartialOneShotDiagnostics(
        OneShotManifest manifest,
        IReadOnlyList<PillarItemResult> items,
        string? runDirectory,
        OneShotDiagnosticsSummary? existing = null)
    {
        var taskScores = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var artifacts = existing?.Artifacts is not null
            ? new Dictionary<string, OneShotArtifactRecord>(existing.Artifacts, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, OneShotArtifactRecord>(StringComparer.OrdinalIgnoreCase);
        var taskMap = manifest.Tasks.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            taskScores[item.ItemId] = item.ScoreBps;
            if (!string.IsNullOrWhiteSpace(runDirectory)
                && taskMap.TryGetValue(item.ItemId, out var taskSpec))
            {
                var taskFolder = OneShotArtifactStore.GetTaskFolderPath(runDirectory, taskSpec.Id, taskSpec.Slug);
                if (Directory.Exists(taskFolder))
                {
                    var existingChecks = artifacts.TryGetValue(taskSpec.Id, out var prevArt) ? prevArt.RubricBreakdown : null;
                    artifacts[taskSpec.Id] = OneShotArtifactStore.BuildArtifactRecord(taskSpec, runDirectory, taskFolder, existingChecks);
                }
            }
        }

        var pillarScore = items.Count > 0
            ? FixedPointStats.RoundDivToEven(items.Sum(i => i.ScoreBps), items.Count)
            : 0L;
        var reviews = !string.IsNullOrWhiteSpace(runDirectory)
            ? OneShotArtifactStore.LoadManualReviews(runDirectory)
            : existing?.ManualReviews ?? new Dictionary<string, OneShotManualReview>(StringComparer.OrdinalIgnoreCase);

        return new OneShotDiagnosticsSummary
        {
            PillarScoreBps = pillarScore,
            CompiledCount = items.Count(i => i.Compiled),
            NegativeConstraintViolationCount = items.Count(i => i.NegativeConstraintViolated),
            CleanPassCount = items.Count(i => i.Passed),
            TotalItems = items.Count,
            TaskScoresBps = taskScores,
            Artifacts = artifacts,
            ManualReviews = reviews
        }.WithRecalculatedScores();
    }

    private static void PersistAugmentTaskCheckpoint(
        BenchmarkRunResult baseRun,
        LoadedSuite suite,
        string pillarId,
        IReadOnlyList<PillarItemResult> pillarItems,
        ServerRuntimeInfo? evalRuntime,
        string? runDirectory,
        BenchmarkPathSet paths,
        string archiveRoot,
        string? explicitArchiveDirectory,
        IReadOnlyList<string>? requeryAuditLog = null)
    {
        if (pillarItems.Count == 0)
        {
            return;
        }

        var updatedPillars = new Dictionary<string, PillarSummaryResult>(baseRun.Pillars, StringComparer.OrdinalIgnoreCase);
        var rulerDiag = baseRun.RulerDiagnostics;
        var oneShotDiag = baseRun.OneShotDiagnostics;

        if (string.Equals(pillarId, PillarId.RulerCtx, StringComparison.OrdinalIgnoreCase))
        {
            var rulerPartial = RulerEvaluator.BuildSummaryAndDiagnostics(
                suite.RulerCtx,
                pillarItems,
                evalRuntime ?? baseRun.ServerMetadata,
                durationMs: pillarItems.Sum(i => i.DurationMs));
            updatedPillars[PillarId.RulerCtx] = rulerPartial.Summary;
            rulerDiag = rulerPartial.Diagnostics;
        }
        else
        {
            updatedPillars[pillarId] = BuildPartialPillarSummary(pillarId, pillarItems);
            if (string.Equals(pillarId, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase))
            {
                oneShotDiag = BuildPartialOneShotDiagnostics(suite.OneShotRepo, pillarItems, runDirectory, baseRun.OneShotDiagnostics);
            }
        }

        var compositeInputs = ResolveAugmentCompositeInputs(baseRun.SuiteProfile, updatedPillars);
        var compositeArith = ScoringKernel.ArithmeticCompositeBps(compositeInputs);
        var compositeHarm = ScoringKernel.HarmonicCompositeBps(compositeInputs);
        var totalExec = updatedPillars.Values.Sum(p => p.ExecutedItems);
        var totalPass = updatedPillars.Values.Sum(p => p.PassedItems);
        var (wilsonLo, wilsonHi) = FixedPointStats.Wilson95Bps(totalPass, totalExec);

        var sortedItems = new List<PillarItemResult>();
        foreach (var pid in PillarId.All)
        {
            if (updatedPillars.TryGetValue(pid, out var pSum))
            {
                sortedItems.AddRange(pSum.Items);
            }
        }

        var checkpointRun = new BenchmarkRunResult
        {
            RecordId = baseRun.RecordId,
            RunId = baseRun.RunId,
            ToolVersion = BenchmarkDefaults.ToolVersion,
            SuiteId = baseRun.SuiteId,
            SuiteManifestSha256 = suite.ManifestSha256,
            SuiteProfile = baseRun.SuiteProfile,
            IsComplete = baseRun.IsComplete,
            IsOfficialComparable = baseRun.IsOfficialComparable,
            StartedAt = baseRun.StartedAt,
            CompletedAt = DateTimeOffset.UtcNow,
            ModelId = baseRun.ModelId,
            ModelIdentity = baseRun.ModelIdentity,
            ServerMetadata = baseRun.ServerMetadata,
            Seed = baseRun.Seed,
            OptionsSnapshot = baseRun.OptionsSnapshot,
            Pillars = updatedPillars,
            CompositeArithmeticBps = compositeArith,
            CompositeHarmonicBps = compositeHarm,
            CompositeWilsonLowerBps = wilsonLo,
            CompositeWilsonUpperBps = wilsonHi,
            RulerDiagnostics = rulerDiag,
            CodeDiagnostics = baseRun.CodeDiagnostics,
            BfclDiagnostics = baseRun.BfclDiagnostics,
            OneShotDiagnostics = oneShotDiag,
            BidiPerturbDiagnostics = baseRun.BidiPerturbDiagnostics,
            AgenticDiagnostics = baseRun.AgenticDiagnostics,
            AllItemsSorted = sortedItems,
            RunDirectory = !string.IsNullOrWhiteSpace(runDirectory) ? runDirectory : baseRun.RunDirectory,
            RunNotes = baseRun.RunNotes.ToList(),
            ServerCrashCount = baseRun.ServerCrashCount,
            ServerCrashRetriesUsed = baseRun.ServerCrashRetriesUsed,
            RequeriedTaskCount = sortedItems.Count(i => i.RequeryCount > 0),
            TotalRequeryCount = sortedItems.Sum(i => i.RequeryCount),
            RequeryAuditLog = requeryAuditLog is not null ? requeryAuditLog.ToList() : baseRun.RequeryAuditLog.ToList(),
            EffectiveReasoningLevel = baseRun.EffectiveReasoningLevel
        };

        ReasoningAnalyticsCalculator.EnrichAndSummarize(checkpointRun);
        try
        {
            if (!string.IsNullOrWhiteSpace(checkpointRun.RunDirectory) && Directory.Exists(checkpointRun.RunDirectory))
            {
                ReportWriter.WriteRunArtifacts(checkpointRun, checkpointRun.RunDirectory);
            }

            ArchiveStore.SaveOrReplace(ArchiveStore.ToArchivedRecord(checkpointRun), archiveRoot);
            TryWriteLiveComparisonReports(paths, archiveRoot, explicitArchiveDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort mid-augment task checkpoint; final completion write persists the full run.
        }
    }

    private static void TryWriteLiveComparisonReports(
        BenchmarkPathSet paths,
        string archiveRoot,
        string? explicitArchiveDirectory)
    {
        try
        {
            var useSharedPool = string.IsNullOrWhiteSpace(explicitArchiveDirectory)
                                || BenchmarkPathResolver.SamePath(archiveRoot, paths.ArchiveRoot);
            var records = useSharedPool
                ? ArchiveStore.LoadAll(paths)
                : ArchiveStore.LoadFromDirectory(archiveRoot);
            ComparisonHtmlWriter.WriteReports(records, archiveRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort live HTML/CSV refresh; final completion write will retry cleanly.
        }
    }

    /// <summary>
    /// Returns <see langword="true"/> only when a previous item result represents a genuinely
    /// evaluated attempt (<c>Passed</c>, <c>Partial</c>, or <c>Failed</c>) — never missing items,
    /// context-limit skips (<c>Skipped*</c>), or infrastructure/crash errors (<c>Error</c>).
    /// </summary>
    public static bool CountsAsPriorEvaluatedAttempt(string? status, bool skippedDueToContextLimit)
    {
        if (skippedDueToContextLimit || string.IsNullOrWhiteSpace(status))
        {
            return false;
        }

        var trimmed = status.Trim();
        if (string.Equals(trimmed, "Error", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("Skipped", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private sealed record PriorItemSnapshot(
        string Status,
        bool SkippedDueToContextLimit,
        long ScoreBps,
        int RequeryCount,
        string? RequeryNote,
        string SubCategory);

    private static Dictionary<string, PriorItemSnapshot> SnapshotPriorPillarItems(
        BenchmarkRunResult? runOnDisk,
        ArchivedRunRecord existingRecord,
        string pillarId)
    {
        var map = new Dictionary<string, PriorItemSnapshot>(StringComparer.OrdinalIgnoreCase);

        foreach (var it in existingRecord.Items.Where(i => string.Equals(i.PillarId, pillarId, StringComparison.OrdinalIgnoreCase)))
        {
            map[it.ItemId] = new PriorItemSnapshot(it.Status, it.SkippedDueToContextLimit, it.ScoreBps, it.RequeryCount, it.RequeryNote, it.SubCategory);
        }

        if (runOnDisk is not null && runOnDisk.Pillars.TryGetValue(pillarId, out var pillar))
        {
            foreach (var it in pillar.Items)
            {
                map[it.ItemId] = new PriorItemSnapshot(it.Status, it.SkippedDueToContextLimit, it.ScoreBps, it.RequeryCount, it.RequeryNote, it.SubCategory);
            }
        }

        return map;
    }

    private static List<string> SnapshotPriorRequeryAuditLog(
        BenchmarkRunResult? runOnDisk,
        ArchivedRunRecord existingRecord)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        IEnumerable<string> source = runOnDisk?.RequeryAuditLog is { Count: > 0 }
            ? runOnDisk.RequeryAuditLog
            : (existingRecord.RequeryAuditLog ?? Array.Empty<string>());
        foreach (var entry in source)
        {
            if (!string.IsNullOrWhiteSpace(entry) && seen.Add(entry))
            {
                list.Add(entry);
            }
        }
        return list;
    }

    private static List<string> MergeAuditLog(IReadOnlyList<string> priorLog, IEnumerable<string> newEntries)
    {
        var merged = new List<string>(priorLog.Count + 4);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in priorLog)
        {
            if (!string.IsNullOrWhiteSpace(entry) && seen.Add(entry))
            {
                merged.Add(entry);
            }
        }
        foreach (var entry in newEntries)
        {
            if (!string.IsNullOrWhiteSpace(entry) && seen.Add(entry))
            {
                merged.Add(entry);
            }
        }
        return merged;
    }

    private static PillarItemResult ApplyRequeryProvenance(
        PillarItemResult newItem,
        IReadOnlyDictionary<string, PriorItemSnapshot> priorItems,
        ServerRuntimeInfo? evalRuntime,
        ArchivedRunRecord baselineRecord,
        out string? auditEntry)
    {
        auditEntry = null;
        if (!priorItems.TryGetValue(newItem.ItemId, out var prior))
        {
            return newItem;
        }

        // If the underlying task specification changed (e.g., retired OS-05 skategame_cpp20 -> browser_os),
        // treat the replacement as a fresh first-time evaluation rather than a counted retry.
        if (!string.IsNullOrWhiteSpace(prior.SubCategory)
            && !string.IsNullOrWhiteSpace(newItem.SubCategory)
            && !string.Equals(prior.SubCategory, newItem.SubCategory, StringComparison.OrdinalIgnoreCase))
        {
            return newItem;
        }

        if (!CountsAsPriorEvaluatedAttempt(prior.Status, prior.SkippedDueToContextLimit))
        {
            return prior.RequeryCount > 0
                ? newItem with { RequeryCount = prior.RequeryCount, RequeryNote = prior.RequeryNote }
                : newItem;
        }

        if (!CountsAsPriorEvaluatedAttempt(newItem.Status, newItem.SkippedDueToContextLimit))
        {
            return prior.RequeryCount > 0
                ? newItem with { RequeryCount = prior.RequeryCount, RequeryNote = prior.RequeryNote }
                : newItem;
        }

        var inv = CultureInfo.InvariantCulture;
        var nextCount = prior.RequeryCount + 1;
        var rtLabel = !string.IsNullOrWhiteSpace(evalRuntime?.EngineVersion)
            ? evalRuntime.EngineVersion!
            : (!string.IsNullOrWhiteSpace(evalRuntime?.AutoTunerRuntimeId)
                ? evalRuntime.AutoTunerRuntimeId!
                : (!string.IsNullOrWhiteSpace(baselineRecord.EngineVersion) ? baselineRecord.EngineVersion! : "unknown"));
        var rtBackend = !string.IsNullOrWhiteSpace(evalRuntime?.Backend)
                        && !string.Equals(evalRuntime.Backend, ServerRuntimeInfo.UnknownValue, StringComparison.OrdinalIgnoreCase)
            ? evalRuntime.Backend
            : baselineRecord.Backend;

        var prevPct = (prior.ScoreBps / 100.0).ToString("0.00", inv);
        var newPct = (newItem.ScoreBps / 100.0).ToString("0.00", inv);
        var note = $"Retry #{nextCount} am {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm} UTC auf {rtLabel} ({rtBackend}): vorher {prior.Status} ({prevPct}%) -> neu {newItem.Status} ({newPct}%)";
        auditEntry = $"{newItem.PillarId}/{newItem.ItemId}: {note}";

        var updatedMeta = new Dictionary<string, string>(newItem.Metadata, StringComparer.OrdinalIgnoreCase)
        {
            ["requery_count"] = nextCount.ToString(inv),
            ["requery_note"] = note
        };

        return newItem with
        {
            RequeryCount = nextCount,
            RequeryNote = note,
            Metadata = updatedMeta
        };
    }

    private static List<string> ResolveEnabledPillars(BenchmarkOptions options)
    {
        switch (options.SuiteProfile)
        {
            case SuiteProfileKind.CodeOnly:
                return [PillarId.CodeHybrid];
            case SuiteProfileKind.RulerOnly:
                return [PillarId.RulerCtx];
            case SuiteProfileKind.BfclOnly:
                return [PillarId.BfclTools];
            case SuiteProfileKind.OneShotOnly:
                return [PillarId.OneShotRepo];
            case SuiteProfileKind.BidiPerturbOnly:
                return [PillarId.BidiPerturb];
            case SuiteProfileKind.AgenticHarnessOnly:
                return [PillarId.AgenticHarness];
            default:
                var set = new HashSet<string>(options.EnabledPillars ?? PillarId.ExecutionOrder, StringComparer.OrdinalIgnoreCase);
                return PillarId.ExecutionOrder.Where(p => set.Contains(p)).ToList();
        }
    }

    private static Dictionary<string, int> ComputeExpectedCounts(LoadedSuite suite, BenchmarkOptions options)
    {
        var isQuick = options.SuiteProfile == SuiteProfileKind.QuickScreening;
        var rulerTiers = ResolveRulerActiveTiers(suite.RulerCtx, options);
        var rulerCount = suite.RulerCtx.TaskMatrix.Count(t =>
            isQuick
                ? (t.QuickSubset || (options.QuickRulerTiers.Count > 0 && rulerTiers.Contains(t.TierTokens)))
                : rulerTiers.Contains(t.TierTokens));

        return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            [PillarId.CodeHybrid] = isQuick ? suite.CodeHybrid.Tasks.Count(t => t.QuickSubset) : suite.CodeHybrid.Tasks.Count,
            [PillarId.RulerCtx] = rulerCount,
            [PillarId.BfclTools] = isQuick ? suite.BfclTools.Scenarios.Count(s => s.QuickSubset) : suite.BfclTools.Scenarios.Count,
            [PillarId.OneShotRepo] = isQuick ? suite.OneShotRepo.Tasks.Count(t => t.QuickSubset) : suite.OneShotRepo.Tasks.Count,
            [PillarId.BidiPerturb] = isQuick ? suite.BidiPerturb.Quartets.Count(q => q.QuickSubset) : suite.BidiPerturb.Quartets.Count,
            [PillarId.AgenticHarness] = isQuick ? suite.AgenticHarness.Tasks.Count(t => t.QuickSubset) : suite.AgenticHarness.Tasks.Count
        };
    }

    private static HashSet<int> ResolveRulerActiveTiers(RulerSpec spec, BenchmarkOptions options)
    {
        if (options.SuiteProfile == SuiteProfileKind.QuickScreening)
        {
            if (options.QuickRulerTiers is { Count: > 0 })
            {
                return options.QuickRulerTiers.ToHashSet();
            }

            if (spec.Tiers.QuickTiers is { Count: > 0 })
            {
                return spec.Tiers.QuickTiers.ToHashSet();
            }
        }

        if (options.RulerTiers is { Count: > 0 })
        {
            return options.RulerTiers.ToHashSet();
        }

        return spec.Tiers.DefaultActiveTiers.Count > 0
            ? spec.Tiers.DefaultActiveTiers.ToHashSet()
            : spec.Tiers.AllTiers.ToHashSet();
    }

    private sealed class CountingCrashRecoveryHandler(IServerCrashRecoveryHandler inner) : IServerCrashRecoveryHandler
    {
        public int CrashCount { get; private set; }
        public int RetriesUsed { get; private set; }
        public ServerRuntimeInfo? LatestUpdatedRuntime { get; private set; }

        public async Task<ServerRecoveryResult> RecoverAsync(
            ServerCrashContext context,
            Action<string>? progress,
            CancellationToken cancellationToken)
        {
            CrashCount++;
            var result = await inner.RecoverAsync(context, progress, cancellationToken).ConfigureAwait(false);
            if (result.Succeeded)
            {
                RetriesUsed++;
                if (result.UpdatedRuntime is not null)
                {
                    LatestUpdatedRuntime = result.UpdatedRuntime;
                }
            }

            return result;
        }
    }
}
