using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PandaBench.Core;

namespace PandaBench.Tests;

internal sealed record RecordedChatRequest(
    string RawJson,
    string Model,
    string UserPrompt,
    string SystemPrompt,
    bool Stream,
    bool HasChatTemplateKwargs,
    bool? EnableThinking,
    string? ReasoningEffort,
    int? ReasoningBudget,
    int ToolsCount,
    int MessagesCount,
    int? LastToolResultCount);

internal sealed record MockChatReply(
    string AssistantContent = "",
    string ReasoningContent = "",
    IReadOnlyList<MockToolCallReply>? ToolCalls = null,
    string FinishReason = "stop",
    int HttpStatus = 200,
    string? ErrorJson = null,
    int PromptTokens = 128,
    int CompletionTokens = 32);

internal sealed record MockToolCallReply(string Id, string Name, string ArgumentsJson);

internal sealed class MockLlamaServer : IAsyncDisposable
{
    private readonly HttpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private readonly ConcurrentQueue<RecordedChatRequest> _chatRequests = new();
    private int _tokenizeCalls;

    public MockLlamaServer()
    {
        Port = AllocateEphemeralPort();
        BaseUrl = $"http://127.0.0.1:{Port}";
        _listener = new HttpListener();
        _listener.Prefixes.Add(BaseUrl + "/");
        _listener.Start();
        _acceptLoop = Task.Run(() => ServeLoopAsync(_cts.Token));
    }

    public int Port { get; }
    public string BaseUrl { get; }

    public string ModelId { get; set; } = "Qwen3-32B-Q8_0";
    public string OwnedBy { get; set; } = "llama.cpp";
    public string ModelFtype { get; set; } = "Q8_0";
    public int ContextSize { get; set; } = 262_144;
    public int ModelTrainContextSize { get; set; } = 262_144;
    public string KvTypeK { get; set; } = "f16";
    public string KvTypeV { get; set; } = "f16";
    public string FlashAttention { get; set; } = "on";
    public string SystemInfo { get; set; } = "CUDA : RTX PRO 6000 | CPU : AVX2";
    public string? ServerReasoningEffort { get; set; }
    public int? ServerReasoningBudget { get; set; }
    public int? DynamicContextErrorPromptCharsThreshold { get; set; }
    public bool RejectChatTemplateKwargs { get; set; }
    public bool RejectReasoningEffort { get; set; }

    public Func<RecordedChatRequest, JsonElement, MockChatReply>? ChatResponder { get; set; }

    public IReadOnlyList<RecordedChatRequest> ChatRequests => _chatRequests.ToArray();
    public int TokenizeCallCount => Volatile.Read(ref _tokenizeCalls);

