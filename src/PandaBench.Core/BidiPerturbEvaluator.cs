using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace PandaBench.Core;

public sealed record BidiPerturbEvaluationResult(
    PillarSummaryResult Summary,
    BidiPerturbDiagnosticsSummary Diagnostics);

/// <summary>
/// Evaluates Pillar 5 (<c>bidi_perturb</c>): Bidirectional Question-Flipping,
/// Load-Bearing Counterfactual Perturbation (True Flip-Rate), and Meaning-Preserving
/// Invariance Stability across 16 deterministic Quartets (64 prompts Full / 32 Quick)
/// with shuffled single-turn stateless prompt order and canonical <c>fwdPass</c> gating.
/// </summary>
public static class BidiPerturbEvaluator
{
    private enum QuartetLegKind
    {
        Fwd,
        Inv,
        Cf,
        Iso
    }

    private sealed record ScheduledLeg(
        int QuartetOrderIndex,
        BidiQuartetSpec Quartet,
        QuartetLegKind Kind,
        string LegLabel,
        string Prompt,
        string ExpectedRaw);

    private sealed record LegOutcome(
        bool Passed,
        string? ActualNormalized,
        string Diagnostic,
        string RawOutput,
        string RawThinking,
        long DurationMs,
        int? PromptTokens,
        int? CompletionTokens,
        double? PrefillTokPerSec,
        double? GenTokPerSec,
        double? DraftAcceptanceRate,
        bool ThinkingLoopDetected,
        bool TruncatedInThinking,
        ChatCompletionResult Completion);

    public sealed record ParsedAnswerResult(
        bool Passed,
        string? NormalizedActual,
        string NormalizedExpected,
        string Diagnostic);

