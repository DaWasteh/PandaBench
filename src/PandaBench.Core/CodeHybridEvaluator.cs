using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PandaBench.Core;

public sealed record CodeExecutionResult(
    bool Compiled,
    bool Passed,
    int PassedTests,
    int TotalTests,
    int ExitCode,
    bool TimedOut,
    long DurationMs,
    string Output,
    string Diagnostic);

public sealed record CodeHybridEvaluationResult(
    PillarSummaryResult Summary,
    CodeHybridDiagnosticsSummary Diagnostics);

internal sealed class EvaluatorEndpointState(string serverUrl, string model, string? apiKey)
{
    public string ServerUrl { get; set; } = serverUrl;
    public string Model { get; set; } = model;
    public string? ApiKey { get; set; } = apiKey;
    public int CrashCount { get; set; }
    public int CrashRetriesUsed { get; set; }
}

internal static class EvaluatorChatSupport
{
    public static async Task<ChatCompletionResult> SendWithCrashRecoveryAsync(
        LlamaCppClient client,
        EvaluatorEndpointState endpoint,
        IReadOnlyList<ChatMessageInput> messages,
        LlamaRequestOptions requestOptions,
        BenchmarkOptions benchmarkOptions,
        string stageName,
        IProgress<ChatStreamDelta>? streamProgress = null,
        Action<string>? statusProgress = null,
        CancellationToken cancellationToken = default,
        CancellationToken manualAbortToken = default,
        RunStreamSink? streamSink = null)
    {
        var activeClient = client;
        LlamaCppClient? ownedReplacementClient = null;
        try
        {
            while (true)
            {
                try
                {
                    var response = await activeClient.CreateChatCompletionAsync(
                        endpoint.ServerUrl,
                        endpoint.Model,
                        messages,
                        requestOptions,
                        streamProgress,
                        cancellationToken,
                        manualAbortToken,
                        streamSink).ConfigureAwait(false);
                    if (response.ManuallyStopped || manualAbortToken.IsCancellationRequested)
                    {
                        throw new OperationCanceledException(manualAbortToken);
                    }

                    return response;
                }
                catch (LlamaServerCrashException crashEx)
                    when (benchmarkOptions.ServerCrashRecoveryHandler is not null
                          && endpoint.CrashRetriesUsed < Math.Max(0, benchmarkOptions.ServerCrashRetries))
                {
                    endpoint.CrashCount++;
                    endpoint.CrashRetriesUsed++;

                    var recovery = await benchmarkOptions.ServerCrashRecoveryHandler.RecoverAsync(
                        new ServerCrashContext
                        {
                            StageName = stageName,
                            RetryNumber = endpoint.CrashRetriesUsed,
                            MaxRetries = Math.Max(0, benchmarkOptions.ServerCrashRetries),
                            ServerUrl = endpoint.ServerUrl,
                            Model = endpoint.Model,
                            FailureKind = crashEx.FailureKind,
                            ErrorMessage = crashEx.Message,
                            PreviousProcessId = benchmarkOptions.PresetRuntime?.ProcessId,
                            Runtime = benchmarkOptions.PresetRuntime
                        },
                        statusProgress,
                        cancellationToken).ConfigureAwait(false);

                    if (!recovery.Succeeded)
                    {
                        throw new LlamaServerCrashException(
                            $"Server crash recovery failed during {stageName}: {recovery.Detail}",
                            crashEx.FailureKind,
                            crashEx.HttpStatusCode,
                            crashEx);
                    }

                    if (!string.IsNullOrWhiteSpace(recovery.UpdatedServerUrl))
                    {
                        endpoint.ServerUrl = recovery.UpdatedServerUrl;
                    }

                    if (!string.IsNullOrWhiteSpace(recovery.UpdatedModel))
                    {
                        endpoint.Model = recovery.UpdatedModel;
                    }

                    if (!string.Equals(recovery.UpdatedServerApiKey, endpoint.ApiKey, StringComparison.Ordinal))
                    {
                        endpoint.ApiKey = recovery.UpdatedServerApiKey;
                        ownedReplacementClient?.Dispose();
                        var timeout = requestOptions.Timeout > TimeSpan.Zero
                            ? requestOptions.Timeout
                            : BenchmarkDefaults.OfficialRequestTimeout;
                        ownedReplacementClient = new LlamaCppClient(timeout, apiKey: endpoint.ApiKey);
                        activeClient = ownedReplacementClient;
                    }

                    streamSink?.ResetForNewAttempt();

                    if (string.Equals(crashEx.FailureKind, "stream_stall", StringComparison.OrdinalIgnoreCase))
                    {
                        statusProgress?.Invoke($"{stageName}: backend deadlocked mid-stream; server restarted cleanly, skipping deterministic stalled prompt.");
                        throw new LlamaServerCrashException(
                            $"Backend deadlocked mid-stream during {stageName}; server was automatically restarted for subsequent tasks.",
                            "stream_stall",
                            crashEx.HttpStatusCode,
                            crashEx);
                    }
                }
            }
        }
        finally
        {
            ownedReplacementClient?.Dispose();
        }
    }

    public static void ExtractTelemetry(
        ChatCompletionResult response,
        out int? promptTokens,
        out int? completionTokens,
        out double? prefillTokPerSec,
        out double? genTokPerSec,
        out double? draftAcceptanceRate)
    {
        promptTokens = response.PromptTokens ?? response.Timings?.PromptN;
        completionTokens = response.CompletionTokens ?? response.Timings?.PredictedN;
        prefillTokPerSec = response.Timings?.PromptPerSecond;
        genTokPerSec = response.Timings?.PredictedPerSecond;
        draftAcceptanceRate = response.Timings?.DraftAcceptanceRate;
    }

    public static string CombineThinking(ChatCompletionResult response, string inlineReasoning) =>
        LenientJsonRepair.CombineThinking(response.ReasoningContent, inlineReasoning);

    public static bool IsThinkingLoop(ChatCompletionResult response, string cleanOutput, string combinedThinking)
        => response.LoopDetectedInReasoning
           || (response.LoopDetected
               && string.IsNullOrWhiteSpace(cleanOutput)
               && !string.IsNullOrWhiteSpace(combinedThinking));

