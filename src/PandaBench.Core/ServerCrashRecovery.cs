using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;

namespace PandaBench.Core;

public sealed class ServerCrashEvent
{
    [JsonPropertyName("stage")]
    public string Stage { get; init; } = string.Empty;

    [JsonPropertyName("retryNumber")]
    public int RetryNumber { get; init; }

    [JsonPropertyName("occurredAt")]
    public DateTimeOffset OccurredAt { get; init; }

    [JsonPropertyName("failureKind")]
    public string FailureKind { get; init; } = string.Empty;

    [JsonPropertyName("reason")]
    public string Reason { get; init; } = string.Empty;

    [JsonPropertyName("serverExitCode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ServerExitCode { get; init; }

    [JsonPropertyName("windowsCrashSummary")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WindowsCrashSummary { get; init; }

    [JsonPropertyName("serverLogTail")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ServerLogTail { get; init; }

    [JsonPropertyName("partialOutputChars")]
    public int PartialOutputChars { get; init; }

    [JsonPropertyName("partialReasoningChars")]
    public int PartialReasoningChars { get; init; }

    [JsonPropertyName("recoveryAction")]
    public string RecoveryAction { get; init; } = "none";

    [JsonPropertyName("recoverySucceeded")]
    public bool RecoverySucceeded { get; init; }

    [JsonPropertyName("recoveryDurationMs")]
    public long RecoveryDurationMs { get; init; }

    [JsonPropertyName("recoveryDetail")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RecoveryDetail { get; init; }
}

public sealed class ServerCrashSummary
{
    [JsonPropertyName("crashed")]
    public bool Crashed { get; init; }

    [JsonPropertyName("crashCount")]
    public int CrashCount { get; init; }

    [JsonPropertyName("retriesUsed")]
    public int RetriesUsed { get; init; }

    [JsonPropertyName("maxRetries")]
    public int MaxRetries { get; init; }

    [JsonPropertyName("recovered")]
    public bool Recovered { get; init; }

    [JsonPropertyName("events")]
    public List<ServerCrashEvent> Events { get; init; } = [];
}

public sealed class LlamaServerCrashException : InvalidOperationException
{
    public LlamaServerCrashException(
        string message,
        string failureKind,
        int? httpStatusCode = null,
        Exception? innerException = null,
        ServerCrashSummary? crashSummary = null)
        : base(message, innerException)
    {
        FailureKind = string.IsNullOrWhiteSpace(failureKind) ? "transport_error" : failureKind;
        HttpStatusCode = httpStatusCode;
        CrashSummary = crashSummary;
    }

    public string FailureKind { get; }
    public int? HttpStatusCode { get; }
    public ServerCrashSummary? CrashSummary { get; }
}

public sealed class ServerCrashContext
{
    public required string StageName { get; init; }
    public required int RetryNumber { get; init; }
    public required int MaxRetries { get; init; }
    public required string ServerUrl { get; init; }
    public required string Model { get; init; }
    public required string FailureKind { get; init; }
    public required string ErrorMessage { get; init; }
    public int? PreviousProcessId { get; init; }
    public ServerRuntimeInfo? Runtime { get; init; }
}

public sealed class ServerRecoveryResult
{
    public bool Succeeded { get; init; }
    public string Action { get; init; } = "none";
    public string Detail { get; init; } = string.Empty;
    public string? UpdatedServerUrl { get; init; }
    public string? UpdatedModel { get; init; }
    public string? UpdatedServerApiKey { get; init; }
    public ServerRuntimeInfo? UpdatedRuntime { get; init; }
    public int? ObservedExitCode { get; init; }
    public string? WindowsCrashSummary { get; init; }
    public string? ServerLogTail { get; init; }
}

public interface IServerCrashRecoveryHandler
{
    Task<ServerRecoveryResult> RecoverAsync(
        ServerCrashContext context,
        Action<string>? progress,
        CancellationToken cancellationToken);
}

public sealed class LocalServerLaunchSnapshot
{
    public int ProcessId { get; init; }
    public string? ExecutablePath { get; init; }
    public string? ProcessName { get; init; }
    public string? RawCommandLine { get; init; }
    public string? WorkingDirectory { get; init; }
    public string? ParentProcessName { get; init; }
    public Dictionary<string, string>? Environment { get; init; }
    public string? ModelPath { get; init; }
    public string? ServerApiKey { get; init; }

    public bool CanRelaunch => !string.IsNullOrWhiteSpace(ExecutablePath) && File.Exists(ExecutablePath);
}

public static class ServerCrashDiagnostics
{
    public const int DefaultMaxRetries = BenchmarkDefaults.DefaultServerCrashRetries;
    public static readonly TimeSpan DefaultServerRestartTimeout = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan DefaultHealthWaitTimeout = TimeSpan.FromSeconds(60);

    public sealed record WindowsCrashRecord(
        string ApplicationName,
        string FaultingModule,
        string ExceptionCode,
        string FaultOffset,
        int? ProcessId,
        int? ExitCode,
        string Summary);

    public static bool TryClassifyTransportException(Exception exception, out string failureKind)
    {
        if (exception is LlamaServerCrashException crash)
        {
            failureKind = crash.FailureKind;
            return true;
        }

        var current = exception;
        while (current is not null)
        {
            if (current is SocketException socketEx)
            {
                failureKind = socketEx.SocketErrorCode switch
                {
                    SocketError.ConnectionRefused => "connection_refused",
                    SocketError.ConnectionReset or SocketError.ConnectionAborted or SocketError.Shutdown => "connection_reset",
                    SocketError.HostUnreachable or SocketError.NetworkUnreachable => "host_unreachable",
                    _ => "socket_error"
                };
                return true;
            }

            if (current is HttpRequestException httpEx)
            {
                if (httpEx.InnerException is not null && TryClassifyTransportException(httpEx.InnerException, out failureKind))
                {
                    return true;
                }

                if (httpEx.StatusCode is { } status && IsRetryableServerStatus(status, httpEx.Message))
                {
                    failureKind = $"http_{(int)status}";
                    return true;
                }

                failureKind = "connection_error";
                return true;
            }

            if (current is IOException ioEx)
            {
                if (ioEx.InnerException is not null && TryClassifyTransportException(ioEx.InnerException, out failureKind))
                {
                    return true;
                }

                failureKind = "stream_error";
                return true;
            }

            current = current.InnerException;
        }

        failureKind = string.Empty;
        return false;
    }

    public static bool IsRetryableServerStatus(HttpStatusCode statusCode, string? responseBody)
    {
        var code = (int)statusCode;
        if (code is 502 or 503 or 504)
        {
            return true;
        }

        if (code != 500)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(responseBody))
        {
            return true;
        }

        var lower = responseBody.ToLowerInvariant();
        if (lower.Contains("exceed_context_size", StringComparison.Ordinal)
            || lower.Contains("context size", StringComparison.Ordinal)
            || lower.Contains("n_ctx", StringComparison.Ordinal)
            || lower.Contains("invalid_request", StringComparison.Ordinal)
            || lower.Contains("invalid argument", StringComparison.Ordinal)
            || lower.Contains("not found", StringComparison.Ordinal)
            || lower.Contains("unsupported", StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    public static string ExtractArgumentsAfterExecutable(string? rawCommandLine, string? executablePath = null)
    {
        if (string.IsNullOrWhiteSpace(rawCommandLine))
        {
            return string.Empty;
        }

        var trimmed = rawCommandLine.Trim();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        if (trimmed[0] == '"')
        {
            var closing = trimmed.IndexOf('"', 1);
            if (closing > 0)
            {
                return trimmed[(closing + 1)..].TrimStart();
            }
        }

        if (!string.IsNullOrWhiteSpace(executablePath))
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (trimmed.StartsWith(executablePath, comparison)
                && (trimmed.Length == executablePath.Length || char.IsWhiteSpace(trimmed[executablePath.Length])))
            {
                return trimmed[executablePath.Length..].TrimStart();
            }
        }

        var firstSpace = trimmed.IndexOfAny([' ', '\t']);
        return firstSpace < 0 ? string.Empty : trimmed[(firstSpace + 1)..].TrimStart();
    }

    public static WindowsCrashRecord? TryReadRecentWindowsAppCrash(
        string? executableName = "llama-server.exe",
        int? expectedPid = null,
        TimeSpan? lookback = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            var lookbackMs = (long)Math.Clamp((lookback ?? TimeSpan.FromSeconds(90)).TotalMilliseconds, 5_000, 600_000);
            var query = $"*[System[(EventID=1000) and TimeCreated[timediff(@SystemTime) <= {lookbackMs}]]]";
            var startInfo = new ProcessStartInfo
            {
                FileName = "wevtutil.exe",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            startInfo.ArgumentList.Add("qe");
            startInfo.ArgumentList.Add("Application");
            startInfo.ArgumentList.Add($"/q:{query}");
            startInfo.ArgumentList.Add("/c:5");
            startInfo.ArgumentList.Add("/rd:true");
            startInfo.ArgumentList.Add("/f:xml");

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return null;
            }

            var outputTask = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(3000))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* best effort */ }
                return null;
            }

            var xml = outputTask.GetAwaiter().GetResult();
            return ParseWindowsAppCrashXml(xml, executableName, expectedPid);
        }
        catch
        {
            return null;
        }
    }

    public static WindowsCrashRecord? ParseWindowsAppCrashXml(
        string? xml,
        string? expectedExecutableName = "llama-server.exe",
        int? expectedPid = null)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            return null;
        }

        try
        {
            var wrapped = $"<Events>{xml}</Events>";
            var document = XDocument.Parse(wrapped);
            var targetExe = string.IsNullOrWhiteSpace(expectedExecutableName)
                ? "llama-server"
                : Path.GetFileName(expectedExecutableName.Trim());
            var targetStem = Path.GetFileNameWithoutExtension(targetExe);

            WindowsCrashRecord? fallback = null;
            foreach (var ev in document.Root?.Elements().Where(e => e.Name.LocalName == "Event") ?? [])
            {
                var eventData = ev.Descendants().FirstOrDefault(e => e.Name.LocalName == "EventData");
                if (eventData is null)
                {
                    continue;
                }

                var data = eventData.Elements().Where(e => e.Name.LocalName == "Data").Select(e => e.Value.Trim()).ToList();
                if (data.Count < 8)
                {
                    continue;
                }

                var appName = data[0];
                if (string.IsNullOrWhiteSpace(appName))
                {
                    continue;
                }

                if (!string.Equals(appName, targetExe, StringComparison.OrdinalIgnoreCase)
                    && !appName.Contains(targetStem, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var moduleName = data[3];
                var rawException = data[6];
                var exceptionCode = rawException.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    ? rawException.ToLowerInvariant()
                    : "0x" + rawException.ToLowerInvariant();
                var rawOffset = data[7];
                var faultOffset = rawOffset.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    ? rawOffset.ToLowerInvariant()
                    : "0x" + rawOffset.ToLowerInvariant();

                int? parsedPid = null;
                if (data.Count > 8)
                {
                    var pidText = data[8].Trim();
                    if (pidText.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                    {
                        if (int.TryParse(pidText[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hexPid))
                        {
                            parsedPid = hexPid;
                        }
                    }
                    else if (int.TryParse(pidText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var decPid))
                    {
                        parsedPid = decPid;
                    }
                }

                int? exitCode = null;
                var hexCode = exceptionCode.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? exceptionCode[2..] : exceptionCode;
                if (uint.TryParse(hexCode, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var unsignedCode))
                {
                    exitCode = unchecked((int)unsignedCode);
                }

                var summary = string.IsNullOrWhiteSpace(moduleName)
                    ? $"{appName} ({exceptionCode} @ {faultOffset})"
                    : $"{appName} in {moduleName} ({exceptionCode} @ {faultOffset})";

                var record = new WindowsCrashRecord(appName, moduleName, exceptionCode, faultOffset, parsedPid, exitCode, summary);
                if (expectedPid.HasValue && parsedPid == expectedPid.Value)
                {
                    return record;
                }

                fallback ??= record;
            }

            return fallback;
        }
        catch
        {
            return null;
        }
    }

    public static bool IsProcessAlive(int pid)
    {
        if (pid <= 0)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    public static string? TryGetParentProcessName(int pid)
    {
        if (pid <= 0 || !OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-Command");
            startInfo.ArgumentList.Add($"$p=(Get-CimInstance Win32_Process -Filter 'ProcessId={pid}').ParentProcessId; if($p){{(Get-Process -Id $p -ErrorAction SilentlyContinue).ProcessName}}");

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return null;
            }

            var outputTask = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(3000))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* best effort */ }
                return null;
            }

            var name = outputTask.GetAwaiter().GetResult().Trim();
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch
        {
            return null;
        }
    }

    public static string? TrimLogTail(string? logTail, int maxChars = 2000)
    {
        if (string.IsNullOrWhiteSpace(logTail))
        {
            return null;
        }

        var trimmed = logTail.Trim();
        return trimmed.Length <= maxChars ? trimmed : "…" + trimmed[^maxChars..];
    }

    public static async Task<bool> CheckServerHealthAsync(
        string serverUrl,
        string? apiKey,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        try
        {
            using var client = new HttpClient { Timeout = timeout };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                string.IsNullOrWhiteSpace(apiKey) ? "no-key" : apiKey.Trim());
            var baseUri = serverUrl.EndsWith('/') ? serverUrl : serverUrl + "/";
            using var response = await client.GetAsync(new Uri(new Uri(baseUri), "health"), cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return true;
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                using var modelsResponse = await client.GetAsync(new Uri(new Uri(baseUri), "v1/models"), cancellationToken).ConfigureAwait(false);
                return modelsResponse.IsSuccessStatusCode;
            }

            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<bool> WaitForServerHealthyAsync(
        string serverUrl,
        string? apiKey,
        TimeSpan timeout,
        Process? watchedProcess,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        var pollDelay = TimeSpan.FromSeconds(2);
        var lastLog = DateTimeOffset.MinValue;

        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (watchedProcess is not null)
            {
                try
                {
                    if (watchedProcess.HasExited)
                    {
                        return false;
                    }
                }
                catch
                {
                    // Ignore process access errors.
                }
            }

            if (await CheckServerHealthAsync(serverUrl, apiKey, TimeSpan.FromSeconds(4), cancellationToken).ConfigureAwait(false))
            {
                return true;
            }

            var now = DateTimeOffset.UtcNow;
            if (now - lastLog >= TimeSpan.FromSeconds(10))
            {
                progress?.Invoke($"Waiting for llama-server at {serverUrl} to become healthy...");
                lastLog = now;
            }

            await Task.Delay(pollDelay, cancellationToken).ConfigureAwait(false);
        }

        return false;
    }

    public static string BuildConciseReason(
        string failureKind,
        string errorMessage,
        int? exitCode,
        string? windowsCrashSummary)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(errorMessage))
        {
            parts.Add(errorMessage.Trim());
        }
        else if (!string.IsNullOrWhiteSpace(failureKind))
        {
            parts.Add(failureKind);
        }

        if (!string.IsNullOrWhiteSpace(windowsCrashSummary))
        {
            parts.Add("Windows crash: " + windowsCrashSummary.Trim());
        }
        else if (exitCode.HasValue)
        {
            parts.Add($"exit code {exitCode.Value} (0x{unchecked((uint)exitCode.Value):X8})");
        }

        return string.Join(" | ", parts);
    }
}

