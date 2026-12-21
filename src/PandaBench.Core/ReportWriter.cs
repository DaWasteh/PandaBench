using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PandaBench.Core;

/// <summary>
/// Writes per-run artifacts (<c>run_result.json</c> and <c>run_summary.md</c>) atomically
/// into a run's output directory.
/// </summary>
public static class ReportWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public static (string JsonPath, string MarkdownPath) WriteRunArtifacts(BenchmarkRunResult run, string runDirectory)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (string.IsNullOrWhiteSpace(runDirectory))
        {
            throw new ArgumentException("Run directory is required.", nameof(runDirectory));
        }

        var fullDir = Path.GetFullPath(runDirectory);
        Directory.CreateDirectory(fullDir);

        var redactedSnapshot = string.IsNullOrWhiteSpace(run.OptionsSnapshot.ServerApiKey)
            ? run.OptionsSnapshot
            : run.OptionsSnapshot with { ServerApiKey = "[REDACTED]" };

        var serializableRun = new BenchmarkRunResult
        {
            RecordId = run.RecordId,
            RunId = run.RunId,
            ToolVersion = run.ToolVersion,
            SuiteId = run.SuiteId,
            SuiteManifestSha256 = run.SuiteManifestSha256,
            SuiteProfile = run.SuiteProfile,
            IsComplete = run.IsComplete,
            IsOfficialComparable = run.IsOfficialComparable,
            StartedAt = run.StartedAt,
            CompletedAt = run.CompletedAt,
            ModelId = run.ModelId,
            ModelIdentity = run.ModelIdentity,
            ServerMetadata = run.ServerMetadata,
            Seed = run.Seed,
            OptionsSnapshot = redactedSnapshot,
            Pillars = run.Pillars,
            CompositeArithmeticBps = run.CompositeArithmeticBps,
            CompositeHarmonicBps = run.CompositeHarmonicBps,
            CompositeWilsonLowerBps = run.CompositeWilsonLowerBps,
            CompositeWilsonUpperBps = run.CompositeWilsonUpperBps,
            RulerDiagnostics = run.RulerDiagnostics,
            CodeDiagnostics = run.CodeDiagnostics,
            BfclDiagnostics = run.BfclDiagnostics,
            OneShotDiagnostics = run.OneShotDiagnostics,
            BidiPerturbDiagnostics = run.BidiPerturbDiagnostics,
            AgenticDiagnostics = run.AgenticDiagnostics,
            AllItemsSorted = run.AllItemsSorted,
            RunDirectory = run.RunDirectory,
            RunNotes = run.RunNotes,
            ServerCrashCount = run.ServerCrashCount,
            ServerCrashRetriesUsed = run.ServerCrashRetriesUsed,
            RequeriedTaskCount = run.RequeriedTaskCount,
            TotalRequeryCount = run.TotalRequeryCount,
            RequeryAuditLog = run.RequeryAuditLog,
            EffectiveReasoningLevel = run.EffectiveReasoningLevel,
            ReasoningAnalytics = run.ReasoningAnalytics
        };

        var jsonPath = Path.Combine(fullDir, "run_result.json");
        var mdPath = Path.Combine(fullDir, "run_summary.md");

        ArchiveStore.WriteAtomicUtf8(jsonPath, JsonSerializer.Serialize(serializableRun, JsonOptions));
        ArchiveStore.WriteAtomicUtf8(mdPath, BuildMarkdownSummary(run));

        return (jsonPath, mdPath);
    }

    public static string BuildMarkdownSummary(BenchmarkRunResult run)
    {
        ArgumentNullException.ThrowIfNull(run);

        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        var analytics = run.ReasoningAnalytics;
        var kvDisplay = run.ServerMetadata.KvCacheDisplay
                        ?? (!string.IsNullOrWhiteSpace(run.OptionsSnapshot.KvSweepOverride)
                            && !string.Equals(run.OptionsSnapshot.KvSweepOverride, "default", StringComparison.OrdinalIgnoreCase)
                            ? run.OptionsSnapshot.KvSweepOverride
                            : ServerRuntimeInfo.UnknownValue);

        sb.AppendLine($"# PandaBench v{run.ToolVersion} Run Summary");
        sb.AppendLine();
        sb.AppendLine($"- **Run ID:** `{run.RunId}` (`{run.RecordId}`)");
        sb.AppendLine($"- **Model:** `{run.ModelId}` → Family `{run.ModelIdentity.Family}` | Quant `{run.ModelIdentity.Quant}`{(string.IsNullOrWhiteSpace(run.ModelIdentity.QuantMethod) ? string.Empty : $" ({run.ModelIdentity.QuantMethod})")}");
        sb.AppendLine($"- **Suite & Profile:** `{run.SuiteId}` · `{run.SuiteProfile}` · Manifest SHA-256 `{(string.IsNullOrWhiteSpace(run.SuiteManifestSha256) ? "n/a" : run.SuiteManifestSha256[..Math.Min(16, run.SuiteManifestSha256.Length)])}…`");
        sb.AppendLine($"- **Status:** Complete=`{run.IsComplete}` · Official Comparable=`{run.IsOfficialComparable}` · Seed=`{run.Seed}`");
        sb.AppendLine($"- **Runtime:** `{run.ServerMetadata.DisplayLabel}` · Engine=`{run.ServerMetadata.Engine}` · Backend=`{run.ServerMetadata.Backend}` ({run.ServerMetadata.BackendSource})");
        if (run.ServerMetadata.Devices.Count > 0)
        {
            sb.AppendLine($"- **Devices:** {string.Join(", ", run.ServerMetadata.Devices)}");
        }
        sb.AppendLine($"- **KV Cache / FA:** KV=`{kvDisplay}` · FlashAttention=`{run.ServerMetadata.FlashAttention ?? "unknown"}`");
        sb.AppendLine($"- **Dual Context Ceiling:** {run.ServerMetadata.FormatContextSummary()}");
        sb.AppendLine($"- **Reasoning Control:** Requested=`{analytics.RequestedReasoningLevel}` · Effective=`{ReasoningLevel.DisplayLabel(analytics.EffectiveReasoningLevel)}` (`{analytics.EffectiveReasoningLevel}`, source=`{analytics.ReasoningSource}`{(analytics.ReasoningBudgetTokens.HasValue ? $", budget={analytics.ReasoningBudgetTokens.Value}" : string.Empty)})");
        if (!string.IsNullOrWhiteSpace(run.OptionsSnapshot.CampaignId))
        {
            sb.AppendLine($"- **Campaign:** `{run.OptionsSnapshot.CampaignId}` ({run.OptionsSnapshot.CampaignItemLabel})");
        }
        if (run.TotalRequeryCount > 0)
        {
            sb.AppendLine($"- **Counted Task Retries:** `{run.TotalRequeryCount}` retry/retries across `{run.RequeriedTaskCount}` task(s)");
        }

        sb.AppendLine();
        sb.AppendLine("## Composite Scores");
        sb.AppendLine();
        sb.AppendLine($"| Metric | Value |");
        sb.AppendLine($"| --- | ---: |");
        sb.AppendLine($"| Harmonic Composite | {FmtPct(run.CompositeHarmonicBps)} ({run.CompositeHarmonicBps.ToString(inv)} bps) |");
        sb.AppendLine($"| Arithmetic Composite | {FmtPct(run.CompositeArithmeticBps)} ({run.CompositeArithmeticBps.ToString(inv)} bps) |");
        sb.AppendLine($"| Wilson 95% CI (Overall Executed Pass Rate) | {FmtPct(run.CompositeWilsonLowerBps)} – {FmtPct(run.CompositeWilsonUpperBps)} |");
        sb.AppendLine($"| Duration | {Math.Max(0L, (long)(run.CompletedAt - run.StartedAt).TotalMilliseconds).ToString("N0", inv)} ms |");
        sb.AppendLine($"| Crash Recovery | Crashes={run.ServerCrashCount}, Retries={run.ServerCrashRetriesUsed} |");
        sb.AppendLine();

        sb.AppendLine("## Pillar Breakdown");
        sb.AppendLine();
        sb.AppendLine("| Pillar | Score | Passed / Executed / Skipped | Wilson 95% CI | Duration |");
        sb.AppendLine("| --- | ---: | ---: | ---: | ---: |");
        foreach (var pid in PillarId.All)
        {
            if (!run.Pillars.TryGetValue(pid, out var p))
            {
                continue;
            }

            sb.AppendLine($"| {p.DisplayName} (`{p.PillarId}`) | {FmtPct(p.ScoreBps)} ({p.ScoreBps} bps) | {p.PassedItems}/{p.ExecutedItems}/{p.SkippedItems} | {FmtPct(p.WilsonLowerBps)}–{FmtPct(p.WilsonUpperBps)} | {p.DurationMs.ToString("N0", inv)} ms |");
        }

        if (run.RulerDiagnostics is { } ruler)
        {
            var has768 = ruler.Tiers.Any(t => t.TierTokens == 786_432);
            var has1024 = ruler.Tiers.Any(t => t.TierTokens == 1_048_576);
            var auccLabel = (has768 && has1024) ? "AUCC-8" : has1024 ? "AUCC-7" : "AUCC-6";
            var maxTierLabel = ruler.Tiers.Count > 0 && ruler.Tiers.Max(t => t.TierTokens) >= 1_048_576 ? "1M" : "512k";
            sb.AppendLine();
            sb.AppendLine($"## RULER Long-Context Breakdown (32k–{maxTierLabel})");
            sb.AppendLine();
            sb.AppendLine($"- **Full {auccLabel}:** {FmtPct(ruler.FullAucc6Bps)} · **<=420k AUCC:** {FmtPct(ruler.UpTo420kAuccBps)} · **Working 100k+:** {FmtPct(ruler.Working100kPlusBps)} · **Within-Ctx AUCC:** {FmtPct(ruler.MeasuredWithinCtxAuccBps)}");
            sb.AppendLine($"- **Effective Context (>=80%):** `{ruler.EffectiveContextK}k` · **Degradation Knee (>10% drop):** `{(ruler.DegradationKneeK > 0 ? $"{ruler.DegradationKneeK}k" : "none")}` · **32k->Max Drop:** {FmtPct(ruler.Drop32kToMaxBps)} · **Retention:** {FmtPct(ruler.RetentionMaxVs32kBps)}");
            sb.AppendLine($"- **Calibration:** `{ruler.TokenCalibrationMode}` · **Depth Quartiles (MK-NIAH):** [{string.Join(", ", ruler.DepthQuartilesBps.Select(FmtPct))}]");
            sb.AppendLine();
            sb.AppendLine("| Tier | Exec / Skip | Mean Score | MK-NIAH | MV-HOP | FREQ-AGG | QA-SYNTH | Prefill tok/s | Gen tok/s |");
            sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");
            foreach (var t in ruler.Tiers)
            {
                var pTps = t.MeanPrefillTokPerSec.HasValue ? t.MeanPrefillTokPerSec.Value.ToString("0.0", inv) : "—";
                var gTps = t.MeanGenTokPerSec.HasValue ? t.MeanGenTokPerSec.Value.ToString("0.0", inv) : "—";
                sb.AppendLine($"| {t.Label} (`{t.TierTokens}`) | {t.ExecutedCount}/{t.SkippedContextLimitCount} | {FmtPct(t.MeanScoreBps)} | {FmtPct(t.MkNiahBps)} | {FmtPct(t.MvHopBps)} | {FmtPct(t.FreqAggBps)} | {FmtPct(t.QaSynthBps)} | {pTps} | {gTps} |");
            }
        }

        if (run.BidiPerturbDiagnostics is { } bidi)
        {
            sb.AppendLine();
            sb.AppendLine("## Bidirectional & Perturbation Reasoning Breakdown");
            sb.AppendLine();
            sb.AppendLine($"- **Pillar Score:** {FmtPct(bidi.PillarScoreBps)} ({bidi.PillarScoreBps.ToString(inv)} bps) · **Full Quartet Pass:** {bidi.FullPassCount}/{bidi.TotalQuartets} · **Canonical Forward Pass:** {bidi.CanonicalForwardPassCount}/{bidi.TotalQuartets} ({FmtPct(bidi.CanonicalForwardBps)})");
            sb.AppendLine($"- **Cond. Bidirectional Consistency:** {FmtPct(bidi.CondBidirectionalBps)} (Grounded {FmtPct(bidi.GroundedBidirectionalBps)}, Raw Inverse {FmtPct(bidi.RawInverseBps)})");
            sb.AppendLine($"- **Cond. True Flip-Rate (Counterfactual):** {FmtPct(bidi.CondFlipSensitivityBps)} (Grounded {FmtPct(bidi.GroundedFlipSensitivityBps)})");
            sb.AppendLine($"- **Cond. Invariance Stability / False-Flip Rate:** {FmtPct(bidi.CondInvarianceBps)} / {FmtPct(bidi.CondFalseFlipRateBps)} (Grounded Invariance {FmtPct(bidi.GroundedInvarianceBps)})");
            sb.AppendLine();
            sb.AppendLine("| Quartet | Domain | Tier | Score | FWD | INV | CF | ISO |");
            sb.AppendLine("| --- | --- | --- | ---: | :---: | :---: | :---: | :---: |");
            foreach (var q in bidi.Quartets)
            {
                sb.AppendLine($"| `{q.QuartetId}` | {q.Domain} | {q.Tier} | {FmtPct(q.ItemScoreBps)} | {(q.FwdPass ? "PASS" : "FAIL")} | {(q.InvPass ? "PASS" : "FAIL")} | {(q.CfPass ? "PASS" : "FAIL")} | {(q.IsoPass ? "PASS" : "FAIL")} |");
            }
        }

        if (run.AgenticDiagnostics is { } agentic)
        {
            sb.AppendLine();
            sb.AppendLine("## Agentic Harness & Swarm Breakdown");
            sb.AppendLine();
            sb.AppendLine($"- **Pillar Score:** {FmtPct(agentic.PillarScoreBps)} ({agentic.PillarScoreBps.ToString(inv)} bps) · **Compiled:** {agentic.CompiledCount}/{agentic.TotalTasks} · **Clean Pass:** {agentic.PassedCount}/{agentic.TotalTasks} · **Self-Verified:** {agentic.SelfVerifiedCount}/{agentic.TotalTasks} ({FmtPct(agentic.SelfVerifiedRateBps)})");
            sb.AppendLine($"- **Neg-Constraint Violations:** {agentic.NegativeConstraintViolationCount} · **Total Agent Turns:** {agentic.TotalTurnsUsed} · **Total Tool Calls:** {agentic.TotalToolCalls}");
            var swarmTask = agentic.Tasks.FirstOrDefault(t => t.Swarm is not null);
            if (swarmTask?.Swarm is { } sw)
            {
                var aggTps = sw.AggregateGenTokPerSec.HasValue ? sw.AggregateGenTokPerSec.Value.ToString("0.0", inv) : "—";
                sb.AppendLine($"- **Parallel Swarm (`{swarmTask.TaskId}`):** ActiveSlots=`np={sw.ActiveParallelSlots}` (requested `np={sw.RequestedParallelSlots}`), Workers={sw.WorkersSucceeded}/{sw.WorkersSpawned}, MaxConcurrent={sw.MaxConcurrentWorkers}, Speedup={sw.ConcurrencyFactor.ToString("0.00", inv)}×, AggregateTok/s={aggTps}");
            }
            sb.AppendLine();
            sb.AppendLine("| Task | Lang | Mode | Tier | Score | Compiled | Self-Verified | Turns | Tools |");
            sb.AppendLine("| --- | --- | --- | --- | ---: | :---: | :---: | ---: | ---: |");
            foreach (var d in agentic.Tasks)
            {
                sb.AppendLine($"| `{d.TaskId}` ({d.Slug}) | {d.Language} | {d.Mode} | {d.Tier} | {FmtPct(d.ScoreBps)} | {(d.Compiled ? "YES" : "NO")} | {(d.SelfVerified ? "YES" : "NO")} | {d.TurnsUsed} | {d.ToolCallsExecuted} |");
            }
        }

        if (run.AllItemsSorted.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Task Results");
            sb.AppendLine();
            sb.AppendLine("| Pillar | Task | Status | Score | Checks | Duration | Think Tok |");
            sb.AppendLine("| --- | --- | --- | ---: | ---: | ---: | ---: |");
            foreach (var item in run.AllItemsSorted)
            {
                var scoreText = item.SkippedDueToContextLimit ? "—" : FmtPct(item.ScoreBps);
                var checksText = item.TotalAssertions > 0
                    ? $"{item.PassedAssertions}/{item.TotalAssertions}"
                    : "—";
                var thinkText = item.EstimatedThinkingTokens > 0
                    ? item.EstimatedThinkingTokens.ToString("N0", inv)
                    : "0";
                var statusText = item.RequeryCount > 0 ? $"{item.Status} (↻{item.RequeryCount})" : item.Status;
                sb.AppendLine($"| {PillarId.DisplayName(item.PillarId)} | `{item.ItemId}` | {statusText} | {scoreText} | {checksText} | {item.DurationMs.ToString("N0", inv)} ms | {thinkText} |");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Reasoning-Level Analytics");
        sb.AppendLine();
        sb.AppendLine("| Metric | Value |");
        sb.AppendLine("| --- | ---: |");
        sb.AppendLine($"| Effective Reasoning Level | `{analytics.EffectiveReasoningLevel}` ({analytics.ReasoningSource}) |");
        sb.AppendLine($"| Thinking Active Items | {analytics.ThinkingActiveItemCount}/{analytics.ExecutedItemCount} ({FmtPct(analytics.ThinkingActiveRateBps)}) |");
        sb.AppendLine($"| Total Thinking Chars | {analytics.TotalThinkingChars.ToString("N0", inv)} |");
        sb.AppendLine($"| Est. Thinking Tokens | {analytics.TotalEstimatedThinkingTokens.ToString("N0", inv)} |");
        sb.AppendLine($"| Est. Answer Tokens | {analytics.TotalEstimatedAnswerTokens.ToString("N0", inv)} |");
        sb.AppendLine($"| Mean Thinking Tokens / Item | {analytics.MeanThinkingTokensPerItem.ToString("N0", inv)} |");
        sb.AppendLine($"| Thinking Token Share | {FmtPct(analytics.ThinkingTokenShareBps)} |");
        sb.AppendLine($"| Harmonic bps / 1k Mean Think Tokens | {analytics.CompositeHarmonicBpsPer1kThinkingTokens.ToString("N0", inv)} |");
        sb.AppendLine($"| Thinking Loops / Truncated in Thinking | {analytics.ThinkingLoopCount} / {analytics.TruncatedInThinkingCount} |");

        if (analytics.MeanThinkingTokensByPillar.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("| Pillar | Mean Think Tokens / Item | Thinking Share |");
            sb.AppendLine("| --- | ---: | ---: |");
            foreach (var pid in PillarId.All)
            {
                if (!analytics.MeanThinkingTokensByPillar.TryGetValue(pid, out var meanTok))
                {
                    continue;
                }

                var share = analytics.ThinkingShareBpsByPillar.GetValueOrDefault(pid);
                sb.AppendLine($"| {PillarId.DisplayName(pid)} | {meanTok.ToString("N0", inv)} | {FmtPct(share)} |");
            }
        }

        if (run.RequeryAuditLog.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Task Re-Query / Retry Log");
            sb.AppendLine();
            foreach (var entry in run.RequeryAuditLog)
            {
                sb.AppendLine($"- {entry}");
            }
        }

        if (run.RunNotes.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Run Notes");
            sb.AppendLine();
            foreach (var note in run.RunNotes)
            {
                sb.AppendLine($"- {note}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("---");
        sb.AppendLine($"*Generated by PandaBench v{BenchmarkDefaults.ToolVersion} · MIT License*");

        return sb.ToString();

        string FmtPct(long bps) => $"{(bps / 100.0).ToString("0.00", inv)}%";
    }
}
