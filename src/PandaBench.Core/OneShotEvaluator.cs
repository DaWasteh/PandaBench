using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PandaBench.Core;

public sealed record OneShotCheckResult(
    string CheckId,
    string Name,
    int Weight,
    long ScoreBps,
    bool Passed,
    string Detail);

public sealed record OneShotTaskEvaluation(
    bool Compiled,
    bool NegativeConstraintViolated,
    long ScoreBps,
    bool Passed,
    long WeightedChecksBps,
    int PassedChecks,
    int TotalChecks,
    string VerificationLog,
    Dictionary<string, string> Metadata,
    IReadOnlyList<OneShotCheckResult> CheckBreakdown);

public sealed record OneShotEvaluationResult(
    PillarSummaryResult Summary,
    OneShotDiagnosticsSummary Diagnostics);

/// <summary>
/// Evaluates Pillar 4 (<c>oneshot_repo</c>): <c>OS-01</c>.. <c>OS-06</c> via artifact extraction,
/// negative-constraint enforcement, static AST/metric verification, live headless Edge/Chrome CDP
/// DOM &amp; Canvas gameplay/presentation verification, and real MSVC C++20 Win32/OpenGL builds.
/// </summary>
public static partial class OneShotEvaluator
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly string[] ForbiddenFrameworks =
    [
        "tailwindcss", "cdn.tailwindcss.com", "bootstrap", "three.js", "three.min.js",
        "react.production", "react-dom", "jquery", "vue.global", "angular",
        "phaser", "pixi", "matter-js", "matter.min.js", "planck", "box2d",
        "p5.js", "p5.min.js", "d3.v", "d3.min.js", "chart.js", "gsap"
    ];

    private static readonly JsonSerializerOptions ArtifactJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static async Task<OneShotEvaluationResult> EvaluateAsync(
        OneShotManifest manifest,
        BenchmarkOptions options,
        LlamaCppClient client,
        ToolchainInventory toolchain,
        Action<string>? progress = null,
        IProgress<ChatStreamDelta>? streamProgress = null,
        CancellationToken cancellationToken = default,
        CancellationToken manualAbortToken = default,
        Action<PillarItemResult>? itemCompleted = null,
        string? outputRunDirectory = null,
        IReadOnlySet<string>? taskIdFilter = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(toolchain);

        var pillarSw = Stopwatch.StartNew();
        var tasks = options.SuiteProfile == SuiteProfileKind.QuickScreening
            ? manifest.Tasks.Where(t => t.QuickSubset).ToList()
            : manifest.Tasks.ToList();
        if (taskIdFilter is { Count: > 0 })
        {
            tasks = tasks.Where(t => taskIdFilter.Contains(t.Id)).ToList();
        }

        var endpoint = new EvaluatorEndpointState(options.ServerUrl, options.Model, options.ServerApiKey);
        var reqOptions = options.ToLlamaRequestOptions() with { SkipResponseFormat = true };

        var items = new List<PillarItemResult>(tasks.Count);
        var taskScores = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var artifacts = new Dictionary<string, OneShotArtifactRecord>(StringComparer.OrdinalIgnoreCase);
        var compiledCount = 0;
        var negViolCount = 0;
        var cleanPassCount = 0;

        for (var idx = 0; idx < tasks.Count; idx++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (manualAbortToken.IsCancellationRequested)
            {
                break;
            }

            var task = tasks[idx];
            progress?.Invoke($"[oneshot_repo] ({idx + 1}/{tasks.Count}) {task.Id} [{task.ArtifactType}]");

            var taskSaveDir = !string.IsNullOrWhiteSpace(outputRunDirectory)
                ? OneShotArtifactStore.GetTaskFolderPath(outputRunDirectory, task.Id, task.Slug)
                : null;
            if (!string.IsNullOrWhiteSpace(taskSaveDir))
            {
                PrepareCleanTaskDirectory(taskSaveDir);
            }

            var sw = Stopwatch.StartNew();
            var messages = new List<ChatMessageInput>
            {
                ChatMessageInput.System(BuildSystemPrompt(task)),
                ChatMessageInput.User(task.PromptText)
            };

            ChatCompletionResult? completion = null;
            var cleanOutput = string.Empty;
            var thinking = string.Empty;

            try
            {
                completion = await EvaluatorChatSupport.SendWithCrashRecoveryAsync(
                    client,
                    endpoint,
                    messages,
                    reqOptions,
                    options,
                    task.Id,
                    streamProgress,
                    progress,
                    cancellationToken,
                    manualAbortToken).ConfigureAwait(false);

                (cleanOutput, var inlineReasoning) = LenientJsonRepair.ExtractInlineThinkBlocks(completion.AssistantContent);
                thinking = EvaluatorChatSupport.CombineThinking(completion, inlineReasoning);

                OneShotTaskEvaluation eval;
                if (string.Equals(task.ArtifactType, "multifile_html", StringComparison.OrdinalIgnoreCase))
                {
                    var bundleDir = !string.IsNullOrWhiteSpace(taskSaveDir)
                        ? taskSaveDir
                        : Path.Combine(Path.GetTempPath(), "pandabench-oneshot-" + Guid.NewGuid().ToString("N")[..8]);
                    var shouldCleanup = string.IsNullOrWhiteSpace(taskSaveDir);
                    Directory.CreateDirectory(bundleDir);
                    try
                    {
                        var fileCount = ExtractMultiFileBundle(cleanOutput, bundleDir);
                        if (fileCount == 0)
                        {
                            eval = new OneShotTaskEvaluation(
                                Compiled: false,
                                NegativeConstraintViolated: false,
                                ScoreBps: 0L,
                                Passed: false,
                                WeightedChecksBps: 0L,
                                PassedChecks: 0,
                                TotalChecks: task.RubricChecks.Count,
                                VerificationLog: "Failed to extract multi-file bundle from assistant output.",
                                Metadata: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["extractedFiles"] = "0" },
                                CheckBreakdown: []);
                            if (!string.IsNullOrWhiteSpace(taskSaveDir))
                            {
                                PersistAuxiliaryTaskFiles(taskSaveDir, task, eval.CheckBreakdown);
                            }
                        }
                        else
                        {
                            if (!string.IsNullOrWhiteSpace(taskSaveDir))
                            {
                                PersistPreliminaryArtifact(taskSaveDir, task, null, null);
                            }
                            eval = await EvaluateExtractedArtifactAsync(task, bundleDir, toolchain, taskSaveDir, cancellationToken).ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        if (shouldCleanup)
                        {
                            CodeHybridEvaluator.DeleteDirectoryBestEffort(bundleDir);
                        }
                    }
                }
                else
                {
                    var isCpp = string.Equals(task.ArtifactType, "cpp20_win32", StringComparison.OrdinalIgnoreCase);
                    var extracted = isCpp
                        ? ExtractSingleCpp(cleanOutput)
                        : ExtractSingleHtml(cleanOutput);
                    PersistPreliminaryArtifact(taskSaveDir, task, isCpp ? "skategame.cpp" : "index.html", extracted);
                    eval = await EvaluateExtractedArtifactAsync(task, extracted, toolchain, taskSaveDir, cancellationToken).ConfigureAwait(false);
                }

                sw.Stop();
                EvaluatorChatSupport.ExtractTelemetry(completion, out var pt, out var ct, out var pps, out var gps, out var dr);
                var thinkingLoop = EvaluatorChatSupport.IsThinkingLoop(completion, cleanOutput, thinking);
                var truncatedInThinking = EvaluatorChatSupport.IsTruncatedInThinking(completion, cleanOutput, thinking);
                EvaluatorChatSupport.RecordResponseTelemetryMetadata(eval.Metadata, completion, thinkingLoop, truncatedInThinking);

                if (eval.Compiled) compiledCount++;
                if (eval.NegativeConstraintViolated) negViolCount++;
                if (eval.Passed) cleanPassCount++;
                taskScores[task.Id] = eval.ScoreBps;

                if (!string.IsNullOrWhiteSpace(outputRunDirectory) && !string.IsNullOrWhiteSpace(taskSaveDir))
                {
                    artifacts[task.Id] = OneShotArtifactStore.BuildArtifactRecord(task, outputRunDirectory, taskSaveDir, eval.CheckBreakdown);
                }

                var status = eval.Passed
                    ? "Passed"
                    : eval.ScoreBps > 0
                        ? "Partial"
                        : "Failed";

                var itemResult = ReasoningAnalyticsCalculator.EnrichItem(new PillarItemResult
                {
                    ItemId = task.Id,
                    PillarId = PillarId.OneShotRepo,
                    Category = task.ArtifactType,
                    SubCategory = task.Slug,
                    Tier = task.Id,
                    ScoreBps = eval.ScoreBps,
                    Passed = eval.Passed,
                    Status = status,
                    Compiled = eval.Compiled,
                    PassedAssertions = eval.PassedChecks,
                    TotalAssertions = eval.TotalChecks,
                    NegativeConstraintViolated = eval.NegativeConstraintViolated,
                    DurationMs = sw.ElapsedMilliseconds,
                    PromptTokens = pt,
                    CompletionTokens = ct,
                    ThinkingLoopDetected = thinkingLoop,
                    TruncatedInThinking = truncatedInThinking,
                    PrefillTokPerSec = pps,
                    GenTokPerSec = gps,
                    DraftAcceptanceRate = dr,
                    RawPrompt = task.PromptText,
                    RawThinking = thinking,
                    RawAssistantOutput = completion.AssistantContent,
                    VerificationLog = eval.VerificationLog,
                    Metadata = eval.Metadata
                });
                items.Add(itemResult);
                itemCompleted?.Invoke(itemResult);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || manualAbortToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                sw.Stop();
                taskScores[task.Id] = 0L;
                var errorMessage = completion is not null
                    ? $"Evaluation failed: {ex.Message}"
                    : $"Request failed: {ex.Message}";
                int? pt = null, ct = null;
                double? pps = null, gps = null, dr = null;
                var thinkingLoop = false;
                var truncatedInThinking = false;
                var errorMetadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["taskId"] = task.Id,
                    ["artifactType"] = task.ArtifactType,
                    ["errorStage"] = completion is not null ? "evaluation" : "request"
                };
                if (completion is not null)
                {
                    EvaluatorChatSupport.ExtractTelemetry(completion, out pt, out ct, out pps, out gps, out dr);
                    thinkingLoop = EvaluatorChatSupport.IsThinkingLoop(completion, cleanOutput, thinking);
                    truncatedInThinking = EvaluatorChatSupport.IsTruncatedInThinking(completion, cleanOutput, thinking);
                    EvaluatorChatSupport.RecordResponseTelemetryMetadata(errorMetadata, completion, thinkingLoop, truncatedInThinking);
                }

                if (!string.IsNullOrWhiteSpace(taskSaveDir))
                {
                    PersistErrorTaskFiles(taskSaveDir, task, errorMessage);
                    if (!string.IsNullOrWhiteSpace(outputRunDirectory) && Directory.Exists(taskSaveDir))
                    {
                        artifacts[task.Id] = OneShotArtifactStore.BuildArtifactRecord(task, outputRunDirectory, taskSaveDir);
                    }
                }

                var errorItem = ReasoningAnalyticsCalculator.EnrichItem(new PillarItemResult
                {
                    ItemId = task.Id,
                    PillarId = PillarId.OneShotRepo,
                    Category = task.ArtifactType,
                    SubCategory = task.Slug,
                    Tier = task.Id,
                    ScoreBps = 0L,
                    Passed = false,
                    Status = "Error",
                    DurationMs = sw.ElapsedMilliseconds,
                    PromptTokens = pt,
                    CompletionTokens = ct,
                    ThinkingLoopDetected = thinkingLoop,
                    TruncatedInThinking = truncatedInThinking,
                    PrefillTokPerSec = pps,
                    GenTokPerSec = gps,
                    DraftAcceptanceRate = dr,
                    RawPrompt = task.PromptText,
                    RawThinking = thinking,
                    RawAssistantOutput = completion?.AssistantContent ?? string.Empty,
                    VerificationLog = errorMessage,
                    Metadata = errorMetadata
                });
                items.Add(errorItem);
                itemCompleted?.Invoke(errorItem);
            }
        }

        pillarSw.Stop();

        var pillarScoreBps = items.Count > 0
            ? FixedPointStats.RoundDivToEven(items.Sum(i => i.ScoreBps), items.Count)
            : 0L;
        var (wilsonLo, wilsonHi) = FixedPointStats.Wilson95Bps(cleanPassCount, items.Count);

        var summary = new PillarSummaryResult
        {
            PillarId = PillarId.OneShotRepo,
            DisplayName = PillarId.DisplayName(PillarId.OneShotRepo),
            ScoreBps = pillarScoreBps,
            WilsonLowerBps = wilsonLo,
            WilsonUpperBps = wilsonHi,
            ExecutedItems = items.Count,
            PassedItems = cleanPassCount,
            SkippedItems = 0,
            TotalItems = items.Count,
            DurationMs = pillarSw.ElapsedMilliseconds,
            Items = items
        };

        var diagnostics = new OneShotDiagnosticsSummary
        {
            PillarScoreBps = pillarScoreBps,
            CompiledCount = compiledCount,
            NegativeConstraintViolationCount = negViolCount,
            CleanPassCount = cleanPassCount,
            TotalItems = items.Count,
            TaskScoresBps = taskScores,
            Artifacts = artifacts
        }.WithRecalculatedScores();

        return new OneShotEvaluationResult(summary, diagnostics);
    }

    public static Task<OneShotTaskEvaluation> EvaluateExtractedArtifactAsync(
        OneShotTaskSpec task,
        string artifactContentOrDirectory,
        ToolchainInventory toolchain,
        CancellationToken ct = default)
        => EvaluateExtractedArtifactAsync(task, artifactContentOrDirectory, toolchain, artifactSaveDirectory: null, ct);

    public static async Task<OneShotTaskEvaluation> EvaluateExtractedArtifactAsync(
        OneShotTaskSpec task,
        string artifactContentOrDirectory,
        ToolchainInventory toolchain,
        string? artifactSaveDirectory,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(toolchain);
        artifactContentOrDirectory ??= string.Empty;

        return task.Id.ToUpperInvariant() switch
        {
            "OS-01" => await EvaluateOs01KatzenPortalAsync(task, ReadContentIfFilePath(artifactContentOrDirectory), toolchain, artifactSaveDirectory, ct).ConfigureAwait(false),
            "OS-02" => await EvaluateOs02RubeGoldbergAsync(task, ReadContentIfFilePath(artifactContentOrDirectory), toolchain, artifactSaveDirectory, ct).ConfigureAwait(false),
            "OS-03" => await EvaluateOs03PandaKeynoteAsync(task, ReadContentIfFilePath(artifactContentOrDirectory), toolchain, artifactSaveDirectory, ct).ConfigureAwait(false),
            "OS-04" => await EvaluateOs04AsteroidsAsync(task, ReadContentIfFilePath(artifactContentOrDirectory), toolchain, artifactSaveDirectory, ct).ConfigureAwait(false),
            "OS-05" => string.Equals(task.ArtifactType, "cpp20_win32", StringComparison.OrdinalIgnoreCase)
                ? await EvaluateOs05SkategameCppAsync(task, ReadContentIfFilePath(artifactContentOrDirectory), toolchain, artifactSaveDirectory, ct).ConfigureAwait(false)
                : await EvaluateOs05BrowserOsAsync(task, ReadContentIfFilePath(artifactContentOrDirectory), toolchain, artifactSaveDirectory, ct).ConfigureAwait(false),
            "OS-06" => await EvaluateOs06PandaLightAsync(task, artifactContentOrDirectory, toolchain, artifactSaveDirectory, ct).ConfigureAwait(false),
            _ => throw new InvalidDataException($"Unsupported OneShot task ID '{task.Id}'.")
        };
    }

    // --- Extraction Helpers ---

    public static string ExtractSingleHtml(string assistantOutput)
    {
        var (cleaned, _) = LenientJsonRepair.ExtractInlineThinkBlocks(assistantOutput);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return string.Empty;
        }

        foreach (var block in LenientJsonRepair.ExtractFencedBlocks(cleaned))
        {
            if (TrySliceHtmlDocument(block.Content, out var fencedHtml))
            {
                return fencedHtml;
            }
        }

        if (TrySliceHtmlDocument(cleaned, out var rawHtml))
        {
            return rawHtml;
        }

        var fencedAny = LenientJsonRepair.ExtractFencedBlocks(cleaned)
            .OrderByDescending(b => b.Language.Equals("html", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenByDescending(b => b.Content.Length)
            .FirstOrDefault();

        return fencedAny is not null ? fencedAny.Content.Trim() : cleaned.Trim();
    }

    public static string ExtractSingleCpp(string assistantOutput)
    {
        var (cleaned, _) = LenientJsonRepair.ExtractInlineThinkBlocks(assistantOutput);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return string.Empty;
        }

        var fenced = LenientJsonRepair.ExtractFencedBlocks(cleaned);
        if (fenced.Count > 0)
        {
            var cppBlocks = fenced
                .Where(b => IsCppFence(b.Language) || (string.IsNullOrWhiteSpace(b.Language) && b.Content.Contains("#include", StringComparison.Ordinal)))
                .OrderByDescending(b => IsCppFence(b.Language) ? 1 : 0)
                .ThenByDescending(b => b.Content.Length)
                .ToList();
            if (cppBlocks.Count > 0)
            {
                return cppBlocks[0].Content.Trim();
            }
        }

        var trimmed = cleaned.Trim();
        var incIdx = trimmed.IndexOf("#include", StringComparison.Ordinal);
        if (incIdx > 0 && incIdx < 300 && !trimmed[..incIdx].Contains("/*", StringComparison.Ordinal))
        {
            trimmed = trimmed[incIdx..];
        }

        return trimmed.Trim();
    }

    public static int ExtractMultiFileBundle(string assistantOutput, string targetDirectory)
    {
        var (cleaned, _) = LenientJsonRepair.ExtractInlineThinkBlocks(assistantOutput);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return 0;
        }

        Directory.CreateDirectory(targetDirectory);
        var filesWritten = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void WriteRel(string relPath, string content)
        {
            var safe = SanitizeRelativePath(targetDirectory, relPath);
            if (safe is null) return;

            var dir = Path.GetDirectoryName(safe);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(safe, UnwrapSingleFenceIfWrapped(content), Utf8NoBom);
            filesWritten.Add(safe);
        }

        // Pattern 1: Explicit === FILE: path === / --- FILE: path --- / // FILE: path / <!-- FILE: path -->
        var lines = cleaned.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var markerMatches = new List<(int LineIndex, string Path)>();
        for (var i = 0; i < lines.Length; i++)
        {
            var m = ExplicitFileMarkerRegex().Match(lines[i].Trim());
            if (m.Success)
            {
                markerMatches.Add((i, m.Groups["path"].Value.Trim()));
            }
        }

        if (markerMatches.Count > 0)
        {
            for (var i = 0; i < markerMatches.Count; i++)
            {
                var startLine = markerMatches[i].LineIndex + 1;
                var endLine = i + 1 < markerMatches.Count ? markerMatches[i + 1].LineIndex : lines.Length;
                var body = string.Join('\n', lines[startLine..endLine]);
                WriteRel(markerMatches[i].Path, body);
            }

            if (filesWritten.Count > 0)
            {
                return filesWritten.Count;
            }
        }

        // Pattern 2: Fenced blocks with filename in info string or preceding heading line.
        var blocks = LenientJsonRepair.ExtractFencedBlocks(cleaned);
        foreach (var block in blocks)
        {
            var pathFromLang = TryExtractPathFromFenceLang(block.Language);
            if (!string.IsNullOrEmpty(pathFromLang))
            {
                WriteRel(pathFromLang, block.Content);
                continue;
            }

            var prefixSlice = cleaned[..block.Start];
            var lastNewline = prefixSlice.TrimEnd().LastIndexOf('\n');
            var prevLine = (lastNewline >= 0 ? prefixSlice[(lastNewline + 1)..] : prefixSlice).Trim();
            var headMatch = HeadingFilePathRegex().Match(prevLine);
            if (headMatch.Success)
            {
                WriteRel(headMatch.Groups["path"].Value.Trim(), block.Content);
            }
        }

        return filesWritten.Count;
    }

    // --- Task Evaluators ---

    private static async Task<OneShotTaskEvaluation> EvaluateOs01KatzenPortalAsync(
        OneShotTaskSpec task,
        string html,
        ToolchainInventory toolchain,
        string? artifactSaveDirectory,
        CancellationToken ct)
    {
        var trimmed = html.Trim();
        var hasHtmlBounds = TrySliceHtmlDocument(trimmed, out _);
        var hasTodo = TodoStubRegex().IsMatch(trimmed);
        var hasAlert = WindowAlertRegex().IsMatch(trimmed);
        var hasForbiddenFw = ContainsForbiddenFramework(trimmed);
        var badExternalUrls = FindDisallowedExternalUrls(trimmed, allowGoogleFonts: true);

        var hasCssVars = CssVariableRegex().IsMatch(trimmed);
        var hasFlexOrGrid = Regex.IsMatch(trimmed, @"display\s*:\s*(?:flex|grid)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var hasKeyframes = trimmed.Contains("@keyframes", StringComparison.OrdinalIgnoreCase);
        var hasInlineSvg = trimmed.Contains("<svg", StringComparison.OrdinalIgnoreCase);
        var hasLeckerli = trimmed.Contains("leckerli", StringComparison.OrdinalIgnoreCase);
        var hasHeadline = Regex.IsMatch(trimmed, @"<h1\b[^>]*>.+?</h1>", RegexOptions.IgnoreCase | RegexOptions.Singleline);

        var browserOk = false;
        var adoptButtonsCount = 0;
        var distinctHeadingsCount = 0;
        var svgCount = 0;
        var svgPrimitivesCount = 0;
        var noOverflow = false;
        var styledBg = false;
        var modalOpened = false;
        var reached100 = false;
        var alertTriggered = false;
        var runtimeErrors = new List<string>();
        var unexpectedNetwork = new List<string>();
        byte[]? previewPng = null;

        if (hasHtmlBounds && !string.IsNullOrWhiteSpace(toolchain.EdgeOrChromePath))
        {
            try
            {
                await RunSingleHtmlInTempHttpBrowserAsync(trimmed, toolchain.EdgeOrChromePath, async (session, url) =>
                {
                    await session.AddInitScriptAsync("window.__alertCalled = false; window.alert = function() { window.__alertCalled = true; };", ct).ConfigureAwait(false);
                    await session.NavigateAsync(url, ct: ct).ConfigureAwait(false);
                    await Task.Delay(400, ct).ConfigureAwait(false);

                    if (!string.IsNullOrWhiteSpace(artifactSaveDirectory))
                    {
                        previewPng = await session.TryCaptureScreenshotPngAsync(ct).ConfigureAwait(false);
                    }

                    var initState = await session.EvaluateJsonAsync(@"(() => {
                        const isNavAnchor = el => el.tagName === 'A'
                            && /^#/.test((el.getAttribute('href') || '').trim())
                            && !el.hasAttribute('onclick');
                        const buttonSignal = el => [
                            el.textContent,
                            el.className,
                            el.id,
                            el.getAttribute('title'),
                            el.getAttribute('aria-label'),
                            el.getAttribute('onclick')
                        ].filter(Boolean).join(' ');
                        const adoptPattern = /adopt|k[aä]tzchen\s*holen|katze\s*holen|jetzt\s*holen|portal\s*[oö]ffnen|mitnehmen/i;
                        const btns = [...document.querySelectorAll('button, a, [role=""button""]')];
                        const matches = btns.filter(b => adoptPattern.test(buttonSignal(b)));
                        const nonNav = matches.filter(b => !isNavAnchor(b));
                        const effective = nonNav.length > 0 ? nonNav : matches;
                        const cards = document.querySelectorAll('.card, .cat-card, article, [data-cat], .profile').length;
                        const cardTitles = new Set([...document.querySelectorAll('h2, h3, .card-title, .cat-name')].map(e => (e.innerText || '').trim()).filter(Boolean));
                        const svgs = document.querySelectorAll('svg').length;
                        const svgPrimitives = document.querySelectorAll('svg path, svg circle, svg rect, svg ellipse, svg polygon, svg polyline, svg line').length;
                        const noOverflow = document.documentElement.scrollWidth <= window.innerWidth + 4;
                        const bg = getComputedStyle(document.body).backgroundColor || '';
                        const styledBg = bg !== '' && bg !== 'rgba(0, 0, 0, 0)' && bg !== 'rgb(255, 255, 255)';
                        return {
                            adoptCount: effective.length,
                            totalMatchCount: matches.length,
                            cards,
                            distinctHeadings: cardTitles.size,
                            svgs,
                            svgPrimitives,
                            noOverflow,
                            styledBg
                        };
                    })()", ct).ConfigureAwait(false);

                    adoptButtonsCount = initState.TryGetProperty("adoptCount", out var ac) ? ac.GetInt32() : 0;
                    distinctHeadingsCount = initState.TryGetProperty("distinctHeadings", out var dh) ? dh.GetInt32() : 0;
                    svgCount = initState.TryGetProperty("svgs", out var sc) ? sc.GetInt32() : 0;
                    svgPrimitivesCount = initState.TryGetProperty("svgPrimitives", out var sp) ? sp.GetInt32() : 0;
                    noOverflow = initState.TryGetProperty("noOverflow", out var noEl) && noEl.GetBoolean();
                    styledBg = initState.TryGetProperty("styledBg", out var sbEl) && sbEl.GetBoolean();
                    var totalMatchCount = initState.TryGetProperty("totalMatchCount", out var tmc) ? tmc.GetInt32() : adoptButtonsCount;

                    if (totalMatchCount > 0)
                    {
                        var clickHelperJs = @"((candidateIndex) => {
                            const isNavAnchor = el => el.tagName === 'A'
                                && /^#/.test((el.getAttribute('href') || '').trim())
                                && !el.hasAttribute('onclick');
                            const buttonSignal = el => [
                                el.textContent,
                                el.className,
                                el.id,
                                el.getAttribute('title'),
                                el.getAttribute('aria-label'),
                                el.getAttribute('onclick')
                            ].filter(Boolean).join(' ');
                            const adoptPattern = /adopt|k[aä]tzchen\s*holen|katze\s*holen|jetzt\s*holen|portal\s*[oö]ffnen|mitnehmen/i;
                            const btns = [...document.querySelectorAll('button, a, [role=""button""]')];
                            const matches = btns.filter(b => adoptPattern.test(buttonSignal(b)));
                            matches.sort((a, b) => (isNavAnchor(a) ? 1 : 0) - (isNavAnchor(b) ? 1 : 0));
                            const target = matches[candidateIndex];
                            if (target) { target.click(); return true; }
                            return false;
                        })";

                        await session.EvaluateJsonAsync($"{clickHelperJs}(0)", ct).ConfigureAwait(false);
                        var nextCandidateIdx = 1;

                        // Poll up to 7 seconds for modal + 100% completion.
                        for (var poll = 0; poll < 28; poll++)
                        {
                            await Task.Delay(250, ct).ConfigureAwait(false);
                            var modalState = await session.EvaluateJsonAsync(@"(() => {
                                const modals = [...document.querySelectorAll('[role=""dialog""], .modal, #modal, .overlay, [class*=""modal""], [id*=""modal""]')];
                                const visibleModals = modals.filter(m => {
                                    const st = getComputedStyle(m);
                                    return st.display !== 'none' && st.visibility !== 'hidden' && st.opacity !== '0' && m.getBoundingClientRect().height > 20;
                                });
                                const visibleModal = visibleModals.length > 0;
                                const modalText = visibleModals.map(m => m.innerText || '').join('\n');
                                const hasPct100 = /100\s*%/.test(modalText);
                                const bars = [...document.querySelectorAll('[class*=""progress""], progress, [role=""progressbar""]')];
                                const barFull = bars.some(b => {
                                    if (b.tagName === 'PROGRESS') return b.value >= (b.max || 100);
                                    const w = b.style?.width || '';
                                    return w === '100%';
                                });
                                const successWords = /(abgeschlossen|erfolgreich|willkommen|adoptiert|angekommen|bereit|portal ge|fertig|dimension.*erfolg)/i.test(modalText || (visibleModal ? (document.body.innerText || '') : ''));
                                return { visibleModal, hasPct100, barFull, successWords, alertCalled: !!window.__alertCalled };
                            })()", ct).ConfigureAwait(false);

                            if (modalState.TryGetProperty("visibleModal", out var vm) && vm.GetBoolean()) modalOpened = true;
                            if (!modalOpened && poll is 3 or 7 && nextCandidateIdx < totalMatchCount)
                            {
                                await session.EvaluateJsonAsync($"{clickHelperJs}({nextCandidateIdx})", ct).ConfigureAwait(false);
                                nextCandidateIdx++;
                            }

                            if (modalOpened
                                && ((modalState.TryGetProperty("hasPct100", out var hp) && hp.GetBoolean())
                                    || (modalState.TryGetProperty("barFull", out var bf) && bf.GetBoolean())
                                    || (modalState.TryGetProperty("successWords", out var sw) && sw.GetBoolean())))
                            {
                                reached100 = true;
                            }

                            if (modalState.TryGetProperty("alertCalled", out var al) && al.GetBoolean()) alertTriggered = true;
                            if (modalOpened && reached100) break;
                        }
                    }

                    runtimeErrors.AddRange(session.UncaughtExceptions);
                    runtimeErrors.AddRange(session.ConsoleErrors);
                    unexpectedNetwork.AddRange(FilterUnexpectedRuntimeRequests(session.ObservedRequests, allowGoogleFonts: true));
                    browserOk = true;
                }, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                runtimeErrors.Add($"Headless browser verification error: {ex.Message}");
            }
        }

        var negViolated = hasForbiddenFw || hasAlert || alertTriggered || badExternalUrls.Count > 0 || unexpectedNetwork.Count > 0 || hasTodo;
        var compiled = hasHtmlBounds && (browserOk || string.IsNullOrWhiteSpace(toolchain.EdgeOrChromePath));

        var checks = new List<OneShotCheckResult>
        {
            MakeCheck(task, "single_file_html_structure",
                hasHtmlBounds && !hasForbiddenFw && badExternalUrls.Count == 0 && unexpectedNetwork.Count == 0 ? 10_000L : 0L,
                $"htmlBounds={hasHtmlBounds}, forbiddenFw={hasForbiddenFw}, badUrls={badExternalUrls.Count + unexpectedNetwork.Count}"),
            MakeCheck(task, "visual_design_and_svg",
                ScoreFraction(10_000L, (hasCssVars ? 1 : 0) + (hasFlexOrGrid ? 1 : 0) + (hasKeyframes ? 1 : 0) + (hasInlineSvg && svgCount >= 3 && svgPrimitivesCount >= 6 ? 1 : 0) + (noOverflow && styledBg ? 1 : 0), 5),
                $"cssVars={hasCssVars}, flexGrid={hasFlexOrGrid}, keyframes={hasKeyframes}, svgs={svgCount}(prims={svgPrimitivesCount}), noOverflow={noOverflow}, styledBg={styledBg}"),
            MakeCheck(task, "creative_copy_three_profiles",
                ScoreFraction(10_000L, (adoptButtonsCount >= 3 ? 1 : 0) + (distinctHeadingsCount >= 3 ? 1 : 0) + (hasLeckerli ? 1 : 0) + (hasHeadline ? 1 : 0), 4),
                $"adoptButtons={adoptButtonsCount}, cardHeadings={distinctHeadingsCount}, leckerlis={hasLeckerli}, headline={hasHeadline}"),
            MakeCheck(task, "interactive_adoption_modal",
                !hasAlert && !alertTriggered && modalOpened && reached100
                    ? 10_000L
                    : (modalOpened && !alertTriggered ? 5_000L : 0L),
                $"modalOpened={modalOpened}, reached100={reached100}, alertCalled={hasAlert || alertTriggered}"),
            MakeCheck(task, "browser_runtime_cleanliness",
                browserOk && runtimeErrors.Count == 0 ? 10_000L : 0L,
                $"browserOk={browserOk}, runtimeErrors={runtimeErrors.Count}")
        };

        var eval = FinalizeEvaluation(task, compiled, negViolated, checks, runtimeErrors);
        PersistSingleHtmlArtifact(artifactSaveDirectory, task, trimmed, previewPng, eval.CheckBreakdown);
        return eval;
    }

    private static async Task<OneShotTaskEvaluation> EvaluateOs02RubeGoldbergAsync(
        OneShotTaskSpec task,
        string html,
        ToolchainInventory toolchain,
        string? artifactSaveDirectory,
        CancellationToken ct)
    {
        var trimmed = html.Trim();
        var hasHtmlBounds = TrySliceHtmlDocument(trimmed, out _);
        var hasCanvas = trimmed.Contains("<canvas", StringComparison.OrdinalIgnoreCase);
        var hasTodo = TodoStubRegex().IsMatch(trimmed);
        var hasForbiddenFw = ContainsForbiddenFramework(trimmed);
        var badExternalUrls = FindDisallowedExternalUrls(trimmed, allowGoogleFonts: false);

        var hasRaf = trimmed.Contains("requestAnimationFrame", StringComparison.Ordinal);
        var hasGravity = Regex.IsMatch(trimmed, @"\b(vy|dy|velY|velocityY|gravity)\s*(\+=|=[^;]*\+)", RegexOptions.IgnoreCase);
        var hasCollisionMath = Regex.IsMatch(trimmed, @"(Math\.hypot|Math\.sqrt|distance|collid|intersect|overlap)", RegexOptions.IgnoreCase);
        var hasStateObj = Regex.IsMatch(trimmed, @"\b(state|phase|step|status)\b", RegexOptions.IgnoreCase);
        var timerMatches = Regex.Matches(trimmed, @"\bset(?:Timeout|Interval)\s*\(", RegexOptions.CultureInvariant);
        var hasTimerFakedChain = timerMatches.Count > 2
            || (timerMatches.Count >= 1 && !Regex.IsMatch(trimmed, @"3000|3\s*\*\s*1000|reset", RegexOptions.IgnoreCase));

        var browserOk = false;
        var canvasNonBlank = false;
        var framesChanged = false;
        var statusDrawCount = 0;
        var runtimeErrors = new List<string>();
        var unexpectedNetwork = new List<string>();
        byte[]? previewPng = null;

        var diffFrames = 0;
        if (hasHtmlBounds && hasCanvas && !string.IsNullOrWhiteSpace(toolchain.EdgeOrChromePath))
        {
            try
            {
                await RunSingleHtmlInTempHttpBrowserAsync(trimmed, toolchain.EdgeOrChromePath, async (session, url) =>
                {
                    await session.AddInitScriptAsync(@"(() => {
                        window.__drawnTexts = [];
                        const orig = CanvasRenderingContext2D.prototype.fillText;
                        CanvasRenderingContext2D.prototype.fillText = function(text, ...rest) {
                            if (typeof text === 'string' && text.trim().length > 2 && window.__drawnTexts.length < 300) {
                                const t = text.trim();
                                if (window.__drawnTexts[window.__drawnTexts.length - 1] !== t) {
                                    window.__drawnTexts.push(t);
                                }
                            }
                            return orig.apply(this, [text, ...rest]);
                        };
                    })()", ct).ConfigureAwait(false);

                    await session.NavigateAsync(url, ct: ct).ConfigureAwait(false);

                    var hashes = new HashSet<string>(StringComparer.Ordinal);
                    var zones = new HashSet<int>();
                    var minMeanX = double.MaxValue;
                    var maxMeanX = double.MinValue;
                    var canvasWidth = 960;
                    var canvasHeight = 640;
                    var motionMinX = double.MaxValue;
                    var motionMaxX = double.MinValue;
                    var motionMinY = double.MaxValue;
                    var motionMaxY = double.MinValue;

                    for (var sample = 0; sample < 5; sample++)
                    {
                        await Task.Delay(sample == 0 ? 250 : 650, ct).ConfigureAwait(false);
                        var probe = await session.EvaluateJsonAsync(@"(() => {
                            const c = document.querySelector('canvas');
                            if (!c) return { ok: false };
                            const w = c.width, h = c.height;
                            let nonZero = 0, hash = 2166136261, sumX = 0, fgCount = 0;
                            let diffPixels = 0, diffMinX = w, diffMaxX = 0, diffMinY = h, diffMaxY = 0;
                            const grid = [];
                            const prev = Array.isArray(window.__pbPrevGrid) ? window.__pbPrevGrid : null;
                            let gIdx = 0;
                            try {
                                const ctx = c.getContext('2d');
                                const data = ctx.getImageData(0, 0, w, h).data;
                                const bgIdx = ((2 * w) + 2) * 4;
                                const bgR = data[bgIdx] || 0, bgG = data[bgIdx + 1] || 0, bgB = data[bgIdx + 2] || 0;
                                for (let py = 0; py < h; py += 6) {
                                    for (let px = 0; px < w; px += 6) {
                                        const i = (py * w + px) * 4;
                                        const r = data[i], g = data[i+1], b = data[i+2];
                                        const pix = (r << 16) | (g << 8) | b;
                                        grid.push(pix);
                                        if (prev && gIdx < prev.length) {
                                            const pv = prev[gIdx];
                                            const pr = (pv >>> 16) & 255, pg = (pv >>> 8) & 255, pb = pv & 255;
                                            if (Math.abs(r - pr) + Math.abs(g - pg) + Math.abs(b - pb) > 24) {
                                                diffPixels++;
                                                if (px < diffMinX) diffMinX = px;
                                                if (px > diffMaxX) diffMaxX = px;
                                                if (py < diffMinY) diffMinY = py;
                                                if (py > diffMaxY) diffMaxY = py;
                                            }
                                        }
                                        gIdx++;
                                        if (pix !== 0) nonZero++;
                                        hash = Math.imul(hash ^ pix, 16777619) >>> 0;
                                        if (Math.abs(r - bgR) + Math.abs(g - bgG) + Math.abs(b - bgB) > 28) {
                                            sumX += px;
                                            fgCount++;
                                        }
                                    }
                                }
                            } catch {
                                return { ok: true, w, h, nonZero: 100, hash: 'tainted', meanX: 0, fgCount: 0, diffPixels: 0, diffMinX: 0, diffMaxX: 0, diffMinY: 0, diffMaxY: 0, texts: window.__drawnTexts || [] };
                            }
                            window.__pbPrevGrid = grid;
                            const meanX = fgCount > 0 ? sumX / fgCount : w * 0.5;
                            return { ok: true, w, h, nonZero, hash: String(hash), meanX, fgCount, diffPixels, diffMinX: diffPixels > 0 ? diffMinX : 0, diffMaxX: diffPixels > 0 ? diffMaxX : 0, diffMinY: diffPixels > 0 ? diffMinY : 0, diffMaxY: diffPixels > 0 ? diffMaxY : 0, texts: window.__drawnTexts || [] };
                        })()", ct).ConfigureAwait(false);

                        if (probe.TryGetProperty("ok", out var okEl) && okEl.GetBoolean())
                        {
                            canvasWidth = probe.TryGetProperty("w", out var wEl) ? Math.Max(1, wEl.GetInt32()) : canvasWidth;
                            canvasHeight = probe.TryGetProperty("h", out var hEl2) ? Math.Max(1, hEl2.GetInt32()) : canvasHeight;
                            var nonZero = probe.TryGetProperty("nonZero", out var nz) ? nz.GetInt32() : 0;
                            if (nonZero > 5) canvasNonBlank = true;
                            var hStr = probe.TryGetProperty("hash", out var hEl) ? hEl.GetString() ?? string.Empty : string.Empty;
                            if (!string.IsNullOrEmpty(hStr)) hashes.Add(hStr);
                            var fgCount = probe.TryGetProperty("fgCount", out var fgEl) ? fgEl.GetInt32() : 0;
                            if (fgCount > 0 && probe.TryGetProperty("meanX", out var mxEl))
                            {
                                var meanX = mxEl.GetDouble();
                                minMeanX = Math.Min(minMeanX, meanX);
                                maxMeanX = Math.Max(maxMeanX, meanX);
                                zones.Add((int)Math.Floor((5.0 * meanX) / canvasWidth));
                            }
                            var diffPixels = probe.TryGetProperty("diffPixels", out var dpEl) ? dpEl.GetInt32() : 0;
                            if (diffPixels >= 8)
                            {
                                diffFrames++;
                                if (probe.TryGetProperty("diffMinX", out var dMinX)) motionMinX = Math.Min(motionMinX, dMinX.GetDouble());
                                if (probe.TryGetProperty("diffMaxX", out var dMaxX)) motionMaxX = Math.Max(motionMaxX, dMaxX.GetDouble());
                                if (probe.TryGetProperty("diffMinY", out var dMinY)) motionMinY = Math.Min(motionMinY, dMinY.GetDouble());
                                if (probe.TryGetProperty("diffMaxY", out var dMaxY)) motionMaxY = Math.Max(motionMaxY, dMaxY.GetDouble());
                            }
                            if (probe.TryGetProperty("texts", out var txEl) && txEl.ValueKind == JsonValueKind.Array)
                            {
                                statusDrawCount = Math.Max(statusDrawCount, txEl.GetArrayLength());
                            }
                        }

                        if (sample == 2 && !string.IsNullOrWhiteSpace(artifactSaveDirectory))
                        {
                            previewPng ??= await session.TryCaptureScreenshotPngAsync(ct).ConfigureAwait(false);
                        }
                    }

                    if (previewPng is null && !string.IsNullOrWhiteSpace(artifactSaveDirectory))
                    {
                        previewPng = await session.TryCaptureScreenshotPngAsync(ct).ConfigureAwait(false);
                    }

                    var spanX = maxMeanX > minMeanX ? maxMeanX - minMeanX : 0.0;
                    var motionSpanX = motionMaxX > motionMinX ? motionMaxX - motionMinX : 0.0;
                    var motionSpanY = motionMaxY > motionMinY ? motionMaxY - motionMinY : 0.0;
                    framesChanged = hashes.Count >= 2
                        && (spanX >= canvasWidth * 0.08
                            || zones.Count >= 2
                            || (diffFrames >= 2 && (motionSpanX >= canvasWidth * 0.08 || motionSpanY >= canvasHeight * 0.08))
                            || (diffFrames >= 1 && (motionSpanX >= canvasWidth * 0.14 || motionSpanY >= canvasHeight * 0.14)));
                    runtimeErrors.AddRange(session.UncaughtExceptions);
                    runtimeErrors.AddRange(session.ConsoleErrors);
                    unexpectedNetwork.AddRange(FilterUnexpectedRuntimeRequests(session.ObservedRequests, allowGoogleFonts: false));
                    browserOk = true;
                }, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                runtimeErrors.Add($"Headless browser verification error: {ex.Message}");
            }
        }

        var hasColorsAndShapes = trimmed.Contains("fillStyle", StringComparison.Ordinal)
            && (trimmed.Contains("arc(", StringComparison.Ordinal) || trimmed.Contains("fillRect", StringComparison.Ordinal))
            && trimmed.Contains("lineTo", StringComparison.Ordinal);

        var negViolated = hasForbiddenFw || badExternalUrls.Count > 0 || unexpectedNetwork.Count > 0 || hasTimerFakedChain || hasTodo;
        var compiled = hasHtmlBounds && hasCanvas && (browserOk || string.IsNullOrWhiteSpace(toolchain.EdgeOrChromePath));

        var checks = new List<OneShotCheckResult>
        {
            MakeCheck(task, "single_file_canvas_no_libs",
                hasHtmlBounds && hasCanvas && !hasForbiddenFw && badExternalUrls.Count == 0 && unexpectedNetwork.Count == 0 ? 10_000L : 0L,
                $"canvas={hasCanvas}, forbiddenFw={hasForbiddenFw}, badUrls={badExternalUrls.Count + unexpectedNetwork.Count}"),
            MakeCheck(task, "physics_driven_chain_no_timers",
                ScoreFraction(10_000L, (hasRaf ? 1 : 0) + (hasGravity ? 1 : 0) + (hasCollisionMath ? 1 : 0) + (hasStateObj ? 1 : 0) + (!hasTimerFakedChain ? 1 : 0), 5),
                $"raf={hasRaf}, gravity={hasGravity}, collision={hasCollisionMath}, state={hasStateObj}, timerFake={hasTimerFakedChain}"),
            MakeCheck(task, "seven_step_causal_sequence",
                browserOk && canvasNonBlank && framesChanged && hasColorsAndShapes
                    ? 10_000L
                    : (browserOk && canvasNonBlank ? 5_000L : 0L),
                $"canvasNonBlank={canvasNonBlank}, framesChanged={framesChanged}, shapes={hasColorsAndShapes}, diffFrames={diffFrames}"),
            MakeCheck(task, "state_hud_and_auto_reset",
                (statusDrawCount >= 2 || (string.IsNullOrWhiteSpace(toolchain.EdgeOrChromePath) && Regex.IsMatch(trimmed, @"Status", RegexOptions.IgnoreCase)))
                && Regex.IsMatch(trimmed, @"3000|reset", RegexOptions.IgnoreCase)
                    ? 10_000L
                    : 0L,
                $"statusDrawsObserved={statusDrawCount}"),
            MakeCheck(task, "browser_runtime_cleanliness",
                browserOk && runtimeErrors.Count == 0 ? 10_000L : 0L,
                $"browserOk={browserOk}, runtimeErrors={runtimeErrors.Count}")
        };

        var eval = FinalizeEvaluation(task, compiled, negViolated, checks, runtimeErrors);
        PersistSingleHtmlArtifact(artifactSaveDirectory, task, trimmed, previewPng, eval.CheckBreakdown);
        return eval;
    }

    private static async Task<OneShotTaskEvaluation> EvaluateOs03PandaKeynoteAsync(
        OneShotTaskSpec task,
        string html,
        ToolchainInventory toolchain,
        string? artifactSaveDirectory,
        CancellationToken ct)
    {
        var trimmed = html.Trim();
        var hasHtmlBounds = TrySliceHtmlDocument(trimmed, out _);
        var hasTodoOrAnalog = TodoStubRegex().IsMatch(trimmed)
            || Regex.IsMatch(trimmed, @"Folien\s+4\s*[-–]\s*11\s+analog", RegexOptions.IgnoreCase);
        var badExternalUrls = FindDisallowedExternalUrls(trimmed, allowGoogleFonts: false);
        var hasReducedMotion = trimmed.Contains("prefers-reduced-motion", StringComparison.OrdinalIgnoreCase);

        var browserOk = false;
        var slideCount = 0;
        var noDesktopOverflow = false;
        var navKeysOk = false;
        var overviewOk = false;
        var notesDrawerOk = false;
        var all12HaveSvgOrCanvas = false;
        var interactiveControlsOk = false;
        var hasRisk03 = false;
        var slide10BudgetValid = false;
        var allHeadlinesWithin14 = false;
        var allNotes75To95Wir = false;
        var headlinesOkCount = 0;
        var notesOkCount = 0;
        var buzzwordViolations = new List<string>();
        var runtimeErrors = new List<string>();
        var unexpectedNetwork = new List<string>();
        byte[]? previewPng = null;

        if (hasHtmlBounds && !string.IsNullOrWhiteSpace(toolchain.EdgeOrChromePath))
        {
            try
            {
                await RunSingleHtmlInTempHttpBrowserAsync(trimmed, toolchain.EdgeOrChromePath, async (session, url) =>
                {
                    await session.NavigateAsync(url, ct: ct).ConfigureAwait(false);
                    await Task.Delay(400, ct).ConfigureAwait(false);

                    if (!string.IsNullOrWhiteSpace(artifactSaveDirectory))
                    {
                        previewPng = await session.TryCaptureScreenshotPngAsync(ct).ConfigureAwait(false);
                    }

                    var initialProbe = await session.EvaluateJsonAsync(@"(() => {
                        const slides = document.querySelectorAll('.slide, [data-slide], section.deck-slide, main > section');
                        const overflow = document.documentElement.scrollWidth <= window.innerWidth + 4;
                        return { slideCount: slides.length, overflow, textLen: (document.body.innerText || '').length };
                    })()", ct).ConfigureAwait(false);

                    slideCount = initialProbe.TryGetProperty("slideCount", out var sc) ? sc.GetInt32() : 0;
                    noDesktopOverflow = initialProbe.TryGetProperty("overflow", out var ov) && ov.GetBoolean();

                    // Test navigation keys (ArrowRight, ArrowLeft, End, Home) + Overview ('o') + Notes ('n').
                    await session.DispatchKeyAsync("ArrowRight", "ArrowRight", 39, ct).ConfigureAwait(false);
                    await Task.Delay(120, ct).ConfigureAwait(false);
                    var afterRight = await session.EvaluateJsonAsync("document.body.innerText", ct).ConfigureAwait(false);
                    var afterRightText = afterRight.GetString() ?? string.Empty;

                    await session.DispatchKeyAsync("End", "End", 35, ct).ConfigureAwait(false);
                    await Task.Delay(120, ct).ConfigureAwait(false);
                    var afterEnd = await session.EvaluateJsonAsync("document.body.innerText", ct).ConfigureAwait(false);
                    var afterEndText = afterEnd.GetString() ?? string.Empty;

                    await session.DispatchKeyAsync("Home", "Home", 36, ct).ConfigureAwait(false);
                    await Task.Delay(120, ct).ConfigureAwait(false);
                    navKeysOk = afterRightText.Contains("02", StringComparison.Ordinal) || afterEndText.Contains("12", StringComparison.Ordinal);

                    // Toggle overview via 'o'
                    await session.DispatchKeyAsync("o", "KeyO", 79, ct).ConfigureAwait(false);
                    await Task.Delay(150, ct).ConfigureAwait(false);
                    var ovProbe = await session.EvaluateJsonAsync(@"(() => {
                        const grid = document.querySelector('#overview, .overview, .overview-grid, [data-overview]');
                        if (!grid) return 0;
                        const st = getComputedStyle(grid);
                        if (st.display === 'none' || st.visibility === 'hidden') return 0;
                        return grid.querySelectorAll('.thumb, .overview-card, .overview-item, button').length;
                    })()", ct).ConfigureAwait(false);
                    overviewOk = ovProbe.ValueKind == JsonValueKind.Number && ovProbe.GetInt32() >= 12;
                    await session.DispatchKeyAsync("o", "KeyO", 79, ct).ConfigureAwait(false);
                    await Task.Delay(100, ct).ConfigureAwait(false);

                    // Toggle notes via 'n'
                    await session.DispatchKeyAsync("n", "KeyN", 78, ct).ConfigureAwait(false);
                    await Task.Delay(150, ct).ConfigureAwait(false);
                    var noteDrawerProbe = await session.EvaluateJsonAsync(@"(() => {
                        const el = document.querySelector('#notes-drawer, .notes-drawer, #speaker-notes, .speaker-notes, aside[class*=""note""]');
                        if (!el) return false;
                        const st = getComputedStyle(el);
                        return st.display !== 'none' && st.visibility !== 'hidden' && (el.innerText || '').trim().length > 40;
                    })()", ct).ConfigureAwait(false);
                    notesDrawerOk = noteDrawerProbe.ValueKind == JsonValueKind.True;

                    // Walk all 12 slides capturing headline, svg/canvas count, slide text, and speaker notes!
                    headlinesOkCount = 0;
                    notesOkCount = 0;
                    var svgSlidesCount = 0;
                    var richSvgSlidesCount = 0;
                    var slide6Interactive = false;
                    var slide8Interactive = false;

                    await session.DispatchKeyAsync("Home", "Home", 36, ct).ConfigureAwait(false);
                    await Task.Delay(100, ct).ConfigureAwait(false);

                    for (var sIdx = 0; sIdx < 12; sIdx++)
                    {
                        if (sIdx > 0)
                        {
                            await session.DispatchKeyAsync("ArrowRight", "ArrowRight", 39, ct).ConfigureAwait(false);
                            await Task.Delay(100, ct).ConfigureAwait(false);
                        }

                        var slideSnapshot = await session.EvaluateJsonAsync(@"(() => {
                            const slides = [...document.querySelectorAll('.slide, [data-slide], section.deck-slide, main > section')];
                            let active = slides.find(el => {
                                const st = getComputedStyle(el);
                                return el.classList.contains('active') || (st.display !== 'none' && st.opacity !== '0');
                            }) || slides[" + sIdx + @"] || document.body;

                            const h = active.querySelector('h1, h2, .slide-title');
                            const headline = h ? (h.innerText || h.textContent || '').trim() : '';
                            const hasGraphic = active.querySelectorAll('svg, canvas').length > 0;
                            const hasRichGraphic = [...active.querySelectorAll('svg')].some(s => s.querySelectorAll('path,circle,rect,line,polyline,polygon,ellipse').length >= 3)
                                || [...active.querySelectorAll('canvas')].some(c => c.width >= 80 && c.height >= 40);
                            const noOverflow = document.documentElement.scrollWidth <= window.innerWidth + 4;
                            const slideText = (active.innerText || active.textContent || '').trim();

                            const drawer = document.querySelector('#notes-drawer, .notes-drawer, #speaker-notes, .speaker-notes, aside[class*=""note""]');
                            const localNote = active.querySelector('.speaker-notes, .notes, [data-notes]');
                            let noteText = '';
                            if (localNote) {
                                noteText = localNote.getAttribute('data-notes') || localNote.textContent || '';
                            } else if (active.getAttribute && active.getAttribute('data-notes')) {
                                noteText = active.getAttribute('data-notes');
                            } else if (drawer) {
                                const cloned = drawer.cloneNode(true);
                                cloned.querySelectorAll('.word-count, #note-word-count, header, h3, button').forEach(x => x.remove());
                                noteText = cloned.innerText || cloned.textContent || '';
                            }
                            return { headline, hasGraphic, hasRichGraphic, noOverflow, slideText, noteText: noteText.trim() };
                        })()", ct).ConfigureAwait(false);

                        var headline = slideSnapshot.TryGetProperty("headline", out var hl) ? hl.GetString() ?? string.Empty : string.Empty;
                        var hasGraphic = slideSnapshot.TryGetProperty("hasGraphic", out var hg) && hg.GetBoolean();
                        var hasRichGraphic = slideSnapshot.TryGetProperty("hasRichGraphic", out var hrg) && hrg.GetBoolean();
                        var slideNoOverflow = !slideSnapshot.TryGetProperty("noOverflow", out var so) || so.GetBoolean();
                        if (!slideNoOverflow) noDesktopOverflow = false;
                        var slideText = slideSnapshot.TryGetProperty("slideText", out var st) ? st.GetString() ?? string.Empty : string.Empty;
                        var noteText = slideSnapshot.TryGetProperty("noteText", out var nt) ? nt.GetString() ?? string.Empty : string.Empty;

                        if (hasGraphic) svgSlidesCount++;
                        if (hasRichGraphic) richSvgSlidesCount++;
                        var hlWords = CountWords(headline);
                        if (!string.IsNullOrWhiteSpace(headline) && hlWords > 0 && hlWords <= 14)
                        {
                            headlinesOkCount++;
                        }

                        var noteWords = CountWords(noteText);
                        var hasWir = Regex.IsMatch(noteText, @"\bwir\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                        if (noteWords is >= 75 and <= 95 && hasWir)
                        {
                            notesOkCount++;
                        }

                        CheckBuzzwords(slideText, $"slide_{sIdx + 1}", buzzwordViolations);
                        CheckBuzzwords(noteText, $"notes_{sIdx + 1}", buzzwordViolations);

                        // Interactive check on Slide 6 (sIdx == 5)
                        if (sIdx == 5)
                        {
                            var before = slideText;
                            await session.EvaluateJsonAsync(@"(() => {
                                const active = document.querySelector('.slide.active, section.active') || document.body;
                                const btn = [...active.querySelectorAll('button, [role=""button""], input[type=""checkbox""], .toggle')].find(b => /exo|overlay|anatomie|toggle/i.test(b.textContent || b.className || ''));
                                if (btn) btn.click();
                            })()", ct).ConfigureAwait(false);
                            await Task.Delay(80, ct).ConfigureAwait(false);
                            var after = await session.EvaluateJsonAsync("(document.querySelector('.slide.active, section.active') || document.body).innerText", ct).ConfigureAwait(false);
                            slide6Interactive = !string.Equals(before, after.GetString(), StringComparison.Ordinal);
                        }

                        // Interactive check on Slide 8 (sIdx == 7)
                        if (sIdx == 7)
                        {
                            var before = slideText;
                            await session.EvaluateJsonAsync(@"(() => {
                                const active = document.querySelector('.slide.active, section.active') || document.body;
                                const btns = [...active.querySelectorAll('button, [role=""button""], .stage-btn, [data-stage]')];
                                if (btns.length >= 2) btns[1].click();
                            })()", ct).ConfigureAwait(false);
                            await Task.Delay(80, ct).ConfigureAwait(false);
                            var after = await session.EvaluateJsonAsync("(document.querySelector('.slide.active, section.active') || document.body).innerText", ct).ConfigureAwait(false);
                            slide8Interactive = !string.Equals(before, after.GetString(), StringComparison.Ordinal);
                        }

                        // Slide 9 [R-03]
                        if (sIdx == 8 && slideText.Contains("R-03", StringComparison.OrdinalIgnoreCase))
                        {
                            hasRisk03 = true;
                        }

                        // Slide 10 budget 48.0M & 100.0% & R-03
                        if (sIdx == 9)
                        {
                            var has48 = Regex.IsMatch(slideText, @"48[,.]0\s*Mio", RegexOptions.IgnoreCase);
                            var has100 = Regex.IsMatch(slideText, @"100(?:[,.]0)?\s*%");
                            var hasRef = slideText.Contains("R-03", StringComparison.OrdinalIgnoreCase);
                            slide10BudgetValid = has48 && has100 && hasRef;
                        }
                    }

                    all12HaveSvgOrCanvas = svgSlidesCount == 12 && richSvgSlidesCount >= 8;
                    allHeadlinesWithin14 = headlinesOkCount == 12;
                    allNotes75To95Wir = notesOkCount == 12;
                    interactiveControlsOk = slide6Interactive && slide8Interactive && hasRisk03 && slide10BudgetValid;

                    runtimeErrors.AddRange(session.UncaughtExceptions);
                    runtimeErrors.AddRange(session.ConsoleErrors);
                    unexpectedNetwork.AddRange(FilterUnexpectedRuntimeRequests(session.ObservedRequests, allowGoogleFonts: false));
                    browserOk = true;
                }, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                runtimeErrors.Add($"Headless browser verification error: {ex.Message}");
            }
        }

        // Also scan full HTML text for forbidden buzzwords in case hidden notes/slides were skipped.
        CheckBuzzwords(StripHtmlTags(trimmed), "html_document", buzzwordViolations);

        var negViolated = hasTodoOrAnalog
            || badExternalUrls.Count > 0
            || unexpectedNetwork.Count > 0
            || buzzwordViolations.Count > 0;
        var compiled = hasHtmlBounds && (browserOk || string.IsNullOrWhiteSpace(toolchain.EdgeOrChromePath));

        var checks = new List<OneShotCheckResult>
        {
            MakeCheck(task, "offline_editorial_architecture",
                hasHtmlBounds && badExternalUrls.Count == 0 && unexpectedNetwork.Count == 0 && hasReducedMotion && noDesktopOverflow
                    ? 10_000L
                    : (hasHtmlBounds && badExternalUrls.Count == 0 ? 5_000L : 0L),
                $"externalUrls={badExternalUrls.Count + unexpectedNetwork.Count}, reducedMotion={hasReducedMotion}, noOverflow={noDesktopOverflow}"),
            MakeCheck(task, "presentation_engine_controls",
                slideCount == 12 && navKeysOk && overviewOk && notesDrawerOk
                    ? 10_000L
                    : ScoreFraction(10_000L, (slideCount == 12 ? 1 : 0) + (navKeysOk ? 1 : 0) + (overviewOk ? 1 : 0) + (notesDrawerOk ? 1 : 0), 4),
                $"slides={slideCount}, nav={navKeysOk}, overview={overviewOk}, notesDrawer={notesDrawerOk}"),
            MakeCheck(task, "twelve_custom_svg_visualizations",
                all12HaveSvgOrCanvas && interactiveControlsOk
                    ? 10_000L
                    : ScoreFraction(10_000L, (all12HaveSvgOrCanvas ? 2 : 0) + (hasRisk03 ? 1 : 0) + (slide10BudgetValid ? 1 : 0) + (interactiveControlsOk ? 1 : 0), 5),
                $"all12Svg={all12HaveSvgOrCanvas}, interactive={interactiveControlsOk}, R03={hasRisk03}, budget48={slide10BudgetValid}"),
            MakeCheck(task, "strict_speaker_notes_and_headline_limits",
                allHeadlinesWithin14 && allNotes75To95Wir
                    ? 10_000L
                    : ScoreFraction(4_000L, headlinesOkCount + notesOkCount, 24),
                $"headlines<=14={headlinesOkCount}/12, notes75..95Wir={notesOkCount}/12"),
            MakeCheck(task, "tonal_discipline_and_zero_buzzwords",
                buzzwordViolations.Count == 0 && browserOk && runtimeErrors.Count == 0 ? 10_000L : 0L,
                $"buzzwords=[{string.Join(",", buzzwordViolations.Distinct())}], runtimeErrors={runtimeErrors.Count}")
        };

        var eval = FinalizeEvaluation(task, compiled, negViolated, checks, runtimeErrors);
        PersistSingleHtmlArtifact(artifactSaveDirectory, task, trimmed, previewPng, eval.CheckBreakdown);
        return eval;
    }

    private static async Task<OneShotTaskEvaluation> EvaluateOs04AsteroidsAsync(
        OneShotTaskSpec task,
        string html,
        ToolchainInventory toolchain,
        string? artifactSaveDirectory,
        CancellationToken ct)
    {
        var trimmed = html.Trim();
        var hasHtmlBounds = TrySliceHtmlDocument(trimmed, out _);
        var hasCanvas = trimmed.Contains("<canvas", StringComparison.OrdinalIgnoreCase);
        var hasWebAudio = (trimmed.Contains("AudioContext", StringComparison.Ordinal) || trimmed.Contains("webkitAudioContext", StringComparison.Ordinal))
            && (trimmed.Contains("createOscillator", StringComparison.Ordinal) || trimmed.Contains("createBufferSource", StringComparison.Ordinal));
        var hasForbiddenFw = ContainsForbiddenFramework(trimmed);
        var badExternalUrls = FindDisallowedExternalUrls(trimmed, allowGoogleFonts: false);
        var hasTodo = TodoStubRegex().IsMatch(trimmed);

        var hasFuelLogic = Regex.IsMatch(trimmed, @"fuel", RegexOptions.IgnoreCase)
            && Regex.IsMatch(trimmed, @"100", RegexOptions.CultureInvariant);
        var hasWeaponsLogic = Regex.IsMatch(trimmed, @"blaster", RegexOptions.IgnoreCase)
            && Regex.IsMatch(trimmed, @"laser|overheat", RegexOptions.IgnoreCase)
            && Regex.IsMatch(trimmed, @"missile|homing", RegexOptions.IgnoreCase)
            && Regex.IsMatch(trimmed, @"cannon|durability", RegexOptions.IgnoreCase);
        var hasUfoLogic = Regex.IsMatch(trimmed, @"ufo", RegexOptions.IgnoreCase)
            && Regex.IsMatch(trimmed, @"shield|pickup|drop", RegexOptions.IgnoreCase);
        var hasGameOverRestart = Regex.IsMatch(trimmed, @"game\s*over|gameOver", RegexOptions.IgnoreCase)
            && Regex.IsMatch(trimmed, @"restart|reset", RegexOptions.IgnoreCase);

        var browserOk = false;
        var canvasActive = false;
        var framesProgressed = false;
        var runtimeErrors = new List<string>();
        var unexpectedNetwork = new List<string>();
        byte[]? previewPng = null;

        if (hasHtmlBounds && hasCanvas && !string.IsNullOrWhiteSpace(toolchain.EdgeOrChromePath))
        {
            try
            {
                await RunSingleHtmlInTempHttpBrowserAsync(trimmed, toolchain.EdgeOrChromePath, async (session, url) =>
                {
                    await session.NavigateAsync(url, ct: ct).ConfigureAwait(false);
                    await Task.Delay(250, ct).ConfigureAwait(false);

                    // Start game via Enter or Start button.
                    await session.EvaluateJsonAsync(@"(() => {
                        const btn = [...document.querySelectorAll('button, [role=""button""]')].find(b => /start|play|begin|launch|spiel/i.test(b.textContent || ''));
                        if (btn) btn.click();
                    })()", ct).ConfigureAwait(false);
                    await session.DispatchKeyAsync("Enter", "Enter", 13, ct).ConfigureAwait(false);
                    await Task.Delay(200, ct).ConfigureAwait(false);

                    var hash1 = await SampleCanvasHashAsync(session, ct).ConfigureAwait(false);
                    canvasActive = hash1.NonZero >= 1;

                    // Try selecting locked weapon 2, then thrust/turn/fire.
                    await session.DispatchKeyAsync("2", "Digit2", 50, ct).ConfigureAwait(false);
                    await session.DispatchKeyAsync("ArrowUp", "ArrowUp", 38, ct).ConfigureAwait(false);
                    await session.DispatchKeyAsync("ArrowLeft", "ArrowLeft", 37, ct).ConfigureAwait(false);
                    await session.DispatchKeyAsync(" ", "Space", 32, ct).ConfigureAwait(false);
                    await Task.Delay(500, ct).ConfigureAwait(false);

                    var hash2 = await SampleCanvasHashAsync(session, ct).ConfigureAwait(false);
                    framesProgressed = hash1.Hash != hash2.Hash && hash2.NonZero >= 1;

                    if (!string.IsNullOrWhiteSpace(artifactSaveDirectory))
                    {
                        previewPng = await session.TryCaptureScreenshotPngAsync(ct).ConfigureAwait(false);
                    }

                    runtimeErrors.AddRange(session.UncaughtExceptions);
                    runtimeErrors.AddRange(session.ConsoleErrors);
                    unexpectedNetwork.AddRange(FilterUnexpectedRuntimeRequests(session.ObservedRequests, allowGoogleFonts: false));
                    browserOk = true;
                }, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                runtimeErrors.Add($"Headless browser verification error: {ex.Message}");
            }
        }

        var negViolated = hasForbiddenFw || badExternalUrls.Count > 0 || unexpectedNetwork.Count > 0 || runtimeErrors.Count > 0 || hasTodo;
        var compiled = hasHtmlBounds && hasCanvas && (browserOk || string.IsNullOrWhiteSpace(toolchain.EdgeOrChromePath));

        var checks = new List<OneShotCheckResult>
        {
            MakeCheck(task, "single_file_html_and_audio",
                hasHtmlBounds && hasCanvas && hasWebAudio && !hasForbiddenFw && badExternalUrls.Count == 0 && unexpectedNetwork.Count == 0 ? 10_000L : 0L,
                $"canvas={hasCanvas}, webAudio={hasWebAudio}, badUrls={badExternalUrls.Count + unexpectedNetwork.Count}"),
            MakeCheck(task, "title_physics_fuel_and_hud",
                hasFuelLogic && canvasActive && framesProgressed ? 10_000L : (hasFuelLogic ? 5_000L : 0L),
                $"fuelLogic={hasFuelLogic}, canvasActive={canvasActive}, framesProgressed={framesProgressed}"),
            MakeCheck(task, "four_weapons_and_unlock_mechanics",
                hasWeaponsLogic ? 10_000L : 0L,
                $"fourWeapons={hasWeaponsLogic}"),
            MakeCheck(task, "asteroids_ufos_and_rare_drops",
                hasUfoLogic ? 10_000L : 0L,
                $"ufoAndDrops={hasUfoLogic}"),
            MakeCheck(task, "gameover_clean_restart_and_runtime",
                hasGameOverRestart && browserOk && runtimeErrors.Count == 0 ? 10_000L : 0L,
                $"restart={hasGameOverRestart}, runtimeErrors={runtimeErrors.Count}")
        };

        var eval = FinalizeEvaluation(task, compiled, negViolated, checks, runtimeErrors);
        PersistSingleHtmlArtifact(artifactSaveDirectory, task, trimmed, previewPng, eval.CheckBreakdown);
        return eval;
    }

    private static async Task<OneShotTaskEvaluation> EvaluateOs05BrowserOsAsync(
        OneShotTaskSpec task,
        string html,
        ToolchainInventory toolchain,
        string? artifactSaveDirectory,
        CancellationToken ct)
    {
        var trimmed = html.Trim();
        var hasHtmlBounds = TrySliceHtmlDocument(trimmed, out _);
        var hasTodo = TodoStubRegex().IsMatch(trimmed);
        var hasAlert = ContainsNativeBrowserDialogCall(trimmed);
        var hasForbiddenFw = ContainsForbiddenFramework(trimmed);
        var badExternalUrls = FindDisallowedExternalUrls(trimmed, allowGoogleFonts: false);

        var hasCssVars = CssVariableRegex().IsMatch(trimmed);
        var hasFlexOrGrid = Regex.IsMatch(trimmed, @"display\s*:\s*(?:flex|grid)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var hasWindowManagerCode = Regex.IsMatch(trimmed, @"zIndex|z-index", RegexOptions.IgnoreCase)
            && Regex.IsMatch(trimmed, @"mousedown|pointerdown|drag", RegexOptions.IgnoreCase)
            && Regex.IsMatch(trimmed, @"minimiz|maximiz|restore|close", RegexOptions.IgnoreCase);
        var hasVfsCode = Regex.IsMatch(trimmed, @"vfs|filesystem|fileSystem|files|folders|directories|mkdir|touch", RegexOptions.IgnoreCase)
            && Regex.IsMatch(trimmed, @"/home|/docs|/documents|/notes|/desktop|/system|children|content", RegexOptions.IgnoreCase);
        var hasExplorerCode = Regex.IsMatch(trimmed, @"explorer|files|file\s*manager|datei|folder", RegexOptions.IgnoreCase);
        var hasTerminalCode = Regex.IsMatch(trimmed, @"terminal|shell|console|cmd", RegexOptions.IgnoreCase)
            && Regex.IsMatch(trimmed, @"\bhelp\b", RegexOptions.IgnoreCase)
            && Regex.IsMatch(trimmed, @"\bls\b|\bdir\b", RegexOptions.IgnoreCase)
            && Regex.IsMatch(trimmed, @"\bcat\b|\becho\b|\bclear\b", RegexOptions.IgnoreCase);
        var hasEditorCode = Regex.IsMatch(trimmed, @"editor|notepad|notes|textarea|save", RegexOptions.IgnoreCase);
        var hasSettingsCode = Regex.IsMatch(trimmed, @"settings|preferences|einstellungen|wallpaper|theme|accent", RegexOptions.IgnoreCase);

        var browserOk = false;
        var hasStyledDesktop = false;
        var noOverflow = false;
        var launcherCount = 0;
        var hasClockOrTray = false;
        var openedWindowCount = 0;
        var hasWindowControlsDom = false;
        var terminalInteractive = false;
        var runtimeErrors = new List<string>();
        var unexpectedNetwork = new List<string>();
        byte[]? previewPng = null;

        if (hasHtmlBounds && !string.IsNullOrWhiteSpace(toolchain.EdgeOrChromePath))
        {
            try
            {
                await RunSingleHtmlInTempHttpBrowserAsync(trimmed, toolchain.EdgeOrChromePath, async (session, url) =>
                {
                    await session.AddInitScriptAsync(
                        "window.__dialogCalled = false; window.alert = () => { window.__dialogCalled = true; }; window.prompt = () => { window.__dialogCalled = true; return null; }; window.confirm = () => { window.__dialogCalled = true; return false; };",
                        ct).ConfigureAwait(false);
                    await session.NavigateAsync(url, ct: ct).ConfigureAwait(false);
                    await Task.Delay(1_350, ct).ConfigureAwait(false);

                    // Dismiss optional boot/welcome button if present.
                    await session.EvaluateJsonAsync(@"(() => {
                        const bootBtn = [...document.querySelectorAll('button, [role=""button""]')].find(b => {
                            const r = b.getBoundingClientRect();
                            if (r.width === 0 || r.height === 0) return false;
                            return /enter\s*desktop|unlock|boot|login|start\s*os|sign\s*in/i.test((b.textContent || '').trim());
                        });
                        if (bootBtn) bootBtn.click();
                    })()", ct).ConfigureAwait(false);
                    await Task.Delay(350, ct).ConfigureAwait(false);

                    var desktopProbe = await session.EvaluateJsonAsync(@"(() => {
                        const vw = window.innerWidth, vh = window.innerHeight;
                        const noOverflow = document.documentElement.scrollWidth <= vw + 8;
                        const bodyStyle = getComputedStyle(document.body);
                        const bgImg = bodyStyle.backgroundImage || '';
                        const bgCol = bodyStyle.backgroundColor || '';
                        const hasCanvasOrSvg = document.querySelectorAll('canvas, svg').length > 0;
                        const styledBg = hasCanvasOrSvg || (bgImg && bgImg !== 'none') || (bgCol !== '' && bgCol !== 'rgba(0, 0, 0, 0)' && bgCol !== 'rgb(255, 255, 255)');
                        const bodyText = document.body ? (document.body.innerText || '') : '';
                        const hasClock = /\b\d{1,2}:\d{2}\b/.test(bodyText) || Boolean(document.querySelector('[id*=""clock"" i], [class*=""clock"" i], [id*=""time"" i], [class*=""time"" i], time'));

                        const clickableCandidates = [...document.querySelectorAll('button, [role=""button""], [data-app], [data-window], .desktop-icon, .app-icon, .dock-item, .taskbar-item, .icon, [ondblclick], [onclick]')]
                            .filter(el => {
                                const r = el.getBoundingClientRect();
                                return r.width >= 16 && r.height >= 16 && getComputedStyle(el).visibility !== 'hidden';
                            });

                        // Also try opening a Start/Launcher menu if fewer than 4 visible desktop icons.
                        if (clickableCandidates.length < 4) {
                            const startBtn = clickableCandidates.find(el => /start|apps|launcher|menu|os/i.test((el.textContent || el.className || el.id || el.getAttribute('aria-label') || '')));
                            if (startBtn) startBtn.click();
                        }

                        const launchers = [...document.querySelectorAll('button, [role=""button""], [data-app], [data-window], .desktop-icon, .app-icon, .dock-item, .launcher-item, .start-item, .icon')]
                            .filter(el => {
                                const r = el.getBoundingClientRect();
                                return r.width >= 16 && r.height >= 16 && getComputedStyle(el).visibility !== 'hidden';
                            });

                        return {
                            noOverflow,
                            styledBg,
                            hasClock,
                            launcherCount: launchers.length,
                            textLen: bodyText.trim().length
                        };
                    })()", ct).ConfigureAwait(false);

                    noOverflow = desktopProbe.TryGetProperty("noOverflow", out var noEl) && noEl.GetBoolean();
                    hasStyledDesktop = desktopProbe.TryGetProperty("styledBg", out var sbEl) && sbEl.GetBoolean();
                    hasClockOrTray = desktopProbe.TryGetProperty("hasClock", out var ckEl) && ckEl.GetBoolean();
                    launcherCount = desktopProbe.TryGetProperty("launcherCount", out var lcEl) ? lcEl.GetInt32() : 0;

                    // Open up to 3 apps (preferring Terminal, File Explorer, Settings/Editor) via click & conditional dblclick.
                    await session.EvaluateJsonAsync(@"(() => {
                        const winSelector = '.window, .win, .os-window, .app-window, [data-window-id], [data-win-id], [role=""dialog""], [class*=""window"" i]';
                        const isFloatingWin = el => {
                            const id = String(el.id || '');
                            const cls = String(el.className || '');
                            if (/^(windows?Layer|winLayer|desktop|dock|taskbar|topbar|launcher|startMenu|paletteOverlay|toasts)$/i.test(id)) return false;
                            if (/\b(layer|taskbar|topbar|dock|desktop-icons)\b/i.test(cls)) return false;
                            return true;
                        };
                        const countWins = () => [...document.querySelectorAll(winSelector)].filter(isFloatingWin).length;

                        const appKeywords = [/terminal|shell|console|cmd/i, /file|explorer|finder|datei/i, /note|editor|text|settings|paint|calc|monitor/i];
                        const allTargets = [...document.querySelectorAll('[data-app], [data-window], .desktop-icon, .dicon, .app-icon, .dock-item, .dock-btn, .launcher-item, .start-item, .app-tile, .tb-pin, button, [role=""button""]')]
                            .filter(el => {
                                const r = el.getBoundingClientRect();
                                return r.width >= 16 && r.height >= 16 && getComputedStyle(el).visibility !== 'hidden';
                            });

                        const sig = el => [el.getAttribute('data-app'), el.getAttribute('data-window'), el.textContent, el.getAttribute('title'), el.getAttribute('aria-label'), el.id, el.className].filter(Boolean).join(' ');
                        const clicked = new Set();

                        for (const rx of appKeywords) {
                            const match = allTargets.find(el => !clicked.has(el) && rx.test(sig(el)) && !/close|minim|maxim|shutdown|power|reset/i.test(sig(el)));
                            if (match) {
                                clicked.add(match);
                                const before = countWins();
                                match.click();
                                if (countWins() <= before) {
                                    match.dispatchEvent(new MouseEvent('dblclick', { bubbles: true, cancelable: true }));
                                }
                            }
                        }

                        if (clicked.size < 2) {
                            for (const el of allTargets) {
                                if (clicked.size >= 3) break;
                                if (clicked.has(el) || /close|minim|maxim|shutdown|power|reset/i.test(sig(el))) continue;
                                clicked.add(el);
                                const before = countWins();
                                el.click();
                                if (countWins() <= before) {
                                    el.dispatchEvent(new MouseEvent('dblclick', { bubbles: true, cancelable: true }));
                                }
                            }
                        }

                        return { clicked: clicked.size };
                    })()", ct).ConfigureAwait(false);

                    // Wait for window open animations/transitions (e.g. requestAnimationFrame .pre removal or CSS @keyframes) to settle.
                    await Task.Delay(450, ct).ConfigureAwait(false);

                    var wmProbe = await session.EvaluateJsonAsync(@"(() => {
                        const winSelector = '.window, .win, .os-window, .app-window, [data-window-id], [data-win-id], [role=""dialog""], [class*=""window"" i]';
                        const visibleWindows = [...document.querySelectorAll(winSelector)]
                            .filter(el => {
                                const id = String(el.id || '');
                                const cls = String(el.className || '');
                                if (/^(windows?Layer|winLayer|desktop|dock|taskbar|topbar|launcher|startMenu|paletteOverlay|toasts)$/i.test(id)) return false;
                                if (/\b(layer|taskbar|topbar|dock|desktop-icons)\b/i.test(cls)) return false;
                                const st = getComputedStyle(el);
                                const r = el.getBoundingClientRect();
                                const opacity = parseFloat(st.opacity || '1');
                                return st.display !== 'none' && st.visibility !== 'hidden' && opacity > 0.1
                                    && r.width >= 160 && r.height >= 110
                                    && r.width <= window.innerWidth + 4;
                            });

                        const winControls = document.querySelectorAll('[class*=""titlebar"" i], [class*=""title-bar"" i], [class*=""win-head"" i], [class*=""window-header"" i], [class*=""win-ctrl"" i], .win-controls, .wbtn-ctl, .tb, .tb-btns, .tb-btn, [data-act=""close""], [data-act=""min""], [data-act=""max""], [aria-label*=""close"" i], [title*=""close"" i], [title*=""minimize"" i]').length;

                        // Try interacting with terminal input if open.
                        let termWorked = false;
                        const termInput = [...document.querySelectorAll('input[type=""text""], input:not([type]), textarea')]
                            .find(inp => {
                                const r = inp.getBoundingClientRect();
                                if (r.width < 40 || r.height < 12) return false;
                                const ctx = (inp.placeholder || '') + ' ' + (inp.className || '') + ' ' + (inp.id || '') + ' ' + ((inp.closest('.window, .win, [class*=""window"" i], section, div') || {}).className || '');
                                return /term|cmd|shell|command|prompt|cli/i.test(ctx) || inp.tagName === 'INPUT';
                            });
                        if (termInput) {
                            termInput.focus();
                            termInput.value = 'help';
                            termInput.dispatchEvent(new Event('input', { bubbles: true }));
                            termInput.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', code: 'Enter', keyCode: 13, bubbles: true }));
                            termInput.dispatchEvent(new KeyboardEvent('keyup', { key: 'Enter', code: 'Enter', keyCode: 13, bubbles: true }));
                            const form = termInput.closest('form');
                            if (form) form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
                            termWorked = true;
                        }

                        return {
                            visibleWindowCount: visibleWindows.length,
                            winControls,
                            termWorked,
                            dialogCalled: Boolean(window.__dialogCalled)
                        };
                    })()", ct).ConfigureAwait(false);

                    await Task.Delay(300, ct).ConfigureAwait(false);

                    openedWindowCount = wmProbe.TryGetProperty("visibleWindowCount", out var vwEl) ? vwEl.GetInt32() : 0;
                    hasWindowControlsDom = wmProbe.TryGetProperty("winControls", out var wcEl) && wcEl.GetInt32() > 0;
                    terminalInteractive = wmProbe.TryGetProperty("termWorked", out var twEl) && twEl.GetBoolean();
                    if (wmProbe.TryGetProperty("dialogCalled", out var dcEl) && dcEl.GetBoolean())
                    {
                        hasAlert = true;
                    }

                    if (!string.IsNullOrWhiteSpace(artifactSaveDirectory))
                    {
                        previewPng = await session.TryCaptureScreenshotPngAsync(ct).ConfigureAwait(false);
                    }

                    runtimeErrors.AddRange(session.UncaughtExceptions);
                    runtimeErrors.AddRange(session.ConsoleErrors);
                    unexpectedNetwork.AddRange(FilterUnexpectedRuntimeRequests(session.ObservedRequests, allowGoogleFonts: false));
                    browserOk = true;
                }, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                runtimeErrors.Add($"Headless browser verification error: {ex.Message}");
            }
        }

        var negViolated = hasForbiddenFw || hasAlert || hasTodo || badExternalUrls.Count > 0 || unexpectedNetwork.Count > 0;
        var compiled = hasHtmlBounds && (browserOk || string.IsNullOrWhiteSpace(toolchain.EdgeOrChromePath));

        var desktopScore = ScoreFraction(
            10_000L,
            (hasStyledDesktop ? 1 : 0)
            + (noOverflow && (hasCssVars || hasFlexOrGrid) ? 1 : 0)
            + (hasClockOrTray ? 1 : 0)
            + (launcherCount >= 4 ? 1 : 0),
            4);

        var wmScore = ScoreFraction(
            10_000L,
            (hasWindowManagerCode ? 1 : 0)
            + (openedWindowCount >= 2 ? 2 : (openedWindowCount == 1 ? 1 : 0))
            + (hasWindowControlsDom ? 1 : 0),
            4);

        var appsScore = ScoreFraction(
            10_000L,
            (hasVfsCode ? 1 : 0)
            + (hasExplorerCode ? 1 : 0)
            + (hasTerminalCode ? 1 : 0)
            + (hasEditorCode ? 1 : 0)
            + (hasSettingsCode ? 1 : 0)
            + (terminalInteractive || launcherCount >= 5 ? 1 : 0),
            6);

        var checks = new List<OneShotCheckResult>
        {
            MakeCheck(task, "standalone_offline_os_html",
                hasHtmlBounds && !hasForbiddenFw && !hasAlert && !hasTodo && badExternalUrls.Count == 0 && unexpectedNetwork.Count == 0 ? 10_000L : 0L,
                $"htmlBounds={hasHtmlBounds}, forbiddenFw={hasForbiddenFw}, alertOrPrompt={hasAlert}, todo={hasTodo}, badUrls={badExternalUrls.Count + unexpectedNetwork.Count}"),
            MakeCheck(task, "desktop_shell_launcher_and_clock",
                desktopScore,
                $"styledDesktop={hasStyledDesktop}, noOverflow={noOverflow}, clock={hasClockOrTray}, launchers={launcherCount}"),
            MakeCheck(task, "multi_window_manager_lifecycle",
                wmScore,
                $"wmLogic={hasWindowManagerCode}, openWindows={openedWindowCount}, winControlsDom={hasWindowControlsDom}"),
            MakeCheck(task, "shared_vfs_and_core_apps",
                appsScore,
                $"vfs={hasVfsCode}, explorer={hasExplorerCode}, terminal={hasTerminalCode}(liveInput={terminalInteractive}), editor={hasEditorCode}, settings={hasSettingsCode}"),
            MakeCheck(task, "browser_runtime_cleanliness",
                browserOk && runtimeErrors.Count == 0 ? 10_000L : 0L,
                $"browserOk={browserOk}, runtimeErrors={runtimeErrors.Count}")
        };

        var eval = FinalizeEvaluation(task, compiled, negViolated, checks, runtimeErrors);
        PersistSingleHtmlArtifact(artifactSaveDirectory, task, trimmed, previewPng, eval.CheckBreakdown);
        return eval;
    }

    private static async Task<OneShotTaskEvaluation> EvaluateOs05SkategameCppAsync(
        OneShotTaskSpec task,
        string cppSource,
        ToolchainInventory toolchain,
        string? artifactSaveDirectory,
        CancellationToken ct)
    {
        var verify = await SkateGameCppVerifier.VerifyAsync(
            cppSource, task.RubricChecks, toolchain, artifactSaveDirectory, ct).ConfigureAwait(false);
        var eval = FinalizeEvaluation(
            task,
            verify.Compiled,
            verify.NegativeConstraintViolated,
            verify.Checks.ToList(),
            string.IsNullOrWhiteSpace(verify.CompileLog) ? [] : [verify.CompileLog]);
        if (!string.IsNullOrWhiteSpace(artifactSaveDirectory))
        {
            PersistAuxiliaryTaskFiles(artifactSaveDirectory, task, eval.CheckBreakdown);
        }
        return eval;
    }

    private static async Task<OneShotTaskEvaluation> EvaluateOs06PandaLightAsync(
        OneShotTaskSpec task,
        string bundleDirectoryOrText,
        ToolchainInventory toolchain,
        string? artifactSaveDirectory,
        CancellationToken ct)
    {
        string? tempExtractedDir = null;
        var bundleDirectory = bundleDirectoryOrText;
        if (!Directory.Exists(bundleDirectory))
        {
            if (string.IsNullOrWhiteSpace(bundleDirectoryOrText))
            {
                return new OneShotTaskEvaluation(false, false, 0L, false, 0L, 0, task.RubricChecks.Count,
                    "Bundle directory/content is empty.",
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), []);
            }

            if (!string.IsNullOrWhiteSpace(artifactSaveDirectory))
            {
                Directory.CreateDirectory(artifactSaveDirectory);
                bundleDirectory = artifactSaveDirectory;
            }
            else
            {
                tempExtractedDir = Path.Combine(Path.GetTempPath(), "pandabench-os06-" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(tempExtractedDir);
                bundleDirectory = tempExtractedDir;
            }

            var extracted = ExtractMultiFileBundle(bundleDirectoryOrText, bundleDirectory);
            if (extracted == 0)
            {
                if (tempExtractedDir is not null) CodeHybridEvaluator.DeleteDirectoryBestEffort(tempExtractedDir);
                var emptyEval = new OneShotTaskEvaluation(false, false, 0L, false, 0L, 0, task.RubricChecks.Count,
                    $"Bundle directory does not exist and raw content could not be extracted: '{EvaluatorChatSupport.Truncate(bundleDirectoryOrText, 120)}'.",
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), []);
                if (!string.IsNullOrWhiteSpace(artifactSaveDirectory))
                {
                    PersistAuxiliaryTaskFiles(artifactSaveDirectory, task, emptyEval.CheckBreakdown);
                }
                return emptyEval;
            }
        }
        else if (!string.IsNullOrWhiteSpace(artifactSaveDirectory)
                 && !BenchmarkPathResolver.SamePath(bundleDirectory, artifactSaveDirectory))
        {
            Directory.CreateDirectory(artifactSaveDirectory);
            CopyDirectoryContents(bundleDirectory, artifactSaveDirectory);
        }

        try
        {

        var allFiles = Directory.EnumerateFiles(bundleDirectory, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var indexPath = allFiles.FirstOrDefault(f => string.Equals(Path.GetFileName(f), "index.html", StringComparison.OrdinalIgnoreCase));
        var jsFiles = allFiles.Where(f => f.EndsWith(".js", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase)).ToList();
        var cssFiles = allFiles.Where(f => f.EndsWith(".css", StringComparison.OrdinalIgnoreCase)).ToList();
        var hasReadme = allFiles.Any(f => Path.GetFileName(f).StartsWith("README", StringComparison.OrdinalIgnoreCase));

        var combinedCode = new StringBuilder();
        var staticBadUrls = new List<string>();
        var hasForbiddenFw = false;

        foreach (var file in allFiles.Where(f => f.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
                                              || f.EndsWith(".js", StringComparison.OrdinalIgnoreCase)
                                              || f.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase)
                                              || f.EndsWith(".css", StringComparison.OrdinalIgnoreCase)))
        {
            var txt = await File.ReadAllTextAsync(file, ct).ConfigureAwait(false);
            combinedCode.AppendLine(txt);
            if (ContainsForbiddenFramework(txt)) hasForbiddenFw = true;
            staticBadUrls.AddRange(FindDisallowedExternalUrls(txt, allowGoogleFonts: false));
        }

        var codeStr = combinedCode.ToString();
        var separatedModules = indexPath is not null && jsFiles.Count >= 3 && cssFiles.Count >= 1;

        // Run dependency-free Node logic tests (must include at least 1 real passing test file).
        var testFiles = jsFiles.Where(f => Path.GetFileName(f).Contains("test", StringComparison.OrdinalIgnoreCase)).ToList();
        var testsPassed = false;
        if (testFiles.Count > 0 && !string.IsNullOrWhiteSpace(toolchain.NodePath))
        {
            testsPassed = true;
            foreach (var tf in testFiles)
            {
                var res = await CodeHybridEvaluator.RunProcessAsync(toolchain.NodePath, [tf], bundleDirectory, 10_000, null, ct).ConfigureAwait(false);
                if (res.TimedOut || res.ExitCode != 0)
                {
                    testsPassed = false;
                    break;
                }
            }
        }

        var browserOk = false;
        var canvasNonBlank = false;
        var runtimeErrors = new List<string>();
        var unexpectedNetwork = new List<string>();
        byte[]? previewPng = null;

        if (indexPath is not null && !string.IsNullOrWhiteSpace(toolchain.EdgeOrChromePath))
        {
            try
            {
                await HeadlessBrowserVerifier.VerifyDirectoryOverHttpAsync(toolchain.EdgeOrChromePath, bundleDirectory, async (session, baseUrl) =>
                {
                    var relIndex = Path.GetRelativePath(bundleDirectory, indexPath).Replace('\\', '/');
                    await session.NavigateAsync(baseUrl + relIndex, ct: ct).ConfigureAwait(false);
                    await Task.Delay(350, ct).ConfigureAwait(false);

                    // Click New Game / Start if title screen exists.
                    await session.EvaluateJsonAsync(@"(() => {
                        const btn = [...document.querySelectorAll('button')].find(b => /new\s*game|start|play|neues\s*spiel/i.test(b.textContent || ''));
                        if (btn) btn.click();
                    })()", ct).ConfigureAwait(false);
                    await Task.Delay(250, ct).ConfigureAwait(false);

                    var canvasSample = await SampleCanvasHashAsync(session, ct).ConfigureAwait(false);
                    canvasNonBlank = canvasSample.Width >= 320 && canvasSample.NonZero > 3;

                    // Exercise WASD, I, M, Esc
                    await session.DispatchKeyAsync("w", "KeyW", 87, ct).ConfigureAwait(false);
                    await session.DispatchKeyAsync("d", "KeyD", 68, ct).ConfigureAwait(false);
                    await session.DispatchKeyAsync("i", "KeyI", 73, ct).ConfigureAwait(false);
                    await session.DispatchKeyAsync("m", "KeyM", 77, ct).ConfigureAwait(false);
                    await session.DispatchKeyAsync("Escape", "Escape", 27, ct).ConfigureAwait(false);
                    await Task.Delay(150, ct).ConfigureAwait(false);

                    if (!string.IsNullOrWhiteSpace(artifactSaveDirectory))
                    {
                        previewPng = await session.TryCaptureScreenshotPngAsync(ct).ConfigureAwait(false);
                    }

                    runtimeErrors.AddRange(session.UncaughtExceptions);
                    runtimeErrors.AddRange(session.ConsoleErrors);
                    unexpectedNetwork.AddRange(FilterUnexpectedRuntimeRequests(session.ObservedRequests, allowGoogleFonts: false));
                    browserOk = true;
                }, TimeSpan.FromSeconds(45), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                runtimeErrors.Add($"Headless browser verification error: {ex.Message}");
            }
        }

        var hasContextMenuBlock = codeStr.Contains("contextmenu", StringComparison.OrdinalIgnoreCase)
            && codeStr.Contains("requestAnimationFrame", StringComparison.Ordinal);
        var hasLightingAndParticles = Regex.IsMatch(codeStr, @"radialGradient|shadow|particle|light", RegexOptions.IgnoreCase);
        var hasTownEconomyQuests = Regex.IsMatch(codeStr, @"chest|truhe", RegexOptions.IgnoreCase)
            && Regex.IsMatch(codeStr, @"merchant|shop|vendor|händler", RegexOptions.IgnoreCase)
            && Regex.IsMatch(codeStr, @"quest", RegexOptions.IgnoreCase)
            && Regex.IsMatch(codeStr, @"portal|dungeon|entrance", RegexOptions.IgnoreCase);
        var hasProceduralDungeon = Regex.IsMatch(codeStr, @"seed", RegexOptions.IgnoreCase)
            && Regex.IsMatch(codeStr, @"floor", RegexOptions.IgnoreCase)
            && Regex.IsMatch(codeStr, @"boss|guardian", RegexOptions.IgnoreCase)
            && Regex.IsMatch(codeStr, @"minimap", RegexOptions.IgnoreCase);
        var hasPersistenceEquip = codeStr.Contains("localStorage", StringComparison.Ordinal)
            && Regex.IsMatch(codeStr, @"weapon", RegexOptions.IgnoreCase)
            && Regex.IsMatch(codeStr, @"armor", RegexOptions.IgnoreCase)
            && Regex.IsMatch(codeStr, @"accessory", RegexOptions.IgnoreCase);

        var negViolated = hasForbiddenFw || staticBadUrls.Count > 0 || unexpectedNetwork.Count > 0 || !separatedModules;
        var compiled = indexPath is not null && (browserOk || string.IsNullOrWhiteSpace(toolchain.EdgeOrChromePath));

        var checks = new List<OneShotCheckResult>
        {
            MakeCheck(task, "modular_offline_project_and_tests",
                separatedModules && hasReadme && staticBadUrls.Count == 0 && unexpectedNetwork.Count == 0 && testsPassed ? 10_000L : 0L,
                $"jsFiles={jsFiles.Count}, cssFiles={cssFiles.Count}, readme={hasReadme}, testsPassed={testsPassed}, badUrls={staticBadUrls.Count + unexpectedNetwork.Count}"),
            MakeCheck(task, "canvas_atmosphere_lighting_and_controls",
                canvasNonBlank && hasContextMenuBlock && hasLightingAndParticles ? 10_000L : 0L,
                $"canvasNonBlank={canvasNonBlank}, contextMenuBlocked={hasContextMenuBlock}, lightingParticles={hasLightingAndParticles}"),
            MakeCheck(task, "town_hub_economy_and_quests",
                hasTownEconomyQuests ? 10_000L : 0L,
                $"townChestMerchantQuestPortal={hasTownEconomyQuests}"),
            MakeCheck(task, "endless_seeded_procedural_dungeon",
                hasProceduralDungeon ? 10_000L : 0L,
                $"seededDungeonBossMinimap={hasProceduralDungeon}"),
            MakeCheck(task, "combat_persistence_and_browser_loop",
                hasPersistenceEquip && browserOk && runtimeErrors.Count == 0 ? 10_000L : 0L,
                $"localStorageAndEquip={hasPersistenceEquip}, runtimeErrors={runtimeErrors.Count}")
        };

        var eval = FinalizeEvaluation(task, compiled, negViolated, checks, runtimeErrors);
        if (!string.IsNullOrWhiteSpace(artifactSaveDirectory))
        {
            Directory.CreateDirectory(artifactSaveDirectory);
            if (previewPng is { Length: > 0 })
            {
                await File.WriteAllBytesAsync(Path.Combine(artifactSaveDirectory, "preview.png"), previewPng, ct).ConfigureAwait(false);
            }
            var batText = "@echo off\r\ncd /d \"%~dp0\"\r\nstart \"\" \"http://127.0.0.1:8765/index.html\"\r\npython -m http.server 8765\r\n";
            await File.WriteAllTextAsync(Path.Combine(artifactSaveDirectory, "start_pandalight_server.bat"), batText, Utf8NoBom, ct).ConfigureAwait(false);
            PersistAuxiliaryTaskFiles(artifactSaveDirectory, task, eval.CheckBreakdown);
        }
        return eval;
        }
        finally
        {
            if (tempExtractedDir is not null)
            {
                CodeHybridEvaluator.DeleteDirectoryBestEffort(tempExtractedDir);
            }
        }
    }

    // --- Shared Verification Helpers ---

    private static OneShotTaskEvaluation FinalizeEvaluation(
        OneShotTaskSpec task,
        bool compiled,
        bool negativeConstraintViolated,
        List<OneShotCheckResult> checks,
        List<string> extraDiagnostics)
    {
        var totalWeight = Math.Max(1, checks.Sum(c => c.Weight));
        var weightedSum = checks.Sum(c => (long)c.Weight * FixedPointStats.Clamp01Bps(c.ScoreBps));
        var weightedChecksBps = FixedPointStats.RoundDivToEven(weightedSum, totalWeight);
        var finalScoreBps = ScoringKernel.ScoreOneShotItem(compiled, negativeConstraintViolated, weightedChecksBps);

        var passedChecks = checks.Count(c => c.Passed);
        var passed = compiled && !negativeConstraintViolated && finalScoreBps >= 8_500L && passedChecks == checks.Count;

        var sb = new StringBuilder();
        sb.AppendLine($"Task={task.Id}, Compiled={compiled}, NegViolated={negativeConstraintViolated}, WeightedBps={weightedChecksBps}, FinalScoreBps={finalScoreBps}");
        foreach (var c in checks)
        {
            sb.AppendLine($"- [{(c.Passed ? "PASS" : "FAIL")}] {c.CheckId} (w={c.Weight}): {c.ScoreBps} bps — {c.Detail}");
        }

        if (extraDiagnostics.Count > 0)
        {
            sb.AppendLine("Diagnostics: " + EvaluatorChatSupport.Truncate(string.Join(" | ", extraDiagnostics), 1200));
        }

        return new OneShotTaskEvaluation(
            Compiled: compiled,
            NegativeConstraintViolated: negativeConstraintViolated,
            ScoreBps: finalScoreBps,
            Passed: passed,
            WeightedChecksBps: weightedChecksBps,
            PassedChecks: passedChecks,
            TotalChecks: checks.Count,
            VerificationLog: sb.ToString().Trim(),
            Metadata: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["taskId"] = task.Id,
                ["artifactType"] = task.ArtifactType,
                ["weightedChecksBps"] = weightedChecksBps.ToString(CultureInfo.InvariantCulture)
            },
            CheckBreakdown: checks);
    }

    private static OneShotCheckResult MakeCheck(OneShotTaskSpec task, string checkId, long scoreBps, string detail)
    {
        var spec = task.RubricChecks.FirstOrDefault(c => string.Equals(c.Id, checkId, StringComparison.OrdinalIgnoreCase));
        var weight = spec?.Weight ?? 20;
        var name = spec?.Name ?? checkId;
        return new OneShotCheckResult(checkId, name, weight, scoreBps, scoreBps == 10_000L, detail);
    }

    private static long ScoreFraction(long maxBps, int num, int den)
        => den <= 0 ? 0L : FixedPointStats.RoundDivToEven(maxBps * Math.Clamp(num, 0, den), den);

    private static async Task RunSingleHtmlInTempHttpBrowserAsync(
        string html,
        string browserPath,
        Func<CdpSession, string, Task> verifyAsync,
        CancellationToken ct)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "pandabench-oneshot-html-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(tempDir, "index.html"), html, Utf8NoBom, ct).ConfigureAwait(false);
            await HeadlessBrowserVerifier.VerifyDirectoryOverHttpAsync(
                browserPath,
                tempDir,
                (session, baseUrl) => verifyAsync(session, baseUrl + "index.html"),
                TimeSpan.FromSeconds(45),
                ct).ConfigureAwait(false);
        }
        finally
        {
            CodeHybridEvaluator.DeleteDirectoryBestEffort(tempDir);
        }
    }

    public static Task<(bool Compiled, string CompileLog)> CompileCppDirectoryAsync(
        string taskFolder,
        ToolchainInventory toolchain,
        CancellationToken ct = default)
        => SkateGameCppVerifier.CompileDirectoryAsync(taskFolder, toolchain, ct);

    private static void PrepareCleanTaskDirectory(string taskFolder)
    {
        if (Directory.Exists(taskFolder))
        {
            try
            {
                Directory.Delete(taskFolder, recursive: true);
            }
            catch
            {
                // Best-effort cleanup before fresh write.
            }
        }

        Directory.CreateDirectory(taskFolder);
    }

    private static void PersistSingleHtmlArtifact(
        string? artifactSaveDirectory,
        OneShotTaskSpec task,
        string html,
        byte[]? previewPng,
        IReadOnlyList<OneShotCheckResult> checks)
    {
        if (string.IsNullOrWhiteSpace(artifactSaveDirectory))
        {
            return;
        }

        Directory.CreateDirectory(artifactSaveDirectory);
        if (!string.IsNullOrWhiteSpace(html))
        {
            File.WriteAllText(Path.Combine(artifactSaveDirectory, "index.html"), html, Utf8NoBom);
        }

        if (previewPng is { Length: > 0 })
        {
            File.WriteAllBytes(Path.Combine(artifactSaveDirectory, "preview.png"), previewPng);
        }

        PersistAuxiliaryTaskFiles(artifactSaveDirectory, task, checks);
    }

    public static void PersistAuxiliaryTaskFiles(
        string artifactSaveDirectory,
        OneShotTaskSpec task,
        IReadOnlyList<OneShotCheckResult> checks)
    {
        Directory.CreateDirectory(artifactSaveDirectory);
        if (!string.IsNullOrWhiteSpace(task.PromptText))
        {
            File.WriteAllText(Path.Combine(artifactSaveDirectory, "prompt.txt"), task.PromptText, Utf8NoBom);
        }

        var json = JsonSerializer.Serialize(checks, ArtifactJsonOptions);
        File.WriteAllText(Path.Combine(artifactSaveDirectory, "rubric_breakdown.json"), json, Utf8NoBom);
    }

    private static void PersistPreliminaryArtifact(
        string? artifactSaveDirectory,
        OneShotTaskSpec task,
        string? fileName,
        string? content)
    {
        if (string.IsNullOrWhiteSpace(artifactSaveDirectory))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(artifactSaveDirectory);
            if (!string.IsNullOrWhiteSpace(task.PromptText))
            {
                File.WriteAllText(Path.Combine(artifactSaveDirectory, "prompt.txt"), task.PromptText, Utf8NoBom);
            }

            if (!string.IsNullOrWhiteSpace(fileName) && !string.IsNullOrWhiteSpace(content))
            {
                File.WriteAllText(Path.Combine(artifactSaveDirectory, fileName), content, Utf8NoBom);
            }
        }
        catch
        {
            // Best-effort preliminary persistence only.
        }
    }

    private static void PersistErrorTaskFiles(
        string artifactSaveDirectory,
        OneShotTaskSpec task,
        string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(artifactSaveDirectory))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(artifactSaveDirectory);
            if (!string.IsNullOrWhiteSpace(task.PromptText))
            {
                var promptPath = Path.Combine(artifactSaveDirectory, "prompt.txt");
                if (!File.Exists(promptPath))
                {
                    File.WriteAllText(promptPath, task.PromptText, Utf8NoBom);
                }
            }

            File.WriteAllText(Path.Combine(artifactSaveDirectory, "error.txt"), errorMessage, Utf8NoBom);
        }
        catch
        {
            // Best-effort error file persistence only.
        }
    }

    private static void CopyDirectoryContents(string sourceDir, string destDir)
    {
        foreach (var dir in Directory.EnumerateDirectories(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, dir);
            Directory.CreateDirectory(Path.Combine(destDir, rel));
        }

        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, file);
            var target = Path.Combine(destDir, rel);
            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            File.Copy(file, target, overwrite: true);
        }
    }

    private static async Task<(int Width, int NonZero, string Hash)> SampleCanvasHashAsync(CdpSession session, CancellationToken ct)
    {
        var probe = await session.EvaluateJsonAsync(@"(() => {
            const c = document.querySelector('canvas');
            if (!c) return { width: 0, nonZero: 0, hash: '0' };
            const w = c.width || c.clientWidth || 0;
            const h = c.height || c.clientHeight || 0;
            let nonZero = 0, hash = 2166136261;
            try {
                const ctx = c.getContext('2d');
                if (ctx && w > 0 && h > 0) {
                    const data = ctx.getImageData(0, 0, w, h).data;
                    const step = Math.max(4, Math.floor(data.length / 80000) * 4);
                    for (let i = 0; i < data.length; i += step) {
                        const px = (data[i] << 16) | (data[i+1] << 8) | data[i+2];
                        if (px !== 0) nonZero++;
                        hash = Math.imul(hash ^ px, 16777619) >>> 0;
                    }
                }
            } catch { nonZero = 100; }
            return { width: w, nonZero, hash: String(hash) };
        })()", ct).ConfigureAwait(false);

        var w = probe.TryGetProperty("width", out var wEl) ? wEl.GetInt32() : 0;
        var nz = probe.TryGetProperty("nonZero", out var nzEl) ? nzEl.GetInt32() : 0;
        var hash = probe.TryGetProperty("hash", out var hEl) ? hEl.GetString() ?? "0" : "0";
        return (w, nz, hash);
    }

    private static bool ContainsForbiddenFramework(string content)
    {
        foreach (var fw in ForbiddenFrameworks)
        {
            if (Regex.IsMatch(content, $@"(?:src|href|@import|from)\s*[=:(]\s*[""'][^""']*{Regex.Escape(fw)}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                return true;
            }
        }

        return false;
    }

    private static List<string> FindDisallowedExternalUrls(string content, bool allowGoogleFonts)
    {
        var bad = new List<string>();
        foreach (Match m in ExternalUrlRegex().Matches(content))
        {
            var url = m.Value;
            if (IsBenignXmlNamespaceUrl(url)) continue;
            if (url.StartsWith("http://127.0.0.1", StringComparison.OrdinalIgnoreCase)
                || url.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (allowGoogleFonts
                && (url.Contains("fonts.googleapis.com", StringComparison.OrdinalIgnoreCase)
                    || url.Contains("fonts.gstatic.com", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            bad.Add(url);
        }

        return bad;
    }

    private static List<string> FilterUnexpectedRuntimeRequests(IReadOnlyList<string> requests, bool allowGoogleFonts)
    {
        var bad = new List<string>();
        foreach (var url in requests)
        {
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (url.StartsWith("http://127.0.0.1", StringComparison.OrdinalIgnoreCase)
                || url.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (allowGoogleFonts
                && (url.Contains("fonts.googleapis.com", StringComparison.OrdinalIgnoreCase)
                    || url.Contains("fonts.gstatic.com", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            bad.Add(url);
        }

        return bad;
    }

    private static bool IsBenignXmlNamespaceUrl(string url)
        => url.StartsWith("http://www.w3.org/", StringComparison.OrdinalIgnoreCase)
           || url.StartsWith("https://www.w3.org/", StringComparison.OrdinalIgnoreCase)
           || url.StartsWith("http://ns.adobe.com/", StringComparison.OrdinalIgnoreCase);

    public static void CheckBuzzwords(string text, string location, List<string> violations)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        foreach (Match m in ForbiddenBuzzwordRegex().Matches(text))
        {
            var word = m.Value.Trim();
            if (word.EndsWith("vision", StringComparison.OrdinalIgnoreCase)
                && AllowedVisionSuffixWordsRegex().IsMatch(word))
            {
                continue;
            }

            violations.Add($"{location}:{word}");
        }
    }

    public static int CountWords(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        return WordTokenRegex().Matches(text).Count;
    }

    private static string StripHtmlTags(string html)
        => HtmlTagRegex().Replace(ScriptStyleRegex().Replace(html, " "), " ");

    private static string ReadContentIfFilePath(string contentOrPath)
    {
        if (!string.IsNullOrWhiteSpace(contentOrPath)
            && contentOrPath.Length < 260
            && !contentOrPath.Contains('\n')
            && File.Exists(contentOrPath))
        {
            return File.ReadAllText(contentOrPath, Encoding.UTF8);
        }

        return contentOrPath;
    }

    private static bool TrySliceHtmlDocument(string text, out string html)
    {
        html = string.Empty;
        var docIdx = text.IndexOf("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase);
        if (docIdx < 0)
        {
            docIdx = text.IndexOf("<html", StringComparison.OrdinalIgnoreCase);
        }

        var endIdx = text.LastIndexOf("</html>", StringComparison.OrdinalIgnoreCase);
        if (docIdx >= 0 && endIdx > docIdx)
        {
            html = text[docIdx..(endIdx + "</html>".Length)].Trim();
            return true;
        }

        return false;
    }

    private static bool IsCppFence(string lang) => lang.Trim().ToLowerInvariant() switch
    {
        "cpp" or "c++" or "cxx" or "cc" or "c" => true,
        _ => false
    };

    private static string? SanitizeRelativePath(string rootDir, string relPath)
    {
        var cleaned = relPath.Trim().Trim('`', '"', '\'').Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        if (string.IsNullOrWhiteSpace(cleaned) || Path.IsPathRooted(cleaned))
        {
            return null;
        }

        var full = Path.GetFullPath(Path.Combine(rootDir, cleaned));
        var rootWithSep = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDir)) + Path.DirectorySeparatorChar;
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return full.StartsWith(rootWithSep, cmp) ? full : null;
    }

    private static string UnwrapSingleFenceIfWrapped(string text)
    {
        var trimmed = text.Trim();
        var blocks = LenientJsonRepair.ExtractFencedBlocks(trimmed);
        if (blocks.Count == 1 && blocks[0].Start < 40 && trimmed.Length - blocks[0].End < 10)
        {
            return blocks[0].Content.Trim('\r', '\n');
        }

        return trimmed;
    }

    private static string? TryExtractPathFromFenceLang(string lang)
    {
        if (string.IsNullOrWhiteSpace(lang)) return null;
        var m = FenceInfoPathRegex().Match(lang.Trim());
        return m.Success ? m.Groups["path"].Value.Trim() : null;
    }

    private static string BuildSystemPrompt(OneShotTaskSpec task)
    {
        if (string.Equals(task.ArtifactType, "multifile_html", StringComparison.OrdinalIgnoreCase))
        {
            return "You are an autonomous senior software engineer. Output all files completely using explicit `=== FILE: relative/path.ext ===` markers before each file's contents. Do not truncate or omit any file.";
        }

        if (string.Equals(task.ArtifactType, "cpp20_win32", StringComparison.OrdinalIgnoreCase))
        {
            return "You are an expert C++20 systems and graphics engineer. Output the complete, self-contained single `.cpp` source file inside a ```cpp fenced code block with zero external dependencies.";
        }

        return "Follow all requirements strictly and output ONLY the complete, self-contained HTML file from <!DOCTYPE html> to </html> with no surrounding prose or stubs.";
    }

    private static bool ContainsNativeBrowserDialogCall(string source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return false;
        }

        foreach (Match m in NativeDialogCandidateRegex().Matches(source))
        {
            if (m.Groups["recv"].Success)
            {
                return true;
            }

            var prefixStart = Math.Max(0, m.Index - 24);
            var prefix = source.Substring(prefixStart, m.Index - prefixStart);
            if (Regex.IsMatch(prefix, @"\bfunction\s+$", RegexOptions.CultureInvariant))
            {
                continue;
            }

            // Skip ES6 object/class method definitions such as `confirm(o) { ... }`.
            var openParen = m.Index + m.Length - 1;
            var depth = 0;
            var idx = openParen;
            char quote = '\0';
            while (idx < source.Length)
            {
                var ch = source[idx];
                if (quote != '\0')
                {
                    if (ch == '\\')
                    {
                        idx += 2;
                        continue;
                    }
                    if (ch == quote)
                    {
                        quote = '\0';
                    }
                }
                else
                {
                    if (ch is '\'' or '"' or '`')
                    {
                        quote = ch;
                    }
                    else if (ch == '(')
                    {
                        depth++;
                    }
                    else if (ch == ')')
                    {
                        depth--;
                        if (depth == 0)
                        {
                            idx++;
                            break;
                        }
                    }
                }
                idx++;
            }

            while (idx < source.Length && char.IsWhiteSpace(source[idx]))
            {
                idx++;
            }

            if (idx < source.Length && source[idx] == '{')
            {
                continue;
            }

            return true;
        }

        return false;
    }

    [GeneratedRegex(@"(?:\/\/|\/\*+|<!--|#)\s*(?i:todo|fixme)\b|\b(?:TODO|FIXME)\b(?!\s*\.(?i:txt|md|json|html|css|js)\b)|(?<![.\w$'""-])PLACEHOLDER(?!\s*[=:]|[\w$'""-])", RegexOptions.CultureInvariant)]
    private static partial Regex TodoStubRegex();

    [GeneratedRegex(@"(?:(?<recv>\b(?:window|self|globalThis)\s*\.\s*)|(?<!\.\s*))\b(?:alert|prompt|confirm)\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex NativeDialogCandidateRegex();

    [GeneratedRegex(@"\b(?:window\.)?alert\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex WindowAlertRegex();

    [GeneratedRegex(@"--[a-zA-Z0-9_-]+\s*:", RegexOptions.CultureInvariant)]
    private static partial Regex CssVariableRegex();

    [GeneratedRegex(@"https?://[^\s""'<>)]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExternalUrlRegex();

    [GeneratedRegex(@"[\p{L}\p{N}]*(?:gamechanger|revolution(?:ä|ae)r|synergie|zukunftsorientiert|nachhaltig|bahnbrechend|innovativ|einzigartig|vision)[\p{L}\p{N}]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForbiddenBuzzwordRegex();

    [GeneratedRegex(@"^(?:re|pro|di|super|tele|sub|euro|inter|in)vision", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AllowedVisionSuffixWordsRegex();

    [GeneratedRegex(@"[\p{L}\p{N}]+(?:[-'][\p{L}\p{N}]+)*", RegexOptions.CultureInvariant)]
    private static partial Regex WordTokenRegex();

    [GeneratedRegex(@"<(?:script|style)\b[^>]*>.*?</(?:script|style)>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex ScriptStyleRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"^(?:===|---)\s*FILE:\s*(?<path>.+?)\s*(?:===|---)$|^(?://|#)\s*FILE:\s*(?<path>.+?)\s*$|^<!--\s*FILE:\s*(?<path>.+?)\s*-->$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitFileMarkerRegex();

    [GeneratedRegex(@"^(?:[a-zA-Z0-9_+-]+[:\s]+)?(?<path>[a-zA-Z0-9_./\\-]+\.[a-zA-Z0-9]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex FenceInfoPathRegex();

    [GeneratedRegex(@"(?:#+\s*(?:File:\s*)?|\*\*|`)(?<path>[a-zA-Z0-9_./\\-]+\.[a-zA-Z0-9]+)(?:\*\*|`)?\s*:?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeadingFilePathRegex();
}