    public static bool IsTruncatedInThinking(ChatCompletionResult response, string cleanOutput, string combinedThinking)
        => string.IsNullOrWhiteSpace(cleanOutput)
           && response.ToolCalls.Count == 0
           && !string.IsNullOrWhiteSpace(combinedThinking)
           && (string.Equals(response.FinishReason, "length", StringComparison.OrdinalIgnoreCase)
               || response.SafetyCapReached);

    public static void RecordResponseTelemetryMetadata(
        Dictionary<string, string> metadata,
        ChatCompletionResult response,
        bool thinkingLoopDetected,
        bool truncatedInThinking)
    {
        if (!string.IsNullOrWhiteSpace(response.FinishReason))
        {
            metadata["finishReason"] = response.FinishReason;
        }

        if (response.SafetyCapReached)
        {
            metadata["safetyCapReached"] = "true";
        }

        if (thinkingLoopDetected)
        {
            metadata["thinkingLoopDetected"] = "true";
        }

        if (truncatedInThinking)
        {
            metadata["truncatedInThinking"] = "true";
        }
    }

    public static string Truncate(string? text, int maxChars)
    {
        if (string.IsNullOrEmpty(text) || maxChars <= 0)
        {
            return string.Empty;
        }

        return text.Length <= maxChars ? text : text[..maxChars] + "\n...[truncated]";
    }
}

