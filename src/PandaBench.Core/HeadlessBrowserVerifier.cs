using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace PandaBench.Core;

public sealed class LocalStaticHttpServer : IAsyncDisposable, IDisposable
{
    private readonly string _rootDir;
    private readonly HttpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;

    public LocalStaticHttpServer(string rootDirectory)
    {
        _rootDir = Path.GetFullPath(rootDirectory);
        var port = AllocateEphemeralPort();
        BaseUrl = $"http://127.0.0.1:{port}/";
        _listener = new HttpListener();
        _listener.Prefixes.Add(BaseUrl);
        _listener.Start();
        _acceptLoop = Task.Run(() => ServeLoopAsync(_cts.Token));
    }

    public string BaseUrl { get; }

    private async Task ServeLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            _ = Task.Run(() => HandleRequestAsync(ctx), CancellationToken.None);
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx)
    {
        try
        {
            var rawPath = ctx.Request.Url?.AbsolutePath ?? "/";
            var rel = Uri.UnescapeDataString(rawPath).TrimStart('/');
            if (string.IsNullOrEmpty(rel))
            {
                rel = "index.html";
            }

            var candidate = Path.GetFullPath(Path.Combine(_rootDir, rel.Replace('/', Path.DirectorySeparatorChar)));
            var rootWithSep = Path.TrimEndingDirectorySeparator(_rootDir) + Path.DirectorySeparatorChar;
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

            if (!candidate.StartsWith(rootWithSep, comparison) || !File.Exists(candidate))
            {
                ctx.Response.StatusCode = 404;
                ctx.Response.Close();
                return;
            }

            var bytes = await File.ReadAllBytesAsync(candidate).ConfigureAwait(false);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = GetMimeType(candidate);
            ctx.Response.ContentLength64 = bytes.Length;
            await ctx.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
            ctx.Response.Close();
        }
        catch
        {
            try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { /* ignore */ }
        }
    }

    private static string GetMimeType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".js" or ".mjs" => "application/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".json" => "application/json; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".md" or ".txt" => "text/plain; charset=utf-8",
        _ => "application/octet-stream"
    };

    private static int AllocateEphemeralPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { /* ignore */ }
        try { _listener.Close(); } catch { /* ignore */ }
        try { await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { /* ignore */ }
        _cts.Dispose();
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

public sealed class CdpSession : IAsyncDisposable
{
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly ConcurrentQueue<string> _consoleErrors = new();
    private readonly ConcurrentQueue<string> _uncaughtExceptions = new();
    private readonly ConcurrentQueue<string> _observedRequests = new();
    private readonly CancellationTokenSource _receiveCts = new();
    private int _nextId;
    private Task? _receiveTask;
    private TaskCompletionSource<bool>? _loadEventTcs;

    public IReadOnlyList<string> ConsoleErrors => _consoleErrors.ToArray();
    public IReadOnlyList<string> UncaughtExceptions => _uncaughtExceptions.ToArray();
    public IReadOnlyList<string> ObservedRequests => _observedRequests.ToArray();

    public async Task ConnectAsync(string webSocketDebuggerUrl, CancellationToken ct)
    {
        await _ws.ConnectAsync(new Uri(webSocketDebuggerUrl), ct).ConfigureAwait(false);
        _receiveTask = Task.Run(() => ReceiveLoopAsync(_receiveCts.Token));
        await SendCommandAsync("Page.enable", null, ct).ConfigureAwait(false);
        await SendCommandAsync("Runtime.enable", null, ct).ConfigureAwait(false);
        await SendCommandAsync("Network.enable", null, ct).ConfigureAwait(false);
        try { await SendCommandAsync("Log.enable", null, ct).ConfigureAwait(false); } catch { /* optional */ }
    }

    public async Task AddInitScriptAsync(string scriptSource, CancellationToken ct = default)
    {
        await SendCommandAsync("Page.addScriptToEvaluateOnNewDocument", new { source = scriptSource }, ct).ConfigureAwait(false);
    }

    public async Task NavigateAsync(string url, int timeoutMs = 15_000, CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _loadEventTcs = tcs;

        await SendCommandAsync("Page.navigate", new { url }, ct).ConfigureAwait(false);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeoutMs);
        try
        {
            await tcs.Task.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Fall through to readyState check.
        }

        // Wait briefly for readyState == complete.
        for (var i = 0; i < 20; i++)
        {
            var (ok, val, _) = await TryEvaluateJsonAsync("document.readyState", ct).ConfigureAwait(false);
            if (ok && val.ValueKind == JsonValueKind.String && string.Equals(val.GetString(), "complete", StringComparison.Ordinal))
            {
                break;
            }

            await Task.Delay(100, ct).ConfigureAwait(false);
        }
    }

    public async Task<(bool Ok, JsonElement Value, string? Error)> TryEvaluateJsonAsync(string expression, CancellationToken ct = default)
    {
        var res = await SendCommandAsync("Runtime.evaluate", new
        {
            expression,
            returnByValue = true,
            awaitPromise = true
        }, ct).ConfigureAwait(false);

        if (res.TryGetProperty("exceptionDetails", out var exc))
        {
            return (false, default, exc.GetRawText());
        }

        if (res.TryGetProperty("result", out var resultObj))
        {
            if (resultObj.TryGetProperty("value", out var value))
            {
                return (true, value.Clone(), null);
            }

            return (true, default, null);
        }

        return (false, default, "Missing result from Runtime.evaluate.");
    }

    public async Task<JsonElement> EvaluateJsonAsync(string expression, CancellationToken ct = default)
    {
        var (ok, value, error) = await TryEvaluateJsonAsync(expression, ct).ConfigureAwait(false);
        if (!ok)
        {
            throw new InvalidOperationException($"CDP Runtime.evaluate failed: {error}");
        }

        return value;
    }

    public async Task DispatchKeyAsync(string key, string code, int windowsVirtualKeyCode, CancellationToken ct = default)
    {
        await SendCommandAsync("Input.dispatchKeyEvent", new
        {
            type = "rawKeyDown",
            key,
            code,
            windowsVirtualKeyCode,
            nativeVirtualKeyCode = windowsVirtualKeyCode
        }, ct).ConfigureAwait(false);

        if (key.Length == 1)
        {
            await SendCommandAsync("Input.dispatchKeyEvent", new
            {
                type = "char",
                text = key,
                unmodifiedText = key,
                key,
                code,
                windowsVirtualKeyCode
            }, ct).ConfigureAwait(false);
        }

        await SendCommandAsync("Input.dispatchKeyEvent", new
        {
            type = "keyUp",
            key,
            code,
            windowsVirtualKeyCode,
            nativeVirtualKeyCode = windowsVirtualKeyCode
        }, ct).ConfigureAwait(false);
    }

    public async Task ClickMouseAtAsync(double x, double y, CancellationToken ct = default)
    {
        await SendCommandAsync("Input.dispatchMouseEvent", new { type = "mouseMoved", x, y }, ct).ConfigureAwait(false);
        await SendCommandAsync("Input.dispatchMouseEvent", new { type = "mousePressed", x, y, button = "left", clickCount = 1 }, ct).ConfigureAwait(false);
        await SendCommandAsync("Input.dispatchMouseEvent", new { type = "mouseReleased", x, y, button = "left", clickCount = 1 }, ct).ConfigureAwait(false);
    }

    public async Task<byte[]?> TryCaptureScreenshotPngAsync(CancellationToken ct = default)
    {
        try
        {
            var res = await SendCommandAsync("Page.captureScreenshot", new { format = "png" }, ct).ConfigureAwait(false);
            if (res.ValueKind == JsonValueKind.Object
                && res.TryGetProperty("data", out var dataEl)
                && dataEl.ValueKind == JsonValueKind.String)
            {
                var base64 = dataEl.GetString();
                if (!string.IsNullOrWhiteSpace(base64))
                {
                    return Convert.FromBase64String(base64);
                }
            }
        }
        catch
        {
            // Best-effort screenshot capture must never fail evaluation.
        }

        return null;
    }

    public async Task<JsonElement> SendCommandAsync(string method, object? parameters, CancellationToken ct = default)
    {
        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        var payload = parameters is null
            ? JsonSerializer.Serialize(new { id, method })
            : JsonSerializer.Serialize(new { id, method, @params = parameters });

        var bytes = Encoding.UTF8.GetBytes(payload);
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            return await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch
        {
            _pending.TryRemove(id, out _);
            throw;
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();

        try
        {
            while (!ct.IsCancellationRequested && _ws.State == WebSocketState.Open)
            {
                ms.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await _ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }

                    ms.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                var json = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                ProcessIncomingMessage(json);
            }
        }
        catch
        {
            // Socket closed or cancelled.
        }
        finally
        {
            foreach (var (_, tcs) in _pending)
            {
                tcs.TrySetCanceled();
            }
        }
    }

    private void ProcessIncomingMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var id))
            {
                if (_pending.TryRemove(id, out var tcs))
                {
                    if (root.TryGetProperty("error", out var errEl))
                    {
                        tcs.TrySetException(new InvalidOperationException($"CDP error: {errEl.GetRawText()}"));
                    }
                    else if (root.TryGetProperty("result", out var resEl))
                    {
                        tcs.TrySetResult(resEl.Clone());
                    }
                    else
                    {
                        tcs.TrySetResult(default);
                    }
                }

                return;
            }

            if (!root.TryGetProperty("method", out var methodEl) || methodEl.ValueKind != JsonValueKind.String)
            {
                return;
            }

            var method = methodEl.GetString();
            root.TryGetProperty("params", out var p);

            switch (method)
            {
                case "Page.loadEventFired":
                    _loadEventTcs?.TrySetResult(true);
                    break;

                case "Runtime.exceptionThrown":
                    if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty("exceptionDetails", out var det))
                    {
                        var text = det.TryGetProperty("text", out var t) ? t.GetString() : "Uncaught exception";
                        var desc = det.TryGetProperty("exception", out var exObj) && exObj.TryGetProperty("description", out var dEl)
                            ? dEl.GetString()
                            : null;
                        _uncaughtExceptions.Enqueue(string.IsNullOrWhiteSpace(desc) ? (text ?? "Uncaught JS exception") : $"{text}: {desc}");
                    }
                    break;

                case "Runtime.consoleAPICalled":
                    if (p.ValueKind == JsonValueKind.Object
                        && p.TryGetProperty("type", out var typeEl)
                        && string.Equals(typeEl.GetString(), "error", StringComparison.OrdinalIgnoreCase))
                    {
                        var msg = ExtractConsoleArgs(p);
                        if (!string.IsNullOrWhiteSpace(msg))
                        {
                            _consoleErrors.Enqueue(msg);
                        }
                    }
                    break;

                case "Log.entryAdded":
                    if (p.ValueKind == JsonValueKind.Object
                        && p.TryGetProperty("entry", out var entry)
                        && entry.TryGetProperty("level", out var lvl)
                        && string.Equals(lvl.GetString(), "error", StringComparison.OrdinalIgnoreCase))
                    {
                        var entryUrl = entry.TryGetProperty("url", out var uEl) ? uEl.GetString() ?? string.Empty : string.Empty;
                        var text = entry.TryGetProperty("text", out var tEl) ? tEl.GetString() ?? string.Empty : string.Empty;
                        if (!entryUrl.EndsWith("/favicon.ico", StringComparison.OrdinalIgnoreCase))
                        {
                            _consoleErrors.Enqueue($"{text} ({entryUrl})");
                        }
                    }
                    break;

                case "Network.requestWillBeSent":
                    if (p.ValueKind == JsonValueKind.Object
                        && p.TryGetProperty("request", out var req)
                        && req.TryGetProperty("url", out var urlEl)
                        && urlEl.ValueKind == JsonValueKind.String)
                    {
                        var url = urlEl.GetString();
                        if (!string.IsNullOrWhiteSpace(url))
                        {
                            _observedRequests.Enqueue(url);
                        }
                    }
                    break;
            }
        }
        catch
        {
            // Ignore malformed CDP frames.
        }
    }

    private static string ExtractConsoleArgs(JsonElement p)
    {
        if (!p.TryGetProperty("args", out var args) || args.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        var parts = new List<string>();
        foreach (var arg in args.EnumerateArray())
        {
            if (arg.TryGetProperty("value", out var v))
            {
                parts.Add(v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : v.GetRawText());
            }
            else if (arg.TryGetProperty("description", out var d))
            {
                parts.Add(d.GetString() ?? string.Empty);
            }
        }

        return string.Join(" ", parts);
    }

    public async ValueTask DisposeAsync()
    {
        _receiveCts.Cancel();
        if (_ws.State == WebSocketState.Open)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
                await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token).ConfigureAwait(false);
            }
            catch
            {
                // Best effort close.
            }
        }

        if (_receiveTask is not null)
        {
            try { await _receiveTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); } catch { /* ignore */ }
        }

        _ws.Dispose();
        _sendLock.Dispose();
        _receiveCts.Dispose();
    }
}

