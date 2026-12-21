using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using PandaBench.Core;

namespace PandaBench.App.Models;

public sealed record ComboOption<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

public sealed class SelectableChoice : INotifyPropertyChanged
{
    private bool _isChecked;

    public SelectableChoice(string key, string label, bool isChecked = false)
    {
        Key = key;
        Label = label;
        _isChecked = isChecked;
    }

    public string Key { get; }
    public string Label { get; }

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked != value)
            {
                _isChecked = value;
                OnPropertyChanged();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class SelectableModelItem : INotifyPropertyChanged
{
    private bool _isChecked;

    public required AutoTunerModel Model { get; init; }
    public string Id => Model.Id;
    public string QuantDisplay => string.IsNullOrWhiteSpace(Model.Quant) ? "?" : Model.Quant!;
    public string ParamsDisplay => Model.ParamsB is > 0 ? $"{Model.ParamsB.Value.ToString("0.#", CultureInfo.InvariantCulture)}B" : "—";
    public string MaxContextDisplay => Model.ContextWindow > 0 ? ServerRuntimeInfo.FormatContextSize(Model.ContextWindow) : "—";
    public bool Runnable => Model.Runnable;
    public string LoraDisplay => (Model.LoraCount ?? Model.AvailableLoras?.Count ?? 0) is > 0 and var lc ? $" · {lc} LoRA(s)" : string.Empty;
    public string DisplayText => Model.Runnable
        ? $"{Model.Id} · {QuantDisplay} · {ParamsDisplay} · Max {MaxContextDisplay}{LoraDisplay}"
        : $"{Model.Id} · {QuantDisplay} · [nicht startbar: {Model.UnavailableReason}]";

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked != value)
            {
                _isChecked = value;
                OnPropertyChanged();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class SelectableRuntimeItem : INotifyPropertyChanged
{
    private bool _isChecked;

    public required AutoTunerRuntime Runtime { get; init; }
    public string Id => Runtime.Id;
    public bool Available => Runtime.Available;
    public string EngineVersionDisplay => !string.IsNullOrWhiteSpace(Runtime.BuildInfo)
        ? Runtime.BuildInfo!
        : (Runtime.Build ?? "—");
    public string DisplayText => Runtime.Available
        ? $"{Runtime.Id} · {RuntimeKeys.DisplayBackend(Runtime.Backend)} · {EngineVersionDisplay}{(Runtime.IsDefault ? " [Default]" : string.Empty)}"
        : $"{Runtime.Id} · {RuntimeKeys.DisplayBackend(Runtime.Backend)} · [nicht verfügbar: {Runtime.UnavailableReason}]";

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked != value)
            {
                _isChecked = value;
                OnPropertyChanged();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class LiveTaskRow
{
    public int SequenceNumber { get; init; }
    public required string ItemId { get; init; }
    public required string PillarId { get; init; }
    public required string PillarDisplay { get; init; }
    public required string Stage { get; init; }
    public required string ReasoningLevel { get; init; }
    public required string Status { get; init; }
    public required string StatusDisplay { get; init; }
    public required string StatusCategory { get; init; }
    public required long ScoreBps { get; init; }
    public required string ScoreDisplay { get; init; }
    public required int ThinkingTokens { get; init; }
    public required string ThinkingTokensDisplay { get; init; }
    public required long DurationMs { get; init; }
    public required string DurationDisplay { get; init; }
    public required string VerificationSummary { get; init; }
    public PillarItemResult? FullItem { get; init; }

    public static LiveTaskRow FromPillarItem(PillarItemResult item, string effectiveReasoning, int sequenceNumber = 0)
    {
        var stage = BuildStageLabel(item.PillarId, item.Category, item.SubCategory, item.Tier);
        var verif = !string.IsNullOrWhiteSpace(item.VerificationLog)
            ? CollapseOneLine(item.VerificationLog, 140)
            : (item.SkippedDueToContextLimit ? "Anti-OOM Kontext-Gate" : item.Status);
        if (item.RequeryCount > 0)
        {
            var rqText = !string.IsNullOrWhiteSpace(item.RequeryNote) ? item.RequeryNote : $"Retry #{item.RequeryCount}";
            verif = $"{rqText} · {verif}";
        }

        var statusDisp = FormatStatusBadge(item.Status);
        if (item.RequeryCount > 0)
        {
            statusDisp = $"{statusDisp} · ↻{item.RequeryCount}";
        }

        return new LiveTaskRow
        {
            SequenceNumber = sequenceNumber,
            ItemId = item.ItemId,
            PillarId = item.PillarId,
            PillarDisplay = PandaBench.Core.PillarId.DisplayName(item.PillarId),
            Stage = stage,
            ReasoningLevel = effectiveReasoning,
            Status = item.Status,
            StatusDisplay = statusDisp,
            StatusCategory = ClassifyStatus(item.Status),
            ScoreBps = item.ScoreBps,
            ScoreDisplay = item.SkippedDueToContextLimit ? "—" : FormatPct(item.ScoreBps),
            ThinkingTokens = item.EstimatedThinkingTokens,
            ThinkingTokensDisplay = item.SkippedDueToContextLimit ? "—" : item.EstimatedThinkingTokens.ToString("N0", CultureInfo.InvariantCulture),
            DurationMs = item.DurationMs,
            DurationDisplay = item.SkippedDueToContextLimit ? "0 ms" : FormatDuration(item.DurationMs),
            VerificationSummary = verif,
            FullItem = item
        };
    }

    public static LiveTaskRow FromArchivedItem(ArchivedItemScore item, string effectiveReasoning, int sequenceNumber = 0)
    {
        var stage = BuildStageLabel(item.PillarId, item.Category, item.SubCategory, item.Tier);
        var flags = new List<string>();
        if (item.RequeryCount > 0) flags.Add(!string.IsNullOrWhiteSpace(item.RequeryNote) ? item.RequeryNote : $"Retry #{item.RequeryCount}");
        if (item.SkippedDueToContextLimit) flags.Add("Kontext-Skip");
        if (item.ThinkingLoopDetected) flags.Add("Think-Loop");
        if (item.TruncatedInThinking) flags.Add("Truncated-in-Thinking");
        if (flags.Count == 0) flags.Add(item.Passed ? "Verifiziert bestanden" : item.Status);

        var statusDisp = FormatStatusBadge(item.Status);
        if (item.RequeryCount > 0)
        {
            statusDisp = $"{statusDisp} · ↻{item.RequeryCount}";
        }

        return new LiveTaskRow
        {
            SequenceNumber = sequenceNumber,
            ItemId = item.ItemId,
            PillarId = item.PillarId,
            PillarDisplay = PandaBench.Core.PillarId.DisplayName(item.PillarId),
            Stage = stage,
            ReasoningLevel = effectiveReasoning,
            Status = item.Status,
            StatusDisplay = statusDisp,
            StatusCategory = ClassifyStatus(item.Status),
            ScoreBps = item.ScoreBps,
            ScoreDisplay = item.SkippedDueToContextLimit ? "—" : FormatPct(item.ScoreBps),
            ThinkingTokens = item.EstimatedThinkingTokens,
            ThinkingTokensDisplay = item.SkippedDueToContextLimit ? "—" : item.EstimatedThinkingTokens.ToString("N0", CultureInfo.InvariantCulture),
            DurationMs = item.DurationMs,
            DurationDisplay = item.SkippedDueToContextLimit ? "0 ms" : FormatDuration(item.DurationMs),
            VerificationSummary = string.Join(" · ", flags),
            FullItem = null
        };
    }

    private static string BuildStageLabel(string pillarId, string category, string subCategory, string tier)
    {
        if (string.Equals(pillarId, PandaBench.Core.PillarId.RulerCtx, StringComparison.OrdinalIgnoreCase))
        {
            var tierDisp = !string.IsNullOrWhiteSpace(subCategory) ? subCategory : tier;
            return string.IsNullOrWhiteSpace(category) ? tierDisp : $"{category} · {tierDisp}";
        }

        var parts = new[] { category, subCategory, tier }
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        return string.Join(" · ", parts);
    }

    public static string ClassifyStatus(string? status)
    {
        var s = (status ?? string.Empty).Trim().ToLowerInvariant();
        if (s == "passed") return "passed";
        if (s == "partial") return "partial";
        if (s.StartsWith("skipped", StringComparison.Ordinal)) return "skipped";
        return "failed";
    }

    public static string FormatStatusBadge(string? status) => (status ?? string.Empty).Trim() switch
    {
        "SkippedModelContextLimit" => "Skip: Modell",
        "SkippedServerContextLimit" => "Skip: Server",
        "SkippedContextLimit" => "Skip: Ctx",
        var other => other
    };

    public static string FormatPct(long bps)
        => $"{(bps / 100.0).ToString("0.00", CultureInfo.InvariantCulture)}%";

    public static string FormatDuration(long ms)
    {
        if (ms < 1000) return $"{ms} ms";
        var sec = ms / 1000.0;
        if (sec < 60) return $"{sec.ToString("0.0", CultureInfo.InvariantCulture)} s";
        var ts = TimeSpan.FromMilliseconds(ms);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}h {ts.Minutes:D2}m {ts.Seconds:D2}s"
            : $"{ts.Minutes}m {ts.Seconds:D2}s";
    }

    public static string CollapseOneLine(string text, int maxLen)
    {
        var single = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return single.Length <= maxLen ? single : single[..maxLen] + "…";
    }
}

public sealed class ReasoningEfficiencyRow
{
    public required string ReasoningLevel { get; init; }
    public required string DisplayLabel { get; init; }
    public required long HarmonicBps { get; init; }
    public required string HarmonicDisplay { get; init; }
    public required long ArithmeticBps { get; init; }
    public required string ArithmeticDisplay { get; init; }
    public required long DeltaVsBaselineBps { get; init; }
    public required string DeltaDisplay { get; init; }
    public required long MeanThinkingTokens { get; init; }
    public required string ThinkTokensDisplay { get; init; }
    public required long ThinkingShareBps { get; init; }
    public required string ThinkShareDisplay { get; init; }
    public required long BpsPer1kThinking { get; init; }
    public required string EfficiencyDisplay { get; init; }
    public required long DurationMs { get; init; }
    public required string DurationDisplay { get; init; }
    public required string LoopsAndTruncDisplay { get; init; }
    public required long HolmPBps { get; init; }
    public required string HolmPDisplay { get; init; }
    public required bool IsSignificant { get; init; }
    public required bool IsSweetSpot { get; init; }
    public required bool IsPareto { get; init; }
    public required string StatusBadge { get; init; }

    public static ReasoningEfficiencyRow FromPoint(ReasoningLevelPoint p, string baselineLevel)
    {
        var inv = CultureInfo.InvariantCulture;
        var isBase = string.Equals(p.ReasoningLevel, baselineLevel, StringComparison.OrdinalIgnoreCase);
        var isSig = !isBase && p.HolmAdjustedPValueVsBaselineBps <= 500;
        var status = p.IsRecommendedSweetSpot
            ? "★ Sweet-Spot"
            : (p.IsParetoOptimal ? "Pareto" : "—");

        return new ReasoningEfficiencyRow
        {
            ReasoningLevel = p.ReasoningLevel,
            DisplayLabel = p.DisplayLabel,
            HarmonicBps = p.CompositeHarmonicBps,
            HarmonicDisplay = LiveTaskRow.FormatPct(p.CompositeHarmonicBps),
            ArithmeticBps = p.CompositeArithmeticBps,
            ArithmeticDisplay = LiveTaskRow.FormatPct(p.CompositeArithmeticBps),
            DeltaVsBaselineBps = p.DeltaVsBaselineHarmonicBps,
            DeltaDisplay = isBase
                ? "Basis"
                : $"{(p.DeltaVsBaselineHarmonicBps / 100.0).ToString("+0.00;-0.00;0.00", inv)} pp",
            MeanThinkingTokens = p.MeanThinkingTokensPerItem,
            ThinkTokensDisplay = p.MeanThinkingTokensPerItem.ToString("N0", inv),
            ThinkingShareBps = p.ThinkingTokenShareBps,
            ThinkShareDisplay = LiveTaskRow.FormatPct(p.ThinkingTokenShareBps),
            BpsPer1kThinking = p.CompositeHarmonicBpsPer1kThinkingTokens,
            EfficiencyDisplay = p.MeanThinkingTokensPerItem > 0
                ? $"{(p.CompositeHarmonicBpsPer1kThinkingTokens / 100.0).ToString("0.00", inv)} pp/1k"
                : "—",
            DurationMs = p.TotalDurationMs,
            DurationDisplay = LiveTaskRow.FormatDuration(p.TotalDurationMs),
            LoopsAndTruncDisplay = $"{p.ThinkingLoopCount} / {p.TruncatedInThinkingCount}",
            HolmPBps = p.HolmAdjustedPValueVsBaselineBps,
            HolmPDisplay = isBase
                ? "—"
                : (p.HolmAdjustedPValueVsBaselineBps / 10_000.0).ToString("0.0000", inv),
            IsSignificant = isSig,
            IsSweetSpot = p.IsRecommendedSweetSpot,
            IsPareto = p.IsParetoOptimal,
            StatusBadge = status
        };
    }
}

public sealed class PillarPairRow
{
    public required string PillarId { get; init; }
    public required string DisplayName { get; init; }
    public required int SharedItems { get; init; }
    public required int ExcludedSkippedItems { get; init; }
    public required long MeanScoreABps { get; init; }
    public required string MeanScoreADisplay { get; init; }
    public required long MeanScoreBBps { get; init; }
    public required string MeanScoreBDisplay { get; init; }
    public required long MeanDiffBps { get; init; }
    public required string MeanDiffDisplay { get; init; }
    public required int WinsA { get; init; }
    public required int WinsB { get; init; }
    public required int Ties { get; init; }
    public required long CliffsDeltaBps { get; init; }
    public required string CliffsDisplay { get; init; }
    public required long ExactSignPValueBps { get; init; }
    public required string SignPDisplay { get; init; }
    public required long HolmAdjustedPValueBps { get; init; }
    public required string HolmPDisplay { get; init; }
    public required bool IsHolmSignificant { get; init; }

    public static PillarPairRow FromEntry(PillarComparisonEntry e)
    {
        var inv = CultureInfo.InvariantCulture;
        return new PillarPairRow
        {
            PillarId = e.PillarId,
            DisplayName = e.DisplayName,
            SharedItems = e.SharedItems,
            ExcludedSkippedItems = e.ExcludedSkippedItems,
            MeanScoreABps = e.MeanScoreABps,
            MeanScoreADisplay = LiveTaskRow.FormatPct(e.MeanScoreABps),
            MeanScoreBBps = e.MeanScoreBBps,
            MeanScoreBDisplay = LiveTaskRow.FormatPct(e.MeanScoreBBps),
            MeanDiffBps = e.MeanDiffBps,
            MeanDiffDisplay = $"{(e.MeanDiffBps / 100.0).ToString("+0.00;-0.00;0.00", inv)} pp",
            WinsA = e.WinsA,
            WinsB = e.WinsB,
            Ties = e.Ties,
            CliffsDeltaBps = e.CliffsDeltaBps,
            CliffsDisplay = $"{(e.CliffsDeltaBps / 10_000.0).ToString("+0.000;-0.000;0.000", inv)} ({e.CliffsMagnitude})",
            ExactSignPValueBps = e.ExactSignPValueBps,
            SignPDisplay = (e.ExactSignPValueBps / 10_000.0).ToString("0.0000", inv),
            HolmAdjustedPValueBps = e.HolmAdjustedPValueBps,
            HolmPDisplay = (e.HolmAdjustedPValueBps / 10_000.0).ToString("0.0000", inv),
            IsHolmSignificant = e.SharedItems > 0 && e.HolmAdjustedPValueBps <= 500
        };
    }
}

public sealed class PairedItemDiffRow
{
    public required string ItemId { get; init; }
    public required string PillarDisplay { get; init; }
    public required string CategoryTierDisplay { get; init; }
    public required long ScoreABps { get; init; }
    public required string ScoreADisplay { get; init; }
    public required long ScoreBBps { get; init; }
    public required string ScoreBDisplay { get; init; }
    public required long DiffBps { get; init; }
    public required string DiffDisplay { get; init; }
    public required int ThinkingTokensA { get; init; }
    public required int ThinkingTokensB { get; init; }
    public required int DeltaThinkingTokens { get; init; }
    public required string DeltaThinkingDisplay { get; init; }

    public static PairedItemDiffRow FromItem(PairedItemDiff d)
    {
        var inv = CultureInfo.InvariantCulture;
        var catTier = string.IsNullOrWhiteSpace(d.Tier) ? d.Category : $"{d.Category} · {d.Tier}";
        var dt = d.ThinkingTokensA - d.ThinkingTokensB;
        return new PairedItemDiffRow
        {
            ItemId = d.ItemId,
            PillarDisplay = PillarId.DisplayName(d.PillarId),
            CategoryTierDisplay = catTier,
            ScoreABps = d.ScoreABps,
            ScoreADisplay = LiveTaskRow.FormatPct(d.ScoreABps),
            ScoreBBps = d.ScoreBBps,
            ScoreBDisplay = LiveTaskRow.FormatPct(d.ScoreBBps),
            DiffBps = d.DiffBps,
            DiffDisplay = $"{(d.DiffBps / 100.0).ToString("+0.00;-0.00;0.00", inv)} pp",
            ThinkingTokensA = d.ThinkingTokensA,
            ThinkingTokensB = d.ThinkingTokensB,
            DeltaThinkingTokens = dt,
            DeltaThinkingDisplay = dt.ToString("+0;-0;0", inv)
        };
    }
}

public sealed class LeaderboardRow
{
    public required int Rank { get; init; }
    public required string ModelFamily { get; init; }
    public required string Quant { get; init; }
    public required string Backend { get; init; }
    public required string KvCacheKey { get; init; }
    public required string EffectiveReasoningLevel { get; init; }
    public required string ContextDisplay { get; init; }
    public required long CompositeHarmonicBps { get; init; }
    public required string HarmonicDisplay { get; init; }
    public required long CompositeArithmeticBps { get; init; }
    public required string ArithmeticDisplay { get; init; }
    public required string WilsonCiDisplay { get; init; }
    public required long CodeHybridBps { get; init; }
    public required string CodeDisplay { get; init; }
    public required long RulerCtxBps { get; init; }
    public required string RulerDisplay { get; init; }
    public required long BfclToolsBps { get; init; }
    public required string BfclDisplay { get; init; }
    public required long OneShotRepoBps { get; init; }
    public required string OneShotDisplay { get; init; }
    public required long BidiPerturbBps { get; init; }
    public required string BidiDisplay { get; init; }
    public required long AgenticHarnessBps { get; init; }
    public required string AgenticDisplay { get; init; }
    public required int EffectiveContextK { get; init; }
    public required string EffectiveContextDisplay { get; init; }
    public required long MeanThinkingTokensPerItem { get; init; }
    public required double MeanGenTokPerSecSort { get; init; }
    public required string GenTokPerSecDisplay { get; init; }
    public required int RunCount { get; init; }
    public required GroupedLeaderboardEntry Entry { get; init; }

    public static LeaderboardRow FromEntry(GroupedLeaderboardEntry e)
    {
        var inv = CultureInfo.InvariantCulture;
        var ctxDisp = $"{ServerRuntimeInfo.FormatContextSize(e.ServerContextSize)} / {ServerRuntimeInfo.FormatContextSize(e.ModelNativeContextSize)}";
        var modelLabel = e.ModelFamily;
        if (!e.RepresentativeRecord.IsComplete)
        {
            modelLabel = $"{modelLabel} [⏳ Live {e.RepresentativeRecord.Items.Count}]";
        }
        if (e.TotalRequeryCount > 0)
        {
            modelLabel = $"{modelLabel} (↻{e.TotalRequeryCount})";
        }
        return new LeaderboardRow
        {
            Rank = e.Rank,
            ModelFamily = modelLabel,
            Quant = e.Quant,
            Backend = RuntimeKeys.DisplayBackend(e.Backend),
            KvCacheKey = e.KvCacheKey,
            EffectiveReasoningLevel = e.EffectiveReasoningLevel,
            ContextDisplay = ctxDisp,
            CompositeHarmonicBps = e.CompositeHarmonicBps,
            HarmonicDisplay = LiveTaskRow.FormatPct(e.CompositeHarmonicBps),
            CompositeArithmeticBps = e.CompositeArithmeticBps,
            ArithmeticDisplay = LiveTaskRow.FormatPct(e.CompositeArithmeticBps),
            WilsonCiDisplay = $"{(e.CompositeWilsonLowerBps / 100.0).ToString("0.0", inv)}–{(e.CompositeWilsonUpperBps / 100.0).ToString("0.0", inv)}%",
            CodeHybridBps = e.CodeHybridBps,
            CodeDisplay = LiveTaskRow.FormatPct(e.CodeHybridBps),
            RulerCtxBps = e.RulerCtxBps,
            RulerDisplay = LiveTaskRow.FormatPct(e.RulerCtxBps),
            BfclToolsBps = e.BfclToolsBps,
            BfclDisplay = LiveTaskRow.FormatPct(e.BfclToolsBps),
            OneShotRepoBps = e.OneShotRepoBps,
            OneShotDisplay = LiveTaskRow.FormatPct(e.OneShotRepoBps),
            BidiPerturbBps = e.BidiPerturbBps,
            BidiDisplay = e.HasBidiPerturb ? LiveTaskRow.FormatPct(e.BidiPerturbBps) : "—",
            AgenticHarnessBps = e.AgenticHarnessBps,
            AgenticDisplay = e.HasAgenticHarness ? LiveTaskRow.FormatPct(e.AgenticHarnessBps) : "—",
            EffectiveContextK = e.EffectiveContextK,
            EffectiveContextDisplay = e.EffectiveContextK > 0 ? $"{e.EffectiveContextK}k" : "—",
            MeanThinkingTokensPerItem = e.MeanThinkingTokensPerItem,
            MeanGenTokPerSecSort = e.MeanGenTokPerSec ?? -1.0,
            GenTokPerSecDisplay = e.MeanGenTokPerSec is > 0 ? e.MeanGenTokPerSec.Value.ToString("0.0", inv) : "—",
            RunCount = e.RunCount,
            Entry = e
        };
    }
}

public sealed class CampaignMatrixRow : INotifyPropertyChanged
{
    private string _status = CampaignItemStatus.Pending;
    private long _compositeHarmonicBps;
    private string _harmonicDisplay = "—";
    private long _reasoningTokensPerItem;
    private string _thinkDisplay = "—";
    private int _effectiveContextK;
    private string _effectiveCtxDisplay = "—";
    private long _durationMs;
    private string _durationDisplay = "—";
    private string _message = "Queued";
    private string _recordId = string.Empty;

    public required int Index { get; init; }
    public required string ModelId { get; init; }
    public required string RuntimeId { get; init; }
    public required string RuntimeDisplay { get; init; }
    public required string KvMode { get; init; }
    public required string ReasoningLevel { get; init; }
    public required int RepeatIndex { get; init; }

    public string Status
    {
        get => _status;
        set { if (_status != value) { _status = value; OnPropertyChanged(); } }
    }

    public long CompositeHarmonicBps
    {
        get => _compositeHarmonicBps;
        set { if (_compositeHarmonicBps != value) { _compositeHarmonicBps = value; OnPropertyChanged(); } }
    }

    public string HarmonicDisplay
    {
        get => _harmonicDisplay;
        set { if (_harmonicDisplay != value) { _harmonicDisplay = value; OnPropertyChanged(); } }
    }

    public long ReasoningTokensPerItem
    {
        get => _reasoningTokensPerItem;
        set { if (_reasoningTokensPerItem != value) { _reasoningTokensPerItem = value; OnPropertyChanged(); } }
    }

    public string ThinkDisplay
    {
        get => _thinkDisplay;
        set { if (_thinkDisplay != value) { _thinkDisplay = value; OnPropertyChanged(); } }
    }

    public int EffectiveContextK
    {
        get => _effectiveContextK;
        set { if (_effectiveContextK != value) { _effectiveContextK = value; OnPropertyChanged(); } }
    }

    public string EffectiveCtxDisplay
    {
        get => _effectiveCtxDisplay;
        set { if (_effectiveCtxDisplay != value) { _effectiveCtxDisplay = value; OnPropertyChanged(); } }
    }

    public long DurationMs
    {
        get => _durationMs;
        set { if (_durationMs != value) { _durationMs = value; OnPropertyChanged(); } }
    }

    public string DurationDisplay
    {
        get => _durationDisplay;
        set { if (_durationDisplay != value) { _durationDisplay = value; OnPropertyChanged(); } }
    }

    public string Message
    {
        get => _message;
        set { if (_message != value) { _message = value; OnPropertyChanged(); } }
    }

    public string RecordId
    {
        get => _recordId;
        set { if (_recordId != value) { _recordId = value; OnPropertyChanged(); } }
    }

    public static CampaignMatrixRow FromItem(CampaignMatrixItem item)
    {
        var row = new CampaignMatrixRow
        {
            Index = item.Index,
            ModelId = item.ModelId,
            RuntimeId = item.RuntimeId,
            RuntimeDisplay = string.IsNullOrWhiteSpace(item.RuntimeId) ? "default" : item.RuntimeId,
            KvMode = item.KvMode,
            ReasoningLevel = item.ReasoningLevel,
            RepeatIndex = item.RepeatIndex
        };
        row.UpdateFrom(item);
        return row;
    }

    public void UpdateFrom(CampaignMatrixItem item)
    {
        Status = item.Status;
        CompositeHarmonicBps = item.CompositeHarmonicBps;
        HarmonicDisplay = item.CompositeHarmonicBps > 0 || item.Status == CampaignItemStatus.Completed
            ? LiveTaskRow.FormatPct(item.CompositeHarmonicBps)
            : "—";
        ReasoningTokensPerItem = item.ReasoningTokensPerItem;
        ThinkDisplay = item.Status == CampaignItemStatus.Completed || item.ReasoningTokensPerItem > 0
            ? item.ReasoningTokensPerItem.ToString("N0", CultureInfo.InvariantCulture)
            : "—";
        EffectiveContextK = item.EffectiveContextK;
        EffectiveCtxDisplay = item.EffectiveContextK > 0 ? $"{item.EffectiveContextK}k" : "—";
        DurationMs = item.DurationMs;
        DurationDisplay = item.DurationMs > 0 ? LiveTaskRow.FormatDuration(item.DurationMs) : "—";
        Message = item.Message;
        RecordId = item.RecordId;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed record ArchivedRunChoice(
    string RecordId,
    string Label,
    string PairLabel,
    ArchivedRunRecord Record,
    BenchmarkRunResult? InMemoryRun = null)
{
    public override string ToString() => Label;
}

public sealed record RawItemChoice(
    string ItemId,
    string PillarId,
    string Status,
    long ScoreBps,
    string Label,
    PillarItemResult? FullItem,
    ArchivedItemScore? ArchivedItem,
    string EffectiveReasoningLevel)
{
    public override string ToString() => Label;
}

public sealed record MetricBarItem(
    string Label,
    string ValueText,
    double Percentage,
    Brush BarBrush,
    string TooltipText);

public sealed record OneShotRubricRow(
    string StatusText,
    bool Passed,
    string Name,
    string WeightDisplay,
    string ScoreDisplay,
    string Detail);

public sealed class OneShotStudioTaskItem
{
    public string PillarId { get; init; } = PandaBench.Core.PillarId.OneShotRepo;
    public required string TaskId { get; init; }
    public required string Slug { get; init; }
    public required string Title { get; init; }
    public required string Summary { get; init; }
    public required string ControlsHint { get; init; }
    public required string ArtifactType { get; init; }
    public required string ArtifactTypeBadge { get; init; }
    public required bool IsQueried { get; init; }
    public required bool IsPlayable { get; init; }
    public required bool IsCpp { get; init; }
    public required bool HasSource { get; init; }
    public required long AutoScoreBps { get; init; }
    public required string AutoScoreDisplay { get; init; }
    public required bool HasManualReview { get; init; }
    public required long ManualScoreBps { get; init; }
    public required string ManualScoreDisplay { get; init; }
    public required string CombinedBadgeText { get; init; }
    public required string StatusCategory { get; init; }
    public required ImageSource? PreviewImage { get; init; }
    public bool HasPreviewImage => PreviewImage is not null;
    public required string PlaceholderGlyph { get; init; }
    public required string PlaceholderText { get; init; }
    public required string TaskFolderPath { get; init; }
    public required string EntryFilePath { get; init; }
    public required string SourceFilePath { get; init; }
    public string WebInspectorFilePath { get; init; } = string.Empty;
    public required string FileStatsDisplay { get; init; }
    public required string PlayButtonText { get; init; }
    public required IReadOnlyList<OneShotRubricRow> RubricRows { get; init; }
    public OneShotManualReview? ExistingReview { get; init; }
    public string? ErrorDetail { get; init; }
    public int RequeryCount { get; init; }
    public string? RequeryNote { get; init; }
}
