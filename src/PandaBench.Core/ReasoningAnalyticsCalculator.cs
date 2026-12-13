namespace PandaBench.Core;

/// <summary>
/// Computes per-item thinking vs. answer token splits and run-level reasoning analytics
/// using deterministic integer arithmetic (<see cref="FixedPointStats.RoundDivToEven(long, long)"/>).
/// </summary>
public static class ReasoningAnalyticsCalculator
{
    /// <summary>
    /// Splits <paramref name="completionTokens"/> proportionally by character lengths between
    /// thinking and final answer, or falls back to <c>(chars + 3) / 4</c> when token counts are absent.
    /// </summary>
    public static (int ThinkingTokens, int AnswerTokens) EstimateItemTokenSplit(
        string? rawThinking,
        string? rawAssistantOutput,
        int? completionTokens)
    {
        var (_, _, thinkTokens, answerTokens) = EstimateItemTokenSplitDetailed(
            rawThinking,
            rawAssistantOutput,
            completionTokens);
        return (thinkTokens, answerTokens);
    }

    /// <summary>
    /// Computes exact thinking/answer character counts alongside estimated token splits.
    /// </summary>
    public static (int ThinkingChars, int AnswerChars, int ThinkingTokens, int AnswerTokens) EstimateItemTokenSplitDetailed(
        string? rawThinking,
        string? rawAssistantOutput,
        int? completionTokens)
    {
        var (cleanOutput, inlineReasoning) = LenientJsonRepair.ExtractInlineThinkBlocks(rawAssistantOutput);
        var effectiveThinking = !string.IsNullOrEmpty(rawThinking)
            ? rawThinking
            : inlineReasoning;

        var thinkingChars = effectiveThinking.Length;
        int answerChars;
        if (string.IsNullOrWhiteSpace(rawAssistantOutput) || string.IsNullOrWhiteSpace(cleanOutput))
        {
            answerChars = 0;
        }
        else if (!string.IsNullOrEmpty(inlineReasoning))
        {
            answerChars = cleanOutput.Length;
        }
        else
        {
            answerChars = rawAssistantOutput.Length;
        }

        int thinkTok;
        int answerTok;
        if (completionTokens is > 0)
        {
            var totalChars = (long)thinkingChars + answerChars;
            if (totalChars > 0)
            {
                thinkTok = (int)FixedPointStats.RoundDivToEven((long)completionTokens.Value * thinkingChars, totalChars);
                thinkTok = Math.Clamp(thinkTok, 0, completionTokens.Value);
                answerTok = Math.Max(0, completionTokens.Value - thinkTok);
            }
            else
            {
                thinkTok = 0;
                answerTok = completionTokens.Value;
            }
        }
        else
        {
            thinkTok = (thinkingChars + 3) / 4;
            answerTok = (answerChars + 3) / 4;
        }

        return (thinkingChars, answerChars, thinkTok, answerTok);
    }

    public static PillarItemResult EnrichItem(PillarItemResult item)
    {
        ArgumentNullException.ThrowIfNull(item);

        var (thinkingChars, _, thinkTok, answerTok) = EstimateItemTokenSplitDetailed(
            item.RawThinking,
            item.RawAssistantOutput,
            item.CompletionTokens);

        var metadataLoop = item.Metadata.TryGetValue("thinkingLoopDetected", out var loopVal)
                           && string.Equals(loopVal, "true", StringComparison.OrdinalIgnoreCase);
        var thinkingLoopDetected = item.ThinkingLoopDetected || metadataLoop;

        var metadataTruncated = item.Metadata.TryGetValue("truncatedInThinking", out var truncVal)
                                && string.Equals(truncVal, "true", StringComparison.OrdinalIgnoreCase);

        var (cleanOut, inlineReas) = LenientJsonRepair.ExtractInlineThinkBlocks(item.RawAssistantOutput);
        var hasThinking = !string.IsNullOrWhiteSpace(item.RawThinking) || !string.IsNullOrWhiteSpace(inlineReas);
        var finishReason = item.Metadata.TryGetValue("finishReason", out var fr) ? fr : string.Empty;
        var safetyCap = item.Metadata.TryGetValue("safetyCapReached", out var sc)
                        && string.Equals(sc, "true", StringComparison.OrdinalIgnoreCase);
        var inferredTruncated = string.IsNullOrWhiteSpace(cleanOut)
                                && hasThinking
                                && (string.Equals(finishReason, "length", StringComparison.OrdinalIgnoreCase) || safetyCap);

        var truncatedInThinking = item.TruncatedInThinking || metadataTruncated || inferredTruncated;

        return item with
        {
            ThinkingChars = thinkingChars,
            EstimatedThinkingTokens = thinkTok,
            EstimatedAnswerTokens = answerTok,
            ThinkingLoopDetected = thinkingLoopDetected,
            TruncatedInThinking = truncatedInThinking
        };
    }