/// <summary>
/// Evaluates Pillar 1 (<c>code_hybrid</c>): polyglot surgical code editing (up to 2 attempts with
/// compiler/test repair feedback) and single-attempt synthesis tasks across Python, JavaScript,
/// C#, Rust, and C++20 inside isolated temporary sandboxes.
/// </summary>
public static partial class CodeHybridEvaluator
{
    private const int RepairFeedbackMaxChars = 4_000;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static async Task<CodeHybridEvaluationResult> EvaluateAsync(
        CodeHybridSpec spec,
        BenchmarkOptions options,
        LlamaCppClient client,
        ToolchainInventory toolchain,
        Action<string>? progress = null,
        IProgress<ChatStreamDelta>? streamProgress = null,
        CancellationToken cancellationToken = default,
        CancellationToken manualAbortToken = default,
        Action<PillarItemResult>? itemCompleted = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(toolchain);

        var pillarSw = Stopwatch.StartNew();
        var tasks = options.SuiteProfile == SuiteProfileKind.QuickScreening
            ? spec.Tasks.Where(t => t.QuickSubset).ToList()
            : spec.Tasks.ToList();

        var endpoint = new EvaluatorEndpointState(options.ServerUrl, options.Model, options.ServerApiKey);
        var baseReqOptions = options.ToLlamaRequestOptions() with { SkipResponseFormat = true };

        var items = new List<PillarItemResult>(tasks.Count);
        var tierPairs = new List<(string Tier, long ItemBps)>(tasks.Count);
        var outcomes = new List<CodeAttemptOutcome>(tasks.Count);

        var compiledCount = 0;
        var selfRepairedCount = 0;
        var passedItems = 0;

        for (var idx = 0; idx < tasks.Count; idx++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (manualAbortToken.IsCancellationRequested)
            {
                break;
            }

            var task = tasks[idx];
            progress?.Invoke($"[code_hybrid] ({idx + 1}/{tasks.Count}) {task.Id} [{task.Language}/{task.Mode}]");

            var isEdit = string.Equals(task.Mode, "edit", StringComparison.OrdinalIgnoreCase);
            var maxAttempts = isEdit ? Math.Clamp(task.MaxAttempts, 1, 2) : 1;

            var itemSw = Stopwatch.StartNew();
            var conversation = new List<ChatMessageInput>
            {
                ChatMessageInput.System(BuildSystemPrompt(task)),
                ChatMessageInput.User(BuildInitialUserPrompt(task))
            };

            var rawPrompt = $"SYSTEM:\n{conversation[0].Content}\n\nUSER:\n{conversation[1].Content}";
            var allThinking = new StringBuilder();
            var allAssistant = new StringBuilder();
            var logBuilder = new StringBuilder();

            var attempt1Passed = false;
            var attempt2Passed = false;
            var attemptSolved = 0;
            CodeExecutionResult? finalExec = null;
            var currentCode = task.StarterCode ?? string.Empty;

            int? totalPromptTokens = null;
            int? totalCompletionTokens = null;
            double? lastPrefillTps = null;
            double? lastGenTps = null;
            double? lastDraftRate = null;
            var transportError = false;
            var thinkingLoopDetected = false;
            var truncatedInThinking = false;
            ChatCompletionResult? lastCompletion = null;
            var lastCleanOutput = string.Empty;
            var lastThinking = string.Empty;

            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                ChatCompletionResult completion;
                try
                {
                    completion = await EvaluatorChatSupport.SendWithCrashRecoveryAsync(
                        client,
                        endpoint,
                        conversation,
                        baseReqOptions,
                        options,
                        $"{task.Id}#attempt{attempt}",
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
                    transportError = true;
                    logBuilder.AppendLine($"Attempt {attempt} request error: {ex.Message}");
                    break;
                }

                EvaluatorChatSupport.ExtractTelemetry(completion, out var pt, out var ct, out var pps, out var gps, out var dr);
                if (pt.HasValue) totalPromptTokens = (totalPromptTokens ?? 0) + pt.Value;
                if (ct.HasValue) totalCompletionTokens = (totalCompletionTokens ?? 0) + ct.Value;
                if (pps.HasValue) lastPrefillTps = pps;
                if (gps.HasValue) lastGenTps = gps;
                if (dr.HasValue) lastDraftRate = dr;

                var (cleanOutput, inlineReasoning) = LenientJsonRepair.ExtractInlineThinkBlocks(completion.AssistantContent);
                var thinking = EvaluatorChatSupport.CombineThinking(completion, inlineReasoning);
                lastCompletion = completion;
                lastCleanOutput = cleanOutput;
                lastThinking = thinking;
                if (EvaluatorChatSupport.IsThinkingLoop(completion, cleanOutput, thinking))
                {
                    thinkingLoopDetected = true;
                }

                if (!string.IsNullOrWhiteSpace(thinking))
                {
                    if (allThinking.Length > 0) allThinking.AppendLine("\n--- ATTEMPT 2 ---");
                    allThinking.Append(thinking);
                }

                if (allAssistant.Length > 0) allAssistant.AppendLine("\n--- ATTEMPT 2 ---");
                allAssistant.Append(completion.AssistantContent);

                if (completion.LoopDetected)
                {
                    logBuilder.AppendLine($"Attempt {attempt}: loop detected ({completion.LoopDiagnosticsSummary})");
                }

                var candidateCode = ApplySearchReplaceOrWholeFile(currentCode, cleanOutput);
                if (attempt == 2
                    && isEdit
                    && string.Equals(candidateCode, currentCode, StringComparison.Ordinal)
                    && !string.IsNullOrEmpty(task.StarterCode))
                {
                    // Fallback: model may have written SEARCH blocks against original starterCode instead of attempt 1 code.
                    var againstStarter = ApplySearchReplaceOrWholeFile(task.StarterCode, cleanOutput);
                    if (!string.Equals(againstStarter, task.StarterCode, StringComparison.Ordinal))
                    {
                        candidateCode = againstStarter;
                    }
                }

                currentCode = candidateCode;
                finalExec = await EvaluateCandidateCodeAsync(task, candidateCode, toolchain, cancellationToken).ConfigureAwait(false);

                logBuilder.AppendLine($"Attempt {attempt}: compiled={finalExec.Compiled}, passed={finalExec.PassedTests}/{finalExec.TotalTests}, exit={finalExec.ExitCode}, timedOut={finalExec.TimedOut}, diag={finalExec.Diagnostic}");
                if (!finalExec.Passed && !string.IsNullOrWhiteSpace(finalExec.Output))
                {
                    logBuilder.AppendLine(EvaluatorChatSupport.Truncate(finalExec.Output, 1200));
                }

                if (finalExec.Passed)
                {
                    if (attempt == 1)
                    {
                        attempt1Passed = true;
                        attemptSolved = 1;
                    }
                    else
                    {
                        attempt2Passed = true;
                        attemptSolved = 2;
                    }

                    break;
                }

                if (attempt < maxAttempts && !completion.ManuallyStopped)
                {
                    conversation.Add(ChatMessageInput.Assistant(completion.AssistantContent));
                    conversation.Add(ChatMessageInput.User(BuildRepairUserPrompt(task, currentCode, finalExec)));
                }
            }

            itemSw.Stop();

            var compiled = finalExec?.Compiled ?? false;
            var passedTests = finalExec?.PassedTests ?? 0;
            var totalTests = finalExec?.TotalTests ?? 1;
            var itemPassed = finalExec?.Passed ?? false;
            var scoreBps = transportError && finalExec is null
                ? 0L
                : ScoringKernel.ScoreCodeItem(compiled, passedTests, totalTests, attemptSolved);

            if (compiled) compiledCount++;
            if (itemPassed) passedItems++;
            if (!attempt1Passed && attempt2Passed) selfRepairedCount++;

            var status = transportError && finalExec is null
                ? "Error"
                : itemPassed
                    ? "Passed"
                    : scoreBps > 0
                        ? "Partial"
                        : "Failed";

            var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["language"] = task.Language,
                ["mode"] = task.Mode,
                ["candidateFile"] = task.CandidateFileName,
                ["attemptSolved"] = attemptSolved.ToString(CultureInfo.InvariantCulture)
            };

            if (lastCompletion is not null)
            {
                truncatedInThinking = EvaluatorChatSupport.IsTruncatedInThinking(lastCompletion, lastCleanOutput, lastThinking);
                EvaluatorChatSupport.RecordResponseTelemetryMetadata(metadata, lastCompletion, thinkingLoopDetected, truncatedInThinking);
            }

            var itemResult = ReasoningAnalyticsCalculator.EnrichItem(new PillarItemResult
            {
                ItemId = task.Id,
                PillarId = PillarId.CodeHybrid,
                Category = task.Mode,
                SubCategory = task.Language,
                Tier = task.Tier,
                ScoreBps = scoreBps,
                Passed = itemPassed,
                Status = status,
                Attempt1Passed = attempt1Passed,
                Attempt2Passed = attempt2Passed,
                Compiled = compiled,
                PassedAssertions = passedTests,
                TotalAssertions = totalTests,
                DurationMs = itemSw.ElapsedMilliseconds,
                PromptTokens = totalPromptTokens,
                CompletionTokens = totalCompletionTokens,
                ThinkingLoopDetected = thinkingLoopDetected,
                TruncatedInThinking = truncatedInThinking,
                PrefillTokPerSec = lastPrefillTps,
                GenTokPerSec = lastGenTps,
                DraftAcceptanceRate = lastDraftRate,
                RawPrompt = rawPrompt,
                RawThinking = allThinking.ToString(),
                RawAssistantOutput = allAssistant.ToString(),
                VerificationLog = logBuilder.ToString().Trim(),
                Metadata = metadata
            });

            items.Add(itemResult);
            tierPairs.Add((task.Tier, scoreBps));
            outcomes.Add(CodeAttemptOutcome.FromItem(compiled, passedTests, totalTests, attemptSolved));
            itemCompleted?.Invoke(itemResult);
        }

        pillarSw.Stop();

        var pillarScoreBps = ScoringKernel.ScoreCodePillar(tierPairs);
        var passAt1Bps = ScoringKernel.PassAt1Bps(outcomes);
        var passAt2Bps = ScoringKernel.PassAt2Bps(outcomes);

        var byLanguage = items
            .GroupBy(i => i.SubCategory, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => ScoringKernel.ScoreCodePillar(g.Select(x => (x.Tier, x.ScoreBps)).ToList()),
                StringComparer.OrdinalIgnoreCase);

