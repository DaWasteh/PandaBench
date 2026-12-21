using System.Text.Json;

namespace PandaBench.Core;

public sealed class SwarmEndpointLease : IAsyncDisposable
{
    private readonly Func<Task>? _onDisposeAsync;
    private int _disposed;

    public SwarmEndpointLease(
        string serverUrl,
        string model,
        string? apiKey,
        int activeParallelSlots,
        bool switchedByAutoTuner,
        Func<Task>? onDisposeAsync = null)
    {
        ServerUrl = serverUrl;
        Model = model;
        ApiKey = apiKey;
        ActiveParallelSlots = Math.Max(1, activeParallelSlots);
        SwitchedByAutoTuner = switchedByAutoTuner;
        _onDisposeAsync = onDisposeAsync;
    }

    public string ServerUrl { get; }
    public string Model { get; }
    public string? ApiKey { get; }
    public int ActiveParallelSlots { get; }
    public bool SwitchedByAutoTuner { get; }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0 && _onDisposeAsync is not null)
        {
            await _onDisposeAsync().ConfigureAwait(false);
        }
    }
}

public interface ISwarmParallelModeController
{
    Task<SwarmEndpointLease> AcquireParallelSlotsAsync(
        int targetParallelSlots,
        string fallbackServerUrl,
        string fallbackModel,
        string? fallbackApiKey,
        Action<string>? progress,
        CancellationToken cancellationToken);
}

/// <summary>
/// Temporarily switches an AutoTuner-managed <c>llama-server</c> instance to parallel slot mode
/// (<c>parallel=4</c> with <c>kv_unified=on</c> and downward-only anti-OOM context cap &lt;= 262144)
/// for Swarm tasks, and cleanly restores the baseline settings when disposed.
/// </summary>
public sealed class AutoTunerSwarmParallelController : ISwarmParallelModeController
{
    private const int SafeSwarmContextCeiling = 262_144;

    private readonly AutoTunerClient _client;
    private readonly string _modelId;
    private readonly string? _runtimeId;
    private readonly Dictionary<string, object?>? _baselineSwitchSettings;
    private readonly TimeSpan _switchTimeout;
    private readonly bool _restoreRunningBaselineOnDispose;