    public static async Task<BidiPerturbEvaluationResult> EvaluateAsync(
        BidiPerturbSpec spec,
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
        var quartets = options.SuiteProfile == SuiteProfileKind.QuickScreening
            ? spec.Quartets.Where(q => q.QuickSubset).ToList()
            : spec.Quartets.ToList();

        var legs = new List<ScheduledLeg>(quartets.Count * 4);
        for (var i = 0; i < quartets.Count; i++)
        {
            var q = quartets[i];
            legs.Add(new ScheduledLeg(i, q, QuartetLegKind.Fwd, "FWD", q.FwdPrompt, q.ExpectedFwd));
            legs.Add(new ScheduledLeg(i, q, QuartetLegKind.Inv, "INV", q.InvPrompt, q.ExpectedInv));
            legs.Add(new ScheduledLeg(i, q, QuartetLegKind.Cf, "CF", q.CfPrompt, q.ExpectedCf));
            legs.Add(new ScheduledLeg(i, q, QuartetLegKind.Iso, "ISO", q.IsoPrompt, q.ExpectedIso));
        }

        // Deterministic Fisher-Yates shuffle seeded distinctly per run seed so quartet legs
        // are evaluated independently across isolated single-turn sessions without adjacency bias.
        var rng = new Random(unchecked(options.Seed ^ 0x51A7E7));
        for (var i = legs.Count - 1; i > 0; i--)
        {
            var swapIdx = rng.Next(i + 1);
            (legs[i], legs[swapIdx]) = (legs[swapIdx], legs[i]);
        }

        var endpoint = new EvaluatorEndpointState(options.ServerUrl, options.Model, options.ServerApiKey);
        var reqOptions = options.ToLlamaRequestOptions() with
        {
            MaxTokens = options.MaxTokens > 0 ? options.MaxTokens : BenchmarkDefaults.DefaultStructuredTaskMaxTokens,
            SkipResponseFormat = options.SkipResponseFormat
        };

        var perQuartetLegs = new Dictionary<QuartetLegKind, LegOutcome>[quartets.Count];
        for (var i = 0; i < quartets.Count; i++)
        {
            perQuartetLegs[i] = new Dictionary<QuartetLegKind, LegOutcome>();
        }

        var assembledByIndex = new PillarItemResult?[quartets.Count];
        var detailByIndex = new BidiPerturbQuartetDetail?[quartets.Count];

        for (var legIdx = 0; legIdx < legs.Count; legIdx++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (manualAbortToken.IsCancellationRequested)
            {
                break;
            }

            var leg = legs[legIdx];
            progress?.Invoke($"[bidi_perturb] ({legIdx + 1}/{legs.Count}) {leg.Quartet.Id}/{leg.LegLabel} ({leg.Quartet.Domain}, {leg.Quartet.Tier})");

            var legSw = Stopwatch.StartNew();
            var messages = new List<ChatMessageInput>
            {
                ChatMessageInput.System(BuildSystemPrompt(leg.Quartet)),
                ChatMessageInput.User(leg.Prompt)
            };

            LegOutcome legOutcome;
            try
            {
                var completion = await EvaluatorChatSupport.SendWithCrashRecoveryAsync(
                    client,
                    endpoint,
                    messages,
                    reqOptions,
                    options,
                    $"{leg.Quartet.Id}/{leg.LegLabel}",
                    streamProgress,
                    progress,
                    cancellationToken,
                    manualAbortToken).ConfigureAwait(false);
                legSw.Stop();

                var (cleanOutput, inlineReasoning) = LenientJsonRepair.ExtractInlineThinkBlocks(completion.AssistantContent);
                var thinking = EvaluatorChatSupport.CombineThinking(completion, inlineReasoning);
                EvaluatorChatSupport.ExtractTelemetry(completion, out var pt, out var ct, out var pps, out var gps, out var dr);
                var loopDetected = EvaluatorChatSupport.IsThinkingLoop(completion, cleanOutput, thinking);
                var truncatedThinking = EvaluatorChatSupport.IsTruncatedInThinking(completion, cleanOutput, thinking);

                var parsed = VerifyLegOutput(cleanOutput, leg.Quartet.AnswerType, leg.ExpectedRaw, truncatedThinking);
                legOutcome = new LegOutcome(
                    parsed.Passed,
                    parsed.NormalizedActual,
                    parsed.Diagnostic,
                    completion.AssistantContent,
                    thinking,
                    legSw.ElapsedMilliseconds,
                    pt,
                    ct,
                    pps,
                    gps,
                    dr,
                    loopDetected,
                    truncatedThinking,
                    completion);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || manualAbortToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                legSw.Stop();
                legOutcome = new LegOutcome(
                    Passed: false,
                    ActualNormalized: null,
                    Diagnostic: $"Request error: {ex.Message}",
                    RawOutput: string.Empty,
                    RawThinking: string.Empty,
                    DurationMs: legSw.ElapsedMilliseconds,
                    PromptTokens: null,
                    CompletionTokens: null,
                    PrefillTokPerSec: null,
                    GenTokPerSec: null,
                    DraftAcceptanceRate: null,
                    ThinkingLoopDetected: false,
                    TruncatedInThinking: false,
                    Completion: new ChatCompletionResult());
            }

            var bag = perQuartetLegs[leg.QuartetOrderIndex];
            bag[leg.Kind] = legOutcome;

            if (bag.Count == 4)
            {
                var (itemResult, detail) = BuildQuartetResult(leg.Quartet, bag);
                assembledByIndex[leg.QuartetOrderIndex] = itemResult;
                detailByIndex[leg.QuartetOrderIndex] = detail;
                itemCompleted?.Invoke(itemResult);
            }
        }

        pillarSw.Stop();

        var items = new List<PillarItemResult>(quartets.Count);
        var details = new List<BidiPerturbQuartetDetail>(quartets.Count);
        var outcomes = new List<QuartetOutcome>(quartets.Count);

        for (var i = 0; i < quartets.Count; i++)
        {
            if (assembledByIndex[i] is not { } item || detailByIndex[i] is not { } detail)
            {
                continue;
            }

            items.Add(item);
            details.Add(detail);
            outcomes.Add(new QuartetOutcome(
                ParseTierNumber(quartets[i].Tier),
                detail.FwdPass,
                detail.InvPass,
                detail.CfPass,
                detail.IsoPass));
        }

        var pillarScore = ScoringKernel.ScoreQuartetPillar(outcomes);
        var passedCount = items.Count(i => i.Passed);
        var (wilsonLo, wilsonHi) = FixedPointStats.Wilson95Bps(passedCount, items.Count);

        var byDomain = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var grp in details.Select((d, idx) => (Detail: d, Outcome: outcomes[idx])).GroupBy(x => x.Detail.Domain, StringComparer.OrdinalIgnoreCase))
        {
            byDomain[grp.Key] = ScoringKernel.ScoreQuartetPillar(grp.Select(x => x.Outcome).ToList());
        }