        var byTier = items
            .GroupBy(i => i.Tier, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => ScoringKernel.ScoreCodePillar(g.Select(x => (x.Tier, x.ScoreBps)).ToList()),
                StringComparer.OrdinalIgnoreCase);

        var (wilsonLo, wilsonHi) = FixedPointStats.Wilson95Bps(passedItems, items.Count);

        var summary = new PillarSummaryResult
        {
            PillarId = PillarId.CodeHybrid,
            DisplayName = PillarId.DisplayName(PillarId.CodeHybrid),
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

        var diagnostics = new CodeHybridDiagnosticsSummary
        {
            PillarScoreBps = pillarScoreBps,
            PassAt1Bps = passAt1Bps,
            PassAt2Bps = passAt2Bps,
            CompiledCount = compiledCount,
            SelfRepairedCount = selfRepairedCount,
            TotalItems = items.Count,
            ByLanguageBps = byLanguage,
            ByTierBps = byTier
        };

        return new CodeHybridEvaluationResult(summary, diagnostics);
    }

    public static string ApplySearchReplaceOrWholeFile(string starterCode, string assistantOutput)
    {
        starterCode ??= string.Empty;
        var (cleaned, _) = LenientJsonRepair.ExtractInlineThinkBlocks(assistantOutput);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return starterCode;
        }

        var normalizedOutput = NormalizeLineEndings(cleaned);
        var searchReplaceBlocks = ParseSearchReplaceBlocks(normalizedOutput);
        if (searchReplaceBlocks.Count > 0)
        {
            var (patched, matchedCount) = ApplySearchReplaceBlocks(NormalizeLineEndings(starterCode), searchReplaceBlocks);
            if (matchedCount > 0)
            {
                return patched;
            }
        }

        var fenced = LenientJsonRepair.ExtractFencedBlocks(normalizedOutput);
        if (fenced.Count > 0)
        {
            var validFenced = searchReplaceBlocks.Count > 0
                ? fenced.Where(b => ParseSearchReplaceBlocks(b.Content).Count == 0).ToList()
                : fenced.ToList();

            if (validFenced.Count == 0)
            {
                return starterCode;
            }

            var codeBlocks = validFenced
                .Where(b => !IsNonCodeFenceLanguage(b.Language))
                .ToList();
            if (codeBlocks.Count == 0)
            {
                codeBlocks = validFenced;
            }

            var best = codeBlocks
                .OrderByDescending(b => IsKnownCodeFenceLanguage(b.Language) ? 1 : 0)
                .ThenByDescending(b => b.Content.Length)
                .First();
            return best.Content.Trim('\r', '\n');
        }

        if (searchReplaceBlocks.Count > 0)
        {
            return starterCode;
        }

        // Handle unclosed markdown fence (e.g., ```python\n... without closing ```).
        var trimmed = normalizedOutput.Trim();
        var unclosedMatch = UnclosedFencePrefixRegex().Match(trimmed);
        if (unclosedMatch.Success)
        {
            return trimmed[unclosedMatch.Length..].TrimEnd('`', '\r', '\n');
        }

