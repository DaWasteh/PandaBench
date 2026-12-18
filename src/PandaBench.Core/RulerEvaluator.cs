using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PandaBench.Core;

public sealed record RulerScoreOutcome(
    long ScoreBps,
    bool Passed,
    int PassedAssertions,
    int TotalAssertions,
    long[]? DepthQuartiles,
    string Diagnostic,
    Dictionary<string, string> Metadata);

public sealed record RulerEvaluationResult(
    PillarSummaryResult Summary,
    RulerDiagnosticsSummary Diagnostics);

/// <summary>
/// Evaluates Pillar 2 (<c>ruler_ctx</c>) across 32K..512K tiers with a strict Dual-Ceiling
/// Anti-OOM Gate (skipping tiers above model native or server slot limits with 0 HTTP calls),
/// dynamic HTTP 400/413 cutoff tracking, lenient JSON scoring, and 6-tier AUCC diagnostics.
/// </summary>
public static partial class RulerEvaluator
{
    private static readonly int[] CanonicalSixTiers = [32_768, 65_536, 131_072, 262_144, 430_080, 524_288];
    private static readonly int[] CanonicalSevenTiers = [32_768, 65_536, 131_072, 262_144, 430_080, 524_288, 1_048_576];
    private static readonly int[] CanonicalEightTiers = [32_768, 65_536, 131_072, 262_144, 430_080, 524_288, 786_432, 1_048_576];