        var byTier = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var grp in details.Select((d, idx) => (Detail: d, Outcome: outcomes[idx])).GroupBy(x => x.Detail.Tier, StringComparer.OrdinalIgnoreCase))
        {
            byTier[grp.Key] = ScoringKernel.ScoreQuartetPillar(grp.Select(x => x.Outcome).ToList());
        }

        var summary = new PillarSummaryResult
        {
            PillarId = PillarId.BidiPerturb,
            DisplayName = PillarId.DisplayName(PillarId.BidiPerturb),
            ScoreBps = pillarScore,
            WilsonLowerBps = wilsonLo,
            WilsonUpperBps = wilsonHi,
            ExecutedItems = items.Count,
            PassedItems = passedCount,
            SkippedItems = Math.Max(0, quartets.Count - items.Count),
            TotalItems = quartets.Count,
            DurationMs = pillarSw.ElapsedMilliseconds,
            Items = items
        };

        var diagnostics = new BidiPerturbDiagnosticsSummary
        {
            PillarScoreBps = pillarScore,
            TotalQuartets = details.Count,
            FullPassCount = details.Count(d => d.FwdPass && d.InvPass && d.CfPass && d.IsoPass),
            CanonicalForwardPassCount = details.Count(d => d.FwdPass),
            CanonicalForwardBps = ScoringKernel.CanonicalForwardBps(outcomes),
            RawInverseBps = ScoringKernel.RawInverseBps(outcomes),
            GroundedBidirectionalBps = ScoringKernel.GroundedBidirectionalBps(outcomes),
            CondBidirectionalBps = ScoringKernel.CondBidirectionalBps(outcomes),
            GroundedFlipSensitivityBps = ScoringKernel.GroundedFlipSensitivityBps(outcomes),
            CondFlipSensitivityBps = ScoringKernel.CondFlipSensitivityBps(outcomes),
            GroundedInvarianceBps = ScoringKernel.GroundedInvarianceBps(outcomes),
            CondInvarianceBps = ScoringKernel.CondInvarianceBps(outcomes),
            CondFalseFlipRateBps = ScoringKernel.CondFalseFlipRateBps(outcomes),
            ByDomainBps = byDomain,
            ByTierBps = byTier,
            Quartets = details
        };

        return new BidiPerturbEvaluationResult(summary, diagnostics);
    }

    private static (PillarItemResult Item, BidiPerturbQuartetDetail Detail) BuildQuartetResult(
        BidiQuartetSpec q,
        IReadOnlyDictionary<QuartetLegKind, LegOutcome> bag)
    {
        var fwd = bag[QuartetLegKind.Fwd];
        var inv = bag[QuartetLegKind.Inv];
        var cf = bag[QuartetLegKind.Cf];
        var iso = bag[QuartetLegKind.Iso];

        var itemBps = ScoringKernel.ScoreQuartetItem(fwd.Passed, inv.Passed, cf.Passed, iso.Passed);
        var fullPass = fwd.Passed && inv.Passed && cf.Passed && iso.Passed;
        var passedAssertions = (fwd.Passed ? 1 : 0) + (inv.Passed ? 1 : 0) + (cf.Passed ? 1 : 0) + (iso.Passed ? 1 : 0);

        var legs = new[] { fwd, inv, cf, iso };
        var promptTokVals = legs.Where(l => l.PromptTokens.HasValue).Select(l => l.PromptTokens!.Value).ToList();
        var compTokVals = legs.Where(l => l.CompletionTokens.HasValue).Select(l => l.CompletionTokens!.Value).ToList();
        var ppsVals = legs.Where(l => l.PrefillTokPerSec is > 0).Select(l => l.PrefillTokPerSec!.Value).ToList();
        var gpsVals = legs.Where(l => l.GenTokPerSec is > 0).Select(l => l.GenTokPerSec!.Value).ToList();
        var drVals = legs.Where(l => l.DraftAcceptanceRate is > 0).Select(l => l.DraftAcceptanceRate!.Value).ToList();

        var totalDuration = legs.Sum(l => l.DurationMs);
        var loopDetected = legs.Any(l => l.ThinkingLoopDetected);
        var truncatedInThinking = legs.Any(l => l.TruncatedInThinking);

        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["domain"] = q.Domain,
            ["tier"] = q.Tier,
            ["answerType"] = q.AnswerType,
            ["fwdPass"] = fwd.Passed ? "true" : "false",
            ["invPass"] = inv.Passed ? "true" : "false",
            ["cfPass"] = cf.Passed ? "true" : "false",
            ["isoPass"] = iso.Passed ? "true" : "false",
            ["actualFwd"] = fwd.ActualNormalized ?? string.Empty,
            ["actualInv"] = inv.ActualNormalized ?? string.Empty,
            ["actualCf"] = cf.ActualNormalized ?? string.Empty,
            ["actualIso"] = iso.ActualNormalized ?? string.Empty
        };

        var primaryCompletion = legs.LastOrDefault(l => !string.IsNullOrWhiteSpace(l.Completion.FinishReason))?.Completion ?? fwd.Completion;
        EvaluatorChatSupport.RecordResponseTelemetryMetadata(metadata, primaryCompletion, loopDetected, truncatedInThinking);

        var rawPrompt = $"[FWD]\n{q.FwdPrompt}\n\n[INV]\n{q.InvPrompt}\n\n[CF]\n{q.CfPrompt}\n\n[ISO]\n{q.IsoPrompt}";
        var rawThinkingBuilder = new StringBuilder();
        var namedLegs = new (string Label, LegOutcome Outcome)[]
        {
            ("FWD", fwd),
            ("INV", inv),
            ("CF", cf),
            ("ISO", iso)
        };
        foreach (var (lbl, lo) in namedLegs)
        {
            if (string.IsNullOrWhiteSpace(lo.RawThinking))
            {
                continue;
            }

            if (rawThinkingBuilder.Length > 0)
            {
                rawThinkingBuilder.AppendLine().AppendLine();
            }

            rawThinkingBuilder.Append($"[{lbl}]\n{lo.RawThinking.Trim()}");
        }

        var rawOutput = string.Join("\n\n", namedLegs.Select(x => $"[{x.Label}]\n{x.Outcome.RawOutput.Trim()}"));
        var verificationLog =
            $"Quartet {q.Id} ({q.Domain}/{q.Tier}) score={itemBps} bps | " +
            $"FWD={(fwd.Passed ? "PASS" : "FAIL")} [{fwd.Diagnostic}] | " +
            $"INV={(inv.Passed ? "PASS" : "FAIL")} [{inv.Diagnostic}] | " +
            $"CF={(cf.Passed ? "PASS" : "FAIL")} [{cf.Diagnostic}] | " +
            $"ISO={(iso.Passed ? "PASS" : "FAIL")} [{iso.Diagnostic}]";

        var item = ReasoningAnalyticsCalculator.EnrichItem(new PillarItemResult
        {
            ItemId = q.Id,
            PillarId = PillarId.BidiPerturb,
            Category = q.Domain,
            SubCategory = q.Title,
            Tier = q.Tier,
            ScoreBps = itemBps,
            Passed = fullPass,
            Status = fullPass ? "Passed" : (itemBps > 0 ? "Partial" : "Failed"),
            Compiled = true,
            PassedAssertions = passedAssertions,
            TotalAssertions = 4,
            DurationMs = totalDuration,
            PromptTokens = promptTokVals.Count > 0 ? promptTokVals.Sum() : null,
            CompletionTokens = compTokVals.Count > 0 ? compTokVals.Sum() : null,
            ThinkingLoopDetected = loopDetected,
            TruncatedInThinking = truncatedInThinking,
            PrefillTokPerSec = ppsVals.Count > 0 ? Math.Round(ppsVals.Average(), 2) : null,
            GenTokPerSec = gpsVals.Count > 0 ? Math.Round(gpsVals.Average(), 2) : null,
            DraftAcceptanceRate = drVals.Count > 0 ? Math.Round(drVals.Average(), 4) : null,
            RawPrompt = rawPrompt,
            RawThinking = rawThinkingBuilder.ToString(),
            RawAssistantOutput = rawOutput,
            VerificationLog = verificationLog,
            Metadata = metadata
        });

        var detail = new BidiPerturbQuartetDetail
        {
            QuartetId = q.Id,
            Domain = q.Domain,
            Tier = q.Tier,
            AnswerType = q.AnswerType,
            FwdPass = fwd.Passed,
            InvPass = inv.Passed,
            CfPass = cf.Passed,
            IsoPass = iso.Passed,
            ItemScoreBps = itemBps,
            ExpectedFwd = NormalizeExpected(q.ExpectedFwd, q.AnswerType),
            ActualFwd = fwd.ActualNormalized,
            ExpectedInv = NormalizeExpected(q.ExpectedInv, q.AnswerType),
            ActualInv = inv.ActualNormalized,
            ExpectedCf = NormalizeExpected(q.ExpectedCf, q.AnswerType),
            ActualCf = cf.ActualNormalized,
            ExpectedIso = NormalizeExpected(q.ExpectedIso, q.AnswerType),
            ActualIso = iso.ActualNormalized
        };

        return (item, detail);
    }

    public static ParsedAnswerResult VerifyLegOutput(
        string cleanOutput,
        string answerType,
        string expectedRaw,
        bool truncatedInThinking = false)
    {
        var normType = (answerType ?? "int").Trim().ToLowerInvariant();
        var normExpected = NormalizeExpected(expectedRaw, normType);

        if (string.IsNullOrWhiteSpace(cleanOutput))
        {
            var reason = truncatedInThinking
                ? "empty output (truncated inside thinking)"
                : "empty assistant output";
            return new ParsedAnswerResult(false, null, normExpected, reason);
        }

        // Gather candidates: fenced JSON blocks first (last-to-first), then balanced JSON objects (last-to-first).
        var searchTexts = new List<string>();
        var fenced = LenientJsonRepair.ExtractFencedBlocks(cleanOutput);
        for (var i = fenced.Count - 1; i >= 0; i--)
        {
            var lang = fenced[i].Language.Trim();
            if (lang.Length == 0 || lang.Equals("json", StringComparison.OrdinalIgnoreCase) || lang.Equals("jsonc", StringComparison.OrdinalIgnoreCase))
            {
                searchTexts.Add(fenced[i].Content);
            }
        }
        searchTexts.Add(cleanOutput);

        var candidates = new List<string>();
        foreach (var text in searchTexts)
        {
            var balanced = LenientJsonRepair.ExtractBalancedJsonCandidates(text);
            for (var i = balanced.Count - 1; i >= 0; i--)
            {
                candidates.Add(balanced[i]);
            }
        }

        JsonElement? matchedAnswerEl = null;
        string? parseDiagnostic = null;

        foreach (var candidate in candidates)
        {
            using var doc = LenientJsonRepair.TryParseDocument(candidate, out _);
            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (TryGetPropertyIgnoreCase(doc.RootElement, "answer", out var ansEl))
            {
                matchedAnswerEl = ansEl.Clone();
                break;
            }

            parseDiagnostic ??= "JSON object lacked \"answer\" property";
        }

        if (!matchedAnswerEl.HasValue)
        {
            var reason = parseDiagnostic ?? (truncatedInThinking
                ? "no valid JSON answer found (truncated_in_thinking)"
                : "no valid JSON object containing \"answer\" found");
            return new ParsedAnswerResult(false, null, normExpected, reason);
        }

        var el = matchedAnswerEl.Value;
        switch (normType)
        {
            case "int":
                if (TryExtractLong(el, out var actualInt) && long.TryParse(normExpected, NumberStyles.Integer, CultureInfo.InvariantCulture, out var expectedInt))
                {
                    var actualStr = actualInt.ToString(CultureInfo.InvariantCulture);
                    var ok = actualInt == expectedInt;
                    return new ParsedAnswerResult(ok, actualStr, normExpected, $"exp={normExpected}, got={actualStr}");
                }

                return new ParsedAnswerResult(false, el.ToString(), normExpected, $"expected integer JSON answer, got {el.ValueKind}: {EvaluatorChatSupport.Truncate(el.ToString(), 80)}");

            case "string":
                if (el.ValueKind == JsonValueKind.String)
                {
                    var actualStr = (el.GetString() ?? string.Empty).Trim();
                    var ok = string.Equals(actualStr, normExpected, StringComparison.OrdinalIgnoreCase);
                    return new ParsedAnswerResult(ok, actualStr, normExpected, $"exp=\"{normExpected}\", got=\"{actualStr}\"");
                }

                return new ParsedAnswerResult(false, el.ToString(), normExpected, $"expected string JSON answer, got {el.ValueKind}: {EvaluatorChatSupport.Truncate(el.ToString(), 80)}");

            case "string_set":
                if (TryExtractStringSet(el, out var actualSet, out var normActualSet))
                {
                    var expectedSet = ParseStringListJson(normExpected);
                    var ok = expectedSet.Count == actualSet.Count && expectedSet.SequenceEqual(actualSet, StringComparer.Ordinal);
                    return new ParsedAnswerResult(ok, normActualSet, normExpected, $"exp={normExpected}, got={normActualSet}");
                }

                return new ParsedAnswerResult(false, el.ToString(), normExpected, $"expected string array JSON answer, got {el.ValueKind}: {EvaluatorChatSupport.Truncate(el.ToString(), 80)}");

            default:
                var fallback = el.ValueKind == JsonValueKind.String ? (el.GetString() ?? string.Empty).Trim() : el.ToString();
                var pass = string.Equals(fallback, normExpected, StringComparison.OrdinalIgnoreCase);
                return new ParsedAnswerResult(pass, fallback, normExpected, $"exp={normExpected}, got={fallback}");
        }
    }

    public static string NormalizeExpected(string raw, string answerType)
    {
        var type = (answerType ?? "int").Trim().ToLowerInvariant();
        if (type == "string_set")
        {
            return JsonSerializer.Serialize(ParseStringListJson(raw));
        }

        return (raw ?? string.Empty).Trim();
    }

    private static List<string> ParseStringListJson(string raw)
    {
        try
        {
            using var doc = LenientJsonRepair.TryParseDocument(raw, out _);
            if (doc is not null && doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                var list = new List<string>();
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        var val = (item.GetString() ?? string.Empty).Trim();
                        if (val.Length > 0)
                        {
                            list.Add(val);
                        }
                    }
                }

                list.Sort(StringComparer.Ordinal);
                return list;
            }
        }
        catch
        {
            // Fall back below.
        }

        return [];
    }

    private static bool TryExtractStringSet(JsonElement el, out List<string> sorted, out string normalizedJson)
    {
        sorted = [];
        normalizedJson = string.Empty;
        if (el.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            var val = (item.GetString() ?? string.Empty).Trim();
            if (val.Length > 0)
            {
                sorted.Add(val);
            }
        }

        sorted.Sort(StringComparer.Ordinal);
        normalizedJson = JsonSerializer.Serialize(sorted);
        return true;
    }

    private static bool TryExtractLong(JsonElement el, out long value)
    {
        if (el.ValueKind == JsonValueKind.Number)
        {
            if (el.TryGetInt64(out value))
            {
                return true;
            }

            if (el.TryGetDouble(out var dbl) && double.IsFinite(dbl) && Math.Abs(dbl - Math.Round(dbl)) < 1e-9 && dbl >= long.MinValue && dbl <= long.MaxValue)
            {
                value = (long)Math.Round(dbl);
                return true;
            }
        }
        else if (el.ValueKind == JsonValueKind.String)
        {
            var s = (el.GetString() ?? string.Empty).Trim();
            if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            {
                return true;
            }
        }

        value = 0L;
        return false;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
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

        value = default;
        return false;
    }

    private static string BuildSystemPrompt(BidiQuartetSpec quartet)
    {
        var schemaHint = (quartet.AnswerType ?? "int").Trim().ToLowerInvariant() switch
        {
            "string_set" => "{\"answer\": [\"...\"]}",
            "string" => "{\"answer\": \"...\"}",
            _ => "{\"answer\": <integer>}"
        };

        return "You are solving a formal deterministic reasoning benchmark task. "
               + "Follow every rule, constraint, and intervention strictly as written. "
               + $"Return strictly a single valid JSON object matching {schemaHint} and nothing else.";
    }

    public static int ParseTierNumber(string? tier) => (tier ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "T1" or "1" => 1,
        "T2" or "2" => 2,
        "T3" or "3" => 3,
        "T4" or "4" => 4,
        _ => 1
    };
}