public sealed class AutoTunerServerCrashRecoveryHandler : IServerCrashRecoveryHandler
{
    private readonly AutoTunerClient? _sharedClient;
    private readonly AutoTunerConnection? _connection;
    private readonly string _modelId;
    private readonly string? _runtimeId;
    private readonly IDictionary<string, object?>? _settings;
    private readonly TimeSpan _switchTimeout;
    private readonly string? _tunerVersion;
    private readonly AutoTunerModel? _catalogModel;

    public AutoTunerServerCrashRecoveryHandler(
        AutoTunerClient sharedClient,
        string modelId,
        string? runtimeId,
        IDictionary<string, object?>? settings,
        TimeSpan switchTimeout,
        string? tunerVersion = null,
        AutoTunerModel? catalogModel = null)
    {
        _sharedClient = sharedClient ?? throw new ArgumentNullException(nameof(sharedClient));
        _modelId = modelId;
        _runtimeId = runtimeId;
        _settings = settings;
        _switchTimeout = switchTimeout;
        _tunerVersion = tunerVersion;
        _catalogModel = catalogModel;
    }

    public AutoTunerServerCrashRecoveryHandler(
        AutoTunerConnection connection,
        string modelId,
        string? runtimeId,
        IDictionary<string, object?>? settings,
        TimeSpan switchTimeout,
        string? tunerVersion = null,
        AutoTunerModel? catalogModel = null)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _modelId = modelId;
        _runtimeId = runtimeId;
        _settings = settings;
        _switchTimeout = switchTimeout;
        _tunerVersion = tunerVersion;
        _catalogModel = catalogModel;
    }

    public async Task<ServerRecoveryResult> RecoverAsync(
        ServerCrashContext context,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        var exeName = string.IsNullOrWhiteSpace(context.Runtime?.ServerBinary)
            ? "llama-server.exe"
            : Path.GetFileName(context.Runtime.ServerBinary);
        var winCrash = ServerCrashDiagnostics.TryReadRecentWindowsAppCrash(exeName, context.PreviousProcessId);

        AutoTunerClient? ownedClient = null;
        var client = _sharedClient;
        try
        {
            if (client is null)
            {
                ownedClient = new AutoTunerClient(_connection!, timeout: _switchTimeout + TimeSpan.FromMinutes(5));
                client = ownedClient;
            }

            var logTail = TryReadAutoTunerLocalLogTail(context.Runtime?.ProbeNotes);

            if (winCrash is not null)
            {
                progress?.Invoke($"{context.StageName}: detected OS crash report — {winCrash.Summary}");
            }

            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);

            progress?.Invoke($"{context.StageName}: asking AutoTuner to restart {_modelId}"
                             + (string.IsNullOrWhiteSpace(_runtimeId) ? string.Empty : $" on {_runtimeId}")
                             + $" (retry {context.RetryNumber}/{context.MaxRetries})...");

            var status = await client.SwitchAsync(
                _modelId,
                _runtimeId,
                _switchTimeout,
                progress: progress,
                cancellationToken: cancellationToken,
                settings: _settings,
                forceRestart: true).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(status.BackendUrl))
            {
                return new ServerRecoveryResult
                {
                    Succeeded = false,
                    Action = "autotuner_switch_restart",
                    Detail = "AutoTuner restart completed without returning backend_url.",
                    ObservedExitCode = winCrash?.ExitCode,
                    WindowsCrashSummary = winCrash?.Summary,
                    ServerLogTail = logTail
                };
            }

            var backendUrl = status.BackendUrl.TrimEnd('/');
            var healthy = await ServerCrashDiagnostics.WaitForServerHealthyAsync(
                backendUrl,
                status.BackendApiKey,
                TimeSpan.FromSeconds(30),
                watchedProcess: null,
                progress,
                cancellationToken).ConfigureAwait(false);

            if (!healthy)
            {
                return new ServerRecoveryResult
                {
                    Succeeded = false,
                    Action = "autotuner_switch_restart",
                    Detail = $"AutoTuner restarted the server, but {backendUrl}/health did not return 200.",
                    ObservedExitCode = winCrash?.ExitCode,
                    WindowsCrashSummary = winCrash?.Summary,
                    ServerLogTail = logTail
                };
            }

            var updatedRuntime = status.ToRuntimeInfo(_tunerVersion ?? client.Version, _catalogModel);
            var updatedModel = string.IsNullOrWhiteSpace(status.Alias) ? context.Model : status.Alias;
            progress?.Invoke($"{context.StageName}: AutoTuner restarted {updatedModel} on {backendUrl} (PID {status.Pid?.ToString() ?? "?"}). Resuming {context.StageName}...");

            return new ServerRecoveryResult
            {
                Succeeded = true,
                Action = "autotuner_switch_restart",
                Detail = $"Restarted via AutoTuner (PID {status.Pid?.ToString() ?? "?"}).",
                UpdatedServerUrl = backendUrl,
                UpdatedModel = updatedModel,
                UpdatedServerApiKey = status.BackendApiKey,
                UpdatedRuntime = updatedRuntime,
                ObservedExitCode = winCrash?.ExitCode,
                WindowsCrashSummary = winCrash?.Summary,
                ServerLogTail = logTail
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ServerRecoveryResult
            {
                Succeeded = false,
                Action = "autotuner_switch_restart",
                Detail = $"AutoTuner restart failed: {ex.Message}",
                ObservedExitCode = winCrash?.ExitCode,
                WindowsCrashSummary = winCrash?.Summary
            };
        }
        finally
        {
            ownedClient?.Dispose();
        }
    }

    private static string? TryReadAutoTunerLocalLogTail(IReadOnlyList<string>? probeNotes)
    {
        try
        {
            string? path = null;
            if (probeNotes is not null)
            {
                const string prefix = "autotuner server log:";
                foreach (var note in probeNotes)
                {
                    if (note.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        var candidate = note[prefix.Length..].Trim();
                        if (File.Exists(candidate))
                        {
                            path = candidate;
                            break;
                        }
                    }
                }
            }

            if (path is null)
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrWhiteSpace(home))
                {
                    var fallback = Path.Combine(home, ".autotuner", "logs", "autotuner-app.log");
                    if (File.Exists(fallback))
                    {
                        path = fallback;
                    }
                }
            }

            if (path is null)
            {
                return null;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var lines = new Queue<string>(60);
            while (reader.ReadLine() is { } line)
            {
                if (lines.Count >= 60)
                {
                    lines.Dequeue();
                }

                lines.Enqueue(line);
            }

            return lines.Count == 0 ? null : ServerCrashDiagnostics.TrimLogTail(string.Join(Environment.NewLine, lines));
        }
        catch
        {
            return null;
        }
    }
}