    public static ReasoningAnalyticsSummary EnrichAndSummarize(BenchmarkRunResult run)
    {
        ArgumentNullException.ThrowIfNull(run);

        var (effectiveLevel, reasoningSource) = ReasoningLevel.ResolveEffective(run.OptionsSnapshot, run.ServerMetadata);
        run.EffectiveReasoningLevel = effectiveLevel;

        var enrichedByKey = new Dictionary<(string PillarId, string ItemId), PillarItemResult>();
        var orderedItems = new List<PillarItemResult>();

        foreach (var pillarId in EnumeratePillarIdsInOrder(run.Pillars.Keys))
        {
            var pillar = run.Pillars[pillarId];
            for (var i = 0; i < pillar.Items.Count; i++)
            {
                var enriched = EnrichItem(pillar.Items[i]);
                pillar.Items[i] = enriched;
                enrichedByKey[(enriched.PillarId, enriched.ItemId)] = enriched;
                orderedItems.Add(enriched);
            }
        }

        for (var i = 0; i < run.AllItemsSorted.Count; i++)
        {
            var current = run.AllItemsSorted[i];
            run.AllItemsSorted[i] = enrichedByKey.TryGetValue((current.PillarId, current.ItemId), out var updated)
                ? updated
                : EnrichItem(current);
        }

        if (orderedItems.Count == 0 && run.AllItemsSorted.Count > 0)
        {
            orderedItems.AddRange(run.AllItemsSorted);
        }

        var executed = orderedItems.Where(i => !i.SkippedDueToContextLimit).ToList();
        var executedCount = executed.Count;
        var thinkingActiveCount = executed.Count(i => i.ThinkingChars > 0);
        var thinkingActiveRateBps = executedCount > 0
            ? FixedPointStats.RoundDivToEven(10_000L * thinkingActiveCount, executedCount)
            : 0L;

        long totalThinkingChars = 0;
        long totalThinkingTokens = 0;
        long totalAnswerTokens = 0;
        long executedDurationMs = 0;
        var loopCount = 0;
        var truncatedCount = 0;

        foreach (var item in executed)
        {
            totalThinkingChars += item.ThinkingChars;
            totalThinkingTokens += item.EstimatedThinkingTokens;
            totalAnswerTokens += item.EstimatedAnswerTokens;
            executedDurationMs += item.DurationMs;
            if (item.ThinkingLoopDetected) loopCount++;
            if (item.TruncatedInThinking) truncatedCount++;
        }

        var meanThinkingTokensPerItem = executedCount > 0
            ? FixedPointStats.RoundDivToEven(totalThinkingTokens, executedCount)
            : 0L;
        var totalGeneratedTokens = totalThinkingTokens + totalAnswerTokens;
        var thinkingTokenShareBps = totalGeneratedTokens > 0
            ? FixedPointStats.RoundDivToEven(10_000L * totalThinkingTokens, totalGeneratedTokens)
            : 0L;
        var compositePer1k = meanThinkingTokensPerItem > 0
            ? FixedPointStats.RoundDivToEven(run.CompositeHarmonicBps * 1_000L, meanThinkingTokensPerItem)
            : 0L;

        var meanByPillar = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var shareByPillar = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        foreach (var pillarId in EnumeratePillarIdsInOrder(run.Pillars.Keys))
        {
            var pillarExecuted = run.Pillars[pillarId].Items.Where(i => !i.SkippedDueToContextLimit).ToList();
            if (pillarExecuted.Count == 0)
            {
                meanByPillar[pillarId] = 0L;
                shareByPillar[pillarId] = 0L;
                continue;
            }

            long pThink = 0;
            long pAns = 0;
            foreach (var item in pillarExecuted)
            {
                pThink += item.EstimatedThinkingTokens;
                pAns += item.EstimatedAnswerTokens;
            }

            meanByPillar[pillarId] = FixedPointStats.RoundDivToEven(pThink, pillarExecuted.Count);
            var pTotal = pThink + pAns;
            shareByPillar[pillarId] = pTotal > 0
                ? FixedPointStats.RoundDivToEven(10_000L * pThink, pTotal)
                : 0L;
        }

        var pillarDurationSum = run.Pillars.Values.Sum(p => p.DurationMs);
        var totalDurationMs = executedDurationMs > 0 ? executedDurationMs : pillarDurationSum;

        var requestedLevel = ReasoningLevel.Normalize(
            run.OptionsSnapshot.DisableThinking ? "off" : run.OptionsSnapshot.ReasoningEffort);

        int? budgetTokens = run.OptionsSnapshot.ReasoningBudgetTokens is >= 0
            ? run.OptionsSnapshot.ReasoningBudgetTokens
            : (run.ServerMetadata.ReasoningBudget is >= 0 ? run.ServerMetadata.ReasoningBudget : null);

        var summary = new ReasoningAnalyticsSummary
        {
            RequestedReasoningLevel = requestedLevel,
            EffectiveReasoningLevel = effectiveLevel,
            ReasoningSource = reasoningSource,
            ReasoningBudgetTokens = budgetTokens,
            ExecutedItemCount = executedCount,
            ThinkingActiveItemCount = thinkingActiveCount,
            ThinkingActiveRateBps = thinkingActiveRateBps,
            TotalThinkingChars = totalThinkingChars,
            TotalEstimatedThinkingTokens = totalThinkingTokens,
            TotalEstimatedAnswerTokens = totalAnswerTokens,
            MeanThinkingTokensPerItem = meanThinkingTokensPerItem,
            ThinkingTokenShareBps = thinkingTokenShareBps,
            CompositeHarmonicBpsPer1kThinkingTokens = compositePer1k,
            ThinkingLoopCount = loopCount,
            TruncatedInThinkingCount = truncatedCount,
            TotalDurationMs = totalDurationMs,
            MeanThinkingTokensByPillar = meanByPillar,
            ThinkingShareBpsByPillar = shareByPillar
        };

        run.ReasoningAnalytics = summary;
        return summary;
    }

    private static IEnumerable<string> EnumeratePillarIdsInOrder(IEnumerable<string> keys)
    {
        var keySet = new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase);
        foreach (var canonical in PillarId.All)
        {
            if (keySet.Remove(canonical))
            {
                yield return canonical;
            }
        }

        foreach (var extra in keySet.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            yield return extra;
        }
    }
}
