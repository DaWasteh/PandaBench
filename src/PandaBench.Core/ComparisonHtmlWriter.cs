using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PandaBench.Core;

/// <summary>
/// Generates a 100% offline self-contained interactive <c>comparison.html</c> (with embedded
/// Base64 <c>PandaBench.png</c> favicon &amp; header emblem, smooth inline SVG telemetry charts,
/// rich hover explanations, One-Shot visual &amp; playable showcase, dark/light themes, and
/// Lean-4 paired statistical comparison) plus <c>comparison.csv</c> strictly inside
/// <c>&lt;ArchiveRoot&gt;\_reports\</c>.
/// </summary>
public static partial class ComparisonHtmlWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public static (string HtmlPath, string CsvPath) WriteReports(
        string archiveRoot,
        ComparisonGroupBy defaultGroupBy = ComparisonGroupBy.Auto,
        string? outputDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(archiveRoot))
        {
            throw new ArgumentException("Archive root is required.", nameof(archiveRoot));
        }

        var records = ArchiveStore.LoadFromDirectory(archiveRoot);
        return WriteReports(records, archiveRoot, defaultGroupBy, outputDirectory);
    }

    public static (string HtmlPath, string CsvPath) WriteReports(
        IReadOnlyList<ArchivedRunRecord> records,
        string archiveRoot,
        ComparisonGroupBy defaultGroupBy = ComparisonGroupBy.Auto,
        string? outputDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (string.IsNullOrWhiteSpace(archiveRoot) && string.IsNullOrWhiteSpace(outputDirectory))
        {
            throw new ArgumentException("Archive root or output directory is required.", nameof(archiveRoot));
        }

        var isExplicitOutput = !string.IsNullOrWhiteSpace(outputDirectory);
        var resolvedArchiveRoot = string.IsNullOrWhiteSpace(archiveRoot)
            ? string.Empty
            : Path.GetFullPath(archiveRoot);
        var reportsDir = isExplicitOutput
            ? Path.GetFullPath(outputDirectory!)
            : Path.Combine(resolvedArchiveRoot, "_reports");
        Directory.CreateDirectory(reportsDir);

        var htmlPath = Path.Combine(reportsDir, "comparison.html");
        var csvPath = Path.Combine(reportsDir, "comparison.csv");

        var defaultScope = ResolveDefaultScope(records);
        var resolvedGroupBy = defaultGroupBy == ComparisonGroupBy.Auto
            ? ComparisonReport.ChooseDefaultGroupBy(ComparisonReport.FilterByScope(records, defaultScope))
            : defaultGroupBy;

        var leaderboard = ComparisonReport.BuildLeaderboard(
            records,
            resolvedGroupBy,
            defaultScope,
            ComparisonAggregateMode.Mean);

        var csvContent = BuildCsv(leaderboard);
        var htmlContent = BuildHtml(
            records,
            resolvedArchiveRoot,
            reportsDir,
            defaultGroupBy,
            resolvedGroupBy,
            defaultScope,
            bundleOneShotRuns: isExplicitOutput);

        ArchiveStore.WriteAtomicUtf8(csvPath, csvContent);
        ArchiveStore.WriteAtomicUtf8(htmlPath, htmlContent);

        return (htmlPath, csvPath);
    }

    private static ComparisonScope ResolveDefaultScope(IReadOnlyList<ArchivedRunRecord> records)
    {
        if (records.Any(r => !r.IsHistoricalImport && !r.IsComplete && (r.Items.Count > 0 || r.PillarScores.Count > 0)))
        {
            return ComparisonScope.AllRuns;
        }

        if (records.Any(r => !r.IsHistoricalImport && r.IsOfficialComparable))
        {
            return ComparisonScope.OfficialComparableOnly;
        }

        if (records.Any(r => !r.IsHistoricalImport && r.IsComplete))
        {
            return ComparisonScope.CompleteRuns;
        }

        return ComparisonScope.AllRuns;
    }

    public static string BuildCsv(IReadOnlyList<GroupedLeaderboardEntry> entries)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",",
            "Rank", "GroupKey", "DisplayName", "ModelFamily", "Quant", "Backend", "KvCacheKey",
            "EffectiveReasoningLevel", "ServerContextSize", "ModelNativeContextSize", "EffectiveMaxContextSize",
            "ContextLimitReason", "RunCount", "CompositeHarmonicBps", "CompositeArithmeticBps",
            "CompositeWilsonLowerBps", "CompositeWilsonUpperBps", "CodeHybridBps", "RulerCtxBps",
            "BfclToolsBps", "OneShotRepoBps", "BidiPerturbBps", "AgenticHarnessBps", "Ruler32kBps", "Ruler64kBps", "Ruler128kBps",
            "Ruler256kBps", "Ruler420kBps", "Ruler512kBps", "Ruler768kBps", "Ruler1024kBps", "EffectiveContextK", "DegradationKneeK",
            "MeanThinkingTokensPerItem", "ThinkingTokenShareBps", "CompositeBpsPer1kThinkingTokens",
            "MeanGenTokPerSec", "MeanPrefillTokPerSec", "TotalDurationMs"));

        foreach (var e in entries)
        {
            sb.AppendLine(string.Join(",",
                e.Rank.ToString(inv),
                CsvEscape(e.GroupKey),
                CsvEscape(e.DisplayName),
                CsvEscape(e.ModelFamily),
                CsvEscape(e.Quant),
                CsvEscape(e.Backend),
                CsvEscape(e.KvCacheKey),
                CsvEscape(e.EffectiveReasoningLevel),
                e.ServerContextSize?.ToString(inv) ?? string.Empty,
                e.ModelNativeContextSize?.ToString(inv) ?? string.Empty,
                e.EffectiveMaxContextSize?.ToString(inv) ?? string.Empty,
                CsvEscape(e.ContextLimitReason),
                e.RunCount.ToString(inv),
                e.CompositeHarmonicBps.ToString(inv),
                e.CompositeArithmeticBps.ToString(inv),
                e.CompositeWilsonLowerBps.ToString(inv),
                e.CompositeWilsonUpperBps.ToString(inv),
                e.CodeHybridBps.ToString(inv),
                e.RulerCtxBps.ToString(inv),
                e.BfclToolsBps.ToString(inv),
                e.OneShotRepoBps.ToString(inv),
                e.HasBidiPerturb ? e.BidiPerturbBps.ToString(inv) : string.Empty,
                e.HasAgenticHarness ? e.AgenticHarnessBps.ToString(inv) : string.Empty,
                e.RulerTiersBps.GetValueOrDefault(32_768).ToString(inv),
                e.RulerTiersBps.GetValueOrDefault(65_536).ToString(inv),
                e.RulerTiersBps.GetValueOrDefault(131_072).ToString(inv),
                e.RulerTiersBps.GetValueOrDefault(262_144).ToString(inv),
                e.RulerTiersBps.GetValueOrDefault(430_080).ToString(inv),
                e.RulerTiersBps.GetValueOrDefault(524_288).ToString(inv),
                e.RulerTiersBps.GetValueOrDefault(786_432).ToString(inv),
                e.RulerTiersBps.GetValueOrDefault(1_048_576).ToString(inv),
                e.EffectiveContextK.ToString(inv),
                e.DegradationKneeK.ToString(inv),
                e.MeanThinkingTokensPerItem.ToString(inv),
                e.ThinkingTokenShareBps.ToString(inv),
                e.CompositeBpsPer1kThinkingTokens.ToString(inv),
                e.MeanGenTokPerSec?.ToString("0.00", inv) ?? string.Empty,
                e.MeanPrefillTokPerSec?.ToString("0.00", inv) ?? string.Empty,
                e.TotalDurationMs.ToString(inv)));
        }

        return sb.ToString();
    }

    private static string CsvEscape(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Contains(',') || text.Contains('"') || text.Contains('\n') || text.Contains('\r'))
        {
            return $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }

        return text;
    }

    private static string BuildHtml(
        IReadOnlyList<ArchivedRunRecord> records,
        string archiveRoot,
        string reportsDir,
        ComparisonGroupBy requestedDefaultGroupBy,
        ComparisonGroupBy resolvedDefaultGroupBy,
        ComparisonScope defaultScope,
        bool bundleOneShotRuns)
    {
        var logoBase64 = LoadEmbeddedLogoBase64();
        var bundle = BuildReportBundle(
            records,
            archiveRoot,
            reportsDir,
            requestedDefaultGroupBy,
            resolvedDefaultGroupBy,
            defaultScope,
            bundleOneShotRuns);
        var bundleJson = EscapeJsonForScriptTag(SanitizeNoHttpUrls(JsonSerializer.Serialize(bundle, JsonOptions)));

        var faviconTag = string.IsNullOrEmpty(logoBase64)
            ? string.Empty
            : $"<link rel=\"icon\" type=\"image/png\" href=\"data:image/png;base64,{logoBase64}\" />";

        var headerLogoHtml = string.IsNullOrEmpty(logoBase64)
            ? "<div class=\"brand-fallback\" aria-hidden=\"true\">PB</div>"
            : $"<img class=\"brand-logo\" src=\"data:image/png;base64,{logoBase64}\" alt=\"PandaBench Logo\" width=\"44\" height=\"44\" />";

        var template = $$"""
<!DOCTYPE html>
<html lang="de" data-theme="dark">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <title>PandaBench v{{BenchmarkDefaults.ToolVersion}} — Precision LLM Evaluation &amp; One-Shot Showcase</title>
  {{faviconTag}}
  <style>
    :root {
      --bg: #090c12;
      --bg-mesh: radial-gradient(circle at 12% 8%, rgba(14,165,233,0.11), transparent 36%), radial-gradient(circle at 88% 12%, rgba(16,185,129,0.08), transparent 32%);
      --bg-elev: #101521;
      --bg-card: #131a29;
      --bg-subtle: #192235;
      --pinned-row-bg: #162a3f;
      --border: #243047;
      --border-strong: #354666;
      --text: #f1f5f9;
      --text-muted: #9aa9c4;
      --text-dim: #7384a3;
      --accent: #38bdf8;
      --accent-soft: rgba(56, 189, 248, 0.14);
      --accent-2: #a78bfa;
      --accent-2-soft: rgba(167, 139, 250, 0.16);
      --green: #10b981;
      --green-text: #34d399;
      --green-soft: rgba(16, 185, 129, 0.16);
      --amber: #f59e0b;
      --amber-text: #fbbf24;
      --amber-soft: rgba(245, 158, 11, 0.16);
      --rose: #f43f5e;
      --rose-text: #fda4af;
      --rose-soft: rgba(244, 63, 94, 0.16);
      --badge-bg: #1b2437;
      --shadow: 0 12px 32px rgba(0, 0, 0, 0.42);
      --grid-line: rgba(148, 163, 184, 0.18);
      --grid-line-minor: rgba(148, 163, 184, 0.08);
      --mono: "Cascadia Mono", "Consolas", "SFMono-Regular", monospace;
      --sans: "Bahnschrift", "Segoe UI Variable", "Segoe UI", system-ui, -apple-system, sans-serif;
    }
    html[data-theme="light"] {
      --bg: #f3f6fb;
      --bg-mesh: radial-gradient(circle at 12% 6%, rgba(2,132,199,0.07), transparent 35%), radial-gradient(circle at 86% 10%, rgba(5,150,105,0.06), transparent 32%);
      --bg-elev: #ffffff;
      --bg-card: #ffffff;
      --bg-subtle: #edf2f8;
      --pinned-row-bg: #e6f4fe;
      --border: #d5dfec;
      --border-strong: #9eb0c9;
      --text: #0d1321;
      --text-muted: #475569;
      --text-dim: #64748b;
      --accent: #0284c7;
      --accent-soft: #e0f2fe;
      --accent-2: #6d28d9;
      --accent-2-soft: #ede9fe;
      --green: #059669;
      --green-text: #065f46;
      --green-soft: #d1fae5;
      --amber: #d97706;
      --amber-text: #92400e;
      --amber-soft: #fef3c7;
      --rose: #f43f5e;
      --rose-text: #9f1239;
      --rose-soft: #ffe4e6;
      --badge-bg: #e2e8f0;
      --shadow: 0 10px 28px rgba(15, 23, 42, 0.08);
      --grid-line: rgba(51, 65, 85, 0.16);
      --grid-line-minor: rgba(51, 65, 85, 0.07);
    }
    * { box-sizing: border-box; }
    html { scroll-behavior: smooth; }
    body {
      margin: 0;
      font-family: var(--sans);
      background-color: var(--bg);
      background-image: var(--bg-mesh);
      color: var(--text);
      line-height: 1.48;
      -webkit-font-smoothing: antialiased;
    }
    .mono { font-family: var(--mono); font-variant-numeric: tabular-nums; }
    .container { max-width: 1580px; margin: 0 auto; padding: 16px 22px 64px; }

    /* Header & Sticky View Tabs */
    header.topbar {
      display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 14px;
      padding: 14px 20px; background: var(--bg-card); border: 1px solid var(--border);
      border-top: 3px solid var(--accent); border-radius: 14px; box-shadow: var(--shadow); margin-bottom: 10px;
    }
    .brand { display: flex; align-items: center; gap: 13px; }
    .brand-logo { border-radius: 10px; border: 1px solid var(--border-strong); object-fit: cover; background: var(--bg-subtle); }
    .brand-fallback { width: 44px; height: 44px; border-radius: 10px; background: var(--accent); color: #fff; font-weight: 800; display: grid; place-items: center; }
    .brand h1 { margin: 0; font-size: 1.22rem; letter-spacing: -0.015em; }
    .brand-sub { font-size: 0.80rem; color: var(--text-muted); margin-top: 2px; }
    .top-actions { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
    .pill-badge {
      display: inline-flex; align-items: center; gap: 6px; padding: 4px 10px;
      border-radius: 999px; font-size: 0.75rem; font-weight: 600;
      background: var(--badge-bg); color: var(--text); border: 1px solid var(--border);
    }
    .pill-badge.accent { background: var(--accent-soft); border-color: var(--accent); color: var(--accent); }
    .pill-badge.green { background: var(--green-soft); border-color: var(--green); color: var(--green-text); }
    .btn {
      cursor: pointer; padding: 7px 12px; border-radius: 8px; border: 1px solid var(--border-strong);
      background: var(--bg-subtle); color: var(--text); font-weight: 600; font-size: 0.81rem;
      display: inline-flex; align-items: center; gap: 6px; text-decoration: none;
      transition: border-color .15s, background-color .15s, transform .1s;
    }
    .btn:hover { border-color: var(--accent); background: var(--bg-elev); }
    .btn:active { transform: translateY(1px); }
    .btn-primary { background: var(--green); border-color: var(--green); color: #041d15; font-weight: 700; }
    html[data-theme="light"] .btn-primary { color: #ffffff; }
    .btn-primary:hover { filter: brightness(1.08); background: var(--green); }
    .btn-accent { background: var(--accent-soft); border-color: var(--accent); color: var(--accent); }
    .btn-sm { padding: 4px 9px; font-size: 0.75rem; border-radius: 6px; }

    .sticky-dock {
      position: sticky; top: 8px; z-index: 55;
      display: flex; flex-direction: column; gap: 6px; margin-bottom: 12px;
    }
    nav.tab-bar {
      display: flex; flex-wrap: wrap; align-items: center; gap: 5px;
      padding: 6px 8px;
      background: var(--bg-card); border: 1px solid var(--border-strong); border-radius: 12px;
      box-shadow: var(--shadow);
    }
    .tab-btn {
      cursor: pointer; border: 1px solid transparent; background: transparent; color: var(--text-muted);
      font-family: var(--sans); font-size: 0.80rem; font-weight: 600;
      padding: 6px 11px; border-radius: 8px; display: inline-flex; align-items: center; gap: 5px;
      transition: background-color .14s, color .14s, border-color .14s;
    }
    .tab-btn:hover { background: var(--bg-subtle); color: var(--text); }
    .tab-btn.active {
      background: var(--accent-soft); border-color: var(--accent); color: var(--accent); font-weight: 700;
    }
    .tab-btn-all { margin-left: auto; border-color: var(--border); background: var(--bg-elev); }
    .tab-btn-all.active { background: var(--green-soft); border-color: var(--green); color: var(--green-text); }

    /* Tab Panel Visibility */
    body:not([data-active-tab="all"]) .tab-panel { display: none; }
    body[data-active-tab="overview"] .tab-panel[data-tab-panel="overview"],
    body[data-active-tab="profiles"] .tab-panel[data-tab-panel="profiles"],
    body[data-active-tab="ruler"] .tab-panel[data-tab-panel="ruler"],
    body[data-active-tab="reasoning"] .tab-panel[data-tab-panel="reasoning"],
    body[data-active-tab="pillars"] .tab-panel[data-tab-panel="pillars"],
    body[data-active-tab="oneshot"] .tab-panel[data-tab-panel="oneshot"],
    body[data-active-tab="paired"] .tab-panel[data-tab-panel="paired"] { display: block; }
    body:not([data-active-tab="overview"]):not([data-active-tab="all"]) #exec-kpi-grid { display: none; }

    /* Executive KPI Strip */
    .kpi-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(250px, 1fr)); gap: 11px; margin-bottom: 12px; }
    .kpi-card {
      background: var(--bg-card); border: 1px solid var(--border); border-radius: 12px;
      padding: 13px 15px; box-shadow: var(--shadow); position: relative; overflow: hidden; cursor: zoom-in;
      transition: border-color .16s, box-shadow .16s;
    }
    .kpi-card:hover { border-color: var(--accent); box-shadow: 0 0 0 1px var(--accent-soft); }
    .kpi-card::before { content: ""; position: absolute; left: 0; top: 0; right: 0; height: 3px; background: var(--kpi-color, var(--accent)); }
    .kpi-label { font-size: 0.70rem; text-transform: uppercase; letter-spacing: 0.04em; color: var(--text-muted); font-weight: 700; display: flex; justify-content: space-between; align-items: center; gap: 6px; }
    .kpi-label .chart-title-left { flex-wrap: nowrap; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
    .kpi-label .badge { flex-shrink: 0; white-space: nowrap; }
    .kpi-value { font-size: 1.50rem; font-weight: 800; margin: 4px 0 2px; letter-spacing: -0.02em; }
    .kpi-sub { font-size: 0.78rem; color: var(--text-muted); }

    /* Controls & Facets */
    .controls {
      display: grid; grid-template-columns: repeat(auto-fit, minmax(185px, 1fr)); gap: 10px;
      padding: 12px 14px; background: var(--bg-card); border: 1px solid var(--border);
      border-radius: 12px; margin-bottom: 9px; box-shadow: var(--shadow);
    }
    .control-field { display: flex; flex-direction: column; gap: 4px; }
    .control-field label { font-size: 0.70rem; font-weight: 700; text-transform: uppercase; letter-spacing: 0.05em; color: var(--text-muted); }
    select, input[type="search"], textarea {
      width: 100%; padding: 7px 9px; border-radius: 8px; border: 1px solid var(--border-strong);
      background: var(--bg-elev); color: var(--text); font-size: 0.83rem; font-family: var(--sans);
    }
    select:focus, input:focus, textarea:focus { outline: 2px solid var(--accent); outline-offset: 1px; }
    .reason-filter-bar { display: flex; flex-wrap: wrap; align-items: center; gap: 7px; margin-bottom: 9px; }
    .facet-group { display: inline-flex; flex-wrap: wrap; align-items: center; gap: 5px; padding-right: 10px; margin-right: 4px; border-right: 1px solid var(--border); }
    .facet-group:last-child { border-right: none; padding-right: 0; margin-right: 0; }
    .facet-lbl { font-size: 0.70rem; font-weight: 800; text-transform: uppercase; letter-spacing: 0.04em; color: var(--text-dim); margin-right: 2px; }
    .reason-pill {
      cursor: pointer; padding: 4px 10px; border-radius: 999px; border: 1px solid var(--border);
      background: var(--bg-card); color: var(--text-muted); font-size: 0.76rem; font-weight: 600;
      transition: border-color .15s, background-color .15s, color .15s;
    }
    .reason-pill:hover { border-color: var(--accent); color: var(--text); }
    .reason-pill.active { background: var(--accent); color: #051624; border-color: var(--accent); font-weight: 700; }
    .reason-pill.active-green { background: var(--green); color: #041d15; border-color: var(--green); font-weight: 700; }
    html[data-theme="light"] .reason-pill.active, html[data-theme="light"] .reason-pill.active-green { color: #ffffff; }

    /* Global Model Visibility Bar */
    .model-vis-bar {
      display: flex; flex-direction: column; gap: 7px;
      padding: 9px 13px; margin-bottom: 12px; border-radius: 11px;
      background: var(--bg-card); border: 1px solid var(--border); box-shadow: var(--shadow);
    }
    .model-vis-head {
      display: flex; flex-wrap: wrap; align-items: center; gap: 7px; font-size: 0.76rem; color: var(--text-muted);
    }
    .model-vis-head strong { color: var(--text); }
    .model-vis-actions { display: inline-flex; flex-wrap: wrap; align-items: center; gap: 5px; }
    .model-vis-hint { margin-left: auto; font-size: 0.71rem; color: var(--text-dim); }
    .model-vis-chips { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; }
    .vis-chip {
      cursor: pointer; display: inline-flex; align-items: center; gap: 6px;
      padding: 4px 10px; border-radius: 999px; font-size: 0.75rem; font-weight: 600; font-family: var(--sans);
      border: 1px solid var(--border-strong); background: var(--bg-elev); color: var(--text);
      transition: opacity .14s, border-color .14s, background-color .14s, transform .08s;
      user-select: none;
    }
    .vis-chip:hover { border-color: var(--accent); background: var(--bg-subtle); }
    .vis-chip:active { transform: translateY(1px); }
    .vis-chip-dot {
      width: 9px; height: 9px; border-radius: 50%; flex-shrink: 0;
      border: 2px solid transparent; box-sizing: border-box;
    }
    .vis-chip.is-hidden {
      opacity: 0.48; background: transparent; border-style: dashed; color: var(--text-dim);
      text-decoration: line-through;
    }
    .vis-chip.is-hidden .vis-chip-dot { background: transparent !important; }

    /* Sticky Pinned Focus Bar */
    #pin-focus-bar {
      display: none; flex-wrap: wrap; align-items: center; gap: 7px;
      padding: 7px 12px; border-radius: 10px;
      background: var(--bg-card); border: 1px solid var(--accent);
      box-shadow: 0 8px 24px rgba(0, 0, 0, 0.36); font-size: 0.77rem;
    }
    html[data-theme="light"] #pin-focus-bar { box-shadow: 0 6px 18px rgba(15, 23, 42, 0.14); }
    #pin-focus-bar.active { display: flex; }
    .pin-chip {
      display: inline-flex; align-items: center; gap: 5px; padding: 3px 9px; border-radius: 999px;
      background: var(--bg-card); border: 1px solid var(--accent); color: var(--text); font-size: 0.74rem; font-weight: 600;
    }
    .pin-chip button {
      border: none; background: transparent; color: var(--rose-text); cursor: pointer; font-weight: 800; padding: 0 2px; font-size: 0.8rem;
    }
    .pin-row-btn, .vis-row-btn {
      cursor: pointer; border: 1px solid var(--border); background: var(--bg-subtle); color: var(--text-dim);
      border-radius: 6px; padding: 2px 5px; font-size: 0.71rem; line-height: 1.2; transition: all .12s;
    }
    .pin-row-btn:hover, .vis-row-btn:hover { border-color: var(--accent); color: var(--accent); }
    .pin-row-btn.pinned { background: var(--accent); border-color: var(--accent); color: #051624; font-weight: 700; }
    html[data-theme="light"] .pin-row-btn.pinned { color: #ffffff; }
    .vis-row-btn.is-on { color: var(--text); border-color: var(--border-strong); }
    .vis-row-btn.is-off { opacity: 0.45; color: var(--rose-text); border-style: dashed; }
    tr.is-pinned td { background: var(--pinned-row-bg); }
    tr.is-chart-hidden td.col-model { opacity: 0.65; }

    /* Pagination & Cohort Toolbar */
    .pager-bar {
      display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 10px;
      padding: 9px 12px; background: var(--bg-subtle); border-top: 1px solid var(--border);
      font-size: 0.78rem; color: var(--text-muted);
    }
    .pager-controls { display: inline-flex; align-items: center; gap: 6px; flex-wrap: wrap; }
    .cohort-picker-bar {
      display: flex; flex-wrap: wrap; align-items: flex-end; gap: 10px;
      padding: 10px 12px; margin-bottom: 12px; border-radius: 10px;
      background: var(--bg-elev); border: 1px solid var(--border-strong);
    }

    /* Cards & Sections */
    section.card {
      background: var(--bg-card); border: 1px solid var(--border); border-radius: 14px;
      padding: 16px 18px; margin-bottom: 16px; box-shadow: var(--shadow); scroll-margin-top: 62px;
    }
    .sec-head { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 10px; margin-bottom: 4px; }
    section.card h2 { margin: 0; font-size: 1.08rem; letter-spacing: -0.01em; }
    .section-desc { margin: 0 0 12px; font-size: 0.80rem; color: var(--text-muted); }
    .info-chip {
      display: inline-flex; align-items: center; gap: 5px; font-size: 0.73rem; font-weight: 600;
      padding: 3px 9px; border-radius: 999px; background: var(--accent-soft); color: var(--accent);
      border: 1px solid var(--accent); cursor: pointer; font-family: var(--sans);
      transition: background-color .15s, transform .1s;
    }
    .info-chip:hover { filter: brightness(1.12); }
    .help-q {
      display: inline-flex; align-items: center; justify-content: center;
      width: 18px; height: 18px; border-radius: 50%; padding: 0; margin-left: 4px;
      border: 1px solid var(--border-strong); background: var(--bg-subtle); color: var(--accent);
      font-size: 0.70rem; font-weight: 800; font-family: var(--sans); line-height: 1;
      cursor: pointer; flex-shrink: 0; vertical-align: middle;
      transition: border-color .15s, background-color .15s, color .15s;
    }
    .help-q:hover, .help-q:focus-visible {
      background: var(--accent); color: #051624; border-color: var(--accent); outline: none;
    }
    html[data-theme="light"] .help-q:hover, html[data-theme="light"] .help-q:focus-visible { color: #ffffff; }
    .chart-title-left { display: inline-flex; align-items: center; gap: 5px; flex-wrap: wrap; }
    .control-label-row { display: flex; align-items: center; justify-content: space-between; gap: 4px; }

    /* Tables & Sticky Columns */
    .table-wrap { overflow-x: auto; border: 1px solid var(--border); border-radius: 10px; }
    table { width: 100%; border-collapse: collapse; font-size: 0.80rem; }
    th, td { padding: 7px 9px; border-bottom: 1px solid var(--border); text-align: left; white-space: nowrap; background: var(--bg-card); }
    th {
      font-size: 0.70rem; text-transform: uppercase; letter-spacing: 0.04em; color: var(--text-muted);
      background: var(--bg-subtle); position: sticky; top: 0; z-index: 2; user-select: none;
    }
    th.col-vis, td.col-vis { position: sticky; left: 0; width: 34px; min-width: 34px; max-width: 34px; text-align: center; padding: 6px 4px; z-index: 3; }
    th.col-pin, td.col-pin { position: sticky; left: 34px; width: 36px; min-width: 36px; max-width: 36px; text-align: center; padding: 6px 4px; z-index: 3; }
    th.col-rank, td.col-rank { position: sticky; left: 70px; width: 44px; min-width: 44px; max-width: 44px; z-index: 3; }
    th.col-model, td.col-model { position: sticky; left: 114px; z-index: 3; box-shadow: 4px 0 10px -4px rgba(0, 0, 0, 0.32); }
    thead th.col-vis, thead th.col-pin, thead th.col-rank, thead th.col-model { z-index: 5; background: var(--bg-subtle); }
    th.sortable { cursor: pointer; }
    th.sortable:hover { color: var(--accent); }
    th[data-tip] { text-decoration: underline dotted var(--border-strong); text-underline-offset: 3px; cursor: help; }
    th.sortable[data-tip] { cursor: pointer; }
    td.num, th.num { text-align: right; font-variant-numeric: tabular-nums; }
    tr:last-child td { border-bottom: none; }
    tr:hover td { background: var(--bg-subtle); }

    .cell-bar-wrap { display: flex; flex-direction: column; align-items: flex-end; gap: 3px; min-width: 60px; }
    .cell-bar-track { width: 100%; height: 4px; border-radius: 99px; background: var(--bg-subtle); border: 1px solid var(--border); overflow: hidden; }
    .cell-bar-fill { height: 100%; border-radius: 99px; }

    .badge {
      display: inline-block; padding: 2px 7px; border-radius: 6px; font-size: 0.72rem; font-weight: 600;
      border: 1px solid var(--border); background: var(--badge-bg); color: var(--text);
    }
    .badge-sweet { background: var(--green-soft); border-color: var(--green); color: var(--green-text); }
    .badge-pareto { background: var(--accent-soft); border-color: var(--accent); color: var(--accent); }
    .badge-sig { background: var(--accent-2-soft); border-color: var(--accent-2); color: var(--accent-2); }
    .badge-warn { background: var(--amber-soft); border-color: var(--amber); color: var(--amber-text); }
    .badge-rose { background: var(--rose-soft); border-color: var(--rose); color: var(--rose-text); }

    /* Charts, Interactive Inner-Plot Zoom/Pan & Clickable Legends */
    .chart-grid-2 { display: grid; grid-template-columns: repeat(auto-fit, minmax(460px, 1fr)); gap: 14px; }
    .chart-box {
      background: var(--bg-elev); border: 1px solid var(--border); border-radius: 11px; padding: 13px;
      overflow-x: auto; position: relative; transition: border-color .16s, box-shadow .16s;
    }
    .chart-box.expandable { cursor: zoom-in; }
    .chart-box.expandable:hover { border-color: var(--accent); box-shadow: 0 0 0 1px var(--accent-soft); }
    .chart-title { font-size: 0.87rem; font-weight: 700; margin: 0 0 3px; display: flex; justify-content: space-between; align-items: center; gap: 8px; flex-wrap: wrap; }
    .chart-actions { display: inline-flex; align-items: center; gap: 5px; flex-shrink: 0; }
    .expand-btn {
      cursor: pointer; border: 1px solid var(--border-strong); background: var(--bg-subtle); color: var(--text-muted);
      border-radius: 6px; padding: 2px 7px; font-size: 0.72rem; font-weight: 700; line-height: 1.3;
      display: inline-flex; align-items: center; gap: 4px; transition: border-color .15s, color .15s, background-color .15s;
    }
    .expand-btn:hover { border-color: var(--accent); color: var(--accent); background: var(--accent-soft); }
    .chart-sub { font-size: 0.75rem; color: var(--text-muted); margin: 0 0 8px; }
    .legend { display: flex; flex-wrap: wrap; gap: 6px 8px; margin-top: 9px; font-size: 0.75rem; color: var(--text-muted); align-items: center; }
    .legend-item { display: inline-flex; align-items: center; gap: 5px; }
    .legend-dot { width: 9px; height: 9px; border-radius: 50%; display: inline-block; flex-shrink: 0; border: 2px solid transparent; box-sizing: border-box; }
    .legend-toggle {
      cursor: pointer; display: inline-flex; align-items: center; gap: 5px;
      padding: 3px 8px; border-radius: 999px; font-family: var(--sans); font-size: 0.73rem; font-weight: 600;
      border: 1px solid var(--border); background: var(--bg-card); color: var(--text);
      transition: opacity .13s, border-color .13s, background-color .13s; user-select: none;
    }
    .legend-toggle:hover { border-color: var(--accent); background: var(--bg-subtle); }
    .legend-toggle.is-off {
      opacity: 0.46; background: transparent; border-style: dashed; color: var(--text-dim); text-decoration: line-through;
    }
    .legend-toggle.is-off .legend-dot { background: transparent !important; }
    .legend-meta { margin-left: auto; font-size: 0.71rem; color: var(--text-dim); display: inline-flex; align-items: center; gap: 8px; }

    .xy-zoom-stage {
      position: relative; border-radius: 8px;
      border: 1px solid transparent; transition: border-color .15s;
      user-select: none; -webkit-user-select: none;
    }
    .xy-zoom-bar {
      display: flex; align-items: center; justify-content: space-between; gap: 6px;
      min-height: 25px; margin-bottom: 4px; padding: 2px 4px;
      border-radius: 7px; background: var(--bg-subtle); border: 1px solid var(--border);
    }
    .xy-zoom-readout {
      font-size: 0.70rem; color: var(--text-dim); font-family: var(--mono);
      white-space: nowrap; overflow: hidden; text-overflow: ellipsis; padding-left: 4px;
    }
    .xy-zoom-stage[data-zoomed="1"] .xy-zoom-readout { color: var(--accent); font-weight: 700; }
    .xy-zoom-btns { display: inline-flex; align-items: center; gap: 4px; flex-shrink: 0; }
    .xy-svg-host { position: relative; overflow: hidden; border-radius: 6px; }
    .xy-svg-host svg { display: block; touch-action: none; user-select: none; -webkit-user-select: none; }
    .xy-zoom-stage[data-zoomed="1"] {
      border-color: var(--accent);
      background: var(--bg-card); padding: 4px;
    }
    .xy-zoom-stage[data-zoomed="1"] .xy-svg-host,
    .xy-zoom-stage[data-zoomed="1"] [style*="cursor:help"] { cursor: grab !important; }
    .xy-zoom-stage[data-zoomed="1"].dragging .xy-svg-host,
    .xy-zoom-stage[data-zoomed="1"].dragging [style*="cursor:help"] { cursor: grabbing !important; user-select: none; }
    .xy-zbtn {
      cursor: pointer; border: 1px solid var(--border-strong); background: var(--bg-card); color: var(--text);
      border-radius: 5px; min-width: 24px; height: 21px; padding: 0 6px; font-size: 0.73rem; font-weight: 700;
      display: inline-flex; align-items: center; justify-content: center; gap: 3px;
    }
    .xy-zbtn:hover { border-color: var(--accent); color: var(--accent); }
    .xy-reset-btn {
      display: none; background: var(--amber-soft); border-color: var(--amber); color: var(--amber-text);
    }
    .xy-reset-btn:hover { background: var(--amber); color: #0b0f17; border-color: var(--amber); }
    .xy-zoom-stage[data-zoomed="1"] .xy-reset-btn { display: inline-flex; }

    /* Enlarged Field Lightbox Modal */
    #pb-enlarge-modal {
      position: fixed; inset: 0; z-index: 9200; background: rgba(5, 8, 14, 0.86);
      display: none; align-items: center; justify-content: center; padding: 16px;
    }
    #pb-enlarge-modal.open { display: flex; }
    .enlarge-dialog {
      width: min(1480px, 96vw); max-height: 92vh; display: flex; flex-direction: column;
      background: var(--bg-card); border: 1px solid var(--accent); border-radius: 14px;
      box-shadow: 0 28px 70px rgba(0, 0, 0, 0.64); overflow: hidden;
    }
    .enlarge-head {
      display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 10px;
      padding: 12px 18px; background: var(--bg-subtle); border-bottom: 1px solid var(--border);
    }
    .enlarge-head h3 { margin: 0; font-size: 1.04rem; display: inline-flex; align-items: center; gap: 6px; }
    .enlarge-sub { font-size: 0.77rem; color: var(--text-muted); margin-top: 2px; }
    .enlarge-body {
      padding: 16px 20px; overflow: auto; flex: 1; min-height: 300px;
      background: var(--bg-elev);
    }
    .enlarge-body svg { max-width: none !important; width: 100% !important; height: auto !important; }
    .enlarge-body .xy-zoom-stage svg { max-height: 68vh; }
    .enlarge-body .expand-btn { display: none !important; }
    .enlarge-body > .chart-box > .chart-title { display: none !important; }
    .enlarge-body .chart-box { border: none; padding: 0; background: transparent; box-shadow: none; cursor: default !important; }

    .subtabs { display: flex; flex-wrap: wrap; gap: 6px; margin-bottom: 12px; }
    .subtab-btn {
      cursor: pointer; padding: 6px 11px; border-radius: 8px; border: 1px solid var(--border);
      background: var(--bg-elev); color: var(--text-muted); font-size: 0.78rem; font-weight: 600;
    }
    .subtab-btn.active { background: var(--accent-soft); border-color: var(--accent); color: var(--accent); }

    /* Bidi Quartet Matrix */
    .quartet-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(175px, 1fr)); gap: 8px; margin-top: 10px; }
    .quartet-card { background: var(--bg-elev); border: 1px solid var(--border); border-radius: 9px; padding: 9px 10px; font-size: 0.76rem; }
    .quartet-legs { display: grid; grid-template-columns: repeat(4, 1fr); gap: 4px; margin-top: 6px; }
    .leg-pill {
      text-align: center; padding: 3px 0; border-radius: 5px; font-weight: 700; font-size: 0.70rem; cursor: help;
      border: 1px solid var(--border);
    }
    .leg-pass { background: var(--green-soft); border-color: var(--green); color: var(--green-text); }
    .leg-fail { background: var(--rose-soft); border-color: var(--rose); color: var(--rose-text); }

    /* One-Shot Showcase Grid */
    .oneshot-toolbar { display: flex; flex-wrap: wrap; gap: 12px; align-items: flex-end; margin-bottom: 14px; }
    .oneshot-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(430px, 1fr)); gap: 14px; }
    .os-card {
      background: var(--bg-elev); border: 1px solid var(--border); border-radius: 12px; overflow: hidden;
      display: flex; flex-direction: column;
    }
    .os-preview {
      position: relative; aspect-ratio: 16 / 9; background: #070a10; border-bottom: 1px solid var(--border);
      overflow: hidden; display: grid; place-items: center; cursor: zoom-in;
    }
    .os-preview img { width: 100%; height: 100%; object-fit: cover; display: block; }
    .os-preview-fallback {
      padding: 18px; text-align: center; color: #cbd5e1; font-size: 0.82rem;
      display: flex; flex-direction: column; align-items: center; gap: 6px;
    }
    .os-type-chip {
      position: absolute; top: 9px; left: 9px; background: rgba(9, 12, 18, 0.84); color: #f8fafc;
      border: 1px solid rgba(148, 163, 184, 0.35); padding: 2px 8px; border-radius: 6px; font-size: 0.71rem; font-weight: 700;
    }
    .os-score-chip {
      position: absolute; top: 9px; right: 9px; background: rgba(9, 12, 18, 0.88); color: #f8fafc;
      border: 1px solid rgba(56, 189, 248, 0.6); padding: 3px 9px; border-radius: 6px; font-size: 0.74rem; font-weight: 700;
    }
    .os-body { padding: 13px 14px; display: flex; flex-direction: column; gap: 10px; flex: 1; }
    .os-title { font-size: 0.94rem; font-weight: 700; margin: 0; }
    .os-desc { font-size: 0.78rem; color: var(--text-muted); margin: 0; }
    .os-checks { display: flex; flex-direction: column; gap: 5px; }
    .os-check-row { display: grid; grid-template-columns: 1fr auto; gap: 8px; align-items: center; font-size: 0.75rem; cursor: help; }
    .os-manual-box {
      background: var(--bg-subtle); border: 1px solid var(--border-strong); border-radius: 9px; padding: 9px 11px; font-size: 0.78rem;
    }
    .os-dim-grid { display: grid; grid-template-columns: repeat(4, 1fr); gap: 6px; margin-top: 6px; text-align: center; }
    .os-dim-cell { background: var(--bg-card); border: 1px solid var(--border); border-radius: 6px; padding: 4px; font-size: 0.71rem; }
    .os-actions { display: flex; flex-wrap: wrap; gap: 7px; margin-top: auto; padding-top: 4px; }

    /* Heatmap & Paired Comparison */
    .pair-selectors { display: grid; grid-template-columns: repeat(auto-fit, minmax(250px, 1fr)); gap: 10px; margin-bottom: 12px; align-items: end; }
    .verdict-box { padding: 12px 15px; border-radius: 10px; background: var(--bg-subtle); border: 1px solid var(--border-strong); margin-bottom: 12px; font-size: 0.84rem; }
    .heatmap-group { margin-bottom: 10px; }
    .heatmap-label { font-size: 0.75rem; font-weight: 700; color: var(--text-muted); margin-bottom: 4px; }
    .heatmap-cells { display: flex; flex-wrap: wrap; gap: 4px; }
    .hm-cell {
      width: 24px; height: 22px; border-radius: 4px; display: grid; place-items: center; font-size: 0.65rem;
      font-weight: 700; border: 1px solid rgba(255,255,255,0.12); cursor: help;
    }

    /* Floating Tooltip */
    #pb-tooltip {
      position: fixed; z-index: 9999; pointer-events: none; max-width: 420px; min-width: 240px;
      background: var(--bg-card); color: var(--text); border: 1px solid var(--accent);
      border-radius: 11px; padding: 11px 13px; box-shadow: 0 18px 42px rgba(0, 0, 0, 0.52);
      font-size: 0.78rem; line-height: 1.44; opacity: 0; transform: translateY(4px);
      transition: opacity .1s ease, transform .1s ease;
    }
    #pb-tooltip.visible { opacity: 1; transform: translateY(0); }
    .tt-head { display: flex; align-items: center; justify-content: space-between; gap: 8px; margin-bottom: 6px; font-weight: 700; font-size: 0.84rem; color: var(--text); }
    .tt-sec { margin: 5px 0; color: var(--text-muted); }
    .tt-sec strong { color: var(--text); font-weight: 700; }
    .tt-noise { margin: 6px 0 4px; padding: 5px 8px; border-radius: 7px; background: var(--amber-soft); border: 1px solid var(--amber); color: var(--text); font-size: 0.75rem; }
    .tt-noise strong { color: var(--amber-text); }
    .tt-formula { font-family: var(--mono); font-size: 0.70rem; color: var(--accent); background: var(--accent-soft); padding: 2px 6px; border-radius: 5px; margin-top: 5px; display: inline-block; }
    .tt-body { color: var(--text-muted); margin: 0; }
    .tt-good { margin-top: 6px; font-size: 0.74rem; color: var(--green-text); font-weight: 600; }
    .tt-hint { margin-top: 5px; font-size: 0.69rem; color: var(--text-dim); border-top: 1px solid var(--border); padding-top: 4px; }

    /* Pinned Layperson Help & Full Glossary Modal */
    #pb-help-modal {
      position: fixed; inset: 0; z-index: 9500; background: rgba(5, 8, 14, 0.74);
      display: none; align-items: center; justify-content: center; padding: 18px;
    }
    #pb-help-modal.open { display: flex; }
    .help-dialog {
      width: min(760px, 100%); max-height: 86vh; display: flex; flex-direction: column;
      background: var(--bg-card); border: 1px solid var(--accent); border-radius: 14px;
      box-shadow: 0 24px 60px rgba(0, 0, 0, 0.58); overflow: hidden;
    }
    .help-dialog-head {
      display: flex; align-items: center; justify-content: space-between; gap: 10px;
      padding: 13px 16px; background: var(--bg-subtle); border-bottom: 1px solid var(--border);
    }
    .help-dialog-head h3 { margin: 0; font-size: 1.02rem; }
    .help-dialog-body { padding: 16px 18px; overflow-y: auto; display: flex; flex-direction: column; gap: 11px; font-size: 0.85rem; line-height: 1.54; }
    .help-block { background: var(--bg-elev); border: 1px solid var(--border); border-radius: 10px; padding: 11px 13px; }
    .help-block-title { font-size: 0.74rem; font-weight: 800; text-transform: uppercase; letter-spacing: 0.04em; color: var(--accent); margin-bottom: 4px; }
    .help-block.noise-box { background: var(--amber-soft); border-color: var(--amber); }
    .help-block.noise-box .help-block-title { color: var(--amber-text); }
    .help-block.good-box { background: var(--green-soft); border-color: var(--green); }
    .help-block.good-box .help-block-title { color: var(--green-text); }
    .glossary-search-list { display: grid; gap: 10px; margin-top: 6px; }
    .glossary-card {
      background: var(--bg-elev); border: 1px solid var(--border); border-radius: 10px; padding: 11px 13px;
      cursor: pointer; transition: border-color .15s;
    }
    .glossary-card:hover { border-color: var(--accent); }
    .verdict-plain {
      margin-top: 7px; padding: 8px 11px; border-radius: 8px;
      background: var(--bg-card); border-left: 3px solid var(--accent); font-size: 0.82rem; color: var(--text);
    }

    /* Interactive Preview Modal */
    #preview-modal {
      position: fixed; inset: 0; z-index: 9000; background: rgba(5, 8, 14, 0.86);
      display: none; flex-direction: column; padding: 14px;
    }
    #preview-modal.open { display: flex; }
    .modal-bar {
      display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 10px;
      padding: 10px 14px; background: var(--bg-card); border: 1px solid var(--border-strong);
      border-radius: 10px 10px 0 0;
    }
    .modal-frames {
      flex: 1; display: grid; grid-template-columns: 1fr; gap: 10px; min-height: 0;
      background: var(--bg-elev); border: 1px solid var(--border-strong); border-top: none;
      border-radius: 0 0 10px 10px; padding: 8px;
    }
    .modal-frames.split { grid-template-columns: 1fr 1fr; }
    .modal-frame-col { display: flex; flex-direction: column; min-height: 0; border: 1px solid var(--border); border-radius: 8px; overflow: hidden; background: #000; }
    .modal-frame-head { padding: 5px 10px; background: var(--bg-subtle); font-size: 0.76rem; font-weight: 700; border-bottom: 1px solid var(--border); display: flex; justify-content: space-between; }
    .modal-frame-col iframe { flex: 1; width: 100%; border: 0; background: #fff; }

    .empty-state {
      padding: 20px; text-align: center; color: var(--text-muted); border: 1px dashed var(--border-strong);
      border-radius: 10px; font-size: 0.84rem; background: var(--bg-elev);
    }
    footer { margin-top: 26px; text-align: center; font-size: 0.79rem; color: var(--text-muted); }
  </style>
</head>
<body data-active-tab="overview">
  <div class="container">
    <header class="topbar">
      <div class="brand">
        {{headerLogoHtml}}
        <div>
          <h1>PandaBench v{{BenchmarkDefaults.ToolVersion}} — Precision LLM Telemetry &amp; One-Shot Showcase</h1>
          <div class="brand-sub" id="report-meta">Offline Self-Contained Dashboard · Lean-4 Verifizierte Metriken · Innerer Plot-Zoom &amp; Modell-Toggles</div>
        </div>
      </div>
      <div class="top-actions">
        <label class="pill-badge" id="live-watch-pill" style="display:none;cursor:pointer;gap:6px;align-items:center"><span style="color:#22c55e">●</span><span>Live-Lauf</span><input type="checkbox" id="live-autorefresh-cb" style="margin:0" /><span>Auto-Update (10s)</span></label>
        <span class="pill-badge accent" id="oneshot-mode-badge" data-tip="oneshot_mode" style="cursor:pointer">One-Shot: Manuell bevorzugt ★</span>
        <span class="pill-badge" id="record-count-badge" data-tip="runs_count" style="cursor:pointer">0 Runs</span>
        <button type="button" class="btn btn-accent" id="open-glossary-btn">❓ Glossar</button>
        <button type="button" class="btn" id="theme-toggle">Theme: Dunkel</button>
      </div>
    </header>

    <div class="sticky-dock">
      <nav class="tab-bar" id="view-tab-bar" role="tablist" aria-label="Dashboard-Ansichten">
        <button type="button" class="tab-btn active" role="tab" aria-selected="true" data-tab="overview">📊 Übersicht &amp; Rangliste</button>
        <button type="button" class="tab-btn" role="tab" aria-selected="false" data-tab="profiles">🕸 Fähigkeiten</button>
        <button type="button" class="tab-btn" role="tab" aria-selected="false" data-tab="ruler">📏 RULER 32k–1M</button>
        <button type="button" class="tab-btn" role="tab" aria-selected="false" data-tab="reasoning">⚡ Speed &amp; Reasoning</button>
        <button type="button" class="tab-btn" role="tab" aria-selected="false" data-tab="pillars">🔬 Säulen-Details</button>
        <button type="button" class="tab-btn" role="tab" aria-selected="false" data-tab="oneshot">🎨 Showcase &amp; Bewertung (OS + AG)</button>
        <button type="button" class="tab-btn" role="tab" aria-selected="false" data-tab="paired">⚖️ Paarvergleich</button>
        <button type="button" class="tab-btn tab-btn-all" role="tab" aria-selected="false" data-tab="all">📑 Alle Ansichten</button>
      </nav>
      <div id="pin-focus-bar" aria-live="polite"></div>
    </div>

    <div class="controls">
      <div class="control-field">
        <div class="control-label-row"><label for="group-by">Gruppierung</label><button type="button" class="help-q" data-tip="ctrl_groupby" aria-label="Hilfe zu Gruppierung">?</button></div>
        <select id="group-by">
          <option value="Auto">Auto (+ Reasoning bei Multi-Level)</option>
          <option value="ModelQuant">Modell + Quant</option>
          <option value="ModelQuantReasoning">Modell + Quant + Reasoning</option>
          <option value="ModelQuantKvCache">Modell + Quant + KV-Cache</option>
          <option value="ModelQuantBackend">Modell + Quant + Backend</option>
          <option value="FullConfiguration">Vollkonfiguration</option>
        </select>
      </div>
      <div class="control-field">
        <div class="control-label-row"><label for="scope-select">Scope (Lauf-Auswahl)</label><button type="button" class="help-q" data-tip="ctrl_scope" aria-label="Hilfe zu Scope">?</button></div>
        <select id="scope-select">
          <option value="OfficialComparableOnly">Official Comparable Only (98 Tasks)</option>
          <option value="CompleteRuns">Complete Runs (inkl. Quick 44)</option>
          <option value="AllRuns">All Runs (inkl. abgebrochene)</option>
        </select>
      </div>
      <div class="control-field">
        <div class="control-label-row"><label for="agg-select">Aggregation (Mehrfachläufe)</label><button type="button" class="help-q" data-tip="ctrl_agg" aria-label="Hilfe zu Aggregation">?</button></div>
        <select id="agg-select">
          <option value="Mean">Mean (Durchschnitt)</option>
          <option value="Median">Median (Mitte)</option>
          <option value="BestRun">Best Run (Bester Lauf)</option>
          <option value="LatestRun">Latest Run (Neuester Lauf)</option>
        </select>
      </div>
      <div class="control-field">
        <div class="control-label-row"><label for="oneshot-mode">Bewertungsmodus (OS &amp; AG ★)</label><button type="button" class="help-q" data-tip="oneshot_mode" aria-label="Hilfe zu Bewertungsmodus">?</button></div>
        <select id="oneshot-mode">
          <option value="human_preferred">Manuell bevorzugt ★ (wenn bewertet)</option>
          <option value="hybrid">50:50 Hybrid (Auto + Manuell)</option>
          <option value="auto">Rein Automatisch (Technik-Gate)</option>
        </select>
      </div>
      <div class="control-field">
        <div class="control-label-row"><label for="search-input">Filter / Suche</label><button type="button" class="help-q" data-tip="ctrl_search" aria-label="Hilfe zur Suche">?</button></div>
        <input type="search" id="search-input" placeholder="Modell, Quant, Backend, KV..." />
      </div>
    </div>

    <div class="reason-filter-bar" id="reason-pills"></div>
    <div class="model-vis-bar" id="model-visibility-bar" style="display:none"></div>

    <div class="kpi-grid" id="exec-kpi-grid"></div>

    <section class="card tab-panel" id="sec-leaderboard" data-tab-panel="overview">
      <div class="sec-head">
        <h2>Interaktive Rangliste</h2>
        <div class="chart-actions">
          <button type="button" class="expand-btn" id="enlarge-leaderboard-btn" title="Rangliste vergrößern">⤢ Großansicht</button>
          <button type="button" class="info-chip" data-tip="noise_guide">? Echtes Signal vs. Rauschen</button>
        </div>
      </div>
      <p class="section-desc">Klick auf Spaltenköpfe sortiert · Mit 👁 einzelne Modelle aus Grafiken aus-/einblenden · Mit 📌 auf Auswahl fokussieren.</p>
      <div class="table-wrap" id="leaderboard-container"></div>
    </section>

    <section class="card tab-panel" id="sec-profiles" data-tab-panel="profiles">
      <div class="sec-head">
        <h2>Fähigkeits-Profile: 6-Säulen-Radar &amp; Harmonic-Strafanalyse</h2>
        <button type="button" class="info-chip" data-tip="chart_radar">? Radar &amp; Harmonic-Gap</button>
      </div>
      <p class="section-desc">Klick auf Modell-Chips unter den Grafiken schaltet einzelne Modelle direkt aus oder ein (Doppelklick = Solo).</p>
      <div class="chart-grid-2">
        <div class="chart-box" id="radar-container"></div>
        <div class="chart-box" id="pillar-bars-container"></div>
      </div>
    </section>

    <section class="card tab-panel" id="sec-ruler" data-tab-panel="ruler">
      <div class="sec-head">
        <h2>RULER Langkontext-Kurven (32k → 64k → 128k → 256k → 420k → 512k → 768k → 1M)</h2>
        <button type="button" class="info-chip" data-tip="chart_ruler_main">? RULER Kurven &amp; 80%-Zone</button>
      </div>
      <p class="section-desc">Mausrad zoomt ins innere Plot-Raster (Achsen &amp; Skalenwerte passen sich live an) · Legenden-Klick blendet Modelle ein/aus.</p>
      <div class="subtabs" id="ruler-view-tabs">
        <button type="button" class="subtab-btn active" data-rview="all">Alle 4 Ansichten</button>
        <button type="button" class="subtab-btn" data-rview="retention">A: Retention-Hauptkurve</button>
        <button type="button" class="subtab-btn" data-rview="families">B: 4-Familien-Kurven</button>
        <button type="button" class="subtab-btn" data-rview="depth">C: Tiefen-Quartile Q1–Q4</button>
        <button type="button" class="subtab-btn" data-rview="speed">D: Prefill &amp; Gen tok/s</button>
      </div>
      <div id="ruler-charts-grid"></div>
    </section>

    <section class="card tab-panel" id="sec-reasoning" data-tab-panel="reasoning">
      <div class="sec-head">
        <h2>Geschwindigkeit, Thinking-Tokens &amp; Reasoning-Skalierung (off → xhigh)</h2>
        <button type="button" class="info-chip" data-tip="pareto">? Pareto-Front &amp; Sweet-Spot</button>
      </div>
      <p class="section-desc">Oben: Speed-Effizienz-Scatter (skaliert automatisch auf eingeblendete Modelle) &amp; Thinking-Aufwand · Unten: Reasoning-Sweep &amp; ★ Sweet-Spot.</p>
      <div class="chart-grid-2" style="margin-bottom: 14px;">
        <div class="chart-box" id="speed-frontier-container"></div>
        <div class="chart-box" id="think-by-pillar-container"></div>
      </div>
      <div id="reasoning-section-container"></div>
    </section>

    <section class="card tab-panel" id="sec-pillars" data-tab-panel="pillars">
      <div class="sec-head">
        <h2>Säulen-Tiefenanalyse: Code Hybrid · BFCL Tools · BidiFlip · Agentic Harness &amp; Swarm</h2>
        <button type="button" class="info-chip" data-tip="chart_agentic_detail">? Pass@2, Tools, BidiFlip &amp; Agentic</button>
      </div>
      <p class="section-desc">Detailaufschlüsselung nach Programmiersprachen, BFCL-Kategorien (CAT-1..CAT-6), kausalen Logik-Quartetten sowie dem Pi-inspirierten Agentic Harness &amp; 4-Worker Swarm (np=4).</p>
      <div class="chart-grid-2" style="margin-bottom: 14px;">
        <div class="chart-box" id="code-detail-container"></div>
        <div class="chart-box" id="bfcl-detail-container"></div>
      </div>
      <div class="chart-box" id="bidi-section-container"></div>
      <div class="chart-box" id="agentic-section-container" style="margin-top: 14px;"></div>
    </section>

    <section class="card tab-panel" id="sec-oneshot" data-tab-panel="oneshot">
      <div class="sec-head">
        <h2>Visual Showcase &amp; Bewertung — One-Shot (OS-01..OS-06) &amp; Agentic Harness (AG-01..AG-04)</h2>
        <button type="button" class="info-chip" data-tip="oneshot">? Bewertung erklärt</button>
      </div>
      <p class="section-desc">Jedes One-Shot-Projekt sowie jede Agentic-Workbench (inkl. Live-Wasm 0/1-Bit-Runner, Lean-4-Escrow-Playground &amp; 4-Worker-Swarm-Inspektor) lässt sich live im Vollbild (oder A vs. B) testen und manuell bewerten.</p>
      <div class="oneshot-toolbar" id="oneshot-toolbar"></div>
      <div id="oneshot-showcase-container"></div>
    </section>

    <section class="card tab-panel" id="sec-paired" data-tab-panel="paired">
      <div class="sec-head">
        <h2>Lean-4 Paarvergleich (Beliebig A vs. B) &amp; 98-Task Diff-Heatmap</h2>
        <button type="button" class="info-chip" data-tip="cliffs">? Wann ist A echt besser als B?</button>
      </div>
      <p class="section-desc">Direktes Duell zweier Läufe über exakt dieselben ausgeführten Aufgaben inkl. Cliff’s δ, Holm-Korrektur und Aufgaben-Heatmap.</p>
      <div id="paired-section-container"></div>
    </section>

    <footer>
      PandaBench v{{BenchmarkDefaults.ToolVersion}} · MIT License · 100% Offline Self-Contained Scientific Benchmark Report
    </footer>
  </div>

  <div id="pb-tooltip" role="tooltip" aria-hidden="true"></div>

  <div id="pb-help-modal" role="dialog" aria-modal="true" aria-label="Begriffserklärung">
    <div class="help-dialog">
      <div class="help-dialog-head">
        <h3 id="help-modal-title">Erklärung</h3>
        <div style="display:flex;gap:8px;align-items:center;">
          <button type="button" class="btn btn-sm btn-accent" id="help-all-btn">📚 Alle Begriffe &amp; Grafen</button>
          <button type="button" class="btn btn-sm btn-primary" id="help-close-btn">✕ Schließen (Esc)</button>
        </div>
      </div>
      <div class="help-dialog-body" id="help-modal-body"></div>
    </div>
  </div>

  <div id="pb-enlarge-modal" role="dialog" aria-modal="true" aria-label="Vergrößerte Ansicht">
    <div class="enlarge-dialog">
      <div class="enlarge-head">
        <div>
          <h3 id="enlarge-modal-title">Vergrößerte Ansicht</h3>
          <div class="enlarge-sub" id="enlarge-modal-sub">Mausrad zum Zoomen · Achsen bleiben sichtbar &amp; Skalenwerte passen sich live an</div>
        </div>
        <div style="display:flex;gap:8px;align-items:center;">
          <button type="button" class="btn btn-sm btn-accent" id="enlarge-help-btn" style="display:none">? Erklärung</button>
          <button type="button" class="btn btn-sm btn-primary" id="enlarge-close-btn">✕ Schließen (Esc)</button>
        </div>
      </div>
      <div class="enlarge-body" id="enlarge-modal-body"></div>
    </div>
  </div>

  <div id="preview-modal" role="dialog" aria-modal="true" aria-label="One-Shot Live Vorschau">
    <div class="modal-bar">
      <div>
        <strong id="modal-title">One-Shot Vorschau</strong>
        <span id="modal-subtitle" style="margin-left:10px;font-size:0.8rem;color:var(--text-muted)"></span>
      </div>
      <div style="display:flex;gap:8px;flex-wrap:wrap;align-items:center;">
        <button type="button" class="btn btn-sm" id="modal-reload-btn">↻ Neu laden</button>
        <a class="btn btn-sm btn-accent" id="modal-open-tab" href="#sec-oneshot" target="_blank" rel="noopener">↗ In neuem Browser-Tab öffnen</a>
        <button type="button" class="btn btn-sm btn-primary" id="modal-close-btn">✕ Schließen (Esc)</button>
      </div>
    </div>
    <div class="modal-frames" id="modal-frames"></div>
  </div>

  <script id="pandabench-data" type="application/json">{{bundleJson}}</script>
  <script>
  (() => {
    const DATA = JSON.parse(document.getElementById('pandabench-data').textContent);
    const RULER_TIERS = [32768, 65536, 131072, 262144, 430080, 524288, 786432, 1048576];
    const RULER_LABELS = { 32768: '32k', 65536: '64k', 131072: '128k', 262144: '256k', 430080: '420k', 524288: '512k', 786432: '768k', 1048576: '1M' };
    const REASON_RANK = { off: 0, minimal: 1, low: 2, medium: 3, high: 4, xhigh: 5, default: 10 };
    const PALETTE = ['#38bdf8', '#10b981', '#a78bfa', '#f59e0b', '#f43f5e', '#f472b6', '#2dd4bf', '#fb923c', '#818cf8', '#84cc16', '#06b6d4', '#e879f9'];
    const PILLAR_META = [
      { key: 'code', id: 'code_hybrid', name: 'Code Hybrid', color: '#38bdf8' },
      { key: 'ruler', id: 'ruler_ctx', name: 'RULER 32k–1M', color: '#a78bfa' },
      { key: 'bfcl', id: 'bfcl_tools', name: 'BFCL Tools', color: '#10b981' },
      { key: 'oneshot', id: 'oneshot_repo', name: 'One-Shot Repo', color: '#f59e0b' },
      { key: 'bidi', id: 'bidi_perturb', name: 'Bidi & Perturb', color: '#f43f5e' },
      { key: 'agentic', id: 'agentic_harness', name: 'Agentic Harness', color: '#06b6d4' }
    ];

    const GLOSSARY = {
      noise_guide: {
        cat: 'Allgemein & Rauschen',
        title: 'Ab wann ist ein Unterschied echt — und was ist nur Rauschen?',
        how: 'Jeder Benchmark besteht aus endlich vielen Aufgaben (z. B. 98 im Full-Profil). Schon eine einzelne leicht anders formulierte Antwort kann den Score um rund 1–2 Prozentpunkte verschieben.',
        meaning: 'Nicht jede kleine Differenz in der Rangliste bedeutet, dass ein Modell wirklich schlauer ist. Erst wenn Vorsprung UND Statistik zusammenpassen, spürst du den Unterschied auch im Alltag.',
        noise: '0–2 pp: Meist Rauschen / Tagesform (praktisch Gleichstand). 2–5 pp: Leichter Trend — im Paarvergleich prüfen, ob Holm p ≤ 0.05 ist. 5–10 pp: Klar spürbarer Unterschied. > 10 pp: Andere Leistungsklasse.',
        good: 'Faustregel: Erst ab ≥ 5 pp (oder p_Holm ≤ 0.05) als echten Sieger werten.',
        formula: '1 Aufgabe bei 98 Full-Tasks ≈ 1,02 pp · bei 44 Quick-Tasks ≈ 2,27 pp'
      },
      harmonic: {
        cat: 'Allgemein & Rauschen',
        title: 'Harmonic Composite (Gesamt-Score)',
        how: 'Alle 6 gleich großen Disziplinen (Code, Langkontext, Tools, One-Shot, Logik/BidiFlip, Agentic Harness) werden über das harmonische Mittel kombiniert statt einfach zusammengezählt.',
        meaning: 'Anders als beim normalen Durchschnitt lässt sich ein Totalausfall nicht durch andere Stärken kaschieren. Ein Modell mit 80% überall schlägt ein Modell mit 95/95/95/95/95/20%. Wer hier oben steht, ist ein verlässlicher Allrounder ohne Achillesferse.',
        noise: 'Unterschiede unter 2 pp sind meist Messrauschen. Ab ~5 pp Unterschied merkst du im Alltag deutlich, dass das stärkere Modell weniger Schwachstellen hat.',
        good: 'Ziel: ≥ 80% ohne eingebrochene Einzelsäule.',
        formula: 'K / Σ(1 / Säuleᵢ)  über alle 6 Säulen (1:1:1:1:1:1)'
      },
      arithmetic: {
        cat: 'Allgemein & Rauschen',
        title: 'Arithmetischer Durchschnitt (Arith.)',
        how: 'Einfacher Mittelwert: Alle 6 Säulen-Scores addiert und durch 6 geteilt.',
        meaning: 'Zeigt die „rohe“ Durchschnittsleistung ohne Schwächen-Strafe. Der Abstand zwischen Arith. und Harmonic (der „Gap“) verrät sofort, wie unausgewogen das Modell ist.',
        noise: 'Gap < 2 pp: Sehr ausgeglichenes Modell. Gap 3–7 pp: Eine Disziplin hinkt spürbar hinterher. Gap > 10 pp: Deutliche Schwachstelle (im Radar-Chart als Delle sichtbar).',
        good: 'Möglichst kleiner Abstand zwischen Arith. und Harmonic.',
        formula: '(Säule₁ + Säule₂ + Säule₃ + Säule₄ + Säule₅ + Säule₆) / 6'
      },
      wilson: {
        cat: 'Allgemein & Rauschen',
        title: 'Wilson 95% Konfidenzintervall (Mess-Unsicherheit)',
        how: 'Aus „wie viele Aufgaben wurden bestanden“ von „wie vielen Aufgaben insgesamt“ wird ein statistischer Vertrauensbereich berechnet (Wilson-Score-Intervall).',
        meaning: 'Der wahre Wert des Modells liegt mit 95% Sicherheit innerhalb dieser Spanne (z. B. 72%–86%). Je mehr Aufgaben gelaufen sind (86 Full statt 40 Quick), desto enger und genauer wird der Bereich.',
        noise: 'Überschneiden sich die Wilson-Bereiche zweier Modelle stark, kann die Reihenfolge reines Messrauschen sein. Berühren sie sich kaum noch, ist der Unterschied sehr wahrscheinlich echt.',
        good: 'Schmales Band im oberen Prozentbereich (z. B. 82%–90%).',
        formula: 'Wilson95(bestanden, ausgeführt) bei z = 1,96'
      },
      rank: {
        cat: 'Allgemein & Rauschen',
        title: 'Rang (#)',
        how: 'Sortiert alle angezeigten Konfigurationen nach dem Harmonic-Gesamtscore (bei Gleichstand nach Arith. und weniger Thinking-Tokens).',
        meaning: 'Schneller Überblick über die Reihenfolge. Wichtig: Immer auf den Score-Abstand und das Wilson-Band schauen — Platz #1 mit 78,2% und Platz #2 mit 77,4% liegen praktisch gleichauf!',
        noise: 'Rangunterschiede bei < 2 pp Abstand im Harmonic-Score sind praktisch Gleichstand.',
        good: 'Platz #1 mit ≥ 5 pp Vorsprung ist ein klarer Gesamtsieger.',
        formula: 'Sortierung: Harmonic ↓, Arith. ↓, Think-Tokens ↑'
      },
      model_col: {
        cat: 'Allgemein & Rauschen',
        title: 'Modellname & Konfiguration',
        how: 'Name der getesteten KI-Modellfamilie aus deinem lokalen GGUF-Dateinamen bzw. AutoTuner-Katalog.',
        meaning: 'Hilft dir, verschiedene Modellgrößen (z. B. kleine schnelle 1B–4B-Modelle gegen große 35B-MoE-Modelle) direkt gegenüberzustellen.',
        noise: 'Vergleiche am besten unter identischen Bedingungen (gleiches Profil Full 86, gleiches Backend) oder schau im Paarvergleich auf exakt gemeinsame Aufgaben.',
        good: 'Auf Spaltenkopf klicken, um alphabetisch zu sortieren.',
        formula: 'Modellfamilie + Quantisierung'
      },
      quant: {
        cat: 'Allgemein & Rauschen',
        title: 'Quantisierung (Quant)',
        how: 'Gibt an, wie stark die Modellgewichte komprimiert wurden (z. B. BF16/F16 = unkomprimiert, Q8 = kaum Verlust, Q6_K = sehr nah am Original, Q4/IQ3 = stark komprimiert).',
        meaning: 'Kleinere Quantisierung spart viel VRAM und läuft schneller, kann aber bei schwieriger Logik, Code oder langem Kontext Präzision kosten.',
        noise: 'Zwischen Q8 und Q6_K liegen oft nur 0–2 pp (Rauschen). Unterhalb Q4 / IQ3 können Einbrüche von 5–15 pp auftreten.',
        good: 'Q6_K_XL / Q8_0 / BF16 liefern meist maximale Qualität.',
        formula: 'Bits pro Gewicht (z. B. IQ3_S ≈ 3,5 Bit, Q6_K ≈ 6,5 Bit, Q8 ≈ 8 Bit, BF16 = 16 Bit)'
      },
      backend: {
        cat: 'Allgemein & Rauschen',
        title: 'GPU-Backend (Vulkan vs. HIP / ROCm)',
        how: 'Zeigt die genutzte Rechen-Schnittstelle von llama.cpp (z. B. Vulkan oder AMD HIP/ROCm).',
        meaning: 'Beide berechnen dasselbe Modell, unterscheiden sich aber oft stark in der Geschwindigkeit (tok/s) und minimal in Rundungsdetails bei sehr langen Kontexten.',
        noise: 'Qualitätsunterschiede zwischen Vulkan und HIP sind meistens ≤ 1–2 pp (Rundungsrauschen). Unterschiede > 4 pp oder starke Tempo-Abweichungen deuten auf einen echten Backend-/Treiber-Effekt hin.',
        good: 'Bei gleicher Qualität gewinnt das schnellere & stabilere Backend.',
        formula: 'Erkannt aus AutoTuner-Runtime / llama-server Metadaten'
      },
      kv_cache: {
        cat: 'Allgemein & Rauschen',
        title: 'KV-Cache-Datentyp (KV)',
        how: 'Komprimierung des „Kurzzeitgedächtnisses“ (Key/Value-Cache), in dem die KI deinen bisherigen Gesprächs- und Dokumenttext speichert (z. B. f16, q8_0, q4_0).',
        meaning: 'q8_0 halbiert den Speicherbedarf für lange Texte bei fast null Qualitätsverlust. q4_0 spart noch mehr VRAM für Riesen-Kontexte, kann aber bei Nadel-im-Heuhaufen-Tests (RULER) Details verschwimmen lassen.',
        noise: 'f16 vs. q8_0 ist fast immer im Rauschen (< 1–2 pp). Bei q4_0 ab 128k+ Kontext auf echte RULER-Einbrüche (> 5 pp) achten.',
        good: 'q8_0 ist meist der beste Kompromiss aus VRAM und Präzision.',
        formula: 'llama-server Flags -ctk / -ctv (Key- & Value-Cache)'
      },
      reasoning_level: {
        cat: 'Allgemein & Rauschen',
        title: 'Reasoning-Effort (Denkaufwand)',
        how: 'Steuert, wie tief und ausführlich die KI vor der eigentlichen Antwort intern nachdenken darf (von off = direkt antworten über minimal/low/medium/high bis xhigh).',
        meaning: 'Mehr Nachdenken hilft oft stark bei kniffliger Logik, Code und BidiFlip — macht Antworten aber langsamer und kann bei kleinen Modellen zu Endlos-Grübeln führen.',
        noise: 'Steigt der Score zwischen zwei Stufen (z. B. medium → high) um weniger als 2 pp bei doppelter Denkzeit, ist das reines Rauschen — die sparsamere Stufe ist dann besser!',
        good: 'Nutze den ★ Sweet-Spot aus Sektion 4 statt blind „xhigh“.',
        formula: 'off · minimal · low · medium · high · xhigh · default'
      },
      context: {
        cat: 'Allgemein & Rauschen',
        title: 'Kontextfenster (Aktiv / Modell-Max)',
        how: 'Vergleicht das aktuell im Server eingestellte Kontextfenster (n_ctx) mit dem maximalen Kontext, für den das Modell trainiert wurde (n_ctx_train).',
        meaning: 'Sagt dir, wie viel Text die KI gleichzeitig im Kopf behalten kann (128k ≈ 95.000 Wörter, 512k ≈ 380.000 Wörter, 1024k ≈ ein ganzes Regal Bücher). Ist „Aktiv“ kleiner als „Max“, bremst dein Server-Setting das Modell künstlich aus.',
        noise: 'Übersprungene Langkontext-Stufen werden exakt getrennt: ◇ = Modell kann nicht mehr, △ = Server/VRAM war zu klein eingestellt.',
        good: 'Aktiv = Modell-Max (kein künstlicher Deckel).',
        formula: 'Effektive Obergrenze = min(Server n_ctx, Modell n_ctx_train)'
      },
      runs_count: {
        cat: 'Allgemein & Rauschen',
        title: 'Anzahl Läufe (Runs)',
        how: 'Zählt, wie viele gespeicherte Benchmark-Läufe in dieser Tabellenzeile bzw. im gesamten Bericht zusammengefasst sind.',
        meaning: 'Bei 1 Lauf siehst du das Einzelergebnis. Bei mehreren Wiederholungen (2+) glättet der Durchschnitt Zufallsschwankungen noch besser.',
        noise: 'Mit jedem weiteren Wiederholungslauf schrumpft das Zufallsrauschen deutlich.',
        good: 'Gleiches Profil (z. B. Full 86) sorgt für den fairsten Vergleich.',
        formula: 'Anzahl archivierter Runs in der aktiven Gruppe'
      },
      code: {
        cat: 'Die 5 Säulen',
        title: 'Säule 1: Code Hybrid (Programmieren & Reparieren)',
        how: '16 echte Programmieraufgaben (neu schreiben + fremden Code reparieren) in Python, JavaScript, C#, Rust und C++20 mit versteckten automatischen Tests. Scheitert Versuch 1, bekommt die KI die Fehlermeldung für Versuch 2.',
        meaning: 'Misst praxisnah, ob das Modell sauberen, lauffähigen Code schreibt — und ob es eigene Bugs nach einer Fehlermeldung eigenständig fixen kann.',
        noise: '1 einzelne Aufgabe macht hier etwa 6 pp aus! Deshalb erst ab ca. 8–10 pp Unterschied in dieser Einzelsäule von einem echten Vorsprung sprechen.',
        good: '≥ 80% Gesamtscore und hoher Pass@1 (sitzt sofort beim ersten Mal).',
        formula: 'Pass@1 = 100%, Pass@2 (repariert) = 80%, gewichtet nach Schwierigkeit T1–T4'
      },
      ruler: {
        cat: 'Die 5 Säulen',
        title: 'Säule 2: RULER Langkontext (32k bis 1M)',
        how: 'Testet 4 verschiedene Gedächtnis-Fähigkeiten (Fakten finden, Ketten verfolgen, Häufigkeiten zählen, Infos verknüpfen) über bis zu 7 Textlängen von 32k bis 1M Tokens.',
        meaning: 'Viele KIs werben mit „256k“ oder „1 Mio Kontext“, vergessen aber ab 64k die Hälfte. RULER zeigt schonungslos, bis zu welcher Länge die KI wirklich zuverlässig bleibt.',
        noise: 'Unterschiede von 2–3 pp sind normales Rauschen. Ein Abfall um > 10 pp ab einer bestimmten Textlänge (das „Knee“) ist dagegen ein echtes Gedächtnis-Limit.',
        good: '≥ 80% über alle genutzten Kontextstufen, kein frühes „Knee“.',
        formula: 'Logarithmisch gewichtete Fläche unter der 32k–1M Kurve (AUCC)'
      },
      aucc6: {
        cat: 'Die 5 Säulen',
        title: 'RULER AUCC & Abknickpunkt (Knee)',
        how: 'Berechnet die Fläche unter der gesamten Langkontext-Kurve (32k → 512k / 1M). Jeder Verdopplungsschritt zählt gleich viel. „Knee“ markiert die erste Textlänge, ab der die Genauigkeit um mehr als 10 pp unter den 32k-Startwert fällt.',
        meaning: 'Eine einzige Zahl für die gesamte Ausdauer im Langkontext: 100% heißt perfekte Erinnerung bis 512k/1M; 40% heißt, das Modell bricht früh ein oder kann lange Stufen gar nicht laden.',
        noise: 'Kleine Modelle mit nur 128k Kontext haben automatisch eine niedrigere AUCC (weil höhere Stufen als 0% zählen). Vergleiche sie in Sektion 3 direkt auf den gemeinsamen Stufen (32k–128k)!',
        good: 'Hohe AUCC und Knee = „keins“.',
        formula: 'Trapez-Integral über log₂(32k..1M) normiert auf 0–100%'
      },
      effctx: {
        cat: 'Die 5 Säulen',
        title: 'Effektiver Kontext (Eff. Ctx ≥ 80%)',
        how: 'Sucht die größte Kontextlänge, bis zu der das Modell auf ALLEN Stufen durchgehend mindestens 80% Genauigkeit hält.',
        meaning: 'Deine praxistaugliche „Sicherheits-Grenze“: Wenn hier 128k steht, kannst du PDFs/Codebasen bis ~128k Tokens reinwerfen und dich auf die Antworten verlassen.',
        noise: 'Kein Rauschen, sondern eine harte Stufen-Grenze (32k, 64k, 128k, 256k, 420k, 512k, 768k, 1M). Fällt ein Wert knapp auf 79% statt 81%, springt Eff. Ctx eine Stufe runter — in der RULER-Kurve siehst du sofort, ob es knapp oder ein echter Absturz war.',
        good: 'Möglichst nah am maximalen Kontext des Modells.',
        formula: 'max { L | alle gemessenen Stufen ≤ L erreichen ≥ 80% }'
      },
      bfcl: {
        cat: 'Die 5 Säulen',
        title: 'Säule 3: BFCL Tool Calling (Werkzeug-Nutzung)',
        how: '24 Tests in 6 Kategorien (CAT-1 bis CAT-6): einfache Funktionsaufrufe, mehrere Tools parallel, mehrschrittige Abläufe und Fälle, in denen Infos fehlen (Abstention).',
        meaning: 'Entscheidend für KI-Agenten, Coding-Assistenten und Automationen: Ruft die KI das richtige Werkzeug mit den exakten Parametern auf — und fragt sie ehrlich nach, wenn Daten fehlen, statt etwas zu erfinden?',
        noise: '1 Aufgabe ≈ 4,2 pp. Unterschiede unter 4–5 pp sind noch im Schwankungsbereich; ab ~8 pp Unterschied arbeitet ein Modell als Agent spürbar zuverlässiger.',
        good: '≥ 85%, möglichst viele „Native“ Tool-Calls und 100% Abstention.',
        formula: '24 Aufgaben über CAT-1..CAT-6 inkl. Sandbox-Zustandsprüfung'
      },
      oneshot: {
        cat: 'Die 6 Säulen',
        title: 'Säule 4: One-Shot Repo (6 komplette Web-Bauprojekte)',
        how: 'Die KI baut 6 vollständige Mini-Apps in einem einzigen Durchgang: Katzen-Website, Rube-Goldberg-Physik, 12-Folien-Keynote, Asteroids-Spiel, Design-offenes Standalone Browser OS und PandaLight RPG. Erst prüft das Auto-Gate (läuft es fehlerfrei?), danach kannst DU selbst testen und 0–10 Punkte vergeben.',
        meaning: 'Zeigt echte Kreativität, Geschmack und Bau-Kompetenz: Ein Programm kann technisch kompilieren (Auto-Gate 100%) und trotzdem hässlich oder unspielbar sein — genau dafür gibt es die Live-Vorschau und deine ★-Note!',
        noise: 'Bei 6 großen Projekten verändert 1 Projekt die Säule um ~16,7 pp! Deshalb immer die einzelnen Karten & Live-Previews ansehen, statt nur auf die Gesamtzahl zu schauen.',
        good: 'Technisch lauffähig UND hohe persönliche ★-Note in Optik, Funktion, Kreativität & Treue.',
        formula: 'Auto-Gate (Kompilierung + Checks) oder deine 4×0..10 ★-Bewertung'
      },
      oneshot_mode: {
        cat: 'Filter & Steuerung',
        title: 'One-Shot Bewertungsmodus (Manuell ★ vs. Auto)',
        how: 'Bestimmt, welche Punktzahl für Säule 4 in Rangliste, Radar und Gesamtscore einfließt: deine manuelle Bewertung (Manuell bevorzugt ★), eine 50:50-Mischung (Hybrid) oder nur der automatische Technik-Check.',
        meaning: 'Du entscheidest, ob der Gesamt-Score auch echte visuelle/spielerische Qualität abbildet oder rein technische Funktion.',
        noise: 'Bewertest du nur ein einzelnes Modell manuell und ein anderes nicht, vergleiche fairerweise im selben Modus (z. B. beide manuell bewertet oder beide auf „Auto“).',
        good: '„Manuell bevorzugt ★“ sobald du die Live-Ergebnisse selbst getestet hast.',
        formula: 'Schaltet live zwischen Auto-Gate, 50:50 Hybrid und Manuell ★ um'
      },
      bidi: {
        cat: 'Die 5 Säulen',
        title: 'Säule 5: BidiFlip (Echtes Verstehen vs. Auswendiglernen)',
        how: '16 Logik-Quartette (je 4 verwandte Fragen): 1. Vorwärts (FWD), 2. Rückwärts (INV), 3. Ursache geändert → Antwort muss wechseln (CF), 4. Unwichtiger Fülltext geändert → Antwort muss gleich bleiben (ISO).',
        meaning: 'Entlarvt „Papageien-KIs“, die nur Muster aus dem Training abspulen. Wenn schon FWD falsch ist, gibt es 0 Punkte für das Quartett — geratene Zufallstreffer werden so ausgeschlossen.',
        noise: '1 Quartett ≈ 6,25 pp. Ab ca. 8–10 pp Unterschied merkst du klar, welches Modell logische Zusammenhänge wirklich durchdringt.',
        good: '≥ 75% BidiFlip, True-Flip ≥ 90% und False-Flip möglichst nahe 0%.',
        formula: 'FWD-Gated: nur wenn FWD stimmt → 20% FWD + 30% INV + 30% CF + 20% ISO'
      },
      trueflip: {
        cat: 'Die 5 Säulen',
        title: 'Cond. True Flip-Rate (CF | FWD)',
        how: 'Betrachtet alle Aufgaben, bei denen die Grundfrage (FWD) richtig war, und zählt: Wie oft ändert die KI ihre Antwort korrekt, wenn eine entscheidende Bedingung umgedreht wird?',
        meaning: 'Prüft echtes Ursache-Wirkung-Denken. Ein niedriger Wert bedeutet, die KI klebt stur an auswendig gelernten Standard-Antworten, selbst wenn die Aufgabe geändert wurde.',
        noise: 'Abhängig von der Zahl richtiger FWD-Aufgaben: Bei 10–16 Aufgaben entspricht 1 Aufgabe ca. 6–10 pp.',
        good: '90–100% = echtes kausales Mitdenken.',
        formula: 'P(Gegenfaktum CF korrekt | Grundfrage FWD korrekt)'
      },
      falseflip: {
        cat: 'Die 5 Säulen',
        title: 'Cond. False-Flip Rate (!ISO | FWD)',
        how: 'Betrachtet alle richtig gelösten Grundfragen (FWD) und misst: Wie oft kippt die KI fälschlich auf eine andere Antwort um, obwohl nur bedeutungslose Namen oder Füllwörter getauscht wurden?',
        meaning: 'Misst die Nervenstärke und Robustheit. Ein hoher False-Flip-Wert (rot markiert) warnt davor, dass das Modell durch kleine Umformulierungen im Prompt leicht aus der Bahn geworfen wird.',
        noise: 'Hier ist NIEDRIGER besser! 0–10% ist sehr stabil; ab > 15% zeigt das Modell deutliche Anfälligkeit für Prompt-Rauschen.',
        good: '0% = felsenfeste Antwort-Stabilität.',
        formula: 'P(Isomorphie ISO falsch | Grundfrage FWD korrekt) — niedriger ist besser!'
      },
      bidi_fullpass: {
        cat: 'Die 5 Säulen',
        title: 'Full Pass (Komplett gelöste Quartette)',
        how: 'Anzahl der Aufgaben-Quartette, bei denen alle 4 Varianten (FWD, INV, CF UND ISO) fehlerfrei gelöst wurden.',
        meaning: 'Das strengste Qualitätsmaß für logische Konsistenz: Ein „Full Pass“ bedeutet, das Modell hat das Problem in jede Richtung komplett verstanden.',
        noise: 'Ein Unterschied von 1 Quartett ist oft Zufall; ab 3+ Quartetten Vorsprung zeigt ein Modell klar stabilere Logik.',
        good: 'Möglichst nah an 16/16 (Full) bzw. 8/8 (Quick).',
        formula: 'Anzahl Quartette mit FWD ∧ INV ∧ CF ∧ ISO = PASS'
      },
      bidi_canonfwd: {
        cat: 'Die 5 Säulen',
        title: 'Canon. Fwd (Vorwärts-Grundgenauigkeit)',
        how: 'Anteil der richtig gelösten normalen Ausgangsfragen (FWD) vor dem Test auf Umkehrung oder Störung.',
        meaning: 'Das Fundament: Wie gut löst die KI die Logik-Aufgabe im Normalzustand? Wer hier schon scheitert, bekommt auch im restlichen Quartett keine Punkte.',
        noise: '1 Aufgabe = 6,25 pp (Full) bzw. 12,5 pp (Quick).',
        good: '≥ 85% als solides Fundament.',
        formula: 'Korrekte FWD-Items / Gesamt-Quartette'
      },
      bidi_condbidi: {
        cat: 'Die 5 Säulen',
        title: 'Cond. Bidi (Umkehrschluss INV | FWD)',
        how: 'Wie oft löst die KI die umgekehrte Fragestellung (INV), wenn sie die Vorwärtsfrage (FWD) bereits richtig beantwortet hat?',
        meaning: 'Testet den „Reversal Curse“: Viele KIs wissen „A führt zu B“, können aber rückwärts („was führte zu B?“) nicht schließen.',
        noise: 'Ab ca. 10 pp Unterschied zeigt ein Modell klar besseres Rückwärts-Denken.',
        good: '≥ 85% = kaum Reversal-Curse.',
        formula: 'P(INV korrekt | FWD korrekt)'
      },
      bidi_condinv: {
        cat: 'Die 5 Säulen',
        title: 'Cond. Invariance (Stabilität ISO | FWD)',
        how: 'Das positive Gegenstück zur False-Flip-Rate (100% − False-Flip): Wie oft bleibt die Antwort bei irrelevanten Änderungen stabil richtig?',
        meaning: 'Je höher, desto weniger lässt sich die KI von Nebensächlichkeiten ablenken.',
        noise: 'Ab ~10 pp Unterschied spürbar stabileres Verhalten bei unaufgeräumten Prompts.',
        good: '90–100% = lässt sich nicht ablenken.',
        formula: 'P(ISO korrekt | FWD korrekt) = 100% − Cond. False-Flip'
      },
      bidi_grounded: {
        cat: 'Die 6 Säulen',
        title: 'Grounded Bidi (FWD & INV gleichzeitig korrekt)',
        how: 'Anteil aller Quartette, bei denen sowohl die Vorwärts- als auch die Rückwärtsfrage beide richtig gelöst wurden.',
        meaning: 'Strenger als Cond. Bidi, weil es nicht nur auf die ohnehin gelösten Aufgaben schaut, sondern auf alle Aufgaben insgesamt.',
        noise: 'Ab ~8–10 pp Unterschied ein klares Plus bei bidirektionaler Logik.',
        good: '≥ 75% über alle Domänen.',
        formula: 'Anzahl(FWD ∧ INV korrekt) / Gesamt-Quartette'
      },
      agentic: {
        cat: 'Die 6 Säulen',
        title: 'Säule 6: Agentic Harness & Parallel Swarm (AG-01..AG-04)',
        how: '4 komplexe Mehr-Runden-Aufgaben im isolierten, Pi-inspirierten Coding-Agent-Fenster (list_dir, read_file, write_file, edit_file, run_command + spawn_subagents): AG-01 C++20 3D Splatter Skateboarding (Win32/OpenGL), AG-02 Lean 4 Formal Proofs (0 sorry), AG-03 Reiner WebAssembly-Binärcode in 0/1-Bits (ohne Skripte/Assembler), AG-04 F# 10 MiniFlux Compiler & VM im 4-Worker Parallel Swarm (np=4).',
        meaning: 'Prüft, ob das Modell wie ein echter Coding-Agent seinen eigenen Output baut, ausführt, Compiler-/Bit-Fehler liest, repariert und verifiziert — statt blind Text abzuliefern.',
        noise: '4 sehr anspruchsvolle Multi-Turn-Tasks (je 20–27% Gewicht nach Tier T3/T4). Immer die einzelnen Aufgaben und Self-Verified-Status ansehen!',
        good: 'Hohe Compile- & Self-Verified-Quote plus echter Parallel-Swarm-Speedup bei AG-04.',
        formula: 'Compile-Gate (0 wenn fail) · Unverified-Cap (≤85%) · Neg-Cap (≤25%) · Tier-gewichtet (Lean-4 verifiziert)'
      },
      chart_agentic_detail: {
        cat: 'Grafiken & Kurven',
        title: 'Detail-Karte: Agentic Harness & 4-Worker Swarm (np=4)',
        how: 'Zeigt pro Modell alle 4 Agentic-Aufgaben (C++20, Lean 4, Wasm 0/1-Bits, F# Swarm), Self-Verified-Quote, benötigte Agent-Turns/Tool-Calls sowie den gemessenen Parallel-Swarm-Speedup (np=4).',
        meaning: 'Trennt Modelle, die nur statische Chat-Antworten geben, von echten autonomen Engineering-Agenten, die Werkzeuge, Compiler und Sub-Agenten orchestrieren können.',
        noise: 'Einzelne Tasks sind schwer (T3/T4) — schau direkt in die Task-Karten auf Compile-, Self-Verified- und Check-Quoten.',
        good: 'Hohe Self-Verified-Rate (≥ 75%) und ≥ 3 parallele Swarm-Worker bei AG-04.',
        formula: 'AG-01 (C++20) · AG-02 (Lean 4) · AG-03 (Wasm 0/1 Bits) · AG-04 (F# Swarm np=4)'
      },
      thinktok: {
        cat: 'Speed & Reasoning',
        title: 'Thinking Tokens / Aufgabe (Grübel-Länge)',
        how: 'Durchschnittliche Anzahl an internen „Gedanken-Tokens“ (<think>...</think>), die das Modell pro Aufgabe erzeugt, bevor es die eigentliche Antwort schreibt.',
        meaning: 'Zeigt den Denkaufwand und die Wartezeit: 500 Think-Tokens dauern wenige Sekunden, 8.000 Think-Tokens können Minuten kosten.',
        noise: 'Mehr Thinking-Tokens sind NICHT automatisch besser! Wenn 4× so viele Tokens weniger als 2 pp Zusatz-Score bringen, grübelt das Modell im Kreis.',
        good: 'So wenig wie nötig für ≥ 98% der Maximal-Qualität (★ Sweet-Spot).',
        formula: 'Σ geschätzte Reasoning-Tokens / ausgeführte Aufgaben'
      },
      think_share: {
        cat: 'Speed & Reasoning',
        title: 'Think-Anteil (Share %)',
        how: 'Welcher Prozentteil der gesamten generierten Textmenge aus internem Nachdenken bestand (Rest = sichtbare Endantwort).',
        meaning: 'Bei 85% Share verbringt die KI fast die gesamte Rechenzeit mit internem Grübeln und schreibt nur kurz die Antwort.',
        noise: 'Ein hoher Share ist bei schweren Logik-Aufgaben normal — problematisch wird er erst zusammen mit Loops oder Abbrüchen (Trunc).',
        good: 'Ausgewogen; bei einfachen Aufgaben idealerweise niedrig.',
        formula: 'Thinking-Tokens / (Thinking-Tokens + Antwort-Tokens)'
      },
      think_efficiency: {
        cat: 'Speed & Reasoning',
        title: 'Effizienz (bps pro 1k Think-Tokens)',
        how: 'Teilt den erreichten Harmonic-Score (in Basispunkten, 100 bps = 1%) durch die Tausender-Anzahl an Thinking-Tokens.',
        meaning: 'Zeigt die „Intelligenz pro Rechenzeit“: Wie viel Qualität bekommst du pro 1.000 gedachten Tokens zurück?',
        noise: 'Bei „off“ (0 Think-Tokens) naturgemäß nicht sinnvoll vergleichbar — am besten zwischen low, medium, high und xhigh vergleichen.',
        good: 'Höher = mehr Ergebnis bei kürzerer Wartezeit.',
        formula: 'Harmonic-Score (bps) / (Ø Think-Tokens / 1000)'
      },
      loops_trunc: {
        cat: 'Speed & Reasoning',
        title: 'Loops / Abbrüche (Trunc)',
        how: 'Zählt zwei typische Pannen beim Nachdenken: „Loops“ = die KI wiederholt denselben Gedanken in einer Endlosschleife; „Trunc“ = das Token-Limit wurde mitten im Nachdenken erreicht, ohne je eine Endantwort zu geben.',
        meaning: 'Ein kritisches Warnsignal für den Alltag! Wenn ein Modell bei „xhigh“ viele Loops/Truncs hat, bleibt es im Chat oft hängen oder liefert leere Antworten.',
        noise: 'Schon 1–2 Loops sind ein Hinweis; ab 3+ Loops/Truncs ist diese Reasoning-Stufe für dieses Modell im Alltag unpraktisch.',
        good: 'Ideal: 0 / 0 (keine Schleifen, keine Abbrüche).',
        formula: 'Anzahl erkannter Denk-Schleifen / Abbrüche im <think>-Block'
      },
      toks: {
        cat: 'Speed & Reasoning',
        title: 'Antwort-Tempo (Gen tok/s)',
        how: 'Durchschnittliche Schreibgeschwindigkeit in Tokens pro Sekunde (1 Token ≈ ¾ eines deutschen Wortes) beim Generieren der Antwort.',
        meaning: 'Bestimmt direkt das Nutzungsgefühl: 10 tok/s ≈ gemütliches Lesetempo, 30–60 tok/s = sehr flüssig, 100+ tok/s = blitzschnell.',
        noise: 'Schwankungen unter ±5% sind normale GPU-/Hintergrund-Toleranz. Ab ~15% Unterschied spürst du das höhere Tempo deutlich (z. B. Vulkan vs. HIP).',
        good: 'Höher = flüssigeres Arbeiten & schnellere Denkphasen.',
        formula: 'Mittelwert Dekodier-Durchsatz (Tokens/Sekunde) über ausgeführte Aufgaben'
      },
      pareto: {
        cat: 'Speed & Reasoning',
        title: 'Pareto-Optimal & ★ Sweet-Spot',
        how: 'Vergleicht alle Reasoning-Stufen desselben Modells nach Tempo/Tokens (weniger = besser) und Qualität (höher = besser). Alle nicht-dominierten Stufen bilden die „Pareto-Front“. Der ★ Sweet-Spot ist die sparsamste Stufe innerhalb von 2 pp unter dem absoluten Maximum.',
        meaning: 'Dein Alltags-Kaufberater für die richtige Einstellung: Der ★ Sweet-Spot holt praktisch die volle Intelligenz heraus, spart aber oft 50–80% Wartezeit gegenüber „xhigh“.',
        noise: 'Da < 2 pp Unterschied ohnehin meist im Rauschen liegen, wählt der Sweet-Spot bewusst die schnellere Stufe statt einer minimal höheren, aber trägen Einstellung.',
        good: '★ Sweet-Spot = beste Einstellung für den täglichen Einsatz.',
        formula: 'Pareto: keine Stufe ist gleichzeitig sparsamer UND genauer · Sweet-Spot: min Think bei Score ≥ Peak − 2 pp'
      },
      delta_pp: {
        cat: 'Statistik & Paarvergleich',
        title: 'Differenz in Prozentpunkten (Δ / pp)',
        how: 'Einfache Differenz: Wert A minus Wert B in Prozentpunkten (z. B. 82% − 76% = +6,0 pp). Positiv (+) heißt A ist vorne, negativ (−) heißt B ist vorne.',
        meaning: 'Direkt ablesbarer Abstand zwischen zwei Modellen oder Einstellungen.',
        noise: '±0–2 pp: Meist Rauschen. ±2–5 pp: Leichter Trend (Signifikanz prüfen!). Ab ±5 pp: Praktisch relevanter Unterschied. Ab ±10 pp: Klar andere Klasse.',
        good: 'Immer zusammen mit Holm p und Cliff’s δ betrachten!',
        formula: 'Diff (pp) = Score_A (%) − Score_B (%)'
      },
      cliffs: {
        cat: 'Statistik & Paarvergleich',
        title: "Cliff's Delta (δ) & Holm-Bonferroni p-Wert",
        how: 'Zwei strenge Statistik-Checks für das Duell A vs. B über exakt dieselben Aufgaben: „Holm p“ prüft, wie wahrscheinlich der Vorsprung reiner Zufall wäre; „Cliff’s δ“ misst, wie groß der Unterschied in der Praxis ausfällt.',
        meaning: 'Die ultimative Rausch-Bremse! Selbst wenn A um 4 pp vorne liegt, schützt dich dieser Test vor Fehlurteilen bei wenigen Aufgaben.',
        noise: 'Holm p > 0.05 = Unterschied könnte Zufall/Rauschen sein! Erst bei Holm p ≤ 0.05 (★) gilt der Unterschied als statistisch gesichert. Effektgröße |δ|: < 0.147 winzig/Rauschen, 0.147–0.33 klein, 0.33–0.474 mittel, ≥ 0.474 groß.',
        good: 'Sicherer Sieger = p_Holm ≤ 0.05 UND |δ| ≥ 0.33.',
        formula: 'δ ∈ [-1, +1] nicht-parametrisch · Exact Sign Test mit Holm-Bonferroni-Korrektur (Lean-4 verifiziert)'
      },
      sign_p: {
        cat: 'Statistik & Paarvergleich',
        title: 'Sign p (Exakter Vorzeichentest)',
        how: 'Zählt nur die Aufgaben mit unterschiedlichem Ergebnis (Siege A vs. Siege B) und berechnet exakt, wie wahrscheinlich diese Verteilung beim Münzwurf (Zufall) wäre.',
        meaning: 'Ein kleines p (z. B. 0.01 = 1% Zufallschance) spricht stark gegen Zufall. Ein großes p (z. B. 0.60) heißt: genauso gut hätte man eine Münze werfen können.',
        noise: 'p > 0.05 = nicht signifikant (Rauschen möglich). Für die 5 Einzelsäulen zusätzlich „Holm p“ beachten, da bei 5 Vergleichen gleichzeitig strenger korrigiert wird.',
        good: 'p ≤ 0.05 = wahrscheinlich kein Zufall.',
        formula: 'Zweiseitiger exakter Binomialtest auf (Wins_A, Wins_B)'
      },
      holm_p: {
        cat: 'Statistik & Paarvergleich',
        title: 'Holm p (Korrigierter Signifikanzwert)',
        how: 'Passt den Sign-p-Wert nach der Holm-Bonferroni-Methode an, weil gleichzeitig 5 Säulen verglichen werden (verhindert „Zufallstreffer durch Mehrfachtesten“).',
        meaning: 'Noch verlässlicher als der einfache p-Wert: Wenn hier ≤ 0.05 (★) steht, ist der Vorsprung in dieser Säule wirklich belastbar.',
        noise: 'Holm p > 0.05 = trotz optischem Balkenunterschied noch nicht statistisch bewiesen (Rauschen möglich). Holm p ≤ 0.05 (★) = statistisch belastbarer Unterschied.',
        good: '≤ 0.05 (mit ★ markiert) = echter Unterschied.',
        formula: 'Holm-Bonferroni Step-Down Adjustierung über alle 5 Säulen'
      },
      shared_items: {
        cat: 'Statistik & Paarvergleich',
        title: 'Shared (Skip) — Gemeinsame Aufgaben',
        how: 'Zählt, wie viele identische Aufgaben von BEIDEN Läufen A und B tatsächlich ausgeführt wurden. Aufgaben, die wegen Kontextlimit übersprungen wurden, stehen in Klammern („skip“) und verzerren den Direktvergleich nicht.',
        meaning: 'Garantiert Fairness: Im Paarvergleich werden wirklich nur Äpfel mit Äpfeln verglichen.',
        noise: 'Je höher „Shared“, desto vertrauenswürdiger die Statistik (86 Tasks sind viel aussagekräftiger als 20 Tasks).',
        good: 'Möglichst viele gemeinsame Aufgaben und 0 Skips.',
        formula: 'Identische Item-IDs mit executed(A) ∧ executed(B)'
      },
      wlt: {
        cat: 'Statistik & Paarvergleich',
        title: 'W / L / T (Siege A / Siege B / Gleichstand)',
        how: 'Direkte Bilanz Aufgabe für Aufgabe: W = Aufgaben wo A besser abschnitt, L = wo B besser war, T = exakt gleiches Ergebnis.',
        meaning: 'Oft aufschlussreicher als der bloße Mittelwert: „18 / 2 / 66“ ist ein dominanter Sieg; „10 / 9 / 67“ zeigt ein Kopf-an-Kopf-Rennen, bei dem mal A und mal B die Nase vorn hat.',
        noise: 'Sind Siege A und Siege B fast ausgeglichen (z. B. 6 vs. 5), liegt sehr wahrscheinlich Rauschen vor.',
        good: 'Klare Einseitigkeit (z. B. 12 / 1) bestätigt einen echten Vorteil.',
        formula: 'Wins_A / Wins_B / Ties über alle gemeinsamen Aufgaben'
      },
      ctrl_groupby: {
        cat: 'Filter & Steuerung',
        title: 'Gruppierung der Tabellenzeilen',
        how: 'Legt fest, welche Läufe zu einer Zeile zusammengefasst werden (z. B. getrennt nach Reasoning-Stufe, nach Backend Vulkan vs. HIP, nach KV-Cache oder als komplette Einzelkonfiguration).',
        meaning: 'Wähle „Modell + Quant + Backend“, um Vulkan vs. HIP direkt untereinander zu sehen, oder „Vollkonfiguration“, um jede Kombination separat zu vergleichen.',
        noise: 'Im Modus „Modell + Quant“ werden unterschiedliche Backends/Reasoning-Stufen gemittelt — für saubere Vergleiche besser „Auto“ oder „Vollkonfiguration“ nutzen.',
        good: '„Vollkonfiguration“ zeigt jede getestete Einstellung einzeln.',
        formula: 'Gruppierungsschlüssel der Rangliste & Diagramme'
      },
      ctrl_scope: {
        cat: 'Filter & Steuerung',
        title: 'Scope (Welche Läufe werden einbezogen?)',
        how: 'Filtert die Datenbasis: „Official Comparable Only“ zeigt nur vollständige 86-Task-Läufe, „Complete Runs“ schließt Quick-40-Läufe ein, „All Runs“ zeigt auch abgebrochene Tests.',
        meaning: 'Verhindert schiefe Vergleiche zwischen halben Testläufen und vollständigen Benchmarks.',
        noise: 'Quick-Läufe (40 Tasks) haben breitere Mess-Unsicherheit als Full-Läufe (86 Tasks). Für finale Vergleiche „Official Comparable Only“ wählen.',
        good: '„Official Comparable Only“ für fairen 1:1-Vergleich.',
        formula: 'Filter auf Vollständigkeit & Profil-Kompatibilität'
      },
      ctrl_agg: {
        cat: 'Filter & Steuerung',
        title: 'Aggregation bei Mehrfachläufen',
        how: 'Bestimmt bei mehreren Läufen derselben Gruppe, ob der Durchschnitt (Mean), der mittlere Wert (Median), der beste Lauf (Best Run) oder der neueste Lauf (Latest) angezeigt wird.',
        meaning: '„Mean“ ist am fairsten gegen Zufallsschwankungen; „Best Run“ zeigt das Potenzial; „Latest“ zeigt deinen aktuellsten Stand.',
        noise: '„Best Run“ kann Messrauschen nach oben beschönigen — für ehrliche Vergleiche „Mean“ oder „Median“ belassen.',
        good: 'Standard „Mean (Durchschnitt)“.',
        formula: 'Aggregationsfunktion über Runs innerhalb einer Gruppe'
      },
      ctrl_search: {
        cat: 'Filter & Steuerung',
        title: 'Filter / Suche',
        how: 'Filtert live nach beliebigen Stichworten im Modellnamen, Quant, Backend („vulkan“ / „hip“), KV-Cache („q8_0“) oder Reasoning-Level („high“).',
        meaning: 'Blendet irrelevante Läufe aus, damit Rangliste und Diagramme übersichtlich bleiben (z. B. einfach „hip“ oder „qwen4“ eintippen).',
        noise: 'Gilt nur für die Anzeige — es werden keine Daten gelöscht.',
        good: 'Schnellfokus auf einzelne Modelle oder Backends.',
        formula: 'Textsuche über Modell · Quant · Backend · KV · Reasoning'
      },
      chart_radar: {
        cat: 'Grafiken & Kurven',
        title: 'Grafik: 6-Säulen Stärken-/Schwächen-Radar',
        how: 'Jede der 6 Ecken steht für eine Benchmark-Säule (0% im Zentrum, 100% ganz außen). Die farbige Fläche verbindet alle 6 Werte eines Modells.',
        meaning: 'Auf einen Blick erkennst du das „Charakterprofil“ einer KI: Ein großes, rundes Sechseck ist ein echter Alleskönner. Eine tiefe Delle nach innen zeigt sofort die Schwachstelle (z. B. schwacher Langkontext oder Agentic Harness).',
        noise: 'Minimale Verschiebungen um 1–2 mm (≤ 3 pp) sind optisches Rauschen. Erst klar eingedrückte Ecken (≥ 10 pp Abstand) zeigen echte Charakterunterschiede.',
        good: 'Großes, möglichst gleichmäßig volles Sechseck.',
        formula: 'Konfigurationen auf 6 Achsen (0–100%)'
      },
      chart_pillar_bars: {
        cat: 'Grafiken & Kurven',
        title: 'Grafik: Säulenvergleich & Harmonic-Strafe (Gap)',
        how: 'Zeigt pro Modell 5 farbige Balken (je einen pro Säule) direkt untereinander. Links steht „Gap −X pp“ = wie stark das Harmonische Mittel den Schnitt wegen einer Schwäche abwertet.',
        meaning: 'Ergänzt das Radar um exakte Ablesbarkeit: Du siehst sofort, welche einzelne Farbe (Säule) das Modell nach unten zieht.',
        noise: 'Gap unter 2 pp = super ausgeglichen. Gap ab 5+ pp = deutliche Disbalance (eine Säule bremst das Modell aus).',
        good: 'Alle 5 Balken lang und Gap nahe 0 pp.',
        formula: 'Gap = Arithmetischer Ø − Harmonischer Score'
      },
      chart_ruler_main: {
        cat: 'Grafiken & Kurven',
        title: 'Grafik A: RULER Retention-Hauptkurve (32k → 1M)',
        how: 'Auf der X-Achse wächst die Textlänge (von 32k bis 1M Tokens), auf der Y-Achse steht die Genauigkeit (0–100%). Die grünliche Zone oben markiert den zuverlässigen Bereich ≥ 80%.',
        meaning: 'Eine waagerechte Kurve ganz oben heißt: Das Modell behält auch bei riesigen Texten den Durchblick. Fällt die Kurve ab, wird die KI ab dieser Länge vergesslich. Symbole: ● gemessen, ◇ Modell-Limit erreicht, △ Server-Limit erreicht.',
        noise: 'Kleine Wellen von 2–4 pp zwischen Stufen sind normal. Ein Abfall um > 10 pp (besonders unter die 80%-Linie) zeigt ein echtes Langkontext-Limit.',
        good: 'Flache Kurve oberhalb der gestrichelten 80%-Linie bis zum Maximum.',
        formula: 'Monotone Spline über alle gemessenen RULER-Stufen (Log2-X-Achse)'
      },
      chart_ruler_families: {
        cat: 'Grafiken & Kurven',
        title: 'Grafik B: RULER 4-Familien-Detailkurven',
        how: 'Spaltet die Langkontext-Kurve eines gewählten Laufs in 4 konkrete Aufgabentypen auf: MK-NIAH (versteckte Fakten finden), MV-HOP (Hinweisketten folgen), FREQ-AGG (Häufigkeiten zählen) und QA-SYNTH (mehrere Textstellen kombinieren).',
        meaning: 'Erklärt WARUM ein Modell im langen Kontext nachlässt: Manche KIs finden einzelne Fakten (MK-NIAH) perfekt, versagen aber beim Zählen (FREQ-AGG) oder Verknüpfen (QA-SYNTH).',
        noise: 'Pro Stufe & Familie gibt es nur eine Aufgabe — einzelne Sprünge von 25–50% sind dort diskrete Treffer/Fehltreffer. Achte vor allem auf den Trend über mehrere Stufen hinweg.',
        good: 'Alle 4 Linien bleiben stabil hoch statt früh auseinanderzufallen.',
        formula: '4 RULER-Aufgabenfamilien separat geplottet über 32k..1M'
      },
      chart_ruler_depth: {
        cat: 'Grafiken & Kurven',
        title: 'Grafik C: Lost-in-the-Middle Tiefenkurve (Q1–Q4)',
        how: 'Prüft, ob es einen Unterschied macht, WO die gesuchte Information im Riesentext versteckt war: Q1 = ganz am Anfang (0–25%), Q2 & Q3 = tief in der Mitte (25–75%), Q4 = ganz am Ende (75–100%).',
        meaning: 'Viele KIs merken sich Anfang und Ende gut, „überlesen“ aber die Mitte — die Kurve hängt dann wie ein U bei Q2/Q3 durch („Lost in the Middle“).',
        noise: 'Schwankungen unter 5 pp sind meist Zufall. Ein deutliches Tal bei Q2/Q3 (> 10–15 pp tiefer als Q1/Q4) zeigt ein echtes Aufmerksamkeits-Loch in langen Dokumenten.',
        good: 'Möglichst flache Linie bei 90–100% über Q1, Q2, Q3 und Q4.',
        formula: 'MK-NIAH Trefferquote aufgeschlüsselt nach Position im Prompt (Quartil 1–4)'
      },
      chart_ruler_speed: {
        cat: 'Grafiken & Kurven',
        title: 'Grafik D: Durchsatz-Kurven (Gen & Prefill tok/s)',
        how: 'Vergleicht zwei Geschwindigkeiten bei wachsender Textlänge: Durchgezogene Linie (linke Skala) = Schreibtempo der Antwort (Gen tok/s); gestrichelte Linie (rechte Skala) = Lesetempo beim Einlesen deines Prompts (Prefill tok/s).',
        meaning: 'Zeigt dir die reale Alltagswartezeit bei großen Dateien: Wenn Prefill bei 256k stark einbricht, wartest du lange bis das erste Wort kommt; bricht Gen ein, tippt die KI zäh.',
        noise: 'Kleinere ±5%-Wellen sind normal. Große Unterschiede zwischen Vulkan und HIP (z. B. 2× schnelleres Prefill) sind echte Backend-Stärken.',
        good: 'Möglichst flacher Abfall bei großen Kontexten.',
        formula: 'Linke Achse: Gen tok/s · Rechte Achse: Prompt-Prefill tok/s'
      },
      chart_speed_scatter: {
        cat: 'Grafiken & Kurven',
        title: 'Grafik: Speed vs. Qualität (Effizienz-Scatter)',
        how: 'Jeder Punkt ist eine Modell-Konfiguration: Weiter rechts = schnelleres Schreibtempo (tok/s); weiter oben = höherer Gesamt-Score (Harmonic %). Größere Blase = längeres internes Nachdenken (Think-Tokens).',
        meaning: 'Findet die besten Preis-Leistungs-Modelle für deinen Alltag: Oben rechts sitzen die Traum-Kombis (schnell UND schlau). Unten links sind langsam und schwach.',
        noise: 'Liegen zwei Blasen eng beieinander (< 2 pp Höhe, < 10% Tempo), sind sie im Alltag kaum unterscheidbar.',
        good: 'Möglichst weit oben rechts bei kompakter Blasengröße.',
        formula: 'X = Gen tok/s · Y = Harmonic % · Radius ∝ √(Think-Tokens)'
      },
      chart_think_pillar: {
        cat: 'Grafiken & Kurven',
        title: 'Grafik: Thinking-Tokens je Säule (Rechenaufwand)',
        how: 'Stapelt für jedes Modell farbig nebeneinander, wie viele Gedanken-Tokens im Durchschnitt pro Aufgabe in welcher Disziplin verbraucht wurden.',
        meaning: 'Macht sichtbar, wo deine KI am meisten „schwitzt“: Verbraucht sie z. B. extrem viele Tokens bei One-Shot oder BidiFlip, weißt du sofort, wo lange Wartezeiten herkommen.',
        noise: 'Abweichungen von ±10% sind normal. Extreme Balken (z. B. 5.000+ Tokens in einer einzelnen Säule) weisen oft auf unnötiges Overthinking hin.',
        good: 'Kompakte Balken bei gleichzeitig hohem Score.',
        formula: 'Gestapelter Mittelwert geschätzter Thinking-Tokens pro Säule'
      },
      chart_reasoning_scale: {
        cat: 'Grafiken & Kurven',
        title: 'Grafik: Reasoning-Skalierungskurve + 95% Wilson-Band',
        how: 'Verfolgt ein und dasselbe Modell von „off“ (kein Nachdenken) bis „xhigh“ (maximales Nachdenken). Die schattierte Wolke um die Linie ist das 95%-Wilson-Unsicherheitsband.',
        meaning: 'Zeigt, ob sich mehr Denkaufwand bei diesem Modell überhaupt lohnt! Steigt die Linie steil an, profitiert das Modell enorm. Bleibt sie flach oder fällt sogar ab, schadet zu langes Nachdenken eher.',
        noise: 'Solange die nächste Stufe noch klar innerhalb des schattierten Bandes der vorherigen Stufe liegt (oder < 2 pp steigt), ist der Zuwachs wahrscheinlich nur Rauschen.',
        good: 'Klarer Anstieg bis zum grünen ★ Sweet-Spot, danach flaches Plateau.',
        formula: 'Harmonic % mit 95%-Wilson-Band über off → minimal → low → medium → high → xhigh'
      },
      chart_pareto: {
        cat: 'Grafiken & Kurven',
        title: 'Grafik: Thinking-Token Pareto-Frontier',
        how: 'X-Achse = verbrauchte Denk-Tokens (links = sparsam/schnell), Y-Achse = Gesamt-Score (oben = schlau). Die gestrichelte grüne Linie verbindet alle „Pareto-optimalen“ Einstellungen.',
        meaning: 'Punkte UNTERHALB der grünen Linie sind ineffizient: Es gibt eine andere Stufe, die gleichzeitig schneller UND genauer ist. Der große grüne Punkt (★) ist deine optimale Alltags-Empfehlung.',
        noise: 'Liegen zwei Stufen auf der grünen Linie weniger als 2 pp auseinander, wählt der ★ Sweet-Spot automatisch die sparsamere links.',
        good: 'Grüner ★-Punkt weit oben links.',
        formula: 'Pareto-Front aus Min(Think-Tokens) & Max(Harmonic %)'
      },
      chart_code_detail: {
        cat: 'Grafiken & Kurven',
        title: 'Detail-Karte: Code Hybrid (Pass@1 vs. Pass@2 Self-Repair)',
        how: 'Blauer Balken = Trefferquote beim allerersten Versuch (Pass@1). Grüner Balken = Trefferquote nachdem die KI bei Fehlern den Compiler-/Test-Log sehen und einmal nachbessern durfte (Pass@2). Darunter jede Programmiersprache einzeln.',
        meaning: 'Zeigt zwei wichtige Coding-Qualitäten getrennt: Wie sauber schreibt die KI auf Anhieb — und wie gut reagiert sie auf Fehlermeldungen beim Debuggen?',
        noise: 'In einzelnen Programmiersprachen gibt es nur 2–4 Aufgaben (1 Aufgabe = 25–50% in dieser Sprache!). Deshalb bei einzelnen Sprach-Badges keine 5%-Feinheiten überbewerten.',
        good: 'Langer blauer Balken + deutlicher grüner Zuwachs bei Fehlern.',
        formula: 'Pass@1 (1. Versuch) → Pass@2 (nach automatischem Fehler-Feedback)'
      },
      chart_bfcl_detail: {
        cat: 'Grafiken & Kurven',
        title: 'Detail-Karte: BFCL Tool Calling (CAT-1 bis CAT-6)',
        how: 'Zeigt die 6 Werkzeug-Kategorien als Einzelbalken plus zwei Badges: „Nat / Fallb“ (echte native Tool-Calls vs. aus Text geparste Notlösung) und „Abst“ (korrektes Verweigern bei fehlenden Infos).',
        meaning: 'CAT-1 = einzelnes Tool · CAT-2 = mehrere Tools gleichzeitig · CAT-3 = mehrstufige Ketten · CAT-4 = ehrliche Verweigerung (Abstention) · CAT-5 = parallele komplexe Daten · CAT-6 = echte Sandbox-Zustandsänderung.',
        noise: 'Jede Kategorie hat 4 Aufgaben (1 Aufgabe = 25%). Achte vor allem auf Kategorien mit 0–50% — das sind echte strukturelle Lücken im Tool-Calling.',
        good: 'Hohe Native-Quote, Abstention 100% und alle 6 Balken grün.',
        formula: '6 BFCL-Kategorien (je 4 Tasks im Full-Profil) + Sandbox-Verifier'
      },
      chart_bidi_detail: {
        cat: 'Grafiken & Kurven',
        title: 'Detail-Karte: BidiFlip-Tabelle & Quartett-Matrix',
        how: 'Oben die Übersicht aller Logik-Raten pro Modell, darunter für den Spitzenreiter alle einzelnen Aufgaben-Quartette als 4 farbige Kästchen: FWD (Vorwärts), INV (Rückwärts), CF (Gegenfaktum), ISO (irrelevanter Fülltext).',
        meaning: 'Grün = bestanden, Rot = durchgefallen. Hover über jedes Kästchen zeigt exakt, was erwartet wurde und was die KI stattdessen geantwortet hat — ideal zum Entdecken von Denkfehlern.',
        noise: 'Einzelne rote ISO-Kästchen bei grünem FWD deuten auf Prompt-Empfindlichkeit hin; viele rote INV/CF-Kästchen zeigen Auswendiglernen statt Logik.',
        good: 'Möglichst viele komplett grüne 4er-Blöcke.',
        formula: '4 Domänen: EXEC-TRACE · SAT-CSP · SCM-DIAG · ALGO-INV'
      },
      chart_butterfly: {
        cat: 'Grafiken & Kurven',
        title: 'Grafik: Säulen-Delta Butterfly-Diagramm (A − B)',
        how: 'Die Mittellinie ist Gleichstand (0 pp). Balken nach RECHTS (grün) zeigen, um wie viele Prozentpunkte Konfiguration A besser ist; Balken nach LINKS (rot) zeigen, wo Konfiguration B vorne liegt.',
        meaning: 'Sofortiger Stärken-Schwächen-Vergleich im 1-gegen-1-Duell: Du siehst in einer Sekunde, ob A überall gewinnt oder ob A z. B. beim Code glänzt, während B beim Langkontext gewinnt.',
        noise: 'Kurze Stummel unter ±2–3 pp sind meist Rauschen! Erst längere Balken (≥ 5–10 pp) — und besonders Säulen mit Stern ★ (Holm p ≤ 0.05) — sind echte, belastbare Unterschiede.',
        good: 'Stern ★ hinter dem Säulennamen = statistisch abgesicherter Sieger.',
        formula: 'Balkenlänge = Ø Score(A) − Ø Score(B) auf exakt gemeinsamen Aufgaben'
      },
      chart_heatmap: {
        cat: 'Grafiken & Kurven',
        title: 'Grafik: Item-Level Diff-Heatmap (Jede einzelne Aufgabe)',
        how: 'Jedes kleine Quadrat ist eine einzelne gemeinsam gelaufene Aufgabe: Grün (+) = A war besser, Rot (−) = B war besser, Blau/Grau (·) = Gleichstand.',
        meaning: 'Zeigt die „Breite“ eines Vorsprungs: Ein +5 pp Vorteil aus 10 grünen Kästchen (10× konstant besser) ist viel verlässlicher als +5 pp aus einem einzigen Zufallstreffer bei einem großen One-Shot!',
        noise: 'Hover über ein Kästchen zeigt den genauen Score beider Läufe und die Thinking-Tokens für genau diese Aufgabe.',
        good: 'Viele grüne (+) bei fast keinen roten (−) = glasklarer Sieger.',
        formula: 'Farbe nach sign(Score_A − Score_B) je gemeinsamer Aufgaben-ID'
      },
      verdict_explain: {
        cat: 'Statistik & Paarvergleich',
        title: 'Lean-4 Verdict & Klartext-Fazit',
        how: 'Fasst alle 3 statistischen Prüfgrößen (mittlerer Abstand, 95%-Bootstrap-Intervall, Exact Sign Test p & Cliff’s δ) in ein formell mit Lean 4 verifiziertes Gesamturteil zusammen.',
        meaning: 'Nimmt dir das Rechnen ab: Der Satz darunter übersetzt das Ergebnis direkt in Alltagssprache — ob A wirklich besser ist, B wirklich besser ist, oder ob beide im Bereich des Messrauschens liegen.',
        noise: '„Kein signifikanter Unterschied“ heißt nicht „gar kein Unterschied“, sondern: Bei den vorhandenen Aufgaben könnte der kleine Abstand noch Zufall sein.',
        good: 'Bei engem Ergebnis helfen mehr Aufgaben (Full 86) oder ein zweiter Lauf.',
        formula: 'Signifikanzniveau α = 0,05 über exakt gepaarte Items (ohne Skips)'
      }
    };

    const BFCL_CAT_PLAIN = {
      'CAT-1': 'Einfacher Einzel-Tool-Aufruf (1 Werkzeug, klare Parameter)',
      'CAT-2': 'Mehrfach-/Parallel-Aufruf (mehrere Werkzeuge gleichzeitig)',
      'CAT-3': 'Mehrschrittige Tool-Kette (Ergebnis aus Schritt 1 in Schritt 2 nutzen)',
      'CAT-4': 'Abstention / Ehrliche Verweigerung (kein Tool aufrufen, wenn Infos fehlen)',
      'CAT-5': 'Komplexe verschachtelte Parameter & Datentypen',
      'CAT-6': 'Multi-Turn Sandbox (echte Zustandsänderung über mehrere Schritte)'
    };

    function helpBtn(key, label = '') {
      const aria = esc(label || (GLOSSARY[key] ? `Erklärung zu ${GLOSSARY[key].title}` : 'Erklärung öffnen'));
      return `<button type="button" class="help-q" data-tip="${esc(key)}" aria-label="${aria}">?</button>`;
    }
    function expandBtn(title = 'Vergrößern') {
      return `<button type="button" class="expand-btn" title="${esc(title)}" aria-label="${esc(title)}">⤢</button>`;
    }
    function makeZoomStageHtml(readout = 'Mausrad = Zoom · Ziehen = Pan') {
      return `<div class="xy-zoom-stage" data-zoomed="0"><div class="xy-zoom-bar"><span class="xy-zoom-readout">${esc(readout)}</span><span class="xy-zoom-btns"><button type="button" class="xy-zbtn xy-reset-btn" data-zact="reset" title="Zoom zurücksetzen">↺ Reset</button><button type="button" class="xy-zbtn" data-zact="out" title="Herauszoomen">−</button><button type="button" class="xy-zbtn" data-zact="in" title="Hineinzoomen">+</button></span></div><div class="xy-svg-host"></div></div>`;
    }

    const state = {
      activeTab: 'overview',
      groupBy: DATA.requestedDefaultGroupBy || 'Auto',
      scope: DATA.defaultScope || 'CompleteRuns',
      aggregate: 'Mean',
      oneShotMode: 'human_preferred',
      backendFilter: 'all',
      reasonFilter: 'all',
      bestPerModelOnly: null,
      pinnedKeys: new Set(),
      hiddenChartKeys: new Set(),
      chartExtraKeys: new Set(),
      hiddenRulerFamilies: new Set(),
      hiddenPillars: new Set(),
      showRulerGen: true,
      showRulerPrefill: true,
      showAllModelChips: false,
      lbPage: 1,
      lbPageSize: 25,
      search: '',
      sortCol: 'compHarm',
      sortAsc: false,
      rulerView: 'all',
      rulerFamilyRunId: '',
      selectedCohortKey: '',
      cohortSearch: '',
      showAllCohortsSummary: false,
      bidiShowAll: false,
      bidiQuartetRunId: '',
      osRunSearch: '',
      showcaseFilter: 'all',
      pairRunSearch: '',
      oneShotRunId: '',
      oneShotCompareId: '',
      pairRecordA: '',
      pairRecordB: ''
    };

    const ENLARGE_SPECS = new Map();
    const ZOOM_VIEW_STATE = new Map();
    let activeEnlargeKey = '';
    let activeEnlargeHelpTopic = '';
    let clipCounter = 0;
    let suppressNextEnlargeUntil = 0;
    let lastWindowScrollAt = 0;
    let latestEntries = [];
    let latestRawEntriesCount = 0;
    let latestScopedRuns = [];

    function isBestPerModelActive(rawEntries) {
      if (state.bestPerModelOnly !== null) return state.bestPerModelOnly;
      const uniqModels = new Set(rawEntries.map(e => `${e.modelFamily}__${e.quant}`.toLowerCase())).size;
      return rawEntries.length > 24 && uniqModels >= 6 && rawEntries.length > uniqModels;
    }

    function applyBestPerModel(rawEntries) {
      if (!isBestPerModelActive(rawEntries)) return rawEntries;
      const seen = new Set();
      const collapsed = [];
      for (const e of rawEntries) {
        const mk = `${e.modelFamily}__${e.quant}`.toLowerCase();
        if (seen.has(mk)) continue;
        seen.add(mk);
        collapsed.push(e);
      }
      collapsed.forEach((e, idx) => {
        e.rank = idx + 1;
        e.color = PALETTE[idx % PALETTE.length];
      });
      return collapsed;
    }

    function getChartPool(entries, maxDefault = 12) {
      if (!entries.length) return [];
      const hasPins = state.pinnedKeys.size > 0 && entries.some(e => state.pinnedKeys.has(e.groupKey));
      if (hasPins) {
        return entries.filter(e => state.pinnedKeys.has(e.groupKey)).slice(0, Math.max(maxDefault, 12));
      }
      if (entries.length <= maxDefault) return entries;
      const picked = entries.filter((e, i) => i < maxDefault || state.chartExtraKeys.has(e.groupKey));
      return picked.slice(0, Math.max(maxDefault, 16));
    }

    function getVisibleFromPool(pool) {
      return pool.filter(e => !state.hiddenChartKeys.has(e.groupKey));
    }

    function focusBadgeText(pool) {
      const vis = getVisibleFromPool(pool);
      const hasPins = state.pinnedKeys.size > 0 && pool.some(e => state.pinnedKeys.has(e.groupKey));
      if (hasPins) return `📌 ${vis.length}/${pool.length}`;
      return `${vis.length}/${pool.length} aktiv`;
    }

    const DRAFT_KEY = 'pandabench_oneshot_drafts';
    const LEGACY_DRAFT_KEY = 'pandabench_oneshot_drafts_v011';
    function loadDrafts() {
      try {
        const legacy = JSON.parse(localStorage.getItem(LEGACY_DRAFT_KEY) || '{}');
        const cur = JSON.parse(localStorage.getItem(DRAFT_KEY) || '{}');
        return { ...legacy, ...cur };
      } catch { return {}; }
    }
    function saveDraft(runKey, taskId, review) {
      const all = loadDrafts();
      if (!all[runKey]) all[runKey] = {};
      all[runKey][taskId] = review;
      try { localStorage.setItem(DRAFT_KEY, JSON.stringify(all)); } catch {}
    }

    const elGroup = document.getElementById('group-by');
    const elScope = document.getElementById('scope-select');
    const elAgg = document.getElementById('agg-select');
    const elOsMode = document.getElementById('oneshot-mode');
    const elSearch = document.getElementById('search-input');
    const elThemeBtn = document.getElementById('theme-toggle');

    elGroup.value = state.groupBy;
    elScope.value = state.scope;
    elAgg.value = state.aggregate;
    elOsMode.value = state.oneShotMode;

    const PILLAR_IDS_BY_IDX = ['code_hybrid', 'ruler_ctx', 'bfcl_tools', 'oneshot_repo', 'bidi_perturb', 'agentic_harness'];
    function getRunItems(r) {
      if (!r) return [];
      if (r.items && r.items.length) return r.items;
      if (r._hydratedItems) return r._hydratedItems;
      const packed = DATA.compactItemsByRecordId && DATA.compactItemsByRecordId[r.recordId];
      if (!packed || !packed.length) return [];
      r._hydratedItems = packed.map(t => ({
        pillarId: PILLAR_IDS_BY_IDX[t[0]] || String(t[0] || ''),
        itemId: t[1],
        scoreBps: t[2] || 0,
        skippedDueToContextLimit: Boolean(t[3]),
        estimatedThinkingTokens: t[4] || 0,
        status: t[5] || (t[2] >= 10000 ? 'Passed' : 'Evaluated'),
        requeryCount: t[6] || 0,
        requeryNote: t[7] || ''
      }));
      return r._hydratedItems;
    }

    function esc(s) {
      return String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
    }
    function fmtPct(bps) { return ((Number(bps) || 0) / 100).toFixed(2) + '%'; }
    function fmtPct1(bps) { return ((Number(bps) || 0) / 100).toFixed(1) + '%'; }
    function fmtCtx(n) {
      if (!n || n <= 0) return '—';
      return n % 1024 === 0 ? (n / 1024) + 'k' : (n >= 1000 ? (n / 1000).toFixed(1) + 'k' : String(n));
    }
    function fmtRunShortTime(r) {
      const raw = r && (r.completedAt || r.startedAt);
      if (!raw) return '';
      const d = new Date(raw);
      if (Number.isNaN(d.getTime())) return '';
      const dd = String(d.getDate()).padStart(2, '0');
      const mm = String(d.getMonth() + 1).padStart(2, '0');
      const hh = String(d.getHours()).padStart(2, '0');
      const mi = String(d.getMinutes()).padStart(2, '0');
      return `${dd}.${mm} ${hh}:${mi}`;
    }
    function normReason(v) { return String(v || 'default').trim().toLowerCase() || 'default'; }
    function shortEntryLabel(e) {
      return `#${e.rank} ${e.modelFamily} (${e.quant}) [${e.reasoning}]`;
    }

    function roundEven(num, den) {
      if (!den) return 0;
      const sign = (num < 0) !== (den < 0) ? -1 : 1;
      const a = Math.abs(Math.trunc(num)), b = Math.abs(Math.trunc(den));
      const q = Math.floor(a / b), r = a % b, twice = r * 2;
      let mag = q;
      if (twice > b || (twice === b && (q % 2 !== 0))) mag = q + 1;
      return sign * mag;
    }

    function roundEvenBig(num, den) {
      if (den === 0n) return 0n;
      const sign = (num < 0n) !== (den < 0n) ? -1n : 1n;
      const a = num < 0n ? -num : num;
      const b = den < 0n ? -den : den;
      const q = a / b, r = a % b, twice = r * 2n;
      const mag = (twice > b || (twice === b && (q % 2n !== 0n))) ? q + 1n : q;
      return sign * mag;
    }

    function harmonicCompositeBps(pillars) {
      if (!pillars.length) return 0;
      const clamped = [];
      for (const raw of pillars) {
        const c = Math.max(0, Math.min(10000, Math.round(raw || 0)));
        if (c <= 0) return 0;
        clamped.push(BigInt(c));
      }
      let prod = 1n;
      for (const c of clamped) prod *= c;
      let denomSum = 0n;
      for (const c of clamped) denomSum += prod / c;
      const res = roundEvenBig(BigInt(clamped.length) * prod, denomSum);
      return Number(res < 0n ? 0n : (res > 10000n ? 10000n : res));
    }

    function arithmeticCompositeBps(pillars) {
      if (!pillars.length) return 0;
      const sum = pillars.reduce((a, v) => a + Math.max(0, Math.min(10000, Math.round(v || 0))), 0);
      return roundEven(sum, pillars.length);
    }

    function effectiveOneShotForRun(r) {
      const auto = (r.pillarScores && r.pillarScores.oneshot_repo) ? r.pillarScores.oneshot_repo.scoreBps : (r.oneShotDiagnostics ? r.oneShotDiagnostics.pillarScoreBps : 0);
      const od = r.oneShotDiagnostics;
      if (!od) return { score: auto, mode: 'auto', reviewed: 0, total: 0 };
      const diskReviews = od.manualReviews || {};
      const allDrafts = loadDrafts()[r.recordId] || {};
      const draftReviews = Object.fromEntries(Object.entries(allDrafts).filter(([k]) => !/^ag-/i.test(k)));
      const mergedReviews = { ...diskReviews, ...draftReviews };
      const hasDrafts = Object.keys(draftReviews).length > 0;
      const taskScores = od.taskScoresBps || {};
      const taskKeys = [...new Set([...Object.keys(taskScores), ...Object.keys(mergedReviews)])];
      const total = od.totalItems || Object.keys(taskScores).length || 0;

      if (!hasDrafts) {
        const reviewed = od.manualReviewedCount || Object.keys(diskReviews).length || 0;
        if (reviewed === 0 || state.oneShotMode === 'auto') return { score: auto, mode: 'auto', reviewed, total };
        if (state.oneShotMode === 'hybrid') {
          const hyb = od.hybridPillarScoreBps || auto;
          return { score: hyb, mode: 'hybrid', reviewed, total };
        }
        const hum = od.humanPreferredPillarScoreBps || auto;
        return { score: hum, mode: 'human_preferred', reviewed, total };
      }

      const reviewed = taskKeys.filter(id => Boolean(mergedReviews[id])).length;
      if (reviewed === 0 || state.oneShotMode === 'auto') return { score: auto, mode: 'auto', reviewed, total };
      if (!taskKeys.length) return { score: auto, mode: state.oneShotMode, reviewed, total };

      let sumHum = 0, sumHyb = 0;
      for (const id of taskKeys) {
        const hasAuto = taskScores[id] !== undefined;
        const aBps = Math.max(0, Math.min(10000, Math.round(hasAuto ? taskScores[id] : 0)));
        const rev = mergedReviews[id];
        if (rev) {
          const mBps = Math.max(0, Math.min(10000, Math.round(rev.overallScoreBps || 0)));
          sumHum += mBps;
          sumHyb += hasAuto ? roundEven(aBps + mBps, 2) : mBps;
        } else {
          sumHum += aBps;
          sumHyb += aBps;
        }
      }
      const hum = roundEven(sumHum, taskKeys.length);
      const hyb = roundEven(sumHyb, taskKeys.length);
      return state.oneShotMode === 'hybrid'
        ? { score: hyb, mode: 'hybrid', reviewed, total }
        : { score: hum, mode: 'human_preferred', reviewed, total };
    }

    function effectiveAgenticForRun(r) {
      const auto = (r.pillarScores && r.pillarScores.agentic_harness) ? r.pillarScores.agentic_harness.scoreBps : (r.agenticDiagnostics ? r.agenticDiagnostics.pillarScoreBps : 0);
      const ad = r.agenticDiagnostics;
      if (!ad) return { score: auto, mode: 'auto', reviewed: 0, total: 0 };
      const diskReviews = ad.manualReviews || {};
      const allDrafts = loadDrafts()[r.recordId] || {};
      const draftReviews = Object.fromEntries(Object.entries(allDrafts).filter(([k]) => /^ag-/i.test(k)));
      const mergedReviews = { ...diskReviews, ...draftReviews };
      const hasDrafts = Object.keys(draftReviews).length > 0;
      const taskScores = ad.taskScoresBps || {};
      const taskKeys = [...new Set([...Object.keys(taskScores), ...Object.keys(mergedReviews)])];
      const total = ad.totalTasks || Object.keys(taskScores).length || 0;

      if (!hasDrafts) {
        const reviewed = ad.manualReviewedCount || Object.keys(diskReviews).length || 0;
        if (reviewed === 0 || state.oneShotMode === 'auto') return { score: auto, mode: 'auto', reviewed, total };
        if (state.oneShotMode === 'hybrid') {
          const hyb = ad.hybridPillarScoreBps || auto;
          return { score: hyb, mode: 'hybrid', reviewed, total };
        }
        const hum = ad.humanPreferredPillarScoreBps || auto;
        return { score: hum, mode: 'human_preferred', reviewed, total };
      }

      const reviewed = taskKeys.filter(id => Boolean(mergedReviews[id])).length;
      if (reviewed === 0 || state.oneShotMode === 'auto') return { score: auto, mode: 'auto', reviewed, total };
      if (!taskKeys.length) return { score: auto, mode: state.oneShotMode, reviewed, total };

      let wSum = 0, sumHum = 0, sumHyb = 0;
      for (const id of taskKeys) {
        const w = /^ag-01$/i.test(id) ? 3 : 4;
        const hasAuto = taskScores[id] !== undefined;
        const aBps = Math.max(0, Math.min(10000, Math.round(hasAuto ? taskScores[id] : 0)));
        const rev = mergedReviews[id];
        wSum += w;
        if (rev) {
          const mBps = Math.max(0, Math.min(10000, Math.round(rev.overallScoreBps || 0)));
          sumHum += w * mBps;
          sumHyb += w * (hasAuto ? roundEven(aBps + mBps, 2) : mBps);
        } else {
          sumHum += w * aBps;
          sumHyb += w * aBps;
        }
      }
      const hum = wSum ? roundEven(sumHum, wSum) : auto;
      const hyb = wSum ? roundEven(sumHyb, wSum) : auto;
      return state.oneShotMode === 'hybrid'
        ? { score: hyb, mode: 'hybrid', reviewed, total }
        : { score: hum, mode: 'human_preferred', reviewed, total };
    }

    function effectiveCompositesForRun(r) {
      const os = effectiveOneShotForRun(r);
      const ag = effectiveAgenticForRun(r);
      const pids = ['code_hybrid', 'ruler_ctx', 'bfcl_tools', 'oneshot_repo', 'bidi_perturb', 'agentic_harness'];
      const present = [];
      for (const pid of pids) {
        if (pid === 'oneshot_repo') {
          if ((r.pillarScores && r.pillarScores[pid]) || r.oneShotDiagnostics) present.push(os.score);
          else if (r.isOfficialComparable) present.push(0);
        } else if (pid === 'agentic_harness') {
          if ((r.pillarScores && r.pillarScores[pid]) || r.agenticDiagnostics) present.push(ag.score);
          else if (r.isOfficialComparable) present.push(0);
        } else if (r.pillarScores && r.pillarScores[pid]) {
          present.push(r.pillarScores[pid].scoreBps);
        } else if (r.isOfficialComparable) {
          present.push(0);
        }
      }
      if (!present.length) return { harmonic: r.compositeHarmonicBps || 0, arithmetic: r.compositeArithmeticBps || 0, oneShot: os, agentic: ag };
      return {
        harmonic: harmonicCompositeBps(present),
        arithmetic: arithmeticCompositeBps(present),
        oneShot: os,
        agentic: ag
      };
    }

    function aggregateVals(vals, mode) {
      if (!vals.length) return 0;
      if (mode === 'LatestRun' || mode === 'BestRun') return vals[0];
      if (mode === 'Median') {
        const s = [...vals].sort((a, b) => a - b);
        const m = Math.floor(s.length / 2);
        return s.length % 2 === 1 ? s[m] : roundEven(s[m - 1] + s[m], 2);
      }
      return roundEven(vals.reduce((a, b) => a + b, 0), vals.length);
    }

    function filterScope(records, scope) {
      if (scope === 'OfficialComparableOnly') return records.filter(r => !r.isHistoricalImport && r.isOfficialComparable);
      if (scope === 'CompleteRuns') return records.filter(r => !r.isHistoricalImport && r.isComplete);
      return [...records];
    }

    function resolveGroupBy(records, groupBy) {
      if (groupBy !== 'Auto') return groupBy;
      const byModel = new Map();
      for (const r of records) {
        const k = (r.modelGroupKey || r.modelId || '').toLowerCase();
        if (!byModel.has(k)) byModel.set(k, new Set());
        byModel.get(k).add(normReason(r.effectiveReasoningLevel));
      }
      for (const set of byModel.values()) {
        if (set.size >= 2) return 'ModelQuantReasoning';
      }
      return 'ModelQuant';
    }

    function groupKeyFor(r, resolved) {
      const m = r.modelGroupKey || r.modelId;
      const reas = normReason(r.effectiveReasoningLevel);
      switch (resolved) {
        case 'ModelQuantReasoning': return `${m}__reason=${reas}`;
        case 'ModelQuantKvCache': return `${m}__kv=${r.kvCacheKey}`;
        case 'ModelQuantBackend': return `${m}__backend=${r.backend}`;
        case 'FullConfiguration': return `${m}__${r.engine}__${r.backend}__kv=${r.kvCacheKey}__ctx=${r.serverContextSize || 'unknown'}__reason=${reas}`;
        default: return m;
      }
    }

    function getScopedAndSearchedRuns() {
      const scoped = filterScope(DATA.records || [], state.scope);
      const filteredBackend = state.backendFilter === 'all'
        ? scoped
        : scoped.filter(r => String(r.backend || '').trim().toLowerCase() === state.backendFilter);
      const filteredReason = state.reasonFilter === 'all'
        ? filteredBackend
        : filteredBackend.filter(r => normReason(r.effectiveReasoningLevel) === state.reasonFilter);
      const q = state.search.trim().toLowerCase();
      return !q
        ? filteredReason
        : filteredReason.filter(r => [r.modelId, r.modelFamily, r.quant, r.backend, r.kvCacheKey, r.effectiveReasoningLevel]
            .some(f => String(f || '').toLowerCase().includes(q)));
    }

    function buildEntries() {
      const searched = getScopedAndSearchedRuns();
      const resolved = resolveGroupBy(searched, state.groupBy);
      const map = new Map();
      for (const r of searched) {
        const gk = groupKeyFor(r, resolved);
        if (!map.has(gk)) map.set(gk, []);
        map.get(gk).push(r);
      }

      const entries = [];
      for (const [gk, runsRaw] of map.entries()) {
        const runs = [...runsRaw].sort((a, b) => new Date(b.completedAt) - new Date(a.completedAt));
        let rep = runs[0];
        if (state.aggregate === 'BestRun') {
          rep = [...runs].sort((a, b) => effectiveCompositesForRun(b).harmonic - effectiveCompositesForRun(a).harmonic)[0];
        } else if (state.aggregate === 'Median' && runs.length >= 3) {
          const byHarm = [...runs].sort((a, b) => effectiveCompositesForRun(a).harmonic - effectiveCompositesForRun(b).harmonic);
          rep = byHarm[Math.floor(byHarm.length / 2)];
        }
        const src = (state.aggregate === 'BestRun' || state.aggregate === 'LatestRun') ? [rep] : runs;

        const comps = src.map(effectiveCompositesForRun);
        const compHarm = aggregateVals(comps.map(c => c.harmonic), state.aggregate);
        const compArith = aggregateVals(comps.map(c => c.arithmetic), state.aggregate);
        const wilLo = aggregateVals(src.map(r => r.compositeWilsonLowerBps), state.aggregate);
        const wilHi = aggregateVals(src.map(r => r.compositeWilsonUpperBps), state.aggregate);

        const pScore = pid => {
          if (pid === 'oneshot_repo') {
            const vals = src.filter(r => (r.pillarScores && r.pillarScores[pid]) || r.oneShotDiagnostics).map(r => effectiveOneShotForRun(r).score);
            return vals.length ? aggregateVals(vals, state.aggregate) : 0;
          }
          if (pid === 'agentic_harness') {
            const vals = src.filter(r => (r.pillarScores && r.pillarScores[pid]) || r.agenticDiagnostics).map(r => effectiveAgenticForRun(r).score);
            return vals.length ? aggregateVals(vals, state.aggregate) : 0;
          }
          const vals = src.map(r => (r.pillarScores && r.pillarScores[pid]) ? r.pillarScores[pid].scoreBps : null).filter(v => v !== null);
          return vals.length ? aggregateVals(vals, state.aggregate) : 0;
        };

        const osRepInfo = effectiveOneShotForRun(rep);
        const osReviewedMax = Math.max(...src.map(r => (r.oneShotDiagnostics && (r.oneShotDiagnostics.manualReviewedCount || Object.keys(r.oneShotDiagnostics.manualReviews || {}).length)) || 0));

        const tiers = {};
        const tierInfo = {};
        for (const t of RULER_TIERS) {
          const tVals = [], skipKinds = [];
          for (const r of src) {
            const rd = r.rulerDiagnostics;
            const found = (rd && rd.tiers || []).find(x => x.tierTokens === t);
            if (!found || (found.executedCount === 0 && found.skippedContextLimitCount === 0)) continue;
            if (found.executedCount > 0) tVals.push(found.meanScoreBps);
            else {
              const reason = String(rd.contextCeilingReason || r.contextLimitReason || '').toLowerCase();
              const isModelLimit = reason.includes('model') || (rd.modelNativeContextSize > 0 && t > rd.modelNativeContextSize && (!rd.serverContextSize || rd.modelNativeContextSize <= rd.serverContextSize));
              skipKinds.push(isModelLimit ? 'skipped_model' : 'skipped_server');
            }
          }
          const score = tVals.length ? aggregateVals(tVals, state.aggregate) : 0;
          tiers[t] = score;
          if (tVals.length > 0) tierInfo[t] = { kind: 'measured', score };
          else if (skipKinds.length > 0) tierInfo[t] = { kind: skipKinds.includes('skipped_model') ? 'skipped_model' : 'skipped_server', score: 0 };
          else tierInfo[t] = { kind: 'untested', score: 0 };
        }

        let effCtxK = 0;
        if (src.some(r => r.rulerDiagnostics)) {
          if (tiers[32768] >= 8000) {
            effCtxK = 32;
            if (tiers[65536] >= 8000) {
              effCtxK = 64;
              if (tiers[131072] >= 8000) {
                effCtxK = 128;
                if (tiers[262144] >= 8000) {
                  effCtxK = 256;
                  if (tiers[430080] >= 8000) {
                    effCtxK = 420;
                    if (tiers[524288] >= 8000) {
                      effCtxK = 512;
                      if (tierInfo[786432] && tierInfo[786432].kind !== 'untested') {
                        if (tiers[786432] >= 8000) {
                          effCtxK = 768;
                          if (tiers[1048576] >= 8000) effCtxK = 1024;
                        }
                      } else if (tiers[1048576] >= 8000) {
                        effCtxK = 1024;
                      }
                    }
                  }
                }
              }
            }
          }
        }

        const meanThink = aggregateVals(src.map(r => (r.reasoningAnalytics && r.reasoningAnalytics.meanThinkingTokensPerItem) || 0), state.aggregate);
        const shareBps = aggregateVals(src.map(r => (r.reasoningAnalytics && r.reasoningAnalytics.thinkingTokenShareBps) || 0), state.aggregate);
        const genVals = src.map(r => r.meanGenTokPerSec).filter(v => v > 0);
        let meanGen = null;
        if (genVals.length) {
          if (state.aggregate === 'Median') {
            const sg = [...genVals].sort((a, b) => a - b);
            const mg = Math.floor(sg.length / 2);
            meanGen = sg.length % 2 === 1 ? sg[mg] : (sg[mg - 1] + sg[mg]) / 2;
          } else {
            meanGen = genVals.reduce((a, b) => a + b, 0) / genVals.length;
          }
        }

        const uniq = arr => [...new Set(arr.filter(Boolean))];
        const backends = uniq(runs.map(r => r.backend));
        const kvs = uniq(runs.map(r => r.kvCacheKey));
        const reasons = uniq(runs.map(r => normReason(r.effectiveReasoningLevel)));

        entries.push({
          groupKey: gk,
          displayName: `${rep.modelFamily} (${rep.quant})`,
          modelFamily: rep.modelFamily,
          quant: rep.quant,
          backend: backends.length === 1 ? backends[0] : (backends.length > 1 ? 'mixed' : rep.backend),
          kvCacheKey: kvs.length === 1 ? kvs[0] : (kvs.length > 1 ? 'mixed' : rep.kvCacheKey),
          reasoning: reasons.length === 1 ? reasons[0] : (reasons.length > 1 ? 'mixed' : normReason(rep.effectiveReasoningLevel)),
          serverCtx: rep.serverContextSize,
          modelCtx: rep.modelNativeContextSize,
          runCount: runs.length,
          rep,
          compHarm, compArith, wilLo, wilHi,
          code: pScore('code_hybrid'),
          ruler: pScore('ruler_ctx'),
          bfcl: pScore('bfcl_tools'),
          oneshot: pScore('oneshot_repo'),
          osReviewedCount: osReviewedMax,
          osTotalCount: osRepInfo.total,
          osAutoBps: (rep.oneShotDiagnostics && rep.oneShotDiagnostics.pillarScoreBps) || ((rep.pillarScores && rep.pillarScores.oneshot_repo) ? rep.pillarScores.oneshot_repo.scoreBps : 0),
          hasBidi: src.some(r => Boolean((r.pillarScores && r.pillarScores.bidi_perturb) || r.bidiPerturbDiagnostics)),
          bidi: pScore('bidi_perturb'),
          hasAgentic: src.some(r => Boolean((r.pillarScores && r.pillarScores.agentic_harness) || r.agenticDiagnostics)),
          agentic: pScore('agentic_harness'),
          totalRequeryCount: src.reduce((s, r) => s + (r.totalRequeryCount || 0), 0),
          requeryAuditLog: uniq(src.flatMap(r => r.requeryAuditLog || [])),
          tiers, tierInfo, effCtxK, meanThink, shareBps, meanGen
        });
      }

      entries.sort((a, b) => b.compHarm - a.compHarm || b.compArith - a.compArith || a.meanThink - b.meanThink);
      entries.forEach((e, idx) => {
        e.rank = idx + 1;
        e.color = PALETTE[idx % PALETTE.length];
      });
      return entries;
    }

    function monotoneSpline(points, yMinLimit, yMaxLimit) {
      if (points.length === 0) return '';
      if (points.length === 1) return `M${points[0].x.toFixed(1)},${points[0].y.toFixed(1)}`;
      if (points.length === 2) return `M${points[0].x.toFixed(1)},${points[0].y.toFixed(1)} L${points[1].x.toFixed(1)},${points[1].y.toFixed(1)}`;
      const n = points.length;
      const d = [];
      for (let i = 0; i < n - 1; i++) {
        const dx = Math.max(1e-6, points[i + 1].x - points[i].x);
        d.push((points[i + 1].y - points[i].y) / dx);
      }
      const m = new Array(n).fill(0);
      m[0] = d[0];
      m[n - 1] = d[n - 2];
      for (let i = 1; i < n - 1; i++) {
        if (d[i - 1] * d[i] <= 0) m[i] = 0;
        else {
          const dx0 = points[i].x - points[i - 1].x;
          const dx1 = points[i + 1].x - points[i].x;
          const w1 = 2 * dx1 + dx0, w2 = dx1 + 2 * dx0;
          m[i] = (w1 + w2) / (w1 / d[i - 1] + w2 / d[i]);
        }
      }
      for (let i = 0; i < n - 1; i++) {
        if (Math.abs(d[i]) < 1e-9) { m[i] = 0; m[i + 1] = 0; }
        else {
          const a = m[i] / d[i], b = m[i + 1] / d[i];
          const s = a * a + b * b;
          if (s > 9) {
            const tau = 3 / Math.sqrt(s);
            m[i] = tau * a * d[i];
            m[i + 1] = tau * b * d[i];
          }
        }
      }
      const lo = Math.min(yMinLimit, yMaxLimit), hi = Math.max(yMinLimit, yMaxLimit);
      const clampY = y => Math.max(lo, Math.min(hi, y));
      let path = `M${points[0].x.toFixed(1)},${clampY(points[0].y).toFixed(1)}`;
      for (let i = 0; i < n - 1; i++) {
        const dx = (points[i + 1].x - points[i].x) / 3;
        const c1x = points[i].x + dx;
        const c1y = clampY(points[i].y + m[i] * dx);
        const c2x = points[i + 1].x - dx;
        const c2y = clampY(points[i + 1].y - m[i + 1] * dx);
        path += ` C${c1x.toFixed(1)},${c1y.toFixed(1)} ${c2x.toFixed(1)},${c2y.toFixed(1)} ${points[i + 1].x.toFixed(1)},${clampY(points[i + 1].y).toFixed(1)}`;
      }
      return path;
    }

    function scoreColorCss(bps) {
      if (bps >= 8500) return 'var(--green)';
      if (bps >= 6500) return 'var(--accent)';
      if (bps >= 4000) return 'var(--amber)';
      return 'var(--rose)';
    }

    function toggleChartModel(groupKey, pool) {
      if (!groupKey) return;
      if (state.hiddenChartKeys.has(groupKey)) state.hiddenChartKeys.delete(groupKey);
      else state.hiddenChartKeys.add(groupKey);
      if (pool && pool.some(e => e.groupKey === groupKey)) state.chartExtraKeys.add(groupKey);
      rerenderAfterVisibilityChange();
    }

    function soloChartModel(groupKey, pool) {
      if (!groupKey || !pool || !pool.length) return;
      const others = pool.filter(e => e.groupKey !== groupKey);
      const alreadySolo = !state.hiddenChartKeys.has(groupKey) && others.every(e => state.hiddenChartKeys.has(e.groupKey));
      if (alreadySolo) {
        pool.forEach(e => state.hiddenChartKeys.delete(e.groupKey));
      } else {
        state.hiddenChartKeys.delete(groupKey);
        others.forEach(e => state.hiddenChartKeys.add(e.groupKey));
      }
      rerenderAfterVisibilityChange();
    }

    function bindModelLegendToggles(rootEl, pool) {
      if (!rootEl) return;
      rootEl.querySelectorAll('.legend-toggle[data-model-key]').forEach(btn => {
        let clickTimer = null;
        btn.addEventListener('click', ev => {
          ev.preventDefault();
          ev.stopPropagation();
          const gk = btn.dataset.modelKey;
          if (ev.altKey || ev.shiftKey) {
            soloChartModel(gk, pool);
            return;
          }
          if (clickTimer) clearTimeout(clickTimer);
          clickTimer = setTimeout(() => {
            clickTimer = null;
            toggleChartModel(gk, pool);
          }, 170);
        });
        btn.addEventListener('dblclick', ev => {
          ev.preventDefault();
          ev.stopPropagation();
          if (clickTimer) { clearTimeout(clickTimer); clickTimer = null; }
          soloChartModel(btn.dataset.modelKey, pool);
        });
      });
      rootEl.querySelectorAll('[data-show-all-models]').forEach(btn => {
        btn.addEventListener('click', ev => {
          ev.preventDefault();
          ev.stopPropagation();
          pool.forEach(e => state.hiddenChartKeys.delete(e.groupKey));
          rerenderAfterVisibilityChange();
        });
      });
    }

    function buildModelLegendHtml(pool, labelBuilder, extraRightHtml = '') {
      const chips = pool.map(e => {
        const off = state.hiddenChartKeys.has(e.groupKey);
        const lbl = labelBuilder ? labelBuilder(e) : shortEntryLabel(e);
        return `<button type="button" class="legend-toggle${off ? ' is-off' : ''}" data-model-key="${esc(e.groupKey)}" title="Klick: Ein-/Ausblenden · Doppelklick: Nur dieses Modell"><span class="legend-dot" style="background:${e.color};border-color:${e.color}"></span><span>${esc(lbl)}</span></button>`;
      }).join('');
      const meta = extraRightHtml ? `<span class="legend-meta">${extraRightHtml}</span>` : '';
      return `<div class="legend">${chips}${meta}</div>`;
    }

    function renderAllHiddenSvg(width, height, title = 'Alle Modelle ausgeblendet') {
      return `<svg viewBox="0 0 ${width} ${height}" width="100%" style="max-width:${width}px;height:auto;"><rect x="16" y="16" width="${width - 32}" height="${height - 32}" rx="10" fill="none" stroke="var(--border-strong)" stroke-dasharray="6,4" /><text x="${width / 2}" y="${height / 2 - 6}" fill="var(--text-muted)" font-size="13" font-weight="700" text-anchor="middle">${esc(title)}</text><text x="${width / 2}" y="${height / 2 + 14}" fill="var(--text-dim)" font-size="11" text-anchor="middle">Klicke unten auf ein Modell oder „Alle“ zum Einblenden</text></svg>`;
    }

    function renderExecKpis(entries, scopedRuns) {
      const el = document.getElementById('exec-kpi-grid');
      if (!entries.length) {
        el.innerHTML = '<div class="kpi-card"><div class="kpi-label">Keine Daten</div><div class="kpi-value">—</div><div class="kpi-sub">Filter oder Scope anpassen</div></div>';
        return;
      }
      const top = entries[0];
      const bestRuler = [...entries].filter(e => e.rep && e.rep.rulerDiagnostics).sort((a, b) => (b.rep.rulerDiagnostics.fullAucc6Bps || 0) - (a.rep.rulerDiagnostics.fullAucc6Bps || 0))[0];
      const bestSpeed = [...entries].filter(e => e.meanGen > 0).sort((a, b) => b.meanGen - a.meanGen)[0];
      const totalReviewed = (DATA.records || []).reduce((s, r) => s + effectiveOneShotForRun(r).reviewed, 0);
      const totalOsTasks = (DATA.records || []).reduce((s, r) => s + ((r.oneShotDiagnostics && r.oneShotDiagnostics.totalItems) || 0), 0);

      el.innerHTML = `
        <div class="kpi-card" style="--kpi-color: var(--green)" data-tip="harmonic">
          <div class="kpi-label"><span class="chart-title-left">🏆 Spitzenreiter (Harmonic) ${helpBtn('harmonic')}</span><span class="badge badge-sweet">#1</span></div>
          <div class="kpi-value">${fmtPct(top.compHarm)}</div>
          <div class="kpi-sub">${esc(top.displayName)} · ${esc(top.backend)} · [${esc(top.reasoning)}] (Arithm. ${fmtPct(top.compArith)})</div>
        </div>
        <div class="kpi-card" style="--kpi-color: var(--accent-2)" data-tip="aucc6">
          <div class="kpi-label"><span class="chart-title-left">📏 Langkontext-Sieger (AUCC-6) ${helpBtn('aucc6')}</span><span class="badge badge-pareto">${bestRuler ? bestRuler.effCtxK + 'k Eff' : '—'}</span></div>
          <div class="kpi-value">${bestRuler ? fmtPct(bestRuler.rep.rulerDiagnostics.fullAucc6Bps) : '—'}</div>
          <div class="kpi-sub">${bestRuler ? `${esc(bestRuler.displayName)} · 100k+: ${fmtPct(bestRuler.rep.rulerDiagnostics.working100kPlusBps)}` : 'Keine RULER-Läufe'}</div>
        </div>
        <div class="kpi-card" style="--kpi-color: var(--accent)" data-tip="toks">
          <div class="kpi-label"><span class="chart-title-left">⚡ Durchsatz-Spitzenwert ${helpBtn('toks')}</span><span class="badge">${bestSpeed ? esc(bestSpeed.backend) : '—'}</span></div>
          <div class="kpi-value">${bestSpeed ? bestSpeed.meanGen.toFixed(1) + ' tok/s' : '—'}</div>
          <div class="kpi-sub">${bestSpeed ? `${esc(bestSpeed.displayName)} · Harmonic ${fmtPct(bestSpeed.compHarm)}` : 'Keine Geschwindigkeitsdaten'}</div>
        </div>
        <div class="kpi-card" style="--kpi-color: var(--amber)" data-tip="oneshot">
          <div class="kpi-label"><span class="chart-title-left">🎨 One-Shot Reviews &amp; Abdeckung ${helpBtn('oneshot')}</span><span class="badge">${scopedRuns.length} Runs</span></div>
          <div class="kpi-value">${totalReviewed} / ${totalOsTasks} ★</div>
          <div class="kpi-sub">${entries.length} Konfigurationen · Modus: ${esc(state.oneShotMode)}</div>
        </div>
      `;
    }

    function renderReasonPills(rawEntries) {
      const container = document.getElementById('reason-pills');
      const scoped = filterScope(DATA.records || [], state.scope);
      const backends = [...new Set(scoped.map(r => String(r.backend || '').trim().toLowerCase()).filter(Boolean))].sort();
      const levels = [...new Set(scoped.map(r => normReason(r.effectiveReasoningLevel)))].sort((a, b) => (REASON_RANK[a] ?? 20) - (REASON_RANK[b] ?? 20));

      const backendHtml = backends.length > 1
        ? `<div class="facet-group"><span class="facet-lbl">Backend:</span>${['all', ...backends].map(b => {
            const active = state.backendFilter === b ? 'active' : '';
            const lbl = b === 'all' ? 'Alle' : b;
            return `<button type="button" class="reason-pill ${active}" data-backend="${esc(b)}">${esc(lbl)}</button>`;
          }).join('')}</div>`
        : '';

      const reasonHtml = `<div class="facet-group"><span class="facet-lbl">Reasoning:</span>${['all', ...levels].map(lvl => {
        const active = state.reasonFilter === lvl ? 'active' : '';
        const label = lvl === 'all' ? 'Alle' : lvl;
        return `<button type="button" class="reason-pill ${active}" data-level="${esc(lvl)}">${esc(label)}</button>`;
      }).join('')}</div>`;

      const uniqModels = new Set(rawEntries.map(e => `${e.modelFamily}__${e.quant}`.toLowerCase())).size;
      const bestActive = isBestPerModelActive(rawEntries);
      const compactHtml = rawEntries.length > uniqModels
        ? `<div class="facet-group"><button type="button" class="reason-pill ${bestActive ? 'active-green' : ''}" id="toggle-best-per-model" data-tip-custom="<strong>Kompakt-Modus (Best-of je Modell)</strong><br/>Zeigt pro Modell nur die beste Konfiguration (${uniqModels} Zeilen statt ${rawEntries.length}). Perfekt für den schnellen Überblick bei vielen Varianten — jederzeit umschaltbar.">🏆 Nur Best-of je Modell (${uniqModels} / ${rawEntries.length})</button></div>`
        : '';

      container.innerHTML = backendHtml + reasonHtml + compactHtml;
      container.querySelectorAll('[data-backend]').forEach(btn => {
        btn.addEventListener('click', () => { state.backendFilter = btn.dataset.backend; state.lbPage = 1; render(); });
      });
      container.querySelectorAll('[data-level]').forEach(btn => {
        btn.addEventListener('click', () => { state.reasonFilter = btn.dataset.level; state.lbPage = 1; render(); });
      });
      const bestBtn = document.getElementById('toggle-best-per-model');
      if (bestBtn) {
        bestBtn.addEventListener('click', () => { state.bestPerModelOnly = !bestActive; state.lbPage = 1; render(); });
      }
    }

    function renderModelVisibilityBar(entries) {
      const bar = document.getElementById('model-visibility-bar');
      if (!entries.length) {
        bar.style.display = 'none';
        bar.innerHTML = '';
        return;
      }
      bar.style.display = 'flex';
      const hasPins = state.pinnedKeys.size > 0 && entries.some(e => state.pinnedKeys.has(e.groupKey));
      const pool = getChartPool(entries, 12);
      const visCount = getVisibleFromPool(pool).length;
      const showLimit = state.showAllModelChips ? entries.length : Math.min(entries.length, 12);
      const chipEntries = entries.slice(0, showLimit);
      for (const e of entries.slice(showLimit)) {
        if (state.pinnedKeys.has(e.groupKey) || state.chartExtraKeys.has(e.groupKey)) {
          chipEntries.push(e);
        }
      }

      const chipsHtml = chipEntries.map(e => {
        const isOff = state.hiddenChartKeys.has(e.groupKey);
        const isOutsidePool = entries.length > 12 && !pool.some(p => p.groupKey === e.groupKey);
        const dimmed = isOff || isOutsidePool;
        return `<button type="button" class="vis-chip${dimmed ? ' is-hidden' : ''}" data-vis-chip="${esc(e.groupKey)}" title="Klick: In allen Grafiken ein-/ausblenden · Doppelklick: Solo"><span class="vis-chip-dot" style="background:${e.color};border-color:${e.color}"></span><span>#${e.rank} ${esc(e.modelFamily)} (${esc(e.quant)}) [${esc(e.reasoning)}]</span></button>`;
      }).join('');

      const moreChipsBtn = entries.length > 12
        ? `<button type="button" class="btn btn-sm" id="vis-more-chips-btn">${state.showAllModelChips ? 'Weniger Chips' : `+ Alle ${entries.length} zeigen`}</button>`
        : '';

      bar.innerHTML = `
        <div class="model-vis-head">
          <span><strong>Modelle in Grafiken:</strong> <span class="mono">${visCount} / ${pool.length}</span> aktiv${hasPins ? ' (📌 Fokus)' : ''}</span>
          <div class="model-vis-actions">
            <button type="button" class="btn btn-sm" id="vis-all-btn">Alle</button>
            ${entries.length > 5 ? '<button type="button" class="btn btn-sm" id="vis-top5-btn">Top 5</button>' : ''}
            <button type="button" class="btn btn-sm" id="vis-none-btn">Keine</button>
            ${hasPins ? '<button type="button" class="btn btn-sm btn-accent" id="vis-pins-btn">Nur 📌</button>' : ''}
            ${moreChipsBtn}
          </div>
          <span class="model-vis-hint">Klick = Ein/Aus · Doppelklick = Solo</span>
        </div>
        <div class="model-vis-chips">${chipsHtml}</div>`;

      bar.querySelector('#vis-all-btn').addEventListener('click', () => {
        entries.forEach(e => state.hiddenChartKeys.delete(e.groupKey));
        rerenderAfterVisibilityChange();
      });
      const top5Btn = bar.querySelector('#vis-top5-btn');
      if (top5Btn) top5Btn.addEventListener('click', () => {
        entries.forEach((e, idx) => {
          if (idx < 5) state.hiddenChartKeys.delete(e.groupKey);
          else state.hiddenChartKeys.add(e.groupKey);
        });
        rerenderAfterVisibilityChange();
      });
      bar.querySelector('#vis-none-btn').addEventListener('click', () => {
        entries.forEach(e => state.hiddenChartKeys.add(e.groupKey));
        rerenderAfterVisibilityChange();
      });
      const pinsBtn = bar.querySelector('#vis-pins-btn');
      if (pinsBtn) pinsBtn.addEventListener('click', () => {
        entries.forEach(e => {
          if (state.pinnedKeys.has(e.groupKey)) state.hiddenChartKeys.delete(e.groupKey);
          else state.hiddenChartKeys.add(e.groupKey);
        });
        rerenderAfterVisibilityChange();
      });
      const moreBtn = bar.querySelector('#vis-more-chips-btn');
      if (moreBtn) moreBtn.addEventListener('click', () => {
        state.showAllModelChips = !state.showAllModelChips;
        renderModelVisibilityBar(entries);
      });

      bar.querySelectorAll('[data-vis-chip]').forEach(btn => {
        let clickTimer = null;
        btn.addEventListener('click', ev => {
          const gk = btn.dataset.visChip;
          if (!pool.some(p => p.groupKey === gk)) {
            state.chartExtraKeys.add(gk);
            state.hiddenChartKeys.delete(gk);
            rerenderAfterVisibilityChange();
            return;
          }
          if (ev.altKey || ev.shiftKey) {
            soloChartModel(gk, pool);
            return;
          }
          if (clickTimer) clearTimeout(clickTimer);
          clickTimer = setTimeout(() => {
            clickTimer = null;
            toggleChartModel(gk, pool);
          }, 170);
        });
        btn.addEventListener('dblclick', ev => {
          ev.preventDefault();
          if (clickTimer) { clearTimeout(clickTimer); clickTimer = null; }
          const gk = btn.dataset.visChip;
          state.chartExtraKeys.add(gk);
          soloChartModel(gk, getChartPool(entries, 12));
        });
      });
    }

    function renderPinFocusBar(entries) {
      const bar = document.getElementById('pin-focus-bar');
      const pinned = entries.filter(e => state.pinnedKeys.has(e.groupKey));
      if (!pinned.length) {
        bar.classList.remove('active');
        bar.innerHTML = '';
        return;
      }
      bar.classList.add('active');
      bar.innerHTML = `
        <strong>📌 Fokus (${pinned.length} angepinnt):</strong>
        ${pinned.map(e => `<span class="pin-chip">${esc(e.displayName)} · ${esc(e.backend)} [${esc(e.reasoning)}] <button type="button" data-unpin="${esc(e.groupKey)}" title="Lösen">✕</button></span>`).join('')}
        <button type="button" class="btn btn-sm" id="clear-all-pins-btn" style="margin-left:auto">Alle lösen</button>`;
      bar.querySelectorAll('[data-unpin]').forEach(btn => {
        btn.addEventListener('click', () => { state.pinnedKeys.delete(btn.dataset.unpin); render(); });
      });
      document.getElementById('clear-all-pins-btn').addEventListener('click', () => { state.pinnedKeys.clear(); render(); });
    }

    function renderLeaderboard(entries, totalUncollapsedCount) {
      const el = document.getElementById('leaderboard-container');
      if (!entries.length) {
        el.innerHTML = '<div class="empty-state">Keine Runs für die aktuelle Filter-/Scope-Auswahl gefunden.</div>';
        return;
      }

      const sorted = [...entries].sort((a, b) => {
        const dir = state.sortAsc ? 1 : -1;
        const col = state.sortCol;
        if (col === 'modelFamily') return dir * a.modelFamily.localeCompare(b.modelFamily);
        const av = a[col] ?? -1, bv = b[col] ?? -1;
        return dir * (av - bv) || (b.compHarm - a.compHarm);
      });

      const pageSize = state.lbPageSize <= 0 ? sorted.length : state.lbPageSize;
      const totalPages = Math.max(1, Math.ceil(sorted.length / pageSize));
      if (state.lbPage > totalPages) state.lbPage = totalPages;
      if (state.lbPage < 1) state.lbPage = 1;
      const startIdx = (state.lbPage - 1) * pageSize;
      const visible = sorted.slice(startIdx, startIdx + pageSize);

      const barCell = (bps, extraTip = '', labelOverride = null) => {
        const pct = Math.max(0, Math.min(100, (bps || 0) / 100));
        const lbl = labelOverride ?? fmtPct(bps);
        return `<td class="num"${extraTip}><div class="cell-bar-wrap"><span class="mono">${lbl}</span><div class="cell-bar-track"><div class="cell-bar-fill" style="width:${pct.toFixed(1)}%;background:${scoreColorCss(bps)}"></div></div></div></td>`;
      };

      const rows = visible.map(e => {
        const isPinned = state.pinnedKeys.has(e.groupKey);
        const isHidden = state.hiddenChartKeys.has(e.groupKey);
        const osBadge = (state.oneShotMode !== 'auto' && e.osReviewedCount > 0)
          ? `<span class="badge badge-sweet" style="font-size:0.65rem;padding:1px 5px">★${e.osReviewedCount}</span>`
          : '';
        const osTip = ` data-tip-custom="${esc(`<strong>One-Shot Aufschlüsselung</strong><br/>Auto-Gate: ${fmtPct(e.osAutoBps)}<br/>Aktiver Modus (${state.oneShotMode}): ${fmtPct(e.oneshot)}<br/>Manuelle Bewertungen: ${e.osReviewedCount}/${e.osTotalCount}`)}"`;
        const ctxNote = e.rep.contextLimitReason ? ` data-tip-custom="${esc(`<strong>Context Ceiling</strong><br/>Aktiv: ${fmtCtx(e.serverCtx)}<br/>Modell-Max: ${fmtCtx(e.modelCtx)}<br/>Grund: ${e.rep.contextLimitReason}`)}"` : '';
        const wilSpan = Math.max(0, (e.wilHi - e.wilLo) / 100);
        const wilTip = ` data-tip-custom="${esc(`<strong>Wilson 95% Vertrauensbereich: ${fmtPct1(e.wilLo)}–${fmtPct1(e.wilHi)}</strong><br/><b>Breite:</b> ±${(wilSpan / 2).toFixed(1)} pp (${wilSpan <= 12 ? 'relativ genau — viele Tasks gelaufen' : 'breites Band — kleinere Unterschiede sind noch Messrauschen'}).<br/>Mit 95% Sicherheit liegt die echte Bestehensquote in diesem Bereich.`)}"`;
        const gapPp = Math.max(0, (e.compArith - e.compHarm) / 100);
        const harmTip = ` data-tip-custom="${esc(`<strong>Harmonic Composite: ${fmtPct(e.compHarm)}</strong><br/>Normaler Durchschnitt (Arith.): ${fmtPct(e.compArith)} (Abstand: −${gapPp.toFixed(1)} pp).<br/><b>Einordnung:</b> ${gapPp < 2.5 ? 'Sehr ausgeglichen über alle 5 Disziplinen.' : (gapPp < 7 ? 'Eine schwächere Säule zieht den Gesamtscore etwas herunter.' : 'Deutliche Schwachstelle in mindestens einer Säule — siehe Radar-Chart!')} <br/><b>Rauschen:</b> Abstände unter 2 pp zu anderen Modellen sind praktisch Gleichstand.`)}"`;
        const liveDoneCount = !e.rep.isComplete ? getRunItems(e.rep).length : 0;
        const liveBadge = !e.rep.isComplete
          ? `<span class="badge badge-warn mono" style="margin-left:6px;cursor:help" data-tip-custom="${esc(`<strong>Laufender Benchmark (Live-Checkpoint)</strong><br/>Bisher gespeicherte Einzeltasks: ${liveDoneCount}.<br/>Werte aktualisieren sich nach jedem fertigen Task automatisch.`)}">⏳ Live (${liveDoneCount})</span>`
          : '';
        const retryBadge = e.totalRequeryCount > 0
          ? `<span class="badge badge-warn mono" style="margin-left:6px;cursor:help" data-tip-custom="${esc(`<strong>Gezählte Task-Wiederholungen (↻${e.totalRequeryCount})</strong><br/>Bereits regulär ausgewertete Einzeltests wurden nachträglich erneut abgefragt:<br/>` + (e.requeryAuditLog && e.requeryAuditLog.length ? e.requeryAuditLog.map(x => '• ' + x).join('<br/>') : `${e.totalRequeryCount} Retry/Retries`))}">↻${e.totalRequeryCount}</span>`
          : '';
        return `
          <tr class="${isPinned ? 'is-pinned' : ''}${isHidden ? ' is-chart-hidden' : ''}">
            <td class="col-vis"><button type="button" class="vis-row-btn ${isHidden ? 'is-off' : 'is-on'}" data-vis-row="${esc(e.groupKey)}" title="${isHidden ? 'In Grafiken einblenden' : 'Aus Grafiken ausblenden'}">👁</button></td>
            <td class="col-pin"><button type="button" class="pin-row-btn ${isPinned ? 'pinned' : ''}" data-pin-key="${esc(e.groupKey)}" title="${isPinned ? 'Aus Fokus-Vergleich lösen' : 'Für Grafiken anpinnen'}">📌</button></td>
            <td class="col-rank num mono"><strong>#${e.rank}</strong></td>
            <td class="col-model"><span class="legend-dot" style="background:${e.color};margin-right:6px;vertical-align:middle"></span><strong>${esc(e.modelFamily)}</strong>${liveBadge}${retryBadge}</td>
            <td><span class="badge">${esc(e.quant)}</span></td>
            <td>${esc(e.backend)}</td>
            <td><span class="badge">${esc(e.kvCacheKey)}</span></td>
            <td><span class="badge badge-pareto">${esc(e.reasoning)}</span></td>
            <td class="mono"${ctxNote}>${fmtCtx(e.serverCtx)} / ${fmtCtx(e.modelCtx)}</td>
            ${barCell(e.compHarm, harmTip, `<strong>${fmtPct(e.compHarm)}</strong>`)}
            <td class="num mono" data-tip="arithmetic">${fmtPct(e.compArith)}</td>
            <td class="num mono"${wilTip}>${fmtPct1(e.wilLo)}–${fmtPct1(e.wilHi)}</td>
            ${barCell(e.code, ' data-tip="code"')}
            ${barCell(e.ruler, ' data-tip="ruler"')}
            ${barCell(e.bfcl, ' data-tip="bfcl"')}
            <td class="num"${osTip}><div class="cell-bar-wrap"><span class="mono">${osBadge} ${fmtPct(e.oneshot)}</span><div class="cell-bar-track"><div class="cell-bar-fill" style="width:${(e.oneshot/100).toFixed(1)}%;background:var(--amber)"></div></div></div></td>
            ${e.hasBidi ? barCell(e.bidi, ' data-tip="bidi"') : '<td class="num muted" data-tip="bidi">—</td>'}
            ${e.hasAgentic ? barCell(e.agentic, ' data-tip="agentic"') : '<td class="num muted" data-tip="agentic">—</td>'}
            <td class="num mono" data-tip="effctx">${e.effCtxK}k</td>
            <td class="num mono" data-tip="thinktok">${e.meanThink}</td>
            <td class="num mono" data-tip="toks">${e.meanGen ? e.meanGen.toFixed(1) : '—'}</td>
            <td class="num mono" data-tip="runs_count">${e.runCount}</td>
          </tr>`;
      }).join('');

      const thSort = (col, label, tipKey, isNum = true, extraCls = '') => {
        const arrow = state.sortCol === col ? (state.sortAsc ? ' ▲' : ' ▼') : '';
        return `<th class="${extraCls ? extraCls + ' ' : ''}${isNum ? 'num ' : ''}sortable" data-sort="${col}" data-tip="${tipKey}">${label}${arrow}</th>`;
      };

      const pagerHtml = sorted.length > 20 || totalUncollapsedCount > sorted.length
        ? `<div class="pager-bar">
            <span>Zeige <strong>${startIdx + 1}–${Math.min(startIdx + pageSize, sorted.length)}</strong> von <strong>${sorted.length}</strong> Einträgen${totalUncollapsedCount > sorted.length ? ` (kompakt aus ${totalUncollapsedCount} Konfigurationen)` : ''}</span>
            <div class="pager-controls">
              <label style="font-size:0.75rem">Pro Seite:
                <select id="lb-pagesize" style="width:auto;padding:3px 7px;font-size:0.76rem;margin-left:4px;">
                  ${[20, 25, 50, 100, 0].map(n => `<option value="${n}"${state.lbPageSize === n ? ' selected' : ''}>${n === 0 ? 'Alle' : n}</option>`).join('')}
                </select>
              </label>
              ${totalPages > 1 ? `<button type="button" class="btn btn-sm" id="lb-prev"${state.lbPage <= 1 ? ' disabled' : ''}>◀ Zurück</button><span class="mono">Seite ${state.lbPage} / ${totalPages}</span><button type="button" class="btn btn-sm" id="lb-next"${state.lbPage >= totalPages ? ' disabled' : ''}>Weiter ▶</button>` : ''}
            </div>
          </div>`
        : '';

      el.innerHTML = `
        <table>
          <thead>
            <tr>
              <th class="col-vis" data-tip-custom="<strong>Grafik-Sichtbarkeit 👁</strong><br/>Einzelne Modelle gezielt in allen Grafiken aus- und einblenden.">👁</th>
              <th class="col-pin" data-tip-custom="<strong>Fokus-Pin 📌</strong><br/>Klicke 📌 bei Modellen, um alle Diagramme auf genau diese Auswahl zu fokussieren.">📌</th>
              <th class="col-rank num" data-tip="rank">#</th>
              ${thSort('modelFamily', 'Modell', 'model_col', false, 'col-model')}
              <th data-tip="quant">Quant</th>
              <th data-tip="backend">Backend</th>
              <th data-tip="kv_cache">KV</th>
              <th data-tip="reasoning_level">Reasoning</th>
              <th data-tip="context">Aktiv / Max Ctx</th>
              ${thSort('compHarm', 'Harmonic', 'harmonic')}
              ${thSort('compArith', 'Arith.', 'arithmetic')}
              <th class="num" data-tip="wilson">Wilson 95%</th>
              ${thSort('code', 'Code', 'code')}
              ${thSort('ruler', 'RULER', 'ruler')}
              ${thSort('bfcl', 'BFCL', 'bfcl')}
              ${thSort('oneshot', 'OneShot', 'oneshot')}
              ${thSort('bidi', 'BidiFlip', 'bidi')}
              ${thSort('agentic', 'Agentic', 'agentic')}
              ${thSort('effCtxK', 'Eff Ctx', 'effctx')}
              ${thSort('meanThink', 'Think', 'thinktok')}
              ${thSort('meanGen', 'tok/s', 'toks')}
              <th class="num" data-tip="runs_count">Runs</th>
            </tr>
          </thead>
          <tbody>${rows}</tbody>
        </table>${pagerHtml}`;

      el.querySelectorAll('th.sortable').forEach(th => {
        th.addEventListener('click', () => {
          const col = th.dataset.sort;
          if (state.sortCol === col) state.sortAsc = !state.sortAsc;
          else { state.sortCol = col; state.sortAsc = col === 'modelFamily' || col === 'meanThink'; }
          state.lbPage = 1;
          renderLeaderboard(entries, totalUncollapsedCount);
        });
      });
      el.querySelectorAll('[data-vis-row]').forEach(btn => {
        btn.addEventListener('click', ev => {
          ev.stopPropagation();
          toggleChartModel(btn.dataset.visRow, entries);
        });
      });
      el.querySelectorAll('[data-pin-key]').forEach(btn => {
        btn.addEventListener('click', ev => {
          ev.stopPropagation();
          const k = btn.dataset.pinKey;
          if (state.pinnedKeys.has(k)) state.pinnedKeys.delete(k);
          else state.pinnedKeys.add(k);
          render();
        });
      });
      const selSize = document.getElementById('lb-pagesize');
      if (selSize) {
        selSize.addEventListener('mousedown', ev => ev.stopPropagation());
        selSize.addEventListener('click', ev => ev.stopPropagation());
        selSize.addEventListener('change', () => {
          const parsed = Number(selSize.value);
          state.lbPageSize = Number.isFinite(parsed) ? parsed : 25;
          state.lbPage = 1;
          renderLeaderboard(entries, totalUncollapsedCount);
        });
      }
      const prevBtn = document.getElementById('lb-prev');
      if (prevBtn) prevBtn.addEventListener('click', () => { state.lbPage = Math.max(1, state.lbPage - 1); renderLeaderboard(entries, totalUncollapsedCount); });
      const nextBtn = document.getElementById('lb-next');
      if (nextBtn) nextBtn.addEventListener('click', () => { state.lbPage = Math.min(totalPages, state.lbPage + 1); renderLeaderboard(entries, totalUncollapsedCount); });
    }

    // Shared Inner-Zoom Chart Builders
    function createRadarZoomSpec(pool, vis) {
      const rw = 480, rh = 336, cx = rw / 2, cy = 166, rMaxPx = 110;
      const axes = PILLAR_META;
      const angleFor = i => (-Math.PI / 2) + (i * 2 * Math.PI / axes.length);
      return {
        stateKey: 'radar',
        width: rw, height: rh,
        padL: cx - rMaxPx, padR: rw - (cx + rMaxPx), padT: cy - rMaxPx, padB: rh - (cy + rMaxPx),
        zoomAxes: 'radial',
        baseDomain: { rMin: 0, rMax: 100 },
        maxZoom: 10,
        formatReadout: (view, sc) => sc > 1.02 ? `Skala ${Math.round(view.rMin)}–100% · ${Math.round(sc * 100)}%` : 'Mausrad = Zoom',
        renderSvg: (view, clipId) => {
          const span = Math.max(1, view.rMax - view.rMin);
          const rForPct = p => Math.max(0, Math.min(1, (p - view.rMin) / span)) * rMaxPx;
          const outerPoly = axes.map((_, i) => {
            const a = angleFor(i);
            return `${(cx + Math.cos(a) * (rMaxPx + 7)).toFixed(1)},${(cy + Math.sin(a) * (rMaxPx + 7)).toFixed(1)}`;
          }).join(' ');
          let svg = `<svg viewBox="0 0 ${rw} ${rh}" width="100%" style="max-width:${rw}px;height:auto;">`;
          svg += `<defs><clipPath id="${clipId}"><polygon points="${outerPoly}" /></clipPath></defs>`;

          // Clipped concentric grid rings + polygons + dots
          svg += `<g clip-path="url(#${clipId})">`;
          const ticks = computeNiceTicks(view.rMin, view.rMax, 4).major.filter(v => v > view.rMin + span * 0.06 && v < 99.9);
          ticks.push(100);
          ticks.forEach(pct => {
            const r = rForPct(pct);
            const pts = axes.map((_, i) => {
              const a = angleFor(i);
              return `${(cx + Math.cos(a) * r).toFixed(1)},${(cy + Math.sin(a) * r).toFixed(1)}`;
            }).join(' ');
            svg += `<polygon points="${pts}" fill="none" stroke="var(--grid-line)" stroke-width="${pct === 100 ? 1.4 : 1}" />`;
            svg += `<text x="${cx + 4}" y="${(cy - r + 10).toFixed(1)}" fill="var(--text-dim)" font-size="9.5">${fmtAxisNum(pct, 1)}%</text>`;
          });
          if (view.rMin > 0.5) {
            svg += `<text x="${cx}" y="${cy + 3}" fill="var(--text-dim)" font-size="9" text-anchor="middle">${fmtAxisNum(view.rMin, 1)}%</text>`;
          }
          if (!vis.length) {
            svg += `<text x="${cx}" y="${cy}" fill="var(--text-muted)" font-size="12" font-weight="700" text-anchor="middle">Alle Modelle ausgeblendet</text>`;
          } else {
            vis.forEach(e => {
              const coords = axes.map((ax, i) => {
                const missing = (ax.key === 'bidi' && !e.hasBidi) || (ax.key === 'agentic' && !e.hasAgentic);
                const rawBps = missing ? 0 : (e[ax.key] || 0);
                const pctVal = rawBps / 100;
                const r = rForPct(pctVal);
                const a = angleFor(i);
                return { x: cx + Math.cos(a) * r, y: cy + Math.sin(a) * r, rawBps, name: ax.name };
              });
              const polyPts = coords.map(c => `${c.x.toFixed(1)},${c.y.toFixed(1)}`).join(' ');
              svg += `<polygon points="${polyPts}" fill="${e.color}" fill-opacity="0.14" stroke="${e.color}" stroke-width="2.2" />`;
              coords.forEach(c => {
                const tip = esc(`<strong>${esc(e.displayName)} [${esc(e.reasoning)}]</strong><br/>${c.name}: <strong>${fmtPct(c.rawBps)}</strong><br/>Harmonic Composite: ${fmtPct(e.compHarm)}`);
                svg += `<circle cx="${c.x.toFixed(1)}" cy="${c.y.toFixed(1)}" r="4.2" fill="${e.color}" stroke="var(--bg-card)" stroke-width="1.3" data-tip-custom="${tip}" style="cursor:help" />`;
              });
            });
          }
          svg += '</g>';

          // Fixed outer spokes & pillar labels (never move on zoom)
          axes.forEach((ax, i) => {
            const a = angleFor(i);
            const x2 = cx + Math.cos(a) * rMaxPx, y2 = cy + Math.sin(a) * rMaxPx;
            const lx = cx + Math.cos(a) * (rMaxPx + 20), ly = cy + Math.sin(a) * (rMaxPx + 18);
            const anchor = Math.cos(a) > 0.25 ? 'start' : (Math.cos(a) < -0.25 ? 'end' : 'middle');
            svg += `<line x1="${cx}" y1="${cy}" x2="${x2.toFixed(1)}" y2="${y2.toFixed(1)}" stroke="var(--grid-line)" />`;
            svg += `<text x="${lx.toFixed(1)}" y="${(ly + 3).toFixed(1)}" fill="var(--text)" font-size="11" font-weight="700" text-anchor="${anchor}">${esc(ax.name)}</text>`;
          });
          svg += '</svg>';
          return svg;
        }
      };
    }

    function createPillarBarsZoomSpec(vis) {
      const activeAxes = PILLAR_META.filter(p => !state.hiddenPillars.has(p.id));
      const bw = 640, rowH = 54, padL = 220, padR = 24, padT = 16, padB = 28;
      const bh = padT + Math.max(1, vis.length) * rowH + padB;
      const plotW = bw - padL - padR, plotH = bh - padT - padB;
      return {
        stateKey: 'pillarBars',
        width: bw, height: bh, padL, padR, padT, padB,
        zoomAxes: 'x',
        baseDomain: { xMin: 0, xMax: 100 },
        maxZoom: 16,
        formatReadout: (view, sc) => sc > 1.02 ? `X ${fmtAxisNum(view.xMin, 1)}–${fmtAxisNum(view.xMax, 1)}% · ${Math.round(sc * 100)}%` : 'Mausrad = X-Zoom · Ziehen = Pan',
        renderSvg: (view, clipId) => {
          const spanX = Math.max(1e-6, view.xMax - view.xMin);
          const xForPct = p => padL + ((p - view.xMin) / spanX) * plotW;
          const ticks = computeNiceTicks(view.xMin, view.xMax, 5);
          let svg = `<svg viewBox="0 0 ${bw} ${bh}" width="100%" style="max-width:${bw}px;height:auto;">`;
          svg += `<defs><clipPath id="${clipId}"><rect x="${padL}" y="${padT}" width="${plotW}" height="${plotH}" /></clipPath></defs>`;

          // Clipped inner grid & bars
          svg += `<g clip-path="url(#${clipId})">`;
          ticks.minor.forEach(g => {
            const x = xForPct(g);
            svg += `<line x1="${x.toFixed(1)}" y1="${padT}" x2="${x.toFixed(1)}" y2="${bh - padB}" stroke="var(--grid-line-minor)" stroke-dasharray="2,3" />`;
          });
          ticks.major.forEach(g => {
            const x = xForPct(g);
            svg += `<line x1="${x.toFixed(1)}" y1="${padT}" x2="${x.toFixed(1)}" y2="${bh - padB}" stroke="var(--grid-line)" />`;
          });
          if (!vis.length) {
            svg += `<text x="${padL + plotW / 2}" y="${padT + plotH / 2}" fill="var(--text-muted)" font-size="12" font-weight="700" text-anchor="middle">Alle Modelle ausgeblendet</text>`;
          } else {
            const x0 = xForPct(0);
            vis.forEach((e, idx) => {
              const y0 = padT + idx * rowH;
              PILLAR_META.forEach((p, pi) => {
                if (state.hiddenPillars.has(p.id)) return;
                const missing = (p.key === 'bidi' && !e.hasBidi) || (p.key === 'agentic' && !e.hasAgentic);
                const val = missing ? 0 : (e[p.key] || 0);
                const valPct = val / 100;
                const wBar = missing ? 0 : Math.max(2, xForPct(valPct) - x0);
                const visIdx = activeAxes.findIndex(a => a.id === p.id);
                const stepY = activeAxes.length ? Math.min(7.2, 42 / activeAxes.length) : 7.2;
                const by = y0 + 4 + (visIdx >= 0 ? visIdx : pi) * stepY;
                const titleVal = missing ? 'nicht gemessen' : fmtPct(val);
                const label = `#${e.rank} ${e.modelFamily} (${e.quant}) [${e.reasoning}]`;
                const tip = esc(`<strong>${esc(label)}</strong><br/>${p.name}: <strong>${titleVal}</strong><br/>Harmonic ${fmtPct(e.compHarm)} vs Arithm. ${fmtPct(e.compArith)}`);
                svg += `<rect x="${x0.toFixed(1)}" y="${by.toFixed(1)}" width="${wBar.toFixed(1)}" height="6.2" rx="2" fill="${p.color}" data-tip-custom="${tip}" style="cursor:help" />`;
              });
            });
          }
          svg += '</g>';

          // Fixed axes & left model labels
          svg += `<line x1="${padL}" y1="${padT}" x2="${padL}" y2="${bh - padB}" stroke="var(--border-strong)" />`;
          svg += `<line x1="${padL}" y1="${bh - padB}" x2="${bw - padR}" y2="${bh - padB}" stroke="var(--border-strong)" />`;
          ticks.major.forEach(g => {
            const x = xForPct(g);
            svg += `<line x1="${x.toFixed(1)}" y1="${bh - padB}" x2="${x.toFixed(1)}" y2="${bh - padB + 4}" stroke="var(--border-strong)" />`;
            svg += `<text x="${x.toFixed(1)}" y="${bh - 8}" fill="var(--text-dim)" font-size="10.2" text-anchor="middle">${fmtAxisNum(g, ticks.step)}%</text>`;
          });
          vis.forEach((e, idx) => {
            const y0 = padT + idx * rowH;
            const label = `#${e.rank} ${e.modelFamily} (${e.quant}) [${e.reasoning}]`;
            const gap = Math.max(0, e.compArith - e.compHarm);
            svg += `<circle cx="10" cy="${y0 + 15}" r="4" fill="${e.color}" />`;
            svg += `<text x="${padL - 8}" y="${y0 + 18}" fill="var(--text)" font-size="10.6" font-weight="600" text-anchor="end">${esc(label.length > 30 ? label.slice(0, 29) + '…' : label)}</text>`;
            svg += `<text x="${padL - 8}" y="${y0 + 32}" fill="var(--text-dim)" font-size="9.4" text-anchor="end">Harm ${fmtPct1(e.compHarm)} · Gap −${(gap / 100).toFixed(1)} pp</text>`;
          });
          svg += '</svg>';
          return svg;
        }
      };
    }

    function renderProfileCard(kind, targetBox, entries, isModal) {
      const pool = getChartPool(entries, 12);
      const vis = getVisibleFromPool(pool);
      const helpTopic = kind === 'radar' ? 'chart_radar' : 'chart_pillar_bars';
      const enlargeKey = kind === 'radar' ? 'radar' : 'pillar-bars';
      if (!isModal) {
        targetBox.classList.add('expandable');
        targetBox.dataset.helpTopic = helpTopic;
        targetBox.dataset.enlargeKey = enlargeKey;
      }

      if (kind === 'radar') {
        const titleHtml = isModal ? '' : `<div class="chart-title"><span class="chart-title-left">6-Säulen-Radar (${focusBadgeText(pool)}) ${helpBtn('chart_radar')}</span><span class="chart-actions">${expandBtn('Radar vergrößern')}</span></div><p class="chart-sub">Großes, rundes Sechseck = starker Allrounder; Dellen nach innen zeigen Schwachstellen.</p>`;
        const legHtml = buildModelLegendHtml(pool, e => `#${e.rank} ${e.displayName} [${e.reasoning}]`, vis.length < pool.length ? `<button type="button" class="btn btn-sm" data-show-all-models="1">Alle einblenden</button>` : '');
        targetBox.innerHTML = `${titleHtml}${makeZoomStageHtml('Mausrad = Skala zoomen')}${legHtml}`;
        mountInnerZoomChart(targetBox.querySelector('.xy-zoom-stage'), createRadarZoomSpec(pool, vis), {
          wheelAlwaysZooms: isModal,
          chartKey: (isModal ? 'modal-' : '') + 'radar'
        });
        bindModelLegendToggles(targetBox, pool);
      } else {
        const titleHtml = isModal ? '' : `<div class="chart-title"><span class="chart-title-left">Säulenvergleich &amp; Harmonic-Strafe (${focusBadgeText(pool)}) ${helpBtn('chart_pillar_bars')}</span><span class="chart-actions">${expandBtn('Säulenvergleich vergrößern')}</span></div><p class="chart-sub">Großer Gap (ab ~5 pp) zeigt, dass eine schwache Säule den Gesamtscore drückt.</p>`;
        const pillarChips = PILLAR_META.map(p => {
          const off = state.hiddenPillars.has(p.id);
          return `<button type="button" class="legend-toggle${off ? ' is-off' : ''}" data-pillar-toggle="${esc(p.id)}" title="Säule ein-/ausblenden"><span class="legend-dot" style="background:${p.color};border-color:${p.color}"></span><span>${esc(p.name)}</span></button>`;
        }).join('');
        const modelChips = buildModelLegendHtml(pool, e => `#${e.rank} ${e.modelFamily} [${e.reasoning}]`, vis.length < pool.length ? `<button type="button" class="btn btn-sm" data-show-all-models="1">Alle</button>` : '');
        targetBox.innerHTML = `${titleHtml}${makeZoomStageHtml('Mausrad = X-Zoom · Ziehen = Pan')}<div class="legend">${pillarChips}</div>${modelChips}`;
        mountInnerZoomChart(targetBox.querySelector('.xy-zoom-stage'), createPillarBarsZoomSpec(vis), {
          wheelAlwaysZooms: isModal,
          chartKey: (isModal ? 'modal-' : '') + 'pillarBars'
        });
        bindModelLegendToggles(targetBox, pool);
        targetBox.querySelectorAll('[data-pillar-toggle]').forEach(btn => {
          btn.addEventListener('click', ev => {
            ev.preventDefault(); ev.stopPropagation();
            const pid = btn.dataset.pillarToggle;
            if (state.hiddenPillars.has(pid)) state.hiddenPillars.delete(pid);
            else state.hiddenPillars.add(pid);
            rerenderAfterVisibilityChange();
          });
        });
      }
    }

    function renderProfilesSection(entries) {
      const elRadar = document.getElementById('radar-container');
      const elBars = document.getElementById('pillar-bars-container');
      if (!entries.length) {
        elRadar.classList.remove('expandable');
        elBars.classList.remove('expandable');
        elRadar.innerHTML = '<div class="empty-state">Keine Daten für Radar-Profil.</div>';
        elBars.innerHTML = '<div class="empty-state">Keine Daten für Säulenvergleich.</div>';
        ENLARGE_SPECS.delete('radar');
        ENLARGE_SPECS.delete('pillar-bars');
        return;
      }
      renderProfileCard('radar', elRadar, entries, false);
      renderProfileCard('pillar-bars', elBars, entries, false);
      ENLARGE_SPECS.set('radar', {
        title: '6-Säulen-Radar',
        sub: 'Mausrad zum radialen Zoomen · Klick auf Legende blendet Modelle ein/aus',
        helpTopic: 'chart_radar',
        render: target => renderProfileCard('radar', target, latestEntries, true)
      });
      ENLARGE_SPECS.set('pillar-bars', {
        title: 'Säulenvergleich & Harmonic-Strafe',
        sub: 'Mausrad = X-Zoom · Modellnamen links bleiben fixiert',
        helpTopic: 'chart_pillar_bars',
        render: target => renderProfileCard('pillar-bars', target, latestEntries, true)
      });
    }

    function renderRulerSection(entries) {
      const container = document.getElementById('ruler-charts-grid');
      const allWithRuler = entries.filter(e => e.rep && e.rep.rulerDiagnostics);
      if (!allWithRuler.length) {
        container.innerHTML = '<div class="empty-state">Keine RULER 32k–1M Daten in den gefilterten Runs vorhanden.</div>';
        ['ruler-a', 'ruler-b', 'ruler-c', 'ruler-d'].forEach(k => ENLARGE_SPECS.delete(k));
        return;
      }

      const rulerPool = getChartPool(allWithRuler, 12);
      const visRuler = getVisibleFromPool(rulerPool);
      if (!state.rulerFamilyRunId || !allWithRuler.some(e => e.rep.recordId === state.rulerFamilyRunId)) {
        state.rulerFamilyRunId = (visRuler[0] || allWithRuler[0]).rep.recordId;
      }

      const showAll = state.rulerView === 'all';
      container.className = showAll ? 'chart-grid-2' : '';

      const rulerFamOpts = () => {
        const counts = new Map();
        return allWithRuler.map(e => {
          const base = `${e.displayName} · ${e.backend} · ${e.kvCacheKey} [${e.reasoning}]`;
          counts.set(base, (counts.get(base) || 0) + 1);
          return { e, base };
        }).map(({ e, base }) => {
          const stamp = counts.get(base) > 1 ? ` · ${fmtRunShortTime(e.rep)}` : '';
          return `<option value="${esc(e.rep.recordId)}"${e.rep.recordId === state.rulerFamilyRunId ? ' selected' : ''}>#${e.rank} ${esc(base)}${esc(stamp)}</option>`;
        }).join('');
      };

      const renderRulerA = (box, isModal) => {
        if (!isModal) {
          box.className = 'chart-box expandable';
          box.dataset.helpTopic = 'chart_ruler_main';
          box.dataset.enlargeKey = 'ruler-a';
        }
        const titleHtml = isModal ? '' : `<div class="chart-title"><span class="chart-title-left">A. RULER Retention-Hauptkurve (${focusBadgeText(rulerPool)}) ${helpBtn('chart_ruler_main')}</span><span class="chart-actions">${expandBtn('RULER Hauptkurve vergrößern')}</span></div><p class="chart-sub">Oberhalb der 80%-Linie bleibt die KI verlässlich · Symbole: ● gemessen · ◇ Modell-Limit · △ Server-Cap.</p>`;
        const leg = buildModelLegendHtml(
          rulerPool,
          e => `#${e.rank} ${e.displayName} (${e.kvCacheKey} · ${e.reasoning} · Eff ${e.effCtxK}k)`,
          visRuler.length < rulerPool.length ? `<button type="button" class="btn btn-sm" data-show-all-models="1">Alle</button>` : ''
        );
        box.innerHTML = `${titleHtml}${makeZoomStageHtml('Mausrad = XY-Zoom · Ziehen = Pan')}${leg}`;

        const width = 620, height = 290, padL = 52, padR = 24, padT = 18, padB = 36;
        const plotW = width - padL - padR, plotH = height - padT - padB;
        const logMin = Math.log2(32768), logMax = Math.log2(1048576);
        const spec = {
          stateKey: 'rulerA',
          width, height, padL, padR, padT, padB,
          zoomAxes: 'xy',
          baseDomain: { xMin: logMin - 0.14, xMax: logMax + 0.14, yMin: -4, yMax: 104 },
          maxZoom: 20,
          formatReadout: (view, sc) => {
            if (sc <= 1.02) return 'Mausrad = XY-Zoom · Shift = nur X · Alt = nur Y';
            const kLo = Math.max(32, Math.round(Math.pow(2, view.xMin) / 1024));
            const kHi = Math.min(1024, Math.round(Math.pow(2, view.xMax) / 1024));
            const yLo = Math.max(0, Math.round(view.yMin));
            const yHi = Math.min(100, Math.round(view.yMax));
            return `${kLo}k–${kHi}k · ${yLo}–${yHi}% (${Math.round(sc * 100)}%)`;
          },
          renderSvg: (view, clipId) => {
            const spanX = Math.max(1e-6, view.xMax - view.xMin);
            const spanY = Math.max(1e-6, view.yMax - view.yMin);
            const xForLog = lg => padL + ((lg - view.xMin) / spanX) * plotW;
            const xForTok = t => xForLog(Math.log2(t));
            const yForPct = p => padT + (1 - (p - view.yMin) / spanY) * plotH;
            const yForBps = bps => yForPct((bps || 0) / 100);

            const yTicks = computeNiceTicks(Math.max(0, view.yMin), Math.min(100, view.yMax), 5);
            const xTickToks = computeNiceLog2ContextTicks(view.xMin, view.xMax, plotW);

            let svg = `<svg viewBox="0 0 ${width} ${height}" width="100%" style="max-width:${width}px;height:auto;">`;
            svg += `<defs><clipPath id="${clipId}"><rect x="${padL}" y="${padT}" width="${plotW}" height="${plotH}" /></clipPath><linearGradient id="${clipId}-grad" gradientUnits="userSpaceOnUse" x1="0" y1="${padT}" x2="0" y2="${padT + plotH}"><stop offset="0%" stop-color="${(visRuler[0] && visRuler[0].color) || PALETTE[0]}" stop-opacity="0.24"/><stop offset="100%" stop-color="${(visRuler[0] && visRuler[0].color) || PALETTE[0]}" stop-opacity="0.01"/></linearGradient></defs>`;

            svg += `<g clip-path="url(#${clipId})">`;
            const y100 = yForPct(100), y80 = yForPct(80);
            if (y80 > padT && y100 < padT + plotH) {
              const zy = Math.max(padT, y100), zh = Math.max(0, Math.min(padT + plotH, y80) - zy);
              svg += `<rect x="${padL}" y="${zy.toFixed(1)}" width="${plotW}" height="${zh.toFixed(1)}" fill="var(--green)" fill-opacity="0.06" />`;
            }
            yTicks.minor.forEach(v => {
              const y = yForPct(v);
              svg += `<line x1="${padL}" y1="${y.toFixed(1)}" x2="${padL + plotW}" y2="${y.toFixed(1)}" stroke="var(--grid-line-minor)" stroke-dasharray="2,3" />`;
            });
            yTicks.major.forEach(v => {
              const y = yForPct(v), is80 = Math.abs(v - 80) < 0.05;
              svg += `<line x1="${padL}" y1="${y.toFixed(1)}" x2="${padL + plotW}" y2="${y.toFixed(1)}" stroke="${is80 ? 'var(--amber)' : 'var(--grid-line)'}" ${is80 ? 'stroke-dasharray="5,4" stroke-width="1.5"' : ''} />`;
            });
            if (y80 >= padT && y80 <= padT + plotH && !yTicks.major.some(v => Math.abs(v - 80) < 0.05)) {
              svg += `<line x1="${padL}" y1="${y80.toFixed(1)}" x2="${padL + plotW}" y2="${y80.toFixed(1)}" stroke="var(--amber)" stroke-dasharray="5,4" stroke-width="1.5" />`;
            }
            xTickToks.forEach(t => {
              const x = xForTok(t);
              svg += `<line x1="${x.toFixed(1)}" y1="${padT}" x2="${x.toFixed(1)}" y2="${padT + plotH}" stroke="var(--grid-line)" />`;
            });

            if (!visRuler.length) {
              svg += `<text x="${padL + plotW / 2}" y="${padT + plotH / 2}" fill="var(--text-muted)" font-size="12" font-weight="700" text-anchor="middle">Alle Modelle ausgeblendet</text>`;
            } else {
              const yTopLim = yForPct(100), yBotLim = yForPct(0);
              visRuler.forEach((e, idx) => {
                const infoFor = t => (e.tierInfo && e.tierInfo[t]) ? e.tierInfo[t] : { kind: 'measured', score: e.tiers[t] || 0 };
                const pts = RULER_TIERS.filter(t => infoFor(t).kind === 'measured').map(t => ({ t, x: xForTok(t), y: yForBps(infoFor(t).score), score: infoFor(t).score }));
                if (pts.length >= 2) {
                  const pathD = monotoneSpline(pts, yTopLim, yBotLim);
                  if (idx === 0) {
                    const areaD = `${pathD} L${pts[pts.length - 1].x.toFixed(1)},${yBotLim.toFixed(1)} L${pts[0].x.toFixed(1)},${yBotLim.toFixed(1)} Z`;
                    svg += `<path d="${areaD}" fill="url(#${clipId}-grad)" />`;
                  }
                  svg += `<path d="${pathD}" fill="none" stroke="${e.color}" stroke-width="2.5" stroke-linecap="round" />`;
                }
                RULER_TIERS.forEach(t => {
                  const info = infoFor(t), cx = xForTok(t);
                  const stat = (e.rep.rulerDiagnostics.tiers || []).find(x => x.tierTokens === t);
                  if (info.kind === 'measured') {
                    const cy = yForBps(info.score);
                    const subTxt = stat ? `<br/>MK-NIAH: ${fmtPct1(stat.mkNiahBps)} · MV-HOP: ${fmtPct1(stat.mvHopBps)} · FREQ: ${fmtPct1(stat.freqAggBps)} · QA: ${fmtPct1(stat.qaSynthBps)}` : '';
                    const zoneTxt = info.score >= 8000 ? '✓ Über 80% — zuverlässig' : (info.score >= 6000 ? '⚠ Unter 80% — Vergesslichkeit' : '✗ Stark abgefallen');
                    const tip = esc(`<strong>${esc(e.displayName)} [${esc(e.reasoning)}] @ ${RULER_LABELS[t]}</strong><br/>Ø Score: <strong>${fmtPct(info.score)}</strong> (${zoneTxt})${subTxt}`);
                    svg += `<circle cx="${cx.toFixed(1)}" cy="${cy.toFixed(1)}" r="4.5" fill="${e.color}" stroke="var(--bg-card)" stroke-width="1.4" data-tip-custom="${tip}" style="cursor:help" />`;
                  } else if (info.kind === 'skipped_model') {
                    const cy = yForPct(4.5);
                    const dPts = `${cx.toFixed(1)},${(cy - 5.5).toFixed(1)} ${(cx + 5.5).toFixed(1)},${cy.toFixed(1)} ${cx.toFixed(1)},${(cy + 5.5).toFixed(1)} ${(cx - 5.5).toFixed(1)},${cy.toFixed(1)}`;
                    svg += `<polygon points="${dPts}" fill="var(--bg-card)" stroke="${e.color}" stroke-width="2" data-tip-custom="${esc(`<strong>${esc(e.displayName)} @ ${RULER_LABELS[t]}</strong><br/>Übersprungen (skipped_model): Modell-Limit n_ctx_train`)}" style="cursor:help" />`;
                  } else if (info.kind === 'skipped_server') {
                    const cy = yForPct(4.5);
                    const tPts = `${cx.toFixed(1)},${(cy - 5.5).toFixed(1)} ${(cx + 5.5).toFixed(1)},${(cy + 4.5).toFixed(1)} ${(cx - 5.5).toFixed(1)},${(cy + 4.5).toFixed(1)}`;
                    svg += `<polygon points="${tPts}" fill="var(--bg-card)" stroke="${e.color}" stroke-width="2" data-tip-custom="${esc(`<strong>${esc(e.displayName)} @ ${RULER_LABELS[t]}</strong><br/>Übersprungen (skipped_server): Server/VRAM-Deckel`)}" style="cursor:help" />`;
                  }
                });
                const ceiling = e.rep.rulerDiagnostics.effectiveMaxContextSize;
                if (ceiling && ceiling >= 32768 && ceiling <= 1048576) {
                  const cx = xForTok(ceiling);
                  svg += `<line x1="${cx.toFixed(1)}" y1="${padT}" x2="${cx.toFixed(1)}" y2="${padT + plotH}" stroke="${e.color}" stroke-dasharray="3,3" opacity="0.65" />`;
                }
              });
            }
            svg += '</g>';

            // Fixed Axes & Dynamic Labels outside ClipPath
            svg += `<line x1="${padL}" y1="${padT}" x2="${padL}" y2="${padT + plotH}" stroke="var(--border-strong)" />`;
            svg += `<line x1="${padL}" y1="${padT + plotH}" x2="${padL + plotW}" y2="${padT + plotH}" stroke="var(--border-strong)" />`;
            yTicks.major.forEach(v => {
              const y = yForPct(v), is80 = Math.abs(v - 80) < 0.05;
              svg += `<line x1="${padL - 4}" y1="${y.toFixed(1)}" x2="${padL}" y2="${y.toFixed(1)}" stroke="var(--border-strong)" />`;
              svg += `<text x="${padL - 8}" y="${(y + 4).toFixed(1)}" fill="${is80 ? 'var(--amber)' : 'var(--text-muted)'}" font-size="10.2" text-anchor="end">${fmtAxisNum(v, yTicks.step)}%</text>`;
            });
            xTickToks.forEach(t => {
              const x = xForTok(t);
              svg += `<line x1="${x.toFixed(1)}" y1="${padT + plotH}" x2="${x.toFixed(1)}" y2="${padT + plotH + 4}" stroke="var(--border-strong)" />`;
              svg += `<text x="${x.toFixed(1)}" y="${height - 13}" fill="var(--text-muted)" font-size="10.5" font-weight="600" text-anchor="middle">${fmtCtxLabel(t)}</text>`;
            });
            svg += '</svg>';
            return svg;
          }
        };
        mountInnerZoomChart(box.querySelector('.xy-zoom-stage'), spec, {
          wheelAlwaysZooms: isModal,
          chartKey: (isModal ? 'modal-' : '') + 'rulerA'
        });
        bindModelLegendToggles(box, rulerPool);
      };

      const renderRulerB = (box, isModal) => {
        if (!isModal) {
          box.className = 'chart-box expandable';
          box.dataset.helpTopic = 'chart_ruler_families';
          box.dataset.enlargeKey = 'ruler-b';
        }
        const selEntry = allWithRuler.find(e => e.rep.recordId === state.rulerFamilyRunId) || allWithRuler[0];
        const rd = selEntry.rep.rulerDiagnostics;
        const famDefs = [
          { key: 'mkNiahBps', label: 'MK-NIAH (Needle)', color: '#38bdf8' },
          { key: 'mvHopBps', label: 'MV-HOP (Hopping)', color: '#10b981' },
          { key: 'freqAggBps', label: 'FREQ-AGG (Zählen)', color: '#f59e0b' },
          { key: 'qaSynthBps', label: 'QA-SYNTH (Synthese)', color: '#f43f5e' }
        ];
        const execTiers = RULER_TIERS.map(t => (rd.tiers || []).find(x => x.tierTokens === t)).filter(x => x && x.executedCount > 0);
        const selHtml = `<select class="ruler-fam-sel" style="width:auto;max-width:250px;padding:3px 7px;font-size:0.75rem">${rulerFamOpts()}</select>`;
        const headHtml = isModal
          ? `<div style="display:flex;justify-content:space-between;align-items:center;gap:8px;margin-bottom:8px;"><span style="font-size:0.79rem;color:var(--text-muted)">Konfiguration wählen:</span>${selHtml}</div>`
          : `<div class="chart-title"><span class="chart-title-left">B. 4-Familien-Detailkurven ${helpBtn('chart_ruler_families')}</span><span class="chart-actions">${selHtml}${expandBtn('4-Familien-Kurven vergrößern')}</span></div><p class="chart-sub">Zeigt für den gewählten Lauf, welche Gedächtnisfähigkeit zuerst nachgibt.</p>`;
        const legHtml = `<div class="legend">${famDefs.map(f => {
          const off = state.hiddenRulerFamilies.has(f.key);
          return `<button type="button" class="legend-toggle${off ? ' is-off' : ''}" data-rfam="${f.key}" title="Familie ein-/ausblenden"><span class="legend-dot" style="background:${f.color};border-color:${f.color}"></span><span>${esc(f.label)}</span></button>`;
        }).join('')}</div>`;
        box.innerHTML = `${headHtml}${makeZoomStageHtml('Mausrad = XY-Zoom · Ziehen = Pan')}${legHtml}`;

        const width = 620, height = 270, padL = 52, padR = 24, padT = 18, padB = 36;
        const plotW = width - padL - padR, plotH = height - padT - padB;
        const logMin = Math.log2(32768), logMax = Math.log2(1048576);
        const spec = {
          stateKey: 'rulerB',
          width, height, padL, padR, padT, padB,
          zoomAxes: 'xy',
          baseDomain: { xMin: logMin - 0.14, xMax: logMax + 0.14, yMin: -4, yMax: 104 },
          maxZoom: 20,
          formatReadout: (view, sc) => sc > 1.02 ? `${Math.max(32, Math.round(Math.pow(2, view.xMin) / 1024))}k–${Math.min(1024, Math.round(Math.pow(2, view.xMax) / 1024))}k · ${Math.max(0, Math.round(view.yMin))}–${Math.min(100, Math.round(view.yMax))}% (${Math.round(sc * 100)}%)` : 'Mausrad = XY-Zoom · Ziehen = Pan',
          renderSvg: (view, clipId) => {
            const spanX = Math.max(1e-6, view.xMax - view.xMin);
            const spanY = Math.max(1e-6, view.yMax - view.yMin);
            const xForTok = t => padL + ((Math.log2(t) - view.xMin) / spanX) * plotW;
            const yForPct = p => padT + (1 - (p - view.yMin) / spanY) * plotH;
            const yForBps = bps => yForPct((bps || 0) / 100);
            const yTicks = computeNiceTicks(Math.max(0, view.yMin), Math.min(100, view.yMax), 5);
            const xTickToks = computeNiceLog2ContextTicks(view.xMin, view.xMax, plotW);

            let svg = `<svg viewBox="0 0 ${width} ${height}" width="100%" style="max-width:${width}px;height:auto;">`;
            svg += `<defs><clipPath id="${clipId}"><rect x="${padL}" y="${padT}" width="${plotW}" height="${plotH}" /></clipPath></defs>`;
            svg += `<g clip-path="url(#${clipId})">`;
            yTicks.minor.forEach(v => svg += `<line x1="${padL}" y1="${yForPct(v).toFixed(1)}" x2="${padL + plotW}" y2="${yForPct(v).toFixed(1)}" stroke="var(--grid-line-minor)" stroke-dasharray="2,3" />`);
            yTicks.major.forEach(v => svg += `<line x1="${padL}" y1="${yForPct(v).toFixed(1)}" x2="${padL + plotW}" y2="${yForPct(v).toFixed(1)}" stroke="var(--grid-line)" />`);
            xTickToks.forEach(t => svg += `<line x1="${xForTok(t).toFixed(1)}" y1="${padT}" x2="${xForTok(t).toFixed(1)}" y2="${padT + plotH}" stroke="var(--grid-line)" />`);

            const activeFams = famDefs.filter(f => !state.hiddenRulerFamilies.has(f.key));
            if (!activeFams.length) {
              svg += `<text x="${padL + plotW / 2}" y="${padT + plotH / 2}" fill="var(--text-muted)" font-size="12" font-weight="700" text-anchor="middle">Alle Familien ausgeblendet</text>`;
            } else {
              const yTopLim = yForPct(100), yBotLim = yForPct(0);
              activeFams.forEach(f => {
                const pts = execTiers.map(st => ({ x: xForTok(st.tierTokens), y: yForBps(st[f.key] || 0), t: st.tierTokens, v: st[f.key] || 0 }));
                if (pts.length >= 2) {
                  svg += `<path d="${monotoneSpline(pts, yTopLim, yBotLim)}" fill="none" stroke="${f.color}" stroke-width="2.3" />`;
                }
                pts.forEach(p => {
                  const tip = esc(`<strong>${f.label} @ ${RULER_LABELS[p.t]}</strong><br/>Score: <strong>${fmtPct(p.v)}</strong>`);
                  svg += `<circle cx="${p.x.toFixed(1)}" cy="${p.y.toFixed(1)}" r="4.2" fill="${f.color}" stroke="var(--bg-card)" stroke-width="1.3" data-tip-custom="${tip}" style="cursor:help" />`;
                });
              });
            }
            svg += '</g>';

            svg += `<line x1="${padL}" y1="${padT}" x2="${padL}" y2="${padT + plotH}" stroke="var(--border-strong)" />`;
            svg += `<line x1="${padL}" y1="${padT + plotH}" x2="${padL + plotW}" y2="${padT + plotH}" stroke="var(--border-strong)" />`;
            yTicks.major.forEach(v => {
              const y = yForPct(v);
              svg += `<line x1="${padL - 4}" y1="${y.toFixed(1)}" x2="${padL}" y2="${y.toFixed(1)}" stroke="var(--border-strong)" />`;
              svg += `<text x="${padL - 8}" y="${(y + 4).toFixed(1)}" fill="var(--text-muted)" font-size="10.2" text-anchor="end">${fmtAxisNum(v, yTicks.step)}%</text>`;
            });
            xTickToks.forEach(t => {
              const x = xForTok(t);
              svg += `<line x1="${x.toFixed(1)}" y1="${padT + plotH}" x2="${x.toFixed(1)}" y2="${padT + plotH + 4}" stroke="var(--border-strong)" />`;
              svg += `<text x="${x.toFixed(1)}" y="${height - 13}" fill="var(--text-muted)" font-size="10.5" font-weight="600" text-anchor="middle">${fmtCtxLabel(t)}</text>`;
            });
            svg += '</svg>';
            return svg;
          }
        };
        mountInnerZoomChart(box.querySelector('.xy-zoom-stage'), spec, {
          wheelAlwaysZooms: isModal,
          chartKey: (isModal ? 'modal-' : '') + 'rulerB'
        });
        const selEl = box.querySelector('.ruler-fam-sel');
        if (selEl) {
          selEl.addEventListener('mousedown', ev => ev.stopPropagation());
          selEl.addEventListener('click', ev => ev.stopPropagation());
          selEl.addEventListener('change', () => {
            state.rulerFamilyRunId = selEl.value;
            renderRulerSection(latestEntries);
            refreshActiveEnlargeModal();
          });
        }
        box.querySelectorAll('[data-rfam]').forEach(btn => {
          btn.addEventListener('click', ev => {
            ev.preventDefault(); ev.stopPropagation();
            const k = btn.dataset.rfam;
            if (state.hiddenRulerFamilies.has(k)) state.hiddenRulerFamilies.delete(k);
            else state.hiddenRulerFamilies.add(k);
            renderRulerSection(latestEntries);
            refreshActiveEnlargeModal();
          });
        });
      };

      const renderRulerC = (box, isModal) => {
        if (!isModal) {
          box.className = 'chart-box expandable';
          box.dataset.helpTopic = 'chart_ruler_depth';
          box.dataset.enlargeKey = 'ruler-c';
        }
        const titleHtml = isModal ? '' : `<div class="chart-title"><span class="chart-title-left">C. Lost-in-the-Middle Tiefenkurve (${focusBadgeText(rulerPool)}) ${helpBtn('chart_ruler_depth')}</span><span class="chart-actions">${expandBtn('Tiefenkurve vergrößern')}</span></div><p class="chart-sub">Hängt die Kurve bei Q2/Q3 durch („U-Form“), vergisst die KI Infos aus der Mitte langer Dokumente.</p>`;
        const leg = buildModelLegendHtml(
          rulerPool,
          e => `#${e.rank} ${e.displayName} [${e.reasoning}]`,
          visRuler.length < rulerPool.length ? `<button type="button" class="btn btn-sm" data-show-all-models="1">Alle</button>` : ''
        );
        box.innerHTML = `${titleHtml}${makeZoomStageHtml('Mausrad = XY-Zoom · Ziehen = Pan')}${leg}`;

        const width = 620, height = 250, padL = 52, padR = 24, padT = 18, padB = 34;
        const plotW = width - padL - padR, plotH = height - padT - padB;
        const qLabels = ['Q1 (0–25%)', 'Q2 (25–50%)', 'Q3 (50–75%)', 'Q4 (75–100%)'];
        const spec = {
          stateKey: 'rulerC',
          width, height, padL, padR, padT, padB,
          zoomAxes: 'xy',
          baseDomain: { xMin: -0.22, xMax: 3.22, yMin: -4, yMax: 104 },
          maxZoom: 16,
          formatReadout: (view, sc) => sc > 1.02 ? `Y ${Math.max(0, Math.round(view.yMin))}–${Math.min(100, Math.round(view.yMax))}% · ${Math.round(sc * 100)}%` : 'Mausrad = XY-Zoom · Ziehen = Pan',
          renderSvg: (view, clipId) => {
            const spanX = Math.max(1e-6, view.xMax - view.xMin);
            const spanY = Math.max(1e-6, view.yMax - view.yMin);
            const xForQ = i => padL + ((i - view.xMin) / spanX) * plotW;
            const yForPct = p => padT + (1 - (p - view.yMin) / spanY) * plotH;
            const yForBps = bps => yForPct((bps || 0) / 100);
            const yTicks = computeNiceTicks(Math.max(0, view.yMin), Math.min(100, view.yMax), 5);

            let svg = `<svg viewBox="0 0 ${width} ${height}" width="100%" style="max-width:${width}px;height:auto;">`;
            svg += `<defs><clipPath id="${clipId}"><rect x="${padL}" y="${padT}" width="${plotW}" height="${plotH}" /></clipPath></defs>`;
            svg += `<g clip-path="url(#${clipId})">`;
            yTicks.minor.forEach(v => svg += `<line x1="${padL}" y1="${yForPct(v).toFixed(1)}" x2="${padL + plotW}" y2="${yForPct(v).toFixed(1)}" stroke="var(--grid-line-minor)" stroke-dasharray="2,3" />`);
            yTicks.major.forEach(v => svg += `<line x1="${padL}" y1="${yForPct(v).toFixed(1)}" x2="${padL + plotW}" y2="${yForPct(v).toFixed(1)}" stroke="var(--grid-line)" />`);
            qLabels.forEach((_, i) => svg += `<line x1="${xForQ(i).toFixed(1)}" y1="${padT}" x2="${xForQ(i).toFixed(1)}" y2="${padT + plotH}" stroke="var(--grid-line)" />`);

            if (!visRuler.length) {
              svg += `<text x="${padL + plotW / 2}" y="${padT + plotH / 2}" fill="var(--text-muted)" font-size="12" font-weight="700" text-anchor="middle">Alle Modelle ausgeblendet</text>`;
            } else {
              const yTopLim = yForPct(100), yBotLim = yForPct(0);
              visRuler.forEach(e => {
                const dq = e.rep.rulerDiagnostics.depthQuartilesBps || [0, 0, 0, 0];
                const pts = dq.map((v, i) => ({ x: xForQ(i), y: yForBps(v), v, q: qLabels[i] }));
                svg += `<path d="${monotoneSpline(pts, yTopLim, yBotLim)}" fill="none" stroke="${e.color}" stroke-width="2.2" />`;
                pts.forEach(p => {
                  svg += `<circle cx="${p.x.toFixed(1)}" cy="${p.y.toFixed(1)}" r="4.2" fill="${e.color}" stroke="var(--bg-card)" stroke-width="1.2" data-tip-custom="${esc(`<strong>${esc(e.displayName)} [${esc(e.reasoning)}]</strong><br/>${p.q}: <strong>${fmtPct(p.v)}</strong>`)}" style="cursor:help" />`;
                });
              });
            }
            svg += '</g>';

            svg += `<line x1="${padL}" y1="${padT}" x2="${padL}" y2="${padT + plotH}" stroke="var(--border-strong)" />`;
            svg += `<line x1="${padL}" y1="${padT + plotH}" x2="${padL + plotW}" y2="${padT + plotH}" stroke="var(--border-strong)" />`;
            yTicks.major.forEach(v => {
              const y = yForPct(v);
              svg += `<line x1="${padL - 4}" y1="${y.toFixed(1)}" x2="${padL}" y2="${y.toFixed(1)}" stroke="var(--border-strong)" />`;
              svg += `<text x="${padL - 8}" y="${(y + 4).toFixed(1)}" fill="var(--text-muted)" font-size="10.2" text-anchor="end">${fmtAxisNum(v, yTicks.step)}%</text>`;
            });
            qLabels.forEach((ql, i) => {
              const x = xForQ(i);
              if (x >= padL - 2 && x <= padL + plotW + 2) {
                svg += `<line x1="${x.toFixed(1)}" y1="${padT + plotH}" x2="${x.toFixed(1)}" y2="${padT + plotH + 4}" stroke="var(--border-strong)" />`;
                svg += `<text x="${x.toFixed(1)}" y="${height - 12}" fill="var(--text-muted)" font-size="10.2" text-anchor="middle">${ql}</text>`;
              }
            });
            svg += '</svg>';
            return svg;
          }
        };
        mountInnerZoomChart(box.querySelector('.xy-zoom-stage'), spec, {
          wheelAlwaysZooms: isModal,
          chartKey: (isModal ? 'modal-' : '') + 'rulerC'
        });
        bindModelLegendToggles(box, rulerPool);
      };

      const renderRulerD = (box, isModal) => {
        if (!isModal) {
          box.className = 'chart-box expandable';
          box.dataset.helpTopic = 'chart_ruler_speed';
          box.dataset.enlargeKey = 'ruler-d';
        }
        const scaleSrc = visRuler.length ? visRuler : allWithRuler;
        let maxGen = 20, maxPref = 200;
        scaleSrc.forEach(e => (e.rep.rulerDiagnostics.tiers || []).forEach(st => {
          if (st.meanGenTokPerSec > maxGen) maxGen = st.meanGenTokPerSec;
          if (st.meanPrefillTokPerSec > maxPref) maxPref = st.meanPrefillTokPerSec;
        }));
        maxGen = Math.ceil(maxGen * 1.15);
        maxPref = Math.ceil(maxPref * 1.15);

        const titleHtml = isModal ? '' : `<div class="chart-title"><span class="chart-title-left">D. Durchsatz-Kurven (Gen &amp; Prefill tok/s · ${focusBadgeText(rulerPool)}) ${helpBtn('chart_ruler_speed')}</span><span class="chart-actions">${expandBtn('Durchsatz-Kurven vergrößern')}</span></div><p class="chart-sub">Links = Antwort-Schreibtempo (Gen) · Rechts = Prompt-Lesetempo (Prefill).</p>`;
        const metricToggleHtml = `<div class="legend" style="margin-bottom:4px"><button type="button" class="legend-toggle${state.showRulerGen ? '' : ' is-off'}" data-rmetric="gen"><span class="legend-dot" style="background:var(--accent);border-color:var(--accent)"></span><span>Gen tok/s (—)</span></button><button type="button" class="legend-toggle${state.showRulerPrefill ? '' : ' is-off'}" data-rmetric="pref"><span class="legend-dot" style="background:var(--amber);border-color:var(--amber)"></span><span>Prefill tok/s (--)</span></button></div>`;
        const leg = buildModelLegendHtml(
          rulerPool,
          e => `#${e.rank} ${e.displayName} [${e.reasoning}]`,
          visRuler.length < rulerPool.length ? `<button type="button" class="btn btn-sm" data-show-all-models="1">Alle</button>` : ''
        );
        box.innerHTML = `${titleHtml}${makeZoomStageHtml('Mausrad = XY-Zoom · Ziehen = Pan')}${metricToggleHtml}${leg}`;

        const width = 620, height = 250, padL = 56, padR = 58, padT = 22, padB = 34;
        const plotW = width - padL - padR, plotH = height - padT - padB;
        const logMin = Math.log2(32768), logMax = Math.log2(1048576);
        const spec = {
          stateKey: 'rulerD',
          width, height, padL, padR, padT, padB,
          zoomAxes: 'xy',
          baseDomain: { xMin: logMin - 0.14, xMax: logMax + 0.14, yMin: -0.04, yMax: 1.04 },
          maxZoom: 20,
          formatReadout: (view, sc) => {
            if (sc <= 1.02) return 'Mausrad = XY-Zoom · Ziehen = Pan';
            const kLo = Math.max(32, Math.round(Math.pow(2, view.xMin) / 1024));
            const kHi = Math.min(1024, Math.round(Math.pow(2, view.xMax) / 1024));
            const gLo = Math.max(0, Math.round(view.yMin * maxGen));
            const gHi = Math.min(maxGen, Math.round(view.yMax * maxGen));
            return `${kLo}k–${kHi}k · Gen ${gLo}–${gHi} tok/s (${Math.round(sc * 100)}%)`;
          },
          renderSvg: (view, clipId) => {
            const spanX = Math.max(1e-6, view.xMax - view.xMin);
            const spanY = Math.max(1e-6, view.yMax - view.yMin);
            const xForTok = t => padL + ((Math.log2(t) - view.xMin) / spanX) * plotW;
            const yForNorm = n => padT + (1 - (n - view.yMin) / spanY) * plotH;
            const yMinN = Math.max(0, view.yMin), yMaxN = Math.min(1, view.yMax);
            const genTicks = computeNiceTicks(yMinN * maxGen, yMaxN * maxGen, 4);
            const prefTicks = computeNiceTicks(yMinN * maxPref, yMaxN * maxPref, 4);
            const xTickToks = computeNiceLog2ContextTicks(view.xMin, view.xMax, plotW);

            let svg = `<svg viewBox="0 0 ${width} ${height}" width="100%" style="max-width:${width}px;height:auto;">`;
            svg += `<defs><clipPath id="${clipId}"><rect x="${padL}" y="${padT}" width="${plotW}" height="${plotH}" /></clipPath></defs>`;
            svg += `<g clip-path="url(#${clipId})">`;
            genTicks.minor.forEach(g => svg += `<line x1="${padL}" y1="${yForNorm(g / maxGen).toFixed(1)}" x2="${padL + plotW}" y2="${yForNorm(g / maxGen).toFixed(1)}" stroke="var(--grid-line-minor)" stroke-dasharray="2,3" />`);
            genTicks.major.forEach(g => svg += `<line x1="${padL}" y1="${yForNorm(g / maxGen).toFixed(1)}" x2="${padL + plotW}" y2="${yForNorm(g / maxGen).toFixed(1)}" stroke="var(--grid-line)" />`);
            xTickToks.forEach(t => svg += `<line x1="${xForTok(t).toFixed(1)}" y1="${padT}" x2="${xForTok(t).toFixed(1)}" y2="${padT + plotH}" stroke="var(--grid-line)" />`);

            if (!visRuler.length || (!state.showRulerGen && !state.showRulerPrefill)) {
              svg += `<text x="${padL + plotW / 2}" y="${padT + plotH / 2}" fill="var(--text-muted)" font-size="12" font-weight="700" text-anchor="middle">Keine aktiven Kurven</text>`;
            } else {
              const yTopLim = yForNorm(1), yBotLim = yForNorm(0);
              visRuler.forEach(e => {
                const tiers = (e.rep.rulerDiagnostics.tiers || []).filter(st => st.executedCount > 0);
                if (state.showRulerGen) {
                  const genPts = tiers.filter(st => st.meanGenTokPerSec > 0).map(st => ({ x: xForTok(st.tierTokens), y: yForNorm(st.meanGenTokPerSec / maxGen), t: st.tierTokens, v: st.meanGenTokPerSec }));
                  if (genPts.length >= 2) svg += `<path d="${monotoneSpline(genPts, yTopLim, yBotLim)}" fill="none" stroke="${e.color}" stroke-width="2.3" />`;
                  genPts.forEach(p => svg += `<circle cx="${p.x.toFixed(1)}" cy="${p.y.toFixed(1)}" r="4" fill="${e.color}" data-tip-custom="${esc(`<strong>${esc(e.displayName)} @ ${RULER_LABELS[p.t]}</strong><br/>Generation: <strong>${p.v.toFixed(1)} tok/s</strong>`)}" style="cursor:help" />`);
                }
                if (state.showRulerPrefill) {
                  const prefPts = tiers.filter(st => st.meanPrefillTokPerSec > 0).map(st => ({ x: xForTok(st.tierTokens), y: yForNorm(st.meanPrefillTokPerSec / maxPref), t: st.tierTokens, v: st.meanPrefillTokPerSec }));
                  if (prefPts.length >= 2) svg += `<path d="${monotoneSpline(prefPts, yTopLim, yBotLim)}" fill="none" stroke="${e.color}" stroke-width="1.6" stroke-dasharray="4,3" opacity="0.78" />`;
                  prefPts.forEach(p => svg += `<rect x="${(p.x - 3).toFixed(1)}" y="${(p.y - 3).toFixed(1)}" width="6" height="6" fill="var(--bg-card)" stroke="${e.color}" stroke-width="1.8" data-tip-custom="${esc(`<strong>${esc(e.displayName)} @ ${RULER_LABELS[p.t]}</strong><br/>Prefill (Prompt): <strong>${p.v.toFixed(0)} tok/s</strong>`)}" style="cursor:help" />`);
                }
              });
            }
            svg += '</g>';

            svg += `<line x1="${padL}" y1="${padT}" x2="${padL}" y2="${padT + plotH}" stroke="var(--border-strong)" />`;
            svg += `<line x1="${padL + plotW}" y1="${padT}" x2="${padL + plotW}" y2="${padT + plotH}" stroke="var(--border-strong)" />`;
            svg += `<line x1="${padL}" y1="${padT + plotH}" x2="${padL + plotW}" y2="${padT + plotH}" stroke="var(--border-strong)" />`;
            svg += `<text x="${padL - 4}" y="12" fill="var(--accent)" font-size="9.5" font-weight="700" text-anchor="end">Gen</text>`;
            svg += `<text x="${padL + plotW + 4}" y="12" fill="var(--amber)" font-size="9.5" font-weight="700" text-anchor="start">Prefill</text>`;

            genTicks.major.forEach(g => {
              const y = yForNorm(g / maxGen);
              svg += `<line x1="${padL - 4}" y1="${y.toFixed(1)}" x2="${padL}" y2="${y.toFixed(1)}" stroke="var(--accent)" />`;
              svg += `<text x="${padL - 7}" y="${(y + 4).toFixed(1)}" fill="var(--accent)" font-size="9.8" text-anchor="end">${fmtAxisNum(g, genTicks.step)}</text>`;
            });
            prefTicks.major.forEach(p => {
              const y = yForNorm(p / maxPref);
              svg += `<line x1="${padL + plotW}" y1="${y.toFixed(1)}" x2="${padL + plotW + 4}" y2="${y.toFixed(1)}" stroke="var(--amber)" />`;
              svg += `<text x="${padL + plotW + 7}" y="${(y + 4).toFixed(1)}" fill="var(--amber)" font-size="9.8" text-anchor="start">${fmtAxisNum(p, prefTicks.step)}</text>`;
            });
            xTickToks.forEach(t => {
              const x = xForTok(t);
              svg += `<line x1="${x.toFixed(1)}" y1="${padT + plotH}" x2="${x.toFixed(1)}" y2="${padT + plotH + 4}" stroke="var(--border-strong)" />`;
              svg += `<text x="${x.toFixed(1)}" y="${height - 12}" fill="var(--text-muted)" font-size="10.2" text-anchor="middle">${fmtCtxLabel(t)}</text>`;
            });
            svg += '</svg>';
            return svg;
          }
        };
        mountInnerZoomChart(box.querySelector('.xy-zoom-stage'), spec, {
          wheelAlwaysZooms: isModal,
          chartKey: (isModal ? 'modal-' : '') + 'rulerD'
        });
        bindModelLegendToggles(box, rulerPool);
        box.querySelectorAll('[data-rmetric]').forEach(btn => {
          btn.addEventListener('click', ev => {
            ev.preventDefault(); ev.stopPropagation();
            if (btn.dataset.rmetric === 'gen') state.showRulerGen = !state.showRulerGen;
            else state.showRulerPrefill = !state.showRulerPrefill;
            renderRulerSection(latestEntries);
            refreshActiveEnlargeModal();
          });
        });
      };

      container.innerHTML = '';
      if (showAll || state.rulerView === 'retention') {
        const b = document.createElement('div');
        container.appendChild(b);
        renderRulerA(b, false);
      }
      if (showAll || state.rulerView === 'families') {
        const b = document.createElement('div');
        container.appendChild(b);
        renderRulerB(b, false);
      }
      if (showAll || state.rulerView === 'depth') {
        const b = document.createElement('div');
        container.appendChild(b);
        renderRulerC(b, false);
      }
      if (showAll || state.rulerView === 'speed') {
        const b = document.createElement('div');
        container.appendChild(b);
        renderRulerD(b, false);
      }

      ENLARGE_SPECS.set('ruler-a', {
        title: 'A. RULER Retention-Hauptkurve (32k → 1M)',
        sub: 'Mausrad = XY-Zoom · Achsen bleiben fix & Skalenwerte aktualisieren sich · Legende klickbar',
        helpTopic: 'chart_ruler_main',
        render: target => renderRulerA(target, true)
      });
      ENLARGE_SPECS.set('ruler-b', {
        title: 'B. RULER 4-Familien-Detailkurven',
        sub: 'Mausrad = XY-Zoom · Konfiguration & Aufgabenfamilien direkt umschaltbar',
        helpTopic: 'chart_ruler_families',
        render: target => renderRulerB(target, true)
      });
      ENLARGE_SPECS.set('ruler-c', {
        title: 'C. Lost-in-the-Middle Tiefenkurve (Q1–Q4)',
        sub: 'Mausrad = XY-Zoom · Achsen bleiben fix & Modelle einzeln umschaltbar',
        helpTopic: 'chart_ruler_depth',
        render: target => renderRulerC(target, true)
      });
      ENLARGE_SPECS.set('ruler-d', {
        title: 'D. Durchsatz-Kurven über Kontext (Gen & Prefill tok/s)',
        sub: 'Mausrad = XY-Zoom · Linke (Gen) und rechte (Prefill) Achse skalieren synchron mit',
        helpTopic: 'chart_ruler_speed',
        render: target => renderRulerD(target, true)
      });
    }

    function renderReasoningSection(entries) {
      // 4A. Speed vs Harmonic Scatter
      const elSpeed = document.getElementById('speed-frontier-container');
      const allSpeedPts = entries.filter(e => e.meanGen > 0);
      const renderSpeedScatterCard = (box, isModal) => {
        if (!isModal) {
          box.classList.add('expandable');
          box.dataset.helpTopic = 'chart_speed_scatter';
          box.dataset.enlargeKey = 'speed-scatter';
        }
        const legendPool = getChartPool(allSpeedPts, 12);
        const visPts = allSpeedPts.filter(e => !state.hiddenChartKeys.has(e.groupKey));
        const scaleSrc = visPts.length ? visPts : allSpeedPts;
        const maxGen = Math.max(20, Math.ceil(Math.max(...scaleSrc.map(e => e.meanGen)) * 1.14));
        const maxThink = Math.max(100, ...scaleSrc.map(e => e.meanThink || 0));
        const hasPins = state.pinnedKeys.size > 0 && visPts.some(e => state.pinnedKeys.has(e.groupKey));
        const fastest = visPts.length ? [...visPts].sort((a, b) => b.meanGen - a.meanGen)[0] : null;
        const highlightSet = new Set(
          hasPins
            ? visPts.filter(e => state.pinnedKeys.has(e.groupKey)).map(e => e.groupKey)
            : visPts.slice(0, 10).map(e => e.groupKey)
        );
        if (fastest) highlightSet.add(fastest.groupKey);
        const dense = visPts.length > 16;

        const titleHtml = isModal ? '' : `<div class="chart-title"><span class="chart-title-left">Speed vs. Qualität Scatter (${visPts.length}/${allSpeedPts.length} Punkte) ${helpBtn('chart_speed_scatter')}</span><span class="chart-actions">${expandBtn('Speed-Scatter vergrößern')}</span></div><p class="chart-sub">Oben rechts = schnell &amp; schlau · Blasengröße = Think-Tokens · Zoom entzerrt Cluster &amp; zeigt Labels.</p>`;
        const legHtml = buildModelLegendHtml(
          legendPool,
          e => `#${e.rank} ${e.modelFamily} [${e.reasoning}]`,
          visPts.length < allSpeedPts.length ? `<button type="button" class="btn btn-sm" data-show-all-models="1">Alle einblenden</button>` : ''
        );
        box.innerHTML = `${titleHtml}${makeZoomStageHtml('Mausrad = XY-Zoom · Ziehen = Pan')}${legHtml}`;

        const w = 520, h = 256, padL = 52, padR = 22, padT = 18, padB = 38;
        const pw = w - padL - padR, ph = h - padT - padB;
        const spec = {
          stateKey: 'speedScatter',
          width: w, height: h, padL, padR, padT, padB,
          zoomAxes: 'xy',
          baseDomain: { xMin: -maxGen * 0.04, xMax: maxGen * 1.04, yMin: -4, yMax: 104 },
          maxZoom: 20,
          formatReadout: (view, sc) => sc > 1.02 ? `${Math.max(0, Math.round(view.xMin))}–${Math.round(view.xMax)} tok/s · ${Math.max(0, Math.round(view.yMin))}–${Math.min(100, Math.round(view.yMax))}% (${Math.round(sc * 100)}%)` : 'Mausrad = XY-Zoom · Ziehen = Pan',
          renderSvg: (view, clipId) => {
            const spanX = Math.max(1e-6, view.xMax - view.xMin);
            const spanY = Math.max(1e-6, view.yMax - view.yMin);
            const sc = Math.max((maxGen * 1.08) / spanX, 108 / spanY);
            const xFor = g => padL + ((g - view.xMin) / spanX) * pw;
            const yForPct = p => padT + (1 - (p - view.yMin) / spanY) * ph;
            const yForBps = bps => yForPct((bps || 0) / 100);
            const xTicks = computeNiceTicks(Math.max(0, view.xMin), view.xMax, 5);
            const yTicks = computeNiceTicks(Math.max(0, view.yMin), Math.min(100, view.yMax), 5);

            let svg = `<svg viewBox="0 0 ${w} ${h}" width="100%" style="max-width:${w}px;height:auto;">`;
            svg += `<defs><clipPath id="${clipId}"><rect x="${padL}" y="${padT}" width="${pw}" height="${ph}" /></clipPath></defs>`;
            svg += `<g clip-path="url(#${clipId})">`;
            yTicks.minor.forEach(v => svg += `<line x1="${padL}" y1="${yForPct(v).toFixed(1)}" x2="${padL + pw}" y2="${yForPct(v).toFixed(1)}" stroke="var(--grid-line-minor)" stroke-dasharray="2,3" />`);
            xTicks.minor.forEach(v => svg += `<line x1="${xFor(v).toFixed(1)}" y1="${padT}" x2="${xFor(v).toFixed(1)}" y2="${padT + ph}" stroke="var(--grid-line-minor)" stroke-dasharray="2,3" />`);
            yTicks.major.forEach(v => svg += `<line x1="${padL}" y1="${yForPct(v).toFixed(1)}" x2="${padL + pw}" y2="${yForPct(v).toFixed(1)}" stroke="var(--grid-line)" />`);
            xTicks.major.forEach(v => svg += `<line x1="${xFor(v).toFixed(1)}" y1="${padT}" x2="${xFor(v).toFixed(1)}" y2="${padT + ph}" stroke="var(--grid-line)" />`);

            if (!visPts.length) {
              svg += `<text x="${padL + pw / 2}" y="${padT + ph / 2}" fill="var(--text-muted)" font-size="12" font-weight="700" text-anchor="middle">Alle Modelle ausgeblendet</text>`;
            } else {
              const orderedPts = [...visPts].sort((a, b) => (highlightSet.has(a.groupKey) ? 1 : 0) - (highlightSet.has(b.groupKey) ? 1 : 0));
              const placedLabels = [];
              const rScale = sc > 1.05 ? (1 / Math.pow(sc, 0.35)) : 1;
              orderedPts.forEach(e => {
                const isHi = highlightSet.has(e.groupKey) || sc > 1.45;
                const cx = xFor(e.meanGen), cy = yForBps(e.compHarm);
                const inView = cx >= padL - 10 && cx <= padL + pw + 10 && cy >= padT - 10 && cy <= padT + ph + 10;
                const color = isHi ? e.color : 'var(--text-dim)';
                const baseR = (dense && !isHi ? 3.2 : 5.0) * rScale;
                const r = baseR + Math.sqrt((e.meanThink || 0) / maxThink) * (dense && !isHi ? 3.2 : 6.8) * rScale;
                const tip = esc(`<strong>${esc(e.displayName)} · ${esc(e.backend)} [${esc(e.reasoning)}]</strong><br/>Harmonic: <strong>${fmtPct(e.compHarm)}</strong><br/>Speed: <strong>${e.meanGen.toFixed(1)} tok/s</strong><br/>Think-Tok/Task: ${e.meanThink}`);
                svg += `<circle cx="${cx.toFixed(1)}" cy="${cy.toFixed(1)}" r="${Math.max(2.5, r).toFixed(1)}" fill="${color}" fill-opacity="${isHi ? '0.80' : '0.36'}" stroke="${color}" stroke-width="${isHi ? '1.8' : '1'}" data-tip-custom="${tip}" style="cursor:help" />`;
                if (isHi && inView) {
                  const anchor = cx > padL + pw - 95 ? 'end' : 'start';
                  const lx = anchor === 'end' ? cx - r - 4 : cx + r + 4;
                  let ly = cy + 3;
                  const collides = () => placedLabels.some(p => Math.abs(p.x - lx) < 72 && Math.abs(p.y - ly) < 11);
                  if (collides()) ly = cy - r - 3;
                  if (!collides() || placedLabels.length < 6) {
                    placedLabels.push({ x: lx, y: ly });
                    svg += `<text x="${lx.toFixed(1)}" y="${ly.toFixed(1)}" fill="var(--text)" font-size="9.2" font-weight="600" text-anchor="${anchor}">${esc(e.modelFamily.slice(0, 16))} [${esc(e.reasoning)}]</text>`;
                  }
                }
              });
            }
            svg += '</g>';

            svg += `<line x1="${padL}" y1="${padT}" x2="${padL}" y2="${padT + ph}" stroke="var(--border-strong)" />`;
            svg += `<line x1="${padL}" y1="${padT + ph}" x2="${padL + pw}" y2="${padT + ph}" stroke="var(--border-strong)" />`;
            yTicks.major.forEach(v => {
              const y = yForPct(v);
              svg += `<line x1="${padL - 4}" y1="${y.toFixed(1)}" x2="${padL}" y2="${y.toFixed(1)}" stroke="var(--border-strong)" />`;
              svg += `<text x="${padL - 7}" y="${(y + 4).toFixed(1)}" fill="var(--text-muted)" font-size="10" text-anchor="end">${fmtAxisNum(v, yTicks.step)}%</text>`;
            });
            xTicks.major.forEach(v => {
              const x = xFor(v);
              svg += `<line x1="${x.toFixed(1)}" y1="${padT + ph}" x2="${x.toFixed(1)}" y2="${padT + ph + 4}" stroke="var(--border-strong)" />`;
              svg += `<text x="${x.toFixed(1)}" y="${h - 14}" fill="var(--text-muted)" font-size="10" text-anchor="middle">${fmtAxisNum(v, xTicks.step)} tok/s</text>`;
            });
            svg += '</svg>';
            return svg;
          }
        };
        mountInnerZoomChart(box.querySelector('.xy-zoom-stage'), spec, {
          wheelAlwaysZooms: isModal,
          chartKey: (isModal ? 'modal-' : '') + 'speedScatter'
        });
        bindModelLegendToggles(box, legendPool);
      };

      if (!allSpeedPts.length) {
        elSpeed.classList.remove('expandable');
        elSpeed.innerHTML = '<div class="empty-state">Keine Geschwindigkeitsdaten (Gen tok/s) für Speed-vs-Score Scatter vorhanden.</div>';
        ENLARGE_SPECS.delete('speed-scatter');
      } else {
        renderSpeedScatterCard(elSpeed, false);
        ENLARGE_SPECS.set('speed-scatter', {
          title: 'Speed vs. Qualität Effizienz-Scatter',
          sub: 'Mausrad = XY-Zoom · Achsen aktualisieren sich & dichte Punktwolken zeigen Namen',
          helpTopic: 'chart_speed_scatter',
          render: target => renderSpeedScatterCard(target, true)
        });
      }

      // 4B. Thinking Tokens per Pillar
      const elThinkP = document.getElementById('think-by-pillar-container');
      const thinkPool = getChartPool(entries, 12);
      const hasThinkPillar = thinkPool.some(e => e.rep && e.rep.reasoningAnalytics && Object.keys(e.rep.reasoningAnalytics.meanThinkingTokensByPillar || {}).length > 0);
      const renderThinkPillarCard = (box, isModal) => {
        if (!isModal) {
          box.classList.add('expandable');
          box.dataset.helpTopic = 'chart_think_pillar';
          box.dataset.enlargeKey = 'think-pillar';
        }
        const visT = getVisibleFromPool(thinkPool);
        const activeMeta = PILLAR_META.filter(pm => !state.hiddenPillars.has(pm.id));
        const sums = visT.map(e => activeMeta.reduce((a, pm) => a + (((e.rep.reasoningAnalytics && e.rep.reasoningAnalytics.meanThinkingTokensByPillar) || {})[pm.id] || 0), 0));
        const maxSum = Math.max(100, ...(sums.length ? sums : [100]));

        const titleHtml = isModal ? '' : `<div class="chart-title"><span class="chart-title-left">Thinking-Tokens je Säule (${focusBadgeText(thinkPool)}) ${helpBtn('chart_think_pillar')}</span><span class="chart-actions">${expandBtn('Thinking-Tokens vergrößern')}</span></div><p class="chart-sub">Zeigt, bei welchen Aufgaben ein Modell am längsten nachdenkt (Mausrad = X-Zoom).</p>`;
        const pillarChips = `<div class="legend">${PILLAR_META.map(p => {
          const off = state.hiddenPillars.has(p.id);
          return `<button type="button" class="legend-toggle${off ? ' is-off' : ''}" data-pillar-toggle="${esc(p.id)}"><span class="legend-dot" style="background:${p.color};border-color:${p.color}"></span><span>${esc(p.name)}</span></button>`;
        }).join('')}</div>`;
        const modelChips = buildModelLegendHtml(thinkPool, e => `#${e.rank} ${e.modelFamily} [${e.reasoning}]`, visT.length < thinkPool.length ? `<button type="button" class="btn btn-sm" data-show-all-models="1">Alle</button>` : '');
        box.innerHTML = `${titleHtml}${makeZoomStageHtml('Mausrad = X-Zoom · Ziehen = Pan')}${pillarChips}${modelChips}`;

        const w = 520, rowH = 34, padL = 182, padR = 46, padT = 16, padB = 28;
        const h = padT + Math.max(1, visT.length) * rowH + padB, pw = w - padL - padR, ph = h - padT - padB;
        const spec = {
          stateKey: 'thinkPillar',
          width: w, height: h, padL, padR, padT, padB,
          zoomAxes: 'x',
          baseDomain: { xMin: 0, xMax: Math.ceil(maxSum * 1.1) },
          maxZoom: 16,
          formatReadout: (view, sc) => sc > 1.02 ? `${Math.round(view.xMin)}–${Math.round(view.xMax)} tok · ${Math.round(sc * 100)}%` : 'Mausrad = X-Zoom · Ziehen = Pan',
          renderSvg: (view, clipId) => {
            const spanX = Math.max(1e-6, view.xMax - view.xMin);
            const xForTok = t => padL + ((t - view.xMin) / spanX) * pw;
            const xTicks = computeNiceTicks(view.xMin, view.xMax, 5);
            let svg = `<svg viewBox="0 0 ${w} ${h}" width="100%" style="max-width:${w}px;height:auto;">`;
            svg += `<defs><clipPath id="${clipId}"><rect x="${padL}" y="${padT}" width="${pw}" height="${ph}" /></clipPath></defs>`;
            svg += `<g clip-path="url(#${clipId})">`;
            xTicks.minor.forEach(v => svg += `<line x1="${xForTok(v).toFixed(1)}" y1="${padT}" x2="${xForTok(v).toFixed(1)}" y2="${h - padB}" stroke="var(--grid-line-minor)" stroke-dasharray="2,3" />`);
            xTicks.major.forEach(v => svg += `<line x1="${xForTok(v).toFixed(1)}" y1="${padT}" x2="${xForTok(v).toFixed(1)}" y2="${h - padB}" stroke="var(--grid-line)" />`);

            if (!visT.length) {
              svg += `<text x="${padL + pw / 2}" y="${padT + ph / 2}" fill="var(--text-muted)" font-size="12" font-weight="700" text-anchor="middle">Alle Modelle ausgeblendet</text>`;
            } else {
              visT.forEach((e, idx) => {
                const y = padT + idx * rowH + 6;
                const byP = (e.rep.reasoningAnalytics && e.rep.reasoningAnalytics.meanThinkingTokensByPillar) || {};
                const label = `${e.modelFamily} [${e.reasoning}]`;
                let accTok = 0;
                PILLAR_META.forEach(pm => {
                  if (state.hiddenPillars.has(pm.id)) return;
                  const val = byP[pm.id] || 0;
                  if (val <= 0) return;
                  const xStart = xForTok(accTok), xEnd = xForTok(accTok + val);
                  const segW = Math.max(2, xEnd - xStart);
                  const tip = esc(`<strong>${esc(label)}</strong><br/>${pm.name}: <strong>${val} Think-Tok / Task</strong>`);
                  svg += `<rect x="${xStart.toFixed(1)}" y="${y}" width="${segW.toFixed(1)}" height="16" rx="2" fill="${pm.color}" data-tip-custom="${tip}" style="cursor:help" />`;
                  accTok += val;
                });
                const xTot = xForTok(sums[idx]);
                svg += `<text x="${(xTot + 5).toFixed(1)}" y="${y + 12}" fill="var(--text-muted)" font-size="9.8">${sums[idx]}</text>`;
              });
            }
            svg += '</g>';

            svg += `<line x1="${padL}" y1="${padT}" x2="${padL}" y2="${h - padB}" stroke="var(--border-strong)" />`;
            svg += `<line x1="${padL}" y1="${h - padB}" x2="${padL + pw}" y2="${h - padB}" stroke="var(--border-strong)" />`;
            xTicks.major.forEach(v => {
              const x = xForTok(v);
              svg += `<line x1="${x.toFixed(1)}" y1="${h - padB}" x2="${x.toFixed(1)}" y2="${h - padB + 4}" stroke="var(--border-strong)" />`;
              svg += `<text x="${x.toFixed(1)}" y="${h - 9}" fill="var(--text-dim)" font-size="9.8" text-anchor="middle">${fmtAxisNum(v, xTicks.step)}</text>`;
            });
            visT.forEach((e, idx) => {
              const y = padT + idx * rowH + 6;
              const label = `${e.modelFamily} [${e.reasoning}]`;
              svg += `<circle cx="9" cy="${y + 8}" r="3.8" fill="${e.color}" />`;
              svg += `<text x="${padL - 8}" y="${y + 12}" fill="var(--text)" font-size="10.0" text-anchor="end">${esc(label.length > 24 ? label.slice(0, 23) + '…' : label)}</text>`;
            });
            svg += '</svg>';
            return svg;
          }
        };
        mountInnerZoomChart(box.querySelector('.xy-zoom-stage'), spec, {
          wheelAlwaysZooms: isModal,
          chartKey: (isModal ? 'modal-' : '') + 'thinkPillar'
        });
        bindModelLegendToggles(box, thinkPool);
        box.querySelectorAll('[data-pillar-toggle]').forEach(btn => {
          btn.addEventListener('click', ev => {
            ev.preventDefault(); ev.stopPropagation();
            const pid = btn.dataset.pillarToggle;
            if (state.hiddenPillars.has(pid)) state.hiddenPillars.delete(pid);
            else state.hiddenPillars.add(pid);
            rerenderAfterVisibilityChange();
          });
        });
      };

      if (!hasThinkPillar) {
        elThinkP.classList.remove('expandable');
        elThinkP.innerHTML = '<div class="empty-state">Keine Thinking-Token-Aufschlüsselung pro Säule in den gewählten Läufen.</div>';
        ENLARGE_SPECS.delete('think-pillar');
      } else {
        renderThinkPillarCard(elThinkP, false);
        ENLARGE_SPECS.set('think-pillar', {
          title: 'Thinking-Tokens je Säule',
          sub: 'Mausrad = X-Zoom · Modellnamen links bleiben fixiert',
          helpTopic: 'chart_think_pillar',
          render: target => renderThinkPillarCard(target, true)
        });
      }

      // 4C. Multi-Reasoning Cohorts
      const el = document.getElementById('reasoning-section-container');
      const allCohorts = (DATA.cohortsByScope && DATA.cohortsByScope[state.scope]) || [];
      const cohorts = allCohorts.filter(c => {
        if (state.backendFilter !== 'all') {
          const cb = String(c.backend || '').toLowerCase();
          const cd = String(c.displayName || '').toLowerCase();
          if (cb !== state.backendFilter && !cd.includes(state.backendFilter)) return false;
        }
        const q = (state.cohortSearch || state.search || '').trim().toLowerCase();
        return !q || String(c.displayName || '').toLowerCase().includes(q) || String(c.backend || '').toLowerCase().includes(q) || String(c.sweetSpotLevel || '').toLowerCase().includes(q);
      });
      if (!allCohorts.length) {
        el.innerHTML = '<div class="empty-state">Noch keine Multi-Reasoning-Sweep-Kohorten (&ge; 2 Reasoning-Levels für exakt dasselbe Modell + Backend + KV-Cache) in diesem Scope vorhanden.</div>';
        ENLARGE_SPECS.delete('cohort-scale');
        ENLARGE_SPECS.delete('cohort-pareto');
        return;
      }
      if (!cohorts.length) {
        el.innerHTML = '<div class="empty-state">Keine Reasoning-Kohorte passt zum aktuellen Filter/Backend.</div>';
        ENLARGE_SPECS.delete('cohort-scale');
        ENLARGE_SPECS.delete('cohort-pareto');
        return;
      }

      const cohortKeyOf = (c, i) => c.cohortKey || `${c.displayName || 'cohort'}__${i}`;
      if (!state.selectedCohortKey || !cohorts.some((c, i) => cohortKeyOf(c, i) === state.selectedCohortKey)) {
        state.selectedCohortKey = cohortKeyOf(cohorts[0], 0);
      }
      const activeCohort = cohorts.find((c, i) => cohortKeyOf(c, i) === state.selectedCohortKey) || cohorts[0];

      const renderCohortScaleCard = (box, c, isModal) => {
        if (!isModal) {
          box.className = 'chart-box expandable';
          box.dataset.helpTopic = 'chart_reasoning_scale';
          box.dataset.enlargeKey = 'cohort-scale';
        }
        const pts = c.points || [];
        const titleHtml = isModal ? '' : `<div class="chart-title"><span class="chart-title-left">Scaling Curve (off → xhigh) + 95% Wilson Band ${helpBtn('chart_reasoning_scale')}</span><span class="chart-actions">${expandBtn('Scaling Curve vergrößern')}</span></div><p class="chart-sub">Bleibt die nächste Stufe im schattierten Band (< 2 pp Plus), ist der Zuwachs meist nur Rauschen.</p>`;
        box.innerHTML = `${titleHtml}${makeZoomStageHtml('Mausrad = XY-Zoom · Ziehen = Pan')}`;

        const width = 500, height = 250, padL = 48, padR = 24, padT = 20, padB = 34;
        const plotW = width - padL - padR, plotH = height - padT - padB;
        const xMaxBase = Math.max(0.28, pts.length - 1 + 0.28);
        const spec = {
          stateKey: 'cohortScale',
          width, height, padL, padR, padT, padB,
          zoomAxes: 'xy',
          baseDomain: { xMin: -0.28, xMax: xMaxBase, yMin: -4, yMax: 104 },
          maxZoom: 16,
          formatReadout: (view, sc) => sc > 1.02 ? `Y ${Math.max(0, Math.round(view.yMin))}–${Math.min(100, Math.round(view.yMax))}% · ${Math.round(sc * 100)}%` : 'Mausrad = XY-Zoom · Ziehen = Pan',
          renderSvg: (view, clipId) => {
            const spanX = Math.max(1e-6, view.xMax - view.xMin);
            const spanY = Math.max(1e-6, view.yMax - view.yMin);
            const xScale = i => padL + ((i - view.xMin) / spanX) * plotW;
            const yForPct = p => padT + (1 - (p - view.yMin) / spanY) * plotH;
            const yScale = bps => yForPct((bps || 0) / 100);
            const yTicks = computeNiceTicks(Math.max(0, view.yMin), Math.min(100, view.yMax), 5);

            let svg = `<svg viewBox="0 0 ${width} ${height}" width="100%" style="max-width:${width}px;height:auto;">`;
            svg += `<defs><clipPath id="${clipId}"><rect x="${padL}" y="${padT}" width="${plotW}" height="${plotH}" /></clipPath></defs>`;
            svg += `<g clip-path="url(#${clipId})">`;
            yTicks.minor.forEach(v => svg += `<line x1="${padL}" y1="${yForPct(v).toFixed(1)}" x2="${padL + plotW}" y2="${yForPct(v).toFixed(1)}" stroke="var(--grid-line-minor)" stroke-dasharray="2,3" />`);
            yTicks.major.forEach(v => svg += `<line x1="${padL}" y1="${yForPct(v).toFixed(1)}" x2="${padL + plotW}" y2="${yForPct(v).toFixed(1)}" stroke="var(--grid-line)" />`);
            pts.forEach((_, i) => svg += `<line x1="${xScale(i).toFixed(1)}" y1="${padT}" x2="${xScale(i).toFixed(1)}" y2="${padT + plotH}" stroke="var(--grid-line)" stroke-opacity="0.65" />`);
            if (pts.length >= 2) {
              const upper = pts.map((p, i) => `${xScale(i).toFixed(1)},${yScale(p.wilsonUpperBps || p.compositeHarmonicBps).toFixed(1)}`);
              const lower = [...pts].reverse().map((p, i) => `${xScale(pts.length - 1 - i).toFixed(1)},${yScale(p.wilsonLowerBps || p.compositeHarmonicBps).toFixed(1)}`);
              svg += `<polygon points="${upper.concat(lower).join(' ')}" fill="var(--accent)" fill-opacity="0.12" />`;
              const sPts = pts.map((p, i) => ({ x: xScale(i), y: yScale(p.compositeHarmonicBps) }));
              svg += `<path d="${monotoneSpline(sPts, yForPct(100), yForPct(0))}" fill="none" stroke="var(--accent)" stroke-width="2.6" />`;
            }
            pts.forEach((p, i) => {
              const cx = xScale(i), cy = yScale(p.compositeHarmonicBps);
              const fill = p.isRecommendedSweetSpot ? 'var(--green)' : (p.isParetoOptimal ? 'var(--accent)' : 'var(--text-muted)');
              const tip = esc(`<strong>${esc(p.displayLabel)}</strong><br/>Harmonic: <strong>${fmtPct(p.compositeHarmonicBps)}</strong><br/>Δ vs Basis: ${(p.deltaVsBaselineHarmonicBps / 100).toFixed(2)} pp<br/>Think-Tok: ${p.meanThinkingTokensPerItem}<br/>Holm p: ${(p.holmAdjustedPValueVsBaselineBps / 10000).toFixed(4)}`);
              svg += `<circle cx="${cx.toFixed(1)}" cy="${cy.toFixed(1)}" r="${p.isRecommendedSweetSpot ? 6.2 : 4.5}" fill="${fill}" stroke="var(--bg-card)" stroke-width="1.4" data-tip-custom="${tip}" style="cursor:help" />`;
            });
            svg += '</g>';

            svg += `<line x1="${padL}" y1="${padT}" x2="${padL}" y2="${padT + plotH}" stroke="var(--border-strong)" />`;
            svg += `<line x1="${padL}" y1="${padT + plotH}" x2="${padL + plotW}" y2="${padT + plotH}" stroke="var(--border-strong)" />`;
            yTicks.major.forEach(v => {
              const y = yForPct(v);
              svg += `<line x1="${padL - 4}" y1="${y.toFixed(1)}" x2="${padL}" y2="${y.toFixed(1)}" stroke="var(--border-strong)" />`;
              svg += `<text x="${padL - 6}" y="${(y + 4).toFixed(1)}" fill="var(--text-muted)" font-size="10.2" text-anchor="end">${fmtAxisNum(v, yTicks.step)}%</text>`;
            });
            pts.forEach((p, i) => {
              const cx = xScale(i);
              if (cx >= padL - 2 && cx <= padL + plotW + 2) {
                svg += `<line x1="${cx.toFixed(1)}" y1="${padT + plotH}" x2="${cx.toFixed(1)}" y2="${padT + plotH + 4}" stroke="var(--border-strong)" />`;
                svg += `<text x="${cx.toFixed(1)}" y="${height - 12}" fill="var(--text-muted)" font-size="10.4" text-anchor="middle">${esc(p.reasoningLevel)}</text>`;
              }
            });
            svg += '</svg>';
            return svg;
          }
        };
        mountInnerZoomChart(box.querySelector('.xy-zoom-stage'), spec, {
          wheelAlwaysZooms: isModal,
          chartKey: (isModal ? 'modal-' : '') + 'cohortScale'
        });
      };

      const renderCohortParetoCard = (box, c, isModal) => {
        if (!isModal) {
          box.className = 'chart-box expandable';
          box.dataset.helpTopic = 'chart_pareto';
          box.dataset.enlargeKey = 'cohort-pareto';
        }
        const pts = c.points || [];
        const maxTok = Math.max(100, ...pts.map(p => p.meanThinkingTokensPerItem || 0));
        const titleHtml = isModal ? '' : `<div class="chart-title"><span class="chart-title-left">Thinking-Token Pareto Frontier ${helpBtn('chart_pareto')}</span><span class="chart-actions">${expandBtn('Pareto Frontier vergrößern')}</span></div><p class="chart-sub">Grüne Linie = beste Preis-Leistung · ★ ist die sparsamste Einstellung bei praktisch voller Qualität.</p>`;
        box.innerHTML = `${titleHtml}${makeZoomStageHtml('Mausrad = XY-Zoom · Ziehen = Pan')}`;

        const width = 500, height = 250, padL = 48, padR = 24, padT = 20, padB = 38;
        const plotW = width - padL - padR, plotH = height - padT - padB;
        const spec = {
          stateKey: 'cohortPareto',
          width, height, padL, padR, padT, padB,
          zoomAxes: 'xy',
          baseDomain: { xMin: -maxTok * 0.05, xMax: maxTok * 1.08, yMin: -4, yMax: 104 },
          maxZoom: 20,
          formatReadout: (view, sc) => sc > 1.02 ? `${Math.max(0, Math.round(view.xMin))}–${Math.round(view.xMax)} tok · ${Math.max(0, Math.round(view.yMin))}–${Math.min(100, Math.round(view.yMax))}% (${Math.round(sc * 100)}%)` : 'Mausrad = XY-Zoom · Ziehen = Pan',
          renderSvg: (view, clipId) => {
            const spanX = Math.max(1e-6, view.xMax - view.xMin);
            const spanY = Math.max(1e-6, view.yMax - view.yMin);
            const xTok = tok => padL + ((tok - view.xMin) / spanX) * plotW;
            const yForPct = p => padT + (1 - (p - view.yMin) / spanY) * plotH;
            const yScale = bps => yForPct((bps || 0) / 100);
            const xTicks = computeNiceTicks(Math.max(0, view.xMin), view.xMax, 5);
            const yTicks = computeNiceTicks(Math.max(0, view.yMin), Math.min(100, view.yMax), 5);

            let svg = `<svg viewBox="0 0 ${width} ${height}" width="100%" style="max-width:${width}px;height:auto;">`;
            svg += `<defs><clipPath id="${clipId}"><rect x="${padL}" y="${padT}" width="${plotW}" height="${plotH}" /></clipPath></defs>`;
            svg += `<g clip-path="url(#${clipId})">`;
            yTicks.minor.forEach(v => svg += `<line x1="${padL}" y1="${yForPct(v).toFixed(1)}" x2="${padL + plotW}" y2="${yForPct(v).toFixed(1)}" stroke="var(--grid-line-minor)" stroke-dasharray="2,3" />`);
            xTicks.minor.forEach(v => svg += `<line x1="${xTok(v).toFixed(1)}" y1="${padT}" x2="${xTok(v).toFixed(1)}" y2="${padT + plotH}" stroke="var(--grid-line-minor)" stroke-dasharray="2,3" />`);
            yTicks.major.forEach(v => svg += `<line x1="${padL}" y1="${yForPct(v).toFixed(1)}" x2="${padL + plotW}" y2="${yForPct(v).toFixed(1)}" stroke="var(--grid-line)" />`);
            xTicks.major.forEach(v => svg += `<line x1="${xTok(v).toFixed(1)}" y1="${padT}" x2="${xTok(v).toFixed(1)}" y2="${padT + plotH}" stroke="var(--grid-line)" />`);

            const paretoPts = pts.filter(p => p.isParetoOptimal).sort((a, b) => a.meanThinkingTokensPerItem - b.meanThinkingTokensPerItem);
            if (paretoPts.length >= 2) {
              const pLine = paretoPts.map(p => `${xTok(p.meanThinkingTokensPerItem).toFixed(1)},${yScale(p.compositeHarmonicBps).toFixed(1)}`).join(' ');
              svg += `<polyline fill="none" stroke="var(--green)" stroke-width="2" stroke-dasharray="4,3" points="${pLine}" />`;
            }
            const placedParetoLabels = [];
            pts.forEach(p => {
              const cx = xTok(p.meanThinkingTokensPerItem), cy = yScale(p.compositeHarmonicBps);
              const fill = p.isRecommendedSweetSpot ? 'var(--green)' : (p.isParetoOptimal ? 'var(--accent)' : 'var(--amber)');
              const nearRight = cx > padL + plotW - 75;
              const lblX = nearRight ? cx - 8 : cx + 8;
              const anchor = nearRight ? 'end' : 'start';
              let lblY = cy < padT + 14 ? cy + 13 : cy - 7;
              for (let attempt = 0; attempt < 8; attempt++) {
                const collides = placedParetoLabels.some(pl => Math.abs(pl.x - lblX) < 56 && Math.abs(pl.y - lblY) < 12);
                if (!collides) break;
                lblY = (attempt % 2 === 0) ? (lblY - 12) : (lblY + 13);
                lblY = Math.max(padT + 10, Math.min(padT + plotH - 4, lblY));
              }
              placedParetoLabels.push({ x: lblX, y: lblY });
              const tip = esc(`<strong>${esc(p.reasoningLevel)}${p.isRecommendedSweetSpot ? ' ★ Sweet-Spot' : (p.isParetoOptimal ? ' (Pareto)' : '')}</strong><br/>${p.meanThinkingTokensPerItem} Think-Tok → <strong>${fmtPct(p.compositeHarmonicBps)}</strong>`);
              svg += `<circle cx="${cx.toFixed(1)}" cy="${cy.toFixed(1)}" r="${p.isRecommendedSweetSpot ? 6.5 : 4.5}" fill="${fill}" data-tip-custom="${tip}" style="cursor:help" />`;
              svg += `<text x="${lblX.toFixed(1)}" y="${lblY.toFixed(1)}" fill="var(--text)" font-size="10" text-anchor="${anchor}">${esc(p.reasoningLevel)}${p.isRecommendedSweetSpot ? ' ★' : ''}</text>`;
            });
            svg += '</g>';

            svg += `<line x1="${padL}" y1="${padT}" x2="${padL}" y2="${padT + plotH}" stroke="var(--border-strong)" />`;
            svg += `<line x1="${padL}" y1="${padT + plotH}" x2="${padL + plotW}" y2="${padT + plotH}" stroke="var(--border-strong)" />`;
            yTicks.major.forEach(v => {
              const y = yForPct(v);
              svg += `<line x1="${padL - 4}" y1="${y.toFixed(1)}" x2="${padL}" y2="${y.toFixed(1)}" stroke="var(--border-strong)" />`;
              svg += `<text x="${padL - 6}" y="${(y + 4).toFixed(1)}" fill="var(--text-muted)" font-size="10.2" text-anchor="end">${fmtAxisNum(v, yTicks.step)}%</text>`;
            });
            xTicks.major.forEach(v => {
              const x = xTok(v);
              svg += `<line x1="${x.toFixed(1)}" y1="${padT + plotH}" x2="${x.toFixed(1)}" y2="${padT + plotH + 4}" stroke="var(--border-strong)" />`;
              svg += `<text x="${x.toFixed(1)}" y="${height - 16}" fill="var(--text-muted)" font-size="9.8" text-anchor="middle">${fmtAxisNum(v, xTicks.step)}</text>`;
            });
            svg += `<text x="${padL + plotW / 2}" y="${height - 3}" fill="var(--text-dim)" font-size="9.2" text-anchor="middle">Think-Tokens / Task</text>`;
            svg += '</svg>';
            return svg;
          }
        };
        mountInnerZoomChart(box.querySelector('.xy-zoom-stage'), spec, {
          wheelAlwaysZooms: isModal,
          chartKey: (isModal ? 'modal-' : '') + 'cohortPareto'
        });
      };

      const pts = activeCohort.points || [];
      const rows = pts.map(p => {
        const badges = [];
        if (p.isRecommendedSweetSpot) badges.push('<span class="badge badge-sweet">★ Sweet-Spot</span>');
        else if (p.isParetoOptimal) badges.push('<span class="badge badge-pareto">Pareto</span>');
        const sig = p.reasoningLevel !== activeCohort.baselineLevel && p.holmAdjustedPValueVsBaselineBps <= 500
          ? `<span class="badge badge-sig">p=${(p.holmAdjustedPValueVsBaselineBps / 10000).toFixed(4)}</span>`
          : `p=${(p.holmAdjustedPValueVsBaselineBps / 10000).toFixed(4)}`;
        return `<tr><td><strong>${esc(p.displayLabel)}</strong></td><td>${badges.join(' ') || '—'}</td><td class="num mono"><strong>${fmtPct(p.compositeHarmonicBps)}</strong></td><td class="num mono">${(p.deltaVsBaselineHarmonicBps / 100).toFixed(2)} pp</td><td class="num mono">${p.meanThinkingTokensPerItem}</td><td class="num mono">${fmtPct(p.thinkingTokenShareBps)}</td><td class="num mono">${p.compositeHarmonicBpsPer1kThinkingTokens}</td><td class="num mono">${sig}</td><td class="num mono">${p.thinkingLoopCount} / ${p.truncatedInThinkingCount}</td></tr>`;
      }).join('');

      const pickerBar = cohorts.length > 1
        ? `<div class="cohort-picker-bar">
            <div class="control-field" style="flex:1.4;min-width:260px;">
              <label for="cohort-select">Reasoning-Kohorte auswählen (${cohorts.length} von ${allCohorts.length})</label>
              <select id="cohort-select">${cohorts.map((c, i) => {
                const k = cohortKeyOf(c, i);
                const peak = Math.max(0, ...(c.points || []).map(p => p.compositeHarmonicBps || 0));
                return `<option value="${esc(k)}"${k === state.selectedCohortKey ? ' selected' : ''}>${esc(c.displayName)} — ★ ${esc(c.sweetSpotLevel)} (Peak ${fmtPct1(peak)})</option>`;
              }).join('')}</select>
            </div>
            <div class="control-field" style="flex:0.7;min-width:170px;">
              <label for="cohort-search">Kohorten filtern</label>
              <input type="search" id="cohort-search" placeholder="Modell / Backend..." value="${esc(state.cohortSearch)}" />
            </div>
            <button type="button" class="btn btn-sm ${state.showAllCohortsSummary ? 'btn-accent' : ''}" id="toggle-cohorts-summary-btn">📋 Sweet-Spot-Übersicht (${cohorts.length})</button>
          </div>`
        : '';

      const summaryTable = state.showAllCohortsSummary && cohorts.length > 1
        ? `<div class="table-wrap" style="margin-bottom:14px;max-height:260px;overflow:auto;"><table><thead><tr><th>Kohorte (Klick zum Anzeigen)</th><th>★ Sweet-Spot</th><th>Peak Level</th><th class="num">Peak Harmonic</th><th class="num">Stufen</th></tr></thead><tbody>${cohorts.map((c, i) => {
            const k = cohortKeyOf(c, i);
            const peak = Math.max(0, ...(c.points || []).map(p => p.compositeHarmonicBps || 0));
            return `<tr style="cursor:pointer" data-pick-cohort="${esc(k)}"><td><strong>${esc(c.displayName)}</strong></td><td><span class="badge badge-sweet">★ ${esc(c.sweetSpotLevel)}</span></td><td><span class="badge">${esc(c.peakScoreLevel)}</span></td><td class="num mono">${fmtPct(peak)}</td><td class="num mono">${(c.points || []).length}</td></tr>`;
          }).join('')}</tbody></table></div>`
        : '';

      el.innerHTML = `${pickerBar}${summaryTable}
        <div>
          <h3 style="margin: 0 0 10px; font-size: 0.95rem;">${esc(activeCohort.displayName)} · Empfehlung: <span class="badge badge-sweet" data-tip="pareto" style="cursor:pointer">★ ${esc(activeCohort.sweetSpotLevel)}</span></h3>
          <div class="chart-grid-2" style="margin-bottom: 12px;">
            <div id="cohort-scale-box"></div>
            <div id="cohort-pareto-box"></div>
          </div>
          <div class="chart-box expandable" data-help-topic="pareto">
            <div class="chart-title"><span class="chart-title-left">Reasoning-Stufen Detailtabelle (${esc(activeCohort.displayName)}) ${helpBtn('pareto')}</span><span class="chart-actions">${expandBtn('Reasoning-Tabelle vergrößern')}</span></div>
            <div class="table-wrap"><table><thead><tr><th data-tip="reasoning_level">Level</th><th data-tip="pareto">Status</th><th class="num" data-tip="harmonic">Harmonic</th><th class="num" data-tip="delta_pp">Δ vs Basis</th><th class="num" data-tip="thinktok">Think Tok</th><th class="num" data-tip="think_share">Share</th><th class="num" data-tip="think_efficiency">bps / 1k Think</th><th class="num" data-tip="holm_p">Holm p</th><th class="num" data-tip="loops_trunc">Loops / Trunc</th></tr></thead><tbody>${rows}</tbody></table></div>
          </div>
        </div>`;

      const scaleBox = document.getElementById('cohort-scale-box');
      const paretoBox = document.getElementById('cohort-pareto-box');
      renderCohortScaleCard(scaleBox, activeCohort, false);
      renderCohortParetoCard(paretoBox, activeCohort, false);

      ENLARGE_SPECS.set('cohort-scale', {
        title: `Scaling Curve (${activeCohort.displayName})`,
        sub: 'Mausrad = XY-Zoom · Achsen & Stufen-Labels bleiben fix',
        helpTopic: 'chart_reasoning_scale',
        render: target => renderCohortScaleCard(target, activeCohort, true)
      });
      ENLARGE_SPECS.set('cohort-pareto', {
        title: `Thinking-Token Pareto Frontier (${activeCohort.displayName})`,
        sub: 'Mausrad = XY-Zoom · Achsen & Think-Token-Skala passen sich live an',
        helpTopic: 'chart_pareto',
        render: target => renderCohortParetoCard(target, activeCohort, true)
      });

      const cSel = document.getElementById('cohort-select');
      if (cSel) {
        cSel.addEventListener('mousedown', ev => ev.stopPropagation());
        cSel.addEventListener('click', ev => ev.stopPropagation());
        cSel.addEventListener('change', () => { state.selectedCohortKey = cSel.value; renderReasoningSection(latestEntries); });
      }
      const cSearch = document.getElementById('cohort-search');
      if (cSearch) cSearch.addEventListener('input', () => {
        const pos = cSearch.selectionStart ?? cSearch.value.length;
        state.cohortSearch = cSearch.value;
        renderReasoningSection(latestEntries);
        const nxt = document.getElementById('cohort-search');
        if (nxt) { nxt.focus(); try { nxt.setSelectionRange(pos, pos); } catch {} }
      });
      const cSumBtn = document.getElementById('toggle-cohorts-summary-btn');
      if (cSumBtn) cSumBtn.addEventListener('click', () => { state.showAllCohortsSummary = !state.showAllCohortsSummary; renderReasoningSection(latestEntries); });
      el.querySelectorAll('[data-pick-cohort]').forEach(tr => tr.addEventListener('click', () => { state.selectedCohortKey = tr.dataset.pickCohort; renderReasoningSection(latestEntries); }));
    }

    function renderPillarsDeepSection(entries) {
      // 5A. Code Hybrid Detail
      const elCode = document.getElementById('code-detail-container');
      const allCode = entries.filter(e => e.rep && e.rep.codeDiagnostics);
      const codePool = getChartPool(allCode, 8);
      const withCode = getVisibleFromPool(codePool);
      if (!allCode.length) {
        elCode.classList.remove('expandable');
        elCode.innerHTML = '<div class="empty-state">Keine Code-Hybrid-Diagnosen vorhanden.</div>';
      } else {
        elCode.classList.add('expandable');
        elCode.dataset.helpTopic = 'chart_code_detail';
        const langSet = [...new Set(withCode.flatMap(e => Object.keys(e.rep.codeDiagnostics.byLanguageBps || {})))].sort();
        const rows = withCode.length
          ? withCode.map(e => {
              const cd = e.rep.codeDiagnostics;
              const langBadges = langSet.map(l => {
                const v = cd.byLanguageBps[l];
                return v !== undefined ? `<span class="badge" style="margin:1px 2px">${esc(l)}: ${fmtPct1(v)}</span>` : '';
              }).join('');
              return `
                <div style="padding:8px 0;border-bottom:1px solid var(--border)">
                  <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;margin-bottom:4px;">
                    <strong style="font-size:0.82rem"><span class="legend-dot" style="background:${e.color};margin-right:5px"></span>${esc(e.displayName)} · ${esc(e.backend)} [${esc(e.reasoning)}]</strong>
                    <span class="mono" style="font-size:0.78rem">Pass@1 <strong>${fmtPct1(cd.passAt1Bps)}</strong> → Pass@2 <strong>${fmtPct1(cd.passAt2Bps)}</strong> (Rep. ${cd.selfRepairedCount})</span>
                  </div>
                  <div style="display:flex;gap:6px;align-items:center;margin-bottom:4px;">
                    <div class="cell-bar-track" style="height:7px"><div class="cell-bar-fill" style="width:${(cd.passAt1Bps / 100).toFixed(1)}%;background:var(--accent)"></div></div>
                    <div class="cell-bar-track" style="height:7px"><div class="cell-bar-fill" style="width:${(cd.passAt2Bps / 100).toFixed(1)}%;background:var(--green)"></div></div>
                  </div>
                  <div>${langBadges}</div>
                </div>`;
            }).join('')
          : '<div class="empty-state">Alle Modelle ausgeblendet.</div>';
        const leg = buildModelLegendHtml(codePool, e => `#${e.rank} ${e.modelFamily} [${e.reasoning}]`);
        elCode.innerHTML = `<div class="chart-title"><span class="chart-title-left">5A. Code Hybrid — Pass@1 vs. Pass@2 (${focusBadgeText(codePool)}) ${helpBtn('chart_code_detail')}</span><span class="chart-actions">${expandBtn('Code-Details vergrößern')}</span></div><p class="chart-sub">Blau = erster Versuch (Pass@1), Grün = nach automatischer Fehlerkorrektur (Pass@2).</p>${rows}${leg}`;
        bindModelLegendToggles(elCode, codePool);
      }

      // 5B. BFCL Tools Detail
      const elBfcl = document.getElementById('bfcl-detail-container');
      const allBfcl = entries.filter(e => e.rep && e.rep.bfclDiagnostics);
      const bfclPool = getChartPool(allBfcl, 8);
      const withBfcl = getVisibleFromPool(bfclPool);
      if (!allBfcl.length) {
        elBfcl.classList.remove('expandable');
        elBfcl.innerHTML = '<div class="empty-state">Keine BFCL Tool-Calling Diagnosen vorhanden.</div>';
      } else {
        elBfcl.classList.add('expandable');
        elBfcl.dataset.helpTopic = 'chart_bfcl_detail';
        const rows = withBfcl.length
          ? withBfcl.map(e => {
              const bd = e.rep.bfclDiagnostics;
              const cats = Object.entries(bd.byCategoryBps || {}).sort((a, b) => a[0].localeCompare(b[0]));
              const catBars = cats.map(([cat, bps]) => {
                const plain = BFCL_CAT_PLAIN[cat] || 'Tool-Calling-Kategorie';
                const cTip = esc(`<strong>${esc(cat)}: ${fmtPct1(bps)}</strong><br/>${plain}<br/><b>Einordnung:</b> Jede Kategorie hat 4 Aufgaben (1 Aufgabe = 25%).`);
                return `
                <div style="display:grid;grid-template-columns:56px 1fr 48px;gap:6px;align-items:center;font-size:0.73rem;cursor:help" data-tip-custom="${cTip}">
                  <span class="mono">${esc(cat)}</span>
                  <div class="cell-bar-track" style="height:5px"><div class="cell-bar-fill" style="width:${(bps / 100).toFixed(1)}%;background:${scoreColorCss(bps)}"></div></div>
                  <span class="mono" style="text-align:right">${fmtPct1(bps)}</span>
                </div>`;
              }).join('');
              return `
                <div style="padding:8px 0;border-bottom:1px solid var(--border)">
                  <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;margin-bottom:4px;">
                    <strong style="font-size:0.82rem"><span class="legend-dot" style="background:${e.color};margin-right:5px"></span>${esc(e.displayName)} · ${esc(e.backend)} [${esc(e.reasoning)}]</strong>
                    <span style="font-size:0.74rem"><span class="badge" data-tip="chart_bfcl_detail" style="cursor:help">Nat ${bd.nativeToolCallItems} / Fallb ${bd.textFallbackToolCallItems}</span> <span class="badge badge-sweet" data-tip="bfcl" style="cursor:help">Abst ${bd.abstentionPassCount}/${bd.abstentionTotalCount}</span></span>
                  </div>
                  ${catBars}
                </div>`;
            }).join('')
          : '<div class="empty-state">Alle Modelle ausgeblendet.</div>';
        const leg = buildModelLegendHtml(bfclPool, e => `#${e.rank} ${e.modelFamily} [${e.reasoning}]`);
        elBfcl.innerHTML = `<div class="chart-title"><span class="chart-title-left">5B. BFCL Tool Calling — CAT-1..CAT-6 (${focusBadgeText(bfclPool)}) ${helpBtn('chart_bfcl_detail')}</span><span class="chart-actions">${expandBtn('BFCL-Details vergrößern')}</span></div><p class="chart-sub">Hover über CAT-1..CAT-6 erklärt jede Kategorie · Abstention = ehrlich nachfragen statt raten.</p>${rows}${leg}`;
        bindModelLegendToggles(elBfcl, bfclPool);
      }

      // 5C. BidiFlip + Interactive Quartet Matrix
      const elBidi = document.getElementById('bidi-section-container');
      const allBidi = entries.filter(e => e.rep && e.rep.bidiPerturbDiagnostics);
      if (!allBidi.length) {
        elBidi.classList.remove('expandable');
        elBidi.innerHTML = '<div class="empty-state">Noch keine Bidirectional &amp; Perturbation Diagnosen vorhanden.</div>';
        return;
      }
      elBidi.classList.add('expandable');
      elBidi.dataset.helpTopic = 'chart_bidi_detail';

      const bidiPool = state.bidiShowAll ? allBidi : getChartPool(allBidi, 15);
      const bidiVisible = getVisibleFromPool(bidiPool);
      const bRows = bidiVisible.map(e => {
        const b = e.rep.bidiPerturbDiagnostics;
        return `
          <tr>
            <td><span class="legend-dot" style="background:${e.color};margin-right:5px"></span><strong>${esc(e.displayName)}</strong> · ${esc(e.backend)} <span class="badge">${esc(e.reasoning)}</span></td>
            <td class="num mono"><strong>${fmtPct(b.pillarScoreBps)}</strong></td>
            <td class="num mono">${b.fullPassCount}/${b.totalQuartets}</td>
            <td class="num mono">${fmtPct(b.canonicalForwardBps)}</td>
            <td class="num mono">${fmtPct(b.condBidirectionalBps)}</td>
            <td class="num mono">${fmtPct(b.condFlipSensitivityBps)}</td>
            <td class="num mono">${fmtPct(b.condInvarianceBps)}</td>
            <td class="num mono"><span class="badge ${b.condFalseFlipRateBps > 1500 ? 'badge-rose' : ''}">${fmtPct(b.condFalseFlipRateBps)}</span></td>
            <td class="num mono">${fmtPct(b.groundedBidirectionalBps)}</td>
          </tr>`;
      }).join('');

      if (!state.bidiQuartetRunId || !allBidi.some(e => e.rep.recordId === state.bidiQuartetRunId)) {
        state.bidiQuartetRunId = (bidiVisible[0] || allBidi[0]).rep.recordId;
      }
      const qEntry = allBidi.find(e => e.rep.recordId === state.bidiQuartetRunId) || allBidi[0];
      const topB = qEntry.rep.bidiPerturbDiagnostics;
      const qCards = (topB.quartets || []).map(q => {
        const leg = (name, ok, exp, act) => {
          const tip = esc(`<strong>${esc(q.quartetId)} · ${name}</strong><br/>Status: ${ok ? 'PASS' : 'FAIL'}<br/>Erwartet: <code>${esc(exp)}</code><br/>Modell: <code>${esc(act ?? '—')}</code>`);
          return `<div class="leg-pill ${ok ? 'leg-pass' : 'leg-fail'}" data-tip-custom="${tip}">${name}</div>`;
        };
        return `
          <div class="quartet-card">
            <div style="display:flex;justify-content:space-between;align-items:center;gap:4px;">
              <strong class="mono">${esc(q.quartetId)}</strong>
              <span class="mono" style="color:${scoreColorCss(q.itemScoreBps)}">${fmtPct1(q.itemScoreBps)}</span>
            </div>
            <div style="font-size:0.70rem;color:var(--text-muted)">${esc(q.domain)} · ${esc(q.tier)}</div>
            <div class="quartet-legs">
              ${leg('FWD', q.fwdPass, q.expectedFwd, q.actualFwd)}
              ${leg('INV', q.invPass, q.expectedInv, q.actualInv)}
              ${leg('CF', q.cfPass, q.expectedCf, q.actualCf)}
              ${leg('ISO', q.isoPass, q.expectedIso, q.actualIso)}
            </div>
          </div>`;
      }).join('');

      const bidiMoreBtn = allBidi.length > 15
        ? `<button type="button" class="btn btn-sm" id="bidi-toggle-all-btn">${state.bidiShowAll ? 'Nur Top 15 zeigen' : `Alle ${allBidi.length} Zeilen zeigen`}</button>`
        : '';
      const bidiCounts = new Map();
      const qSelectOpts = allBidi.map(e => {
        const base = `${e.displayName} · ${e.backend} [${e.reasoning}] (${fmtPct1(e.rep.bidiPerturbDiagnostics.pillarScoreBps)})`;
        bidiCounts.set(base, (bidiCounts.get(base) || 0) + 1);
        return { e, base };
      }).map(({ e, base }) => {
        const stamp = bidiCounts.get(base) > 1 ? ` · ${fmtRunShortTime(e.rep)}` : '';
        return `<option value="${esc(e.rep.recordId)}"${e.rep.recordId === qEntry.rep.recordId ? ' selected' : ''}>#${e.rank} ${esc(base)}${esc(stamp)}</option>`;
      }).join('');

      elBidi.innerHTML = `
        <div class="chart-title"><span class="chart-title-left">5C. Bidirectional &amp; Perturbation Reasoning (BidiFlip · ${bidiVisible.length}/${allBidi.length}) ${helpBtn('chart_bidi_detail')}</span><span class="chart-actions">${bidiMoreBtn}${expandBtn('BidiFlip vergrößern')}</span></div>
        <p class="chart-sub">Prüft logisches Verstehen: vorwärts (FWD), rückwärts (INV), geänderte Ursache (True Flip) &amp; Fülltext-Stabilität.</p>
        <div class="table-wrap" style="margin-bottom:12px;">
          <table>
            <thead>
              <tr>
                <th data-tip="model_col">Konfiguration</th>
                <th class="num" data-tip="bidi">BidiFlip</th>
                <th class="num" data-tip="bidi_fullpass">Full Pass</th>
                <th class="num" data-tip="bidi_canonfwd">Canon. Fwd</th>
                <th class="num" data-tip="bidi_condbidi">Cond. Bidi</th>
                <th class="num" data-tip="trueflip">Cond. True Flip</th>
                <th class="num" data-tip="bidi_condinv">Cond. Invariance</th>
                <th class="num" data-tip="falseflip">Cond. False-Flip</th>
                <th class="num" data-tip="bidi_grounded">Grounded Bidi</th>
              </tr>
            </thead>
            <tbody>${bRows || '<tr><td colspan="9" style="text-align:center;color:var(--text-muted)">Alle Modelle ausgeblendet.</td></tr>'}</tbody>
          </table>
        </div>
        <div style="display:flex;flex-wrap:wrap;justify-content:space-between;align-items:center;gap:8px;margin-bottom:6px;">
          <span style="font-size:0.80rem;font-weight:700;">Quartett-Detailmatrix — Hovern für Erwartung vs. Antwort:</span>
          <select id="bidi-quartet-select" style="width:auto;max-width:380px;padding:4px 8px;font-size:0.76rem">${qSelectOpts}</select>
        </div>
        <div class="quartet-grid">${qCards}</div>`;

      const bToggle = document.getElementById('bidi-toggle-all-btn');
      if (bToggle) bToggle.addEventListener('click', ev => { ev.stopPropagation(); state.bidiShowAll = !state.bidiShowAll; renderPillarsDeepSection(latestEntries); });
      const qSel = document.getElementById('bidi-quartet-select');
      if (qSel) {
        qSel.addEventListener('mousedown', ev => ev.stopPropagation());
        qSel.addEventListener('click', ev => ev.stopPropagation());
        qSel.addEventListener('change', () => { state.bidiQuartetRunId = qSel.value; renderPillarsDeepSection(latestEntries); });
      }

      // 5D. Agentic Harness & Parallel Swarm (np=4)
      const elAg = document.getElementById('agentic-section-container');
      if (elAg) {
        const allAg = entries.filter(e => e.rep && e.rep.agenticDiagnostics);
        if (!allAg.length) {
          elAg.classList.remove('expandable');
          elAg.innerHTML = '<div class="empty-state">Noch keine Agentic-Harness-Diagnosen (AG-01..AG-04) in diesem Scope vorhanden.</div>';
        } else {
          elAg.classList.add('expandable');
          elAg.dataset.helpTopic = 'chart_agentic_detail';
          const agPool = getChartPool(allAg, 12);
          const agVis = getVisibleFromPool(agPool);
          const agRows = agVis.map(e => {
            const ad = e.rep.agenticDiagnostics;
            const ts = ad.taskScoresBps || {};
            const taskScore = id => ts[id] !== undefined ? fmtPct1(ts[id]) : '—';
            const swInfo = ad.swarmTaskCount > 0
              ? `${ad.swarmMaxWorkersSpawned}w · np=${ad.swarmActiveParallelSlots} · ${(ad.swarmConcurrencyFactor || 0).toFixed(2)}×${ad.swarmAggregateGenTokPerSec ? ` (${ad.swarmAggregateGenTokPerSec.toFixed(0)} tok/s)` : ''}`
              : '—';
            return `
              <tr>
                <td><span class="legend-dot" style="background:${e.color};margin-right:5px"></span><strong>${esc(e.displayName)}</strong> · ${esc(e.backend)} <span class="badge">${esc(e.reasoning)}</span></td>
                <td class="num mono"><strong>${fmtPct(ad.pillarScoreBps)}</strong></td>
                <td class="num mono">${ad.compiledCount}/${ad.totalTasks}</td>
                <td class="num mono">${fmtPct1(ad.selfVerifiedRateBps)}</td>
                <td class="num mono">${taskScore('AG-01')}</td>
                <td class="num mono">${taskScore('AG-02')}</td>
                <td class="num mono">${taskScore('AG-03')}</td>
                <td class="num mono">${taskScore('AG-04')}</td>
                <td class="num mono">${ad.totalTurnsUsed} / ${ad.totalToolCalls}</td>
                <td class="mono">${esc(swInfo)}</td>
              </tr>`;
          }).join('');

          const detailRun = agVis[0] || allAg[0];
          const taskCards = ((detailRun.rep.agenticDiagnostics && detailRun.rep.agenticDiagnostics.tasks) || []).map(t => {
            const swLine = t.swarm
              ? `<div style="margin-top:4px;font-size:0.71rem;color:var(--accent)">Swarm: ${t.swarm.workersSucceeded}/${t.swarm.workersSpawned} Worker · max ${t.swarm.maxConcurrentWorkers} parallel (np=${t.swarm.activeParallelSlots}) · ${(t.swarm.concurrencyFactor || 0).toFixed(2)}×</div>`
              : '';
            return `
              <div class="quartet-card">
                <div style="display:flex;justify-content:space-between;align-items:center;gap:4px;">
                  <strong class="mono">${esc(t.taskId)} · ${esc(t.language)}</strong>
                  <span class="mono" style="color:${scoreColorCss(t.scoreBps)}">${fmtPct1(t.scoreBps)}</span>
                </div>
                <div style="font-size:0.71rem;color:var(--text-muted);margin:2px 0 4px;">${esc(t.title)} (${esc(t.tier)})</div>
                <div style="display:flex;flex-wrap:wrap;gap:4px;font-size:0.69rem;">
                  <span class="badge ${t.compiled ? 'badge-sweet' : 'badge-rose'}">${t.compiled ? '✓ Compiled' : '✗ Build Fail'}</span>
                  <span class="badge ${t.selfVerified ? 'badge-pareto' : 'badge-warn'}">${t.selfVerified ? '✓ Self-Verified' : '⚠ Unverified'}</span>
                  <span class="badge">${t.turnsUsed} Turns · ${t.toolCallsExecuted} Tools</span>
                </div>
                ${swLine}
              </div>`;
          }).join('');

          elAg.innerHTML = `
            <div class="chart-title"><span class="chart-title-left">5D. Agentic Harness &amp; Parallel Swarm (np=4 · ${agVis.length}/${allAg.length}) ${helpBtn('chart_agentic_detail')}</span><span class="chart-actions">${expandBtn('Agentic Harness vergrößern')}</span></div>
            <p class="chart-sub">Autonome Multi-Turn-Aufgaben im Pi-inspirierten Harness: C++20 3D-Spiel · Lean 4 Beweise · Wasm 0/1-Binärcode · F# 4-Worker Swarm (np=4).</p>
            <div class="table-wrap" style="margin-bottom:12px;">
              <table>
                <thead>
                  <tr>
                    <th data-tip="model_col">Konfiguration</th>
                    <th class="num" data-tip="agentic">Agentic</th>
                    <th class="num">Compiled</th>
                    <th class="num">Self-Verif.</th>
                    <th class="num">AG-01 (C++)</th>
                    <th class="num">AG-02 (Lean)</th>
                    <th class="num">AG-03 (0/1 Bin)</th>
                    <th class="num">AG-04 (Swarm)</th>
                    <th class="num">Turns / Tools</th>
                    <th>Swarm (np=4)</th>
                  </tr>
                </thead>
                <tbody>${agRows || '<tr><td colspan="10" style="text-align:center;color:var(--text-muted)">Alle Modelle ausgeblendet.</td></tr>'}</tbody>
              </table>
            </div>
            <div style="font-size:0.80rem;font-weight:700;margin-bottom:6px;">Task-Aufschlüsselung (${esc(detailRun.displayName)} · ${esc(detailRun.backend)} [${esc(detailRun.reasoning)}]):</div>
            <div class="quartet-grid">${taskCards}</div>`;
        }
      }
    }

    function renderOneShotShowcase(scopedRuns) {
      const elToolbar = document.getElementById('oneshot-toolbar');
      const elContainer = document.getElementById('oneshot-showcase-container');
      const allOsRuns = scopedRuns.filter(r => (r.oneShotDiagnostics || r.agenticDiagnostics || (r.pillarScores && (r.pillarScores.oneshot_repo || r.pillarScores.agentic_harness))));
      if (!allOsRuns.length) {
        elToolbar.innerHTML = '';
        elContainer.innerHTML = '<div class="empty-state">Keine One-Shot oder Agentic Ergebnisse im gewählten Scope vorhanden.</div>';
        return;
      }

      const osQ = state.osRunSearch.trim().toLowerCase();
      const runs = !osQ ? allOsRuns : allOsRuns.filter(r => `${r.modelFamily} ${r.quant} ${r.backend} ${r.effectiveReasoningLevel}`.toLowerCase().includes(osQ));
      const list = runs.length ? runs : allOsRuns;
      if (!state.oneShotRunId || !allOsRuns.some(r => r.recordId === state.oneShotRunId)) {
        state.oneShotRunId = list[0].recordId;
      }
      if (state.oneShotCompareId === state.oneShotRunId || (state.oneShotCompareId && !allOsRuns.some(r => r.recordId === state.oneShotCompareId))) {
        state.oneShotCompareId = '';
      }
      const runA = allOsRuns.find(r => r.recordId === state.oneShotRunId) || list[0];
      const runB = state.oneShotCompareId ? allOsRuns.find(r => r.recordId === state.oneShotCompareId) : null;

      const listA = list.some(r => r.recordId === runA.recordId) ? list : [runA, ...list];
      const baseCounts = new Map();
      allOsRuns.forEach(r => {
        const k = `${r.modelFamily} (${r.quant}) · ${r.backend} [${r.effectiveReasoningLevel}]`;
        baseCounts.set(k, (baseCounts.get(k) || 0) + 1);
      });
      const osLabel = r => {
        const k = `${r.modelFamily} (${r.quant}) · ${r.backend} [${r.effectiveReasoningLevel}]`;
        return baseCounts.get(k) > 1 ? `${k} · ${fmtRunShortTime(r)}` : k;
      };

      const optA = listA.map(r => {
        const effOs = effectiveOneShotForRun(r);
        const effAg = effectiveAgenticForRun(r);
        const totRev = effOs.reviewed + effAg.reviewed;
        const totAll = effOs.total + effAg.total;
        return `<option value="${esc(r.recordId)}"${r.recordId === runA.recordId ? ' selected' : ''}>${esc(osLabel(r))} — OS ${fmtPct1(effOs.score)} · AG ${effAg.total ? fmtPct1(effAg.score) : '—'} (${totRev}/${totAll} ★)</option>`;
      }).join('');
      const listB = list.filter(r => r.recordId !== runA.recordId);
      if (runB && !listB.some(r => r.recordId === runB.recordId)) listB.unshift(runB);
      const optB = `<option value="">Kein Side-by-Side Vergleich</option>` + listB.map(r => `<option value="${esc(r.recordId)}"${runB && r.recordId === runB.recordId ? ' selected' : ''}>${esc(osLabel(r))}</option>`).join('');

      const osSearchField = allOsRuns.length > 10
        ? `<div class="control-field" style="min-width:170px;flex:0.45;"><label for="os-run-search">Läufe filtern (${list.length}/${allOsRuns.length})</label><input type="search" id="os-run-search" placeholder="Modell / Backend..." value="${esc(state.osRunSearch)}" /></div>`
        : '';

      const sf = state.showcaseFilter || 'all';
      elToolbar.innerHTML = `
        ${osSearchField}
        <div class="control-field" style="min-width:260px;flex:1;">
          <label for="os-run-a">Inspizierter Lauf (Run A)</label>
          <select id="os-run-a">${optA}</select>
        </div>
        <div class="control-field" style="min-width:220px;flex:0.75;">
          <label for="os-run-b">Optional: Side-by-Side Vergleich (Run B)</label>
          <select id="os-run-b">${optB}</select>
        </div>
        <div class="facet-group" style="border-right:none;padding-right:0;margin-right:0;">
          <button type="button" class="reason-pill ${sf==='all'?'active':''}" data-sf="all">Alle (10)</button>
          <button type="button" class="reason-pill ${sf==='oneshot'?'active':''}" data-sf="oneshot">One-Shot (6)</button>
          <button type="button" class="reason-pill ${sf==='agentic'?'active':''}" data-sf="agentic">Agentic &amp; Swarm (4)</button>
        </div>
        <button type="button" class="btn btn-accent" id="export-draft-reviews-btn">⬇ Bewertungen exportieren (JSON)</button>
      `;

      elToolbar.querySelectorAll('[data-sf]').forEach(btn => btn.addEventListener('click', () => {
        state.showcaseFilter = btn.dataset.sf || 'all';
        renderOneShotShowcase(latestScopedRuns);
      }));
      const osSearchEl = document.getElementById('os-run-search');
      if (osSearchEl) osSearchEl.addEventListener('input', e => {
        const pos = e.target.selectionStart ?? e.target.value.length;
        state.osRunSearch = e.target.value;
        renderOneShotShowcase(latestScopedRuns);
        const nxt = document.getElementById('os-run-search');
        if (nxt) { nxt.focus(); try { nxt.setSelectionRange(pos, pos); } catch {} }
      });
      document.getElementById('os-run-a').addEventListener('change', e => {
        state.oneShotRunId = e.target.value;
        if (state.oneShotCompareId === state.oneShotRunId) state.oneShotCompareId = '';
        renderOneShotShowcase(latestScopedRuns);
      });
      document.getElementById('os-run-b').addEventListener('change', e => {
        state.oneShotCompareId = e.target.value;
        renderOneShotShowcase(latestScopedRuns);
      });
      document.getElementById('export-draft-reviews-btn').addEventListener('click', () => {
        const drafts = loadDrafts()[runA.recordId] || {};
        const merged = {
          ...(runA.oneShotDiagnostics && runA.oneShotDiagnostics.manualReviews ? runA.oneShotDiagnostics.manualReviews : {}),
          ...(runA.agenticDiagnostics && runA.agenticDiagnostics.manualReviews ? runA.agenticDiagnostics.manualReviews : {}),
          ...drafts
        };
        const blob = new Blob([JSON.stringify(merged, null, 2)], { type: 'application/json' });
        const url = URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = `manual_reviews_${runA.runId || runA.recordId.slice(0, 8)}.json`;
        a.click();
        URL.revokeObjectURL(url);
      });

      const osCatalog = (DATA.oneShotCatalog || []).map(c => ({ ...c, pillar: 'oneshot_repo' }));
      const agCatalog = (DATA.agenticCatalog || []).map(c => ({ ...c, pillar: 'agentic_harness' }));
      const catalog = sf === 'oneshot' ? osCatalog : (sf === 'agentic' ? agCatalog : [...osCatalog, ...agCatalog]);

      const relRootA = (DATA.runRelPathsByRecordId && DATA.runRelPathsByRecordId[runA.recordId]) || '';
      const relRootB = runB && DATA.runRelPathsByRecordId ? (DATA.runRelPathsByRecordId[runB.recordId] || '') : '';
      const diagOsA = runA.oneShotDiagnostics || {};
      const diagAgA = runA.agenticDiagnostics || {};
      const draftsA = loadDrafts()[runA.recordId] || {};

      const cards = catalog.map(cat => {
        const isAg = cat.pillar === 'agentic_harness';
        const diagA = isAg ? diagAgA : diagOsA;
        const artifactsA = diagA.artifacts || {};
        const reviewsA = diagA.manualReviews || {};
        const taskScoresA = diagA.taskScoresBps || {};

        const art = artifactsA[cat.id];
        const autoBps = taskScoresA[cat.id];
        const hasExecuted = autoBps !== undefined;
        const rev = draftsA[cat.id] || reviewsA[cat.id];
        const isDraft = Boolean(draftsA[cat.id]);
        const item = getRunItems(runA).find(i => i.pillarId === cat.pillar && i.itemId.toUpperCase() === cat.id.toUpperCase());
        const agDetail = isAg && diagAgA.tasks ? diagAgA.tasks.find(t => t.taskId.toUpperCase() === cat.id.toUpperCase()) : null;

        const previewUrl = (art && art.relativePreviewImagePath && relRootA) ? `${relRootA}/${art.relativePreviewImagePath}` : '';
        const webRelA = isAg ? ((art && (art.relativeWebInspectorPath || art.relativeEntryPath)) || '') : ((art && art.relativeEntryPath) || '');
        const entryUrlA = (webRelA && relRootA && !/\.exe$/i.test(webRelA)) ? `${relRootA}/${webRelA}` : '';
        const diagB = runB ? (isAg ? runB.agenticDiagnostics : runB.oneShotDiagnostics) : null;
        const artB = diagB && diagB.artifacts ? diagB.artifacts[cat.id] : null;
        const webRelB = isAg ? ((artB && (artB.relativeWebInspectorPath || artB.relativeEntryPath)) || '') : ((artB && artB.relativeEntryPath) || '');
        const entryUrlB = (webRelB && relRootB && !/\.exe$/i.test(webRelB)) ? `${relRootB}/${webRelB}` : '';

        const previewHtml = previewUrl
          ? `<img src="${esc(previewUrl)}" alt="${esc(cat.title)} Screenshot" loading="lazy" onerror="this.style.display='none';this.nextElementSibling.style.display='flex';" /><div class="os-preview-fallback" style="display:none"><span>🖼 Vorschau-Screenshot nicht geladen</span></div>`
          : `<div class="os-preview-fallback"><strong style="color:#f8fafc">${entryUrlA ? (isAg ? '🤖 Interaktive Agentic-Workbench bereit' : '📄 HTML-Artefakt bereit (Vorschau im Vollbild)') : (hasExecuted ? '⚠ Kein ausführbares Web-Artefakt erzeugt' : '⏳ Noch nicht abgefragt')}</strong><span>${esc(cat.controlsHint || '')}</span></div>`;

        const checkRows = (art && art.rubricBreakdown && art.rubricBreakdown.length)
          ? art.rubricBreakdown.map(chk => {
              const tip = esc(`<strong>${esc(chk.name)} (Gewicht ${chk.weight}%)</strong><br/>Score: ${fmtPct(chk.scoreBps)}<br/>Detail: ${esc(chk.detail)}`);
              return `<div class="os-check-row" data-tip-custom="${tip}"><span>${chk.passed ? '✓' : '✗'} ${esc(chk.name)}</span><span class="badge ${chk.passed ? 'badge-sweet' : 'badge-rose'} mono">${fmtPct1(chk.scoreBps)}</span></div>`;
            }).join('')
          : (hasExecuted ? `<div class="os-desc">Status: ${esc(item ? item.status : 'Ausgeführt')} · Auto-Score: ${fmtPct(autoBps)}</div>` : `<div class="os-desc">Noch nicht ausgeführt. In der Desktop-App über „⚡ Fehlende nachholen“ ergänzbar.</div>`);

        const agMetaLine = agDetail
          ? `<div style="display:flex;flex-wrap:wrap;gap:5px;font-size:0.72rem;margin-top:2px;">
              <span class="badge mono">${agDetail.turnsUsed} Turns · ${agDetail.toolCallsExecuted} Tools</span>
              <span class="badge ${agDetail.selfVerified ? 'badge-sweet' : 'badge-warn'}">${agDetail.selfVerified ? '✓ Self-Verified' : '⚠ Unverified'}</span>
              ${agDetail.selfRepaired ? '<span class="badge badge-accent">↺ Self-Repaired</span>' : ''}
              ${agDetail.swarm ? `<span class="badge badge-accent mono">🐝 np=${agDetail.swarm.activeParallelSlots} · ${agDetail.swarm.maxConcurrentWorkers} Worker · ${(agDetail.swarm.concurrencyFactor || 0).toFixed(1)}×</span>` : ''}
            </div>`
          : '';

        const manualBlock = rev
          ? `<div class="os-manual-box">
              <div style="display:flex;justify-content:space-between;align-items:center;">
                <strong>★ Manuelle Bewertung ${isDraft ? '(Browser-Entwurf)' : '(Gespeichert)'}</strong>
                <span class="badge badge-sweet mono">${fmtPct(rev.overallScoreBps)}</span>
              </div>
              <div class="os-dim-grid">
                <div class="os-dim-cell" style="cursor:help" data-tip-custom="<strong>${isAg ? 'Architektur &amp; Code-Qualität' : 'Optik &amp; Design'} (0–10)</strong>">Optik/Arch<br/><strong>${rev.visualDesignScore10}/10</strong></div>
                <div class="os-dim-cell" style="cursor:help" data-tip-custom="<strong>Funktion &amp; Korrektheit (0–10)</strong>">Funktion<br/><strong>${rev.functionalityScore10}/10</strong></div>
                <div class="os-dim-cell" style="cursor:help" data-tip-custom="<strong>Kreativität &amp; Lösungsweg (0–10)</strong>">Kreativität<br/><strong>${rev.creativityScore10}/10</strong></div>
                <div class="os-dim-cell" style="cursor:help" data-tip-custom="<strong>Prompt-Treue (0–10)</strong>">Treue<br/><strong>${rev.promptFidelityScore10}/10</strong></div>
              </div>
              ${rev.notes ? `<div style="margin-top:6px;color:var(--text-muted)">„${esc(rev.notes)}“</div>` : ''}
            </div>`
          : `<div class="os-manual-box" style="opacity:0.85"><strong>☆ Noch nicht manuell bewertet</strong> — testen Sie das Ergebnis und vergeben Sie unten oder in der App eine Note.</div>`;

        const actionBtns = [];
        const isFileMultiFile = cat.artifactType === 'multifile_html' && window.location.protocol === 'file:';
        if (entryUrlA) {
          actionBtns.push(`<button type="button" class="btn btn-sm btn-primary os-play-btn" data-task="${esc(cat.id)}" data-title="${esc(cat.title)}" data-url-a="${esc(entryUrlA)}" data-url-b="${esc(entryUrlB)}">▶ ${isAg ? 'Workbench' : 'Live testen'} ${entryUrlB ? '(A vs B)' : '(Modal)'}</button>`);
          actionBtns.push(`<a class="btn btn-sm" href="${esc(entryUrlA)}" target="_blank" rel="noopener">↗ Neuer Tab</a>`);
          if (isFileMultiFile) {
            actionBtns.push(`<span class="badge badge-warn" data-tip-custom="<strong>ES-Module CORS-Hinweis (file:)</strong><br/>Dieses Projekt nutzt ES6-Module. Bitte über <strong>Studio &amp; Bewertung ★</strong> in der PandaBench-App oder <code>start_pandalight_server.bat</code> starten.">⚠ HTTP-Start nötig</span>`);
          }
        }
        if (isAg && cat.id === 'AG-01' && art && art.relativeEntryPath && /\.exe$/i.test(art.relativeEntryPath)) {
          actionBtns.push(`<span class="pill-badge mono" style="font-size:0.71rem" data-tip-custom="<strong>Natives C++20 Executable</strong><br/>In der PandaBench Desktop-App direkt per 1-Klick spielbar.">🎮 skategame.exe (App)</span>`);
        }

        const draftFormId = `draft-${cat.id}`;
        const v0 = rev ? rev.visualDesignScore10 : 8, f0 = rev ? rev.functionalityScore10 : 8, c0 = rev ? rev.creativityScore10 : 8, p0 = rev ? rev.promptFidelityScore10 : 8;
        const itemRequeryCount = (item && item.requeryCount) || 0;
        const itemRequeryNote = (item && item.requeryNote) || '';
        const requeryBlock = itemRequeryCount > 0
          ? `<div style="font-size:0.74rem;padding:6px 8px;border-radius:6px;border:1px solid var(--amber);background:rgba(245,158,11,0.10);color:var(--text)"><strong>↻ Wiederholt abgefragt (Retry #${itemRequeryCount})</strong>${itemRequeryNote ? `<div style="margin-top:2px;color:var(--text-muted)">${esc(itemRequeryNote)}</div>` : ''}</div>`
          : '';

        return `
          <article class="os-card">
            <div class="os-preview">
              ${previewHtml}
              <span class="os-type-chip" style="${isAg ? 'border-color:#06b6d4;color:#67e8f9' : ''}">${esc(cat.id)} · ${esc(cat.artifactType)}</span>
              <span class="os-score-chip mono" data-tip="oneshot" style="cursor:help">${hasExecuted ? `Auto ${fmtPct1(autoBps)}${itemRequeryCount > 0 ? ` · ↻${itemRequeryCount}` : ''}` : 'Nicht abgefragt'}</span>
            </div>
            <div class="os-body">
              <div>
                <h3 class="os-title">${esc(cat.title)}</h3>
                <p class="os-desc">${esc(cat.summary)}</p>
                ${agMetaLine}
              </div>
              ${requeryBlock}
              <div class="os-checks">${checkRows}</div>
              ${manualBlock}
              <details style="font-size:0.76rem">
                <summary style="cursor:pointer;color:var(--accent);font-weight:600">✎ Im Browser bewerten (Entwurf)</summary>
                <div id="${draftFormId}" style="margin-top:8px;display:grid;gap:6px;background:var(--bg-subtle);padding:8px;border-radius:8px;border:1px solid var(--border)">
                  <div style="display:grid;grid-template-columns:1fr 1fr;gap:6px">
                    <label>${isAg ? 'Architektur' : 'Optik'} (0–10): <input type="number" min="0" max="10" value="${v0}" class="df-v" style="width:55px;padding:3px" /></label>
                    <label>Funktion (0–10): <input type="number" min="0" max="10" value="${f0}" class="df-f" style="width:55px;padding:3px" /></label>
                    <label>Kreativität (0–10): <input type="number" min="0" max="10" value="${c0}" class="df-c" style="width:55px;padding:3px" /></label>
                    <label>Treue (0–10): <input type="number" min="0" max="10" value="${p0}" class="df-p" style="width:55px;padding:3px" /></label>
                  </div>
                  <input type="text" placeholder="Notiz / Kritik..." value="${esc(rev ? rev.notes : '')}" class="df-n" style="padding:5px;font-size:0.76rem" />
                  <button type="button" class="btn btn-sm btn-accent df-save" data-task="${esc(cat.id)}">✓ Entwurf übernehmen</button>
                </div>
              </details>
              <div class="os-actions">${actionBtns.join('')}</div>
            </div>
          </article>`;
      }).join('');

      elContainer.innerHTML = `<div class="oneshot-grid">${cards}</div>`;

      elContainer.querySelectorAll('.os-play-btn').forEach(btn => {
        btn.addEventListener('click', () => {
          openPreviewModal(btn.dataset.title, btn.dataset.urlA, btn.dataset.urlB, `${runA.modelFamily} (${runA.quant})`, runB ? `${runB.modelFamily} (${runB.quant})` : '');
        });
      });
      elContainer.querySelectorAll('.df-save').forEach(btn => {
        btn.addEventListener('click', () => {
          const tid = btn.dataset.task;
          const box = btn.closest('div');
          const v = Math.max(0, Math.min(10, parseInt(box.querySelector('.df-v').value, 10) || 0));
          const f = Math.max(0, Math.min(10, parseInt(box.querySelector('.df-f').value, 10) || 0));
          const c = Math.max(0, Math.min(10, parseInt(box.querySelector('.df-c').value, 10) || 0));
          const p = Math.max(0, Math.min(10, parseInt(box.querySelector('.df-p').value, 10) || 0));
          const notes = box.querySelector('.df-n').value.trim();
          saveDraft(runA.recordId, tid, {
            taskId: tid,
            visualDesignScore10: v,
            functionalityScore10: f,
            creativityScore10: c,
            promptFidelityScore10: p,
            overallScoreBps: roundEven((v + f + c + p) * 1000, 4),
            notes,
            reviewedAt: new Date().toISOString()
          });
          render();
        });
      });
    }

    function computeDynamicPair(recA, recB) {
      const pre = (DATA.pairedComparisons || []).find(p => p.recordIdA === recA.recordId && p.recordIdB === recB.recordId);
      const bMap = new Map();
      getRunItems(recB).forEach(it => bMap.set(`${it.pillarId.toLowerCase()}__${it.itemId.toLowerCase()}`, it));

      const diffs = [], itemDiffs = [], buckets = new Map();
      let winsA = 0, winsB = 0, ties = 0, excluded = 0, sumThinkA = 0, sumThinkB = 0;

      for (const itA of getRunItems(recA)) {
        const itB = bMap.get(`${itA.pillarId.toLowerCase()}__${itA.itemId.toLowerCase()}`);
        if (!itB) continue;
        if (!buckets.has(itA.pillarId)) buckets.set(itA.pillarId, { skipped: 0, a: [], b: [] });
        const bk = buckets.get(itA.pillarId);
        if (itA.skippedDueToContextLimit || itB.skippedDueToContextLimit) {
          excluded++; bk.skipped++; continue;
        }
        bk.a.push(itA.scoreBps); bk.b.push(itB.scoreBps);
        const d = itA.scoreBps - itB.scoreBps;
        diffs.push(d);
        if (d > 0) winsA++; else if (d < 0) winsB++; else ties++;
        sumThinkA += itA.estimatedThinkingTokens || 0;
        sumThinkB += itB.estimatedThinkingTokens || 0;
        itemDiffs.push({
          itemId: itA.itemId, pillarId: itA.pillarId, category: itA.category, tier: itA.tier,
          scoreABps: itA.scoreBps, scoreBBps: itB.scoreBps, diffBps: d,
          thinkingTokensA: itA.estimatedThinkingTokens || 0, thinkingTokensB: itB.estimatedThinkingTokens || 0
        });
      }

      if (pre && itemDiffs.length === 0) return pre;

      function exactSignP(wa, wb) {
        const n = wa + wb;
        if (n <= 0) return 10000;
        const k = Math.min(wa, wb);
        let cdf = 0, binom = 1;
        for (let i = 0; i <= k; i++) {
          if (i > 0) binom = binom * (n - i + 1) / i;
          cdf += binom;
        }
        const p = Math.min(1, 2 * cdf / Math.pow(2, n));
        return Math.round(p * 10000);
      }

      function cliffs(xs, ys) {
        if (!xs.length || !ys.length) return 0;
        let gt = 0, lt = 0;
        for (const x of xs) for (const y of ys) { if (x > y) gt++; else if (x < y) lt++; }
        return roundEven((gt - lt) * 10000, xs.length * ys.length);
      }

      function cliffsMag(d) {
        const a = Math.abs(d);
        if (a < 1470) return 'negligible';
        if (a < 3300) return 'small';
        if (a < 4740) return 'medium';
        return 'large';
      }

      const rawPillars = [];
      for (const pm of PILLAR_META) {
        const bk = buckets.get(pm.id);
        if (!bk) continue;
        let pwA = 0, pwB = 0, pT = 0, sumD = 0, sumA = 0, sumB = 0;
        for (let i = 0; i < bk.a.length; i++) {
          const d = bk.a[i] - bk.b[i];
          sumA += bk.a[i]; sumB += bk.b[i]; sumD += d;
          if (d > 0) pwA++; else if (d < 0) pwB++; else pT++;
        }
        const n = bk.a.length;
        const rawP = exactSignP(pwA, pwB);
        const cd = cliffs(bk.a, bk.b);
        rawPillars.push({
          pillarId: pm.id, displayName: pm.name, sharedItems: n, excludedSkippedItems: bk.skipped,
          meanScoreABps: n ? roundEven(sumA, n) : 0, meanScoreBBps: n ? roundEven(sumB, n) : 0,
          meanDiffBps: n ? roundEven(sumD, n) : 0, winsA: pwA, winsB: pwB, ties: pT,
          cliffsDeltaBps: cd, cliffsMagnitude: cliffsMag(cd), exactSignPValueBps: rawP, holmAdjustedPValueBps: rawP
        });
      }

      const idxOrder = rawPillars.map((p, i) => ({ i, p: p.exactSignPValueBps })).sort((a, b) => a.p - b.p);
      let prevAdj = 0;
      idxOrder.forEach((item, rank) => {
        const mult = idxOrder.length - rank;
        const adj = Math.max(prevAdj, Math.min(10000, item.p * mult));
        prevAdj = adj;
        rawPillars[item.i].holmAdjustedPValueBps = adj;
      });

      const nAll = diffs.length;
      const meanDiff = nAll ? roundEven(diffs.reduce((a, b) => a + b, 0), nAll) : 0;
      const signP = exactSignP(winsA, winsB);
      const overallCliffs = pre ? pre.cliffsDeltaBps : cliffs(itemDiffs.map(x => x.scoreABps), itemDiffs.map(x => x.scoreBBps));
      const bootLo = pre ? pre.bootstrap95LowerBps : meanDiff;
      const bootHi = pre ? pre.bootstrap95UpperBps : meanDiff;
      const lblA = `${recA.modelFamily} (${recA.quant}) [${recA.effectiveReasoningLevel}]`;
      const lblB = `${recB.modelFamily} (${recB.quant}) [${recB.effectiveReasoningLevel}]`;
      const verdict = pre ? pre.statisticalVerdict : (nAll === 0
        ? 'Keine gemeinsamen Items gefunden.'
        : `${signP <= 500 ? 'Signifikanter Unterschied' : 'Kein signifikanter Unterschied bei α=0.05'} (Diff ${(meanDiff / 100).toFixed(2)} pp, Sign p=${(signP / 10000).toFixed(4)}, Cliff's δ=${(overallCliffs / 10000).toFixed(3)} [${cliffsMag(overallCliffs)}]).`);

      return {
        labelA: lblA, labelB: lblB, recordIdA: recA.recordId, recordIdB: recB.recordId,
        sharedExecutedItems: nAll, excludedContextSkippedItems: excluded,
        meanDiffBps: meanDiff, bootstrap95LowerBps: bootLo, bootstrap95UpperBps: bootHi,
        cliffsDeltaBps: overallCliffs, cliffsMagnitude: cliffsMag(overallCliffs),
        winsA, winsB, ties, exactSignPValueBps: signP,
        meanThinkingTokensA: nAll ? roundEven(sumThinkA, nAll) : 0,
        meanThinkingTokensB: nAll ? roundEven(sumThinkB, nAll) : 0,
        meanThinkingTokensDiff: nAll ? roundEven(sumThinkA - sumThinkB, nAll) : 0,
        pillarComparisons: rawPillars, itemDiffs, statisticalVerdict: verdict
      };
    }

    function renderPairedSection(scopedRuns) {
      const el = document.getElementById('paired-section-container');
      if (scopedRuns.length < 2) {
        el.innerHTML = '<div class="empty-state">Mindestens 2 Runs im aktuellen Scope erforderlich für paarweise Lean-4-Statistik.</div>';
        ENLARGE_SPECS.delete('pair-butterfly');
        return;
      }

      const pq = state.pairRunSearch.trim().toLowerCase();
      const filteredRuns = !pq ? scopedRuns : scopedRuns.filter(r => `${r.modelFamily} ${r.quant} ${r.backend} ${r.kvCacheKey} ${r.effectiveReasoningLevel}`.toLowerCase().includes(pq));
      const pool = filteredRuns.length >= 2 ? filteredRuns : scopedRuns;

      if (!state.pairRecordA || !scopedRuns.some(r => r.recordId === state.pairRecordA)) state.pairRecordA = pool[0].recordId;
      if (!state.pairRecordB || !scopedRuns.some(r => r.recordId === state.pairRecordB) || state.pairRecordB === state.pairRecordA) {
        state.pairRecordB = (pool.find(r => r.recordId !== state.pairRecordA) || scopedRuns.find(r => r.recordId !== state.pairRecordA) || scopedRuns[0]).recordId;
      }

      const baseCounts = new Map();
      scopedRuns.forEach(r => {
        const k = `${r.modelFamily} (${r.quant}) · ${r.backend} · ${r.kvCacheKey} [${r.effectiveReasoningLevel}]`;
        baseCounts.set(k, (baseCounts.get(k) || 0) + 1);
      });
      const optsFor = selId => {
        const hasSel = pool.some(r => r.recordId === selId);
        const list = hasSel ? pool : [scopedRuns.find(r => r.recordId === selId), ...pool].filter(Boolean);
        return list.map(r => {
          const base = `${r.modelFamily} (${r.quant}) · ${r.backend} · ${r.kvCacheKey} [${r.effectiveReasoningLevel}]`;
          const stamp = baseCounts.get(base) > 1 ? ` · ${fmtRunShortTime(r)}` : '';
          return `<option value="${esc(r.recordId)}"${r.recordId === selId ? ' selected' : ''}>${esc(base)}${esc(stamp)} (${fmtPct(effectiveCompositesForRun(r).harmonic)})</option>`;
        }).join('');
      };

      const curA = scopedRuns.find(r => r.recordId === state.pairRecordA) || scopedRuns[0];
      const otherBackendMatch = scopedRuns.find(r =>
        r.recordId !== curA.recordId
        && String(r.modelGroupKey || r.modelFamily).toLowerCase() === String(curA.modelGroupKey || curA.modelFamily).toLowerCase()
        && normReason(r.effectiveReasoningLevel) === normReason(curA.effectiveReasoningLevel)
        && String(r.backend || '').toLowerCase() !== String(curA.backend || '').toLowerCase());

      const pairSearchField = scopedRuns.length > 10
        ? `<div class="control-field"><label for="pair-run-search">Läufe filtern (${pool.length}/${scopedRuns.length})</label><input type="search" id="pair-run-search" placeholder="Modell / Backend / Level..." value="${esc(state.pairRunSearch)}" /></div>`
        : '';

      el.innerHTML = `
        <div class="pair-selectors">
          ${pairSearchField}
          <div class="control-field"><label for="pair-run-a">Konfiguration A (+)</label><select id="pair-run-a">${optsFor(state.pairRecordA)}</select></div>
          <div class="control-field"><label for="pair-run-b">Konfiguration B (Baseline −)</label><select id="pair-run-b">${optsFor(state.pairRecordB)}</select></div>
          <div style="display:flex;gap:6px;flex-wrap:wrap;">
            <button type="button" class="btn" id="pair-swap-btn">⇄ A ↔ B</button>
            ${otherBackendMatch ? `<button type="button" class="btn btn-accent" id="pair-backend-btn" title="Vergleicht Lauf A direkt mit demselben Modell auf dem anderen Backend">⚡ ${esc(curA.backend)} vs. ${esc(otherBackendMatch.backend)}</button>` : ''}
          </div>
        </div>
        <div id="pair-detail"></div>`;

      const pSearchEl = document.getElementById('pair-run-search');
      if (pSearchEl) pSearchEl.addEventListener('input', e => {
        const pos = e.target.selectionStart ?? e.target.value.length;
        state.pairRunSearch = e.target.value;
        renderPairedSection(latestScopedRuns);
        const nxt = document.getElementById('pair-run-search');
        if (nxt) { nxt.focus(); try { nxt.setSelectionRange(pos, pos); } catch {} }
      });
      document.getElementById('pair-run-a').addEventListener('change', e => {
        const nextA = e.target.value;
        if (nextA === state.pairRecordB) state.pairRecordB = state.pairRecordA;
        state.pairRecordA = nextA;
        renderPairedSection(latestScopedRuns);
      });
      document.getElementById('pair-run-b').addEventListener('change', e => {
        const nextB = e.target.value;
        if (nextB === state.pairRecordA) state.pairRecordA = state.pairRecordB;
        state.pairRecordB = nextB;
        renderPairedSection(latestScopedRuns);
      });
      document.getElementById('pair-swap-btn').addEventListener('click', () => { [state.pairRecordA, state.pairRecordB] = [state.pairRecordB, state.pairRecordA]; renderPairedSection(latestScopedRuns); });
      const pBackBtn = document.getElementById('pair-backend-btn');
      if (pBackBtn && otherBackendMatch) pBackBtn.addEventListener('click', () => { state.pairRecordB = otherBackendMatch.recordId; renderPairedSection(latestScopedRuns); });

      const recA = scopedRuns.find(r => r.recordId === state.pairRecordA) || scopedRuns[0];
      const recB = scopedRuns.find(r => r.recordId === state.pairRecordB) || scopedRuns[1];
      const p = computeDynamicPair(recA, recB);

      const pcs = p.pillarComparisons || [];
      const renderButterflyCard = (box, isModal) => {
        if (!isModal) {
          box.className = 'chart-box expandable';
          box.dataset.helpTopic = 'chart_butterfly';
          box.dataset.enlargeKey = 'pair-butterfly';
        }
        const titleHtml = isModal ? '' : `<div class="chart-title"><span class="chart-title-left">Säulen-Delta Butterfly-Diagramm (A − B) ${helpBtn('chart_butterfly')}</span><span class="chart-actions"><span class="badge" data-tip="holm_p" style="cursor:pointer">★ = p_Holm ≤ 0.05</span>${expandBtn('Butterfly vergrößern')}</span></div><p class="chart-sub">Grün rechts = A besser · Rot links = B besser · Kurze Balken (< 2–3 pp) sind meist Rauschen.</p>`;
        box.innerHTML = `${titleHtml}${makeZoomStageHtml('Mausrad = X-Zoom · Ziehen = Pan')}`;

        const bw = 640, padL = 148, padR = 26, padT = 22, padB = 28, rowH = 38;
        const bh = padT + Math.max(1, pcs.length) * rowH + padB;
        const plotW = bw - padL - padR, plotH = bh - padT - padB;
        const maxAbsPp = Math.max(16, Math.ceil(Math.max(...pcs.map(x => Math.abs(x.meanDiffBps) / 100), 10) * 1.25));
        const spec = {
          stateKey: 'pairButterfly',
          width: bw, height: bh, padL, padR, padT, padB,
          zoomAxes: 'x',
          baseDomain: { xMin: -maxAbsPp, xMax: maxAbsPp },
          maxZoom: 16,
          formatReadout: (view, sc) => sc > 1.02 ? `${fmtAxisNum(view.xMin, 1)} bis ${fmtAxisNum(view.xMax, 1)} pp · ${Math.round(sc * 100)}%` : 'Mausrad = X-Zoom · Ziehen = Pan',
          renderSvg: (view, clipId) => {
            const spanX = Math.max(1e-6, view.xMax - view.xMin);
            const xForPp = pp => padL + ((pp - view.xMin) / spanX) * plotW;
            const ticks = computeNiceTicks(view.xMin, view.xMax, 6);
            const midX = xForPp(0);

            let svg = `<svg viewBox="0 0 ${bw} ${bh}" width="100%" style="max-width:${bw}px;height:auto;">`;
            svg += `<defs><clipPath id="${clipId}"><rect x="${padL}" y="${padT}" width="${plotW}" height="${plotH}" /></clipPath></defs>`;
            svg += `<g clip-path="url(#${clipId})">`;
            ticks.minor.forEach(v => svg += `<line x1="${xForPp(v).toFixed(1)}" y1="${padT}" x2="${xForPp(v).toFixed(1)}" y2="${bh - padB}" stroke="var(--grid-line-minor)" stroke-dasharray="2,3" />`);
            ticks.major.forEach(v => svg += `<line x1="${xForPp(v).toFixed(1)}" y1="${padT}" x2="${xForPp(v).toFixed(1)}" y2="${bh - padB}" stroke="var(--grid-line)" />`);
            svg += `<line x1="${midX.toFixed(1)}" y1="${padT}" x2="${midX.toFixed(1)}" y2="${bh - padB}" stroke="var(--border-strong)" stroke-width="1.5" />`;

            pcs.forEach((pc, idx) => {
              const y = padT + idx * rowH + 6;
              const diffPp = pc.meanDiffBps / 100;
              const xVal = xForPp(diffPp);
              const isPos = diffPp >= 0;
              const bx = Math.min(midX, xVal);
              const barW = Math.max(2, Math.abs(xVal - midX));
              const fill = isPos ? 'var(--green)' : 'var(--rose)';
              const sig = pc.holmAdjustedPValueBps <= 500 ? ' ★' : '';
              const absDiffPp = Math.abs(diffPp);
              const relHint = pc.holmAdjustedPValueBps <= 500
                ? '★ Statistisch belastbarer Unterschied (kein Rauschen)'
                : (absDiffPp < 2.5 ? 'Unter 2,5 pp — praktisch Gleichstand / Messrauschen' : 'Optischer Trend, aber statistisch noch nicht gesichert (Holm p > 0.05)');
              const tip = esc(`<strong>${esc(pc.displayName)}${sig}</strong><br/>A: ${fmtPct(pc.meanScoreABps)} vs B: ${fmtPct(pc.meanScoreBBps)}<br/>Diff: ${(diffPp >= 0 ? '+' : '') + diffPp.toFixed(2)} pp<br/>Holm p: ${(pc.holmAdjustedPValueBps / 10000).toFixed(4)} · Cliff's δ: ${(pc.cliffsDeltaBps / 10000).toFixed(3)}<br/><b>Einordnung:</b> ${relHint}`);
              svg += `<rect x="${bx.toFixed(1)}" y="${y}" width="${barW.toFixed(1)}" height="18" rx="3" fill="${fill}" data-tip-custom="${tip}" style="cursor:help" />`;
              const lx = isPos ? bx + barW + 6 : bx - 6;
              const anchor = isPos ? 'start' : 'end';
              svg += `<text x="${lx.toFixed(1)}" y="${y + 13}" fill="var(--text-muted)" font-size="10" class="mono" text-anchor="${anchor}">${(diffPp >= 0 ? '+' : '') + diffPp.toFixed(1)} pp</text>`;
            });
            svg += '</g>';

            svg += `<line x1="${padL}" y1="${padT}" x2="${padL}" y2="${bh - padB}" stroke="var(--border-strong)" />`;
            svg += `<line x1="${padL}" y1="${bh - padB}" x2="${bw - padR}" y2="${bh - padB}" stroke="var(--border-strong)" />`;
            if (midX >= padL + 35 && midX <= padL + plotW - 35) {
              svg += `<text x="${(midX - 8).toFixed(1)}" y="14" fill="var(--rose-text)" font-size="9.8" text-anchor="end">← B besser</text>`;
              svg += `<text x="${(midX + 8).toFixed(1)}" y="14" fill="var(--green-text)" font-size="9.8" text-anchor="start">A besser →</text>`;
            }
            ticks.major.forEach(v => {
              const x = xForPp(v);
              svg += `<line x1="${x.toFixed(1)}" y1="${bh - padB}" x2="${x.toFixed(1)}" y2="${bh - padB + 4}" stroke="var(--border-strong)" />`;
              svg += `<text x="${x.toFixed(1)}" y="${bh - 9}" fill="var(--text-dim)" font-size="9.8" text-anchor="middle">${v > 0 ? '+' : ''}${fmtAxisNum(v, ticks.step)}</text>`;
            });
            pcs.forEach((pc, idx) => {
              const y = padT + idx * rowH + 6;
              const sig = pc.holmAdjustedPValueBps <= 500 ? ' ★' : '';
              svg += `<text x="${padL - 8}" y="${y + 13}" fill="var(--text)" font-size="10.6" font-weight="600" text-anchor="end">${esc(pc.displayName)}${sig}</text>`;
            });
            svg += '</svg>';
            return svg;
          }
        };
        mountInnerZoomChart(box.querySelector('.xy-zoom-stage'), spec, {
          wheelAlwaysZooms: isModal,
          chartKey: (isModal ? 'modal-' : '') + 'pairButterfly'
        });
      };

      const hmGroups = PILLAR_META.map(pm => {
        const items = (p.itemDiffs || []).filter(d => d.pillarId.toLowerCase() === pm.id);
        if (!items.length) return '';
        const cells = items.map(it => {
          const bg = it.diffBps > 0 ? 'rgba(16,185,129,0.75)' : (it.diffBps < 0 ? 'rgba(244,63,94,0.78)' : (it.scoreABps >= 8500 ? 'rgba(56,189,248,0.28)' : 'rgba(148,163,184,0.22)'));
          const fg = it.diffBps !== 0 ? '#ffffff' : 'var(--text)';
          const sym = it.diffBps > 0 ? '+' : (it.diffBps < 0 ? '−' : '·');
          const tip = esc(`<strong>${esc(it.itemId)} (${esc(pm.name)})</strong><br/>A: <strong>${fmtPct(it.scoreABps)}</strong> · B: <strong>${fmtPct(it.scoreBBps)}</strong><br/>Diff: ${(it.diffBps >= 0 ? '+' : '') + (it.diffBps / 100).toFixed(1)} pp · Think ${it.thinkingTokensA} vs ${it.thinkingTokensB}`);
          return `<div class="hm-cell" style="background:${bg};color:${fg}" data-tip-custom="${tip}">${sym}</div>`;
        }).join('');
        return `<div class="heatmap-group"><div class="heatmap-label">${esc(pm.name)} (${items.length} gemeinsame Items)</div><div class="heatmap-cells">${cells}</div></div>`;
      }).join('');

      const pRows = pcs.map(pc => `
        <tr>
          <td><strong>${esc(pc.displayName)}</strong></td>
          <td class="num mono">${pc.sharedItems} (${pc.excludedSkippedItems} skip)</td>
          <td class="num mono">${fmtPct(pc.meanScoreABps)}</td>
          <td class="num mono">${fmtPct(pc.meanScoreBBps)}</td>
          <td class="num mono">${(pc.meanDiffBps >= 0 ? '+' : '') + (pc.meanDiffBps / 100).toFixed(2)} pp</td>
          <td class="num mono">${pc.winsA} / ${pc.winsB} / ${pc.ties}</td>
          <td class="num mono" data-tip="cliffs">${(pc.cliffsDeltaBps / 10000).toFixed(3)} (${esc(pc.cliffsMagnitude)})</td>
          <td class="num mono">${(pc.exactSignPValueBps / 10000).toFixed(4)}</td>
          <td class="num mono" data-tip="cliffs"><strong>${(pc.holmAdjustedPValueBps / 10000).toFixed(4)}</strong></td>
        </tr>`).join('');

      const absOverallPp = Math.abs(p.meanDiffBps) / 100;
      const leader = p.meanDiffBps >= 0 ? 'Konfiguration A' : 'Konfiguration B';
      const plainSummary = p.sharedExecutedItems === 0
        ? 'Keine gemeinsamen Aufgaben vorhanden — daher kein fairer Direktvergleich möglich.'
        : (p.exactSignPValueBps <= 500
          ? `✅ <strong>Klartext:</strong> ${leader} ist hier um <strong>${absOverallPp.toFixed(1)} Prozentpunkte</strong> besser — und der Vorteil ist statistisch abgesichert (p=${(p.exactSignPValueBps / 10000).toFixed(4)}, kein bloßes Rauschen).`
          : (absOverallPp < 2.0
            ? `⚖️ <strong>Klartext:</strong> Nur ${absOverallPp.toFixed(1)} Prozentpunkte Unterschied (p=${(p.exactSignPValueBps / 10000).toFixed(4)}) — das liegt voll im normalen Messrauschen. Im Alltag sind beide praktisch gleich stark.`
            : `🔍 <strong>Klartext:</strong> ${leader} liegt zwar um ${absOverallPp.toFixed(1)} Prozentpunkte vorne, aber der Vorzeichentest (p=${(p.exactSignPValueBps / 10000).toFixed(4)}, Bilanz ${p.winsA} vs. ${p.winsB}) ist noch nicht sicher unter 0.05 — schau in die Heatmap rechts.`));

      document.getElementById('pair-detail').innerHTML = `
        <div class="verdict-box">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
            <span><strong>Lean-4 Verdict:</strong> ${esc(p.statisticalVerdict)}</span>
            ${helpBtn('verdict_explain')}
          </div>
          <div class="verdict-plain">${plainSummary}</div>
          <div style="color:var(--text-muted);margin-top:6px;font-size:0.78rem;">Gemeinsame Aufgaben: ${p.sharedExecutedItems} · Ausgeschlossen (Ctx-Skip): ${p.excludedContextSkippedItems} · Bilanz A/B/Gleich: ${p.winsA}/${p.winsB}/${p.ties} · Think-Tok A vs B: ${p.meanThinkingTokensA} vs ${p.meanThinkingTokensB} (${p.meanThinkingTokensDiff >= 0 ? '+' : ''}${p.meanThinkingTokensDiff})</div>
        </div>
        <div class="chart-grid-2" style="margin-bottom:12px;">
          <div id="pair-butterfly-box"></div>
          <div class="chart-box expandable" data-help-topic="chart_heatmap"><div class="chart-title"><span class="chart-title-left">Item-Level Diff-Heatmap (+ = A gewinnt · − = B gewinnt) ${helpBtn('chart_heatmap')}</span><span class="chart-actions"><span class="badge" data-tip="shared_items" style="cursor:pointer">${p.sharedExecutedItems} Items</span>${expandBtn('Heatmap vergrößern')}</span></div><p class="chart-sub">Jedes Kästchen ist 1 Aufgabe — hovern zeigt Score A vs. B und Denkzeit.</p><div style="margin-top:6px">${hmGroups || '<div class="empty-state">Keine Item-Diffs im Archiv-Bundle enthalten.</div>'}</div></div>
        </div>
        <div class="chart-box expandable" data-help-topic="verdict_explain">
          <div class="chart-title"><span class="chart-title-left">Paarvergleich Statistik-Tabelle (A vs. B je Säule) ${helpBtn('verdict_explain')}</span><span class="chart-actions">${expandBtn('Paarvergleich-Tabelle vergrößern')}</span></div>
          <div class="table-wrap">
            <table>
              <thead><tr><th data-tip="harmonic">Säule</th><th class="num" data-tip="shared_items">Shared (Skip)</th><th class="num" data-tip="delta_pp">Mean A</th><th class="num" data-tip="delta_pp">Mean B</th><th class="num" data-tip="delta_pp">Diff (A−B)</th><th class="num" data-tip="wlt">W / L / T</th><th class="num" data-tip="cliffs">Cliff's δ</th><th class="num" data-tip="sign_p">Sign p</th><th class="num" data-tip="holm_p">Holm p</th></tr></thead>
              <tbody>${pRows}</tbody>
            </table>
          </div>
        </div>`;

      const bfBox = document.getElementById('pair-butterfly-box');
      renderButterflyCard(bfBox, false);
      ENLARGE_SPECS.set('pair-butterfly', {
        title: 'Säulen-Delta Butterfly-Diagramm (A − B)',
        sub: 'Mausrad = X-Zoom · Säulennamen links bleiben fixiert & pp-Skala aktualisiert sich',
        helpTopic: 'chart_butterfly',
        render: target => renderButterflyCard(target, true)
      });
    }

    // Preview Modal Logic
    const modal = document.getElementById('preview-modal');
    const modalFrames = document.getElementById('modal-frames');
    const modalTitle = document.getElementById('modal-title');
    const modalSub = document.getElementById('modal-subtitle');
    const modalOpenTab = document.getElementById('modal-open-tab');
    let activeUrls = [];

    function openPreviewModal(title, urlA, urlB, labelA, labelB) {
      modalTitle.textContent = title;
      modalSub.textContent = urlB ? `${labelA} vs. ${labelB}` : labelA;
      modalOpenTab.href = urlA;
      activeUrls = urlB ? [{ url: urlA, label: labelA }, { url: urlB, label: labelB }] : [{ url: urlA, label: labelA }];
      modalFrames.className = urlB ? 'modal-frames split' : 'modal-frames';
      modalFrames.innerHTML = activeUrls.map((u, i) => `
        <div class="modal-frame-col">
          <div class="modal-frame-head"><span>${esc(u.label)}</span><a href="${esc(u.url)}" target="_blank" rel="noopener" style="color:var(--accent)">↗ Tab</a></div>
          <iframe src="${esc(u.url)}" title="${esc(title)} (${esc(u.label)})" sandbox="allow-scripts allow-same-origin allow-forms allow-modals"></iframe>
        </div>`).join('');
      modal.classList.add('open');
    }
    function closePreviewModal() {
      modal.classList.remove('open');
      modalFrames.innerHTML = '';
    }
    document.getElementById('modal-close-btn').addEventListener('click', closePreviewModal);
    document.getElementById('modal-reload-btn').addEventListener('click', () => {
      modalFrames.querySelectorAll('iframe').forEach(fr => { fr.src = fr.src; });
    });
    document.addEventListener('keydown', e => { if (e.key === 'Escape' && modal.classList.contains('open')) closePreviewModal(); });

    // Rich Floating Tooltip + Clickable ? Help Modal & Full Glossary
    const tooltip = document.getElementById('pb-tooltip');
    const helpModal = document.getElementById('pb-help-modal');
    const helpTitle = document.getElementById('help-modal-title');
    const helpBody = document.getElementById('help-modal-body');
    let currentTipTarget = null;

    function buildGlossaryTooltipHtml(g) {
      return `
        <div class="tt-head"><span>${esc(g.title)}</span></div>
        <div class="tt-sec"><strong>Wie entsteht das?</strong> ${esc(g.how)}</div>
        <div class="tt-sec"><strong>Was sagt das aus?</strong> ${esc(g.meaning)}</div>
        <div class="tt-noise"><strong>Relevant vs. Rauschen:</strong> ${esc(g.noise)}</div>
        <div class="tt-good">✓ ${esc(g.good)}</div>
        ${g.formula ? `<span class="tt-formula">${esc(g.formula)}</span>` : ''}
        <div class="tt-hint">Tipp: Klick auf ? öffnet die große Leseansicht</div>`;
    }

    function buildGlossaryModalHtml(g) {
      return `
        <div class="help-block">
          <div class="help-block-title">🔧 Wie entsteht der Wert / die Grafik?</div>
          <div>${esc(g.how)}</div>
        </div>
        <div class="help-block">
          <div class="help-block-title">💡 Was sagt das im Alltag aus?</div>
          <div>${esc(g.meaning)}</div>
        </div>
        <div class="help-block noise-box">
          <div class="help-block-title">📏 Ab wann ist ein Unterschied relevant — und was ist nur Rauschen?</div>
          <div>${esc(g.noise)}</div>
        </div>
        <div class="help-block good-box">
          <div class="help-block-title">🎯 Ziel &amp; Faustregel</div>
          <div>${esc(g.good)}</div>
        </div>
        ${g.formula ? `<div style="font-size:0.78rem;color:var(--text-muted)"><strong>Technik / Formel:</strong> <code class="mono" style="background:var(--bg-subtle);padding:2px 6px;border-radius:4px;color:var(--accent)">${esc(g.formula)}</code></div>` : ''}`;
    }

    function openHelpTopic(key) {
      const g = GLOSSARY[key];
      if (!g) { openFullGlossary(); return; }
      tooltip.classList.remove('visible');
      tooltip.setAttribute('aria-hidden', 'true');
      currentTipTarget = null;
      helpTitle.textContent = g.title;
      helpBody.innerHTML = buildGlossaryModalHtml(g);
      helpModal.classList.add('open');
    }

    function openFullGlossary(initialQuery = '') {
      tooltip.classList.remove('visible');
      tooltip.setAttribute('aria-hidden', 'true');
      currentTipTarget = null;
      helpTitle.textContent = '📚 Alle Kennzahlen & Grafiken — Einfach erklärt';
      helpBody.innerHTML = `
        <input type="search" id="glossary-filter-input" placeholder="Begriff oder Grafik suchen (z. B. Rauschen, RULER, Cliff, Butterfly, Think)..." value="${esc(initialQuery)}" />
        <div class="glossary-search-list" id="glossary-list-box"></div>`;
      const input = document.getElementById('glossary-filter-input');
      const listBox = document.getElementById('glossary-list-box');
      const drawList = () => {
        const q = (input.value || '').trim().toLowerCase();
        const items = Object.entries(GLOSSARY).filter(([k, g]) =>
          !q || [k, g.cat, g.title, g.how, g.meaning, g.noise, g.good].some(s => String(s || '').toLowerCase().includes(q)));
        if (!items.length) {
          listBox.innerHTML = '<div class="empty-state">Kein passender Begriff gefunden.</div>';
          return;
        }
        listBox.innerHTML = items.map(([k, g]) => `
          <div class="glossary-card" data-open-topic="${esc(k)}">
            <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;margin-bottom:4px;">
              <strong>${esc(g.title)}</strong>
              <span class="badge">${esc(g.cat || 'Info')}</span>
            </div>
            <div style="font-size:0.80rem;color:var(--text-muted);margin-bottom:4px;">${esc(g.meaning)}</div>
            <div style="font-size:0.76rem;color:var(--amber-text);"><strong>Rauschen / Relevanz:</strong> ${esc(g.noise)}</div>
          </div>`).join('');
        listBox.querySelectorAll('[data-open-topic]').forEach(card => {
          card.addEventListener('click', () => openHelpTopic(card.dataset.openTopic));
        });
      };
      input.addEventListener('input', drawList);
      drawList();
      helpModal.classList.add('open');
      setTimeout(() => input.focus(), 40);
    }

    function closeHelpModal() {
      helpModal.classList.remove('open');
    }
    document.getElementById('help-close-btn').addEventListener('click', closeHelpModal);
    document.getElementById('help-all-btn').addEventListener('click', () => openFullGlossary());
    document.getElementById('open-glossary-btn').addEventListener('click', () => openFullGlossary());
    helpModal.addEventListener('click', e => { if (e.target === helpModal) closeHelpModal(); });
    document.addEventListener('keydown', e => { if (e.key === 'Escape' && helpModal.classList.contains('open')) closeHelpModal(); });

    function asElement(node) {
      if (!node) return null;
      return node.nodeType === 1 ? node : (node.parentElement || null);
    }

    // Click on any ? button, info-chip, or clickable badge with data-tip opens the pinned help modal
    document.addEventListener('click', e => {
      const el = asElement(e.target);
      if (!el) return;
      const trigger = el.closest('.help-q[data-tip], .info-chip[data-tip], .pill-badge[data-tip], .badge[data-tip]');
      if (!trigger) return;
      e.preventDefault();
      e.stopPropagation();
      const key = trigger.getAttribute('data-tip');
      if (key && GLOSSARY[key]) openHelpTopic(key);
      else openFullGlossary();
    });

    function showTooltip(target, ev) {
      let html = '';
      const key = target.getAttribute('data-tip');
      const custom = target.getAttribute('data-tip-custom');
      if (custom) {
        html = custom;
      } else if (key && GLOSSARY[key]) {
        html = buildGlossaryTooltipHtml(GLOSSARY[key]);
      }
      if (!html) return;
      tooltip.innerHTML = html;
      tooltip.classList.add('visible');
      tooltip.setAttribute('aria-hidden', 'false');
      positionTooltip(ev);
    }
    function positionTooltip(ev) {
      const pad = 14;
      const rect = tooltip.getBoundingClientRect();
      let x = Math.max(pad, ev.clientX + 16), y = Math.max(pad, ev.clientY + 16);
      if (x + rect.width + pad > window.innerWidth) x = Math.max(pad, ev.clientX - rect.width - 14);
      if (y + rect.height + pad > window.innerHeight) y = Math.max(pad, ev.clientY - rect.height - 14);
      tooltip.style.left = x + 'px';
      tooltip.style.top = y + 'px';
    }
    document.addEventListener('pointerover', e => {
      if (helpModal.classList.contains('open')) return;
      const el = asElement(e.target);
      const t = el && el.closest('[data-tip], [data-tip-custom]');
      if (t) { currentTipTarget = t; showTooltip(t, e); }
    });
    document.addEventListener('pointermove', e => {
      if (currentTipTarget && !helpModal.classList.contains('open')) positionTooltip(e);
    });
    document.addEventListener('pointerout', e => {
      if (currentTipTarget && (!e.relatedTarget || !currentTipTarget.contains(e.relatedTarget))) {
        currentTipTarget = null;
        tooltip.classList.remove('visible');
        tooltip.setAttribute('aria-hidden', 'true');
      }
    });

    // True Inner Plot-Area Zoom & Pan Engine (axes stay fixed while inner grid & axis numbers update live)
    window.addEventListener('scroll', () => { lastWindowScrollAt = Date.now(); }, { passive: true });

    function computeNiceTicks(min, max, targetCount = 5) {
      const span = max - min;
      if (!Number.isFinite(span) || span <= 0) return { major: [min], minor: [], step: 1 };
      const roughStep = span / Math.max(2, targetCount);
      const pow10 = Math.pow(10, Math.floor(Math.log10(roughStep)));
      const frac = roughStep / pow10;
      let niceFrac = 1;
      if (frac <= 1.15) niceFrac = 1;
      else if (frac <= 2.2) niceFrac = 2;
      else if (frac <= 2.8) niceFrac = 2.5;
      else if (frac <= 5.5) niceFrac = 5;
      else niceFrac = 10;
      const step = niceFrac * pow10;
      const eps = step * 1e-6;
      const first = Math.ceil((min - eps) / step) * step;
      const major = [];
      for (let v = first; v <= max + eps && major.length < 32; v += step) {
        const clean = Math.abs(v) < eps ? 0 : Number(v.toPrecision(10));
        if (clean >= min - eps && clean <= max + eps) major.push(clean);
      }
      const minor = [];
      const half = step / 2;
      const firstMin = Math.ceil((min - eps) / half) * half;
      for (let v = firstMin; v <= max + eps && minor.length < 64; v += half) {
        const clean = Math.abs(v) < eps ? 0 : Number(v.toPrecision(10));
        if (major.some(m => Math.abs(m - clean) < half * 0.1)) continue;
        if (clean > min + eps && clean < max - eps) minor.push(clean);
      }
      return { major, minor, step };
    }

    function fmtAxisNum(v, step) {
      if (Math.abs(v) < 1e-9) return '0';
      if (Math.abs(v - Math.round(v)) < 1e-5) return String(Math.round(v));
      const s = Math.abs(step || 1);
      if (s >= 1) return v.toFixed(1).replace(/\.0$/, '');
      const exp = Math.ceil(-Math.log10(s));
      const norm = s * Math.pow(10, exp);
      const dec = Math.min(3, Math.max(1, exp + (Math.abs(norm - 2.5) < 0.08 ? 1 : 0)));
      return v.toFixed(dec);
    }

    function fmtCtxLabel(tok) {
      if (RULER_LABELS[tok]) return RULER_LABELS[tok];
      const k = tok / 1024;
      if (Math.abs(k - Math.round(k)) < 0.05) return `${Math.round(k)}k`;
      return `${k.toFixed(1)}k`;
    }

    function computeNiceLog2ContextTicks(xMinLog, xMaxLog, plotW) {
      const spanLog = xMaxLog - xMinLog;
      if (xMinLog <= 15.05 && xMaxLog >= Math.log2(RULER_TIERS[RULER_TIERS.length - 1]) - 0.05) return RULER_TIERS;
      const tokMin = Math.pow(2, xMinLog), tokMax = Math.pow(2, xMaxLog);
      const candidates = [
        32768, 40960, 49152, 57344, 65536, 81920, 98304, 114688,
        131072, 163840, 196608, 229376, 262144, 327680, 393216, 430080, 458752, 524288,
        655360, 786432, 917504, 1048576
      ];
      let inRange = candidates.filter(t => t >= tokMin * 0.995 && t <= tokMax * 1.005);
      if (inRange.length < 2) {
        const kTicks = computeNiceTicks(tokMin / 1024, tokMax / 1024, 5).major;
        inRange = kTicks.map(k => Math.round(k * 1024)).filter(t => t >= 1024);
      }
      const xPx = t => ((Math.log2(t) - xMinLog) / Math.max(1e-6, spanLog)) * plotW;
      const out = [];
      for (const t of inRange) {
        const px = xPx(t);
        if (!out.length) { out.push(t); continue; }
        const prev = out[out.length - 1];
        if (px - xPx(prev) >= 44) {
          out.push(t);
        } else if (RULER_TIERS.includes(t) && !RULER_TIERS.includes(prev)) {
          out[out.length - 1] = t;
        }
      }
      return out;
    }

    function hideActiveTooltip() {
      currentTipTarget = null;
      tooltip.classList.remove('visible');
      tooltip.setAttribute('aria-hidden', 'true');
    }

    function mountInnerZoomChart(stageEl, spec, opts = {}) {
      if (!stageEl || !spec) return;
      const wheelAlwaysZooms = Boolean(opts.wheelAlwaysZooms);
      const chartKey = opts.chartKey || '';
      const width = spec.width, height = spec.height;
      const padL = spec.padL, padR = spec.padR, padT = spec.padT, padB = spec.padB;
      const plotW = Math.max(1, width - padL - padR);
      const plotH = Math.max(1, height - padT - padB);
      const base = spec.baseDomain;
      const zoomAxes = spec.zoomAxes || 'xy';
      const maxZoom = spec.maxZoom || 20;

      const makeBaseView = () => zoomAxes === 'radial'
        ? { rMin: base.rMin, rMax: base.rMax }
        : (zoomAxes === 'x'
          ? { xMin: base.xMin, xMax: base.xMax }
          : { xMin: base.xMin, xMax: base.xMax, yMin: base.yMin, yMax: base.yMax });

      let view = makeBaseView();
      if (chartKey && ZOOM_VIEW_STATE.has(chartKey)) {
        const saved = ZOOM_VIEW_STATE.get(chartKey);
        const sameBase = saved && saved.baseSig === JSON.stringify(base);
        if (sameBase && saved.view) {
          view = { ...saved.view };
        }
      }

      const svgHost = stageEl.querySelector('.xy-svg-host');
      const resetBtn = stageEl.querySelector('.xy-reset-btn');
      const readoutEl = stageEl.querySelector('.xy-zoom-readout');
      const clipId = `pb-clip-${++clipCounter}`;

      function currentScale() {
        if (zoomAxes === 'radial') {
          return (base.rMax - base.rMin) / Math.max(1e-6, view.rMax - view.rMin);
        }
        const sx = (base.xMax - base.xMin) / Math.max(1e-9, view.xMax - view.xMin);
        if (zoomAxes === 'x') return sx;
        const sy = (base.yMax - base.yMin) / Math.max(1e-9, view.yMax - view.yMin);
        return Math.max(sx, sy);
      }

      function saveViewState() {
        if (!chartKey) return;
        ZOOM_VIEW_STATE.set(chartKey, { baseSig: JSON.stringify(base), view: { ...view } });
      }

      function renderView() {
        if (svgHost) svgHost.innerHTML = spec.renderSvg(view, clipId);
        const sc = currentScale();
        const zoomed = sc > 1.015;
        stageEl.dataset.zoomed = zoomed ? '1' : '0';
        if (resetBtn) resetBtn.textContent = zoomed ? `↺ Reset (${Math.round(sc * 100)}%)` : '↺ Reset';
        if (readoutEl) readoutEl.textContent = spec.formatReadout ? spec.formatReadout(view, sc) : (zoomed ? `${Math.round(sc * 100)}%` : 'Mausrad = Zoom');
        saveViewState();
      }

      function clientToPlotFrac(clientX, clientY) {
        const svg = svgHost && svgHost.querySelector('svg');
        if (!svg) return { fx: 0.5, fy: 0.5 };
        const ctm = svg.getScreenCTM && svg.getScreenCTM();
        let px, py;
        if (ctm && ctm.a > 0 && ctm.d > 0) {
          const pt = svg.createSVGPoint();
          pt.x = clientX; pt.y = clientY;
          const p = pt.matrixTransform(ctm.inverse());
          px = p.x; py = p.y;
        } else {
          const rect = svg.getBoundingClientRect();
          px = rect.width > 0 ? ((clientX - rect.left) / rect.width) * width : (padL + plotW / 2);
          py = rect.height > 0 ? ((clientY - rect.top) / rect.height) * height : (padT + plotH / 2);
        }
        return {
          fx: Math.max(0, Math.min(1, (px - padL) / plotW)),
          fy: Math.max(0, Math.min(1, (py - padT) / plotH))
        };
      }

      function zoomAround(factorX, factorY, fx = 0.5, fy = 0.5) {
        hideActiveTooltip();
        if (zoomAxes === 'radial') {
          const factor = factorX !== 1 ? factorX : factorY;
          const baseSpan = base.rMax - base.rMin;
          const curSpan = view.rMax - view.rMin;
          const minSpan = baseSpan / maxZoom;
          const newSpan = Math.max(minSpan, Math.min(baseSpan, curSpan / factor));
          view.rMax = base.rMax;
          view.rMin = base.rMax - newSpan;
          renderView();
          return;
        }
        if (factorX !== 1) {
          const baseSpanX = base.xMax - base.xMin;
          const curSpanX = view.xMax - view.xMin;
          const minSpanX = baseSpanX / maxZoom;
          const newSpanX = Math.max(minSpanX, Math.min(baseSpanX, curSpanX / factorX));
          const anchorX = view.xMin + fx * curSpanX;
          let nxMin = anchorX - fx * newSpanX;
          let nxMax = nxMin + newSpanX;
          if (nxMin < base.xMin) { nxMin = base.xMin; nxMax = nxMin + newSpanX; }
          if (nxMax > base.xMax) { nxMax = base.xMax; nxMin = nxMax - newSpanX; }
          view.xMin = Math.max(base.xMin, nxMin);
          view.xMax = Math.min(base.xMax, nxMax);
        }
        if (zoomAxes === 'xy' && factorY !== 1) {
          const baseSpanY = base.yMax - base.yMin;
          const curSpanY = view.yMax - view.yMin;
          const minSpanY = baseSpanY / maxZoom;
          const newSpanY = Math.max(minSpanY, Math.min(baseSpanY, curSpanY / factorY));
          const anchorY = view.yMax - fy * curSpanY;
          let nyMax = anchorY + fy * newSpanY;
          let nyMin = nyMax - newSpanY;
          if (nyMin < base.yMin) { nyMin = base.yMin; nyMax = nyMin + newSpanY; }
          if (nyMax > base.yMax) { nyMax = base.yMax; nyMin = nyMax - newSpanY; }
          view.yMin = Math.max(base.yMin, nyMin);
          view.yMax = Math.min(base.yMax, nyMax);
        }
        renderView();
      }

      function resetZoom() {
        hideActiveTooltip();
        view = makeBaseView();
        renderView();
      }

      renderView();

      if (stageEl.dataset.zpBound === '1') return;
      stageEl.dataset.zpBound = '1';
      stageEl.addEventListener('dragstart', ev => ev.preventDefault());

      stageEl.querySelectorAll('.xy-zbtn').forEach(btn => {
        btn.addEventListener('click', ev => {
          ev.preventDefault();
          ev.stopPropagation();
          suppressNextEnlargeUntil = Date.now() + 250;
          const act = btn.dataset.zact;
          if (act === 'in') zoomAround(1.45, 1.45, 0.5, 0.5);
          else if (act === 'out') zoomAround(1 / 1.45, 1 / 1.45, 0.5, 0.5);
          else if (act === 'reset') resetZoom();
        });
      });

      stageEl.addEventListener('wheel', ev => {
        const isZoomed = currentScale() > 1.015;
        const wantsZoomIn = ev.deltaY < 0;
        const recentlyScrollingPage = (Date.now() - lastWindowScrollAt) < 220;
        if (!wheelAlwaysZooms && !isZoomed && !ev.ctrlKey && !ev.shiftKey && !ev.altKey) {
          if (!wantsZoomIn || recentlyScrollingPage) return;
        }
        ev.preventDefault();
        ev.stopPropagation();
        const { fx, fy } = clientToPlotFrac(ev.clientX, ev.clientY);
        const f = ev.deltaY < 0 ? 1.28 : (1 / 1.28);
        const factorX = ev.altKey && zoomAxes === 'xy' ? 1 : f;
        const factorY = ev.shiftKey && zoomAxes === 'xy' ? 1 : f;
        zoomAround(factorX, factorY, fx, fy);
      }, { passive: false });

      stageEl.addEventListener('dblclick', ev => {
        const el = asElement(ev.target);
        if (el && el.closest('.xy-zoom-bar')) return;
        ev.preventDefault();
        ev.stopPropagation();
        suppressNextEnlargeUntil = Date.now() + 350;
        const { fx, fy } = clientToPlotFrac(ev.clientX, ev.clientY);
        if (currentScale() > 1.015) resetZoom();
        else zoomAround(2.0, 2.0, fx, fy);
      });

      let dragging = false, moved = false, startClientX = 0, startClientY = 0;
      let startView = null, pxPerUnitX = 1, pxPerUnitY = 1, rafId = 0;

      stageEl.addEventListener('pointerdown', ev => {
        if (zoomAxes === 'radial') return;
        const el = asElement(ev.target);
        if (ev.button !== 0 || (el && el.closest('.xy-zoom-bar'))) return;
        if (currentScale() <= 1.015) return;
        ev.preventDefault();
        dragging = true;
        moved = false;
        startClientX = ev.clientX;
        startClientY = ev.clientY;
        startView = { ...view };
        const svg = svgHost && svgHost.querySelector('svg');
        const ctm0 = svg && svg.getScreenCTM && svg.getScreenCTM();
        if (ctm0 && ctm0.a > 0 && ctm0.d > 0) {
          pxPerUnitX = ctm0.a;
          pxPerUnitY = ctm0.d;
        } else {
          const rect = svg ? svg.getBoundingClientRect() : stageEl.getBoundingClientRect();
          pxPerUnitX = rect.width > 0 ? (rect.width / width) : 1;
          pxPerUnitY = rect.height > 0 ? (rect.height / height) : 1;
        }
        stageEl.classList.add('dragging');
        hideActiveTooltip();
        try { stageEl.setPointerCapture(ev.pointerId); } catch {}
      });

      stageEl.addEventListener('pointermove', ev => {
        if (!dragging || !startView) return;
        ev.preventDefault();
        const dxPx = ev.clientX - startClientX, dyPx = ev.clientY - startClientY;
        if (Math.hypot(dxPx, dyPx) > 3) moved = true;
        const dxSvg = dxPx / pxPerUnitX, dySvg = dyPx / pxPerUnitY;
        const spanX = startView.xMax - startView.xMin;
        let nxMin = startView.xMin - (dxSvg / plotW) * spanX;
        let nxMax = nxMin + spanX;
        if (nxMin < base.xMin) { nxMin = base.xMin; nxMax = nxMin + spanX; }
        if (nxMax > base.xMax) { nxMax = base.xMax; nxMin = nxMax - spanX; }
        view.xMin = Math.max(base.xMin, nxMin);
        view.xMax = Math.min(base.xMax, nxMax);

        if (zoomAxes === 'xy') {
          const spanY = startView.yMax - startView.yMin;
          let nyMin = startView.yMin + (dySvg / plotH) * spanY;
          let nyMax = nyMin + spanY;
          if (nyMin < base.yMin) { nyMin = base.yMin; nyMax = nyMin + spanY; }
          if (nyMax > base.yMax) { nyMax = base.yMax; nyMin = nyMax - spanY; }
          view.yMin = Math.max(base.yMin, nyMin);
          view.yMax = Math.min(base.yMax, nyMax);
        }
        if (!rafId) {
          rafId = requestAnimationFrame(() => {
            rafId = 0;
            renderView();
          });
        }
      });

      const endDrag = ev => {
        if (!dragging) return;
        dragging = false;
        if (rafId) { cancelAnimationFrame(rafId); rafId = 0; renderView(); }
        stageEl.classList.remove('dragging');
        try { stageEl.releasePointerCapture(ev.pointerId); } catch {}
        if (moved) suppressNextEnlargeUntil = Date.now() + 350;
      };
      stageEl.addEventListener('pointerup', endDrag);
      stageEl.addEventListener('pointercancel', endDrag);
    }

    // Enlarged Lightbox Modal (supports live interactive inner zoom, legend toggles & dropdowns)
    const enlargeModal = document.getElementById('pb-enlarge-modal');
    const enlargeTitle = document.getElementById('enlarge-modal-title');
    const enlargeSub = document.getElementById('enlarge-modal-sub');
    const enlargeBody = document.getElementById('enlarge-modal-body');
    const enlargeHelpBtn = document.getElementById('enlarge-help-btn');

    function renderActiveEnlargeModal() {
      if (!activeEnlargeKey || !ENLARGE_SPECS.has(activeEnlargeKey)) return;
      const spec = ENLARGE_SPECS.get(activeEnlargeKey);
      enlargeTitle.textContent = spec.title;
      enlargeSub.textContent = spec.sub;
      activeEnlargeHelpTopic = spec.helpTopic || '';
      enlargeHelpBtn.style.display = (activeEnlargeHelpTopic && GLOSSARY[activeEnlargeHelpTopic]) ? 'inline-flex' : 'none';
      const wrapper = document.createElement('div');
      wrapper.className = 'chart-box';
      enlargeBody.innerHTML = '';
      enlargeBody.appendChild(wrapper);
      spec.render(wrapper);
    }

    function refreshActiveEnlargeModal() {
      if (!enlargeModal.classList.contains('open') || !activeEnlargeKey) return;
      if (ENLARGE_SPECS.has(activeEnlargeKey)) {
        renderActiveEnlargeModal();
      }
    }

    function openEnlargeModalFromBox(box) {
      if (!box) return;
      hideActiveTooltip();
      const key = box.dataset.enlargeKey || '';
      if (key && ENLARGE_SPECS.has(key)) {
        activeEnlargeKey = key;
        renderActiveEnlargeModal();
        enlargeModal.classList.add('open');
        return;
      }

      activeEnlargeKey = '';
      const titleEl = box.querySelector('.chart-title-left') || box.querySelector('.chart-title') || box.querySelector('h2, h3');
      const subEl = box.querySelector('.chart-sub');
      const rawTitle = titleEl ? titleEl.textContent.replace(/\?/g, '').trim() : 'Vergrößerte Ansicht';
      enlargeTitle.textContent = rawTitle;
      enlargeSub.textContent = subEl ? subEl.textContent.trim() : 'Vergrößerte Detailansicht · Hover für Werte & Erklärungen';
      activeEnlargeHelpTopic = box.dataset.helpTopic || '';
      enlargeHelpBtn.style.display = (activeEnlargeHelpTopic && GLOSSARY[activeEnlargeHelpTopic]) ? 'inline-flex' : 'none';

      const clone = box.cloneNode(true);
      clone.removeAttribute('id');
      clone.classList.remove('expandable');
      clone.querySelectorAll('[id]').forEach(n => n.removeAttribute('id'));
      enlargeBody.innerHTML = '';
      enlargeBody.appendChild(clone);
      enlargeModal.classList.add('open');
    }

    function openEnlargeLeaderboard() {
      const lb = document.getElementById('leaderboard-container');
      if (!lb) return;
      activeEnlargeKey = '';
      enlargeTitle.textContent = 'Interaktive Rangliste (Großansicht)';
      enlargeSub.textContent = 'Volle Breite für alle Spalten · Hover über Werte und Spaltenköpfe erklärt jede Kennzahl';
      activeEnlargeHelpTopic = 'noise_guide';
      enlargeHelpBtn.style.display = 'inline-flex';
      const clone = lb.cloneNode(true);
      clone.removeAttribute('id');
      clone.querySelectorAll('[id]').forEach(n => n.removeAttribute('id'));
      clone.querySelectorAll('.pager-bar').forEach(p => p.remove());
      enlargeBody.innerHTML = '';
      enlargeBody.appendChild(clone);
      enlargeModal.classList.add('open');
    }

    function closeEnlargeModal() {
      enlargeModal.classList.remove('open');
      enlargeBody.innerHTML = '';
      activeEnlargeKey = '';
    }
    document.getElementById('enlarge-close-btn').addEventListener('click', closeEnlargeModal);
    enlargeHelpBtn.addEventListener('click', () => { if (activeEnlargeHelpTopic) openHelpTopic(activeEnlargeHelpTopic); });
    enlargeModal.addEventListener('click', e => { if (e.target === enlargeModal) closeEnlargeModal(); });
    document.getElementById('enlarge-leaderboard-btn').addEventListener('click', openEnlargeLeaderboard);
    document.addEventListener('keydown', e => { if (e.key === 'Escape' && enlargeModal.classList.contains('open') && !helpModal.classList.contains('open')) closeEnlargeModal(); });

    function openEnlargeKpiCard(kpiCard) {
      if (!kpiCard) return;
      hideActiveTooltip();
      activeEnlargeKey = '';
      const labelEl = kpiCard.querySelector('.kpi-label .chart-title-left') || kpiCard.querySelector('.kpi-label');
      const rawTitle = labelEl ? labelEl.textContent.replace(/\?/g, '').trim() : 'Kennzahl-Detail';
      const topic = kpiCard.getAttribute('data-tip') || '';
      enlargeTitle.textContent = rawTitle;
      enlargeSub.textContent = 'Vergrößerte Kennzahl-Übersicht & Einordnung';
      activeEnlargeHelpTopic = topic;
      enlargeHelpBtn.style.display = (topic && GLOSSARY[topic]) ? 'inline-flex' : 'none';
      const clone = kpiCard.cloneNode(true);
      clone.removeAttribute('data-tip');
      clone.querySelectorAll('[data-tip], .help-q').forEach(n => {
        if (n.classList.contains('help-q')) n.remove();
        else n.removeAttribute('data-tip');
      });
      clone.style.cursor = 'default';
      clone.style.marginBottom = '14px';
      enlargeBody.innerHTML = '';
      enlargeBody.appendChild(clone);
      if (topic && GLOSSARY[topic]) {
        const explainDiv = document.createElement('div');
        explainDiv.innerHTML = buildGlossaryModalHtml(GLOSSARY[topic]);
        enlargeBody.appendChild(explainDiv);
      }
      enlargeModal.classList.add('open');
    }

    // Delegate click on expand button OR directly on expandable boxes / KPI cards / OneShot previews
    document.addEventListener('click', e => {
      if (Date.now() < suppressNextEnlargeUntil) return;
      const el = asElement(e.target);
      if (!el || enlargeModal.contains(el)) return;
      const expBtn = el.closest('.expand-btn');
      if (expBtn && expBtn.id !== 'enlarge-leaderboard-btn') {
        const box = expBtn.closest('.chart-box');
        if (box) { e.preventDefault(); e.stopPropagation(); openEnlargeModalFromBox(box); }
        return;
      }
      if (el.closest('button, select, option, input, textarea, a, label, summary, .xy-zoom-bar, .legend-toggle, .vis-chip, .vis-row-btn, .pin-row-btn, .help-q, .info-chip, .badge[data-tip]')) return;
      const kpi = el.closest('.kpi-card');
      if (kpi) { openEnlargeKpiCard(kpi); return; }
      const osPrev = el.closest('.os-preview');
      if (osPrev) {
        const card = osPrev.closest('.os-card');
        const playBtn = card && card.querySelector('.os-play-btn');
        if (playBtn) { playBtn.click(); return; }
        if (card) { openEnlargeModalFromBox(card); return; }
      }
      const stage = el.closest('.xy-zoom-stage');
      if (stage && stage.dataset.zoomed === '1') return;
      const box = el.closest('.chart-box.expandable');
      if (box) openEnlargeModalFromBox(box);
    });

    // View Tabs
    function setActiveTab(tabId) {
      state.activeTab = tabId || 'overview';
      document.body.dataset.activeTab = state.activeTab;
      document.querySelectorAll('#view-tab-bar .tab-btn').forEach(btn => {
        const isAct = btn.dataset.tab === state.activeTab;
        btn.classList.toggle('active', isAct);
        btn.setAttribute('aria-selected', isAct ? 'true' : 'false');
      });
      hideActiveTooltip();
      if (window.scrollY > 180) window.scrollTo({ top: 0, behavior: 'instant' });
    }
    document.getElementById('view-tab-bar').querySelectorAll('.tab-btn').forEach(btn => {
      btn.addEventListener('click', () => setActiveTab(btn.dataset.tab));
    });

    // RULER subtab buttons
    document.getElementById('ruler-view-tabs').querySelectorAll('button').forEach(btn => {
      btn.addEventListener('click', () => {
        document.getElementById('ruler-view-tabs').querySelectorAll('button').forEach(b => b.classList.remove('active'));
        btn.classList.add('active');
        state.rulerView = btn.dataset.rview;
        renderRulerSection(latestEntries);
      });
    });

    function updateDynamicSelectLabels(scopedRuns) {
      const allRecs = DATA.records || [];
      const nOff = filterScope(allRecs, 'OfficialComparableOnly').length;
      const nComp = filterScope(allRecs, 'CompleteRuns').length;
      const nAll = allRecs.length;
      const offOpt = elScope.querySelector('option[value="OfficialComparableOnly"]');
      const compOpt = elScope.querySelector('option[value="CompleteRuns"]');
      const allOpt = elScope.querySelector('option[value="AllRuns"]');
      if (offOpt) offOpt.textContent = `Official Comparable Only (${nOff} Runs)`;
      if (compOpt) compOpt.textContent = `Complete Runs inkl. Quick (${nComp} Runs)`;
      if (allOpt) allOpt.textContent = `All Runs inkl. unvollst. (${nAll} Runs)`;

      const resolved = resolveGroupBy(scopedRuns, 'Auto');
      const autoOpt = elGroup.querySelector('option[value="Auto"]');
      if (autoOpt) {
        const lbl = resolved === 'ModelQuantReasoning' ? 'Modell + Quant + Reasoning' : 'Modell + Quant';
        autoOpt.textContent = `Auto (→ ${lbl})`;
      }
    }

    function updateModeBadge() {
      const labels = {
        human_preferred: 'One-Shot: Manuell bevorzugt ★',
        hybrid: 'One-Shot: 50:50 Hybrid',
        auto: 'One-Shot: Rein Automatisch'
      };
      document.getElementById('oneshot-mode-badge').textContent = labels[state.oneShotMode] || labels.human_preferred;
    }

    function rerenderAfterVisibilityChange() {
      renderModelVisibilityBar(latestEntries);
      renderLeaderboard(latestEntries, latestRawEntriesCount);
      renderProfilesSection(latestEntries);
      renderRulerSection(latestEntries);
      renderReasoningSection(latestEntries);
      renderPillarsDeepSection(latestEntries);
      refreshActiveEnlargeModal();
    }

    function render() {
      updateModeBadge();
      document.getElementById('record-count-badge').textContent = `${(DATA.records || []).length} Archived Runs`;
      const scopedRuns = getScopedAndSearchedRuns();
      latestScopedRuns = scopedRuns;
      updateDynamicSelectLabels(scopedRuns);
      const rawEntries = buildEntries();
      latestRawEntriesCount = rawEntries.length;
      renderReasonPills(rawEntries);
      const entries = applyBestPerModel(rawEntries);
      latestEntries = entries;
      renderModelVisibilityBar(entries);
      renderPinFocusBar(entries);
      renderExecKpis(entries, scopedRuns);
      renderLeaderboard(entries, latestRawEntriesCount);
      renderProfilesSection(entries);
      renderRulerSection(entries);
      renderReasoningSection(entries);
      renderPillarsDeepSection(entries);
      renderOneShotShowcase(scopedRuns);
      renderPairedSection(scopedRuns);
      refreshActiveEnlargeModal();
    }

    elGroup.addEventListener('change', () => {
      state.groupBy = elGroup.value;
      if (state.groupBy !== 'Auto' && state.groupBy !== 'ModelQuant') {
        state.bestPerModelOnly = false;
      } else if (state.groupBy === 'Auto') {
        state.bestPerModelOnly = null;
      }
      state.pinnedKeys.clear();
      state.hiddenChartKeys.clear();
      state.chartExtraKeys.clear();
      state.lbPage = 1;
      render();
    });
    elScope.addEventListener('change', () => { state.scope = elScope.value; state.reasonFilter = 'all'; state.backendFilter = 'all'; state.lbPage = 1; render(); });
    elAgg.addEventListener('change', () => { state.aggregate = elAgg.value; render(); });
    elOsMode.addEventListener('change', () => { state.oneShotMode = elOsMode.value; render(); });
    elSearch.addEventListener('input', () => { state.search = elSearch.value; state.lbPage = 1; render(); });
    elThemeBtn.addEventListener('click', () => {
      const root = document.documentElement;
      const next = root.getAttribute('data-theme') === 'light' ? 'dark' : 'light';
      root.setAttribute('data-theme', next);
      elThemeBtn.textContent = next === 'light' ? 'Theme: Hell' : 'Theme: Dunkel';
    });

    const LIVE_UI_STORAGE_KEY = 'pandabench_live_ui_v1';
    const hasIncompleteRun = (DATA.records || []).some(r => !r.isComplete);
    const elLivePill = document.getElementById('live-watch-pill');
    const elLiveCb = document.getElementById('live-autorefresh-cb');
    let liveAutoRefreshTimer = null;
    let savedLiveScrollY = null;

    function saveLiveUiState() {
      try {
        sessionStorage.setItem(LIVE_UI_STORAGE_KEY, JSON.stringify({
          activeTab: state.activeTab,
          scope: state.scope,
          groupBy: state.groupBy,
          aggregate: state.aggregate,
          oneShotMode: state.oneShotMode,
          search: state.search,
          oneShotRunId: state.oneShotRunId,
          scrollY: window.scrollY || 0,
          autoRefresh: elLiveCb ? Boolean(elLiveCb.checked) : true
        }));
      } catch {}
    }

    let restoredAutoRefresh = true;
    try {
      const rawUi = sessionStorage.getItem(LIVE_UI_STORAGE_KEY);
      if (rawUi) {
        const parsedUi = JSON.parse(rawUi);
        if (parsedUi && typeof parsedUi === 'object') {
          if (parsedUi.activeTab) state.activeTab = parsedUi.activeTab;
          if (parsedUi.scope) { state.scope = parsedUi.scope; elScope.value = parsedUi.scope; }
          if (parsedUi.groupBy) { state.groupBy = parsedUi.groupBy; elGroup.value = parsedUi.groupBy; }
          if (parsedUi.aggregate) { state.aggregate = parsedUi.aggregate; elAgg.value = parsedUi.aggregate; }
          if (parsedUi.oneShotMode) { state.oneShotMode = parsedUi.oneShotMode; elOsMode.value = parsedUi.oneShotMode; }
          if (typeof parsedUi.search === 'string') { state.search = parsedUi.search; elSearch.value = parsedUi.search; }
          if (parsedUi.oneShotRunId) state.oneShotRunId = parsedUi.oneShotRunId;
          if (typeof parsedUi.scrollY === 'number' && parsedUi.scrollY > 0) savedLiveScrollY = parsedUi.scrollY;
          if (typeof parsedUi.autoRefresh === 'boolean') restoredAutoRefresh = parsedUi.autoRefresh;
        }
        if (!hasIncompleteRun) {
          sessionStorage.removeItem(LIVE_UI_STORAGE_KEY);
        }
      }
    } catch {}

    function syncLiveAutoRefresh() {
      if (liveAutoRefreshTimer) {
        clearInterval(liveAutoRefreshTimer);
        liveAutoRefreshTimer = null;
      }
      if (hasIncompleteRun && elLiveCb && elLiveCb.checked) {
        liveAutoRefreshTimer = setInterval(() => {
          saveLiveUiState();
          window.location.reload();
        }, 10000);
      }
    }

    if (elLivePill && elLiveCb) {
      if (hasIncompleteRun) {
        elLivePill.style.display = 'inline-flex';
        elLiveCb.checked = restoredAutoRefresh;
        elLiveCb.addEventListener('change', () => {
          saveLiveUiState();
          syncLiveAutoRefresh();
        });
        syncLiveAutoRefresh();
      } else {
        elLivePill.style.display = 'none';
        elLiveCb.checked = false;
      }
    }

    setActiveTab(state.activeTab);
    render();
    if (savedLiveScrollY !== null) {
      requestAnimationFrame(() => window.scrollTo({ top: savedLiveScrollY, behavior: 'instant' }));
    }
  })();
  </script>
</body>
</html>
""";

        return template;
    }

    private static ComparisonReportBundle BuildReportBundle(
        IReadOnlyList<ArchivedRunRecord> records,
        string archiveRoot,
        string reportsDir,
        ComparisonGroupBy requestedDefaultGroupBy,
        ComparisonGroupBy resolvedDefaultGroupBy,
        ComparisonScope defaultScope,
        bool bundleOneShotRuns)
    {
        var runRelPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var compactItemsByRecordId = new Dictionary<string, List<object[]>>(StringComparer.OrdinalIgnoreCase);
        var fullReportsDir = Path.GetFullPath(reportsDir);
        var fullArchiveRoot = string.IsNullOrWhiteSpace(archiveRoot) ? null : Path.GetFullPath(archiveRoot);
        var inferredDataRoot = Path.GetDirectoryName(Path.GetDirectoryName(fullReportsDir));

        static int PillarIndexOf(string? pillarId) => (pillarId ?? string.Empty).ToLowerInvariant() switch
        {
            "code_hybrid" => 0,
            "ruler_ctx" => 1,
            "bfcl_tools" => 2,
            "oneshot_repo" => 3,
            "bidi_perturb" => 4,
            "agentic_harness" => 5,
            _ => -1
        };

        var compactRecords = records
            .Select(r =>
            {
                var resolvedRunDir = ResolveRunDirectoryForRecord(r, fullArchiveRoot, fullReportsDir, inferredDataRoot);

                if (!string.IsNullOrWhiteSpace(resolvedRunDir))
                {
                    var fullRunDir = Path.GetFullPath(resolvedRunDir);
                    if (bundleOneShotRuns && !string.IsNullOrWhiteSpace(r.RunId))
                    {
                        var safeRunFolder = TextUtil.SafeFileNamePart(r.RunId);
                        var copiedAny = false;
                        var sourceOneShotDir = Path.Combine(fullRunDir, "oneshot");
                        if (Directory.Exists(sourceOneShotDir))
                        {
                            var targetOneShotDir = Path.Combine(fullReportsDir, "runs", safeRunFolder, "oneshot");
                            CopyPublicOneShotArtifacts(sourceOneShotDir, targetOneShotDir);
                            copiedAny = true;
                        }

                        var sourceAgenticDir = Path.Combine(fullRunDir, "agentic");
                        if (Directory.Exists(sourceAgenticDir))
                        {
                            var targetAgenticDir = Path.Combine(fullReportsDir, "runs", safeRunFolder, "agentic");
                            CopyPublicOneShotArtifacts(sourceAgenticDir, targetAgenticDir);
                            copiedAny = true;
                        }

                        if (copiedAny)
                        {
                            runRelPaths[r.RecordId] = $"runs/{safeRunFolder}";
                        }
                    }
                    else
                    {
                        var rel = Path.GetRelativePath(fullReportsDir, fullRunDir);
                        if (!Path.IsPathRooted(rel))
                        {
                            runRelPaths[r.RecordId] = rel.Replace('\\', '/');
                        }
                        else
                        {
                            runRelPaths[r.RecordId] = new Uri(fullRunDir).AbsoluteUri;
                        }
                    }
                }

                if (r.Items is { Count: > 0 })
                {
                    var packed = new List<object[]>(r.Items.Count);
                    foreach (var it in r.Items)
                    {
                        var pIdx = PillarIndexOf(it.PillarId);
                        object pKey = pIdx >= 0 ? pIdx : it.PillarId;
                        var skip = it.SkippedDueToContextLimit ? 1 : 0;
                        if (it.RequeryCount > 0)
                        {
                            packed.Add([pKey, it.ItemId, it.ScoreBps, skip, it.EstimatedThinkingTokens, it.Status ?? string.Empty, it.RequeryCount, it.RequeryNote ?? string.Empty]);
                        }
                        else if (pIdx == 3 && !string.IsNullOrWhiteSpace(it.Status))
                        {
                            packed.Add([pKey, it.ItemId, it.ScoreBps, skip, it.EstimatedThinkingTokens, it.Status]);
                        }
                        else
                        {
                            packed.Add([pKey, it.ItemId, it.ScoreBps, skip, it.EstimatedThinkingTokens]);
                        }
                    }

                    compactItemsByRecordId[r.RecordId] = packed;
                }

                return r with
                {
                    RunDirectory = string.Empty,
                    Items = [],
                    OneShotDiagnostics = r.OneShotDiagnostics?.WithRecalculatedScores(),
                    AgenticDiagnostics = r.AgenticDiagnostics?.WithRecalculatedScores()
                };
            })
            .ToList();

        var cohortsByScope = new Dictionary<string, IReadOnlyList<ReasoningScalingCohort>>(StringComparer.Ordinal)
        {
            [nameof(ComparisonScope.OfficialComparableOnly)] = ComparisonReport.BuildReasoningScalingCohorts(
                ComparisonReport.FilterByScope(records, ComparisonScope.OfficialComparableOnly)),
            [nameof(ComparisonScope.CompleteRuns)] = ComparisonReport.BuildReasoningScalingCohorts(
                ComparisonReport.FilterByScope(records, ComparisonScope.CompleteRuns)),
            [nameof(ComparisonScope.AllRuns)] = ComparisonReport.BuildReasoningScalingCohorts(records)
        };

        var pairedComparisons = BuildRepresentativePairedComparisons(records, cohortsByScope[nameof(ComparisonScope.AllRuns)]);

        return new ComparisonReportBundle
        {
            GeneratedAt = DateTimeOffset.UtcNow,
            ToolVersion = BenchmarkDefaults.ToolVersion,
            RequestedDefaultGroupBy = requestedDefaultGroupBy,
            ResolvedDefaultGroupBy = resolvedDefaultGroupBy,
            DefaultScope = defaultScope,
            Records = compactRecords,
            RunRelPathsByRecordId = runRelPaths,
            CompactItemsByRecordId = compactItemsByRecordId,
            OneShotCatalog = BuildOneShotCatalog(),
            AgenticCatalog = BuildAgenticCatalog(),
            CohortsByScope = cohortsByScope,
            PairedComparisons = pairedComparisons
        };
    }

    private static readonly HashSet<string> ExcludedPublicOneShotExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".pdb", ".obj", ".lib", ".olean", ".ilean", ".c", ".bat", ".cmd", ".vbs", ".msi"
    };

    private static string? ResolveRunDirectoryForRecord(
        ArchivedRunRecord record,
        string? fullArchiveRoot,
        string fullReportsDir,
        string? inferredDataRoot)
    {
        if (!string.IsNullOrWhiteSpace(record.RunId))
        {
            var candidates = new List<string>(6)
            {
                Path.Combine(fullReportsDir, "runs", record.RunId)
            };

            if (!string.IsNullOrWhiteSpace(fullArchiveRoot))
            {
                candidates.Add(Path.Combine(fullArchiveRoot, "runs", record.RunId));
                candidates.Add(Path.Combine(fullArchiveRoot, "Runs", record.RunId));
                var archiveParent = Path.GetDirectoryName(fullArchiveRoot);
                if (!string.IsNullOrWhiteSpace(archiveParent))
                {
                    candidates.Add(Path.Combine(archiveParent, "Runs", record.RunId));
                }
            }

            if (!string.IsNullOrWhiteSpace(inferredDataRoot))
            {
                candidates.Add(Path.Combine(inferredDataRoot, "Runs", record.RunId));
            }

            foreach (var candidate in candidates)
            {
                if (Directory.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(record.RunDirectory) && Directory.Exists(record.RunDirectory))
        {
            return record.RunDirectory;
        }

        return null;
    }

    private static void CopyPublicOneShotArtifacts(string sourceOneShotDir, string targetOneShotDir)
    {
        var fullSource = Path.GetFullPath(sourceOneShotDir);
        var fullTarget = Path.GetFullPath(targetOneShotDir);
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(
                Path.TrimEndingDirectorySeparator(fullSource),
                Path.TrimEndingDirectorySeparator(fullTarget),
                pathComparison))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(fullSource, "*", SearchOption.AllDirectories))
        {
            var fileName = Path.GetFileName(file);
            var ext = Path.GetExtension(file);
            if (ExcludedPublicOneShotExtensions.Contains(ext)
                || string.Equals(fileName, "compile_log.txt", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var rel = Path.GetRelativePath(fullSource, file);
            var dest = Path.Combine(fullTarget, rel);
            var destDir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrWhiteSpace(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            File.Copy(file, dest, overwrite: true);
        }
    }

    private static List<OneShotCatalogItem> BuildOneShotCatalog()
    {
        try
        {
            var paths = BenchmarkPathResolver.Resolve();
            if (File.Exists(paths.OneShotManifestPath))
            {
                var raw = File.ReadAllBytes(paths.OneShotManifestPath);
                var manifest = JsonSerializer.Deserialize<OneShotManifest>(raw, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (manifest is { Tasks.Count: > 0 })
                {
                    return manifest.Tasks.Select(t => new OneShotCatalogItem
                    {
                        Id = t.Id,
                        Slug = t.Slug,
                        Title = t.Title,
                        ArtifactType = t.ArtifactType,
                        Summary = GetGermanSummaryForTask(t.Id),
                        ControlsHint = GetControlsHintForTask(t.Id)
                    }).ToList();
                }
            }
        }
        catch
        {
            // Fall back to embedded catalog when running isolated without asset root.
        }

        return
        [
            new() { Id = "OS-01", Slug = "katzen_portal", Title = "Interdimensionale Katzen-Adoptionsagentur", ArtifactType = "single_html", Summary = GetGermanSummaryForTask("OS-01"), ControlsHint = GetControlsHintForTask("OS-01") },
            new() { Id = "OS-02", Slug = "rube_goldberg", Title = "Rube-Goldberg-Maschine (7-Step Physics Chain)", ArtifactType = "single_html", Summary = GetGermanSummaryForTask("OS-02"), ControlsHint = GetControlsHintForTask("OS-02") },
            new() { Id = "OS-03", Slug = "panda_keynote", Title = "Projekt Ailuropoda 2040 (12-Slide Interactive Keynote)", ArtifactType = "single_html", Summary = GetGermanSummaryForTask("OS-03"), ControlsHint = GetControlsHintForTask("OS-03") },
            new() { Id = "OS-04", Slug = "asteroids_v1", Title = "Asteroids Space Shooter (4-Weapon Progression)", ArtifactType = "single_html", Summary = GetGermanSummaryForTask("OS-04"), ControlsHint = GetControlsHintForTask("OS-04") },
            new() { Id = "OS-05", Slug = "browser_os", Title = "Standalone Browser OS (Design-Open Single-File Desktop)", ArtifactType = "single_html", Summary = GetGermanSummaryForTask("OS-05"), ControlsHint = GetControlsHintForTask("OS-05") },
            new() { Id = "OS-06", Slug = "pandalight_rpg", Title = "PandaLight (Modular Procedural Pixel-Art Action RPG)", ArtifactType = "multifile_html", Summary = GetGermanSummaryForTask("OS-06"), ControlsHint = GetControlsHintForTask("OS-06") }
        ];
    }

    private static List<OneShotCatalogItem> BuildAgenticCatalog()
    {
        return
        [
            new() { Id = "AG-01", Slug = "skategame_cpp20", Title = "3D Splatter Skateboarding Engine (C++20 Win32/OpenGL)", ArtifactType = "cpp20_agentic", Summary = GetGermanSummaryForTask("AG-01"), ControlsHint = GetControlsHintForTask("AG-01") },
            new() { Id = "AG-02", Slug = "lean4_verified_ledger", Title = "Formally Verified Escrow Ledger in Lean 4 (0 sorry)", ArtifactType = "lean4_agentic", Summary = GetGermanSummaryForTask("AG-02"), ControlsHint = GetControlsHintForTask("AG-02") },
            new() { Id = "AG-03", Slug = "wasm_binary_bits", Title = "Raw WebAssembly Binary Module in Pure 0/1 Bits", ArtifactType = "wasm_01_bits", Summary = GetGermanSummaryForTask("AG-03"), ControlsHint = GetControlsHintForTask("AG-03") },
            new() { Id = "AG-04", Slug = "swarm_fsharp_bytecode_vm", Title = "MiniFlux Compiler & Gas VM in F# 10 (4-Worker Swarm np=4)", ArtifactType = "fsharp_swarm_np4", Summary = GetGermanSummaryForTask("AG-04"), ControlsHint = GetControlsHintForTask("AG-04") }
        ];
    }

    private static string GetGermanSummaryForTask(string taskId) => taskId.ToUpperInvariant() switch
    {
        "OS-01" => "Kreative deutsche Web-Landingpage mit magischem Dark-Design, Inline-SVGs, 3 Katzenprofilen (Leckerlis) und animiertem 0–100% Adoptions-Modal.",
        "OS-02" => "Echte HTML5-Canvas 7-Stufen-Physik-Kettenreaktion (Ball → Hebel → Würfel → Rampe → Schalter → Ventilator → Papierflieger) ohne Timer-Fakes.",
        "OS-03" => "100% Offline 12-Folien-Präsentation mit maßgeschneiderten SVG-Visualisierungen, striktem Buzzword-Verbot und 75–95-Wörter-Sprechernotizen.",
        "OS-04" => "Spielbarer Arcade-Shooter mit Web-Audio, Treibstoffphysik, 4 freischaltbaren Waffen, Überhitzung, Haltbarkeit und UFO-Drops.",
        "OS-05" => "Design-offenes Single-File Offline Browser OS mit Multi-Window-Manager (Drag/Resize/Min/Max/Close), gemeinsamem virtuellem Dateisystem, Explorer, Terminal, Editor, Einstellungen & 2 selbstgewählten Spezial-Features.",
        "OS-06" => "Modulares Multi-File-HTML5-Action-RPG mit Stadt-Hub, Händler, Quests, prozeduralen Dungeons (Seed + Boss), Beleuchtung & LocalStorage.",
        "AG-01" => "Pi-Harness C++20 Win32/OpenGL 3D Splatter Skateboarding Engine ohne Fremdbibliotheken inkl. --smoke-test, Agent-Replay & spielbarer EXE in der App.",
        "AG-02" => "Formell bewiesenes Escrow-Ledger in Lean 4.36 (4 Theoreme, 0 sorryAx) mit interaktivem Escrow-Playground, Axiom-Audit & Multi-Turn Beweis-Replay.",
        "AG-03" => "Handgeschriebenes WebAssembly-Binärmodul rein in 0/1-Bits (ohne Compiler/Skripte) inkl. Live-V8-Runner (mix32, collatz_steps, xor_checksum) & Memory-Grid.",
        "AG-04" => "4-Worker Parallel-Swarm (np=4) F# 10 MiniFlux Compiler & Gas-VM mit Swarm-Swimlane, Parallelitäts-Speedup & 6-Modul Code-Explorer.",
        _ => string.Empty
    };

    private static string GetControlsHintForTask(string taskId) => taskId.ToUpperInvariant() switch
    {
        "OS-01" => "Adopt-Buttons klicken & Fortschritts-Modal testen",
        "OS-02" => "Läuft automatisch & setzt nach 3 s zurück",
        "OS-03" => "Pfeiltasten / Space · O = Übersicht · N = Notizen",
        "OS-04" => "Enter = Start · Pfeile/WASD · Space = Schuss · 1–4 Waffen",
        "OS-05" => "Apps starten · Fenster ziehen/skalieren · Terminal (help, ls, cat) & 2 Spezial-Features testen",
        "OS-06" => "WASD · Maus = Zielen/Angriff · E = Interagieren · I/M/Esc",
        "AG-01" => "Workbench: Smoke-Telemetry, Multi-Turn Debug-Replay & C++20-Code (EXE in Desktop-App spielbar)",
        "AG-02" => "Workbench: Live Escrow-Ledger-Playground (Deposit/Lock/Release/Freeze/Batch) & 4 Lean-Theoreme",
        "AG-03" => "Workbench: Live WebAssembly.instantiate() Runner für mix32, collatz_steps & 64-Byte Memory-Grid",
        "AG-04" => "Workbench: 4-Worker Swarm Swimlane (np=4), MiniFlux-Programme & alle 6 F#-Module",
        _ => string.Empty
    };

    private static List<PairedComparisonResult> BuildRepresentativePairedComparisons(
        IReadOnlyList<ArchivedRunRecord> records,
        IReadOnlyList<ReasoningScalingCohort> cohorts)
    {
        var results = new List<PairedComparisonResult>();
        var seenPairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var byId = records.ToDictionary(r => r.RecordId, StringComparer.OrdinalIgnoreCase);

        void AddPair(ArchivedRunRecord a, ArchivedRunRecord b)
        {
            if (string.Equals(a.RecordId, b.RecordId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var key = $"{a.RecordId}__{b.RecordId}";
            if (!seenPairs.Add(key) || results.Count >= 64)
            {
                return;
            }

            var comp = ComparisonReport.ComputePairedComparison(a, b);
            results.Add(comp with { ItemDiffs = comp.ItemDiffs.Take(20).ToList() });
        }

        foreach (var cohort in cohorts)
        {
            var basePoint = cohort.Points.FirstOrDefault(p => string.Equals(p.ReasoningLevel, cohort.BaselineLevel, StringComparison.OrdinalIgnoreCase));
            if (basePoint is null || !byId.TryGetValue(basePoint.RepresentativeRecordId, out var baseRec))
            {
                continue;
            }

            foreach (var pt in cohort.Points)
            {
                if (byId.TryGetValue(pt.RepresentativeRecordId, out var ptRec))
                {
                    AddPair(ptRec, baseRec);
                }
            }
        }

        var topRuns = records
            .OrderByDescending(r => r.CompositeHarmonicBps)
            .ThenByDescending(r => r.CompletedAt)
            .Take(8)
            .ToList();

        for (var i = 0; i < topRuns.Count; i++)
        {
            for (var j = i + 1; j < topRuns.Count; j++)
            {
                AddPair(topRuns[i], topRuns[j]);
            }
        }

        return results;
    }

    internal static string LoadEmbeddedLogoBase64()
    {
        try
        {
            var assembly = typeof(ComparisonHtmlWriter).Assembly;
            using var stream = assembly.GetManifestResourceStream("PandaBench.Core.assets.PandaBench.png");
            if (stream is not null)
            {
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                return Convert.ToBase64String(ms.ToArray());
            }
        }
        catch
        {
            // Fall through to disk lookup.
        }

        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "assets", "PandaBench.png"),
            Path.Combine(baseDir, "PandaBench.png"),
            Path.Combine(baseDir, "..", "assets", "PandaBench.png"),
            Path.Combine(baseDir, "..", "..", "..", "..", "src", "assets", "PandaBench.png")
        };

        foreach (var candidate in candidates)
        {
            try
            {
                var full = Path.GetFullPath(candidate);
                if (File.Exists(full))
                {
                    return Convert.ToBase64String(File.ReadAllBytes(full));
                }
            }
            catch
            {
                // Best effort only.
            }
        }

        return string.Empty;
    }

    private static string SanitizeNoHttpUrls(string input)
        => HttpSchemeRegex().Replace(input, "[url]/");

    private static string EscapeJsonForScriptTag(string json)
        => json
            .Replace("<", "\\u003C", StringComparison.Ordinal)
            .Replace(">", "\\u003E", StringComparison.Ordinal)
            .Replace("&", "\\u0026", StringComparison.Ordinal)
            .Replace("\u2028", "\\u2028", StringComparison.Ordinal)
            .Replace("\u2029", "\\u2029", StringComparison.Ordinal);

    [GeneratedRegex(@"https?://", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HttpSchemeRegex();

    private sealed record OneShotCatalogItem
    {
        public string Id { get; init; } = string.Empty;
        public string Slug { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string ArtifactType { get; init; } = string.Empty;
        public string Summary { get; init; } = string.Empty;
        public string ControlsHint { get; init; } = string.Empty;
    }

    private sealed record ComparisonReportBundle
    {
        public DateTimeOffset GeneratedAt { get; init; }
        public string ToolVersion { get; init; } = BenchmarkDefaults.ToolVersion;
        public ComparisonGroupBy RequestedDefaultGroupBy { get; init; }
        public ComparisonGroupBy ResolvedDefaultGroupBy { get; init; }
        public ComparisonScope DefaultScope { get; init; }
        public List<ArchivedRunRecord> Records { get; init; } = [];
        public Dictionary<string, string> RunRelPathsByRecordId { get; init; } = new();
        public Dictionary<string, List<object[]>> CompactItemsByRecordId { get; init; } = new();
        public List<OneShotCatalogItem> OneShotCatalog { get; init; } = [];
        public List<OneShotCatalogItem> AgenticCatalog { get; init; } = [];
        public Dictionary<string, IReadOnlyList<ReasoningScalingCohort>> CohortsByScope { get; init; } = new();
        public List<PairedComparisonResult> PairedComparisons { get; init; } = [];
    }
}