public sealed class LocalProcessServerCrashRecoveryHandler : IServerCrashRecoveryHandler
{
    private readonly LocalServerLaunchSnapshot _snapshot;
    private readonly TimeSpan _restartTimeout;
    private Process? _lastSpawnedProcess;

    public LocalProcessServerCrashRecoveryHandler(
        LocalServerLaunchSnapshot snapshot,
        TimeSpan? restartTimeout = null)
    {
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _restartTimeout = restartTimeout ?? ServerCrashDiagnostics.DefaultServerRestartTimeout;
    }

    public async Task<ServerRecoveryResult> RecoverAsync(
        ServerCrashContext context,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        int? observedExitCode = null;
        if (_lastSpawnedProcess is not null)
        {
            try
            {
                if (_lastSpawnedProcess.HasExited)
                {
                    observedExitCode = _lastSpawnedProcess.ExitCode;
                }
            }
            catch
            {
                // Ignore process access errors.
            }
        }

        var trackedPid = _lastSpawnedProcess is not null ? TryGetPid(_lastSpawnedProcess) : context.PreviousProcessId ?? _snapshot.ProcessId;
        var exeName = string.IsNullOrWhiteSpace(_snapshot.ExecutablePath)
            ? "llama-server.exe"
            : Path.GetFileName(_snapshot.ExecutablePath);
        var winCrash = ServerCrashDiagnostics.TryReadRecentWindowsAppCrash(exeName, trackedPid);
        observedExitCode ??= winCrash?.ExitCode;

        if (winCrash is not null)
        {
            progress?.Invoke($"{context.StageName}: detected OS crash report — {winCrash.Summary}");
        }

        if (!_snapshot.CanRelaunch)
        {
            return new ServerRecoveryResult
            {
                Succeeded = false,
                Action = "local_process_relaunch",
                Detail = "Local llama-server executable path could not be captured before the crash.",
                ObservedExitCode = observedExitCode,
                WindowsCrashSummary = winCrash?.Summary
            };
        }

        try
        {
            await EnsurePreviousProcessExitedAsync(context.ServerUrl, _snapshot.ServerApiKey, trackedPid, cancellationToken).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);

            var arguments = ServerCrashDiagnostics.ExtractArgumentsAfterExecutable(_snapshot.RawCommandLine, _snapshot.ExecutablePath);
            var startInfo = new ProcessStartInfo
            {
                FileName = _snapshot.ExecutablePath!,
                Arguments = arguments,
                WorkingDirectory = string.IsNullOrWhiteSpace(_snapshot.WorkingDirectory)
                    ? (Path.GetDirectoryName(_snapshot.ExecutablePath!) ?? Environment.CurrentDirectory)
                    : _snapshot.WorkingDirectory,
                UseShellExecute = false,
                CreateNoWindow = false
            };

            if (_snapshot.Environment is not null)
            {
                foreach (var (key, value) in _snapshot.Environment)
                {
                    if (!string.IsNullOrWhiteSpace(key) && value is not null)
                    {
                        startInfo.Environment[key] = value;
                    }
                }
            }

            progress?.Invoke($"{context.StageName}: restarting local server '{Path.GetFileName(_snapshot.ExecutablePath!)}' (retry {context.RetryNumber}/{context.MaxRetries})...");
            var spawned = Process.Start(startInfo);
            if (spawned is null)
            {
                return new ServerRecoveryResult
                {
                    Succeeded = false,
                    Action = "local_process_relaunch",
                    Detail = "Process.Start returned null for local llama-server relaunch.",
                    ObservedExitCode = observedExitCode,
                    WindowsCrashSummary = winCrash?.Summary
                };
            }

            _lastSpawnedProcess = spawned;
            var healthy = await ServerCrashDiagnostics.WaitForServerHealthyAsync(
                context.ServerUrl,
                _snapshot.ServerApiKey,
                _restartTimeout,
                spawned,
                progress,
                cancellationToken).ConfigureAwait(false);

            if (!healthy)
            {
                var detail = spawned.HasExited
                    ? $"Relaunched llama-server exited prematurely during startup (exit code {spawned.ExitCode} / 0x{unchecked((uint)spawned.ExitCode):X8})."
                    : $"Relaunched llama-server did not report /health 200 within {_restartTimeout.TotalSeconds:0}s.";
                return new ServerRecoveryResult
                {
                    Succeeded = false,
                    Action = "local_process_relaunch",
                    Detail = detail,
                    ObservedExitCode = observedExitCode,
                    WindowsCrashSummary = winCrash?.Summary
                };
            }

            progress?.Invoke($"{context.StageName}: local llama-server restarted cleanly (PID {spawned.Id}). Resuming {context.StageName}...");
            return new ServerRecoveryResult
            {
                Succeeded = true,
                Action = "local_process_relaunch",
                Detail = $"Relaunched {_snapshot.ExecutablePath} (PID {spawned.Id}).",
                UpdatedServerUrl = context.ServerUrl,
                UpdatedModel = context.Model,
                ObservedExitCode = observedExitCode,
                WindowsCrashSummary = winCrash?.Summary
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ServerRecoveryResult
            {
                Succeeded = false,
                Action = "local_process_relaunch",
                Detail = $"Local server relaunch failed: {ex.Message}",
                ObservedExitCode = observedExitCode,
                WindowsCrashSummary = winCrash?.Summary
            };
        }
    }