        return trimmed;
    }

    public static async Task<CodeExecutionResult> EvaluateCandidateCodeAsync(
        CodeHybridTaskSpec task,
        string candidateCode,
        ToolchainInventory toolchain,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(toolchain);
        candidateCode ??= string.Empty;

        var lang = (task.Language ?? string.Empty).Trim().ToLowerInvariant();
        var timeoutMs = task.TimeoutMs > 0 ? task.TimeoutMs : 10_000;
        var compileTimeoutMs = Math.Max(timeoutMs, 35_000);

        var tempDir = Path.Combine(Path.GetTempPath(), "pandabench-code-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);

        try
        {
            var candidatePath = Path.Combine(tempDir, task.CandidateFileName);
            var runnerPath = Path.Combine(tempDir, task.TestRunnerFileName);
            var candidateDir = Path.GetDirectoryName(candidatePath);
            var runnerDir = Path.GetDirectoryName(runnerPath);
            if (!string.IsNullOrEmpty(candidateDir)) Directory.CreateDirectory(candidateDir);
            if (!string.IsNullOrEmpty(runnerDir)) Directory.CreateDirectory(runnerDir);

            await File.WriteAllTextAsync(candidatePath, candidateCode, Utf8NoBom, ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(runnerPath, task.HiddenTests ?? string.Empty, Utf8NoBom, ct).ConfigureAwait(false);

            return lang switch
            {
                "python" => await RunPythonAsync(task, toolchain, tempDir, timeoutMs, ct).ConfigureAwait(false),
                "javascript" or "js" => await RunJavaScriptAsync(task, toolchain, tempDir, timeoutMs, ct).ConfigureAwait(false),
                "csharp" or "c#" or "cs" => await RunCSharpAsync(toolchain, tempDir, compileTimeoutMs, timeoutMs, ct).ConfigureAwait(false),
                "rust" or "rs" => await RunRustAsync(task, toolchain, tempDir, compileTimeoutMs, timeoutMs, ct).ConfigureAwait(false),
                "cpp" or "c++" => await RunCppAsync(task, toolchain, tempDir, compileTimeoutMs, timeoutMs, ct).ConfigureAwait(false),
                _ => new CodeExecutionResult(false, false, 0, 1, -1, false, 0, string.Empty, $"Unsupported language '{task.Language}'.")
            };
        }
        finally
        {
            DeleteDirectoryBestEffort(tempDir);
        }
    }

    private static async Task<CodeExecutionResult> RunPythonAsync(
        CodeHybridTaskSpec task,
        ToolchainInventory toolchain,
        string tempDir,
        int timeoutMs,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(toolchain.PythonPath))
        {
            return new CodeExecutionResult(false, false, 0, 1, -1, false, 0, string.Empty, "Python toolchain unavailable.");
        }

        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["PYTHONDONTWRITEBYTECODE"] = "1",
            ["PYTHONIOENCODING"] = "utf-8"
        };

        var run = await RunProcessAsync(
            toolchain.PythonPath,
            [task.TestRunnerFileName],
            tempDir,
            timeoutMs,
            env,
            ct).ConfigureAwait(false);

        var combined = CombineOutputs(run.Stdout, run.Stderr);
        var (hasCount, passed, total) = ParsePassCount(combined);
        var syntaxOrImportFail = !hasCount && run.ExitCode != 0 && (
            combined.Contains("SyntaxError:", StringComparison.Ordinal)
            || combined.Contains("IndentationError:", StringComparison.Ordinal)
            || combined.Contains("TabError:", StringComparison.Ordinal)
            || combined.Contains("ImportError:", StringComparison.Ordinal)
            || combined.Contains("ModuleNotFoundError:", StringComparison.Ordinal));

        var compiled = !syntaxOrImportFail;
        var allPassed = compiled && !run.TimedOut && run.ExitCode == 0 && hasCount && total > 0 && passed >= total;
        var diag = run.TimedOut
            ? $"Python test timed out after {timeoutMs} ms."
            : syntaxOrImportFail
                ? "Python syntax/import error."
                : allPassed
                    ? $"Passed {passed}/{total}"
                    : $"Python run exit={run.ExitCode}, passed={(hasCount ? $"{passed}/{total}" : "unparsed")}";

        return new CodeExecutionResult(compiled, allPassed, passed, hasCount ? total : 1, run.ExitCode, run.TimedOut, run.DurationMs, combined, diag);
    }

    private static async Task<CodeExecutionResult> RunJavaScriptAsync(
        CodeHybridTaskSpec task,
        ToolchainInventory toolchain,
        string tempDir,
        int timeoutMs,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(toolchain.NodePath))
        {
            return new CodeExecutionResult(false, false, 0, 1, -1, false, 0, string.Empty, "Node.js toolchain unavailable.");
        }

        var run = await RunProcessAsync(
            toolchain.NodePath,
            [task.TestRunnerFileName],
            tempDir,
            timeoutMs,
            null,
            ct).ConfigureAwait(false);

        var combined = CombineOutputs(run.Stdout, run.Stderr);
        var (hasCount, passed, total) = ParsePassCount(combined);
        var syntaxOrImportFail = !hasCount && run.ExitCode != 0 && (
            combined.Contains("SyntaxError:", StringComparison.Ordinal)
            || combined.Contains("ERR_MODULE_NOT_FOUND", StringComparison.Ordinal));

        var compiled = !syntaxOrImportFail;
        var allPassed = compiled && !run.TimedOut && run.ExitCode == 0 && hasCount && total > 0 && passed >= total;
        var diag = run.TimedOut
            ? $"Node.js test timed out after {timeoutMs} ms."
            : syntaxOrImportFail
                ? "JavaScript syntax/module error."
                : allPassed
                    ? $"Passed {passed}/{total}"
                    : $"Node.js run exit={run.ExitCode}, passed={(hasCount ? $"{passed}/{total}" : "unparsed")}";

        return new CodeExecutionResult(compiled, allPassed, passed, hasCount ? total : 1, run.ExitCode, run.TimedOut, run.DurationMs, combined, diag);
    }

    private static async Task<CodeExecutionResult> RunCSharpAsync(
        ToolchainInventory toolchain,
        string tempDir,
        int compileTimeoutMs,
        int runTimeoutMs,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(toolchain.DotNetPath))
        {
            return new CodeExecutionResult(false, false, 0, 1, -1, false, 0, string.Empty, ".NET SDK toolchain unavailable.");
        }

        const string csproj = """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
            </Project>
            """;
        await File.WriteAllTextAsync(Path.Combine(tempDir, "Task.csproj"), csproj, Utf8NoBom, ct).ConfigureAwait(false);

        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
            ["DOTNET_NOLOGO"] = "1"
        };

        var build = await RunProcessAsync(
            toolchain.DotNetPath,
            ["build", "Task.csproj", "--configuration", "Release", "--verbosity", "quiet", "--nologo", "--disable-build-servers"],
            tempDir,
            compileTimeoutMs,
            env,
            ct).ConfigureAwait(false);

        var buildOutput = CombineOutputs(build.Stdout, build.Stderr);
        if (build.TimedOut || build.ExitCode != 0)
        {
            var buildDiag = build.TimedOut ? $"dotnet build timed out after {compileTimeoutMs} ms." : $"dotnet build failed (exit {build.ExitCode}).";
            return new CodeExecutionResult(false, false, 0, 1, build.ExitCode, build.TimedOut, build.DurationMs, buildOutput, buildDiag);
        }

        var run = await RunProcessAsync(
            toolchain.DotNetPath,
            ["run", "--project", "Task.csproj", "--no-build", "--configuration", "Release", "--verbosity", "quiet"],
            tempDir,
            runTimeoutMs,
            env,
            ct).ConfigureAwait(false);

        var combined = CombineOutputs(run.Stdout, run.Stderr);
        var (hasCount, passed, total) = ParsePassCount(combined);
        var allPassed = !run.TimedOut && run.ExitCode == 0 && hasCount && total > 0 && passed >= total;
        var diag = run.TimedOut
            ? $"C# test timed out after {runTimeoutMs} ms."
            : allPassed
                ? $"Passed {passed}/{total}"
                : $"C# run exit={run.ExitCode}, passed={(hasCount ? $"{passed}/{total}" : "unparsed")}";

        return new CodeExecutionResult(true, allPassed, passed, hasCount ? total : 1, run.ExitCode, run.TimedOut, build.DurationMs + run.DurationMs, combined, diag);
    }

    private static async Task<CodeExecutionResult> RunRustAsync(
        CodeHybridTaskSpec task,
        ToolchainInventory toolchain,
        string tempDir,
        int compileTimeoutMs,
        int runTimeoutMs,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(toolchain.RustcPath))
        {
            return new CodeExecutionResult(false, false, 0, 1, -1, false, 0, string.Empty, "rustc toolchain unavailable.");
        }

        var exeName = OperatingSystem.IsWindows() ? "test_runner.exe" : "test_runner";
        var compile = await RunProcessAsync(
            toolchain.RustcPath,
            ["--edition", "2021", "-O", task.TestRunnerFileName, "-o", exeName],
            tempDir,
            compileTimeoutMs,
            null,
            ct).ConfigureAwait(false);

        var compileOutput = CombineOutputs(compile.Stdout, compile.Stderr);
        if (compile.TimedOut || compile.ExitCode != 0)
        {
            var diag = compile.TimedOut ? $"rustc timed out after {compileTimeoutMs} ms." : $"rustc compile failed (exit {compile.ExitCode}).";
            return new CodeExecutionResult(false, false, 0, 1, compile.ExitCode, compile.TimedOut, compile.DurationMs, compileOutput, diag);
        }

        var exePath = Path.Combine(tempDir, exeName);
        var run = await RunProcessAsync(exePath, [], tempDir, runTimeoutMs, null, ct).ConfigureAwait(false);
        var combined = CombineOutputs(run.Stdout, run.Stderr);
        var (hasCount, passed, total) = ParsePassCount(combined);
        var allPassed = !run.TimedOut && run.ExitCode == 0 && hasCount && total > 0 && passed >= total;
        var runDiag = run.TimedOut
            ? $"Rust test timed out after {runTimeoutMs} ms."
            : allPassed
                ? $"Passed {passed}/{total}"
                : $"Rust run exit={run.ExitCode}, passed={(hasCount ? $"{passed}/{total}" : "unparsed")}";

        return new CodeExecutionResult(true, allPassed, passed, hasCount ? total : 1, run.ExitCode, run.TimedOut, compile.DurationMs + run.DurationMs, combined, runDiag);
    }

    private static async Task<CodeExecutionResult> RunCppAsync(
        CodeHybridTaskSpec task,
        ToolchainInventory toolchain,
        string tempDir,
        int compileTimeoutMs,
        int runTimeoutMs,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(toolchain.MsvcVcvarsPath) && string.IsNullOrWhiteSpace(toolchain.ClExePath))
        {
            return new CodeExecutionResult(false, false, 0, 1, -1, false, 0, string.Empty, "MSVC C++20 toolchain unavailable.");
        }

        var exeName = OperatingSystem.IsWindows() ? "test_runner.exe" : "test_runner";
        ProcessRunOutcome compile;

        if (!string.IsNullOrWhiteSpace(toolchain.MsvcVcvarsPath))
        {
            var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["VSCMD_START_DIR"] = tempDir
            };
            var cmdArgs = $"/d /s /c \"cd /d \"{tempDir}\" && call \"{toolchain.MsvcVcvarsPath}\" >nul 2>&1 && cl /nologo /std:c++20 /O2 /EHsc \"{task.TestRunnerFileName}\" /Fe:\"{exeName}\"\"";
            compile = await RunProcessWithRawArgumentsAsync("cmd.exe", cmdArgs, tempDir, compileTimeoutMs, env, ct).ConfigureAwait(false);
        }
        else
        {
            compile = await RunProcessAsync(
                toolchain.ClExePath!,
                ["/nologo", "/std:c++20", "/O2", "/EHsc", task.TestRunnerFileName, $"/Fe:{exeName}"],
                tempDir,
                compileTimeoutMs,
                null,
                ct).ConfigureAwait(false);
        }

        var compileOutput = CombineOutputs(compile.Stdout, compile.Stderr);
        if (compile.TimedOut || compile.ExitCode != 0)
        {
            var diag = compile.TimedOut ? $"MSVC cl compile timed out after {compileTimeoutMs} ms." : $"MSVC cl compile failed (exit {compile.ExitCode}).";
            return new CodeExecutionResult(false, false, 0, 1, compile.ExitCode, compile.TimedOut, compile.DurationMs, compileOutput, diag);
        }

        var exePath = Path.Combine(tempDir, exeName);
        var run = await RunProcessAsync(exePath, [], tempDir, runTimeoutMs, null, ct).ConfigureAwait(false);
        var combined = CombineOutputs(run.Stdout, run.Stderr);
        var (hasCount, passed, total) = ParsePassCount(combined);
        var allPassed = !run.TimedOut && run.ExitCode == 0 && hasCount && total > 0 && passed >= total;
        var runDiag = run.TimedOut
            ? $"C++ test timed out after {runTimeoutMs} ms."
            : allPassed
                ? $"Passed {passed}/{total}"
                : $"C++ run exit={run.ExitCode}, passed={(hasCount ? $"{passed}/{total}" : "unparsed")}";

        return new CodeExecutionResult(true, allPassed, passed, hasCount ? total : 1, run.ExitCode, run.TimedOut, compile.DurationMs + run.DurationMs, combined, runDiag);
    }

    internal readonly record struct ProcessRunOutcome(int ExitCode, string Stdout, string Stderr, bool TimedOut, long DurationMs);

    internal static Task<ProcessRunOutcome> RunProcessAsync(
        string fileName,
        IReadOnlyList<string> args,
        string workingDirectory,
        int timeoutMs,
        IReadOnlyDictionary<string, string>? env,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        if (env is not null)
        {
            foreach (var (k, v) in env)
            {
                psi.Environment[k] = v;
            }
        }

        return ExecuteStartInfoAsync(psi, timeoutMs, ct);
    }

    internal static Task<ProcessRunOutcome> RunProcessWithRawArgumentsAsync(
        string fileName,
        string arguments,
        string workingDirectory,
        int timeoutMs,
        IReadOnlyDictionary<string, string>? env,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        if (env is not null)
        {
            foreach (var (k, v) in env)
            {
                psi.Environment[k] = v;
            }
        }

        return ExecuteStartInfoAsync(psi, timeoutMs, ct);
    }

    private static async Task<ProcessRunOutcome> ExecuteStartInfoAsync(ProcessStartInfo psi, int timeoutMs, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start process '{psi.FileName}'.");

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(Math.Max(500, timeoutMs));

        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            timedOut = true;
            KillProcessTreeBestEffort(process);
        }
        catch (OperationCanceledException)
        {
            KillProcessTreeBestEffort(process);
            throw;
        }

        var stdout = await WaitStreamBestEffortAsync(stdoutTask).ConfigureAwait(false);
        var stderr = await WaitStreamBestEffortAsync(stderrTask).ConfigureAwait(false);
        sw.Stop();

        var exitCode = -1;
        if (!timedOut)
        {
            try { exitCode = process.ExitCode; } catch { exitCode = -1; }
        }

        return new ProcessRunOutcome(exitCode, stdout, stderr, timedOut, sw.ElapsedMilliseconds);
    }

    private static async Task<string> WaitStreamBestEffortAsync(Task<string> streamTask)
    {
        try
        {
            return await streamTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch
        {
            return string.Empty;
        }
    }

    internal static void KillProcessTreeBestEffort(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Best-effort process cleanup.
        }
    }

    internal static void DeleteDirectoryBestEffort(string dir)
    {
        for (var i = 0; i < 3; i++)
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }

                return;
            }
            catch
            {
                if (i < 2) Thread.Sleep(40);
            }
        }
    }

    private static (bool Matched, int Passed, int Total) ParsePassCount(string output)
    {
        var matches = PassCountRegex().Matches(output);
        if (matches.Count == 0)
        {
            return (false, 0, 0);
        }

        var last = matches[^1];
        if (int.TryParse(last.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var passed)
            && int.TryParse(last.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var total)
            && total > 0)
        {
            return (true, Math.Clamp(passed, 0, total), total);
        }

        return (false, 0, 0);
    }

    private static string CombineOutputs(string stdout, string stderr)
    {
        if (string.IsNullOrWhiteSpace(stdout)) return stderr.Trim();
        if (string.IsNullOrWhiteSpace(stderr)) return stdout.Trim();
        return $"{stdout.Trim()}\n{stderr.Trim()}";
    }

    private sealed record SearchReplaceBlock(string Search, string Replace);

    private static List<SearchReplaceBlock> ParseSearchReplaceBlocks(string text)
    {
        var lines = text.Split('\n');
        var blocks = new List<SearchReplaceBlock>();
        var state = 0; // 0=idle, 1=search, 2=replace
        var searchLines = new List<string>();
        var replaceLines = new List<string>();

        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimEnd('\r');
            var trimmed = line.Trim();

            if (state == 0)
            {
                if (SearchMarkerRegex().IsMatch(trimmed))
                {
                    state = 1;
                    searchLines.Clear();
                    replaceLines.Clear();
                }
            }
            else if (state == 1)
            {
                if (DividerMarkerRegex().IsMatch(trimmed))
                {
                    state = 2;
                }
                else
                {
                    searchLines.Add(line);
                }
            }
            else if (state == 2)
            {
                if (ReplaceMarkerRegex().IsMatch(trimmed))
                {
                    blocks.Add(new SearchReplaceBlock(string.Join('\n', searchLines), string.Join('\n', replaceLines)));
                    state = 0;
                }
                else
                {
                    replaceLines.Add(line);
                }
            }
        }

        return blocks;
    }

    private static (string Patched, int MatchedCount) ApplySearchReplaceBlocks(string code, List<SearchReplaceBlock> blocks)
    {
        var working = code;
        var matched = 0;

        foreach (var block in blocks)
        {
            if (string.IsNullOrEmpty(block.Search))
            {
                if (string.IsNullOrWhiteSpace(working))
                {
                    working = block.Replace;
                    matched++;
                }

                continue;
            }

            // 1. Exact line-sequence match.
            var workingLines = working.Split('\n').ToList();
            var searchLines = block.Search.Split('\n');
            var replaceLines = block.Replace.Split('\n');

            var idx = FindLineSequenceIndex(workingLines, searchLines, trimmedFallback: false);
            if (idx >= 0)
            {
                workingLines.RemoveRange(idx, searchLines.Length);
                workingLines.InsertRange(idx, replaceLines);
                working = string.Join('\n', workingLines);
                matched++;
                continue;
            }

            // 2. Exact substring match.
            var subIdx = working.IndexOf(block.Search, StringComparison.Ordinal);
            if (subIdx >= 0)
            {
                working = string.Concat(working.AsSpan(0, subIdx), block.Replace, working.AsSpan(subIdx + block.Search.Length));
                matched++;
                continue;
            }

            // 3. Whitespace-trimmed line sequence fallback.
            idx = FindLineSequenceIndex(workingLines, searchLines, trimmedFallback: true);
            if (idx >= 0)
            {
                workingLines.RemoveRange(idx, searchLines.Length);
                workingLines.InsertRange(idx, replaceLines);
                working = string.Join('\n', workingLines);
                matched++;
                continue;
            }

            // 4. Trimmed-edge search lines fallback (in case leading/trailing blank lines were added around SEARCH).
            var trimmedSearch = TrimEdgeEmptyLines(searchLines);
            if (trimmedSearch.Length > 0 && trimmedSearch.Length != searchLines.Length)
            {
                idx = FindLineSequenceIndex(workingLines, trimmedSearch, trimmedFallback: true);
                if (idx >= 0)
                {
                    workingLines.RemoveRange(idx, trimmedSearch.Length);
                    workingLines.InsertRange(idx, replaceLines);
                    working = string.Join('\n', workingLines);
                    matched++;
                }
            }
        }

        return (working, matched);
    }

    private static int FindLineSequenceIndex(List<string> haystack, string[] needle, bool trimmedFallback)
    {
        if (needle.Length == 0 || needle.Length > haystack.Count)
        {
            return -1;
        }

        for (var i = 0; i <= haystack.Count - needle.Length; i++)
        {
            var match = true;
            for (var j = 0; j < needle.Length; j++)
            {
                var ok = trimmedFallback
                    ? string.Equals(haystack[i + j].Trim(), needle[j].Trim(), StringComparison.Ordinal)
                    : string.Equals(haystack[i + j], needle[j], StringComparison.Ordinal);
                if (!ok)
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                return i;
            }
        }

        return -1;
    }

    private static string[] TrimEdgeEmptyLines(string[] lines)
    {
        var start = 0;
        var end = lines.Length - 1;
        while (start <= end && string.IsNullOrWhiteSpace(lines[start])) start++;
        while (end >= start && string.IsNullOrWhiteSpace(lines[end])) end--;
        return start > end ? [] : lines[start..(end + 1)];
    }

    private static string NormalizeLineEndings(string value)
        => value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static bool IsKnownCodeFenceLanguage(string lang) => lang.Trim().ToLowerInvariant() switch
    {
        "python" or "py" or "javascript" or "js" or "mjs" or "csharp" or "cs" or "c#" or "rust" or "rs" or "cpp" or "c++" or "hpp" or "h" => true,
        _ => false
    };

    private static bool IsNonCodeFenceLanguage(string lang) => lang.Trim().ToLowerInvariant() switch
    {
        "diff" or "patch" or "txt" or "text" or "console" or "output" or "bash" or "sh" or "shell" or "json" or "markdown" or "md" => true,
        _ => false
    };

    private static string BuildSystemPrompt(CodeHybridTaskSpec task)
    {
        if (string.Equals(task.Mode, "edit", StringComparison.OrdinalIgnoreCase))
        {
            return "You are an expert systems and algorithms engineer. "
                   + "Carefully fix every bug in the provided file while strictly preserving all public types, signatures, namespaces, and exports. "
                   + "Respond with either Aider-style <<<<<<< SEARCH / ======= / >>>>>>> REPLACE edit blocks OR the complete updated file inside a single fenced code block. "
                   + "Do not include unrelated prose.";
        }

        return "You are an expert competitive and systems programmer. "
               + "Implement the complete specification cleanly inside a single fenced code block with all required exports/signatures and optimal asymptotic complexity.";
    }

    private static string BuildInitialUserPrompt(CodeHybridTaskSpec task)
    {
        var fenceLang = FenceLanguageFor(task.Language);
        var sb = new StringBuilder();
        sb.AppendLine($"Task ID: {task.Id} — {task.Title}");
        sb.AppendLine($"Mode: {task.Mode} | Language: {task.Language} | Target File: `{task.CandidateFileName}`");
        sb.AppendLine();
        sb.AppendLine("## Specification");
        sb.AppendLine(task.Specification);
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(task.StarterCode))
        {
            sb.AppendLine($"## Starter Code (`{task.CandidateFileName}`)");
            sb.AppendLine($"```{fenceLang}");
            sb.AppendLine(task.StarterCode.TrimEnd());
            sb.AppendLine("```");
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(task.PublicTests))
        {
            sb.AppendLine("## Public Tests");
            sb.AppendLine($"```{fenceLang}");
            sb.AppendLine(task.PublicTests.TrimEnd());
            sb.AppendLine("```");
            sb.AppendLine();
        }

        if (string.Equals(task.Mode, "edit", StringComparison.OrdinalIgnoreCase))
        {
            sb.AppendLine($"Return EITHER Aider-style `<<<<<<< SEARCH` / `=======` / `>>>>>>> REPLACE` blocks against `{task.CandidateFileName}`, OR the complete updated `{task.CandidateFileName}` inside a single ```{fenceLang} fenced code block.");
        }
        else
        {
            sb.AppendLine($"Return the complete `{task.CandidateFileName}` implementation inside a single ```{fenceLang} fenced code block.");
        }

        return sb.ToString();
    }

    private static string BuildRepairUserPrompt(CodeHybridTaskSpec task, string currentCode, CodeExecutionResult exec)
    {
        var fenceLang = FenceLanguageFor(task.Language);
        var feedback = EvaluatorChatSupport.Truncate(exec.Output, RepairFeedbackMaxChars);
        var sb = new StringBuilder();
        sb.AppendLine($"Attempt 1 did NOT pass all verification tests for `{task.CandidateFileName}`.");
        sb.AppendLine($"Result: Compiled={exec.Compiled}, Passed={exec.PassedTests}/{exec.TotalTests}, ExitCode={exec.ExitCode}, TimedOut={exec.TimedOut} ({exec.Diagnostic})");
        sb.AppendLine();
        sb.AppendLine("## Compiler / Test Failure Output");
        sb.AppendLine("```text");
        sb.AppendLine(string.IsNullOrWhiteSpace(feedback) ? "(no output)" : feedback);
        sb.AppendLine("```");
        sb.AppendLine();
        sb.AppendLine($"## Current `{task.CandidateFileName}`");
        sb.AppendLine($"```{fenceLang}");
        sb.AppendLine(currentCode.TrimEnd());
        sb.AppendLine("```");
        sb.AppendLine();
        sb.AppendLine($"Fix the remaining failure cleanly. Return either Aider-style `<<<<<<< SEARCH` / `=======` / `>>>>>>> REPLACE` blocks against the current `{task.CandidateFileName}` above, OR the complete corrected file inside a single ```{fenceLang} fenced code block.");
        return sb.ToString();
    }

    private static string FenceLanguageFor(string? language) => (language ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "python" => "python",
        "javascript" or "js" => "javascript",
        "csharp" or "c#" or "cs" => "csharp",
        "rust" or "rs" => "rust",
        "cpp" or "c++" => "cpp",
        _ => string.Empty
    };

    [GeneratedRegex(@"PASS_COUNT=(\d+)/(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex PassCountRegex();

    [GeneratedRegex(@"^(?:<{5,9}(?:\s+\S.*)?|-{5,9}(?:\s+(?:SEARCH|ORIGINAL))?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SearchMarkerRegex();

    [GeneratedRegex(@"^={5,9}$", RegexOptions.CultureInvariant)]
    private static partial Regex DividerMarkerRegex();

    [GeneratedRegex(@"^(?:>{5,9}(?:\s+\S.*)?|\+{5,9}(?:\s+REPLACE)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReplaceMarkerRegex();

    [GeneratedRegex(@"^```[a-zA-Z0-9_+#-]*\r?\n", RegexOptions.CultureInvariant)]
    private static partial Regex UnclosedFencePrefixRegex();
}
