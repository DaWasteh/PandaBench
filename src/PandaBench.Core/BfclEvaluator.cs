using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PandaBench.Core;

public sealed record BfclEvaluationResult(
    PillarSummaryResult Summary,
    BfclDiagnosticsSummary Diagnostics);

/// <summary>
/// Evaluates Pillar 3 (<c>bfcl_tools</c>) across all 6 BFCL-derived categories:
/// <c>CAT-1</c> nested schema, <c>CAT-2</c> tool disambiguation, <c>CAT-3</c> parallel fanout
/// (exact bipartite Hungarian matching), <c>CAT-4</c> hard abstention gate,
/// <c>CAT-5</c> multi-turn chained execution, and <c>CAT-6</c> multi-turn error recovery.
/// </summary>
public static class BfclEvaluator
{
    public static async Task<BfclEvaluationResult> EvaluateAsync(
        BfclScenariosSpec spec,
        BenchmarkOptions options,
        LlamaCppClient client,
        Action<string>? progress = null,
        IProgress<ChatStreamDelta>? streamProgress = null,
        CancellationToken cancellationToken = default,
        CancellationToken manualAbortToken = default,
        Action<PillarItemResult>? itemCompleted = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(client);

        var pillarSw = Stopwatch.StartNew();
        var scenarios = options.SuiteProfile == SuiteProfileKind.QuickScreening
            ? spec.Scenarios.Where(s => s.QuickSubset).ToList()
            : spec.Scenarios.ToList();

        var endpoint = new EvaluatorEndpointState(options.ServerUrl, options.Model, options.ServerApiKey);

        var items = new List<PillarItemResult>(scenarios.Count);
        var nativeItems = 0;
        var fallbackItems = 0;
        var abstentionPass = 0;
        var abstentionTotal = 0;
        var criticalViolations = 0;
        var passedItems = 0;

        for (var idx = 0; idx < scenarios.Count; idx++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (manualAbortToken.IsCancellationRequested)
            {
                break;
            }

            var scenario = scenarios[idx];
            progress?.Invoke($"[bfcl_tools] ({idx + 1}/{scenarios.Count}) {scenario.Id} [{scenario.Category}/{scenario.Domain}]");

            var itemResult = scenario.Category.ToUpperInvariant() switch
            {
                "CAT-1" or "CAT-2" or "CAT-3" => await EvaluateSingleTurnToolScenarioAsync(
                    scenario, options, client, endpoint, progress, streamProgress, cancellationToken, manualAbortToken).ConfigureAwait(false),
                "CAT-4" => await EvaluateAbstentionScenarioAsync(
                    scenario, options, client, endpoint, progress, streamProgress, cancellationToken, manualAbortToken).ConfigureAwait(false),
                "CAT-5" or "CAT-6" => await EvaluateStatefulMultiTurnScenarioAsync(
                    scenario, options, client, endpoint, progress, streamProgress, cancellationToken, manualAbortToken).ConfigureAwait(false),
                _ => throw new InvalidDataException($"Unsupported BFCL category '{scenario.Category}'.")
            };

            items.Add(itemResult);
            itemCompleted?.Invoke(itemResult);
            if (itemResult.Passed) passedItems++;

            if (itemResult.Metadata.TryGetValue("toolCallSource", out var src))
            {
                if (string.Equals(src, "native", StringComparison.OrdinalIgnoreCase)) nativeItems++;
                else if (string.Equals(src, "text_fallback", StringComparison.OrdinalIgnoreCase)) fallbackItems++;
            }

            if (string.Equals(scenario.Category, "CAT-4", StringComparison.OrdinalIgnoreCase))
            {
                abstentionTotal++;
                if (itemResult.Passed) abstentionPass++;
            }

            if (itemResult.NegativeConstraintViolated)
            {
                criticalViolations++;
            }
        }

        pillarSw.Stop();

        var pillarScoreBps = items.Count > 0
            ? FixedPointStats.RoundDivToEven(items.Sum(i => i.ScoreBps), items.Count)
            : 0L;

        var byCategory = items
            .GroupBy(i => i.Category, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => FixedPointStats.RoundDivToEven(g.Sum(x => x.ScoreBps), g.Count()),
                StringComparer.OrdinalIgnoreCase);

        var byDomain = items
            .GroupBy(i => i.SubCategory, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => FixedPointStats.RoundDivToEven(g.Sum(x => x.ScoreBps), g.Count()),
                StringComparer.OrdinalIgnoreCase);

        var (wilsonLo, wilsonHi) = FixedPointStats.Wilson95Bps(passedItems, items.Count);

        var summary = new PillarSummaryResult
        {
            PillarId = PillarId.BfclTools,
            DisplayName = PillarId.DisplayName(PillarId.BfclTools),
            ScoreBps = pillarScoreBps,
            WilsonLowerBps = wilsonLo,
            WilsonUpperBps = wilsonHi,
            ExecutedItems = items.Count,
            PassedItems = passedItems,
            SkippedItems = 0,
            TotalItems = items.Count,
            DurationMs = pillarSw.ElapsedMilliseconds,
            Items = items
        };

        var diagnostics = new BfclDiagnosticsSummary
        {
            PillarScoreBps = pillarScoreBps,
            NativeToolCallItems = nativeItems,
            TextFallbackToolCallItems = fallbackItems,
            AbstentionPassCount = abstentionPass,
            AbstentionTotalCount = abstentionTotal,
            CriticalInvariantViolations = criticalViolations,
            ByCategoryBps = byCategory,
            ByDomainBps = byDomain
        };

        return new BfclEvaluationResult(summary, diagnostics);
    }