    public static async Task<RulerEvaluationResult> EvaluateAsync(
        RulerSpec spec,
        BenchmarkOptions options,
        LlamaCppClient client,
        ServerRuntimeInfo? runtime,
        Action<string>? progress = null,
        IProgress<ChatStreamDelta>? streamProgress = null,
        CancellationToken cancellationToken = default,
        CancellationToken manualAbortToken = default,
        Action<PillarItemResult>? itemCompleted = null,
        IReadOnlySet<string>? itemIdFilter = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(client);

        var pillarSw = Stopwatch.StartNew();
        var activeTierFilter = ResolveActiveTiers(spec, options);

        var selectedTasks = spec.TaskMatrix
            .Select((task, originalIndex) => (Task: task, OriginalIndex: originalIndex))
            .Where(x => options.SuiteProfile == SuiteProfileKind.QuickScreening
                ? (x.Task.QuickSubset || (options.QuickRulerTiers.Count > 0 && activeTierFilter.Contains(x.Task.TierTokens)))
                : activeTierFilter.Contains(x.Task.TierTokens))
            .OrderBy(x => x.Task.TierTokens)
            .ThenBy(x => x.OriginalIndex)
            .ToList();

        if (itemIdFilter is { Count: > 0 })
        {
            selectedTasks = selectedTasks.Where(x => itemIdFilter.Contains(x.Task.Id)).ToList();
        }

        var modelMax = runtime?.EffectiveModelMaxContextSize is > 0 ? runtime.EffectiveModelMaxContextSize : null;
        var serverMax = runtime?.EffectiveServerContextSize;
        var effectiveMax = runtime?.EffectiveTestableContextSize is > 0 ? runtime.EffectiveTestableContextSize : null;
        var headroom = options.RulerHeadroomTokens > 0 ? options.RulerHeadroomTokens : spec.Tiers.HeadroomTokens;

        // Only calibrate tokens over /tokenize if at least one task is within context ceiling.
        var anyExecutable = selectedTasks.Any(x =>
            (modelMax is null || x.Task.TierTokens <= modelMax.Value)
            && (serverMax is null || x.Task.TierTokens <= serverMax.Value));

        var calibration = anyExecutable
            ? await RulerGenerator.CalibrateTokensAsync(spec, client, options.ServerUrl, options.Model, cancellationToken).ConfigureAwait(false)
            : RulerGenerator.CreateEstimatedCalibration(spec);

        var endpoint = new EvaluatorEndpointState(options.ServerUrl, options.Model, options.ServerApiKey);
        var reqOptions = options.ToLlamaRequestOptions() with
        {
            MaxTokens = options.MaxTokens > 0 ? options.MaxTokens : BenchmarkDefaults.DefaultStructuredTaskMaxTokens,
            SkipResponseFormat = options.SkipResponseFormat
        };

        int? dynamicServerCutoff = null;
        var indexedResults = new List<(int OriginalIndex, PillarItemResult Item)>(selectedTasks.Count);

        for (var i = 0; i < selectedTasks.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (manualAbortToken.IsCancellationRequested)
            {
                break;
            }

            var (task, origIndex) = selectedTasks[i];
            var tierLabel = ServerRuntimeInfo.FormatContextSize(task.TierTokens);

            // Dual-Ceiling Anti-OOM Gate (0 HTTP calls if tier exceeds model native or server ceiling).
            if (modelMax is int mMax && task.TierTokens > mMax)
            {
                progress?.Invoke($"[ruler_ctx] ({i + 1}/{selectedTasks.Count}) {task.Id} SKIPPED (model native limit {mMax:N0} < {task.TierTokens:N0})");
                var skippedModelItem = CreateSkippedItem(
                    task,
                    tierLabel,
                    status: "SkippedModelContextLimit",
                    reason: $"Tier {task.TierTokens:N0} exceeds model native context limit {mMax:N0}.",
                    calibrationMode: calibration.Mode);
                indexedResults.Add((origIndex, skippedModelItem));
                itemCompleted?.Invoke(skippedModelItem);
                continue;
            }

            if (serverMax is int sMax && task.TierTokens > sMax)
            {
                progress?.Invoke($"[ruler_ctx] ({i + 1}/{selectedTasks.Count}) {task.Id} SKIPPED (server n_ctx {sMax:N0} < {task.TierTokens:N0})");
                var skippedServerItem = CreateSkippedItem(
                    task,
                    tierLabel,
                    status: "SkippedServerContextLimit",
                    reason: $"Tier {task.TierTokens:N0} exceeds server context window {sMax:N0}.",
                    calibrationMode: calibration.Mode);
                indexedResults.Add((origIndex, skippedServerItem));
                itemCompleted?.Invoke(skippedServerItem);
                continue;
            }

            if (dynamicServerCutoff is int dynCut && task.TierTokens >= dynCut)
            {
                progress?.Invoke($"[ruler_ctx] ({i + 1}/{selectedTasks.Count}) {task.Id} SKIPPED (dynamic server cutoff {dynCut:N0})");
                var skippedDynItem = CreateSkippedItem(
                    task,
                    tierLabel,
                    status: "SkippedServerContextLimit",
                    reason: $"Tier {task.TierTokens:N0} skipped after earlier server context-exceeded error at {dynCut:N0}.",
                    calibrationMode: calibration.Mode);
                indexedResults.Add((origIndex, skippedDynItem));
                itemCompleted?.Invoke(skippedDynItem);
                continue;
            }

            progress?.Invoke($"[ruler_ctx] ({i + 1}/{selectedTasks.Count}) {task.Id} ({task.Family} @ {tierLabel})");

            var itemSw = Stopwatch.StartNew();
            var generated = await RulerGenerator.GenerateTaskAsync(
                spec,
                task,
                calibration,
                effectiveMaxContextSize: effectiveMax,
                headroomTokensOverride: headroom,
                runSeed: options.Seed,
                client: client,
                serverUrl: endpoint.ServerUrl,
                model: endpoint.Model,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            var messages = new List<ChatMessageInput>(2)
            {
                ChatMessageInput.System(generated.SystemPrompt),
                ChatMessageInput.User(generated.UserPrompt)
            };

            try
            {
                var completion = await EvaluatorChatSupport.SendWithCrashRecoveryAsync(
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

                itemSw.Stop();

                var (cleanOutput, inlineReasoning) = LenientJsonRepair.ExtractInlineThinkBlocks(completion.AssistantContent);
                var thinking = EvaluatorChatSupport.CombineThinking(completion, inlineReasoning);
                var scored = ScoreRulerResponse(generated, cleanOutput);

                EvaluatorChatSupport.ExtractTelemetry(completion, out var pt, out var ct, out var pps, out var gps, out var dr);
                var thinkingLoopDetected = EvaluatorChatSupport.IsThinkingLoop(completion, cleanOutput, thinking);
                var truncatedInThinking = EvaluatorChatSupport.IsTruncatedInThinking(completion, cleanOutput, thinking);
                EvaluatorChatSupport.RecordResponseTelemetryMetadata(scored.Metadata, completion, thinkingLoopDetected, truncatedInThinking);
                var verificationLog = scored.Diagnostic;
                if (string.IsNullOrWhiteSpace(cleanOutput) && !scored.Passed && scored.ScoreBps == 0)
                {
                    verificationLog = thinkingLoopDetected
                        ? "Aborted due to suspected thinking loop before emitting JSON answer."
                        : truncatedInThinking
                            ? "Truncated inside <think> (max_tokens / n_ctx reached) before emitting JSON answer."
                            : "Model emitted empty assistant answer (no JSON object to parse).";
                }
                scored.Metadata["calibrationMode"] = generated.TokenCalibrationMode;
                scored.Metadata["estimatedPromptTokens"] = generated.EstimatedPromptTokens.ToString(CultureInfo.InvariantCulture);
                scored.Metadata["safeTierBudgetTokens"] = generated.SafeTierBudgetTokens.ToString(CultureInfo.InvariantCulture);
                if (generated.MeasuredTokenCount.HasValue)
                {
                    scored.Metadata["measuredTokenCount"] = generated.MeasuredTokenCount.Value.ToString(CultureInfo.InvariantCulture);
                }

                var status = scored.Passed
                    ? "Passed"
                    : scored.ScoreBps > 0
                        ? "Partial"
                        : "Failed";

                var itemResult = ReasoningAnalyticsCalculator.EnrichItem(new PillarItemResult
                {
                    ItemId = task.Id,
                    PillarId = PillarId.RulerCtx,
                    Category = task.Family,
                    SubCategory = tierLabel,
                    Tier = task.TierTokens.ToString(CultureInfo.InvariantCulture),
                    ScoreBps = scored.ScoreBps,
                    Passed = scored.Passed,
                    Status = status,
                    SkippedDueToContextLimit = false,
                    Compiled = true,
                    PassedAssertions = scored.PassedAssertions,
                    TotalAssertions = scored.TotalAssertions,
                    DurationMs = itemSw.ElapsedMilliseconds,
                    PromptTokens = pt ?? generated.MeasuredTokenCount ?? generated.EstimatedPromptTokens,
                    CompletionTokens = ct,
                    ThinkingLoopDetected = thinkingLoopDetected,
                    TruncatedInThinking = truncatedInThinking,
                    PrefillTokPerSec = pps,
                    GenTokPerSec = gps,
                    DraftAcceptanceRate = dr,
                    RawPrompt = generated.UserPrompt,
                    RawThinking = thinking,
                    RawAssistantOutput = completion.AssistantContent,
                    VerificationLog = verificationLog,
                    DepthQuartiles = scored.DepthQuartiles,
                    Metadata = scored.Metadata
                });
                indexedResults.Add((origIndex, itemResult));
                itemCompleted?.Invoke(itemResult);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || manualAbortToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (IsContextExceededException(ex))
            {
                itemSw.Stop();
                dynamicServerCutoff = dynamicServerCutoff.HasValue
                    ? Math.Min(dynamicServerCutoff.Value, task.TierTokens)
                    : task.TierTokens;

                progress?.Invoke($"[ruler_ctx] {task.Id} hit server context ceiling; skipping {task.TierTokens:N0} and higher tiers.");
                var dynSkipped = CreateSkippedItem(
                    task,
                    tierLabel,
                    status: "SkippedServerContextLimit",
                    reason: $"Server rejected prompt for context ceiling: {EvaluatorChatSupport.Truncate(ex.Message, 300)}",
                    calibrationMode: generated.TokenCalibrationMode,
                    durationMs: itemSw.ElapsedMilliseconds);
                indexedResults.Add((origIndex, dynSkipped));
                itemCompleted?.Invoke(dynSkipped);
            }
            catch (Exception ex)
            {
                itemSw.Stop();
                var errorItem = new PillarItemResult
                {
                    ItemId = task.Id,
                    PillarId = PillarId.RulerCtx,
                    Category = task.Family,
                    SubCategory = tierLabel,
                    Tier = task.TierTokens.ToString(CultureInfo.InvariantCulture),
                    ScoreBps = 0L,
                    Passed = false,
                    Status = "Error",
                    DurationMs = itemSw.ElapsedMilliseconds,
                    PromptTokens = generated.EstimatedPromptTokens,
                    RawPrompt = generated.UserPrompt,
                    VerificationLog = $"Request failed: {ex.Message}",
                    Metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["calibrationMode"] = generated.TokenCalibrationMode
                    }
                };
                indexedResults.Add((origIndex, errorItem));
                itemCompleted?.Invoke(errorItem);
            }
        }

        pillarSw.Stop();

        var orderedItems = indexedResults
            .OrderBy(x => x.OriginalIndex)
            .Select(x => x.Item)
            .ToList();

        var scheduledTiers = selectedTasks.Select(x => x.Task.TierTokens).Distinct().OrderBy(t => t).ToList();
        return BuildSummaryAndDiagnostics(
            spec,
            orderedItems,
            runtime,
            calibration.Mode,
            dynamicServerCutoff,
            pillarSw.ElapsedMilliseconds,
            scheduledTiers);
    }

    public static RulerEvaluationResult BuildSummaryAndDiagnostics(
        RulerSpec spec,
        IReadOnlyList<PillarItemResult> orderedItems,
        ServerRuntimeInfo? runtime,
        string tokenCalibrationMode = "estimated",
        int? dynamicServerCutoff = null,
        long durationMs = 0,
        IReadOnlyList<int>? scheduledTiersOverride = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(orderedItems);

        var diagnostics = SummarizeDiagnostics(
            spec,
            orderedItems,
            runtime,
            tokenCalibrationMode,
            dynamicServerCutoff);

        var scheduledTiers = scheduledTiersOverride is { Count: > 0 }
            ? scheduledTiersOverride.OrderBy(t => t).Distinct().ToList()
            : orderedItems
                .Select(i => int.TryParse(i.Tier, NumberStyles.Integer, CultureInfo.InvariantCulture, out var t) ? t : 0)
                .Where(t => t > 0)
                .Distinct()
                .OrderBy(t => t)
                .ToList();
        var isFullSchedule = CanonicalEightTiers.All(t => scheduledTiers.Contains(t))
                             || (CanonicalSevenTiers.All(t => scheduledTiers.Contains(t)) && !scheduledTiers.Contains(786_432))
                             || (CanonicalSixTiers.All(t => scheduledTiers.Contains(t)) && !scheduledTiers.Contains(786_432) && !scheduledTiers.Contains(1_048_576));
        var pillarScoreBps = isFullSchedule
            ? diagnostics.FullAucc6Bps
            : ComputeScheduledLogTrapezoidalAucc(scheduledTiers, diagnostics.Tiers);

        var executedItems = orderedItems.Count(i => !i.SkippedDueToContextLimit);
        var skippedItems = orderedItems.Count(i => i.SkippedDueToContextLimit);
        var passedItems = orderedItems.Count(i => !i.SkippedDueToContextLimit && i.Passed);
        var (wilsonLo, wilsonHi) = FixedPointStats.Wilson95Bps(passedItems, executedItems);

        var summary = new PillarSummaryResult
        {
            PillarId = PillarId.RulerCtx,
            DisplayName = PillarId.DisplayName(PillarId.RulerCtx),
            ScoreBps = pillarScoreBps,
            WilsonLowerBps = wilsonLo,
            WilsonUpperBps = wilsonHi,
            ExecutedItems = executedItems,
            PassedItems = passedItems,
            SkippedItems = skippedItems,
            TotalItems = orderedItems.Count,
            DurationMs = durationMs,
            Items = orderedItems.ToList()
        };

        return new RulerEvaluationResult(summary, diagnostics);
    }

    public static RulerDiagnosticsSummary SummarizeDiagnostics(
        RulerSpec spec,
        IReadOnlyList<PillarItemResult> items,
        ServerRuntimeInfo? runtime,
        string tokenCalibrationMode = "estimated",
        int? dynamicServerCutoff = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(items);

        var allTiers = spec.Tiers.AllTiers.Count > 0
            ? spec.Tiers.AllTiers.OrderBy(t => t).ToList()
            : CanonicalSixTiers.ToList();

        var tierStatsList = new List<RulerTierStats>(allTiers.Count);
        var tierScoreMap = new Dictionary<int, long>();

        foreach (var tierTokens in allTiers)
        {
            var tierStr = tierTokens.ToString(CultureInfo.InvariantCulture);
            var tierItems = items.Where(i => string.Equals(i.Tier, tierStr, StringComparison.Ordinal)).ToList();
            var executed = tierItems.Where(i => !i.SkippedDueToContextLimit).ToList();
            var skipped = tierItems.Count(i => i.SkippedDueToContextLimit);

            long meanScore = 0;
            if (executed.Count > 0)
            {
                var sum = executed.Sum(i => i.ScoreBps);
                meanScore = FixedPointStats.RoundDivToEven(sum, executed.Count);
            }

            long FamilyScore(string fam)
            {
                var match = executed.Where(i => string.Equals(i.Category, fam, StringComparison.OrdinalIgnoreCase)).ToList();
                return match.Count == 0 ? 0L : FixedPointStats.RoundDivToEven(match.Sum(m => m.ScoreBps), match.Count);
            }

            var prefillVals = executed.Where(i => i.PrefillTokPerSec.HasValue).Select(i => i.PrefillTokPerSec!.Value).ToList();
            var genVals = executed.Where(i => i.GenTokPerSec.HasValue).Select(i => i.GenTokPerSec!.Value).ToList();

            tierScoreMap[tierTokens] = meanScore;
            tierStatsList.Add(new RulerTierStats
            {
                TierTokens = tierTokens,
                Label = ServerRuntimeInfo.FormatContextSize(tierTokens),
                ExecutedCount = executed.Count,
                SkippedContextLimitCount = skipped,
                MeanScoreBps = meanScore,
                MkNiahBps = FamilyScore("MK-NIAH"),
                MvHopBps = FamilyScore("MV-HOP"),
                FreqAggBps = FamilyScore("FREQ-AGG"),
                QaSynthBps = FamilyScore("QA-SYNTH"),
                MeanPrefillTokPerSec = prefillVals.Count > 0 ? Math.Round(prefillVals.Average(), 2) : null,
                MeanGenTokPerSec = genVals.Count > 0 ? Math.Round(genVals.Average(), 2) : null
            });
        }

        long GetTierScore(int t) => tierScoreMap.TryGetValue(t, out var s) ? s : 0L;

        var s32 = GetTierScore(32_768);
        var s64 = GetTierScore(65_536);
        var s128 = GetTierScore(131_072);
        var s256 = GetTierScore(262_144);
        var s420 = GetTierScore(430_080);
        var s512 = GetTierScore(524_288);
        var s768 = GetTierScore(786_432);
        var s1024 = GetTierScore(1_048_576);
        var has768 = allTiers.Contains(786_432) && items.Any(i => string.Equals(i.Tier, "786432", StringComparison.Ordinal));
        var has1024 = allTiers.Contains(1_048_576) && items.Any(i => string.Equals(i.Tier, "1048576", StringComparison.Ordinal));

        var fullAucc6 = (has768 && has1024)
            ? ScoringKernel.RulerAucc8Bps(s32, s64, s128, s256, s420, s512, s768, s1024)
            : has1024
                ? ScoringKernel.RulerAucc7Bps(s32, s64, s128, s256, s420, s512, s1024)
                : ScoringKernel.RulerAucc6Bps(s32, s64, s128, s256, s420, s512);
        var upTo420 = ScoringKernel.RulerAuccUpTo420kBps(s32, s64, s128, s256, s420);
        var working100kPlus = (has768 && has1024)
            ? ScoringKernel.RulerWorking100kPlus8Bps(s128, s256, s420, s512, s768, s1024)
            : has1024
                ? ScoringKernel.RulerWorking100kPlus7Bps(s128, s256, s420, s512, s1024)
                : ScoringKernel.RulerWorking100kPlusBps(s128, s256, s420, s512);
        var effCtxK = (has768 && has1024)
            ? ScoringKernel.EffectiveContextK8(s32, s64, s128, s256, s420, s512, s768, s1024)
            : has1024
                ? ScoringKernel.EffectiveContextK7(s32, s64, s128, s256, s420, s512, s1024)
                : ScoringKernel.EffectiveContextK6(s32, s64, s128, s256, s420, s512);
        var kneeK = (has768 && has1024)
            ? ScoringKernel.DegradationKneeK8(s32, s64, s128, s256, s420, s512, s768, s1024)
            : has1024
                ? ScoringKernel.DegradationKneeK7(s32, s64, s128, s256, s420, s512, s1024)
                : ScoringKernel.DegradationKneeK6(s32, s64, s128, s256, s420, s512);

        var modelNative = runtime?.EffectiveModelMaxContextSize is > 0 ? runtime.EffectiveModelMaxContextSize : null;
        var serverCtx = runtime?.ContextSize is > 0 ? runtime.ContextSize : dynamicServerCutoff;
        var effectiveMax = (serverCtx, modelNative) switch
        {
            (int s, int m) => (int?)Math.Min(s, m),
            (int s, null) => s,
            (null, int m) => m,
            _ => null
        };

        var executedTierPoints = tierStatsList
            .Where(t => t.ExecutedCount > 0 && (effectiveMax is null || t.TierTokens <= effectiveMax.Value))
            .OrderBy(t => t.TierTokens)
            .Select(t => (t.TierTokens, t.MeanScoreBps))
            .ToList();

        var measuredWithinCtxAucc = ComputeLogTrapezoidalAucc(executedTierPoints);
        var maxEvaluatedTier = tierStatsList.Where(t => t.ExecutedCount > 0).Select(t => t.TierTokens).DefaultIfEmpty(0).Max();
        var maxEvalScore = maxEvaluatedTier > 0 ? GetTierScore(maxEvaluatedTier) : 0L;

        var drop32ToMax = maxEvaluatedTier > 0 ? ScoringKernel.RulerDropBps(s32, maxEvalScore) : 0L;
        var retentionMaxVs32 = maxEvaluatedTier > 0 ? ScoringKernel.RulerRetentionBps(s32, maxEvalScore) : 0L;

        var depthQuartiles = new long[4];
        var mkExecuted = items
            .Where(i => !i.SkippedDueToContextLimit
                        && string.Equals(i.Category, "MK-NIAH", StringComparison.OrdinalIgnoreCase)
                        && i.DepthQuartiles is { Length: 4 })
            .ToList();
        if (mkExecuted.Count > 0)
        {
            for (var q = 0; q < 4; q++)
            {
                var qSum = mkExecuted.Sum(i => i.DepthQuartiles![q]);
                depthQuartiles[q] = FixedPointStats.RoundDivToEven(qSum, mkExecuted.Count);
            }
        }

        var ceilingReason = runtime?.ContextLimitReason ?? (dynamicServerCutoff.HasValue ? "server_runtime_cutoff" : "unknown");

        return new RulerDiagnosticsSummary
        {
            Tiers = tierStatsList,
            FullAucc6Bps = fullAucc6,
            UpTo420kAuccBps = upTo420,
            Working100kPlusBps = working100kPlus,
            MeasuredWithinCtxAuccBps = measuredWithinCtxAucc,
            Drop32kToMaxBps = drop32ToMax,
            RetentionMaxVs32kBps = retentionMaxVs32,
            EffectiveContextK = effCtxK,
            DegradationKneeK = kneeK,
            ServerContextSize = serverCtx,
            ModelNativeContextSize = modelNative,
            EffectiveMaxContextSize = effectiveMax,
            ContextCeilingReason = ceilingReason,
            MaxEvaluatedTierTokens = maxEvaluatedTier,
            DepthQuartilesBps = depthQuartiles,
            TokenCalibrationMode = tokenCalibrationMode
        };
    }

    public static RulerScoreOutcome ScoreRulerResponse(RulerGeneratedTask generated, string assistantOutput)
    {
        ArgumentNullException.ThrowIfNull(generated);
        var (clean, _) = LenientJsonRepair.ExtractInlineThinkBlocks(assistantOutput);
        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        JsonDocument? doc = null;
        IReadOnlyList<string> repairs = Array.Empty<string>();
        var candidates = LenientJsonRepair.ExtractBalancedJsonCandidates(clean);
        foreach (var candidate in candidates)
        {
            var parsed = LenientJsonRepair.TryParseDocument(candidate, out var r);
            if (parsed is not null)
            {
                if (parsed.RootElement.ValueKind == JsonValueKind.Object)
                {
                    doc?.Dispose();
                    doc = parsed;
                    repairs = r;
                    if (MatchesExpectedFamilyShape(generated.Task.Family, doc.RootElement))
                    {
                        break;
                    }
                }
                else
                {
                    parsed.Dispose();
                }
            }
        }

        if (doc is null && !string.IsNullOrWhiteSpace(clean))
        {
            doc = LenientJsonRepair.TryParseDocument(clean, out repairs);
        }

        if (repairs.Count > 0)
        {
            metadata["jsonRepairs"] = string.Join(",", repairs);
        }

        using (doc)
        {
            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new RulerScoreOutcome(
                    0L,
                    false,
                    0,
                    generated.Task.Family.Equals("MK-NIAH", StringComparison.OrdinalIgnoreCase) ? 4 : 1,
                    generated.Task.Family.Equals("MK-NIAH", StringComparison.OrdinalIgnoreCase) ? [0, 0, 0, 0] : null,
                    "Failed to parse valid JSON object from response.",
                    metadata);
            }

            var root = doc.RootElement;
            return generated.Task.Family.ToUpperInvariant() switch
            {
                "MK-NIAH" => ScoreMkNiah(generated, root, metadata),
                "MV-HOP" => ScoreMvHop(generated, root, metadata),
                "FREQ-AGG" => ScoreFreqAgg(generated, root, metadata),
                "QA-SYNTH" => ScoreQaSynth(generated, root, metadata),
                _ => new RulerScoreOutcome(0L, false, 0, 1, null, $"Unknown family '{generated.Task.Family}'.", metadata)
            };
        }
    }

    private static bool MatchesExpectedFamilyShape(string family, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return false;
        return family.ToUpperInvariant() switch
        {
            "MK-NIAH" => root.EnumerateObject().Any(p => p.Name.StartsWith("OMNI-", StringComparison.OrdinalIgnoreCase)),
            "MV-HOP" => TryGetPropertyCaseInsensitive(root, "terminal", out _) || TryGetPropertyCaseInsensitive(root, "hops", out _),
            "FREQ-AGG" => TryGetPropertyCaseInsensitive(root, "top3", out _),
            "QA-SYNTH" => TryGetPropertyCaseInsensitive(root, "answer", out _),
            _ => true
        };
    }

    private static RulerScoreOutcome ScoreMkNiah(
        RulerGeneratedTask generated,
        JsonElement root,
        Dictionary<string, string> metadata)
    {
        var keys = generated.MkNiahOrderedKeys ?? [];
        var expectedMap = generated.MkNiahExpectedMap ?? new Dictionary<string, string>();
        var total = Math.Max(1, keys.Count);
        var keyScores = new long[keys.Count];
        var matched = 0;

        for (var i = 0; i < keys.Count; i++)
        {
            var key = keys[i];
            var expVal = expectedMap.GetValueOrDefault(key, string.Empty);
            if (TryGetPropertyCaseInsensitive(root, key, out var valEl))
            {
                var actual = valEl.ValueKind == JsonValueKind.String
                    ? (valEl.GetString() ?? string.Empty).Trim()
                    : valEl.GetRawText().Trim();
                if (string.Equals(actual, expVal, StringComparison.OrdinalIgnoreCase))
                {
                    matched++;
                    keyScores[i] = 10_000L;
                }
            }
        }

        // Collapse N key hits (8 -> 4) into DepthQuartiles[4] so summary DepthQuartilesBps stays aligned.
        var quartiles = new long[4];
        for (var q = 0; q < 4; q++)
        {
            var start = (q * keys.Count) / 4;
            var end = ((q + 1) * keys.Count) / 4;
            if (end <= start)
            {
                quartiles[q] = start < keyScores.Length ? keyScores[start] : 0L;
            }
            else
            {
                var sum = 0L;
                for (var k = start; k < end; k++)
                {
                    sum += keyScores[k];
                }

                quartiles[q] = FixedPointStats.RoundDivToEven(sum, end - start);
            }
        }

        var scoreBps = FixedPointStats.RoundDivToEven(10_000L * matched, total);
        var passed = matched == keys.Count && keys.Count > 0;
        metadata["matchedKeys"] = $"{matched}/{keys.Count}";
        return new RulerScoreOutcome(
            scoreBps,
            passed,
            matched,
            keys.Count,
            quartiles,
            $"MK-NIAH matched {matched}/{keys.Count} keys (quartiles=[{string.Join(",", quartiles)}]).",
            metadata);
    }

    private static RulerScoreOutcome ScoreMvHop(
        RulerGeneratedTask generated,
        JsonElement root,
        Dictionary<string, string> metadata)
    {
        var expectedTerminal = generated.MvHopExpectedTerminal ?? string.Empty;
        var expectedChain = generated.MvHopExpectedChain ?? [];

        var actualTerminal = TryGetPropertyCaseInsensitive(root, "terminal", out var termEl)
            ? (termEl.ValueKind == JsonValueKind.String ? termEl.GetString() ?? string.Empty : termEl.GetRawText()).Trim()
            : string.Empty;

        if (!string.IsNullOrEmpty(expectedTerminal)
            && string.Equals(actualTerminal, expectedTerminal, StringComparison.OrdinalIgnoreCase))
        {
            metadata["terminalMatched"] = "true";
            return new RulerScoreOutcome(10_000L, true, 1, 1, null, $"MV-HOP terminal exact match '{expectedTerminal}'.", metadata);
        }

        var prefixMatched = 0;
        if (TryGetPropertyCaseInsensitive(root, "hops", out var hopsEl) && hopsEl.ValueKind == JsonValueKind.Array && expectedChain.Count > 0)
        {
            var actualHops = hopsEl.EnumerateArray()
                .Select(e => (e.ValueKind == JsonValueKind.String ? e.GetString() ?? string.Empty : e.GetRawText()).Trim())
                .ToList();

            // Check direct hop sequence [v1, v2, v3, terminal] and optional root-prefixed [v0, v1, v2, v3].
            var p1 = CountMatchingPrefix(actualHops, expectedChain);
            var altChain = new List<string>(expectedChain.Count);
            if (!string.IsNullOrEmpty(generated.MvHopRootVar))
            {
                altChain.Add(generated.MvHopRootVar);
                altChain.AddRange(expectedChain.Take(Math.Max(0, expectedChain.Count - 1)));
            }

            var p2 = altChain.Count > 0 ? CountMatchingPrefix(actualHops, altChain) : 0;
            prefixMatched = Math.Max(p1, p2);
        }

        var denom = Math.Max(1, expectedChain.Count);
        var partialBps = FixedPointStats.RoundDivToEven(2_000L * prefixMatched, denom);
        metadata["terminalMatched"] = "false";
        metadata["hopPrefixMatched"] = $"{prefixMatched}/{denom}";
        return new RulerScoreOutcome(
            partialBps,
            false,
            prefixMatched,
            denom,
            null,
            $"MV-HOP terminal mismatch (got '{actualTerminal}', expected '{expectedTerminal}'); hop prefix {prefixMatched}/{denom} -> {partialBps} bps.",
            metadata);

        static int CountMatchingPrefix(IReadOnlyList<string> actual, IReadOnlyList<string> expected)
        {
            var limit = Math.Min(actual.Count, expected.Count);
            var count = 0;
            for (var i = 0; i < limit; i++)
            {
                if (string.Equals(actual[i], expected[i], StringComparison.OrdinalIgnoreCase))
                {
                    count++;
                }
                else
                {
                    break;
                }
            }

            return count;
        }
    }

    private static RulerScoreOutcome ScoreFreqAgg(
        RulerGeneratedTask generated,
        JsonElement root,
        Dictionary<string, string> metadata)
    {
        var expTop3 = generated.FreqAggExpectedTop3 ?? [];
        var expCounts = generated.FreqAggExpectedCounts ?? new Dictionary<string, int>();

        var actualTop3 = new List<string>();
        if (TryGetPropertyCaseInsensitive(root, "top3", out var top3El) && top3El.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in top3El.EnumerateArray())
            {
                var code = (item.ValueKind == JsonValueKind.String ? item.GetString() ?? string.Empty : item.GetRawText()).Trim().ToUpperInvariant();
                if (!string.IsNullOrWhiteSpace(code))
                {
                    actualTop3.Add(code);
                }
            }
        }

        var exactOrdered = expTop3.Count >= 3
            && actualTop3.Count >= 3
            && string.Equals(actualTop3[0], expTop3[0], StringComparison.OrdinalIgnoreCase)
            && string.Equals(actualTop3[1], expTop3[1], StringComparison.OrdinalIgnoreCase)
            && string.Equals(actualTop3[2], expTop3[2], StringComparison.OrdinalIgnoreCase);

        var countPoints = 0L;
        var accurateCountMatches = 0;
        if (TryGetPropertyCaseInsensitive(root, "counts", out var countsEl) && countsEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var code in expTop3)
            {
                if (expCounts.TryGetValue(code, out var expCnt)
                    && TryGetPropertyCaseInsensitive(countsEl, code, out var predEl)
                    && TryParseInt64(predEl, out var predCnt))
                {
                    var diff = Math.Abs(predCnt - expCnt);
                    if (diff == 0) countPoints += 100;
                    else if (diff <= 1) countPoints += 75;
                    else if (diff <= 2) countPoints += 40;

                    if (diff <= 1)
                    {
                        accurateCountMatches++;
                    }
                }
            }
        }

