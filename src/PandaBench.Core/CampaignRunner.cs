using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PandaBench.Core;

public static class CampaignItemStatus
{
    public const string Pending = "Pending";
    public const string Switching = "Switching";
    public const string Running = "Running";
    public const string Completed = "Completed";
    public const string Failed = "Failed";
    public const string Skipped = "Skipped";
}

public sealed record CampaignPlan
{
    public string? AutoTunerUrl { get; init; }
    public string? AutoTunerToken { get; init; }
    public string? AutoTunerSidecarPath { get; init; }
    public IReadOnlyList<string> SelectedModelIds { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> SelectedRuntimeIds { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> KvSweepModes { get; init; } = ["default"];
    public IReadOnlyList<string> ReasoningSweepLevels { get; init; } = ["default"];
    public int? ReasoningBudgetTokens { get; init; }
    public int? MaxContextCapTokens { get; init; }
    public BenchmarkOptions BaseOptions { get; init; } = new();
    public int Repeats { get; init; } = 1;
    public bool ForceRestartOnSwitch { get; init; }
    public bool ResetModelSettingsAfterSweep { get; init; } = true;
    public bool StopServerWhenDone { get; init; }
    public bool ForceStopManualServer { get; init; }
    public bool ResumeCompletedFromArchive { get; init; }
    public TimeSpan SwitchTimeout { get; init; } = TimeSpan.FromMinutes(15);

    [JsonIgnore]
    public HttpMessageHandler? AutoTunerHttpHandler { get; init; }

    [JsonIgnore]
    public HttpMessageHandler? LlamaHttpHandler { get; init; }
}

public sealed class CampaignMatrixItem
{
    public int Index { get; init; }
    public int TotalCount { get; init; }
    public string ModelId { get; set; } = string.Empty;
    public string RuntimeId { get; set; } = string.Empty;
    public string KvMode { get; init; } = "default";
    public string ReasoningLevel { get; init; } = "default";
    public int RepeatIndex { get; init; } = 1;
    public string Status { get; set; } = CampaignItemStatus.Pending;
    public long CompositeHarmonicBps { get; set; }
    public long ReasoningTokensPerItem { get; set; }
    public int EffectiveContextK { get; set; }
    public long DurationMs { get; set; }
    public string Message { get; set; } = string.Empty;
    public string RecordId { get; set; } = string.Empty;
}

public sealed class CampaignResult
{
    public string CampaignId { get; init; } = string.Empty;
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset CompletedAt { get; set; }
    public IReadOnlyList<CampaignMatrixItem> Items { get; init; } = Array.Empty<CampaignMatrixItem>();
    public IReadOnlyList<BenchmarkRunResult> CompletedRuns { get; init; } = Array.Empty<BenchmarkRunResult>();
    public bool WasAborted { get; init; }
    public bool StoppedAfterRun { get; init; }
}

/// <summary>
/// Orchestrates automated multi-model / multi-runtime / KV-cache / reasoning-level campaign
/// sweeps through AutoTuner with downward-only anti-OOM <c>ctx_size</c> clamping, graceful
/// HTTP 400/422 thinking-control fallbacks, crash recovery, and clean settings restoration.
/// </summary>
public static class CampaignRunner
{
    public static async Task<CampaignResult> RunAsync(
        CampaignPlan plan,
        Action<CampaignMatrixItem>? itemUpdated = null,
        Func<bool>? shouldStopAfterCurrentRun = null,
        Action<string>? progress = null,
        IProgress<ChatStreamDelta>? streamProgress = null,
        Action<PillarItemResult>? itemCompleted = null,
        CancellationToken cancellationToken = default,
        CancellationToken manualAbortToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var selectedModels = (plan.SelectedModelIds ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (selectedModels.Count == 0)
        {
            throw new ArgumentException("At least one model must be selected for a campaign.", nameof(plan));
        }

        var connection = AutoTunerDiscovery.Discover(plan.AutoTunerUrl, plan.AutoTunerToken, plan.AutoTunerSidecarPath)
            ?? throw new InvalidOperationException(
                "Could not discover AutoTuner control API URL. Provide AutoTunerUrl or ensure control_api.json is configured.");

        var selectedRuntimes = (plan.SelectedRuntimeIds ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (selectedRuntimes.Count == 0)
        {
            selectedRuntimes.Add(string.Empty);
        }

        var kvModes = NormalizeKvModes(plan.KvSweepModes);
        var reasoningLevels = NormalizeReasoningLevels(plan.ReasoningSweepLevels);
        var repeats = Math.Max(1, plan.Repeats);

        var campaignId = $"camp_{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}";
        var startedAt = DateTimeOffset.UtcNow;

        var matrixItems = BuildCartesianMatrix(selectedModels, selectedRuntimes, kvModes, reasoningLevels, repeats);
        foreach (var item in matrixItems)
        {
            itemUpdated?.Invoke(item);
        }

        using var client = new AutoTunerClient(
            connection,
            handler: plan.AutoTunerHttpHandler,
            timeout: plan.SwitchTimeout + TimeSpan.FromMinutes(5));

        progress?.Invoke($"Connecting to AutoTuner at {connection.BaseUrl}...");
        var health = await client.GetHealthAsync(cancellationToken).ConfigureAwait(false);
        var catalogModels = await client.GetModelsAsync(cancellationToken).ConfigureAwait(false);
        var catalogRuntimes = await client.GetRuntimesAsync(cancellationToken).ConfigureAwait(false);

        var modelMap = catalogModels.ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);
        var runtimeMap = catalogRuntimes.ToDictionary(r => r.Id, StringComparer.OrdinalIgnoreCase);

        // Resolve human-friendly model names/prefixes and backend shorthands ("hip", "vulkan")
        // against the AutoTuner catalogue before entering the execution loop.
        foreach (var item in matrixItems)
        {
            var resolvedModel = ResolveCatalogModelId(item.ModelId, catalogModels);
            if (!string.Equals(resolvedModel, item.ModelId, StringComparison.Ordinal))
            {
                item.ModelId = resolvedModel;
            }

            modelMap.TryGetValue(item.ModelId, out var mInfo);
            var resolvedRuntime = ResolveRuntimeIdForModel(item.RuntimeId, mInfo, catalogRuntimes, runtimeMap);
            if (!string.Equals(resolvedRuntime, item.RuntimeId, StringComparison.Ordinal))
            {
                item.RuntimeId = resolvedRuntime;
            }
        }

        var sharedToolchain = plan.BaseOptions.ToolchainOverride
            ?? await ToolchainLocator.DiscoverAsync(validateVersions: true, cancellationToken: cancellationToken).ConfigureAwait(false);

        IReadOnlyList<ArchivedRunRecord> existingArchiveRecords = Array.Empty<ArchivedRunRecord>();
        BenchmarkPathSet? resumePaths = null;
        IReadOnlyList<string> resumeEnabledPillars = Array.Empty<string>();
        Dictionary<string, int>? resumeExpectedCounts = null;
        if (plan.ResumeCompletedFromArchive)
        {
            resumePaths = BenchmarkPathResolver.Resolve(new BenchmarkPathResolutionOptions
            {
                ExplicitAssetRoot = plan.BaseOptions.AssetDirectory,
                ExplicitDataRoot = BenchmarkRunner.ResolveExplicitDataRoot(plan.BaseOptions)
            });
            var resolvedArchiveRoot = !string.IsNullOrWhiteSpace(plan.BaseOptions.ArchiveDirectory)
                ? Path.GetFullPath(plan.BaseOptions.ArchiveDirectory)
                : resumePaths.ArchiveRoot;
            var useSharedPool = string.IsNullOrWhiteSpace(plan.BaseOptions.ArchiveDirectory)
                                || BenchmarkPathResolver.SamePath(resolvedArchiveRoot, resumePaths.ArchiveRoot);
            existingArchiveRecords = useSharedPool
                ? ArchiveStore.LoadAll(resumePaths)
                : ArchiveStore.LoadFromDirectory(resolvedArchiveRoot);
            if (existingArchiveRecords.Count > 0)
            {
                progress?.Invoke($"Resume mode enabled: loaded {existingArchiveRecords.Count} archived run(s) from '{resolvedArchiveRoot}'.");
                if (existingArchiveRecords.Any(r => !r.IsComplete && !r.IsHistoricalImport))
                {
                    var resumeSuite = SuiteManifestLoader.LoadOrThrow(resumePaths.AssetRoot);
                    resumeEnabledPillars = BenchmarkRunner.GetResolvedEnabledPillars(plan.BaseOptions);
                    resumeExpectedCounts = BenchmarkRunner.GetExpectedPillarCounts(resumeSuite, plan.BaseOptions.SuiteProfile, plan.BaseOptions);
                }
            }
        }

        var completedRuns = new List<BenchmarkRunResult>();
        var patchedScopes = new Dictionary<PatchedScopeKey, SavedProfileBaseline>();
        var kvPatchedScopes = new HashSet<PatchedScopeKey>();
        var ctxPatchedScopes = new HashSet<PatchedScopeKey>();
        var thinkingPatchedScopes = new HashSet<PatchedScopeKey>();
        var wasAborted = false;
        var stoppedAfterRun = false;

        try
        {
            PatchedScopeKey? activeScopeForReset = null;

            for (var idx = 0; idx < matrixItems.Count; idx++)
            {
                var item = matrixItems[idx];

                if (cancellationToken.IsCancellationRequested || manualAbortToken.IsCancellationRequested)
                {
                    wasAborted = true;
                    MarkRemainingSkipped(matrixItems, idx, "Campaign aborted.", itemUpdated);
                    break;
                }

                if (idx > 0 && shouldStopAfterCurrentRun?.Invoke() == true)
                {
                    stoppedAfterRun = true;
                    MarkRemainingSkipped(matrixItems, idx, "Stopped after previous run.", itemUpdated);
                    break;
                }

                var runtimeIdParam = string.IsNullOrWhiteSpace(item.RuntimeId) ? null : item.RuntimeId;
                modelMap.TryGetValue(item.ModelId, out var resumeCatalogModel);
                AutoTunerRuntime? resumeCatalogRuntime = null;
                if (!string.IsNullOrWhiteSpace(item.RuntimeId))
                {
                    runtimeMap.TryGetValue(item.RuntimeId, out resumeCatalogRuntime);
                }

                ArchivedRunRecord? partialArchiveMatch = null;
                if (plan.ResumeCompletedFromArchive)
                {
                    if (FindExistingCompletedArchiveMatch(
                            existingArchiveRecords,
                            item,
                            plan.BaseOptions.SuiteProfile,
                            resumeCatalogModel,
                            resumeCatalogRuntime) is { } matchedRecord)
                    {
                        item.Status = CampaignItemStatus.Skipped;
                        item.CompositeHarmonicBps = matchedRecord.CompositeHarmonicBps;
                        item.ReasoningTokensPerItem = matchedRecord.ReasoningAnalytics.MeanThinkingTokensPerItem;
                        item.EffectiveContextK = matchedRecord.RulerDiagnostics?.EffectiveContextK ?? 0;
                        item.DurationMs = matchedRecord.TotalDurationMs;
                        item.RecordId = matchedRecord.RecordId;
                        item.Message = $"Resumed: already completed in archive ({matchedRecord.RecordId[..Math.Min(8, matchedRecord.RecordId.Length)]})";
                        itemUpdated?.Invoke(item);
                        progress?.Invoke($"[Campaign {item.Index}/{item.TotalCount}] SKIPPED (resume hit: {matchedRecord.ModelFamily} {matchedRecord.Backend} [{matchedRecord.EffectiveReasoningLevel}] = {matchedRecord.CompositeHarmonicBps / 100.0:0.00}%, id={matchedRecord.RecordId[..Math.Min(8, matchedRecord.RecordId.Length)]})");
                        continue;
                    }

                    if (resumeEnabledPillars.Count > 0 && resumeExpectedCounts is not null)
                    {
                        partialArchiveMatch = FindExistingPartialArchiveMatch(
                            existingArchiveRecords,
                            item,
                            plan.BaseOptions.SuiteProfile,
                            resumeCatalogModel,
                            resumeCatalogRuntime,
                            resumeEnabledPillars,
                            resumeExpectedCounts);
                    }
                }

                var currentScope = PatchedScopeKey.Create(item.ModelId, runtimeIdParam);

                if (activeScopeForReset is PatchedScopeKey prevScope
                    && !prevScope.Equals(currentScope)
                    && plan.ResetModelSettingsAfterSweep
                    && patchedScopes.Remove(prevScope, out var prevBaseline))
                {
                    kvPatchedScopes.Remove(prevScope);
                    ctxPatchedScopes.Remove(prevScope);
                    thinkingPatchedScopes.Remove(prevScope);
                    await TryRestoreModelSettingsAsync(
                        client,
                        prevBaseline,
                        progress,
                        allowStop: true,
                        forceStopManual: plan.ForceStopManualServer,
                        cancellationToken).ConfigureAwait(false);
                }

                activeScopeForReset = currentScope;
                var itemSw = Stopwatch.StartNew();

                try
                {
                    item.Status = CampaignItemStatus.Switching;
                    item.Message = $"Switching to {item.ModelId} ({FormatRuntimeLabel(item.RuntimeId)}, kv={item.KvMode}, reason={item.ReasoningLevel})...";
                    itemUpdated?.Invoke(item);
                    progress?.Invoke($"[Campaign {item.Index}/{item.TotalCount}] {item.Message}");

                    modelMap.TryGetValue(item.ModelId, out var catalogModel);
                    AutoTunerRuntime? catalogRuntime = null;
                    if (!string.IsNullOrWhiteSpace(item.RuntimeId))
                    {
                        runtimeMap.TryGetValue(item.RuntimeId, out catalogRuntime);
                    }

                    var isDefaultKv = string.Equals(item.KvMode, "default", StringComparison.OrdinalIgnoreCase);
                    var isDefaultReasoning = string.Equals(ReasoningLevel.Normalize(item.ReasoningLevel), "default", StringComparison.Ordinal);

                    // If we previously patched kv_type_k, ctx_size, or thinking overrides in this (model, runtime) scope and now need defaults, restore cleanly first.
                    var restoredScopeBeforeItem = false;
                    if ((isDefaultKv && kvPatchedScopes.Contains(currentScope))
                        || (isDefaultKv && plan.MaxContextCapTokens is null && ctxPatchedScopes.Contains(currentScope))
                        || (isDefaultReasoning && thinkingPatchedScopes.Contains(currentScope)))
                    {
                        if (patchedScopes.Remove(currentScope, out var existingBaseline))
                        {
                            await TryRestoreModelSettingsAsync(
                                client,
                                existingBaseline,
                                progress,
                                allowStop: true,
                                forceStopManual: plan.ForceStopManualServer,
                                cancellationToken).ConfigureAwait(false);
                        }

                        kvPatchedScopes.Remove(currentScope);
                        ctxPatchedScopes.Remove(currentScope);
                        thinkingPatchedScopes.Remove(currentScope);
                        restoredScopeBeforeItem = true;
                    }

                    // If switching across different models or runtimes, unload first so AutoTuner's
                    // `/settings` VRAM/RAM fit check evaluates against free memory rather than failing 409.
                    AutoTunerStatus? preSwitchStatus = null;
                    try
                    {
                        preSwitchStatus = await client.GetStatusAsync(cancellationToken).ConfigureAwait(false);
                        var hasActiveModel = !string.IsNullOrWhiteSpace(preSwitchStatus.ActiveModel) || preSwitchStatus.IsReady;
                        var modelDiffers = !string.Equals(preSwitchStatus.ActiveModel, item.ModelId, StringComparison.OrdinalIgnoreCase);
                        var runtimeDiffers = runtimeIdParam is not null
                            && !string.Equals(preSwitchStatus.ActiveRuntime, runtimeIdParam, StringComparison.OrdinalIgnoreCase);
                        if (hasActiveModel && (modelDiffers || runtimeDiffers))
                        {
                            if (preSwitchStatus.IsManualServer && !plan.ForceStopManualServer)
                            {
                                throw new InvalidOperationException(
                                    $"AutoTuner has a manually launched GUI server running ('{preSwitchStatus.ActiveModel ?? "unknown"}' on '{preSwitchStatus.ActiveRuntime ?? "default"}', managed_by=manual). Stop it in AutoTuner or enable --force-stop to switch models.");
                            }

                            progress?.Invoke($"[Campaign {item.Index}/{item.TotalCount}] Stopping active server '{preSwitchStatus.ActiveModel}' ({preSwitchStatus.ActiveRuntime ?? "default"}) before switching...");
                            await client.StopAsync(force: plan.ForceStopManualServer, cancellationToken).ConfigureAwait(false);
                            preSwitchStatus = await client.GetStatusAsync(cancellationToken).ConfigureAwait(false);
                        }
                    }
                    catch (AutoTunerApiException)
                    {
                        // Best-effort pre-stop; GetSettingsAsync / SwitchAsync retry handles conflicts cleanly.
                    }

                    var (settingsSnapshot, baselineKnown) = await GetSettingsWithConflictRetryAsync(
                        client,
                        item,
                        runtimeIdParam,
                        plan.ForceStopManualServer,
                        progress,
                        cancellationToken).ConfigureAwait(false);
                    var scopeBaseline = CaptureProfileBaseline(item.ModelId, runtimeIdParam, settingsSnapshot, baselineKnown, preSwitchStatus);

                    var autoTunerCtx = ExtractAutoTunerContextSize(settingsSnapshot, catalogModel);
                    var modelNativeCtx = ExtractModelNativeContextSize(settingsSnapshot, catalogModel, item.ModelId);
                    var patchCtx = ComputeDownwardOnlyContextPatch(plan.MaxContextCapTokens, autoTunerCtx, modelNativeCtx);

                    var resetThinkingToDefault = isDefaultReasoning
                        && (thinkingPatchedScopes.Contains(currentScope) || HasNonAutoReasoningInValues(settingsSnapshot, scopeBaseline));

                    var (switchSettings, hasThinkingKeys) = BuildSwitchSettings(
                        item.KvMode,
                        item.ReasoningLevel,
                        plan.ReasoningBudgetTokens,
                        patchCtx,
                        scopeBaseline,
                        resetThinkingToDefault: resetThinkingToDefault);
                    var appliedThinkingKeys = hasThinkingKeys;
                    Dictionary<string, object?>? appliedSwitchSettings = switchSettings.Count > 0
                        ? new Dictionary<string, object?>(switchSettings, StringComparer.Ordinal)
                        : null;

                    if (switchSettings.Count > 0 && scopeBaseline.BaselineKnown)
                    {
                        patchedScopes.TryAdd(currentScope, scopeBaseline);
                    }

                    var effectiveForceRestart = plan.ForceRestartOnSwitch || restoredScopeBeforeItem;
                    AutoTunerStatus status;
                    try
                    {
                        status = await client.SwitchAsync(
                            item.ModelId,
                            runtimeIdParam,
                            plan.SwitchTimeout,
                            progress: progress,
                            cancellationToken: cancellationToken,
                            settings: appliedSwitchSettings,
                            forceRestart: effectiveForceRestart).ConfigureAwait(false);
                    }
                    catch (AutoTunerApiException ex) when (switchSettings.Count > 0 && ex.Status is 400 or 422)
                    {
                        var translated = TranslateToValuesSchema(switchSettings);
                        if (translated.Count > 0)
                        {
                            try
                            {
                                progress?.Invoke($"[Campaign {item.Index}/{item.TotalCount}] AutoTuner returned HTTP {ex.Status}; retrying switch using values-schema keys...");
                                appliedSwitchSettings = new Dictionary<string, object?>(translated, StringComparer.Ordinal);
                                status = await client.SwitchAsync(
                                    item.ModelId,
                                    runtimeIdParam,
                                    plan.SwitchTimeout,
                                    progress: progress,
                                    cancellationToken: cancellationToken,
                                    settings: appliedSwitchSettings,
                                    forceRestart: effectiveForceRestart).ConfigureAwait(false);
                            }
                            catch (AutoTunerApiException ex2) when (hasThinkingKeys && ex2.Status is 400 or 422)
                            {
                                progress?.Invoke($"[Campaign {item.Index}/{item.TotalCount}] AutoTuner rejected thinking control keys (HTTP {ex2.Status}); retrying switch without thinking keys...");
                                StripThinkingKeys(switchSettings);
                                appliedThinkingKeys = false;
                                var fallbackTranslated = TranslateToValuesSchema(switchSettings);
                                appliedSwitchSettings = fallbackTranslated.Count > 0
                                    ? new Dictionary<string, object?>(fallbackTranslated, StringComparer.Ordinal)
                                    : null;
                                status = await client.SwitchAsync(
                                    item.ModelId,
                                    runtimeIdParam,
                                    plan.SwitchTimeout,
                                    progress: progress,
                                    cancellationToken: cancellationToken,
                                    settings: appliedSwitchSettings,
                                    forceRestart: effectiveForceRestart).ConfigureAwait(false);
                            }
                        }
                        else if (hasThinkingKeys)
                        {
                            progress?.Invoke($"[Campaign {item.Index}/{item.TotalCount}] AutoTuner rejected thinking control keys (HTTP {ex.Status}); retrying switch without thinking keys...");
                            StripThinkingKeys(switchSettings);
                            appliedThinkingKeys = false;
                            appliedSwitchSettings = switchSettings.Count > 0
                                ? new Dictionary<string, object?>(switchSettings, StringComparer.Ordinal)
                                : null;
                            status = await client.SwitchAsync(
                                item.ModelId,
                                runtimeIdParam,
                                plan.SwitchTimeout,
                                progress: progress,
                                cancellationToken: cancellationToken,
                                settings: appliedSwitchSettings,
                                forceRestart: effectiveForceRestart).ConfigureAwait(false);
                        }
                        else
                        {
                            throw;
                        }
                    }

                    if (switchSettings.Count > 0)
                    {
                        if (scopeBaseline.BaselineKnown)
                        {
                            patchedScopes.TryAdd(currentScope, scopeBaseline);
                        }

                        if (switchSettings.ContainsKey("kv_type_k"))
                        {
                            kvPatchedScopes.Add(currentScope);
                        }

                        if (switchSettings.ContainsKey("ctx_size"))
                        {
                            ctxPatchedScopes.Add(currentScope);
                        }

                        if (appliedThinkingKeys)
                        {
                            if (isDefaultReasoning)
                            {
                                thinkingPatchedScopes.Remove(currentScope);
                            }
                            else
                            {
                                thinkingPatchedScopes.Add(currentScope);
                            }
                        }
                    }

                    if (string.IsNullOrWhiteSpace(status.BackendUrl))
                    {
                        itemSw.Stop();
                        item.Status = CampaignItemStatus.Failed;
                        item.DurationMs = itemSw.ElapsedMilliseconds;
                        item.Message = "AutoTuner switch completed without backend_url.";
                        itemUpdated?.Invoke(item);
                        continue;
                    }

                    var backendUrl = AutoTunerDiscovery.NormalizeBaseUrl(status.BackendUrl);
                    var resolvedModel = FirstNonEmpty(status.Alias, status.ActiveModel, status.Model?.Id, item.ModelId)!;
                    var resolvedApiKey = !string.IsNullOrWhiteSpace(status.BackendApiKey)
                        ? status.BackendApiKey
                        : plan.BaseOptions.ServerApiKey;

                    var presetRuntime = status.ToRuntimeInfo(health.Version, catalogModel);
                    if (catalogRuntime is not null && string.Equals(presetRuntime.Backend, ServerRuntimeInfo.UnknownValue, StringComparison.OrdinalIgnoreCase))
                    {
                        presetRuntime = WithFallbackBackend(presetRuntime, catalogRuntime);
                    }

                    var crashRecoveryHandler = new AutoTunerServerCrashRecoveryHandler(
                        client,
                        item.ModelId,
                        runtimeIdParam,
                        appliedSwitchSettings,
                        plan.SwitchTimeout,
                        health.Version,
                        catalogModel);

                    var itemOutputDir = !string.IsNullOrWhiteSpace(plan.BaseOptions.OutputDirectory)
                        ? Path.Combine(
                            Path.GetFullPath(plan.BaseOptions.OutputDirectory),
                            $"item_{item.Index:D3}_{TextUtil.SafeFileNamePart(item.ModelId)}_{TextUtil.SafeFileNamePart(item.KvMode)}_{TextUtil.SafeFileNamePart(item.ReasoningLevel)}_r{item.RepeatIndex}")
                        : null;

                    var reportedEffectiveCtx = status.Launch?.EffectiveCtxPerSlot is > 0
                        ? status.Launch.EffectiveCtxPerSlot
                        : (patchCtx ?? autoTunerCtx);

                    var swarmParallelController = new AutoTunerSwarmParallelController(
                        client,
                        item.ModelId,
                        runtimeIdParam,
                        appliedSwitchSettings,
                        plan.SwitchTimeout,
                        restoreRunningBaselineOnDispose: true);

                    var runOptions = plan.BaseOptions with
                    {
                        ServerUrl = backendUrl,
                        ServerApiKey = resolvedApiKey,
                        Model = resolvedModel,
                        Repeats = 1,
                        ReasoningEffort = item.ReasoningLevel,
                        DisableThinking = string.Equals(item.ReasoningLevel, "off", StringComparison.Ordinal),
                        ReasoningBudgetTokens = plan.ReasoningBudgetTokens,
                        KvSweepOverride = string.Equals(item.KvMode, "default", StringComparison.OrdinalIgnoreCase) ? null : item.KvMode,
                        RequestedContextSize = reportedEffectiveCtx,
                        PresetRuntime = presetRuntime,
                        ServerCrashRecoveryHandler = crashRecoveryHandler,
                        SwarmParallelController = swarmParallelController,
                        ToolchainOverride = sharedToolchain,
                        HttpMessageHandler = plan.LlamaHttpHandler ?? plan.BaseOptions.HttpMessageHandler,
                        OutputDirectory = itemOutputDir,
                        CampaignId = campaignId,
                        CampaignItemLabel = $"{item.ModelId} | {FormatRuntimeLabel(item.RuntimeId)} | kv={item.KvMode} | reason={item.ReasoningLevel} | #{item.RepeatIndex}"
                    };

                    item.Status = CampaignItemStatus.Running;
                    item.Message = partialArchiveMatch is not null
                        ? $"Resuming partial checkpoint {partialArchiveMatch.RecordId[..Math.Min(8, partialArchiveMatch.RecordId.Length)]} on {backendUrl}..."
                        : $"Running {resolvedModel} on {backendUrl}...";
                    itemUpdated?.Invoke(item);

                    BenchmarkRunResult runResult;
                    if (partialArchiveMatch is not null && resumePaths is not null && resumeExpectedCounts is not null)
                    {
                        var remainingPillars = resumeEnabledPillars
                            .Where(pid => BenchmarkRunner.IsPillarMissingOrErrored(partialArchiveMatch, pid, resumeExpectedCounts))
                            .ToList();
                        progress?.Invoke($"[Campaign {item.Index}/{item.TotalCount}] Resuming partial checkpoint {partialArchiveMatch.RecordId[..Math.Min(8, partialArchiveMatch.RecordId.Length)]} -> remaining pillars [{string.Join(", ", remainingPillars)}]");

                        var currentPartial = partialArchiveMatch;
                        var resumeStopSentinel = !string.IsNullOrWhiteSpace(currentPartial.RunDirectory)
                            ? Path.Combine(currentPartial.RunDirectory, ".stop_after_pillar")
                            : null;
                        foreach (var pid in remainingPillars)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (manualAbortToken.IsCancellationRequested)
                            {
                                break;
                            }

                            if (!string.IsNullOrWhiteSpace(resumeStopSentinel) && File.Exists(resumeStopSentinel))
                            {
                                progress?.Invoke($"[Campaign {item.Index}/{item.TotalCount}] Paused cleanly before pillar '{pid}' via .stop_after_pillar sentinel.");
                                break;
                            }

                            currentPartial = await BenchmarkRunner.AugmentArchivedRunWithPillarAsync(
                                currentPartial,
                                pid,
                                runOptions,
                                resumePaths,
                                progress,
                                streamProgress,
                                itemCompleted,
                                cancellationToken,
                                manualAbortToken).ConfigureAwait(false);

                            if (!string.IsNullOrWhiteSpace(resumeStopSentinel) && File.Exists(resumeStopSentinel))
                            {
                                progress?.Invoke($"[Campaign {item.Index}/{item.TotalCount}] Paused cleanly after pillar '{pid}' via .stop_after_pillar sentinel.");
                                break;
                            }
                        }

                        runResult = BenchmarkRunner.TryLoadRunResult(currentPartial.RunDirectory, out var reloaded) && reloaded is not null
                            ? reloaded
                            : new BenchmarkRunResult
                            {
                                RecordId = currentPartial.RecordId,
                                RunId = currentPartial.RunId,
                                SuiteProfile = currentPartial.SuiteProfile,
                                IsComplete = currentPartial.IsComplete,
                                IsOfficialComparable = currentPartial.IsOfficialComparable,
                                ModelId = currentPartial.ModelId,
                                ServerMetadata = runOptions.PresetRuntime ?? new ServerRuntimeInfo(),
                                CompositeArithmeticBps = currentPartial.CompositeArithmeticBps,
                                CompositeHarmonicBps = currentPartial.CompositeHarmonicBps,
                                CompositeWilsonLowerBps = currentPartial.CompositeWilsonLowerBps,
                                CompositeWilsonUpperBps = currentPartial.CompositeWilsonUpperBps,
                                RulerDiagnostics = currentPartial.RulerDiagnostics,
                                CodeDiagnostics = currentPartial.CodeDiagnostics,
                                BfclDiagnostics = currentPartial.BfclDiagnostics,
                                OneShotDiagnostics = currentPartial.OneShotDiagnostics,
                                BidiPerturbDiagnostics = currentPartial.BidiPerturbDiagnostics,
                                AgenticDiagnostics = currentPartial.AgenticDiagnostics,
                                RunDirectory = currentPartial.RunDirectory,
                                EffectiveReasoningLevel = currentPartial.EffectiveReasoningLevel,
                                ReasoningAnalytics = currentPartial.ReasoningAnalytics
                            };
                    }
                    else
                    {
                        runResult = await BenchmarkRunner.RunSingleAsync(
                            runOptions,
                            progress,
                            streamProgress,
                            itemCompleted,
                            cancellationToken,
                            manualAbortToken).ConfigureAwait(false);
                    }

                    itemSw.Stop();
                    completedRuns.Add(runResult);

                    item.CompositeHarmonicBps = runResult.CompositeHarmonicBps;
                    item.ReasoningTokensPerItem = runResult.ReasoningAnalytics.MeanThinkingTokensPerItem;
                    item.EffectiveContextK = runResult.RulerDiagnostics?.EffectiveContextK ?? 0;
                    item.DurationMs = itemSw.ElapsedMilliseconds;
                    item.RecordId = runResult.RecordId;

                    if (manualAbortToken.IsCancellationRequested || !runResult.IsComplete)
                    {
                        item.Status = manualAbortToken.IsCancellationRequested ? CampaignItemStatus.Failed : CampaignItemStatus.Completed;
                        item.Message = manualAbortToken.IsCancellationRequested
                            ? $"Aborted mid-run ({runResult.CompositeHarmonicBps} bps)"
                            : $"Completed (incomplete; {runResult.CompositeHarmonicBps} bps)";
                        itemUpdated?.Invoke(item);

                        if (manualAbortToken.IsCancellationRequested)
                        {
                            wasAborted = true;
                            MarkRemainingSkipped(matrixItems, idx + 1, "Aborted by user.", itemUpdated);
                            break;
                        }
                    }
                    else
                    {
                        item.Status = CampaignItemStatus.Completed;
                        item.Message = $"Harmonic {(runResult.CompositeHarmonicBps / 100.0).ToString("0.00", CultureInfo.InvariantCulture)}% · Think {item.ReasoningTokensPerItem} tok/item";
                        itemUpdated?.Invoke(item);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || manualAbortToken.IsCancellationRequested)
                {
                    itemSw.Stop();
                    wasAborted = true;
                    item.Status = CampaignItemStatus.Failed;
                    item.DurationMs = itemSw.ElapsedMilliseconds;
                    item.Message = "Aborted.";
                    itemUpdated?.Invoke(item);
                    MarkRemainingSkipped(matrixItems, idx + 1, "Aborted.", itemUpdated);
                    break;
                }
                catch (Exception ex)
                {
                    itemSw.Stop();
                    item.Status = CampaignItemStatus.Failed;
                    item.DurationMs = itemSw.ElapsedMilliseconds;
                    item.Message = $"Failed: {ex.Message}";
                    itemUpdated?.Invoke(item);
                    progress?.Invoke($"[Campaign {item.Index}/{item.TotalCount}] Item failed: {ex.Message}");
                }
            }
        }
        finally
        {
            using var cleanupCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            if (plan.StopServerWhenDone)
            {
                try
                {
                    progress?.Invoke("Stopping AutoTuner active server...");
                    await client.StopAsync(force: plan.ForceStopManualServer, cleanupCts.Token).ConfigureAwait(false);
                }
                catch (AutoTunerApiException ex) when (ex.Status == 409)
                {
                    progress?.Invoke($"Note: AutoTuner active server is protected ({ex.Message}); left running.");
                }
                catch (Exception ex)
                {
                    progress?.Invoke($"Warning: AutoTuner stop failed: {ex.Message}");
                }
            }

            if (plan.ResetModelSettingsAfterSweep && patchedScopes.Count > 0)
            {
                foreach (var dirtyBaseline in patchedScopes.Values.ToList())
                {
                    await TryRestoreModelSettingsAsync(
                        client,
                        dirtyBaseline,
                        progress,
                        allowStop: plan.StopServerWhenDone,
                        forceStopManual: plan.ForceStopManualServer,
                        cleanupCts.Token).ConfigureAwait(false);
                }
            }
        }

        return new CampaignResult
        {
            CampaignId = campaignId,
            StartedAt = startedAt,
            CompletedAt = DateTimeOffset.UtcNow,
            Items = matrixItems,
            CompletedRuns = completedRuns,
            WasAborted = wasAborted,
            StoppedAfterRun = stoppedAfterRun
        };
    }

    internal static int? ComputeDownwardOnlyContextPatch(
        int? maxContextCapTokens,
        int? autoTunerCtx,
        int? modelNativeCtx)
    {
        if (maxContextCapTokens is not int cap || cap <= 0)
        {
            return null;
        }

        int? upperBound = (autoTunerCtx is > 0, modelNativeCtx is > 0) switch
        {
            (true, true) => Math.Min(autoTunerCtx!.Value, modelNativeCtx!.Value),
            (true, false) => autoTunerCtx!.Value,
            (false, true) => modelNativeCtx!.Value,
            _ => null
        };

        if (upperBound is int ub)
        {
            return cap < ub ? cap : null;
        }

        return cap;
    }

    private static (Dictionary<string, object?> Settings, bool HasThinkingKeys) BuildSwitchSettings(
        string kvMode,
        string reasoningLevel,
        int? reasoningBudgetTokens,
        int? patchCtx,
        SavedProfileBaseline baseline,
        bool resetThinkingToDefault = false)
    {
        var settings = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (!string.Equals(kvMode, "default", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var kvp in AutoTunerClient.BuildKvCacheSweepSettings(kvMode, kvMode, patchCtx))
            {
                settings[kvp.Key] = kvp.Value;
            }
        }
        else if (patchCtx is > 0)
        {
            settings["ctx_size"] = patchCtx.Value;
        }

        var hasThinkingKeys = false;
        var normReason = ReasoningLevel.Normalize(reasoningLevel);
        if (string.Equals(normReason, "off", StringComparison.Ordinal))
        {
            settings["thinking"] = false;
            settings["reasoning_effort"] = "off";
            settings["reasoning_budget"] = 0;
            hasThinkingKeys = true;
        }
        else if (normReason is "minimal" or "low" or "medium" or "high" or "xhigh")
        {
            settings["thinking"] = true;
            settings["reasoning_effort"] = normReason;
            if (reasoningBudgetTokens is > 0)
            {
                settings["reasoning_budget"] = reasoningBudgetTokens.Value;
            }
            hasThinkingKeys = true;
        }
        else if (string.Equals(normReason, "default", StringComparison.Ordinal))
        {
            if (reasoningBudgetTokens is >= 0)
            {
                settings["reasoning_budget"] = reasoningBudgetTokens.Value;
                hasThinkingKeys = true;
            }
            if (resetThinkingToDefault)
            {
                var origEffort = baseline.OriginalValues.TryGetValue("reasoning", out var effObj)
                    ? effObj?.ToString()
                    : (baseline.OriginalValues.TryGetValue("reasoning_effort", out var effObj2) ? effObj2?.ToString() : null);
                var origBudget = baseline.OriginalValues.TryGetValue("think_budget", out var budObj)
                    ? budObj
                    : (baseline.OriginalValues.TryGetValue("reasoning_budget", out var budObj2) ? budObj2 : null);

                // Never carry a stale/suppressed "off" setting into a run explicitly requesting "default".
                var preserveCustomNonOff = IsCustomProfileSlot(baseline.OriginalProfileSlot)
                    && !string.IsNullOrWhiteSpace(origEffort)
                    && !string.Equals(ReasoningLevel.Normalize(origEffort), "off", StringComparison.Ordinal);

                settings["thinking"] = preserveCustomNonOff ? (baseline.OriginalLaunchThinking ?? true) : true;
                settings["reasoning_effort"] = preserveCustomNonOff ? origEffort! : "auto";
                if (!settings.ContainsKey("reasoning_budget"))
                {
                    settings["reasoning_budget"] = (preserveCustomNonOff ? origBudget : null) ?? -1;
                }
                hasThinkingKeys = true;
            }
        }

        return (settings, hasThinkingKeys);
    }

    private static void StripThinkingKeys(Dictionary<string, object?> settings)
    {
        settings.Remove("thinking");
        settings.Remove("reasoning_effort");
        settings.Remove("reasoning_budget");
    }

    private static bool HasNonAutoReasoningInValues(AutoTunerSettingsSnapshot snapshot, SavedProfileBaseline baseline)
    {
        if (baseline.OriginalLaunchThinking == false)
        {
            return true;
        }

        if (snapshot.Values is null)
        {
            return false;
        }

        if (snapshot.Values.TryGetValue("thinking", out var thinkEl) && thinkEl.ValueKind == JsonValueKind.False)
        {
            return true;
        }

        foreach (var key in new[] { "reasoning", "reasoning_effort" })
        {
            if (snapshot.Values.TryGetValue(key, out var valEl)
                && valEl.ValueKind == JsonValueKind.String)
            {
                var raw = valEl.GetString();
                if (!string.IsNullOrWhiteSpace(raw)
                    && !string.Equals(ReasoningLevel.Normalize(raw), "default", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static async Task<(AutoTunerSettingsSnapshot Snapshot, bool BaselineKnown)> GetSettingsWithConflictRetryAsync(
        AutoTunerClient client,
        CampaignMatrixItem item,
        string? runtimeIdParam,
        bool forceStopManualServer,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        try
        {
            var snap = await client.GetSettingsAsync(item.ModelId, runtimeIdParam, cancellationToken: cancellationToken).ConfigureAwait(false);
            return (snap, true);
        }
        catch (AutoTunerApiException ex) when (ex.Status is 409 or 400 or 422)
        {
            if (ex.Status == 409)
            {
                var isManualProtected = string.Equals(ex.Code, "manual_server_protected", StringComparison.OrdinalIgnoreCase)
                    || ex.Message.Contains("manual_server_protected", StringComparison.OrdinalIgnoreCase);
                if (!isManualProtected)
                {
                    try
                    {
                        var st = await client.GetStatusAsync(cancellationToken).ConfigureAwait(false);
                        isManualProtected = st.IsManualServer;
                    }
                    catch
                    {
                        // Ignore secondary status failure.
                    }
                }

                if (isManualProtected && !forceStopManualServer)
                {
                    throw new InvalidOperationException(
                        $"AutoTuner /settings returned HTTP 409 because a manual GUI server is running (managed_by=manual). Stop it in AutoTuner or enable --force-stop.",
                        ex);
                }
            }

            progress?.Invoke($"[Campaign {item.Index}/{item.TotalCount}] AutoTuner /settings returned HTTP {ex.Status}; stopping active server and retrying...");
            try
            {
                await client.StopAsync(force: forceStopManualServer, cancellationToken).ConfigureAwait(false);
            }
            catch (AutoTunerApiException)
            {
                // Ignore stop errors and attempt retry regardless.
            }

            try
            {
                var snap = await client.GetSettingsAsync(item.ModelId, runtimeIdParam, cancellationToken: cancellationToken).ConfigureAwait(false);
                return (snap, true);
            }
            catch (AutoTunerApiException retryEx) when (retryEx.Status is 409 or 400 or 422)
            {
                progress?.Invoke($"[Campaign {item.Index}/{item.TotalCount}] AutoTuner /settings still returned HTTP {retryEx.Status}; proceeding with BaselineKnown=false...");
                return (new AutoTunerSettingsSnapshot { ModelId = item.ModelId, RuntimeId = runtimeIdParam }, false);
            }
        }
    }

    private static int? ExtractAutoTunerContextSize(AutoTunerSettingsSnapshot snapshot, AutoTunerModel? catalogModel)
    {
        var fromLaunch = TryReadPositiveIntFromDict(snapshot.LaunchOptions, "ctx_size", "ctx");
        if (fromLaunch is > 0)
        {
            return fromLaunch;
        }

        var fromValues = TryReadPositiveIntFromDict(snapshot.Values, "ctx_size", "ctx");
        if (fromValues is > 0)
        {
            return fromValues;
        }

        if (catalogModel is not null && catalogModel.ContextWindow > 0)
        {
            return catalogModel.ContextWindow;
        }

        return null;
    }

    private static int? ExtractModelNativeContextSize(
        AutoTunerSettingsSnapshot snapshot,
        AutoTunerModel? catalogModel,
        string targetModelId)
    {
        var statusMatchesModel = snapshot.Status?.Model is not null
            && (string.Equals(snapshot.Status.ActiveModel, targetModelId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(snapshot.Status.Model.Id, targetModelId, StringComparison.OrdinalIgnoreCase));

        if (statusMatchesModel)
        {
            var fromStatusModel = snapshot.Status!.Model!.NCtxTrain is > 0
                ? snapshot.Status.Model.NCtxTrain
                : (snapshot.Status.Model.ContextLength is > 0 ? snapshot.Status.Model.ContextLength : null);
            if (fromStatusModel is > 0)
            {
                return fromStatusModel;
            }
        }

        if (catalogModel is not null)
        {
            var fromCatalog = catalogModel.NCtxTrain is > 0
                ? catalogModel.NCtxTrain
                : (catalogModel.ContextLength is > 0 ? catalogModel.ContextLength : null);
            if (fromCatalog is > 0)
            {
                return fromCatalog;
            }
        }

        var fromCaps = TryReadPositiveIntFromDict(
            snapshot.Capabilities,
            "n_ctx_train",
            "model_train_ctx",
            "max_model_len",
            "context_length");
        if (fromCaps is > 0)
        {
            return fromCaps;
        }

        if (snapshot.Capabilities is not null
            && snapshot.Capabilities.TryGetValue("ctx", out var ctxCap)
            && ctxCap.ValueKind == JsonValueKind.Object)
        {
            if (ctxCap.TryGetProperty("native", out var nativeEl) && TryParsePositiveInt(nativeEl) is > 0 and var nativeVal)
            {
                return nativeVal;
            }

            if (ctxCap.TryGetProperty("max", out var maxEl) && TryParsePositiveInt(maxEl) is > 0 and var maxVal)
            {
                return maxVal;
            }
        }

        if (!string.IsNullOrWhiteSpace(catalogModel?.Path) && File.Exists(catalogModel.Path))
        {
            return GgufMetadataInspector.InspectModelContextLength(catalogModel.Path);
        }

        return null;
    }

    private static int? TryReadPositiveIntFromDict(Dictionary<string, JsonElement>? dict, params string[] keys)
    {
        if (dict is null || dict.Count == 0)
        {
            return null;
        }

        foreach (var key in keys)
        {
            if (dict.TryGetValue(key, out var el) && TryParsePositiveInt(el) is int val)
            {
                return val;
            }

            foreach (var kvp in dict)
            {
                if (string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase) && TryParsePositiveInt(kvp.Value) is int ciVal)
                {
                    return ciVal;
                }
            }
        }

        return null;
    }

    private static int? TryParsePositiveInt(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Number when el.TryGetInt64(out var l) && l > 0 && l <= int.MaxValue => (int)l,
        JsonValueKind.String when int.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0 => parsed,
        _ => null
    };

    private static List<CampaignMatrixItem> BuildCartesianMatrix(
        List<string> models,
        List<string> runtimes,
        List<string> kvModes,
        List<string> reasoningLevels,
        int repeats)
    {
        var total = models.Count * runtimes.Count * kvModes.Count * reasoningLevels.Count * repeats;
        var items = new List<CampaignMatrixItem>(total);
        var idx = 0;

        foreach (var modelId in models)
        {
            foreach (var runtimeId in runtimes)
            {
                foreach (var kvMode in kvModes)
                {
                    foreach (var reason in reasoningLevels)
                    {
                        for (var r = 1; r <= repeats; r++)
                        {
                            idx++;
                            items.Add(new CampaignMatrixItem
                            {
                                Index = idx,
                                TotalCount = total,
                                ModelId = modelId,
                                RuntimeId = runtimeId,
                                KvMode = kvMode,
                                ReasoningLevel = reason,
                                RepeatIndex = r,
                                Status = CampaignItemStatus.Pending,
                                Message = "Queued"
                            });
                        }
                    }
                }
            }
        }

        return items;
    }

    private static List<string> NormalizeKvModes(IReadOnlyList<string>? modes)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (modes is not null)
        {
            foreach (var raw in modes)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var trimmed = raw.Trim().ToLowerInvariant();
                var norm = trimmed is "default" or "auto"
                    ? "default"
                    : (RuntimeKeys.NormalizeKvType(trimmed) ?? trimmed);
                if (seen.Add(norm))
                {
                    list.Add(norm);
                }
            }
        }

        if (list.Count == 0)
        {
            list.Add("default");
        }

        return list;
    }

    private static List<string> NormalizeReasoningLevels(IReadOnlyList<string>? levels)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (levels is not null)
        {
            foreach (var raw in levels)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var norm = ReasoningLevel.Normalize(raw);
                if (seen.Add(norm))
                {
                    list.Add(norm);
                }
            }
        }

        if (list.Count == 0)
        {
            list.Add("default");
        }

        return list
            .Select((lvl, i) => (Level: lvl, Order: i))
            .OrderBy(x => ReasoningLevel.Rank(x.Level))
            .ThenBy(x => x.Order)
            .Select(x => x.Level)
            .ToList();
    }

    private static void MarkRemainingSkipped(
        List<CampaignMatrixItem> items,
        int startIndex,
        string reason,
        Action<CampaignMatrixItem>? itemUpdated)
    {
        for (var i = startIndex; i < items.Count; i++)
        {
            if (items[i].Status == CampaignItemStatus.Pending)
            {
                items[i].Status = CampaignItemStatus.Skipped;
                items[i].Message = reason;
                itemUpdated?.Invoke(items[i]);
            }
        }
    }

    private readonly record struct PatchedScopeKey(string ModelId, string RuntimeKey)
    {
        public static PatchedScopeKey Create(string modelId, string? runtimeId)
            => new(
                modelId.Trim().ToLowerInvariant(),
                string.IsNullOrWhiteSpace(runtimeId) ? string.Empty : runtimeId.Trim().ToLowerInvariant());
    }

    private sealed record SavedProfileBaseline(
        string ModelId,
        string? RuntimeId,
        string? OriginalMode,
        string? OriginalProfileSlot,
        bool? OriginalLaunchThinking,
        bool BaselineKnown,
        Dictionary<string, object?> OriginalValues);

    private static bool IsCustomProfileSlot(string? slot)
        => !string.IsNullOrWhiteSpace(slot) && slot.Trim().StartsWith("custom", StringComparison.OrdinalIgnoreCase);

    private static bool RuntimesMatchRequested(string requestedRuntimeId, string snapshotRuntimeId)
    {
        var a = NormalizeRuntimeToken(requestedRuntimeId);
        var b = NormalizeRuntimeToken(snapshotRuntimeId);
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static SavedProfileBaseline CaptureProfileBaseline(
        string modelId,
        string? runtimeId,
        AutoTunerSettingsSnapshot snapshot,
        bool baselineKnown,
        AutoTunerStatus? preSwitchStatus = null)
    {
        var effectiveKnown = baselineKnown;
        if (effectiveKnown
            && !string.IsNullOrWhiteSpace(runtimeId)
            && !string.IsNullOrWhiteSpace(snapshot.RuntimeId)
            && !RuntimesMatchRequested(runtimeId, snapshot.RuntimeId))
        {
            effectiveKnown = false;
        }

        var mode = string.IsNullOrWhiteSpace(snapshot.Mode) ? null : snapshot.Mode.Trim();
        var slot = string.IsNullOrWhiteSpace(snapshot.ProfileSlot) ? null : snapshot.ProfileSlot.Trim();
        var originalValues = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (snapshot.Values is not null)
        {
            foreach (var key in new[]
                     {
                         "ctx", "ctx_size",
                         "cache_k", "kv_type_k",
                         "cache_v", "kv_type_v",
                         "kv_unified",
                         "parallel_enabled", "parallel_count", "parallel",
                         "reasoning", "reasoning_effort",
                         "think_budget", "reasoning_budget",
                         "reasoning_preserve",
                         "flash_attn", "flash_attention"
                     })
            {
                if (TryGetDictValueIgnoreCase(snapshot.Values, key, out var el)
                    && TryConvertJsonElementToClr(el, out var clr))
                {
                    originalValues[key] = clr;
                }
            }
        }

        bool? origLaunchThinking = null;
        if (snapshot.LaunchOptions is not null
            && TryGetDictValueIgnoreCase(snapshot.LaunchOptions, "thinking", out var launchThinkEl)
            && launchThinkEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            origLaunchThinking = launchThinkEl.GetBoolean();
        }
        else if (preSwitchStatus?.Launch is not null
                 && string.Equals(preSwitchStatus.ActiveModel, modelId, StringComparison.OrdinalIgnoreCase))
        {
            origLaunchThinking = preSwitchStatus.Launch.Thinking;
        }

        if (IsCustomProfileSlot(slot))
        {
            if (!originalValues.ContainsKey("reasoning") && !originalValues.ContainsKey("reasoning_effort"))
            {
                originalValues["reasoning"] = "auto";
            }

            if (!originalValues.ContainsKey("think_budget") && !originalValues.ContainsKey("reasoning_budget"))
            {
                originalValues["think_budget"] = -1;
            }
        }

        return new SavedProfileBaseline(modelId, runtimeId, mode, slot, origLaunchThinking, effectiveKnown, originalValues);
    }

    private static bool TryGetDictValueIgnoreCase(Dictionary<string, JsonElement> dict, string key, out JsonElement value)
    {
        if (dict.TryGetValue(key, out value))
        {
            return true;
        }

        foreach (var kvp in dict)
        {
            if (string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = kvp.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool TryConvertJsonElementToClr(JsonElement el, out object? clr)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.String:
                clr = el.GetString();
                return true;
            case JsonValueKind.Number:
                clr = el.TryGetInt64(out var l) ? l : el.GetDouble();
                return true;
            case JsonValueKind.True:
                clr = true;
                return true;
            case JsonValueKind.False:
                clr = false;
                return true;
            default:
                clr = null;
                return false;
        }
    }

    private static async Task TryRestoreModelSettingsAsync(
        AutoTunerClient client,
        SavedProfileBaseline baseline,
        Action<string>? progress,
        bool allowStop,
        bool forceStopManual,
        CancellationToken cancellationToken)
    {
        if (!baseline.BaselineKnown)
        {
            progress?.Invoke($"Note: skipping AutoTuner settings restore for '{baseline.ModelId}' ({FormatRuntimeLabel(baseline.RuntimeId)}) because BaselineKnown=false.");
            return;
        }

        try
        {
            if (!IsCustomProfileSlot(baseline.OriginalProfileSlot))
            {
                progress?.Invoke($"Resetting AutoTuner temporary overrides for '{baseline.ModelId}' ({FormatRuntimeLabel(baseline.RuntimeId)})...");
                await ResetWithRuntimeFallbackAsync(
                    client,
                    baseline.ModelId,
                    baseline.RuntimeId,
                    profileSlot: null,
                    allowStop: allowStop,
                    forceStopManual: forceStopManual,
                    cancellationToken).ConfigureAwait(false);
                return;
            }

            progress?.Invoke($"Restoring custom AutoTuner profile '{baseline.OriginalProfileSlot}' for '{baseline.ModelId}' ({FormatRuntimeLabel(baseline.RuntimeId)})...");

            var current = await GetSettingsSafeAsync(client, baseline.ModelId, baseline.RuntimeId, allowStop, forceStopManual, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(current?.ProfileSlot)
                && !string.Equals(current.ProfileSlot.Trim(), baseline.OriginalProfileSlot, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    await ResetWithRuntimeFallbackAsync(
                        client,
                        baseline.ModelId,
                        baseline.RuntimeId,
                        profileSlot: current.ProfileSlot.Trim(),
                        allowStop: allowStop,
                        forceStopManual: forceStopManual,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (Exception resetEx)
                {
                    progress?.Invoke($"Note: cleanup reset of forked slot '{current.ProfileSlot}' skipped: {resetEx.Message}");
                }
            }

            await PatchCustomProfileWithFallbackAsync(client, baseline, allowStop, forceStopManual, cancellationToken).ConfigureAwait(false);
        }
        catch (AutoTunerApiException ex) when (!allowStop && ex.Status == 409)
        {
            progress?.Invoke($"Note: skipped settings restore while server remains running (--stop-when-done=false): {ex.Message}");
        }
        catch (Exception ex)
        {
            progress?.Invoke($"Warning: failed to restore AutoTuner settings for '{baseline.ModelId}' ({FormatRuntimeLabel(baseline.RuntimeId)}): {ex.Message}");
        }
    }

    private static async Task ResetWithRuntimeFallbackAsync(
        AutoTunerClient client,
        string modelId,
        string? runtimeId,
        string? profileSlot,
        bool allowStop,
        bool forceStopManual,
        CancellationToken cancellationToken)
    {
        try
        {
            await client.ResetSettingsAsync(
                modelId,
                restart: false,
                profileSlot: profileSlot,
                cancellationToken: cancellationToken,
                runtimeId: runtimeId).ConfigureAwait(false);
        }
        catch (AutoTunerApiException ex) when (ex.Status is 400 or 422 && !string.IsNullOrWhiteSpace(runtimeId))
        {
            await client.ResetSettingsAsync(
                modelId,
                restart: false,
                profileSlot: profileSlot,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (AutoTunerApiException ex) when (ex.Status == 409 && allowStop)
        {
            await client.StopAsync(force: forceStopManual, cancellationToken).ConfigureAwait(false);
            await client.ResetSettingsAsync(
                modelId,
                restart: false,
                profileSlot: profileSlot,
                cancellationToken: cancellationToken,
                runtimeId: runtimeId).ConfigureAwait(false);
        }
    }

    private static async Task<AutoTunerSettingsSnapshot?> GetSettingsSafeAsync(
        AutoTunerClient client,
        string modelId,
        string? runtimeId,
        bool allowStop,
        bool forceStopManual,
        CancellationToken cancellationToken)
    {
        try
        {
            return await client.GetSettingsAsync(modelId, runtimeId, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (AutoTunerApiException ex) when (ex.Status == 409 && allowStop)
        {
            try
            {
                await client.StopAsync(force: forceStopManual, cancellationToken).ConfigureAwait(false);
                return await client.GetSettingsAsync(modelId, runtimeId, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (AutoTunerApiException)
            {
                return null;
            }
        }
        catch (AutoTunerApiException)
        {
            return null;
        }
    }

    private static async Task PatchCustomProfileWithFallbackAsync(
        AutoTunerClient client,
        SavedProfileBaseline baseline,
        bool allowStop,
        bool forceStopManual,
        CancellationToken cancellationToken)
    {
        var valuesDict = new Dictionary<string, object?>(baseline.OriginalValues, StringComparer.Ordinal);
        valuesDict.Remove("thinking");

        var valuesPayload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["profile_slot"] = baseline.OriginalProfileSlot,
            ["values"] = valuesDict,
            ["restart"] = false
        };
        if (baseline.OriginalLaunchThinking is bool origThinking)
        {
            valuesPayload["thinking"] = origThinking;
        }
        if (!string.IsNullOrWhiteSpace(baseline.OriginalMode))
        {
            valuesPayload["mode"] = baseline.OriginalMode;
        }
        if (!string.IsNullOrWhiteSpace(baseline.RuntimeId))
        {
            valuesPayload["runtime_id"] = baseline.RuntimeId;
        }

        try
        {
            await client.UpdateSettingsAsync(baseline.ModelId, valuesPayload, restart: false, cancellationToken: cancellationToken).ConfigureAwait(false);
            return;
        }
        catch (AutoTunerApiException ex) when (ex.Status == 409 && allowStop)
        {
            await client.StopAsync(force: forceStopManual, cancellationToken).ConfigureAwait(false);
            await client.UpdateSettingsAsync(baseline.ModelId, valuesPayload, restart: false, cancellationToken: cancellationToken).ConfigureAwait(false);
            return;
        }
        catch (AutoTunerApiException ex) when (ex.Status is 400 or 422)
        {
            // Fall back to top-level settings schema below.
        }

        var topLevelPayload = TranslateToTopLevelSettingsSchema(valuesDict);
        topLevelPayload["profile_slot"] = baseline.OriginalProfileSlot;
        topLevelPayload["restart"] = false;
        if (baseline.OriginalLaunchThinking is bool origThinkingFallback)
        {
            topLevelPayload["thinking"] = origThinkingFallback;
        }
        if (!string.IsNullOrWhiteSpace(baseline.OriginalMode))
        {
            topLevelPayload["mode"] = baseline.OriginalMode;
        }
        if (!string.IsNullOrWhiteSpace(baseline.RuntimeId))
        {
            topLevelPayload["runtime_id"] = baseline.RuntimeId;
        }

        await client.UpdateSettingsAsync(baseline.ModelId, topLevelPayload, restart: false, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static Dictionary<string, object?> TranslateToTopLevelSettingsSchema(IDictionary<string, object?> src)
    {
        var dst = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in src)
        {
            switch (key)
            {
                case "ctx": dst["ctx_size"] = value; break;
                case "cache_k": dst["kv_type_k"] = value; break;
                case "cache_v": dst["kv_type_v"] = value; break;
                case "think_budget": dst["reasoning_budget"] = value; break;
                case "reasoning": dst["reasoning_effort"] = value; break;
                case "flash_attn": dst["flash_attention"] = value; break;
                default: dst[key] = value; break;
            }
        }

        return dst;
    }

    private static ServerRuntimeInfo WithFallbackBackend(ServerRuntimeInfo runtime, AutoTunerRuntime catalogRuntime)
    {
        var backend = RuntimeKeys.NormalizeBackend(catalogRuntime.Backend);
        if (backend == ServerRuntimeInfo.UnknownValue && !string.IsNullOrWhiteSpace(catalogRuntime.ServerBinary))
        {
            backend = RuntimeKeys.BackendFromPath(catalogRuntime.ServerBinary);
        }

        if (backend == ServerRuntimeInfo.UnknownValue)
        {
            return runtime;
        }

        return new ServerRuntimeInfo
        {
            Engine = runtime.Engine,
            EngineVersion = runtime.EngineVersion,
            Backend = backend,
            BackendSource = "autotuner",
            BackendDetail = catalogRuntime.Label,
            Devices = runtime.Devices,
            ServerBinary = runtime.ServerBinary ?? catalogRuntime.ServerBinary,
            RuntimeLabel = runtime.RuntimeLabel ?? catalogRuntime.Label,
            ProcessId = runtime.ProcessId,
            CommandLine = runtime.CommandLine,
            ModelPath = runtime.ModelPath,
            ModelAlias = runtime.ModelAlias,
            ModelFtype = runtime.ModelFtype,
            ContextSize = runtime.ContextSize,
            EffectiveContextPerSlot = runtime.EffectiveContextPerSlot,
            ModelTrainContextSize = runtime.ModelTrainContextSize,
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
            KvTypeK = runtime.KvTypeK,
            KvTypeV = runtime.KvTypeV,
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

    public static string ResolveCatalogModel(string requested, IReadOnlyList<AutoTunerModel> catalog)
        => ResolveCatalogModelId(requested, catalog);

    private static string ResolveCatalogModelId(string requested, IReadOnlyList<AutoTunerModel> catalog)
    {
        if (string.IsNullOrWhiteSpace(requested) || catalog.Count == 0)
        {
            return requested;
        }

        var trimmed = requested.Trim();
        var exactId = catalog.FirstOrDefault(m => string.Equals(m.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        if (exactId is not null)
        {
            return exactId.Id;
        }

        var exactName = catalog.FirstOrDefault(m => string.Equals(m.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (exactName is not null)
        {
            return exactName.Id;
        }

        static string NormalizeModelToken(string value)
            => value.Trim().ToLowerInvariant().Replace('_', '-').Replace('.', '-');

        static string ExtractStem(AutoTunerModel m)
        {
            var dashDash = m.Id.LastIndexOf("--", StringComparison.Ordinal);
            return dashDash > 0 ? m.Id[..dashDash] : m.Id;
        }

        var normalizedNeedle = NormalizeModelToken(trimmed);
        var byStemExact = catalog.Where(m =>
        {
            var stem = ExtractStem(m);
            return string.Equals(stem, trimmed, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(NormalizeModelToken(stem), normalizedNeedle, StringComparison.OrdinalIgnoreCase);
        }).ToList();
        if (byStemExact.Count == 1)
        {
            return byStemExact[0].Id;
        }

        var byStemPrefix = catalog.Where(m =>
        {
            var normStem = NormalizeModelToken(ExtractStem(m));
            var normName = NormalizeModelToken(m.Name);
            return normStem.StartsWith(normalizedNeedle, StringComparison.OrdinalIgnoreCase)
                   || (!string.IsNullOrWhiteSpace(normName) && normName.StartsWith(normalizedNeedle, StringComparison.OrdinalIgnoreCase));
        }).ToList();
        if (byStemPrefix.Count == 1)
        {
            return byStemPrefix[0].Id;
        }

        var bySubstring = catalog.Where(m =>
                m.Id.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
                || m.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
                || NormalizeModelToken(m.Id).Contains(normalizedNeedle, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return bySubstring.Count == 1 ? bySubstring[0].Id : trimmed;
    }

    public static string ResolveRuntimeId(
        string requestedRuntime,
        AutoTunerModel? model,
        IReadOnlyList<AutoTunerRuntime> runtimes)
    {
        var runtimeMap = runtimes.ToDictionary(r => r.Id, r => r, StringComparer.OrdinalIgnoreCase);
        return ResolveRuntimeIdForModel(requestedRuntime, model, runtimes, runtimeMap);
    }

    private static string ResolveRuntimeIdForModel(
        string requestedRuntime,
        AutoTunerModel? model,
        IReadOnlyList<AutoTunerRuntime> runtimes,
        Dictionary<string, AutoTunerRuntime> runtimeMap)
    {
        if (string.IsNullOrWhiteSpace(requestedRuntime) || runtimes.Count == 0)
        {
            return requestedRuntime;
        }

        var trimmed = requestedRuntime.Trim();
        if (runtimeMap.TryGetValue(trimmed, out var exact))
        {
            return exact.Id;
        }

        var byLabel = runtimes.FirstOrDefault(r => string.Equals(r.Label, trimmed, StringComparison.OrdinalIgnoreCase));
        if (byLabel is not null)
        {
            return byLabel.Id;
        }

        var normalizedNeedle = NormalizeRuntimeToken(trimmed);
        if (!IsGenericBackendShorthand(trimmed) && !string.IsNullOrWhiteSpace(normalizedNeedle))
        {
            var exactNorm = runtimes.FirstOrDefault(r =>
                string.Equals(NormalizeRuntimeToken(r.Id), normalizedNeedle, StringComparison.OrdinalIgnoreCase)
                || string.Equals(NormalizeRuntimeToken(r.Label), normalizedNeedle, StringComparison.OrdinalIgnoreCase));
            if (exactNorm is not null)
            {
                return exactNorm.Id;
            }

            // H1: normalized prefix/substring matching BEFORE generic backend fallback so specific
            // build tokens (e.g. b13267-hip or k11_b12933_hip) match their intended build or stay unmerged.
            var prefixOrSubMatches = runtimes
                .Where(r =>
                {
                    var normId = NormalizeRuntimeToken(r.Id);
                    var normLabel = NormalizeRuntimeToken(r.Label);
                    return normId.StartsWith(normalizedNeedle, StringComparison.OrdinalIgnoreCase)
                           || normId.Contains(normalizedNeedle, StringComparison.OrdinalIgnoreCase)
                           || (!string.IsNullOrWhiteSpace(normLabel)
                               && (normLabel.StartsWith(normalizedNeedle, StringComparison.OrdinalIgnoreCase)
                                   || normLabel.Contains(normalizedNeedle, StringComparison.OrdinalIgnoreCase)));
                })
                .OrderByDescending(r => r.Available)
                .ThenByDescending(r => NormalizeRuntimeToken(r.Id).StartsWith(normalizedNeedle, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(r => r.IsDefault)
                .ThenByDescending(ExtractEffectiveBuildNumber)
                .ToList();
            if (prefixOrSubMatches.Count > 0)
            {
                return prefixOrSubMatches[0].Id;
            }
        }

        if (!IsGenericBackendShorthand(trimmed))
        {
            return trimmed;
        }

        var backendToken = RuntimeKeys.NormalizeBackend(trimmed);
        if (backendToken == ServerRuntimeInfo.UnknownValue)
        {
            return trimmed;
        }

        var backendMatches = runtimes
            .Where(r => r.Available && string.Equals(RuntimeKeys.NormalizeBackend(r.Backend), backendToken, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (backendMatches.Count == 0)
        {
            return trimmed;
        }

        if (!string.IsNullOrWhiteSpace(model?.DefaultRuntimeId))
        {
            var def = model.DefaultRuntimeId.Trim();
            var buildPrefix = ExtractRuntimeBuildPrefix(def);
            if (!string.IsNullOrWhiteSpace(buildPrefix))
            {
                var paired = backendMatches.FirstOrDefault(r =>
                    string.Equals(ExtractRuntimeBuildPrefix(r.Id), buildPrefix, StringComparison.OrdinalIgnoreCase));
                if (paired is not null)
                {
                    return paired.Id;
                }
            }
        }

        var catalogDefaultRuntime = runtimes.FirstOrDefault(r => r.Available && r.IsDefault);
        if (catalogDefaultRuntime is not null)
        {
            var defaultPrefix = ExtractRuntimeBuildPrefix(catalogDefaultRuntime.Id);
            if (!string.IsNullOrWhiteSpace(defaultPrefix))
            {
                var pairedDefault = backendMatches.FirstOrDefault(r =>
                    string.Equals(ExtractRuntimeBuildPrefix(r.Id), defaultPrefix, StringComparison.OrdinalIgnoreCase));
                if (pairedDefault is not null)
                {
                    return pairedDefault.Id;
                }
            }
        }

        return backendMatches.FirstOrDefault(r => r.IsDefault)?.Id
               ?? backendMatches.OrderByDescending(ExtractEffectiveBuildNumber).First().Id;
    }

    private static int ExtractEffectiveBuildNumber(AutoTunerRuntime runtime)
    {
        if (runtime.BuildNumber is > 0)
        {
            return runtime.BuildNumber.Value;
        }

        foreach (var src in new[] { runtime.BuildInfo, runtime.Build, runtime.Id })
        {
            if (string.IsNullOrWhiteSpace(src)) continue;
            var m = System.Text.RegularExpressions.Regex.Match(src, @"(?:^|[-_])b(\d{4,6})(?:[-_.]|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
        }

        return 0;
    }

    private static bool IsGenericBackendShorthand(string token) => token.Trim().ToLowerInvariant() switch
    {
        "hip" or "rocm" or "vulkan" or "vk" or "cuda" or "sycl" or "metal" or "opencl" or "cpu" => true,
        _ => false
    };

    private static string NormalizeRuntimeToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var s = value.Trim().ToLowerInvariant().Replace('_', '-');
        if (s.EndsWith("-llama-cpp", StringComparison.Ordinal))
        {
            s = s[..^"-llama-cpp".Length];
        }
        else if (s.EndsWith("-llama.cpp", StringComparison.Ordinal))
        {
            s = s[..^"-llama.cpp".Length];
        }

        return s;
    }

    private static string? ExtractRuntimeBuildPrefix(string runtimeId)
    {
        var idx = runtimeId.IndexOf("-hip-", StringComparison.OrdinalIgnoreCase);
        if (idx > 0) return runtimeId[..idx];
        idx = runtimeId.IndexOf("-vulkan-", StringComparison.OrdinalIgnoreCase);
        if (idx > 0) return runtimeId[..idx];
        idx = runtimeId.IndexOf("-cuda-", StringComparison.OrdinalIgnoreCase);
        if (idx > 0) return runtimeId[..idx];
        return null;
    }

    private static Dictionary<string, object?> TranslateToValuesSchema(IDictionary<string, object?> src)
    {
        var dst = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in src)
        {
            switch (key)
            {
                case "ctx_size": dst["ctx"] = value; break;
                case "kv_type_k": dst["cache_k"] = value; break;
                case "kv_type_v": dst["cache_v"] = value; break;
                case "reasoning_budget": dst["think_budget"] = value; break;
                case "reasoning_effort": dst["reasoning"] = value; break;
                case "thinking": break;
                default: dst[key] = value; break;
            }
        }

        return dst;
    }

    internal static ArchivedRunRecord? FindExistingCompletedArchiveMatch(
        IReadOnlyList<ArchivedRunRecord> archiveRecords,
        CampaignMatrixItem item,
        SuiteProfileKind profile,
        AutoTunerModel? catalogModel,
        AutoTunerRuntime? catalogRuntime)
        => FindExistingArchiveMatch(
            archiveRecords,
            item,
            profile,
            catalogModel,
            catalogRuntime,
            requireComplete: true,
            extraFilter: null);

    internal static ArchivedRunRecord? FindExistingPartialArchiveMatch(
        IReadOnlyList<ArchivedRunRecord> archiveRecords,
        CampaignMatrixItem item,
        SuiteProfileKind profile,
        AutoTunerModel? catalogModel,
        AutoTunerRuntime? catalogRuntime,
        IReadOnlyList<string> enabledPillars,
        IReadOnlyDictionary<string, int> expectedCounts)
        => FindExistingArchiveMatch(
            archiveRecords,
            item,
            profile,
            catalogModel,
            catalogRuntime,
            requireComplete: false,
            extraFilter: r =>
                !r.IsComplete
                && r.PillarScores.Count > 0
                && enabledPillars.Any(pid => !BenchmarkRunner.IsPillarMissingOrErrored(r, pid, expectedCounts))
                && enabledPillars.Any(pid => BenchmarkRunner.IsPillarMissingOrErrored(r, pid, expectedCounts)));

    private static ArchivedRunRecord? FindExistingArchiveMatch(
        IReadOnlyList<ArchivedRunRecord> archiveRecords,
        CampaignMatrixItem item,
        SuiteProfileKind profile,
        AutoTunerModel? catalogModel,
        AutoTunerRuntime? catalogRuntime,
        bool requireComplete,
        Func<ArchivedRunRecord, bool>? extraFilter)
    {
        if (archiveRecords.Count == 0)
        {
            return null;
        }

        bool MatchesFilter(ArchivedRunRecord r)
            => !r.IsHistoricalImport
               && r.SuiteProfile == profile
               && (!requireComplete || r.IsComplete)
               && (extraFilter is null || extraFilter(r));

        var expectedLabel = $"{item.ModelId} | {FormatRuntimeLabel(item.RuntimeId)} | kv={item.KvMode} | reason={item.ReasoningLevel} | #{item.RepeatIndex}";
        var exactLabelMatch = archiveRecords.FirstOrDefault(r =>
            MatchesFilter(r)
            && string.Equals(r.CampaignItemLabel, expectedLabel, StringComparison.OrdinalIgnoreCase));
        if (exactLabelMatch is not null)
        {
            return exactLabelMatch;
        }

        var expectedReason = ReasoningLevel.Normalize(item.ReasoningLevel);
        var expectedBackend = NormalizeBackendForResume(catalogRuntime?.Backend ?? InferBackendFromRuntimeId(item.RuntimeId));
        var expectedIdentity = ModelIdentity.Parse(catalogModel?.Name ?? item.ModelId, catalogModel?.Quant);
        var matches = archiveRecords
            .Where(r => MatchesFilter(r)
                && (string.Equals(r.ModelGroupKey, expectedIdentity.GroupKey, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(r.ModelId, item.ModelId, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(catalogModel?.Name)
                        && string.Equals(r.ModelId, catalogModel.Name, StringComparison.OrdinalIgnoreCase)))
                && (string.IsNullOrEmpty(expectedBackend)
                    || string.Equals(NormalizeBackendForResume(r.Backend), expectedBackend, StringComparison.OrdinalIgnoreCase))
                && (string.Equals(ReasoningLevel.Normalize(r.RequestedReasoningLevel), expectedReason, StringComparison.Ordinal)
                    || string.Equals(ReasoningLevel.Normalize(r.EffectiveReasoningLevel), expectedReason, StringComparison.Ordinal))
                && (string.Equals(item.KvMode, "default", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(r.KvCacheKey, item.KvMode, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(r => r.CompletedAt)
            .ToList();

        return matches.Count >= Math.Max(1, item.RepeatIndex) ? matches[0] : null;
    }

    private static string NormalizeBackendForResume(string? backend)
    {
        var text = (backend ?? string.Empty).Trim().ToLowerInvariant();
        if (text.Contains("vulkan", StringComparison.Ordinal)) return "vulkan";
        if (text.Contains("hip", StringComparison.Ordinal) || text.Contains("rocm", StringComparison.Ordinal)) return "hip";
        if (text.Contains("cuda", StringComparison.Ordinal)) return "cuda";
        if (text.Contains("metal", StringComparison.Ordinal)) return "metal";
        if (text.Contains("cpu", StringComparison.Ordinal)) return "cpu";
        return text;
    }

    private static string InferBackendFromRuntimeId(string? runtimeId)
        => NormalizeBackendForResume(runtimeId);

    private static string FormatRuntimeLabel(string? runtimeId)
        => string.IsNullOrWhiteSpace(runtimeId) ? "default" : runtimeId.Trim();

    private static string? FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
}