    public AutoTunerSwarmParallelController(
        AutoTunerClient client,
        string modelId,
        string? runtimeId = null,
        Dictionary<string, object?>? baselineSwitchSettings = null,
        TimeSpan? switchTimeout = null,
        bool restoreRunningBaselineOnDispose = true)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _modelId = modelId ?? throw new ArgumentNullException(nameof(modelId));
        _runtimeId = string.IsNullOrWhiteSpace(runtimeId) ? null : runtimeId.Trim();
        _baselineSwitchSettings = baselineSwitchSettings is { Count: > 0 }
            ? new Dictionary<string, object?>(baselineSwitchSettings, StringComparer.Ordinal)
            : null;
        _switchTimeout = switchTimeout ?? TimeSpan.FromMinutes(10);
        _restoreRunningBaselineOnDispose = restoreRunningBaselineOnDispose;
    }

    public async Task<SwarmEndpointLease> AcquireParallelSlotsAsync(
        int targetParallelSlots,
        string fallbackServerUrl,
        string fallbackModel,
        string? fallbackApiKey,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        var desiredSlots = Math.Clamp(targetParallelSlots, 1, 4);
        if (desiredSlots <= 1)
        {
            return new SwarmEndpointLease(fallbackServerUrl, fallbackModel, fallbackApiKey, 1, switchedByAutoTuner: false);
        }

        AutoTunerStatus? preStatus = null;
        try
        {
            preStatus = await _client.GetStatusAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            progress?.Invoke($"[swarm] AutoTuner status probe failed ({ex.Message}); proceeding with current server endpoint.");
            return new SwarmEndpointLease(fallbackServerUrl, fallbackModel, fallbackApiKey, 1, switchedByAutoTuner: false);
        }

        if (preStatus.IsManualServer)
        {
            var manualSlots = preStatus.Launch?.Parallel is > 0 ? preStatus.Launch.Parallel.Value : 1;
            progress?.Invoke($"[swarm] AutoTuner reports manual_server_protected; keeping manual server (parallel={manualSlots}).");
            return new SwarmEndpointLease(fallbackServerUrl, fallbackModel, fallbackApiKey, manualSlots, switchedByAutoTuner: false);
        }

        var existingSlots = preStatus.Launch?.Parallel is > 0 ? preStatus.Launch.Parallel.Value : 1;
        if (existingSlots >= desiredSlots && !string.IsNullOrWhiteSpace(preStatus.BackendUrl))
        {
            progress?.Invoke($"[swarm] Server already running with parallel={existingSlots} slots.");
            return new SwarmEndpointLease(
                AutoTunerDiscovery.NormalizeBaseUrl(preStatus.BackendUrl),
                FirstNonEmpty(preStatus.Alias, preStatus.ActiveModel, fallbackModel)!,
                FirstNonEmpty(preStatus.BackendApiKey, fallbackApiKey),
                existingSlots,
                switchedByAutoTuner: false);
        }

        var baselineCtx = preStatus.Launch?.CtxSize;
        string? originalProfileSlot = null;
        Dictionary<string, object?>? originalCustomValues = null;
        var hasCustomSlot = false;
        try
        {
            var snap = await _client.GetSettingsAsync(_modelId, _runtimeId, cancellationToken: cancellationToken).ConfigureAwait(false);
            originalProfileSlot = snap.ProfileSlot;
            hasCustomSlot = !string.IsNullOrWhiteSpace(originalProfileSlot)
                            && originalProfileSlot.Trim().StartsWith("custom", StringComparison.OrdinalIgnoreCase);
            if (snap.Values is not null)
            {
                if (baselineCtx is null && TryReadInt(snap.Values, "ctx", "ctx_size") is int vCtx)
                {
                    baselineCtx = vCtx;
                }

                if (hasCustomSlot)
                {
                    originalCustomValues = ExtractClonableValues(snap.Values);
                }
            }
        }
        catch
        {
            // Best-effort settings read; proceed with preStatus baseline.
        }

        var safeSwarmCtx = baselineCtx is > 0
            ? Math.Min(baselineCtx.Value, SafeSwarmContextCeiling)
            : 131_072;

        // Try desiredSlots (4), then fallback to 2 if VRAM/API rejects 4.
        var attempts = desiredSlots >= 4 ? new[] { 4, 2 } : new[] { desiredSlots };
        AutoTunerStatus? swarmStatus = null;
        var activeSlots = existingSlots;

        foreach (var candidateSlots in attempts)
        {
            var switchSettings = BuildParallelSwitchSettings(candidateSlots, safeSwarmCtx, useValuesSchema: false);
            try
            {
                progress?.Invoke($"[swarm] Switching AutoTuner '{_modelId}' ({_runtimeId ?? "default"}) to parallel={candidateSlots}, kv_unified=on, ctx={safeSwarmCtx:N0}...");
                swarmStatus = await _client.SwitchAsync(
                    _modelId,
                    _runtimeId,
                    _switchTimeout,
                    progress: progress,
                    cancellationToken: cancellationToken,
                    settings: switchSettings,
                    forceRestart: true).ConfigureAwait(false);
                activeSlots = swarmStatus.Launch?.Parallel is > 0 ? swarmStatus.Launch.Parallel.Value : candidateSlots;
                break;
            }
            catch (AutoTunerApiException ex) when (ex.Status is 400 or 422)
            {
                try
                {
                    var valuesSchema = BuildParallelSwitchSettings(candidateSlots, safeSwarmCtx, useValuesSchema: true);
                    progress?.Invoke($"[swarm] Retrying AutoTuner parallel={candidateSlots} with values-schema keys...");
                    swarmStatus = await _client.SwitchAsync(
                        _modelId,
                        _runtimeId,
                        _switchTimeout,
                        progress: progress,
                        cancellationToken: cancellationToken,
                        settings: valuesSchema,
                        forceRestart: true).ConfigureAwait(false);
                    activeSlots = swarmStatus.Launch?.Parallel is > 0 ? swarmStatus.Launch.Parallel.Value : candidateSlots;
                    break;
                }
                catch (AutoTunerApiException ex2)
                {
                    progress?.Invoke($"[swarm] AutoTuner parallel={candidateSlots} failed ({ex2.Status} {ex2.Code}: {ex2.Message}).");
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                progress?.Invoke($"[swarm] AutoTuner parallel={candidateSlots} switch failed ({ex.Message}).");
            }
        }

        if (swarmStatus is null || string.IsNullOrWhiteSpace(swarmStatus.BackendUrl))
        {
            progress?.Invoke("[swarm] Falling back to existing single-slot server endpoint (requests will queue safely).");
            return new SwarmEndpointLease(fallbackServerUrl, fallbackModel, fallbackApiKey, existingSlots, switchedByAutoTuner: false);
        }

        var leaseUrl = AutoTunerDiscovery.NormalizeBaseUrl(swarmStatus.BackendUrl);
        var leaseModel = FirstNonEmpty(swarmStatus.Alias, swarmStatus.ActiveModel, swarmStatus.Model?.Id, fallbackModel)!;
        var leaseKey = FirstNonEmpty(swarmStatus.BackendApiKey, fallbackApiKey);
        progress?.Invoke($"[swarm] Parallel server ready on {leaseUrl} (active parallel={activeSlots}, ctx={swarmStatus.Launch?.CtxSize}, per-slot={swarmStatus.Launch?.EffectiveCtxPerSlot}, kv_unified={swarmStatus.Launch?.KvUnifiedEffective}).");

        return new SwarmEndpointLease(
            leaseUrl,
            leaseModel,
            leaseKey,
            activeSlots,
            switchedByAutoTuner: true,
            onDisposeAsync: async () =>
            {
                using var cleanupCts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                try
                {
                    progress?.Invoke($"[swarm] Restoring AutoTuner baseline settings for '{_modelId}' ({_runtimeId ?? "default"})...");
                    await _client.StopAsync(force: false, cleanupCts.Token).ConfigureAwait(false);

                    if (hasCustomSlot && originalCustomValues is not null && !string.IsNullOrWhiteSpace(originalProfileSlot))
                    {
                        var restorePayload = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["profile_slot"] = originalProfileSlot,
                            ["values"] = originalCustomValues,
                            ["restart"] = false
                        };
                        if (!string.IsNullOrWhiteSpace(_runtimeId))
                        {
                            restorePayload["runtime_id"] = _runtimeId;
                        }

                        await _client.UpdateSettingsAsync(_modelId, restorePayload, restart: false, cancellationToken: cleanupCts.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        try
                        {
                            await _client.ResetSettingsAsync(_modelId, restart: false, profileSlot: null, cancellationToken: cleanupCts.Token, runtimeId: _runtimeId).ConfigureAwait(false);
                        }
                        catch (AutoTunerApiException ex) when (ex.Status is 400 or 422 && !string.IsNullOrWhiteSpace(_runtimeId))
                        {
                            await _client.ResetSettingsAsync(_modelId, restart: false, profileSlot: null, cancellationToken: cleanupCts.Token).ConfigureAwait(false);
                        }
                    }

                    if (_restoreRunningBaselineOnDispose)
                    {
                        await _client.SwitchAsync(
                            _modelId,
                            _runtimeId,
                            _switchTimeout,
                            progress: progress,
                            cancellationToken: cleanupCts.Token,
                            settings: _baselineSwitchSettings,
                            forceRestart: true).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    progress?.Invoke($"[swarm] Warning while restoring AutoTuner baseline: {ex.Message}");
                }
            });
    }

    private Dictionary<string, object?> BuildParallelSwitchSettings(int slots, int ctxSize, bool useValuesSchema)
    {
        var dict = _baselineSwitchSettings is not null
            ? new Dictionary<string, object?>(_baselineSwitchSettings, StringComparer.Ordinal)
            : new Dictionary<string, object?>(StringComparer.Ordinal);

        if (useValuesSchema)
        {
            dict.Remove("parallel");
            dict.Remove("ctx_size");
            dict["parallel_enabled"] = true;
            dict["parallel_count"] = slots;
            dict["kv_unified"] = "on";
            dict["ctx"] = ctxSize;
        }
        else
        {
            dict["parallel_enabled"] = true;
            dict["parallel_count"] = slots;
            dict["parallel"] = slots;
            dict["kv_unified"] = "on";
            dict["ctx_size"] = ctxSize;
        }

        return dict;
    }

    private static int? TryReadInt(Dictionary<string, JsonElement> dict, params string[] keys)
    {
        foreach (var k in keys)
        {
            if (dict.TryGetValue(k, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var val) && val > 0)
            {
                return val;
            }
        }

        return null;
    }

    private static Dictionary<string, object?> ExtractClonableValues(Dictionary<string, JsonElement> values)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var key in new[]
                 {
                     "ctx", "ctx_size", "cache_k", "cache_v", "kv_unified",
                     "parallel_enabled", "parallel_count", "parallel",
                     "reasoning", "think_budget", "flash_attn"
                 })
        {
            if (!values.TryGetValue(key, out var el)) continue;
            switch (el.ValueKind)
            {
                case JsonValueKind.String: result[key] = el.GetString(); break;
                case JsonValueKind.Number: result[key] = el.TryGetInt64(out var l) ? l : el.GetDouble(); break;
                case JsonValueKind.True: result[key] = true; break;
                case JsonValueKind.False: result[key] = false; break;
            }
        }

        return result;
    }

    private static string? FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim();
}