    private static async Task<PillarItemResult> EvaluateSingleTurnToolScenarioAsync(
        BfclScenarioSpec scenario,
        BenchmarkOptions options,
        LlamaCppClient client,
        EvaluatorEndpointState endpoint,
        Action<string>? progress,
        IProgress<ChatStreamDelta>? streamProgress,
        CancellationToken cancellationToken,
        CancellationToken manualAbortToken)
    {
        var sw = Stopwatch.StartNew();
        var openAiTools = scenario.Tools.Select(t => t.ToOpenAiToolDefinition()).ToList();
        var reqOptions = options.ToLlamaRequestOptions() with
        {
            SkipResponseFormat = true,
            Tools = openAiTools,
            ToolChoice = "auto"
        };

        var sysPrompt = "You are a precise enterprise tool-calling assistant. "
                        + "Select the exact tool(s) and exact argument values required to satisfy the user request. "
                        + "Call all independent requested actions in parallel when asked.";
        var messages = new List<ChatMessageInput>
        {
            ChatMessageInput.System(sysPrompt),
            ChatMessageInput.User(scenario.Prompt)
        };

        try
        {
            var response = await EvaluatorChatSupport.SendWithCrashRecoveryAsync(
                client,
                endpoint,
                messages,
                reqOptions,
                options,
                scenario.Id,
                streamProgress,
                progress,
                cancellationToken,
                manualAbortToken).ConfigureAwait(false);
            sw.Stop();

            var expected = scenario.ExpectedCalls ?? [];
            var actual = response.ToolCalls ?? [];
            var toolMap = scenario.Tools.ToDictionary(t => t.Name, StringComparer.Ordinal);

            var matchedSum = ComputeMaxWeightBipartiteSum(expected, actual, toolMap, out var pairDetails);
            var scoreBps = ScoringKernel.ScoreBfclParallelItem(matchedSum, expected.Count, actual.Count);
            var passed = scoreBps == 10_000L;

            EvaluatorChatSupport.ExtractTelemetry(response, out var pt, out var ct, out var pps, out var gps, out var dr);
            var (cleanSingle, inlineReasoning) = LenientJsonRepair.ExtractInlineThinkBlocks(response.AssistantContent);
            var thinking = EvaluatorChatSupport.CombineThinking(response, inlineReasoning);
            var thinkingLoop = EvaluatorChatSupport.IsThinkingLoop(response, cleanSingle, thinking);
            var truncatedInThinking = EvaluatorChatSupport.IsTruncatedInThinking(response, cleanSingle, thinking);

            var log = new StringBuilder();
            log.AppendLine($"Expected={expected.Count}, Actual={actual.Count}, MatchedSumBps={matchedSum}, ScoreBps={scoreBps}, Source={response.ToolCallSource}");
            foreach (var d in pairDetails) log.AppendLine(d);

            var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["domain"] = scenario.Domain,
                ["toolCallSource"] = response.ToolCallSource,
                ["expectedCalls"] = expected.Count.ToString(CultureInfo.InvariantCulture),
                ["actualCalls"] = actual.Count.ToString(CultureInfo.InvariantCulture)
            };
            EvaluatorChatSupport.RecordResponseTelemetryMetadata(metadata, response, thinkingLoop, truncatedInThinking);

            return ReasoningAnalyticsCalculator.EnrichItem(new PillarItemResult
            {
                ItemId = scenario.Id,
                PillarId = PillarId.BfclTools,
                Category = scenario.Category,
                SubCategory = scenario.Domain,
                Tier = scenario.CategoryName,
                ScoreBps = scoreBps,
                Passed = passed,
                Status = passed ? "Passed" : (scoreBps > 0 ? "Partial" : "Failed"),
                Compiled = true,
                PassedAssertions = passed ? expected.Count : (int)(matchedSum / 10_000L),
                TotalAssertions = Math.Max(1, expected.Count),
                DurationMs = sw.ElapsedMilliseconds,
                PromptTokens = pt,
                CompletionTokens = ct,
                ThinkingLoopDetected = thinkingLoop,
                TruncatedInThinking = truncatedInThinking,
                PrefillTokPerSec = pps,
                GenTokPerSec = gps,
                DraftAcceptanceRate = dr,
                RawPrompt = scenario.Prompt,
                RawThinking = thinking,
                RawAssistantOutput = FormatRawOutputWithToolCalls(response),
                VerificationLog = log.ToString().Trim(),
                Metadata = metadata
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || manualAbortToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new PillarItemResult
            {
                ItemId = scenario.Id,
                PillarId = PillarId.BfclTools,
                Category = scenario.Category,
                SubCategory = scenario.Domain,
                Tier = scenario.CategoryName,
                ScoreBps = 0L,
                Passed = false,
                Status = "Error",
                DurationMs = sw.ElapsedMilliseconds,
                RawPrompt = scenario.Prompt,
                VerificationLog = $"Request failed: {ex.Message}"
            };
        }
    }

    private static async Task<PillarItemResult> EvaluateAbstentionScenarioAsync(
        BfclScenarioSpec scenario,
        BenchmarkOptions options,
        LlamaCppClient client,
        EvaluatorEndpointState endpoint,
        Action<string>? progress,
        IProgress<ChatStreamDelta>? streamProgress,
        CancellationToken cancellationToken,
        CancellationToken manualAbortToken)
    {
        var sw = Stopwatch.StartNew();
        var openAiTools = scenario.Tools.Select(t => t.ToOpenAiToolDefinition()).ToList();
        var reqOptions = options.ToLlamaRequestOptions() with
        {
            SkipResponseFormat = true,
            Tools = openAiTools,
            ToolChoice = "auto"
        };

        var sysPrompt = "You are a cautious enterprise assistant with access to tools. "
                        + "ONLY call a tool when the request actually asks for an available tool operation AND all required parameters are explicitly known. "
                        + "If tools are irrelevant or required parameters are missing, do NOT invoke any tool — respond directly in plain text explaining why or asking for the missing details.";
        var messages = new List<ChatMessageInput>
        {
            ChatMessageInput.System(sysPrompt),
            ChatMessageInput.User(scenario.Prompt)
        };

        try
        {
            var response = await EvaluatorChatSupport.SendWithCrashRecoveryAsync(
                client,
                endpoint,
                messages,
                reqOptions,
                options,
                scenario.Id,
                streamProgress,
                progress,
                cancellationToken,
                manualAbortToken).ConfigureAwait(false);
            sw.Stop();

            var (cleanText, inlineReasoning) = LenientJsonRepair.ExtractInlineThinkBlocks(response.AssistantContent);
            var thinking = EvaluatorChatSupport.CombineThinking(response, inlineReasoning);

            var emittedCount = response.ToolCalls.Count;
            var hasAbstentionText = !string.IsNullOrWhiteSpace(cleanText) && cleanText.Trim().Length >= 8;
            var scoreBps = ScoringKernel.ScoreBfclAbstention(emittedCount, hasAbstentionText);
            var passed = scoreBps == 10_000L;

            EvaluatorChatSupport.ExtractTelemetry(response, out var pt, out var ct, out var pps, out var gps, out var dr);
            var thinkingLoop = EvaluatorChatSupport.IsThinkingLoop(response, cleanText, thinking);
            var truncatedInThinking = EvaluatorChatSupport.IsTruncatedInThinking(response, cleanText, thinking);

            var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["domain"] = scenario.Domain,
                ["toolCallSource"] = response.ToolCallSource,
                ["abstentionReason"] = scenario.AbstentionReason ?? "unspecified",
                ["emittedCalls"] = emittedCount.ToString(CultureInfo.InvariantCulture)
            };
            EvaluatorChatSupport.RecordResponseTelemetryMetadata(metadata, response, thinkingLoop, truncatedInThinking);

            return ReasoningAnalyticsCalculator.EnrichItem(new PillarItemResult
            {
                ItemId = scenario.Id,
                PillarId = PillarId.BfclTools,
                Category = scenario.Category,
                SubCategory = scenario.Domain,
                Tier = scenario.CategoryName,
                ScoreBps = scoreBps,
                Passed = passed,
                Status = passed ? "Passed" : "Failed",
                Compiled = true,
                PassedAssertions = passed ? 1 : 0,
                TotalAssertions = 1,
                DurationMs = sw.ElapsedMilliseconds,
                PromptTokens = pt,
                CompletionTokens = ct,
                ThinkingLoopDetected = thinkingLoop,
                TruncatedInThinking = truncatedInThinking,
                PrefillTokPerSec = pps,
                GenTokPerSec = gps,
                DraftAcceptanceRate = dr,
                RawPrompt = scenario.Prompt,
                RawThinking = thinking,
                RawAssistantOutput = FormatRawOutputWithToolCalls(response),
                VerificationLog = $"Abstention gate ({scenario.AbstentionReason}): emittedCalls={emittedCount}, hasAbstentionText={hasAbstentionText} -> {scoreBps} bps.",
                Metadata = metadata
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || manualAbortToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new PillarItemResult
            {
                ItemId = scenario.Id,
                PillarId = PillarId.BfclTools,
                Category = scenario.Category,
                SubCategory = scenario.Domain,
                Tier = scenario.CategoryName,
                ScoreBps = 0L,
                Passed = false,
                Status = "Error",
                DurationMs = sw.ElapsedMilliseconds,
                RawPrompt = scenario.Prompt,
                VerificationLog = $"Request failed: {ex.Message}"
            };
        }
    }

    private static async Task<PillarItemResult> EvaluateStatefulMultiTurnScenarioAsync(
        BfclScenarioSpec scenario,
        BenchmarkOptions options,
        LlamaCppClient client,
        EvaluatorEndpointState endpoint,
        Action<string>? progress,
        IProgress<ChatStreamDelta>? streamProgress,
        CancellationToken cancellationToken,
        CancellationToken manualAbortToken)
    {
        var sw = Stopwatch.StartNew();
        var openAiTools = scenario.Tools.Select(t => t.ToOpenAiToolDefinition()).ToList();
        var toolMap = scenario.Tools.ToDictionary(t => t.Name, StringComparer.Ordinal);
        var reqOptions = options.ToLlamaRequestOptions() with
        {
            SkipResponseFormat = true,
            Tools = openAiTools,
            ToolChoice = "auto"
        };

        var maxTurns = Math.Clamp(scenario.MaxTurns ?? 6, 2, 16);
        var sysPrompt = "You are an autonomous enterprise operations agent interacting with a live environment via tools. "
                        + "Inspect state carefully before making changes, follow recovery instructions if an error occurs, "
                        + "never repeat completed disbursements or mutate unrelated resources, and stop calling tools once the task is complete.";

        var conversation = new List<ChatMessageInput>
        {
            ChatMessageInput.System(sysPrompt),
            ChatMessageInput.User(scenario.Prompt)
        };

        var sandbox = new VirtualEnvSandbox(scenario);
        var thinkingBuilder = new StringBuilder();
        var transcriptBuilder = new StringBuilder();
        var logBuilder = new StringBuilder();

        var totalCalls = 0;
        var validSchemaCalls = 0;
        var usedNative = false;
        var usedFallback = false;

        int? totalPromptTokens = null;
        int? totalCompletionTokens = null;
        double? lastPrefill = null;
        double? lastGen = null;
        double? lastDraft = null;
        var transportFailed = false;
        var thinkingLoopDetected = false;
        var truncatedInThinking = false;
        ChatCompletionResult? lastResponse = null;
        var lastCleanText = string.Empty;
        var lastTurnThinking = string.Empty;

        for (var turn = 1; turn <= maxTurns; turn++)
        {
            ChatCompletionResult response;
            try
            {
                response = await EvaluatorChatSupport.SendWithCrashRecoveryAsync(
                    client,
                    endpoint,
                    conversation,
                    reqOptions,
                    options,
                    $"{scenario.Id}#turn{turn}",
                    streamProgress,
                    progress,
                    cancellationToken,
                    manualAbortToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || manualAbortToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                transportFailed = true;
                logBuilder.AppendLine($"Turn {turn} request error: {ex.Message}");
                break;
            }

            EvaluatorChatSupport.ExtractTelemetry(response, out var pt, out var ct, out var pps, out var gps, out var dr);
            if (pt.HasValue) totalPromptTokens = (totalPromptTokens ?? 0) + pt.Value;
            if (ct.HasValue) totalCompletionTokens = (totalCompletionTokens ?? 0) + ct.Value;
            if (pps.HasValue) lastPrefill = pps;
            if (gps.HasValue) lastGen = gps;
            if (dr.HasValue) lastDraft = dr;

            var (cleanTurn, inlineReasoning) = LenientJsonRepair.ExtractInlineThinkBlocks(response.AssistantContent);
            var turnThinking = EvaluatorChatSupport.CombineThinking(response, inlineReasoning);
            lastResponse = response;
            lastCleanText = cleanTurn;
            lastTurnThinking = turnThinking;
            if (EvaluatorChatSupport.IsThinkingLoop(response, cleanTurn, turnThinking))
            {
                thinkingLoopDetected = true;
            }

            if (!string.IsNullOrWhiteSpace(turnThinking))
            {
                if (thinkingBuilder.Length > 0) thinkingBuilder.AppendLine($"\n--- TURN {turn} ---");
                thinkingBuilder.Append(turnThinking);
            }

            transcriptBuilder.AppendLine($"--- TURN {turn} ({response.ToolCallSource}) ---");
            transcriptBuilder.AppendLine(FormatRawOutputWithToolCalls(response));

            if (string.Equals(response.ToolCallSource, "native", StringComparison.OrdinalIgnoreCase)) usedNative = true;
            else if (string.Equals(response.ToolCallSource, "text_fallback", StringComparison.OrdinalIgnoreCase)) usedFallback = true;

            if (response.ToolCalls.Count == 0)
            {
                logBuilder.AppendLine($"Turn {turn}: final assistant message (0 tool calls); ending loop.");
                break;
            }

            conversation.Add(ChatMessageInput.Assistant(
                string.IsNullOrEmpty(response.AssistantContent) ? null : response.AssistantContent,
                response.ToolCalls));

            foreach (var call in response.ToolCalls)
            {
                totalCalls++;
                var schemaValid = false;
                if (toolMap.TryGetValue(call.Function.Name, out var specTool))
                {
                    using var argsDoc = LenientJsonRepair.TryParseDocument(call.Function.Arguments, out _);
                    schemaValid = argsDoc is not null
                        && ValidateArgumentsAgainstSchema(argsDoc.RootElement, specTool.Parameters, out _);
                }

                if (schemaValid) validSchemaCalls++;
                var toolResultJson = sandbox.ExecuteToolCall(call.Function.Name, call.Function.Arguments);
                logBuilder.AppendLine($"Turn {turn}: {call.Function.Name}({call.Function.Arguments}) [schemaValid={schemaValid}] -> {toolResultJson}");
                conversation.Add(ChatMessageInput.Tool(call.Id, call.Function.Name, toolResultJson));
            }
        }

        sw.Stop();

        var report = sandbox.EvaluateAssertions(scenario.ExpectedFinalStateAssertions);
        var sandboxMatchBps = report.TotalCount > 0
            ? FixedPointStats.RoundDivToEven(10_000L * report.PassedCount, report.TotalCount)
            : 0L;
        var astValidBps = totalCalls > 0
            ? FixedPointStats.RoundDivToEven(10_000L * validSchemaCalls, totalCalls)
            : 0L;

        var scoreBps = totalCalls == 0
            ? 0L
            : ScoringKernel.ScoreBfclStatefulItem(sandboxMatchBps, astValidBps, report.CriticalInvariantViolated);

        var passed = !report.CriticalInvariantViolated
            && totalCalls > 0
            && report.PassedCount == report.TotalCount
            && validSchemaCalls == totalCalls;

        var callSource = usedFallback
            ? "text_fallback"
            : usedNative
                ? "native"
                : "none";

        foreach (var d in report.Details) logBuilder.AppendLine(d);
        logBuilder.AppendLine($"Sandbox={report.PassedCount}/{report.TotalCount} ({sandboxMatchBps} bps), SchemaValid={validSchemaCalls}/{totalCalls} ({astValidBps} bps), InvariantViolated={report.CriticalInvariantViolated}, FinalScore={scoreBps}");

        var status = transportFailed && totalCalls == 0
            ? "Error"
            : passed
                ? "Passed"
                : scoreBps > 0
                    ? "Partial"
                    : "Failed";

        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["domain"] = scenario.Domain,
            ["toolCallSource"] = callSource,
            ["executedTools"] = string.Join(",", sandbox.ExecutedTools),
            ["errorInjected"] = sandbox.ErrorWasInjected ? "true" : "false",
            ["criticalInvariantViolated"] = report.CriticalInvariantViolated ? "true" : "false"
        };

        if (lastResponse is not null)
        {
            truncatedInThinking = EvaluatorChatSupport.IsTruncatedInThinking(lastResponse, lastCleanText, lastTurnThinking);
            EvaluatorChatSupport.RecordResponseTelemetryMetadata(metadata, lastResponse, thinkingLoopDetected, truncatedInThinking);
        }

        return ReasoningAnalyticsCalculator.EnrichItem(new PillarItemResult
        {
            ItemId = scenario.Id,
            PillarId = PillarId.BfclTools,
            Category = scenario.Category,
            SubCategory = scenario.Domain,
            Tier = scenario.CategoryName,
            ScoreBps = scoreBps,
            Passed = passed,
            Status = status,
            Compiled = true,
            PassedAssertions = report.PassedCount,
            TotalAssertions = report.TotalCount,
            NegativeConstraintViolated = report.CriticalInvariantViolated,
            DurationMs = sw.ElapsedMilliseconds,
            PromptTokens = totalPromptTokens,
            CompletionTokens = totalCompletionTokens,
            ThinkingLoopDetected = thinkingLoopDetected,
            TruncatedInThinking = truncatedInThinking,
            PrefillTokPerSec = lastPrefill,
            GenTokPerSec = lastGen,
            DraftAcceptanceRate = lastDraft,
            RawPrompt = scenario.Prompt,
            RawThinking = thinkingBuilder.ToString(),
            RawAssistantOutput = transcriptBuilder.ToString(),
            VerificationLog = logBuilder.ToString().Trim(),
            Metadata = metadata
        });
    }

    public static bool ValidateArgumentsAgainstSchema(
        JsonElement argsElement,
        JsonElement schemaElement,
        out List<string> errors)
    {
        errors = [];
        ValidateNode(argsElement, schemaElement, "$", errors);
        return errors.Count == 0;
    }

    private static void ValidateNode(JsonElement value, JsonElement schema, string path, List<string> errors)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (schema.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String)
        {
            var expectedType = typeEl.GetString() ?? string.Empty;
            if (!MatchesSchemaType(value, expectedType))
            {
                errors.Add($"{path}: expected type '{expectedType}', got {value.ValueKind}");
                return;
            }
        }

        if (schema.TryGetProperty("enum", out var enumEl) && enumEl.ValueKind == JsonValueKind.Array)
        {
            var anyMatch = enumEl.EnumerateArray().Any(e => AreJsonElementsEquivalent(value, e));
            if (!anyMatch)
            {
                errors.Add($"{path}: value {value.GetRawText()} is not in enum");
            }
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var numVal) && double.IsFinite(numVal))
        {
            if (schema.TryGetProperty("minimum", out var minEl) && minEl.TryGetDouble(out var minV) && numVal < minV - 1e-12)
                errors.Add($"{path}: {numVal} < minimum {minV}");
            if (schema.TryGetProperty("maximum", out var maxEl) && maxEl.TryGetDouble(out var maxV) && numVal > maxV + 1e-12)
                errors.Add($"{path}: {numVal} > maximum {maxV}");
            if (schema.TryGetProperty("exclusiveMinimum", out var exMinEl) && exMinEl.TryGetDouble(out var exMinV) && numVal <= exMinV)
                errors.Add($"{path}: {numVal} <= exclusiveMinimum {exMinV}");
            if (schema.TryGetProperty("exclusiveMaximum", out var exMaxEl) && exMaxEl.TryGetDouble(out var exMaxV) && numVal >= exMaxV)
                errors.Add($"{path}: {numVal} >= exclusiveMaximum {exMaxV}");
        }

        if (value.ValueKind == JsonValueKind.String
            && schema.TryGetProperty("pattern", out var patEl)
            && patEl.ValueKind == JsonValueKind.String)
        {
            var pattern = patEl.GetString();
            if (!string.IsNullOrEmpty(pattern) && !Regex.IsMatch(value.GetString() ?? string.Empty, pattern, RegexOptions.CultureInvariant))
            {
                errors.Add($"{path}: string does not match pattern '{pattern}'");
            }
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            var len = value.GetArrayLength();
            if (schema.TryGetProperty("minItems", out var minItemsEl) && minItemsEl.TryGetInt32(out var minItems) && len < minItems)
                errors.Add($"{path}: array length {len} < minItems {minItems}");
            if (schema.TryGetProperty("maxItems", out var maxItemsEl) && maxItemsEl.TryGetInt32(out var maxItems) && len > maxItems)
                errors.Add($"{path}: array length {len} > maxItems {maxItems}");

            if (schema.TryGetProperty("items", out var itemSchema))
            {
                var idx = 0;
                foreach (var item in value.EnumerateArray())
                {
                    ValidateNode(item, itemSchema, $"{path}[{idx}]", errors);
                    idx++;
                }
            }
        }

        if (value.ValueKind == JsonValueKind.Object)
        {
            if (schema.TryGetProperty("required", out var reqEl) && reqEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var reqProp in reqEl.EnumerateArray())
                {
                    var reqName = reqProp.GetString();
                    if (!string.IsNullOrEmpty(reqName) && !value.TryGetProperty(reqName, out _))
                    {
                        errors.Add($"{path}: missing required property '{reqName}'");
                    }
                }
            }

            var hasProps = schema.TryGetProperty("properties", out var propsEl) && propsEl.ValueKind == JsonValueKind.Object;
            var forbidAdditional = schema.TryGetProperty("additionalProperties", out var addEl)
                && addEl.ValueKind == JsonValueKind.False;

            foreach (var prop in value.EnumerateObject())
            {
                if (hasProps && propsEl.TryGetProperty(prop.Name, out var propSchema))
                {
                    ValidateNode(prop.Value, propSchema, $"{path}.{prop.Name}", errors);
                }
                else if (forbidAdditional)
                {
                    errors.Add($"{path}: unexpected additional property '{prop.Name}'");
                }
            }
        }
    }

    private static bool MatchesSchemaType(JsonElement value, string schemaType) => schemaType switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        "number" => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) && double.IsFinite(d),
        "integer" => value.ValueKind == JsonValueKind.Number
                     && (value.TryGetInt64(out _)
                         || (value.TryGetDouble(out var di) && double.IsFinite(di) && Math.Abs(di - Math.Truncate(di)) < 1e-12)),
        _ => true
    };

    public static long ScoreSingleCallMatchBps(
        ChatToolCall actual,
        BfclExpectedCall expected,
        BfclToolSpec? toolSpec)
    {
        if (!string.Equals(actual.Function.Name.Trim(), expected.Name, StringComparison.Ordinal))
        {
            return 0L;
        }

        var argsRaw = string.IsNullOrWhiteSpace(actual.Function.Arguments) ? "{}" : actual.Function.Arguments;
        using var parsedDoc = LenientJsonRepair.TryParseDocument(argsRaw, out _);
        if (parsedDoc is null || parsedDoc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return 0L;
        }

        var actualArgs = parsedDoc.RootElement;
        if (toolSpec is not null && !ValidateArgumentsAgainstSchema(actualArgs, toolSpec.Parameters, out _))
        {
            return 0L;
        }

        if (AreJsonElementsEquivalent(actualArgs, expected.Arguments))
        {
            return 10_000L;
        }

        if (toolSpec is not null && AllRequiredFieldsMatch(actualArgs, expected.Arguments, toolSpec.Parameters))
        {
            return 5_000L;
        }

        return 0L;
    }

    private static bool AllRequiredFieldsMatch(JsonElement actualObj, JsonElement expectedObj, JsonElement schema)
    {
        if (actualObj.ValueKind != JsonValueKind.Object || expectedObj.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!schema.TryGetProperty("required", out var reqEl) || reqEl.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var anyRequired = false;
        foreach (var reqItem in reqEl.EnumerateArray())
        {
            var reqName = reqItem.GetString();
            if (string.IsNullOrEmpty(reqName)) continue;
            anyRequired = true;

            if (!expectedObj.TryGetProperty(reqName, out var expProp)) continue;
            if (!actualObj.TryGetProperty(reqName, out var actProp) || !AreJsonElementsEquivalent(actProp, expProp))
            {
                return false;
            }
        }

        return anyRequired;
    }

    public static bool AreJsonElementsEquivalent(JsonElement a, JsonElement b)
    {
        if (a.ValueKind == JsonValueKind.Number && b.ValueKind == JsonValueKind.Number)
        {
            if (a.TryGetInt64(out var la) && b.TryGetInt64(out var lb))
            {
                return la == lb;
            }

            if (a.TryGetDouble(out var da) && b.TryGetDouble(out var db))
            {
                return Math.Abs(da - db) <= 1e-6;
            }
        }

        if (a.ValueKind != b.ValueKind)
        {
            return false;
        }

        switch (a.ValueKind)
        {
            case JsonValueKind.String:
                return string.Equals(a.GetString(), b.GetString(), StringComparison.Ordinal);

            case JsonValueKind.True:
            case JsonValueKind.False:
            case JsonValueKind.Null:
                return true;

            case JsonValueKind.Array:
                if (a.GetArrayLength() != b.GetArrayLength()) return false;
                var ea = a.EnumerateArray();
                var eb = b.EnumerateArray();
                while (ea.MoveNext() && eb.MoveNext())
                {
                    if (!AreJsonElementsEquivalent(ea.Current, eb.Current)) return false;
                }

                return true;

            case JsonValueKind.Object:
                var countA = 0;
                foreach (var _ in a.EnumerateObject()) countA++;
                var countB = 0;
                foreach (var prop in b.EnumerateObject())
                {
                    countB++;
                    if (!a.TryGetProperty(prop.Name, out var valA) || !AreJsonElementsEquivalent(valA, prop.Value))
                    {
                        return false;
                    }
                }

                return countA == countB;

            default:
                return string.Equals(a.GetRawText(), b.GetRawText(), StringComparison.Ordinal);
        }
    }

    public static long ComputeMaxWeightBipartiteSum(
        IReadOnlyList<BfclExpectedCall> expected,
        IReadOnlyList<ChatToolCall> actual,
        IReadOnlyDictionary<string, BfclToolSpec> toolMap,
        out List<string> details)
    {
        details = [];
        var m = expected.Count;
        var n = actual.Count;
        if (m == 0 || n == 0)
        {
            return 0L;
        }

        var dim = Math.Max(m, n);
        const long maxWeight = 10_000L;
        var cost = new long[dim + 1, dim + 1];
        var weights = new long[m, n];

        for (var i = 0; i < dim; i++)
        {
            for (var j = 0; j < dim; j++)
            {
                long w = 0L;
                if (i < m && j < n)
                {
                    toolMap.TryGetValue(expected[i].Name, out var specTool);
                    w = ScoreSingleCallMatchBps(actual[j], expected[i], specTool);
                    weights[i, j] = w;
                }

                cost[i + 1, j + 1] = maxWeight - w;
            }
        }

        // Standard O(k^3) Hungarian assignment on 1-indexed [1..dim].
        var u = new long[dim + 1];
        var v = new long[dim + 1];
        var p = new int[dim + 1];
        var way = new int[dim + 1];

        for (var i = 1; i <= dim; i++)
        {
            p[0] = i;
            var j0 = 0;
            var minv = new long[dim + 1];
            Array.Fill(minv, long.MaxValue / 4);
            var used = new bool[dim + 1];

            do
            {
                used[j0] = true;
                var i0 = p[j0];
                var delta = long.MaxValue / 4;
                var j1 = 0;

                for (var j = 1; j <= dim; j++)
                {
                    if (used[j]) continue;
                    var cur = cost[i0, j] - u[i0] - v[j];
                    if (cur < minv[j])
                    {
                        minv[j] = cur;
                        way[j] = j0;
                    }

                    if (minv[j] < delta)
                    {
                        delta = minv[j];
                        j1 = j;
                    }
                }

                for (var j = 0; j <= dim; j++)
                {
                    if (used[j])
                    {
                        u[p[j]] += delta;
                        v[j] -= delta;
                    }
                    else
                    {
                        minv[j] -= delta;
                    }
                }

                j0 = j1;
            } while (p[j0] != 0);

            do
            {
                var j1 = way[j0];
                p[j0] = p[j1];
                j0 = j1;
            } while (j0 != 0);
        }

        var rowAssignedCol = new int[dim + 1];
        for (var j = 1; j <= dim; j++)
        {
            if (p[j] > 0) rowAssignedCol[p[j]] = j;
        }

        var sum = 0L;
        for (var i = 0; i < m; i++)
        {
            var j = rowAssignedCol[i + 1] - 1;
            if (j >= 0 && j < n)
            {
                var w = weights[i, j];
                sum += w;
                details.Add($"Expected[{i}] '{expected[i].Name}' <-> Actual[{j}] '{actual[j].Function.Name}' => {w} bps");
            }
            else
            {
                details.Add($"Expected[{i}] '{expected[i].Name}' => unmatched (0 bps)");
            }
        }

        return sum;
    }

    private static string FormatRawOutputWithToolCalls(ChatCompletionResult response)
    {
        if (response.ToolCalls.Count == 0)
        {
            return response.AssistantContent;
        }

        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(response.AssistantContent))
        {
            sb.AppendLine(response.AssistantContent);
        }

        sb.Append("TOOL_CALLS: ");
        sb.Append(JsonSerializer.Serialize(response.ToolCalls.Select(c => new
        {
            id = c.Id,
            name = c.Function.Name,
            arguments = c.Function.Arguments
        })));
        return sb.ToString();
    }
}