    public void ClearRecordedRequests()
    {
        while (_chatRequests.TryDequeue(out _)) { }
        Interlocked.Exchange(ref _tokenizeCalls, 0);
    }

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
            var path = ctx.Request.Url?.AbsolutePath ?? "/";
            if (string.Equals(path, "/health", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(ctx.Response, 200, new { status = "ok" }).ConfigureAwait(false);
                return;
            }

            if (string.Equals(path, "/v1/models", StringComparison.OrdinalIgnoreCase)
                || string.Equals(path, "/models", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(ctx.Response, 200, new
                {
                    @object = "list",
                    data = new[]
                    {
                        new
                        {
                            id = ModelId,
                            @object = "model",
                            owned_by = OwnedBy,
                            meta = new
                            {
                                n_ctx = ContextSize,
                                n_ctx_train = ModelTrainContextSize,
                                ftype = ModelFtype
                            }
                        }
                    }
                }).ConfigureAwait(false);
                return;
            }

            if (string.Equals(path, "/props", StringComparison.OrdinalIgnoreCase))
            {
                var props = new Dictionary<string, object>
                {
                    ["build_info"] = "b5420-mock",
                    ["system_info"] = SystemInfo,
                    ["model_alias"] = ModelId,
                    ["model_ftype"] = ModelFtype,
                    ["model_train_ctx"] = ModelTrainContextSize,
                    ["total_slots"] = 1,
                    ["cache_type_k"] = KvTypeK,
                    ["cache_type_v"] = KvTypeV,
                    ["flash_attn"] = FlashAttention == "on",
                    ["default_generation_settings"] = new
                    {
                        n_ctx = ContextSize,
                        n_ctx_train = ModelTrainContextSize,
                        cache_type_k = KvTypeK,
                        cache_type_v = KvTypeV,
                        flash_attn = FlashAttention == "on",
                        temperature = 0.6,
                        top_p = 0.95
                    }
                };
                if (!string.IsNullOrWhiteSpace(ServerReasoningEffort))
                {
                    props["reasoning_effort"] = ServerReasoningEffort;
                }

                if (ServerReasoningBudget is int budgetVal)
                {
                    props["reasoning_budget"] = budgetVal;
                }

                await WriteJsonAsync(ctx.Response, 200, props).ConfigureAwait(false);
                return;
            }

            if (string.Equals(path, "/slots", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(ctx.Response, 200, new[]
                {
                    new { id = 0, n_ctx = ContextSize, is_processing = false }
                }).ConfigureAwait(false);
                return;
            }

            if (string.Equals(path, "/lora-adapters", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(ctx.Response, 200, Array.Empty<object>()).ConfigureAwait(false);
                return;
            }

            if (string.Equals(path, "/tokenize", StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref _tokenizeCalls);
                var body = await ReadBodyAsync(ctx.Request).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                var content = doc.RootElement.TryGetProperty("content", out var cEl) && cEl.ValueKind == JsonValueKind.String
                    ? cEl.GetString() ?? string.Empty
                    : string.Empty;
                var estTokens = Math.Max(1, (int)Math.Ceiling(content.Length / 3.8));
                var dummyTokens = new int[estTokens];
                await WriteJsonAsync(ctx.Response, 200, new { tokens = dummyTokens }).ConfigureAwait(false);
                return;
            }

            if (string.Equals(path, "/v1/chat/completions", StringComparison.OrdinalIgnoreCase))
            {
                var body = await ReadBodyAsync(ctx.Request).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                var recorded = ParseChatRequest(body, root);
                _chatRequests.Enqueue(recorded);

                if (DynamicContextErrorPromptCharsThreshold is int threshold
                    && (recorded.SystemPrompt.Length + recorded.UserPrompt.Length) >= threshold)
                {
                    await WriteRawJsonAsync(
                        ctx.Response,
                        400,
                        "{\"error\":{\"code\":400,\"message\":\"the request exceeds the available context size\",\"type\":\"exceed_context_size_error\"}}")
                        .ConfigureAwait(false);
                    return;
                }

                if (RejectChatTemplateKwargs && recorded.HasChatTemplateKwargs)
                {
                    await WriteRawJsonAsync(
                        ctx.Response,
                        400,
                        "{\"error\":{\"code\":400,\"message\":\"unsupported field: chat_template_kwargs\",\"type\":\"invalid_request_error\"}}")
                        .ConfigureAwait(false);
                    return;
                }

                if (RejectReasoningEffort && !string.IsNullOrWhiteSpace(recorded.ReasoningEffort))
                {
                    await WriteRawJsonAsync(
                        ctx.Response,
                        400,
                        "{\"error\":{\"code\":400,\"message\":\"unsupported field: reasoning_effort\",\"type\":\"invalid_request_error\"}}")
                        .ConfigureAwait(false);
                    return;
                }

                var reply = ChatResponder is not null
                    ? ChatResponder(recorded, root)
                    : DefaultRulerAwareReply(recorded);

                if (reply.HttpStatus != 200)
                {
                    await WriteRawJsonAsync(
                        ctx.Response,
                        reply.HttpStatus,
                        reply.ErrorJson ?? "{\"error\":{\"code\":400,\"message\":\"mock error\"}}").ConfigureAwait(false);
                    return;
                }

                if (recorded.Stream)
                {
                    await WriteSseReplyAsync(ctx.Response, reply).ConfigureAwait(false);
                }
                else
                {
                    await WriteChatJsonReplyAsync(ctx.Response, reply).ConfigureAwait(false);
                }

                return;
            }

            ctx.Response.StatusCode = 404;
            ctx.Response.Close();
        }
        catch (Exception ex)
        {
            try
            {
                await WriteRawJsonAsync(ctx.Response, 500, JsonSerializer.Serialize(new { error = ex.Message })).ConfigureAwait(false);
            }
            catch
            {
                // Ignore closed response stream.
            }
        }
    }

    private static MockChatReply DefaultRulerAwareReply(RecordedChatRequest req)
    {
        var reasoning = req.ReasoningEffort switch
        {
            "off" => string.Empty,
            "minimal" => "Quick minimal check.",
            "low" => new string('a', 160),
            "medium" => new string('b', 400),
            "high" => new string('c', 800),
            "xhigh" => new string('d', 1200),
            _ => string.Empty
        };

        var answer = SolveRulerPromptOrFallback(req.UserPrompt);
        return new MockChatReply(
            AssistantContent: answer,
            ReasoningContent: reasoning,
            PromptTokens: Math.Max(64, (req.SystemPrompt.Length + req.UserPrompt.Length) / 4),
            CompletionTokens: Math.Max(16, (reasoning.Length + answer.Length) / 4));
    }

    public static string SolveRulerPromptOrFallback(string userPrompt)
    {
        if (userPrompt.Contains("--- BEGIN TECHNICAL ARCHIVE ---", StringComparison.Ordinal))
        {
            // 1. MK-NIAH
            var mkHeader = Regex.Match(userPrompt, @"target keys[^:]*:\s*([^\r\n.]+)", RegexOptions.IgnoreCase);
            if (mkHeader.Success && userPrompt.Contains("[AUDIT-RECORD", StringComparison.Ordinal))
            {
                var targetKeys = mkHeader.Groups[1].Value
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var dict = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var key in targetKeys)
                {
                    var m = Regex.Match(
                        userPrompt,
                        $@"Key identifier `{Regex.Escape(key)}` resolves strictly to verification token `([^`]+)`",
                        RegexOptions.CultureInvariant);
                    if (m.Success)
                    {
                        dict[key] = m.Groups[1].Value;
                    }

                    foreach (Match am in Regex.Matches(
                        userPrompt,
                        $@"\[AUDIT-AMENDMENT[^\]]*\] Key `{Regex.Escape(key)}` supersedes prior token with status=COMMITTED verification token `([^`]+)`",
                        RegexOptions.CultureInvariant))
                    {
                        dict[key] = am.Groups[1].Value;
                    }
                }

                if (dict.Count > 0)
                {
                    return JsonSerializer.Serialize(dict);
                }
            }

            // 2. MV-HOP
            var mvRoot = Regex.Match(userPrompt, @"root register `([^`]+)`", RegexOptions.IgnoreCase);
            if (mvRoot.Success && userPrompt.Contains("[BINDING-LOG]", StringComparison.Ordinal))
            {
                var bindings = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (Match m in Regex.Matches(
                    userPrompt,
                    @"\[BINDING-LOG\][^\r\n]*?`(?<lhs>[^`]+)`[^\r\n]*?`(?<rhs>[^`]+)`[^\r\n]*",
                    RegexOptions.CultureInvariant))
                {
                    if (m.Value.Contains("status=REVERTED", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    bindings[m.Groups["lhs"].Value] = m.Groups["rhs"].Value;
                }

                var curr = mvRoot.Groups[1].Value;
                var hops = new List<string>();
                for (var step = 0; step < 12 && bindings.TryGetValue(curr, out var next); step++)
                {
                    hops.Add(next);
                    curr = next;
                }

                return JsonSerializer.Serialize(new
                {
                    root = mvRoot.Groups[1].Value,
                    hops,
                    terminal = curr
                });
            }

            // 3. FREQ-AGG
            if (userPrompt.Contains("[TELEMETRY-FRAME]", StringComparison.Ordinal))
            {
                var archiveStart = userPrompt.IndexOf("--- BEGIN TECHNICAL ARCHIVE ---", StringComparison.Ordinal);
                var archiveSlice = archiveStart >= 0 ? userPrompt[archiveStart..] : userPrompt;
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (Match m in Regex.Matches(archiveSlice, @"\[TELEMETRY-FRAME\][^\r\n]*`(TLM-SIGMA-\d{2})`", RegexOptions.CultureInvariant))
                {
                    var code = m.Groups[1].Value;
                    counts[code] = counts.GetValueOrDefault(code) + 1;
                }

                foreach (Match m in Regex.Matches(archiveSlice, @"\[TELEMETRY-RETRACT\][^\r\n]*`(TLM-SIGMA-\d{2})`", RegexOptions.CultureInvariant))
                {
                    var code = m.Groups[1].Value;
                    counts[code] = counts.GetValueOrDefault(code) - 1;
                }

                var top3 = counts
                    .OrderByDescending(kv => kv.Value)
                    .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                    .Take(3)
                    .Select(kv => kv.Key)
                    .ToList();

                return JsonSerializer.Serialize(new { top3, counts });
            }

            // 4. QA-SYNTH
            if (userPrompt.Contains("Question:", StringComparison.Ordinal))
            {
                if (userPrompt.Contains("RFC-MEMO-401", StringComparison.Ordinal))
                    return "{\"answer\": 950, \"docIdsUsed\": [\"RFC-MEMO-401\",\"SPEC-RATE-402\",\"SCHED-AUDIT-403\",\"TUNING-NOTE-404\",\"BOOST-ADDENDUM-405\",\"CONSENSUS-NOTE-406\",\"TELEMETRY-DIRECTIVE-407\"]}";
                if (userPrompt.Contains("RFC-MEMO-511", StringComparison.Ordinal))
                    return "{\"answer\": 500, \"docIdsUsed\": [\"RFC-MEMO-511\",\"SPEC-RATE-512\",\"SCHED-AUDIT-513\",\"TUNING-NOTE-514\",\"BOOST-ADDENDUM-515\",\"CONSENSUS-NOTE-516\",\"TELEMETRY-DIRECTIVE-517\"]}";
                if (userPrompt.Contains("RFC-MEMO-621", StringComparison.Ordinal))
                    return "{\"answer\": 1170, \"docIdsUsed\": [\"RFC-MEMO-621\",\"SPEC-RATE-622\",\"SCHED-AUDIT-623\",\"TUNING-NOTE-624\",\"BOOST-ADDENDUM-625\",\"CONSENSUS-NOTE-626\",\"TELEMETRY-DIRECTIVE-627\"]}";
                if (userPrompt.Contains("RFC-MEMO-731", StringComparison.Ordinal))
                    return "{\"answer\": 2900, \"docIdsUsed\": [\"RFC-MEMO-731\",\"SPEC-RATE-732\",\"SCHED-AUDIT-733\",\"TUNING-NOTE-734\",\"BOOST-ADDENDUM-735\",\"CONSENSUS-NOTE-736\",\"TELEMETRY-DIRECTIVE-737\"]}";
                if (userPrompt.Contains("RFC-MEMO-841", StringComparison.Ordinal))
                    return "{\"answer\": 2500, \"docIdsUsed\": [\"RFC-MEMO-841\",\"SPEC-RATE-842\",\"SCHED-AUDIT-843\",\"TUNING-NOTE-844\",\"BOOST-ADDENDUM-845\",\"CONSENSUS-NOTE-846\",\"TELEMETRY-DIRECTIVE-847\"]}";
                if (userPrompt.Contains("RFC-MEMO-951", StringComparison.Ordinal))
                    return "{\"answer\": 630, \"docIdsUsed\": [\"RFC-MEMO-951\",\"SPEC-RATE-952\",\"SCHED-AUDIT-953\",\"TUNING-NOTE-954\",\"BOOST-ADDENDUM-955\",\"CONSENSUS-NOTE-956\",\"TELEMETRY-DIRECTIVE-957\"]}";
                if (userPrompt.Contains("RFC-MEMO-961", StringComparison.Ordinal))
                    return "{\"answer\": 420, \"docIdsUsed\": [\"RFC-MEMO-961\",\"SPEC-RATE-962\",\"SCHED-AUDIT-963\",\"TUNING-NOTE-964\",\"BOOST-ADDENDUM-965\",\"CONSENSUS-NOTE-966\",\"TELEMETRY-DIRECTIVE-967\"]}";
                if (userPrompt.Contains("RFC-MEMO-971", StringComparison.Ordinal))
                    return "{\"answer\": 490, \"docIdsUsed\": [\"RFC-MEMO-971\",\"SPEC-RATE-972\",\"SCHED-AUDIT-973\",\"TUNING-NOTE-974\",\"BOOST-ADDENDUM-975\",\"CONSENSUS-NOTE-976\",\"TELEMETRY-DIRECTIVE-977\"]}";
            }
        }

        return "{\"ok\":true}";
    }

    private static RecordedChatRequest ParseChatRequest(string rawJson, JsonElement root)
    {
        var model = root.TryGetProperty("model", out var mEl) && mEl.ValueKind == JsonValueKind.String ? mEl.GetString() ?? "" : "";
        var stream = root.TryGetProperty("stream", out var stEl) && stEl.ValueKind == JsonValueKind.True;
        var hasKwargs = root.TryGetProperty("chat_template_kwargs", out var kwEl) && kwEl.ValueKind == JsonValueKind.Object;
        bool? enableThinking = null;
        if (hasKwargs && kwEl.TryGetProperty("enable_thinking", out var etEl) && etEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            enableThinking = etEl.GetBoolean();
        }

        var effort = root.TryGetProperty("reasoning_effort", out var reEl) && reEl.ValueKind == JsonValueKind.String
            ? reEl.GetString()
            : null;
        int? budget = root.TryGetProperty("reasoning_budget", out var rbEl) && rbEl.TryGetInt32(out var bVal) ? bVal : null;
        var toolsCount = root.TryGetProperty("tools", out var toolsEl) && toolsEl.ValueKind == JsonValueKind.Array ? toolsEl.GetArrayLength() : 0;

        var sysPrompt = "";
        var userPrompt = "";
        var msgCount = 0;
        var toolMsgs = 0;

        if (root.TryGetProperty("messages", out var msgsEl) && msgsEl.ValueKind == JsonValueKind.Array)
        {
            msgCount = msgsEl.GetArrayLength();
            foreach (var msg in msgsEl.EnumerateArray())
            {
                var role = msg.TryGetProperty("role", out var rEl) ? rEl.GetString() ?? "" : "";
                var content = msg.TryGetProperty("content", out var cEl) && cEl.ValueKind == JsonValueKind.String ? cEl.GetString() ?? "" : "";
                if (role == "system") sysPrompt = content;
                else if (role == "user") userPrompt = content;
                else if (role == "tool") toolMsgs++;
            }
        }

        return new RecordedChatRequest(
            RawJson: rawJson,
            Model: model,
            UserPrompt: userPrompt,
            SystemPrompt: sysPrompt,
            Stream: stream,
            HasChatTemplateKwargs: hasKwargs,
            EnableThinking: enableThinking,
            ReasoningEffort: effort,
            ReasoningBudget: budget,
            ToolsCount: toolsCount,
            MessagesCount: msgCount,
            LastToolResultCount: toolMsgs);
    }

    private async Task WriteSseReplyAsync(HttpListenerResponse response, MockChatReply reply)
    {
        response.StatusCode = 200;
        response.ContentType = "text/event-stream; charset=utf-8";

        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(reply.ReasoningContent))
        {
            var chunk = new
            {
                id = "chatcmpl-mock",
                @object = "chat.completion.chunk",
                choices = new[]
                {
                    new
                    {
                        index = 0,
                        delta = new { role = "assistant", reasoning_content = reply.ReasoningContent },
                        finish_reason = (string?)null
                    }
                }
            };
            sb.Append("data: ").AppendLine(JsonSerializer.Serialize(chunk)).AppendLine();
        }

        if (reply.ToolCalls is { Count: > 0 })
        {
            var tcDeltas = reply.ToolCalls.Select((tc, idx) => new
            {
                index = idx,
                id = tc.Id,
                type = "function",
                function = new { name = tc.Name, arguments = tc.ArgumentsJson }
            }).ToList();

            var chunk = new
            {
                id = "chatcmpl-mock",
                @object = "chat.completion.chunk",
                choices = new[]
                {
                    new
                    {
                        index = 0,
                        delta = new
                        {
                            role = "assistant",
                            content = string.IsNullOrEmpty(reply.AssistantContent) ? (string?)null : reply.AssistantContent,
                            tool_calls = tcDeltas
                        },
                        finish_reason = (string?)null
                    }
                }
            };
            sb.Append("data: ").AppendLine(JsonSerializer.Serialize(chunk)).AppendLine();
        }
        else if (!string.IsNullOrEmpty(reply.AssistantContent))
        {
            var chunk = new
            {
                id = "chatcmpl-mock",
                @object = "chat.completion.chunk",
                choices = new[]
                {
                    new
                    {
                        index = 0,
                        delta = new { role = "assistant", content = reply.AssistantContent },
                        finish_reason = (string?)null
                    }
                }
            };
            sb.Append("data: ").AppendLine(JsonSerializer.Serialize(chunk)).AppendLine();
        }

        var finalChunk = new
        {
            id = "chatcmpl-mock",
            @object = "chat.completion.chunk",
            choices = new[]
            {
                new
                {
                    index = 0,
                    delta = new { },
                    finish_reason = reply.ToolCalls is { Count: > 0 } ? "tool_calls" : reply.FinishReason
                }
            },
            usage = new
            {
                prompt_tokens = reply.PromptTokens,
                completion_tokens = reply.CompletionTokens
            },
            timings = new
            {
                prompt_n = reply.PromptTokens,
                prompt_per_second = 500.0,
                predicted_n = reply.CompletionTokens,
                predicted_per_second = 45.0
            }
        };
        sb.Append("data: ").AppendLine(JsonSerializer.Serialize(finalChunk)).AppendLine();
        sb.AppendLine("data: [DONE]").AppendLine();

        var bytes = Encoding.UTF8.GetBytes(sb.ToString());
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        response.Close();
    }

    private static async Task WriteChatJsonReplyAsync(HttpListenerResponse response, MockChatReply reply)
    {
        object messageObj = reply.ToolCalls is { Count: > 0 }
            ? new
            {
                role = "assistant",
                content = string.IsNullOrEmpty(reply.AssistantContent) ? null : reply.AssistantContent,
                reasoning_content = string.IsNullOrEmpty(reply.ReasoningContent) ? null : reply.ReasoningContent,
                tool_calls = reply.ToolCalls.Select((tc, idx) => new
                {
                    index = idx,
                    id = tc.Id,
                    type = "function",
                    function = new { name = tc.Name, arguments = tc.ArgumentsJson }
                }).ToList()
            }
            : new
            {
                role = "assistant",
                content = reply.AssistantContent,
                reasoning_content = string.IsNullOrEmpty(reply.ReasoningContent) ? null : reply.ReasoningContent
            };

        var payload = new
        {
            id = "chatcmpl-mock",
            @object = "chat.completion",
            choices = new[]
            {
                new
                {
                    index = 0,
                    message = messageObj,
                    finish_reason = reply.ToolCalls is { Count: > 0 } ? "tool_calls" : reply.FinishReason
                }
            },
            usage = new
            {
                prompt_tokens = reply.PromptTokens,
                completion_tokens = reply.CompletionTokens
            },
            timings = new
            {
                prompt_n = reply.PromptTokens,
                prompt_per_second = 500.0,
                predicted_n = reply.CompletionTokens,
                predicted_per_second = 45.0
            }
        };

        await WriteJsonAsync(response, 200, payload).ConfigureAwait(false);
    }

    private static async Task<string> ReadBodyAsync(HttpListenerRequest request)
    {
        using var reader = new StreamReader(request.InputStream, request.ContentEncoding ?? Encoding.UTF8);
        return await reader.ReadToEndAsync().ConfigureAwait(false);
    }

    private static Task WriteJsonAsync(HttpListenerResponse response, int statusCode, object obj)
        => WriteRawJsonAsync(response, statusCode, JsonSerializer.Serialize(obj));

    private static async Task WriteRawJsonAsync(HttpListenerResponse response, int statusCode, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        response.StatusCode = statusCode;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        response.Close();
    }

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
}

internal sealed record MockAutoTunerModelDef(
    string Id,
    string Quant,
    double ParamsB,
    int DefaultContextWindow,
    int NCtxTrain,
    bool Reasoning = true);

internal sealed record RecordedSwitchCall(
    string ModelId,
    string? RuntimeId,
    Dictionary<string, JsonElement> Settings,
    bool ForceRestart);

internal sealed record RecordedResetCall(
    string ModelId,
    string? RuntimeId,
    string? ProfileSlot,
    string? ActiveRuntimeAtReset);

internal sealed record RecordedPatchCall(
    string ModelId,
    string? RuntimeId,
    string? ProfileSlot,
    Dictionary<string, JsonElement> Values);

internal sealed class MockScopeSettingsState
{
    public string ProfileSlot { get; set; } = "auto";
    public int CtxSize { get; set; }
    public string CacheK { get; set; } = "q8_0";
    public string CacheV { get; set; } = "q8_0";
    public string Reasoning { get; set; } = "auto";
    public int ThinkBudget { get; set; } = -1;
}

internal sealed class MockAutoTunerServer : IAsyncDisposable
{
    private readonly HttpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private readonly MockLlamaServer _llama;
    private readonly ConcurrentQueue<RecordedSwitchCall> _switchCalls = new();
    private readonly ConcurrentQueue<string> _resetModelIds = new();
    private readonly ConcurrentQueue<RecordedResetCall> _resetCalls = new();
    private readonly ConcurrentQueue<RecordedPatchCall> _patchCalls = new();
    private readonly ConcurrentDictionary<string, MockScopeSettingsState> _scopeStates = new(StringComparer.OrdinalIgnoreCase);
    private int _stopCalls;

    private string _activeModelId;
    private string _activeRuntimeId = "llama-vulkan";
    private bool _isActive = true;
    private string _kvK = "f16";
    private string _kvV = "f16";
    private int _activeCtxSize = 262_144;
    private string? _reasoningEffort;
    private string? _managedBy = "api";

    public bool RejectSettingsWhileActive { get; init; }
    public bool RequireValuesSchemaForThinking { get; init; }
    public bool ForkCustomSlotOnSwitch { get; init; }
    public string? InitialValuesReasoning { get; set; }
    public string Version { get; set; } = "5.8.0";
    public string KvUnified { get; set; } = "auto";
    public bool KvUnifiedEffective { get; set; }
    public int? EffectiveCtxPerSlot { get; set; }
    public bool ParallelClamped { get; set; }
    public int ParallelCount { get; set; } = 1;

    public void SetManualServerState(string modelId, string runtimeId, int ctxSize)
    {
        _activeModelId = modelId;
        _activeRuntimeId = runtimeId;
        _activeCtxSize = ctxSize;
        _isActive = true;
        _managedBy = "manual";
    }

    public void ConfigureScopeState(
        string modelId,
        string runtimeId,
        string profileSlot,
        int ctxSize,
        string cacheK = "q8_0",
        string cacheV = "q8_0",
        string reasoning = "auto",
        int thinkBudget = -1)
    {
        _scopeStates[ScopeKey(modelId, runtimeId)] = new MockScopeSettingsState
        {
            ProfileSlot = profileSlot,
            CtxSize = ctxSize,
            CacheK = cacheK,
            CacheV = cacheV,
            Reasoning = reasoning,
            ThinkBudget = thinkBudget
        };
    }

    public MockScopeSettingsState? TryGetScopeState(string modelId, string runtimeId)
        => _scopeStates.TryGetValue(ScopeKey(modelId, runtimeId), out var s) ? s : null;

    private static string ScopeKey(string modelId, string? runtimeId)
        => $"{modelId.Trim()}|{runtimeId?.Trim() ?? string.Empty}";

    public MockAutoTunerServer(MockLlamaServer llama, IReadOnlyList<MockAutoTunerModelDef> models)
    {
        _llama = llama;
        Models = models.ToList();
        _activeModelId = Models[0].Id;

        Port = AllocateEphemeralPort();
        BaseUrl = $"http://127.0.0.1:{Port}";
        _listener = new HttpListener();
        _listener.Prefixes.Add(BaseUrl + "/");
        _listener.Start();
        _acceptLoop = Task.Run(() => ServeLoopAsync(_cts.Token));
    }

    public int Port { get; }
    public string BaseUrl { get; }
    public IReadOnlyList<MockAutoTunerModelDef> Models { get; }

    public IReadOnlyList<RecordedSwitchCall> SwitchCalls => _switchCalls.ToArray();
    public IReadOnlyList<string> ResetModelIds => _resetModelIds.ToArray();
    public IReadOnlyList<RecordedResetCall> ResetCalls => _resetCalls.ToArray();
    public IReadOnlyList<RecordedPatchCall> PatchCalls => _patchCalls.ToArray();
    public int StopCalls => Volatile.Read(ref _stopCalls);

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
            var path = ctx.Request.Url?.AbsolutePath ?? "/";

            if (string.Equals(path, "/health", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(ctx.Response, 200, new
                {
                    status = "ok",
                    service = "autotuner",
                    version = Version
                }).ConfigureAwait(false);
                return;
            }

            if (string.Equals(path, "/api/v1/models", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(ctx.Response, 200, new
                {
                    models = Models.Select(m => new
                    {
                        id = m.Id,
                        name = m.Id,
                        path = $"C:\\models\\{m.Id}.gguf",
                        context_window = m.DefaultContextWindow,
                        max_tokens = 8192,
                        reasoning = m.Reasoning,
                        runnable = true,
                        default_runtime_id = "llama-vulkan",
                        quant = m.Quant,
                        params_b = m.ParamsB,
                        available_loras = Array.Empty<string>(),
                        lora_count = 0
                    }).ToList()
                }).ConfigureAwait(false);
                return;
            }

            if (string.Equals(path, "/api/v1/runtimes", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(ctx.Response, 200, new
                {
                    runtimes = new[]
                    {
                        new
                        {
                            id = "llama-vulkan",
                            label = "llama.cpp Vulkan b5420",
                            server_binary = "llama-server.exe",
                            backend = "vulkan",
                            build = "b5420",
                            build_info = "b5420-vulkan",
                            is_default = true,
                            available = true
                        },
                        new
                        {
                            id = "llama-hip",
                            label = "llama.cpp HIP b5420",
                            server_binary = "llama-server.exe",
                            backend = "hip",
                            build = "b5420",
                            build_info = "b5420-hip",
                            is_default = false,
                            available = true
                        }
                    }
                }).ConfigureAwait(false);
                return;
            }

            if (string.Equals(path, "/api/v1/status", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(ctx.Response, 200, BuildStatusObject()).ConfigureAwait(false);
                return;
            }

            if (path.StartsWith("/api/v1/models/", StringComparison.OrdinalIgnoreCase)
                && path.EndsWith("/settings", StringComparison.OrdinalIgnoreCase)
                && string.Equals(ctx.Request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase))
            {
                var requestedRuntime = ctx.Request.QueryString["runtime_id"];
                if (RejectSettingsWhileActive
                    && _isActive
                    && !string.IsNullOrWhiteSpace(requestedRuntime)
                    && !string.Equals(requestedRuntime, _activeRuntimeId, StringComparison.OrdinalIgnoreCase))
                {
                    await WriteJsonAsync(ctx.Response, 409, new
                    {
                        error = new { code = "insufficient_memory", message = "fixed model/runtime reservations leave insufficient RAM or VRAM while active" }
                    }).ConfigureAwait(false);
                    return;
                }

                var segment = path["/api/v1/models/".Length..^"/settings".Length];
                var modelId = Uri.UnescapeDataString(segment);
                var def = Models.FirstOrDefault(m => string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase)) ?? Models[0];
                var effRuntime = string.IsNullOrWhiteSpace(requestedRuntime) ? _activeRuntimeId : requestedRuntime;
                if (_scopeStates.TryGetValue(ScopeKey(def.Id, effRuntime), out var scoped))
                {
                    await WriteJsonAsync(ctx.Response, 200, new
                    {
                        model_id = def.Id,
                        model_name = def.Id,
                        runtime_id = effRuntime,
                        profile_slot = scoped.ProfileSlot,
                        values = new
                        {
                            ctx = scoped.CtxSize,
                            cache_k = scoped.CacheK,
                            cache_v = scoped.CacheV,
                            reasoning = scoped.Reasoning,
                            think_budget = scoped.ThinkBudget
                        },
                        launch_options = new { ctx_size = scoped.CtxSize },
                        capabilities = new { n_ctx_train = def.NCtxTrain }
                    }).ConfigureAwait(false);
                    return;
                }

                var effectiveValues = InitialValuesReasoning is null
                    ? (object)new { ctx_size = def.DefaultContextWindow }
                    : new { ctx_size = def.DefaultContextWindow, reasoning = InitialValuesReasoning };
                await WriteJsonAsync(ctx.Response, 200, new
                {
                    model_id = def.Id,
                    model_name = def.Id,
                    runtime_id = effRuntime,
                    values = effectiveValues,
                    launch_options = new { ctx_size = def.DefaultContextWindow },
                    capabilities = new { n_ctx_train = def.NCtxTrain }
                }).ConfigureAwait(false);
                return;
            }

            if (path.StartsWith("/api/v1/models/", StringComparison.OrdinalIgnoreCase)
                && path.EndsWith("/settings", StringComparison.OrdinalIgnoreCase)
                && string.Equals(ctx.Request.HttpMethod, "PATCH", StringComparison.OrdinalIgnoreCase))
            {
                var segment = path["/api/v1/models/".Length..^"/settings".Length];
                var modelId = Uri.UnescapeDataString(segment);
                var body = await ReadBodyAsync(ctx.Request).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                var runtimeId = root.TryGetProperty("runtime_id", out var rtEl) && rtEl.ValueKind == JsonValueKind.String
                    ? rtEl.GetString()
                    : _activeRuntimeId;
                var profileSlot = root.TryGetProperty("profile_slot", out var psEl) && psEl.ValueKind == JsonValueKind.String
                    ? psEl.GetString()
                    : null;

                var valuesDict = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                if (root.TryGetProperty("values", out var valsEl) && valsEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in valsEl.EnumerateObject())
                    {
                        if (string.Equals(p.Name, "thinking", StringComparison.OrdinalIgnoreCase))
                        {
                            await WriteJsonAsync(ctx.Response, 400, new
                            {
                                error = new
                                {
                                    code = "invalid_request",
                                    message = "Unknown setting key(s): thinking.",
                                    type = "autotuner_control_error"
                                }
                            }).ConfigureAwait(false);
                            return;
                        }
                        valuesDict[p.Name] = p.Value.Clone();
                    }
                    if (root.TryGetProperty("thinking", out var topThinkEl)
                        && (topThinkEl.ValueKind is JsonValueKind.True or JsonValueKind.False))
                    {
                        valuesDict["thinking"] = topThinkEl.Clone();
                    }
                }
                else
                {
                    foreach (var p in root.EnumerateObject())
                    {
                        if (p.Name is not ("runtime_id" or "profile_slot" or "restart" or "timeout_s"))
                        {
                            valuesDict[p.Name] = p.Value.Clone();
                        }
                    }
                }

                _patchCalls.Enqueue(new RecordedPatchCall(modelId, runtimeId, profileSlot, valuesDict));

                var effRt = string.IsNullOrWhiteSpace(runtimeId) ? _activeRuntimeId : runtimeId;
                var state = _scopeStates.GetOrAdd(ScopeKey(modelId, effRt), _ =>
                {
                    var def = Models.FirstOrDefault(m => string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase)) ?? Models[0];
                    return new MockScopeSettingsState { CtxSize = def.DefaultContextWindow };
                });
                if (!string.IsNullOrWhiteSpace(profileSlot)) state.ProfileSlot = profileSlot!;
                if (valuesDict.TryGetValue("ctx", out var ctxEl) && ctxEl.TryGetInt32(out var ctxV)) state.CtxSize = ctxV;
                if (valuesDict.TryGetValue("ctx_size", out var ctxSizeEl) && ctxSizeEl.TryGetInt32(out var ctxSizeV)) state.CtxSize = ctxSizeV;
                if (valuesDict.TryGetValue("cache_k", out var ckEl) && ckEl.ValueKind == JsonValueKind.String) state.CacheK = ckEl.GetString() ?? state.CacheK;
                if (valuesDict.TryGetValue("cache_v", out var cvEl) && cvEl.ValueKind == JsonValueKind.String) state.CacheV = cvEl.GetString() ?? state.CacheV;
                if (valuesDict.TryGetValue("reasoning", out var rEl) && rEl.ValueKind == JsonValueKind.String) state.Reasoning = rEl.GetString() ?? state.Reasoning;
                if (valuesDict.TryGetValue("think_budget", out var tbEl) && tbEl.TryGetInt32(out var tbV)) state.ThinkBudget = tbV;

                await WriteJsonAsync(ctx.Response, 200, new
                {
                    model_id = modelId,
                    runtime_id = effRt,
                    profile_slot = state.ProfileSlot,
                    values = new
                    {
                        ctx = state.CtxSize,
                        cache_k = state.CacheK,
                        cache_v = state.CacheV,
                        reasoning = state.Reasoning,
                        think_budget = state.ThinkBudget
                    }
                }).ConfigureAwait(false);
                return;
            }

            if (path.StartsWith("/api/v1/models/", StringComparison.OrdinalIgnoreCase)
                && path.EndsWith("/settings/reset", StringComparison.OrdinalIgnoreCase)
                && string.Equals(ctx.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
            {
                var segment = path["/api/v1/models/".Length..^"/settings/reset".Length];
                var modelId = Uri.UnescapeDataString(segment);
                var body = await ReadBodyAsync(ctx.Request).ConfigureAwait(false);
                string? runtimeId = null;
                string? profileSlot = null;
                if (!string.IsNullOrWhiteSpace(body))
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("runtime_id", out var rEl) && rEl.ValueKind == JsonValueKind.String)
                        runtimeId = rEl.GetString();
                    if (doc.RootElement.TryGetProperty("profile_slot", out var pEl) && pEl.ValueKind == JsonValueKind.String)
                        profileSlot = pEl.GetString();
                }

                _resetModelIds.Enqueue(modelId);
                _resetCalls.Enqueue(new RecordedResetCall(modelId, runtimeId, profileSlot, _activeRuntimeId));

                var effRt = string.IsNullOrWhiteSpace(runtimeId) ? _activeRuntimeId : runtimeId;
                if (_scopeStates.TryGetValue(ScopeKey(modelId, effRt), out var state)
                    && (string.IsNullOrWhiteSpace(profileSlot) || !profileSlot.StartsWith("custom", StringComparison.OrdinalIgnoreCase)))
                {
                    var def = Models.FirstOrDefault(m => string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase)) ?? Models[0];
                    if (string.IsNullOrWhiteSpace(profileSlot))
                    {
                        state.ProfileSlot = "auto";
                        state.CtxSize = def.DefaultContextWindow;
                        state.Reasoning = "auto";
                        state.ThinkBudget = -1;
                    }
                }

                await WriteJsonAsync(ctx.Response, 200, new { model_id = modelId, restarted = false }).ConfigureAwait(false);
                return;
            }

            if (string.Equals(path, "/api/v1/switch", StringComparison.OrdinalIgnoreCase)
                && string.Equals(ctx.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
            {
                var body = await ReadBodyAsync(ctx.Request).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;

                var modelId = root.GetProperty("model_id").GetString()!;
                var runtimeId = root.TryGetProperty("runtime_id", out var rtEl) && rtEl.ValueKind == JsonValueKind.String
                    ? rtEl.GetString()
                    : "llama-vulkan";
                var forceRestart = root.TryGetProperty("force_restart", out var frEl) && frEl.ValueKind == JsonValueKind.True;

                var settingsDict = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                if (root.TryGetProperty("settings", out var sEl) && sEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in sEl.EnumerateObject())
                    {
                        settingsDict[p.Name] = p.Value.Clone();
                    }
                }

                if (RequireValuesSchemaForThinking
                    && (settingsDict.ContainsKey("thinking") || settingsDict.ContainsKey("reasoning_effort")))
                {
                    await WriteJsonAsync(ctx.Response, 422, new
                    {
                        error = new { code = "invalid_settings", message = "Use values schema keys ('reasoning', 'think_budget')." }
                    }).ConfigureAwait(false);
                    return;
                }

                _switchCalls.Enqueue(new RecordedSwitchCall(modelId, runtimeId, settingsDict, forceRestart));

                var def = Models.FirstOrDefault(m => string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase)) ?? Models[0];
                _activeModelId = def.Id;
                _activeRuntimeId = string.IsNullOrWhiteSpace(runtimeId) ? "llama-vulkan" : runtimeId;
                _isActive = true;
                _managedBy = "api";
                _activeCtxSize = settingsDict.TryGetValue("ctx_size", out var cEl) && cEl.TryGetInt32(out var patchedCtx)
                    ? patchedCtx
                    : (settingsDict.TryGetValue("ctx", out var c2El) && c2El.TryGetInt32(out var patchedCtx2) ? patchedCtx2 : def.DefaultContextWindow);
                _kvK = settingsDict.TryGetValue("kv_type_k", out var kkEl) && kkEl.ValueKind == JsonValueKind.String
                    ? kkEl.GetString() ?? "f16"
                    : (settingsDict.TryGetValue("cache_k", out var ckEl) && ckEl.ValueKind == JsonValueKind.String ? ckEl.GetString() ?? "f16" : "f16");
                _kvV = settingsDict.TryGetValue("kv_type_v", out var kvEl) && kvEl.ValueKind == JsonValueKind.String
                    ? kvEl.GetString() ?? _kvK
                    : (settingsDict.TryGetValue("cache_v", out var cvEl) && cvEl.ValueKind == JsonValueKind.String ? cvEl.GetString() ?? _kvK : _kvK);
                _reasoningEffort = settingsDict.TryGetValue("reasoning_effort", out var reEl) && reEl.ValueKind == JsonValueKind.String
                    ? reEl.GetString()
                    : (settingsDict.TryGetValue("reasoning", out var r2El) && r2El.ValueKind == JsonValueKind.String ? r2El.GetString() : null);

                if (InitialValuesReasoning is not null && !string.IsNullOrWhiteSpace(_reasoningEffort))
                {
                    InitialValuesReasoning = _reasoningEffort;
                }

                if (_scopeStates.TryGetValue(ScopeKey(def.Id, _activeRuntimeId), out var scopedState))
                {
                    if (settingsDict.Count > 0)
                    {
                        if (ForkCustomSlotOnSwitch && scopedState.ProfileSlot.StartsWith("custom", StringComparison.OrdinalIgnoreCase))
                        {
                            scopedState.ProfileSlot = "custom2";
                        }

                        if (settingsDict.ContainsKey("ctx_size") || settingsDict.ContainsKey("ctx"))
                        {
                            scopedState.CtxSize = _activeCtxSize;
                        }

                        if (!string.IsNullOrWhiteSpace(_reasoningEffort))
                        {
                            scopedState.Reasoning = _reasoningEffort;
                        }
                    }

                    _activeCtxSize = scopedState.CtxSize;
                }

                _llama.ModelId = def.Id;
                _llama.ModelFtype = def.Quant;
                _llama.ContextSize = _activeCtxSize;
                _llama.ModelTrainContextSize = def.NCtxTrain;
                _llama.KvTypeK = _kvK;
                _llama.KvTypeV = _kvV;
                _llama.ServerReasoningEffort = _reasoningEffort;

                await WriteJsonAsync(ctx.Response, 200, BuildStatusObject()).ConfigureAwait(false);
                return;
            }

            if (string.Equals(path, "/api/v1/lora-adapters", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(ctx.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteJsonAsync(ctx.Response, 200, new { status = "ready", active_model = _activeModelId, lora_adapters = Array.Empty<object>(), available_loras = Array.Empty<object>() }).ConfigureAwait(false);
                    return;
                }

                await WriteJsonAsync(ctx.Response, 200, new { status = "ready", active_model = _activeModelId, lora_adapters = Array.Empty<object>(), available_loras = Array.Empty<object>() }).ConfigureAwait(false);
                return;
            }

            if (string.Equals(path, "/api/v1/stop", StringComparison.OrdinalIgnoreCase)
                && string.Equals(ctx.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
            {
                var body = await ReadBodyAsync(ctx.Request).ConfigureAwait(false);
                var force = false;
                if (!string.IsNullOrWhiteSpace(body))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(body);
                        if (doc.RootElement.TryGetProperty("force", out var fEl) && fEl.ValueKind == JsonValueKind.True)
                        {
                            force = true;
                        }
                    }
                    catch
                    {
                        // Ignore empty/malformed stop body.
                    }
                }

                if (_isActive && string.Equals(_managedBy, "manual", StringComparison.OrdinalIgnoreCase) && !force)
                {
                    await WriteJsonAsync(ctx.Response, 409, new
                    {
                        error = new { code = "manual_server_protected", message = "Manual GUI server is protected; send {\"force\": true} to stop." }
                    }).ConfigureAwait(false);
                    return;
                }

                Interlocked.Increment(ref _stopCalls);
                _isActive = false;
                _managedBy = null;
                await WriteJsonAsync(ctx.Response, 200, new { stopped = true }).ConfigureAwait(false);
                return;
            }

            ctx.Response.StatusCode = 404;
            ctx.Response.Close();
        }
        catch (Exception ex)
        {
            try
            {
                await WriteJsonAsync(ctx.Response, 500, new { error = new { code = "internal_error", message = ex.Message } }).ConfigureAwait(false);
            }
            catch
            {
                // Ignore closed response stream.
            }
        }
    }

    private object BuildStatusObject()
    {
        var def = Models.FirstOrDefault(m => string.Equals(m.Id, _activeModelId, StringComparison.OrdinalIgnoreCase)) ?? Models[0];
        return new
        {
            status = _isActive ? "ready" : "idle",
            ready = _isActive,
            active_model = _isActive ? def.Id : null,
            alias = _isActive ? def.Id : null,
            backend_url = _isActive ? _llama.BaseUrl : null,
            active_runtime = _isActive ? _activeRuntimeId : null,
            default_runtime_id = "llama-vulkan",
            managed_by = _isActive ? _managedBy : null,
            pid = _isActive ? Environment.ProcessId : (int?)null,
            runtime = new
            {
                id = _activeRuntimeId,
                label = _activeRuntimeId.Contains("hip", StringComparison.OrdinalIgnoreCase) ? "llama.cpp HIP b5420" : "llama.cpp Vulkan b5420",
                server_binary = "llama-server.exe",
                backend = _activeRuntimeId.Contains("hip", StringComparison.OrdinalIgnoreCase) ? "hip" : "vulkan",
                build = "b5420",
                build_info = _activeRuntimeId.Contains("hip", StringComparison.OrdinalIgnoreCase) ? "b5420-hip" : "b5420-vulkan",
                is_default = true,
                available = true
            },
            model = new
            {
                id = def.Id,
                name = def.Id,
                quant = def.Quant,
                ftype = def.Quant,
                params_b = def.ParamsB,
                context_window = def.DefaultContextWindow,
                n_ctx_train = def.NCtxTrain
            },
            launch = new
            {
                ctx_size = _activeCtxSize,
                effective_ctx_per_slot = EffectiveCtxPerSlot ?? _activeCtxSize,
                kv_type_k = _kvK,
                kv_type_v = _kvV,
                kv_unified = KvUnified,
                kv_unified_effective = KvUnifiedEffective,
                parallel = ParallelCount,
                parallel_clamped = ParallelClamped,
                flash_attention = "on",
                reasoning_effort = _reasoningEffort
            }
        };
    }

    private static async Task<string> ReadBodyAsync(HttpListenerRequest request)
    {
        using var reader = new StreamReader(request.InputStream, request.ContentEncoding ?? Encoding.UTF8);
        return await reader.ReadToEndAsync().ConfigureAwait(false);
    }

    private static async Task WriteJsonAsync(HttpListenerResponse response, int statusCode, object obj)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(obj));
        response.StatusCode = statusCode;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        response.Close();
    }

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
}
