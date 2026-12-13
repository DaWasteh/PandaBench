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
    public string ModelId { get; init; } = string.Empty;
    public string RuntimeId { get; init; } = string.Empty;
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

        var sharedToolchain = plan.BaseOptions.ToolchainOverride
            ?? await ToolchainLocator.DiscoverAsync(validateVersions: true, cancellationToken: cancellationToken).ConfigureAwait(false);

        var completedRuns = new List<BenchmarkRunResult>();
        var patchedModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var kvPatchedModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var wasAborted = false;
        var stoppedAfterRun = false;

        try
        {
            string? activeModelForReset = null;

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

                if (activeModelForReset is not null
                    && !string.Equals(activeModelForReset, item.ModelId, StringComparison.OrdinalIgnoreCase)
                    && plan.ResetModelSettingsAfterSweep
                    && patchedModels.Remove(activeModelForReset))
                {
                    kvPatchedModels.Remove(activeModelForReset);
                    await TryResetModelSettingsAsync(client, activeModelForReset, progress, cancellationToken).ConfigureAwait(false);
                }

                activeModelForReset = item.ModelId;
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

                    // If we previously patched kv_type_k for this model and now need "default", reset first.
                    if (string.Equals(item.KvMode, "default", StringComparison.OrdinalIgnoreCase)
                        && kvPatchedModels.Contains(item.ModelId))
                    {
                        await TryResetModelSettingsAsync(client, item.ModelId, progress, cancellationToken).ConfigureAwait(false);
                        kvPatchedModels.Remove(item.ModelId);
                        patchedModels.Remove(item.ModelId);
                    }

                    var runtimeIdParam = string.IsNullOrWhiteSpace(item.RuntimeId) ? null : item.RuntimeId;
                    var settingsSnapshot = await client.GetSettingsAsync(
                        item.ModelId,
                        runtimeIdParam,
                        cancellationToken: cancellationToken).ConfigureAwait(false);

                    var autoTunerCtx = ExtractAutoTunerContextSize(settingsSnapshot, catalogModel);
                    var modelNativeCtx = ExtractModelNativeContextSize(settingsSnapshot, catalogModel, item.ModelId);
                    var patchCtx = ComputeDownwardOnlyContextPatch(plan.MaxContextCapTokens, autoTunerCtx, modelNativeCtx);

                    var (switchSettings, hasThinkingKeys) = BuildSwitchSettings(
                        item.KvMode,
                        item.ReasoningLevel,
                        plan.ReasoningBudgetTokens,
                        patchCtx);

                    AutoTunerStatus status;
                    try
                    {
                        status = await client.SwitchAsync(
                            item.ModelId,
                            runtimeIdParam,
                            plan.SwitchTimeout,
                            progress: progress,
                            cancellationToken: cancellationToken,
                            settings: switchSettings.Count > 0 ? switchSettings : null,
                            forceRestart: plan.ForceRestartOnSwitch).ConfigureAwait(false);
                    }
                    catch (AutoTunerApiException ex) when (hasThinkingKeys && ex.Status is 400 or 422)
                    {
                        progress?.Invoke($"[Campaign {item.Index}/{item.TotalCount}] AutoTuner rejected thinking control keys (HTTP {ex.Status}); retrying switch without thinking keys...");
                        StripThinkingKeys(switchSettings);
                        status = await client.SwitchAsync(
                            item.ModelId,
                            runtimeIdParam,
                            plan.SwitchTimeout,
                            progress: progress,
                            cancellationToken: cancellationToken,
                            settings: switchSettings.Count > 0 ? switchSettings : null,
                            forceRestart: plan.ForceRestartOnSwitch).ConfigureAwait(false);
                    }

                    if (switchSettings.Count > 0)
                    {
                        patchedModels.Add(item.ModelId);
                        if (switchSettings.ContainsKey("kv_type_k") || switchSettings.ContainsKey("ctx_size"))
                        {
                            kvPatchedModels.Add(item.ModelId);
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
                        switchSettings.Count > 0 ? switchSettings : null,
                        plan.SwitchTimeout,
                        health.Version);

                    var itemOutputDir = !string.IsNullOrWhiteSpace(plan.BaseOptions.OutputDirectory)
                        ? Path.Combine(
                            Path.GetFullPath(plan.BaseOptions.OutputDirectory),
                            $"item_{item.Index:D3}_{TextUtil.SafeFileNamePart(item.ModelId)}_{TextUtil.SafeFileNamePart(item.KvMode)}_{TextUtil.SafeFileNamePart(item.ReasoningLevel)}_r{item.RepeatIndex}")
                        : null;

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
                        RequestedContextSize = patchCtx ?? autoTunerCtx,
                        PresetRuntime = presetRuntime,
                        ServerCrashRecoveryHandler = crashRecoveryHandler,
                        ToolchainOverride = sharedToolchain,
                        HttpMessageHandler = plan.LlamaHttpHandler ?? plan.BaseOptions.HttpMessageHandler,
                        OutputDirectory = itemOutputDir,
                        CampaignId = campaignId,
                        CampaignItemLabel = $"{item.ModelId} | {FormatRuntimeLabel(item.RuntimeId)} | kv={item.KvMode} | reason={item.ReasoningLevel} | #{item.RepeatIndex}"
                    };

                    item.Status = CampaignItemStatus.Running;
                    item.Message = $"Running {resolvedModel} on {backendUrl}...";
                    itemUpdated?.Invoke(item);

                    var runResult = await BenchmarkRunner.RunSingleAsync(
                        runOptions,
                        progress,
                        streamProgress,
                        itemCompleted,
                        cancellationToken,
                        manualAbortToken).ConfigureAwait(false);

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
            if (plan.ResetModelSettingsAfterSweep && patchedModels.Count > 0)
            {
                foreach (var dirtyModel in patchedModels.ToList())
                {
                    await TryResetModelSettingsAsync(client, dirtyModel, progress, CancellationToken.None).ConfigureAwait(false);
                }
            }

            if (plan.StopServerWhenDone)
            {
                try
                {
                    progress?.Invoke("Stopping AutoTuner active server...");
                    await client.StopAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    progress?.Invoke($"Warning: AutoTuner stop failed: {ex.Message}");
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
        int? patchCtx)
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
        else if (string.Equals(normReason, "default", StringComparison.Ordinal) && reasoningBudgetTokens is >= 0)
        {
            settings["reasoning_budget"] = reasoningBudgetTokens.Value;
            hasThinkingKeys = true;
        }

        return (settings, hasThinkingKeys);
    }

    private static void StripThinkingKeys(Dictionary<string, object?> settings)
    {
        settings.Remove("thinking");
        settings.Remove("reasoning_effort");
        settings.Remove("reasoning_budget");
    }

    private static int? ExtractAutoTunerContextSize(AutoTunerSettingsSnapshot snapshot, AutoTunerModel? catalogModel)
    {
        var fromLaunch = TryReadPositiveIntFromDict(snapshot.LaunchOptions, "ctx_size");
        if (fromLaunch is > 0)
        {
            return fromLaunch;
        }

        var fromValues = TryReadPositiveIntFromDict(snapshot.Values, "ctx_size");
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

    private static async Task TryResetModelSettingsAsync(
        AutoTunerClient client,
        string modelId,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        try
        {
            progress?.Invoke($"Resetting AutoTuner temporary overrides for '{modelId}'...");
            await client.ResetSettingsAsync(modelId, restart: false, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            progress?.Invoke($"Warning: failed to reset AutoTuner settings for '{modelId}': {ex.Message}");
        }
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
            KvTypeK = runtime.KvTypeK,
            KvTypeV = runtime.KvTypeV,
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

    private static string FormatRuntimeLabel(string? runtimeId)
        => string.IsNullOrWhiteSpace(runtimeId) ? "default" : runtimeId.Trim();

    private static string? FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
}
