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
        var runNotes = new List<string>();

        if (!string.IsNullOrWhiteSpace(reasoningSource))
        {
            runNotes.Add($"Reasoning: effective='{effectiveReasoning}' (source={reasoningSource})");
        }

        var abortedManually = false;
        foreach (var pillarId in enabledPillars)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (manualAbortToken.IsCancellationRequested)
            {
                abortedManually = true;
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
                                itemCompleted).ConfigureAwait(false);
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
                                itemCompleted).ConfigureAwait(false);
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
                                itemCompleted).ConfigureAwait(false);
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
                                itemCompleted,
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
                                itemCompleted).ConfigureAwait(false);
                            pillars[PillarId.BidiPerturb] = res.Summary;
                            bidiPerturbDiagnostics = res.Diagnostics;
                            break;
                        }
                }
            }
            catch (OperationCanceledException) when (manualAbortToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                abortedManually = true;
                runNotes.Add($"Manually aborted during pillar '{pillarId}'.");
                break;
            }
        }

        if (abortedManually || manualAbortToken.IsCancellationRequested)
        {
            abortedManually = true;
            if (!runNotes.Any(n => n.Contains("aborted", StringComparison.OrdinalIgnoreCase)))
            {
                runNotes.Add("Run was manually aborted before completion.");
            }
        }

        if (crashWrapper?.LatestUpdatedRuntime is { } recoveredRuntime)
        {
            runtime = ApplyRuntimeFallbacks(recoveredRuntime, options);
        }

        var completedAt = DateTimeOffset.UtcNow;

        var allRequestedComplete = !abortedManually
            && !cancellationToken.IsCancellationRequested
            && enabledPillars.Count > 0
            && enabledPillars.All(pid =>
                pillars.TryGetValue(pid, out var summary)
                && expectedCounts.TryGetValue(pid, out var expected)
                && summary.TotalItems == expected);

        var isOfficialComparable = allRequestedComplete
            && options.SuiteProfile == SuiteProfileKind.OfficialFull
            && PillarId.All.All(pid => pillars.ContainsKey(pid));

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
            SuiteManifestSha256 = suite.ManifestSha256,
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
            Pillars = pillars,
            CompositeArithmeticBps = compositeArithmetic,
            CompositeHarmonicBps = compositeHarmonic,
            CompositeWilsonLowerBps = wilsonLo,
            CompositeWilsonUpperBps = wilsonHi,
            RulerDiagnostics = rulerDiagnostics,
            CodeDiagnostics = codeDiagnostics,
            BfclDiagnostics = bfclDiagnostics,
            OneShotDiagnostics = oneShotDiagnostics,
            BidiPerturbDiagnostics = bidiPerturbDiagnostics,
            AllItemsSorted = allItemsSorted,
            RunDirectory = runDirectory,
            RunNotes = runNotes,
            ServerCrashCount = crashWrapper?.CrashCount ?? 0,
            ServerCrashRetriesUsed = crashWrapper?.RetriesUsed ?? 0,
            EffectiveReasoningLevel = effectiveReasoning
        };

        ReasoningAnalyticsCalculator.EnrichAndSummarize(runResult);

        progress?.Invoke($"Writing run artifacts to '{runDirectory}'...");
        ReportWriter.WriteRunArtifacts(runResult, runDirectory);

        progress?.Invoke($"Archiving run to '{archiveRoot}'...");
        ArchiveStore.Save(runResult, archiveRoot);

        var archiveRecords = !string.IsNullOrWhiteSpace(options.ArchiveDirectory)
            ? ArchiveStore.LoadFromDirectory(archiveRoot)
            : ArchiveStore.LoadAll(paths);

        ComparisonHtmlWriter.WriteReports(archiveRecords, archiveRoot);
        return runResult;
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
        CancellationToken manualAbortToken = default)
    {
        ArgumentNullException.ThrowIfNull(existingRecord);
        ArgumentNullException.ThrowIfNull(endpointOptions);
        ArgumentNullException.ThrowIfNull(paths);

        if (string.Equals(pillarId, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase))
        {
            return await AugmentArchivedRunWithOneShotAsync(
                existingRecord,
                specificTaskIds: null,
                endpointOptions,
                paths,
                progress,
                streamProgress,
                itemCompleted,
                cancellationToken,
                manualAbortToken).ConfigureAwait(false);
        }

        if (!string.Equals(pillarId, PillarId.BidiPerturb, StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException($"Augmenting pillar '{pillarId}' is not supported; only '{PillarId.BidiPerturb}' and '{PillarId.OneShotRepo}' can be backfilled.");
        }

        var suite = SuiteManifestLoader.LoadOrThrow(paths.AssetRoot);
        var normReason = ReasoningLevel.Normalize(existingRecord.EffectiveReasoningLevel);
        var targetProfile = existingRecord.SuiteProfile == SuiteProfileKind.QuickScreening
            ? SuiteProfileKind.QuickScreening
            : SuiteProfileKind.OfficialFull;

        var augOptions = endpointOptions with
        {
            Model = !string.IsNullOrWhiteSpace(endpointOptions.Model) ? endpointOptions.Model : existingRecord.ModelId,
            SuiteProfile = targetProfile,
            Seed = existingRecord.Seed,
            ReasoningEffort = normReason,
            DisableThinking = string.Equals(normReason, "off", StringComparison.Ordinal),
            ReasoningBudgetTokens = existingRecord.ReasoningBudgetTokens ?? endpointOptions.ReasoningBudgetTokens
        };

        var requestTimeout = augOptions.TimeoutSeconds > 0
            ? TimeSpan.FromSeconds(augOptions.TimeoutSeconds)
            : BenchmarkDefaults.OfficialRequestTimeout;
        using var client = new LlamaCppClient(requestTimeout, augOptions.HttpMessageHandler, augOptions.ServerApiKey);
        var evalResult = await BidiPerturbEvaluator.EvaluateAsync(
            suite.BidiPerturb,
            augOptions,
            client,
            progress,
            streamProgress,
            cancellationToken,
            manualAbortToken,
            itemCompleted).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        manualAbortToken.ThrowIfCancellationRequested();
        if (evalResult.Summary.ExecutedItems != evalResult.Summary.TotalItems)
        {
            throw new InvalidOperationException(
                $"Pillar '{PillarId.BidiPerturb}' augmentation incomplete ({evalResult.Summary.ExecutedItems}/{evalResult.Summary.TotalItems} quartets).");
        }

        var runResultJsonPath = !string.IsNullOrWhiteSpace(existingRecord.RunDirectory)
            ? Path.Combine(existingRecord.RunDirectory, "run_result.json")
            : null;

        ArchivedRunRecord updatedRecord;
        if (!string.IsNullOrWhiteSpace(runResultJsonPath) && File.Exists(runResultJsonPath))
        {
            var rawJson = File.ReadAllText(runResultJsonPath, Encoding.UTF8);
            var existingRun = JsonSerializer.Deserialize<BenchmarkRunResult>(rawJson, AugmentJsonOptions)
                ?? throw new InvalidDataException($"Could not deserialize '{runResultJsonPath}'.");

            var updatedPillars = new Dictionary<string, PillarSummaryResult>(existingRun.Pillars, StringComparer.OrdinalIgnoreCase)
            {
                [PillarId.BidiPerturb] = evalResult.Summary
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
            notes.Add($"Augmented pillar '{PillarId.BidiPerturb}' on {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC (Score={evalResult.Summary.ScoreBps} bps).");

            var allPillarsComplete = PillarId.All.All(pid => updatedPillars.ContainsKey(pid)) && existingRun.IsComplete;
            var updatedRun = new BenchmarkRunResult
            {
                RecordId = existingRun.RecordId,
                RunId = existingRun.RunId,
                ToolVersion = BenchmarkDefaults.ToolVersion,
                SuiteId = existingRun.SuiteId,
                SuiteManifestSha256 = suite.ManifestSha256,
                SuiteProfile = existingRun.SuiteProfile,
                IsComplete = existingRun.IsComplete,
                IsOfficialComparable = existingRun.SuiteProfile == SuiteProfileKind.OfficialFull && allPillarsComplete,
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
                CompositeWilsonLowerBps = wilsonLo,
                CompositeWilsonUpperBps = wilsonHi,
                RulerDiagnostics = existingRun.RulerDiagnostics,
                CodeDiagnostics = existingRun.CodeDiagnostics,
                BfclDiagnostics = existingRun.BfclDiagnostics,
                OneShotDiagnostics = existingRun.OneShotDiagnostics,
                BidiPerturbDiagnostics = evalResult.Diagnostics,
                AllItemsSorted = sortedItems,
                RunDirectory = existingRun.RunDirectory,
                RunNotes = notes,
                ServerCrashCount = existingRun.ServerCrashCount,
                ServerCrashRetriesUsed = existingRun.ServerCrashRetriesUsed,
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
            updatedRecord = BuildAugmentedArchiveRecordDirect(existingRecord, evalResult, suite.ManifestSha256);
        }

        ArchiveStore.SaveOrReplace(updatedRecord, paths.ArchiveRoot);

        var archiveRecords = ArchiveStore.LoadAll(paths);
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
            .Where(i => string.Equals(i.PillarId, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase))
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

        var evalResult = await OneShotEvaluator.EvaluateAsync(
            suite.OneShotRepo,
            augOptions,
            client,
            toolchain,
            progress,
            streamProgress,
            cancellationToken,
            manualAbortToken,
            itemCompleted,
            outputRunDirectory: runDir,
            taskIdFilter: targetTaskIds).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        manualAbortToken.ThrowIfCancellationRequested();

        var taskOrder = suite.OneShotRepo.Tasks
            .Select((t, idx) => (t.Id, idx))
            .ToDictionary(x => x.Id, x => x.idx, StringComparer.OrdinalIgnoreCase);

        var diskReviews = OneShotArtifactStore.LoadManualReviews(runDir);
        var runResultJsonPath = Path.Combine(runDir, "run_result.json");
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
            notes.Add($"Augmented One-Shot tasks [{string.Join(",", targetTaskIds.OrderBy(x => x))}] on {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC (Score={pillarScoreBps} bps).");

            var allPillarsComplete = PillarId.All.All(pid => updatedPillars.ContainsKey(pid)) && existingRun.IsComplete;
            var updatedRun = new BenchmarkRunResult
            {
                RecordId = existingRun.RecordId,
                RunId = existingRun.RunId,
                ToolVersion = BenchmarkDefaults.ToolVersion,
                SuiteId = existingRun.SuiteId,
                SuiteManifestSha256 = suite.ManifestSha256,
                SuiteProfile = existingRun.SuiteProfile,
                IsComplete = existingRun.IsComplete,
                IsOfficialComparable = existingRun.SuiteProfile == SuiteProfileKind.OfficialFull && allPillarsComplete,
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
                AllItemsSorted = sortedItems,
                RunDirectory = runDir,
                RunNotes = notes,
                ServerCrashCount = existingRun.ServerCrashCount,
                ServerCrashRetriesUsed = existingRun.ServerCrashRetriesUsed,
                EffectiveReasoningLevel = existingRun.EffectiveReasoningLevel
            };

            ReasoningAnalyticsCalculator.EnrichAndSummarize(updatedRun);
            ReportWriter.WriteRunArtifacts(updatedRun, runDir);
            updatedRecord = ArchiveStore.ToArchivedRecord(updatedRun);
        }
        else
        {
            updatedRecord = BuildAugmentedOneShotArchiveRecordDirect(existingRecord, evalResult, suite.ManifestSha256, runDir, diskReviews, taskOrder);
        }

        ArchiveStore.SaveOrReplace(updatedRecord, paths.ArchiveRoot);
        var archiveRecords = ArchiveStore.LoadAll(paths);
        ComparisonHtmlWriter.WriteReports(archiveRecords, paths.ArchiveRoot);
        return updatedRecord;
    }

    private static ArchivedRunRecord BuildAugmentedOneShotArchiveRecordDirect(
        ArchivedRunRecord existing,
        OneShotEvaluationResult evalResult,
        string manifestSha,
        string runDir,
        Dictionary<string, OneShotManualReview> diskReviews,
        Dictionary<string, int> taskOrder)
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
                PrefillTokPerSec = item.PrefillTokPerSec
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

        return existing with
        {
            SuiteManifestSha256 = manifestSha,
            RunDirectory = runDir,
            CompositeArithmeticBps = compArith,
            CompositeHarmonicBps = compHarm,
            CompositeWilsonLowerBps = cWLo,
            CompositeWilsonUpperBps = cWHi,
            PillarScores = snapshots,
            OneShotDiagnostics = mergedDiag,
            Items = allItems
        };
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
        BidiPerturbEvaluationResult evalResult,
        string manifestSha)
    {
        var snapshots = new Dictionary<string, PillarScoreSnapshot>(existing.PillarScores, StringComparer.OrdinalIgnoreCase)
        {
            [PillarId.BidiPerturb] = new PillarScoreSnapshot
            {
                PillarId = evalResult.Summary.PillarId,
                DisplayName = evalResult.Summary.DisplayName,
                ScoreBps = evalResult.Summary.ScoreBps,
                WilsonLowerBps = evalResult.Summary.WilsonLowerBps,
                WilsonUpperBps = evalResult.Summary.WilsonUpperBps,
                ExecutedItems = evalResult.Summary.ExecutedItems,
                PassedItems = evalResult.Summary.PassedItems,
                SkippedItems = evalResult.Summary.SkippedItems,
                TotalItems = evalResult.Summary.TotalItems,
                DurationMs = evalResult.Summary.DurationMs
            }
        };

        var compositeInputs = (existing.SuiteProfile == SuiteProfileKind.OfficialFull || PillarId.All.All(snapshots.ContainsKey))
            ? PillarId.All.Select(pid => snapshots.TryGetValue(pid, out var p) ? p.ScoreBps : 0L).ToList()
            : PillarId.All.Where(snapshots.ContainsKey).Select(pid => snapshots[pid].ScoreBps).ToList();

        var compArith = ScoringKernel.ArithmeticCompositeBps(compositeInputs);
        var compHarm = ScoringKernel.HarmonicCompositeBps(compositeInputs);

        var items = existing.Items
            .Where(i => !string.Equals(i.PillarId, PillarId.BidiPerturb, StringComparison.OrdinalIgnoreCase))
            .ToList();
        items.AddRange(evalResult.Summary.Items.Select(item => new ArchivedItemScore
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
            PrefillTokPerSec = item.PrefillTokPerSec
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
            IsComplete = existing.IsComplete,
            IsOfficialComparable = existing.SuiteProfile == SuiteProfileKind.OfficialFull
                                   && existing.IsComplete
                                   && PillarId.All.All(snapshots.ContainsKey),
            StartedAt = existing.StartedAt,
            CompletedAt = existing.CompletedAt,
            ModelId = existing.ModelId,
            ModelFamily = existing.ModelFamily,
            Quant = existing.Quant,
            QuantMethod = existing.QuantMethod,
            ModelGroupKey = existing.ModelGroupKey,
            Engine = existing.Engine,
            EngineVersion = existing.EngineVersion,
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
            RulerDiagnostics = existing.RulerDiagnostics,
            CodeDiagnostics = existing.CodeDiagnostics,
            BfclDiagnostics = existing.BfclDiagnostics,
            OneShotDiagnostics = existing.OneShotDiagnostics,
            BidiPerturbDiagnostics = evalResult.Diagnostics,
            ReasoningAnalytics = analytics,
            MeanPrefillTokPerSec = ppsVals.Count > 0 ? Math.Round(ppsVals.Average(), 2) : null,
            MeanGenTokPerSec = gpsVals.Count > 0 ? Math.Round(gpsVals.Average(), 2) : null,
            TotalDurationMs = totalDuration,
            RunDirectory = existing.RunDirectory,
            CampaignId = existing.CampaignId,
            CampaignItemLabel = existing.CampaignItemLabel,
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

    private static string? ResolveExplicitDataRoot(BenchmarkOptions options)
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

        return new ServerRuntimeInfo
        {
            Engine = runtime.Engine,
            EngineVersion = runtime.EngineVersion,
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
            ContextSize = contextSize,
            EffectiveContextPerSlot = runtime.EffectiveContextPerSlot,
            ModelTrainContextSize = modelTrainCtx,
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
            KvTypeK = kvK,
            KvTypeV = kvV,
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
            default:
                var set = new HashSet<string>(options.EnabledPillars ?? PillarId.All, StringComparer.OrdinalIgnoreCase);
                return PillarId.All.Where(p => set.Contains(p)).ToList();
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
            [PillarId.BidiPerturb] = isQuick ? suite.BidiPerturb.Quartets.Count(q => q.QuickSubset) : suite.BidiPerturb.Quartets.Count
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