    private static int? TryGetPid(Process process)
    {
        try { return process.Id; } catch { return null; }
    }

    private static async Task EnsurePreviousProcessExitedAsync(
        string serverUrl,
        string? apiKey,
        int? previousPid,
        CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);
        int? port = Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri) ? uri.Port : null;

        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pidAlive = previousPid.HasValue && ServerCrashDiagnostics.IsProcessAlive(previousPid.Value);
            var portPid = port.HasValue ? LocalProcessInspector.FindListeningProcessId(port.Value) : null;
            if (!pidAlive && portPid is null)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);
        }

        var healthy = await ServerCrashDiagnostics.CheckServerHealthAsync(serverUrl, apiKey, TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
        if (healthy)
        {
            return;
        }

        var killPid = previousPid is > 0 && ServerCrashDiagnostics.IsProcessAlive(previousPid.Value)
            ? previousPid
            : (port.HasValue ? LocalProcessInspector.FindListeningProcessId(port.Value) : null);
        if (killPid is > 0)
        {
            try
            {
                using var stuck = Process.GetProcessById(killPid.Value);
                stuck.Kill(entireProcessTree: true);
                stuck.WaitForExit(5000);
            }
            catch
            {
                // Best effort only.
            }
        }
    }
}

public sealed class HealthWaitServerCrashRecoveryHandler : IServerCrashRecoveryHandler
{
    private readonly string? _apiKey;
    private readonly TimeSpan _waitTimeout;

    public HealthWaitServerCrashRecoveryHandler(string? apiKey = null, TimeSpan? waitTimeout = null)
    {
        _apiKey = apiKey;
        _waitTimeout = waitTimeout ?? ServerCrashDiagnostics.DefaultHealthWaitTimeout;
    }

    public async Task<ServerRecoveryResult> RecoverAsync(
        ServerCrashContext context,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Invoke($"{context.StageName}: waiting up to {_waitTimeout.TotalSeconds:0}s for {context.ServerUrl} to recover (retry {context.RetryNumber}/{context.MaxRetries})...");
        await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);

        var healthy = await ServerCrashDiagnostics.WaitForServerHealthyAsync(
            context.ServerUrl,
            _apiKey,
            _waitTimeout,
            watchedProcess: null,
            progress,
            cancellationToken).ConfigureAwait(false);

        return new ServerRecoveryResult
        {
            Succeeded = healthy,
            Action = "health_wait",
            Detail = healthy
                ? $"Server at {context.ServerUrl} became healthy again."
                : $"Server at {context.ServerUrl} did not return healthy within {_waitTimeout.TotalSeconds:0}s."
        };
    }
}