/// <summary>
/// Headless Edge/Chrome CDP verification runner over raw WebSockets (zero Node/Playwright
/// dependencies), plus an embedded <see cref="LocalStaticHttpServer"/> for multi-file bundles.
/// </summary>
public static class HeadlessBrowserVerifier
{
    public static async Task VerifySessionAsync(
        string browserPath,
        Func<CdpSession, Task> runVerificationAsync,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(browserPath) || !File.Exists(browserPath))
        {
            throw new FileNotFoundException("Headless browser executable not found.", browserPath);
        }

        ArgumentNullException.ThrowIfNull(runVerificationAsync);

        var port = AllocateEphemeralPort();
        var userDataDir = Path.Combine(Path.GetTempPath(), "pandabench-cdp-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(userDataDir);

        Process? browserProcess = null;
        CdpSession? session = null;

        using var totalCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        totalCts.CancelAfter(timeout ?? TimeSpan.FromSeconds(45));

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = browserPath,
                WorkingDirectory = Path.GetTempPath(),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            psi.ArgumentList.Add("--headless=new");
            psi.ArgumentList.Add("--disable-gpu");
            psi.ArgumentList.Add("--no-sandbox");
            psi.ArgumentList.Add("--allow-file-access-from-files");
            psi.ArgumentList.Add("--no-first-run");
            psi.ArgumentList.Add("--no-default-browser-check");
            psi.ArgumentList.Add("--disable-background-networking");
            psi.ArgumentList.Add("--disable-extensions");
            psi.ArgumentList.Add("--window-size=1440,900");
            psi.ArgumentList.Add($"--user-data-dir={userDataDir}");
            psi.ArgumentList.Add($"--remote-debugging-port={port}");
            psi.ArgumentList.Add("about:blank");

            browserProcess = Process.Start(psi)
                ?? throw new InvalidOperationException($"Failed to launch headless browser '{browserPath}'.");

            var wsUrl = await WaitForPageWebSocketUrlAsync(port, browserProcess, totalCts.Token).ConfigureAwait(false);
            session = new CdpSession();
            await session.ConnectAsync(wsUrl, totalCts.Token).ConfigureAwait(false);
            await runVerificationAsync(session).ConfigureAwait(false);
        }
        finally
        {
            if (session is not null)
            {
                try { await session.DisposeAsync().ConfigureAwait(false); } catch { /* ignore */ }
            }

            if (browserProcess is not null)
            {
                CodeHybridEvaluator.KillProcessTreeBestEffort(browserProcess);
                try { browserProcess.WaitForExit(2000); } catch { /* ignore */ }
                browserProcess.Dispose();
            }

            CodeHybridEvaluator.DeleteDirectoryBestEffort(userDataDir);
        }
    }

    public static async Task VerifyDirectoryOverHttpAsync(
        string browserPath,
        string rootDirectory,
        Func<CdpSession, string, Task> runVerificationAsync,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        await using var server = new LocalStaticHttpServer(rootDirectory);
        await VerifySessionAsync(
            browserPath,
            session => runVerificationAsync(session, server.BaseUrl),
            timeout,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string> WaitForPageWebSocketUrlAsync(int port, Process browserProcess, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var listUri = $"http://127.0.0.1:{port}/json/list";
        var altUri = $"http://127.0.0.1:{port}/json";

        for (var attempt = 0; attempt < 120; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (browserProcess.HasExited)
            {
                throw new InvalidOperationException($"Headless browser exited prematurely with code {browserProcess.ExitCode}.");
            }

            foreach (var uri in new[] { listUri, altUri })
            {
                try
                {
                    var body = await http.GetStringAsync(uri, ct).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        string? fallbackWs = null;
                        foreach (var item in doc.RootElement.EnumerateArray())
                        {
                            if (!item.TryGetProperty("webSocketDebuggerUrl", out var wsEl) || wsEl.ValueKind != JsonValueKind.String)
                            {
                                continue;
                            }

                            var ws = wsEl.GetString();
                            if (string.IsNullOrWhiteSpace(ws)) continue;
                            fallbackWs ??= ws;

                            if (item.TryGetProperty("type", out var typeEl)
                                && string.Equals(typeEl.GetString(), "page", StringComparison.OrdinalIgnoreCase))
                            {
                                return ws;
                            }
                        }

                        if (!string.IsNullOrWhiteSpace(fallbackWs))
                        {
                            return fallbackWs;
                        }
                    }
                }
                catch
                {
                    // Retry until browser binds CDP port.
                }
            }

            await Task.Delay(100, ct).ConfigureAwait(false);
        }

        throw new TimeoutException($"Timed out waiting for headless browser CDP endpoint on port {port}.");
    }

    private static int AllocateEphemeralPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