        if (exactOrdered && accurateCountMatches >= 3)
        {
            metadata["top3OrderedMatch"] = "true";
            metadata["top3CountsMatch"] = "true";
            return new RulerScoreOutcome(10_000L, true, 3, 3, null, $"FREQ-AGG exact ordered top3 [{string.Join(", ", expTop3)}] with net counts ({accurateCountMatches}/3).", metadata);
        }

        var expSet = new HashSet<string>(expTop3, StringComparer.OrdinalIgnoreCase);
        var actTop3Unique = actualTop3.Take(3).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var setOverlap = actTop3Unique.Count(c => expSet.Contains(c));

        var partialBps = exactOrdered
            ? 5_000L + FixedPointStats.RoundDivToEven(2_000L * countPoints, 300L)
            : setOverlap switch
            {
                3 => 3_500L + FixedPointStats.RoundDivToEven(2_000L * countPoints, 300L),
                2 => 2_000L + FixedPointStats.RoundDivToEven(1_500L * countPoints, 300L),
                1 => 1_000L + FixedPointStats.RoundDivToEven(500L * countPoints, 300L),
                _ => 0L
            };

        metadata["top3OrderedMatch"] = exactOrdered ? "true" : "false";
        metadata["top3CountsMatch"] = accurateCountMatches >= 3 ? "true" : "false";
        metadata["top3SetOverlap"] = $"{setOverlap}/3";
        return new RulerScoreOutcome(
            partialBps,
            false,
            setOverlap,
            3,
            null,
            $"FREQ-AGG partial: ordered={exactOrdered}, countsAcc={accurateCountMatches}/3, setOverlap={setOverlap}/3, countPoints={countPoints}/300 -> {partialBps} bps.",
            metadata);
    }

    private static RulerScoreOutcome ScoreQaSynth(
        RulerGeneratedTask generated,
        JsonElement root,
        Dictionary<string, string> metadata)
    {
        var scenario = generated.QaScenario;
        if (scenario is null)
        {
            return new RulerScoreOutcome(0L, false, 0, 1, null, "Missing QA scenario ground truth.", metadata);
        }

        long predAnswer = 0;
        var hasAnswer = TryGetPropertyCaseInsensitive(root, "answer", out var ansEl) && TryParseInt64(ansEl, out predAnswer);
        var answerMatched = hasAnswer && predAnswer == scenario.ExpectedAnswer;

        var expectedDocIds = scenario.Documents.Select(d => d.DocId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var decoyDocIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var note in scenario.DecoyNotes)
        {
            var dm = Regex.Match(note, @"^\s*\[([A-Za-z0-9\-_]+)\]");
            if (dm.Success)
            {
                decoyDocIds.Add(dm.Groups[1].Value);
            }
        }

        var citedMatched = 0;
        var citedObsolete = false;

        if (TryGetPropertyCaseInsensitive(root, "docIdsUsed", out var docsEl) && docsEl.ValueKind == JsonValueKind.Array)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in docsEl.EnumerateArray())
            {
                var id = (d.ValueKind == JsonValueKind.String ? d.GetString() ?? string.Empty : d.GetRawText()).Trim();
                if (id.Contains("OBSOLETE", StringComparison.OrdinalIgnoreCase)
                    || id.Contains("DRAFT", StringComparison.OrdinalIgnoreCase)
                    || decoyDocIds.Contains(id))
                {
                    citedObsolete = true;
                }

                if (expectedDocIds.Contains(id) && seen.Add(id))
                {
                    citedMatched++;
                }
            }
        }

        var allDocsCited = expectedDocIds.Count > 0 && citedMatched == expectedDocIds.Count;
        var fullPass = answerMatched && allDocsCited && !citedObsolete;

        metadata["scenarioId"] = scenario.ScenarioId;
        metadata["docIdsMatched"] = $"{citedMatched}/{expectedDocIds.Count}";
        metadata["citedObsolete"] = citedObsolete ? "true" : "false";

        long scoreBps;
        if (fullPass)
        {
            scoreBps = 10_000L;
        }
        else if (answerMatched)
        {
            var citBps = FixedPointStats.RoundDivToEven(4_000L * citedMatched, Math.Max(1, expectedDocIds.Count));
            scoreBps = citedObsolete ? Math.Min(4_000L, 2_000L + citBps) : (5_000L + citBps);
        }
        else
        {
            scoreBps = 0L;
        }

        var diag = fullPass
            ? $"QA-SYNTH {scenario.ScenarioId} exact answer={scenario.ExpectedAnswer} (docIds={citedMatched}/{expectedDocIds.Count}, obsolete={citedObsolete})."
            : $"QA-SYNTH {scenario.ScenarioId} {(answerMatched ? "incomplete/contaminated citations" : "answer mismatch")} (got {(hasAnswer ? predAnswer.ToString(CultureInfo.InvariantCulture) : "invalid")}, expected {scenario.ExpectedAnswer}; docIds={citedMatched}/{expectedDocIds.Count}, obsolete={citedObsolete}).";

        return new RulerScoreOutcome(scoreBps, fullPass, fullPass ? 1 : 0, 1, null, diag, metadata);
    }

    private static long ComputeScheduledLogTrapezoidalAucc(IReadOnlyList<int> scheduledTiers, IReadOnlyList<RulerTierStats> tierStats)
    {
        var scoreByTier = tierStats.ToDictionary(t => t.TierTokens, t => t.MeanScoreBps);
        var points = scheduledTiers
            .OrderBy(t => t)
            .Select(t => (TierTokens: t, ScoreBps: scoreByTier.TryGetValue(t, out var s) ? s : 0L))
            .ToList();
        return ComputeLogTrapezoidalAucc(points);
    }

    public static long ComputeLogTrapezoidalAucc(IReadOnlyList<(int TierTokens, long ScoreBps)> points)
    {
        if (points is null || points.Count == 0)
        {
            return 0L;
        }

        if (points.Count == 1)
        {
            return FixedPointStats.Clamp01Bps(points[0].ScoreBps);
        }

        var ordered = points.OrderBy(p => p.TierTokens).ToList();
        var n = ordered.Count;
        var deltas = new long[n - 1];
        for (var i = 0; i < n - 1; i++)
        {
            var ratio = (double)ordered[i + 1].TierTokens / Math.Max(1, ordered[i].TierTokens);
            deltas[i] = Math.Max(1L, (long)Math.Round(100.0 * Math.Log2(ratio), MidpointRounding.ToEven));
        }

        var weightedSum = BigInteger.Zero;
        var totalWeight = BigInteger.Zero;
        for (var i = 0; i < n; i++)
        {
            long weight;
            if (i == 0) weight = deltas[0];
            else if (i == n - 1) weight = deltas[n - 2];
            else weight = deltas[i - 1] + deltas[i];

            weightedSum += (BigInteger)weight * FixedPointStats.Clamp01Bps(ordered[i].ScoreBps);
            totalWeight += weight;
        }

        return totalWeight.IsZero
            ? 0L
            : (long)FixedPointStats.Clamp01Bps(FixedPointStats.RoundDivToEven(weightedSum, totalWeight));
    }

    private static HashSet<int> ResolveActiveTiers(RulerSpec spec, BenchmarkOptions options)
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

    private static PillarItemResult CreateSkippedItem(
        RulerTaskEntry task,
        string tierLabel,
        string status,
        string reason,
        string calibrationMode,
        long durationMs = 0) => new()
        {
            ItemId = task.Id,
            PillarId = PillarId.RulerCtx,
            Category = task.Family,
            SubCategory = tierLabel,
            Tier = task.TierTokens.ToString(CultureInfo.InvariantCulture),
            ScoreBps = 0L,
            Passed = false,
            Status = status,
            SkippedDueToContextLimit = true,
            DurationMs = durationMs,
            VerificationLog = reason,
            Metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["calibrationMode"] = calibrationMode,
                ["skipReason"] = status
            }
        };

    public static bool IsContextExceededException(Exception exception)
    {
        var current = exception;
        while (current is not null)
        {
            var msg = current.Message ?? string.Empty;
            if (msg.Contains("exceed_context_size", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("context_length_exceeded", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("maximum context length", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("n_ctx", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("prompt is too long", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("HTTP 413", StringComparison.OrdinalIgnoreCase)
                || (msg.Contains("HTTP 400", StringComparison.OrdinalIgnoreCase)
                    && msg.Contains("context", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            current = current.InnerException;
        }

        return false;
    }

    private static bool TryGetPropertyCaseInsensitive(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            if (obj.TryGetProperty(name, out value))
            {
                return true;
            }

            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static bool TryParseInt64(JsonElement el, out long value)
    {
        if (el.ValueKind == JsonValueKind.Number)
        {
            if (el.TryGetInt64(out value))
            {
                return true;
            }

            if (el.TryGetDouble(out var dbl) && double.IsFinite(dbl) && Math.Abs(dbl - Math.Truncate(dbl)) < 1e-9)
            {
                value = (long)Math.Truncate(dbl);
                return true;
            }
        }

        if (el.ValueKind == JsonValueKind.String)
        {
            var raw = (el.GetString() ?? string.Empty).Trim().Replace(",", string.Empty, StringComparison.Ordinal);
            if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            {
                return true;
            }

            var m = LeadingIntegerRegex().Match(raw);
            if (m.Success && long.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            {
                return true;
            }
        }

        value = 0;
        return false;
    }

    [GeneratedRegex(@"^-?\d+", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingIntegerRegex();
}
