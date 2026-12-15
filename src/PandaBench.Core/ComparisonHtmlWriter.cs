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
        Converters = { new JsonStringEnumConverter() }
    };

    public static (string HtmlPath, string CsvPath) WriteReports(
        string archiveRoot,
        ComparisonGroupBy defaultGroupBy = ComparisonGroupBy.Auto)
    {
        if (string.IsNullOrWhiteSpace(archiveRoot))
        {
            throw new ArgumentException("Archive root is required.", nameof(archiveRoot));
        }

        var records = ArchiveStore.LoadFromDirectory(archiveRoot);
        return WriteReports(records, archiveRoot, defaultGroupBy);
    }

    public static (string HtmlPath, string CsvPath) WriteReports(
        IReadOnlyList<ArchivedRunRecord> records,
        string archiveRoot,
        ComparisonGroupBy defaultGroupBy = ComparisonGroupBy.Auto)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (string.IsNullOrWhiteSpace(archiveRoot))
        {
            throw new ArgumentException("Archive root is required.", nameof(archiveRoot));
        }

        var reportsDir = Path.Combine(Path.GetFullPath(archiveRoot), "_reports");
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
        var htmlContent = BuildHtml(records, reportsDir, defaultGroupBy, resolvedGroupBy, defaultScope);

        ArchiveStore.WriteAtomicUtf8(csvPath, csvContent);
        ArchiveStore.WriteAtomicUtf8(htmlPath, htmlContent);

        return (htmlPath, csvPath);
    }

    private static ComparisonScope ResolveDefaultScope(IReadOnlyList<ArchivedRunRecord> records)
    {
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
            "BfclToolsBps", "OneShotRepoBps", "BidiPerturbBps", "Ruler32kBps", "Ruler64kBps", "Ruler128kBps",
            "Ruler256kBps", "Ruler420kBps", "Ruler512kBps", "EffectiveContextK", "DegradationKneeK",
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
                e.RulerTiersBps.GetValueOrDefault(32_768).ToString(inv),
                e.RulerTiersBps.GetValueOrDefault(65_536).ToString(inv),
                e.RulerTiersBps.GetValueOrDefault(131_072).ToString(inv),
                e.RulerTiersBps.GetValueOrDefault(262_144).ToString(inv),
                e.RulerTiersBps.GetValueOrDefault(430_080).ToString(inv),
                e.RulerTiersBps.GetValueOrDefault(524_288).ToString(inv),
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
        string reportsDir,
        ComparisonGroupBy requestedDefaultGroupBy,
        ComparisonGroupBy resolvedDefaultGroupBy,
        ComparisonScope defaultScope)
    {
        var logoBase64 = LoadEmbeddedLogoBase64();
        var bundle = BuildReportBundle(records, reportsDir, requestedDefaultGroupBy, resolvedDefaultGroupBy, defaultScope);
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
      --grid-line: rgba(148, 163, 184, 0.14);
      --mono: "Cascadia Mono", "Consolas", "SFMono-Regular", monospace;
      --sans: "Bahnschrift", "Segoe UI Variable", "Segoe UI", system-ui, -apple-system, sans-serif;
    }
    html[data-theme="light"] {
      --bg: #f3f6fb;
      --bg-mesh: radial-gradient(circle at 12% 6%, rgba(2,132,199,0.07), transparent 35%), radial-gradient(circle at 86% 10%, rgba(5,150,105,0.06), transparent 32%);
      --bg-elev: #ffffff;
      --bg-card: #ffffff;
      --bg-subtle: #edf2f8;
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
      --grid-line: rgba(51, 65, 85, 0.13);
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
    .container { max-width: 1580px; margin: 0 auto; padding: 18px 24px 64px; }

    /* Header & Sticky Nav */
    header.topbar {
      display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 16px;
      padding: 16px 22px; background: var(--bg-card); border: 1px solid var(--border);
      border-top: 3px solid var(--accent); border-radius: 14px; box-shadow: var(--shadow); margin-bottom: 12px;
    }
    .brand { display: flex; align-items: center; gap: 14px; }
    .brand-logo { border-radius: 10px; border: 1px solid var(--border-strong); object-fit: cover; background: var(--bg-subtle); }
    .brand-fallback { width: 44px; height: 44px; border-radius: 10px; background: var(--accent); color: #fff; font-weight: 800; display: grid; place-items: center; }
    .brand h1 { margin: 0; font-size: 1.28rem; letter-spacing: -0.015em; }
    .brand-sub { font-size: 0.82rem; color: var(--text-muted); margin-top: 2px; }
    .top-actions { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
    .pill-badge {
      display: inline-flex; align-items: center; gap: 6px; padding: 4px 10px;
      border-radius: 999px; font-size: 0.76rem; font-weight: 600;
      background: var(--badge-bg); color: var(--text); border: 1px solid var(--border);
    }
    .pill-badge.accent { background: var(--accent-soft); border-color: var(--accent); color: var(--accent); }
    .pill-badge.green { background: var(--green-soft); border-color: var(--green); color: var(--green-text); }
    .btn {
      cursor: pointer; padding: 7px 13px; border-radius: 8px; border: 1px solid var(--border-strong);
      background: var(--bg-subtle); color: var(--text); font-weight: 600; font-size: 0.82rem;
      display: inline-flex; align-items: center; gap: 6px; text-decoration: none;
      transition: border-color .15s, background-color .15s, transform .1s;
    }
    .btn:hover { border-color: var(--accent); background: var(--bg-elev); }
    .btn:active { transform: translateY(1px); }
    .btn-primary { background: var(--green); border-color: var(--green); color: #041d15; font-weight: 700; }
    html[data-theme="light"] .btn-primary { color: #ffffff; }
    .btn-primary:hover { filter: brightness(1.08); background: var(--green); }
    .btn-accent { background: var(--accent-soft); border-color: var(--accent); color: var(--accent); }
    .btn-sm { padding: 4px 10px; font-size: 0.76rem; border-radius: 6px; }

    nav.jump-nav {
      position: sticky; top: 8px; z-index: 50;
      display: flex; flex-wrap: wrap; align-items: center; gap: 6px;
      padding: 8px 12px; margin-bottom: 14px;
      background: var(--bg-card); border: 1px solid var(--border-strong); border-radius: 12px;
      box-shadow: var(--shadow);
    }
    nav.jump-nav a {
      text-decoration: none; color: var(--text-muted); font-size: 0.78rem; font-weight: 600;
      padding: 5px 10px; border-radius: 7px; transition: background-color .15s, color .15s;
    }
    nav.jump-nav a:hover { background: var(--accent-soft); color: var(--accent); }
    .nav-hint { margin-left: auto; font-size: 0.74rem; color: var(--text-dim); }

    /* Executive KPI Strip */
    .kpi-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(260px, 1fr)); gap: 12px; margin-bottom: 14px; }
    .kpi-card {
      background: var(--bg-card); border: 1px solid var(--border); border-radius: 12px;
      padding: 14px 16px; box-shadow: var(--shadow); position: relative; overflow: hidden; cursor: help;
    }
    .kpi-card::before { content: ""; position: absolute; left: 0; top: 0; right: 0; height: 3px; background: var(--kpi-color, var(--accent)); }
    .kpi-label { font-size: 0.71rem; text-transform: uppercase; letter-spacing: 0.04em; color: var(--text-muted); font-weight: 700; display: flex; justify-content: space-between; align-items: center; gap: 6px; }
    .kpi-label .chart-title-left { flex-wrap: nowrap; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
    .kpi-label .badge { flex-shrink: 0; white-space: nowrap; }
    .kpi-value { font-size: 1.55rem; font-weight: 800; margin: 5px 0 3px; letter-spacing: -0.02em; }
    .kpi-sub { font-size: 0.79rem; color: var(--text-muted); }

    /* Collapsible Guide */
    details.guide-box {
      background: var(--bg-card); border: 1px solid var(--border); border-radius: 12px;
      margin-bottom: 14px; box-shadow: var(--shadow); overflow: hidden;
    }
    details.guide-box summary {
      cursor: pointer; padding: 11px 16px; font-weight: 700; font-size: 0.88rem;
      display: flex; align-items: center; justify-content: space-between; background: var(--bg-subtle);
      list-style: none;
    }
    details.guide-box summary::-webkit-details-marker { display: none; }
    .guide-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(260px, 1fr)); gap: 12px; padding: 14px 16px; }
    .guide-item { background: var(--bg-elev); border: 1px solid var(--border); border-radius: 9px; padding: 10px 12px; font-size: 0.80rem; }
    .guide-item strong { display: block; margin-bottom: 4px; color: var(--accent); font-size: 0.83rem; }
    .guide-item code { font-family: var(--mono); font-size: 0.75rem; background: var(--bg-subtle); padding: 1px 5px; border-radius: 4px; }

    /* Controls */
    .controls {
      display: grid; grid-template-columns: repeat(auto-fit, minmax(190px, 1fr)); gap: 12px;
      padding: 14px 16px; background: var(--bg-card); border: 1px solid var(--border);
      border-radius: 12px; margin-bottom: 12px; box-shadow: var(--shadow);
    }
    .control-field { display: flex; flex-direction: column; gap: 5px; }
    .control-field label { font-size: 0.72rem; font-weight: 700; text-transform: uppercase; letter-spacing: 0.05em; color: var(--text-muted); }
    select, input[type="search"], textarea {
      width: 100%; padding: 8px 10px; border-radius: 8px; border: 1px solid var(--border-strong);
      background: var(--bg-elev); color: var(--text); font-size: 0.84rem; font-family: var(--sans);
    }
    select:focus, input:focus, textarea:focus { outline: 2px solid var(--accent); outline-offset: 1px; }
    .reason-filter-bar { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; margin-bottom: 16px; }
    .reason-pill {
      cursor: pointer; padding: 5px 12px; border-radius: 999px; border: 1px solid var(--border);
      background: var(--bg-card); color: var(--text-muted); font-size: 0.78rem; font-weight: 600;
    }
    .reason-pill.active { background: var(--accent); color: #051624; border-color: var(--accent); font-weight: 700; }
    html[data-theme="light"] .reason-pill.active { color: #ffffff; }

    /* Cards & Sections */
    section.card {
      background: var(--bg-card); border: 1px solid var(--border); border-radius: 14px;
      padding: 18px 20px; margin-bottom: 18px; box-shadow: var(--shadow); scroll-margin-top: 62px;
    }
    .sec-head { display: flex; flex-wrap: wrap; align-items: baseline; justify-content: space-between; gap: 10px; margin-bottom: 4px; }
    section.card h2 { margin: 0; font-size: 1.12rem; letter-spacing: -0.01em; }
    .section-desc { margin: 0 0 14px; font-size: 0.82rem; color: var(--text-muted); }
    .info-chip {
      display: inline-flex; align-items: center; gap: 5px; font-size: 0.74rem; font-weight: 600;
      padding: 3px 10px; border-radius: 999px; background: var(--accent-soft); color: var(--accent);
      border: 1px solid var(--accent); cursor: pointer; font-family: var(--sans);
      transition: background-color .15s, transform .1s;
    }
    .info-chip:hover { filter: brightness(1.12); }
    .help-q {
      display: inline-flex; align-items: center; justify-content: center;
      width: 19px; height: 19px; border-radius: 50%; padding: 0; margin-left: 5px;
      border: 1px solid var(--border-strong); background: var(--bg-subtle); color: var(--accent);
      font-size: 0.72rem; font-weight: 800; font-family: var(--sans); line-height: 1;
      cursor: pointer; flex-shrink: 0; vertical-align: middle;
      transition: border-color .15s, background-color .15s, color .15s;
    }
    .help-q:hover, .help-q:focus-visible {
      background: var(--accent); color: #051624; border-color: var(--accent); outline: none;
    }
    html[data-theme="light"] .help-q:hover, html[data-theme="light"] .help-q:focus-visible { color: #ffffff; }
    .chart-title-left { display: inline-flex; align-items: center; gap: 4px; flex-wrap: wrap; }
    .control-label-row { display: flex; align-items: center; justify-content: space-between; gap: 4px; }

    /* Tables */
    .table-wrap { overflow-x: auto; border: 1px solid var(--border); border-radius: 10px; }
    table { width: 100%; border-collapse: collapse; font-size: 0.80rem; }
    th, td { padding: 8px 9px; border-bottom: 1px solid var(--border); text-align: left; white-space: nowrap; }
    th {
      font-size: 0.71rem; text-transform: uppercase; letter-spacing: 0.04em; color: var(--text-muted);
      background: var(--bg-subtle); position: sticky; top: 0; z-index: 2; user-select: none;
    }
    th.sortable { cursor: pointer; }
    th.sortable:hover { color: var(--accent); }
    th[data-tip] { text-decoration: underline dotted var(--border-strong); text-underline-offset: 3px; cursor: help; }
    th.sortable[data-tip] { cursor: pointer; }
    td.num, th.num { text-align: right; font-variant-numeric: tabular-nums; }
    tr:last-child td { border-bottom: none; }
    tr:hover td { background: var(--bg-subtle); }

    .cell-bar-wrap { display: flex; flex-direction: column; align-items: flex-end; gap: 3px; min-width: 62px; }
    .cell-bar-track { width: 100%; height: 4px; border-radius: 99px; background: var(--bg-subtle); border: 1px solid var(--border); overflow: hidden; }
    .cell-bar-fill { height: 100%; border-radius: 99px; }

    .badge {
      display: inline-block; padding: 2px 7px; border-radius: 6px; font-size: 0.73rem; font-weight: 600;
      border: 1px solid var(--border); background: var(--badge-bg); color: var(--text);
    }
    .badge-sweet { background: var(--green-soft); border-color: var(--green); color: var(--green-text); }
    .badge-pareto { background: var(--accent-soft); border-color: var(--accent); color: var(--accent); }
    .badge-sig { background: var(--accent-2-soft); border-color: var(--accent-2); color: var(--accent-2); }
    .badge-warn { background: var(--amber-soft); border-color: var(--amber); color: var(--amber-text); }
    .badge-rose { background: var(--rose-soft); border-color: var(--rose); color: var(--rose-text); }

    /* Charts */
    .chart-grid-2 { display: grid; grid-template-columns: repeat(auto-fit, minmax(460px, 1fr)); gap: 14px; }
    .chart-box { background: var(--bg-elev); border: 1px solid var(--border); border-radius: 11px; padding: 13px; overflow-x: auto; }
    .chart-title { font-size: 0.87rem; font-weight: 700; margin: 0 0 4px; display: flex; justify-content: space-between; align-items: center; gap: 8px; }
    .chart-sub { font-size: 0.76rem; color: var(--text-muted); margin: 0 0 10px; }
    .legend { display: flex; flex-wrap: wrap; gap: 10px; margin-top: 9px; font-size: 0.76rem; color: var(--text-muted); align-items: center; }
    .legend-item { display: inline-flex; align-items: center; gap: 6px; }
    .legend-dot { width: 10px; height: 10px; border-radius: 50%; display: inline-block; }

    .subtabs { display: flex; flex-wrap: wrap; gap: 6px; margin-bottom: 12px; }
    .subtab-btn {
      cursor: pointer; padding: 6px 12px; border-radius: 8px; border: 1px solid var(--border);
      background: var(--bg-elev); color: var(--text-muted); font-size: 0.79rem; font-weight: 600;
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
      overflow: hidden; display: grid; place-items: center;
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
<body>
  <div class="container">
    <header class="topbar">
      <div class="brand">
        {{headerLogoHtml}}
        <div>
          <h1>PandaBench v{{BenchmarkDefaults.ToolVersion}} — Precision LLM Telemetry &amp; One-Shot Showcase</h1>
          <div class="brand-sub" id="report-meta">Offline Self-Contained Dashboard · Lean 4 Verifizierte Metriken · Hover für Erklärungen</div>
        </div>
      </div>
      <div class="top-actions">
        <span class="pill-badge">MIT License</span>
        <span class="pill-badge accent" id="oneshot-mode-badge" data-tip="oneshot_mode" style="cursor:pointer">One-Shot: Manuell bevorzugt ★</span>
        <span class="pill-badge" id="record-count-badge" data-tip="runs_count" style="cursor:pointer">0 Runs</span>
        <button type="button" class="btn btn-accent" id="open-glossary-btn">❓ Glossar (einfach erklärt)</button>
        <button type="button" class="btn" id="theme-toggle">Theme: Dunkel</button>
      </div>
    </header>

    <nav class="jump-nav" aria-label="Sektionen">
      <a href="#sec-leaderboard">1. Rangliste</a>
      <a href="#sec-profiles">2. Radar &amp; Säulen</a>
      <a href="#sec-ruler">3. RULER Kurven (32k–512k)</a>
      <a href="#sec-reasoning">4. Speed &amp; Reasoning</a>
      <a href="#sec-pillars">5. Code · BFCL · BidiFlip</a>
      <a href="#sec-oneshot">6. One-Shot Showcase &amp; Bewertung</a>
      <a href="#sec-paired">7. Lean-4 Paarvergleich &amp; Heatmap</a>
      <span class="nav-hint">Tipp: Über Werte/Spalten hovern oder auf ein ? klicken — alles in verständlicher Sprache erklärt</span>
    </nav>

    <div class="kpi-grid" id="exec-kpi-grid"></div>

    <details class="guide-box">
      <summary>
        <span>📘 Schnellstart &amp; Lesehilfe — Was bedeuten die Zahlen und ab wann ist ein Unterschied wirklich echt?</span>
        <span class="badge badge-pareto">Aufklappen</span>
      </summary>
      <div class="guide-grid">
        <div class="guide-item" style="border-color: var(--amber);">
          <strong style="color: var(--amber-text);">📏 Ab wann ist ein Unterschied echt vs. nur Rauschen?</strong>
          <b>0 bis 2 Prozentpunkte (pp):</b> Meist reines Messrauschen oder Tagesform – praktisch Gleichstand.<br/>
          <b>2 bis 5 pp:</b> Leichter Vorteil, erst sicher wenn im Paarvergleich <code>Holm p ≤ 0.05</code> steht.<br/>
          <b>Ab 5–10 pp:</b> Deutlich spürbarer Qualitätsunterschied im Alltag.<br/>
          <b>Ab 10+ pp:</b> Spürbar andere Leistungsklasse.
        </div>
        <div class="guide-item">
          <strong>🏆 Gesamt-Score (Harmonic vs. Normaler Schnitt)</strong>
          Der normale Schnitt (<code>Arith.</code>) verzeiht Ausreißer. Der <code>Harmonic</code>-Score ist strenger: Wenn eine KI bei 4 Disziplinen glänzt, aber in einer komplett versagt, zieht das den Gesamtscore stark runter. Wer oben steht, hat keine grobe Schwachstelle.
        </div>
        <div class="guide-item">
          <strong>📊 Wilson 95% (Schwankungsbreite / Messgenauigkeit)</strong>
          Zeigt den Bereich, in dem die „wahre“ Leistung des Modells liegt. Je mehr Aufgaben gelaufen sind (<code>86 Full</code> statt <code>40 Quick</code>), desto schmaler und sicherer ist das Band. Überschneiden sich die Bänder zweier Modelle stark, ist der Vorsprung oft Zufall.
        </div>
        <div class="guide-item">
          <strong>📏 RULER Langkontext (32k–512k) &amp; 80%-Grenze</strong>
          Prüft, ob die KI auch in riesigen Dokumenten (bis zu ~400.000 Wörter) Details findet und verknüpft. Unter <code>80%</code> fängt ein Modell an zu vergessen. <code>Eff. Ctx</code> sagt dir direkt, bis zu welcher Textlänge du der KI blind vertrauen kannst.
        </div>
        <div class="guide-item">
          <strong>🧠 BidiFlip (Echtes Verstehen vs. Auswendiglernen)</strong>
          Dieselbe Logik-Aufgabe wird 4× gestellt: normal (<code>FWD</code>), rückwärts (<code>INV</code>), mit geänderter Ursache (<code>CF</code>) und mit unwichtigem Fülltext (<code>ISO</code>). Guter <code>True Flip</code> + kleiner <code>False-Flip</code> heißt: Die KI denkt wirklich mit, statt nur Muster zu raten.
        </div>
        <div class="guide-item">
          <strong>🎨 One-Shot Showcase (Auto-Technik vs. Dein Auge ★)</strong>
          Automatik-Checks prüfen nur „läuft der Code ohne Absturz?“. Ob eine Website, Präsentation oder ein Spiel wirklich gut aussieht und Spaß macht, kannst nur du beurteilen – per Live-Test und manueller Note (<code>★</code>).
        </div>
      </div>
    </details>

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
          <option value="OfficialComparableOnly">Official Comparable Only (86 Tasks)</option>
          <option value="CompleteRuns">Complete Runs (inkl. Quick 40)</option>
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
        <div class="control-label-row"><label for="oneshot-mode">One-Shot Bewertungsmodus</label><button type="button" class="help-q" data-tip="oneshot_mode" aria-label="Hilfe zu One-Shot Modus">?</button></div>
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

    <section class="card" id="sec-leaderboard">
      <div class="sec-head">
        <h2>1. Interaktive Rangliste</h2>
        <button type="button" class="info-chip" data-tip="noise_guide">? Ab wann ist ein Unterschied echt (vs. Rauschen)?</button>
      </div>
      <p class="section-desc">Klick auf Spaltenköpfe sortiert die Tabelle. Hover über eine Spalte (oder Klick auf das ?) erklärt in Alltagssprache, wie der Wert entsteht und wann Unterschiede wirklich zählen.</p>
      <div class="table-wrap" id="leaderboard-container"></div>
    </section>

    <section class="card" id="sec-profiles">
      <div class="sec-head">
        <h2>2. Fähigkeits-Profile: 5-Säulen-Radar &amp; Harmonic-Strafanalyse</h2>
        <button type="button" class="info-chip" data-tip="chart_radar">? Wie lese ich Radar &amp; Harmonic-Gap?</button>
      </div>
      <p class="section-desc">Links: Das Spinnennetz zeigt auf einen Blick, ob ein Modell ein ausgeglichener Allrounder ist oder irgendwo eine Delle hat. Rechts: Alle 5 Disziplinen im Balkenvergleich samt „Schwächen-Strafe“.</p>
      <div class="chart-grid-2">
        <div class="chart-box" id="radar-container"></div>
        <div class="chart-box" id="pillar-bars-container"></div>
      </div>
    </section>

    <section class="card" id="sec-ruler">
      <div class="sec-head">
        <h2>3. RULER Langkontext-Kurven (32k → 64k → 128k → 256k → 420k → 512k)</h2>
        <button type="button" class="info-chip" data-tip="chart_ruler_main">? RULER Kurven, 80%-Zone &amp; Marker erklärt</button>
      </div>
      <p class="section-desc">Wie gut bleibt die KI bei riesigen Texten (von ~24.000 bis ~400.000 Wörtern)? Alle 4 Detailansichten lassen sich über das ? oben rechts an jeder Grafik einfach erklären.</p>
      <div class="subtabs" id="ruler-view-tabs">
        <button type="button" class="subtab-btn active" data-rview="all">Alle 4 Detailansichten</button>
        <button type="button" class="subtab-btn" data-rview="retention">A: Retention-Hauptkurve</button>
        <button type="button" class="subtab-btn" data-rview="families">B: 4-Familien-Kurven</button>
        <button type="button" class="subtab-btn" data-rview="depth">C: Tiefen-Quartile Q1–Q4</button>
        <button type="button" class="subtab-btn" data-rview="speed">D: Prefill &amp; Gen tok/s</button>
      </div>
      <div id="ruler-charts-grid"></div>
    </section>

    <section class="card" id="sec-reasoning">
      <div class="sec-head">
        <h2>4. Geschwindigkeit, Thinking-Tokens &amp; Reasoning-Skalierung (off → xhigh)</h2>
        <button type="button" class="info-chip" data-tip="pareto">? Pareto-Front, Sweet-Spot &amp; Denkzeit erklärt</button>
      </div>
      <p class="section-desc">Lohnt sich langes Nachdenken wirklich — oder verschwendet die KI nur Zeit? Oben: Tempo vs. Qualität &amp; Denk-Aufwand je Disziplin. Unten: Vergleich aller Reasoning-Stufen mit ★ Sweet-Spot.</p>
      <div class="chart-grid-2" style="margin-bottom: 14px;">
        <div class="chart-box" id="speed-frontier-container"></div>
        <div class="chart-box" id="think-by-pillar-container"></div>
      </div>
      <div id="reasoning-section-container"></div>
    </section>

    <section class="card" id="sec-pillars">
      <div class="sec-head">
        <h2>5. Säulen-Tiefenanalyse: Code Hybrid · BFCL Tools · Bidirectional &amp; Perturbation</h2>
        <button type="button" class="info-chip" data-tip="chart_bidi_detail">? Pass@2, Tool-Calling &amp; BidiFlip einfach erklärt</button>
      </div>
      <p class="section-desc">Blick unter die Motorhaube: Welche Programmiersprachen sitzen? Wann nutzt die KI Werkzeuge sauber? Und erkennt sie echte Ursache-Wirkung statt auswendig zu lernen?</p>
      <div class="chart-grid-2" style="margin-bottom: 14px;">
        <div class="chart-box" id="code-detail-container"></div>
        <div class="chart-box" id="bfcl-detail-container"></div>
      </div>
      <div class="chart-box" id="bidi-section-container"></div>
    </section>

    <section class="card" id="sec-oneshot">
      <div class="sec-head">
        <h2>6. One-Shot Visual Showcase — Testbare Ergebnisse &amp; Manuelle Bewertung (OS-01..OS-06)</h2>
        <button type="button" class="info-chip" data-tip="oneshot">? Wie bewerte ich die One-Shot Ergebnisse?</button>
      </div>
      <p class="section-desc">Jedes generierte Web-Artefakt (Katzen-Portal, Rube-Goldberg, Keynote, Asteroids, PandaLight RPG) lässt sich direkt im Vollbild-Vorschaufenster testen. Ihre Bewertungen werden in der Desktop-App dauerhaft gespeichert oder können hier als Entwurf exportiert werden.</p>
      <div class="oneshot-toolbar" id="oneshot-toolbar"></div>
      <div id="oneshot-showcase-container"></div>
    </section>

    <section class="card" id="sec-paired">
      <div class="sec-head">
        <h2>7. Lean-4 Paarvergleich (Beliebig A vs. B) &amp; 86-Task Diff-Heatmap</h2>
        <button type="button" class="info-chip" data-tip="cliffs">? Wann ist A wirklich besser als B (kein Zufall)?</button>
      </div>
      <p class="section-desc">Direktes Duell zweier Läufe über exakt dieselben ausgeführten Aufgaben. Zeigt sofort, wo A gewinnt, wo B gewinnt — und ob der Vorsprung statistisch belastbar oder nur Rauschen ist.</p>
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
    const RULER_TIERS = [32768, 65536, 131072, 262144, 430080, 524288];
    const RULER_LABELS = { 32768: '32k', 65536: '64k', 131072: '128k', 262144: '256k', 430080: '420k', 524288: '512k' };
    const REASON_RANK = { off: 0, minimal: 1, low: 2, medium: 3, high: 4, xhigh: 5, default: 10 };
    const PALETTE = ['#38bdf8', '#10b981', '#a78bfa', '#f59e0b', '#f43f5e', '#f472b6', '#2dd4bf', '#fb923c'];
    const PILLAR_META = [
      { key: 'code', id: 'code_hybrid', name: 'Code Hybrid', color: '#38bdf8' },
      { key: 'ruler', id: 'ruler_ctx', name: 'RULER 32k–512k', color: '#a78bfa' },
      { key: 'bfcl', id: 'bfcl_tools', name: 'BFCL Tools', color: '#10b981' },
      { key: 'oneshot', id: 'oneshot_repo', name: 'One-Shot Repo', color: '#f59e0b' },
      { key: 'bidi', id: 'bidi_perturb', name: 'Bidi & Perturb', color: '#f43f5e' }
    ];

    const GLOSSARY = {
      noise_guide: {
        cat: 'Allgemein & Rauschen',
        title: 'Ab wann ist ein Unterschied echt — und was ist nur Rauschen?',
        how: 'Jeder Benchmark besteht aus endlich vielen Aufgaben (z. B. 86 im Full-Profil). Schon eine einzelne leicht anders formulierte Antwort kann den Score um rund 1–2 Prozentpunkte verschieben.',
        meaning: 'Nicht jede kleine Differenz in der Rangliste bedeutet, dass ein Modell wirklich schlauer ist. Erst wenn Vorsprung UND Statistik zusammenpassen, spürst du den Unterschied auch im Alltag.',
        noise: '0–2 pp: Meist Rauschen / Tagesform (praktisch Gleichstand). 2–5 pp: Leichter Trend — im Paarvergleich prüfen, ob Holm p ≤ 0.05 ist. 5–10 pp: Klar spürbarer Unterschied. > 10 pp: Andere Leistungsklasse.',
        good: 'Faustregel: Erst ab ≥ 5 pp (oder p_Holm ≤ 0.05) als echten Sieger werten.',
        formula: '1 Aufgabe bei 86 Full-Tasks ≈ 1,16 pp · bei 40 Quick-Tasks ≈ 2,50 pp'
      },
      harmonic: {
        cat: 'Allgemein & Rauschen',
        title: 'Harmonic Composite (Gesamt-Score)',
        how: 'Alle 5 gleich großen Disziplinen (Code, Langkontext, Tools, One-Shot, Logik/BidiFlip) werden über das harmonische Mittel kombiniert statt einfach zusammengezählt.',
        meaning: 'Anders als beim normalen Durchschnitt lässt sich ein Totalausfall nicht durch andere Stärken kaschieren. Ein Modell mit 80% überall schlägt ein Modell mit 95/95/95/95/20%. Wer hier oben steht, ist ein verlässlicher Allrounder ohne Achillesferse.',
        noise: 'Unterschiede unter 2 pp sind meist Messrauschen. Ab ~5 pp Unterschied merkst du im Alltag deutlich, dass das stärkere Modell weniger Schwachstellen hat.',
        good: 'Ziel: ≥ 80% ohne eingebrochene Einzelsäule.',
        formula: 'K / Σ(1 / Säuleᵢ)  über alle 5 Säulen (1:1:1:1:1)'
      },
      arithmetic: {
        cat: 'Allgemein & Rauschen',
        title: 'Arithmetischer Durchschnitt (Arith.)',
        how: 'Einfacher Mittelwert: Alle 5 Säulen-Scores addiert und durch 5 geteilt.',
        meaning: 'Zeigt die „rohe“ Durchschnittsleistung ohne Schwächen-Strafe. Der Abstand zwischen Arith. und Harmonic (der „Gap“) verrät sofort, wie unausgewogen das Modell ist.',
        noise: 'Gap < 2 pp: Sehr ausgeglichenes Modell. Gap 3–7 pp: Eine Disziplin hinkt spürbar hinterher. Gap > 10 pp: Deutliche Schwachstelle (im Radar-Chart als Delle sichtbar).',
        good: 'Möglichst kleiner Abstand zwischen Arith. und Harmonic.',
        formula: '(Säule₁ + Säule₂ + Säule₃ + Säule₄ + Säule₅) / 5'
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
        title: 'Säule 2: RULER Langkontext (32k bis 512k)',
        how: 'Testet 4 verschiedene Gedächtnis-Fähigkeiten (Fakten finden, Ketten verfolgen, Häufigkeiten zählen, Infos verknüpfen) über 6 Textlängen von 32k bis 512k Tokens.',
        meaning: 'Viele KIs werben mit „256k“ oder „1 Mio Kontext“, vergessen aber ab 64k die Hälfte. RULER zeigt schonungslos, bis zu welcher Länge die KI wirklich zuverlässig bleibt.',
        noise: 'Unterschiede von 2–3 pp sind normales Rauschen. Ein Abfall um > 10 pp ab einer bestimmten Textlänge (das „Knee“) ist dagegen ein echtes Gedächtnis-Limit.',
        good: '≥ 80% über alle genutzten Kontextstufen, kein frühes „Knee“.',
        formula: 'Logarithmisch gewichtete Fläche unter der 32k–512k Kurve (AUCC-6)'
      },
      aucc6: {
        cat: 'Die 5 Säulen',
        title: 'RULER AUCC-6 & Abknickpunkt (Knee)',
        how: 'Berechnet die Fläche unter der gesamten Langkontext-Kurve (32k → 512k). Jeder Verdopplungsschritt zählt gleich viel. „Knee“ markiert die erste Textlänge, ab der die Genauigkeit um mehr als 10 pp unter den 32k-Startwert fällt.',
        meaning: 'Eine einzige Zahl für die gesamte Ausdauer im Langkontext: 100% heißt perfekte Erinnerung bis 512k; 40% heißt, das Modell bricht früh ein oder kann lange Stufen gar nicht laden.',
        noise: 'Kleine Modelle mit nur 128k Kontext haben automatisch eine niedrigere AUCC-6 (weil 256k–512k als 0% zählen). Vergleiche sie in Sektion 3 direkt auf den gemeinsamen Stufen (32k–128k)!',
        good: 'Hohe AUCC-6 und Knee = „keins“.',
        formula: 'Trapez-Integral über log₂(32k..512k) normiert auf 0–100%'
      },
      effctx: {
        cat: 'Die 5 Säulen',
        title: 'Effektiver Kontext (Eff. Ctx ≥ 80%)',
        how: 'Sucht die größte Kontextlänge, bis zu der das Modell auf ALLEN Stufen durchgehend mindestens 80% Genauigkeit hält.',
        meaning: 'Deine praxistaugliche „Sicherheits-Grenze“: Wenn hier 128k steht, kannst du PDFs/Codebasen bis ~128k Tokens reinwerfen und dich auf die Antworten verlassen.',
        noise: 'Kein Rauschen, sondern eine harte Stufen-Grenze (32k, 64k, 128k, 256k, 420k, 512k). Fällt ein Wert knapp auf 79% statt 81%, springt Eff. Ctx eine Stufe runter — in der RULER-Kurve siehst du sofort, ob es knapp oder ein echter Absturz war.',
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
        cat: 'Die 5 Säulen',
        title: 'Säule 4: One-Shot Repo (6 komplette Bau-Projekte)',
        how: 'Die KI baut 6 vollständige Mini-Apps in einem einzigen Durchgang: Katzen-Website, Rube-Goldberg-Physik, 12-Folien-Keynote, Asteroids-Spiel, 3D-Skate-Game (C++20) und PandaLight RPG. Erst prüft das Auto-Gate (läuft es fehlerfrei?), danach kannst DU selbst spielen und 0–10 Punkte vergeben.',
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
        cat: 'Die 5 Säulen',
        title: 'Grounded Bidi (FWD & INV gleichzeitig korrekt)',
        how: 'Anteil aller Quartette, bei denen sowohl die Vorwärts- als auch die Rückwärtsfrage beide richtig gelöst wurden.',
        meaning: 'Strenger als Cond. Bidi, weil es nicht nur auf die ohnehin gelösten Aufgaben schaut, sondern auf alle Aufgaben insgesamt.',
        noise: 'Ab ~8–10 pp Unterschied ein klares Plus bei bidirektionaler Logik.',
        good: '≥ 75% über alle Domänen.',
        formula: 'Anzahl(FWD ∧ INV korrekt) / Gesamt-Quartette'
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
        title: 'Grafik: 5-Säulen Stärken-/Schwächen-Radar',
        how: 'Jede der 5 Ecken steht für eine Benchmark-Säule (0% im Zentrum, 100% ganz außen). Die farbige Fläche verbindet alle 5 Werte eines Modells.',
        meaning: 'Auf einen Blick erkennst du das „Charakterprofil“ einer KI: Ein großes, rundes Fünfeck ist ein echter Alleskönner. Eine tiefe Delle nach innen zeigt sofort die Schwachstelle (z. B. schwacher Langkontext oder schwaches BidiFlip).',
        noise: 'Minimale Verschiebungen um 1–2 mm (≤ 3 pp) sind optisches Rauschen. Erst klar eingedrückte Ecken (≥ 10 pp Abstand) zeigen echte Charakterunterschiede.',
        good: 'Großes, möglichst gleichmäßig volles Fünfeck.',
        formula: 'Top-5 Konfigurationen auf 5 Achsen (0–100%)'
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
        title: 'Grafik A: RULER Retention-Hauptkurve (32k → 512k)',
        how: 'Auf der X-Achse wächst die Textlänge (von 32k bis 512k Tokens), auf der Y-Achse steht die Genauigkeit (0–100%). Die grünliche Zone oben markiert den zuverlässigen Bereich ≥ 80%.',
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
        formula: '4 RULER-Aufgabenfamilien separat geplottet über 32k..512k'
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

    const state = {
      groupBy: DATA.requestedDefaultGroupBy || 'Auto',
      scope: DATA.defaultScope || 'CompleteRuns',
      aggregate: 'Mean',
      oneShotMode: 'human_preferred',
      reasonFilter: 'all',
      search: '',
      sortCol: 'compHarm',
      sortAsc: false,
      rulerView: 'all',
      rulerFamilyRunId: '',
      oneShotRunId: '',
      oneShotCompareId: '',
      pairRecordA: '',
      pairRecordB: ''
    };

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

    function esc(s) {
      return String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
    }
    function fmtPct(bps) { return ((Number(bps) || 0) / 100).toFixed(2) + '%'; }
    function fmtPct1(bps) { return ((Number(bps) || 0) / 100).toFixed(1) + '%'; }
    function fmtCtx(n) {
      if (!n || n <= 0) return '—';
      return n % 1024 === 0 ? (n / 1024) + 'k' : (n >= 1000 ? (n / 1000).toFixed(1) + 'k' : String(n));
    }
    function normReason(v) { return String(v || 'default').trim().toLowerCase() || 'default'; }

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
      const draftReviews = loadDrafts()[r.recordId] || {};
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

    function effectiveCompositesForRun(r) {
      const os = effectiveOneShotForRun(r);
      const pids = ['code_hybrid', 'ruler_ctx', 'bfcl_tools', 'oneshot_repo', 'bidi_perturb'];
      const present = [];
      for (const pid of pids) {
        if (pid === 'oneshot_repo') {
          if ((r.pillarScores && r.pillarScores[pid]) || r.oneShotDiagnostics) present.push(os.score);
          else if (r.isOfficialComparable) present.push(0);
        } else if (r.pillarScores && r.pillarScores[pid]) {
          present.push(r.pillarScores[pid].scoreBps);
        } else if (r.isOfficialComparable) {
          present.push(0);
        }
      }
      if (!present.length) return { harmonic: r.compositeHarmonicBps || 0, arithmetic: r.compositeArithmeticBps || 0, oneShot: os };
      return {
        harmonic: harmonicCompositeBps(present),
        arithmetic: arithmeticCompositeBps(present),
        oneShot: os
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
      const filteredReason = state.reasonFilter === 'all'
        ? scoped
        : scoped.filter(r => normReason(r.effectiveReasoningLevel) === state.reasonFilter);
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
        const rep = state.aggregate === 'BestRun'
          ? [...runs].sort((a, b) => effectiveCompositesForRun(b).harmonic - effectiveCompositesForRun(a).harmonic)[0]
          : runs[0];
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
                    if (tiers[524288] >= 8000) effCtxK = 512;
                  }
                }
              }
            }
          }
        }

        const meanThink = aggregateVals(src.map(r => (r.reasoningAnalytics && r.reasoningAnalytics.meanThinkingTokensPerItem) || 0), state.aggregate);
        const shareBps = aggregateVals(src.map(r => (r.reasoningAnalytics && r.reasoningAnalytics.thinkingTokenShareBps) || 0), state.aggregate);
        const genVals = src.map(r => r.meanGenTokPerSec).filter(v => v > 0);
        const meanGen = genVals.length ? genVals.reduce((a, b) => a + b, 0) / genVals.length : null;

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
          tiers, tierInfo, effCtxK, meanThink, shareBps, meanGen
        });
      }

      entries.sort((a, b) => b.compHarm - a.compHarm || b.compArith - a.compArith || a.meanThink - b.meanThink);
      entries.forEach((e, idx) => { e.rank = idx + 1; });
      return entries;
    }

    function monotoneSpline(points, yMin, yMax) {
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
      const clampY = y => Math.max(yMin, Math.min(yMax, y));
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

    function renderReasonPills() {
      const container = document.getElementById('reason-pills');
      const scoped = filterScope(DATA.records || [], state.scope);
      const levels = [...new Set(scoped.map(r => normReason(r.effectiveReasoningLevel)))].sort((a, b) => (REASON_RANK[a] ?? 20) - (REASON_RANK[b] ?? 20));
      const allLevels = ['all', ...levels];
      container.innerHTML = allLevels.map(lvl => {
        const active = state.reasonFilter === lvl ? 'active' : '';
        const label = lvl === 'all' ? 'Alle Reasoning-Levels' : lvl;
        return `<button type="button" class="reason-pill ${active}" data-level="${esc(lvl)}">${esc(label)}</button>`;
      }).join('');
      container.querySelectorAll('button').forEach(btn => {
        btn.addEventListener('click', () => { state.reasonFilter = btn.dataset.level; render(); });
      });
    }

    function renderLeaderboard(entries) {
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

      const barCell = (bps, extraTip = '', labelOverride = null) => {
        const pct = Math.max(0, Math.min(100, (bps || 0) / 100));
        const lbl = labelOverride ?? fmtPct(bps);
        return `<td class="num"${extraTip}><div class="cell-bar-wrap"><span class="mono">${lbl}</span><div class="cell-bar-track"><div class="cell-bar-fill" style="width:${pct.toFixed(1)}%;background:${scoreColorCss(bps)}"></div></div></div></td>`;
      };

      const rows = sorted.map(e => {
        const osBadge = (state.oneShotMode !== 'auto' && e.osReviewedCount > 0)
          ? `<span class="badge badge-sweet" style="font-size:0.65rem;padding:1px 5px">★${e.osReviewedCount}</span>`
          : '';
        const osTip = ` data-tip-custom="${esc(`<strong>One-Shot Aufschlüsselung</strong><br/>Auto-Gate: ${fmtPct(e.osAutoBps)}<br/>Aktiver Modus (${state.oneShotMode}): ${fmtPct(e.oneshot)}<br/>Manuelle Bewertungen: ${e.osReviewedCount}/${e.osTotalCount}`)}"`;
        const ctxNote = e.rep.contextLimitReason ? ` data-tip-custom="${esc(`<strong>Context Ceiling</strong><br/>Aktiv: ${fmtCtx(e.serverCtx)}<br/>Modell-Max: ${fmtCtx(e.modelCtx)}<br/>Grund: ${e.rep.contextLimitReason}`)}"` : '';
        const wilSpan = Math.max(0, (e.wilHi - e.wilLo) / 100);
        const wilTip = ` data-tip-custom="${esc(`<strong>Wilson 95% Vertrauensbereich: ${fmtPct1(e.wilLo)}–${fmtPct1(e.wilHi)}</strong><br/><b>Breite:</b> ±${(wilSpan / 2).toFixed(1)} pp (${wilSpan <= 12 ? 'relativ genau — viele Tasks gelaufen' : 'breites Band — kleinere Unterschiede sind noch Messrauschen'}).<br/>Mit 95% Sicherheit liegt die echte Bestehensquote in diesem Bereich.`)}"`;
        const gapPp = Math.max(0, (e.compArith - e.compHarm) / 100);
        const harmTip = ` data-tip-custom="${esc(`<strong>Harmonic Composite: ${fmtPct(e.compHarm)}</strong><br/>Normaler Durchschnitt (Arith.): ${fmtPct(e.compArith)} (Abstand: −${gapPp.toFixed(1)} pp).<br/><b>Einordnung:</b> ${gapPp < 2.5 ? 'Sehr ausgeglichen über alle 5 Disziplinen.' : (gapPp < 7 ? 'Eine schwächere Säule zieht den Gesamtscore etwas herunter.' : 'Deutliche Schwachstelle in mindestens einer Säule — siehe Radar-Chart!')} <br/><b>Rauschen:</b> Abstände unter 2 pp zu anderen Modellen sind praktisch Gleichstand.`)}"`;
        return `
          <tr>
            <td class="num mono"><strong>#${e.rank}</strong></td>
            <td><strong>${esc(e.modelFamily)}</strong></td>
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
            <td class="num mono" data-tip="effctx">${e.effCtxK}k</td>
            <td class="num mono" data-tip="thinktok">${e.meanThink}</td>
            <td class="num mono" data-tip="toks">${e.meanGen ? e.meanGen.toFixed(1) : '—'}</td>
            <td class="num mono" data-tip="runs_count">${e.runCount}</td>
          </tr>`;
      }).join('');

      const thSort = (col, label, tipKey, isNum = true) => {
        const arrow = state.sortCol === col ? (state.sortAsc ? ' ▲' : ' ▼') : '';
        return `<th class="${isNum ? 'num ' : ''}sortable" data-sort="${col}" data-tip="${tipKey}">${label}${arrow}</th>`;
      };

      el.innerHTML = `
        <table>
          <thead>
            <tr>
              <th class="num" data-tip="rank">#</th>
              ${thSort('modelFamily', 'Modell', 'model_col', false)}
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
              ${thSort('effCtxK', 'Eff Ctx', 'effctx')}
              ${thSort('meanThink', 'Think', 'thinktok')}
              ${thSort('meanGen', 'tok/s', 'toks')}
              <th class="num" data-tip="runs_count">Runs</th>
            </tr>
          </thead>
          <tbody>${rows}</tbody>
        </table>`;

      el.querySelectorAll('th.sortable').forEach(th => {
        th.addEventListener('click', () => {
          const col = th.dataset.sort;
          if (state.sortCol === col) state.sortAsc = !state.sortAsc;
          else { state.sortCol = col; state.sortAsc = col === 'modelFamily' || col === 'meanThink'; }
          renderLeaderboard(entries);
        });
      });
    }

    function renderProfilesSection(entries) {
      const elRadar = document.getElementById('radar-container');
      const elBars = document.getElementById('pillar-bars-container');
      const top = entries.slice(0, 5);
      if (!top.length) {
        elRadar.innerHTML = '<div class="empty-state">Keine Daten für Radar-Profil.</div>';
        elBars.innerHTML = '<div class="empty-state">Keine Daten für Säulenvergleich.</div>';
        return;
      }

      // 5-Axis Radar Chart
      const rw = 460, rh = 340, cx = rw / 2, cy = 166, rMax = 112;
      const axes = PILLAR_META;
      const angleFor = i => (-Math.PI / 2) + (i * 2 * Math.PI / axes.length);
      let rSvg = `<svg viewBox="0 0 ${rw} ${rh}" width="100%" style="max-width:${rw}px;height:auto;">`;
      [25, 50, 75, 100].forEach(pct => {
        const r = rMax * pct / 100;
        const pts = axes.map((_, i) => {
          const a = angleFor(i);
          return `${(cx + Math.cos(a) * r).toFixed(1)},${(cy + Math.sin(a) * r).toFixed(1)}`;
        }).join(' ');
        rSvg += `<polygon points="${pts}" fill="none" stroke="var(--grid-line)" stroke-width="${pct === 100 ? 1.4 : 1}" />`;
        rSvg += `<text x="${cx + 4}" y="${(cy - r + 10).toFixed(1)}" fill="var(--text-dim)" font-size="9.5">${pct}%</text>`;
      });

      axes.forEach((ax, i) => {
        const a = angleFor(i);
        const x2 = cx + Math.cos(a) * rMax, y2 = cy + Math.sin(a) * rMax;
        const lx = cx + Math.cos(a) * (rMax + 20), ly = cy + Math.sin(a) * (rMax + 18);
        const anchor = Math.cos(a) > 0.25 ? 'start' : (Math.cos(a) < -0.25 ? 'end' : 'middle');
        rSvg += `<line x1="${cx}" y1="${cy}" x2="${x2.toFixed(1)}" y2="${y2.toFixed(1)}" stroke="var(--grid-line)" />`;
        rSvg += `<text x="${lx.toFixed(1)}" y="${(ly + 3).toFixed(1)}" fill="var(--text)" font-size="11" font-weight="700" text-anchor="${anchor}">${esc(ax.name)}</text>`;
      });

      const radarLegend = [];
      top.forEach((e, idx) => {
        const color = PALETTE[idx % PALETTE.length];
        const coords = axes.map((ax, i) => {
          const val = ax.key === 'bidi' && !e.hasBidi ? 0 : (e[ax.key] || 0);
          const frac = Math.max(0, Math.min(1, val / 10000));
          const a = angleFor(i);
          return { x: cx + Math.cos(a) * rMax * frac, y: cy + Math.sin(a) * rMax * frac, val, name: ax.name };
        });
        const polyPts = coords.map(c => `${c.x.toFixed(1)},${c.y.toFixed(1)}`).join(' ');
        rSvg += `<polygon points="${polyPts}" fill="${color}" fill-opacity="0.14" stroke="${color}" stroke-width="2.2" />`;
        coords.forEach(c => {
          const tip = esc(`<strong>${esc(e.displayName)} [${esc(e.reasoning)}]</strong><br/>${c.name}: <strong>${fmtPct(c.val)}</strong><br/>Harmonic Composite: ${fmtPct(e.compHarm)}`);
          rSvg += `<circle cx="${c.x.toFixed(1)}" cy="${c.y.toFixed(1)}" r="4.2" fill="${color}" stroke="var(--bg-card)" stroke-width="1.3" data-tip-custom="${tip}" style="cursor:help" />`;
        });
        radarLegend.push(`<span class="legend-item"><span class="legend-dot" style="background:${color}"></span>#${e.rank} ${esc(e.displayName)} [${esc(e.reasoning)}]</span>`);
      });
      rSvg += '</svg>';
      elRadar.innerHTML = `<div class="chart-title"><span class="chart-title-left">5-Säulen Stärken-/Schwächen-Radar (Top 5) ${helpBtn('chart_radar')}</span><span class="badge badge-pareto" data-tip="chart_radar" style="cursor:pointer">Polygon-Fläche</span></div><p class="chart-sub">Großes, rundes Fünfeck = starker Allrounder; Dellen nach innen zeigen sofort Schwachstellen.</p>${rSvg}<div class="legend">${radarLegend.join('')}</div>`;

      // Right Chart: 5-Pillar Bars + Harmonic vs Arithmetic Gap
      const topBars = entries.slice(0, 8);
      const bw = 640, rowH = 54, padL = 215, padR = 52, padT = 22, padB = 26;
      const bh = padT + topBars.length * rowH + padB;
      const plotW = bw - padL - padR;
      let bSvg = `<svg viewBox="0 0 ${bw} ${bh}" width="100%" style="max-width:${bw}px;height:auto;">`;
      [0, 25, 50, 75, 100].forEach(g => {
        const x = padL + (plotW * g / 100);
        bSvg += `<line x1="${x}" y1="${padT}" x2="${x}" y2="${bh - padB}" stroke="var(--grid-line)" />`;
        bSvg += `<text x="${x}" y="${bh - 8}" fill="var(--text-dim)" font-size="10.5" text-anchor="middle">${g}%</text>`;
      });

      topBars.forEach((e, idx) => {
        const y0 = padT + idx * rowH;
        const label = `#${e.rank} ${e.modelFamily} (${e.quant}) [${e.reasoning}]`;
        const gap = Math.max(0, e.compArith - e.compHarm);
        bSvg += `<text x="${padL - 8}" y="${y0 + 18}" fill="var(--text)" font-size="10.8" font-weight="600" text-anchor="end">${esc(label.length > 32 ? label.slice(0, 31) + '…' : label)}</text>`;
        bSvg += `<text x="${padL - 8}" y="${y0 + 32}" fill="var(--text-dim)" font-size="9.5" text-anchor="end">Harm ${fmtPct1(e.compHarm)} · Gap −${(gap/100).toFixed(1)} pp</text>`;
        axes.forEach((p, pi) => {
          const val = p.key === 'bidi' && !e.hasBidi ? 0 : (e[p.key] || 0);
          const barW = p.key === 'bidi' && !e.hasBidi ? 0 : Math.max(2, (val / 10000) * plotW);
          const by = y0 + 5 + pi * 8.5;
          const titleVal = p.key === 'bidi' && !e.hasBidi ? 'nicht gemessen' : fmtPct(val);
          const tip = esc(`<strong>${esc(label)}</strong><br/>${p.name}: <strong>${titleVal}</strong><br/>Harmonic ${fmtPct(e.compHarm)} vs Arithm. ${fmtPct(e.compArith)}`);
          bSvg += `<rect x="${padL}" y="${by}" width="${barW.toFixed(1)}" height="6.2" rx="2.5" fill="${p.color}" data-tip-custom="${tip}" style="cursor:help" />`;
        });
      });
      bSvg += '</svg>';
      const barLegend = axes.map(p => `<span class="legend-item"><span class="legend-dot" style="background:${p.color}"></span>${p.name}</span>`).join('');
      elBars.innerHTML = `<div class="chart-title"><span class="chart-title-left">Säulenvergleich &amp; Harmonic-Strafe (Top 8) ${helpBtn('chart_pillar_bars')}</span><span class="badge" data-tip="arithmetic" style="cursor:pointer">Gap = Arithm. − Harm.</span></div><p class="chart-sub">Großer Gap (ab ~5 pp) verrät, dass mindestens eine schwache Disziplin den Gesamtscore drückt.</p>${bSvg}<div class="legend">${barLegend}</div>`;
    }

    function renderRulerSection(entries) {
      const container = document.getElementById('ruler-charts-grid');
      const withRuler = entries.filter(e => e.rep && e.rep.rulerDiagnostics).slice(0, 8);
      if (!withRuler.length) {
        container.innerHTML = '<div class="empty-state">Keine RULER 32k–512k Daten in den gefilterten Runs vorhanden.</div>';
        return;
      }

      if (!state.rulerFamilyRunId || !withRuler.some(e => e.rep.recordId === state.rulerFamilyRunId)) {
        state.rulerFamilyRunId = withRuler[0].rep.recordId;
      }

      const showAll = state.rulerView === 'all';
      const gridClass = showAll ? 'chart-grid-2' : '';

      // Chart A: Retention Main Spline
      function buildRetentionCard() {
        const width = 620, height = 290, padL = 52, padR = 26, padT = 22, padB = 38;
        const plotW = width - padL - padR, plotH = height - padT - padB;
        const logMin = Math.log2(32768), logMax = Math.log2(524288);
        const xFor = t => padL + ((Math.log2(t) - logMin) / (logMax - logMin)) * plotW;
        const yFor = bps => padT + (1 - Math.max(0, Math.min(10000, bps)) / 10000) * plotH;

        let svg = `<svg viewBox="0 0 ${width} ${height}" width="100%" style="max-width:${width}px;height:auto;">`;
        svg += `<defs><linearGradient id="rulerAreaGrad" x1="0" y1="0" x2="0" y2="1"><stop offset="0%" stop-color="${PALETTE[0]}" stop-opacity="0.24"/><stop offset="100%" stop-color="${PALETTE[0]}" stop-opacity="0.01"/></linearGradient></defs>`;
        // 80%-100% effective zone
        svg += `<rect x="${padL}" y="${padT}" width="${plotW}" height="${(yFor(8000) - padT).toFixed(1)}" fill="var(--green)" fill-opacity="0.05" />`;

        [0, 2000, 4000, 6000, 8000, 10000].forEach(v => {
          const y = yFor(v), is80 = v === 8000;
          svg += `<line x1="${padL}" y1="${y}" x2="${width - padR}" y2="${y}" stroke="${is80 ? 'var(--amber)' : 'var(--grid-line)'}" ${is80 ? 'stroke-dasharray="5,4" stroke-width="1.5"' : ''} />`;
          svg += `<text x="${padL - 8}" y="${y + 4}" fill="${is80 ? 'var(--amber)' : 'var(--text-muted)'}" font-size="10.5" text-anchor="end">${v / 100}%</text>`;
        });

        RULER_TIERS.forEach(t => {
          const x = xFor(t);
          svg += `<line x1="${x}" y1="${padT}" x2="${x}" y2="${height - padB}" stroke="var(--grid-line)" />`;
          svg += `<text x="${x}" y="${height - 14}" fill="var(--text-muted)" font-size="10.8" font-weight="600" text-anchor="middle">${RULER_LABELS[t]}</text>`;
        });

        const legendItems = [];
        withRuler.forEach((e, idx) => {
          const color = PALETTE[idx % PALETTE.length];
          const infoFor = t => (e.tierInfo && e.tierInfo[t]) ? e.tierInfo[t] : { kind: 'measured', score: e.tiers[t] || 0 };
          const pts = RULER_TIERS.filter(t => infoFor(t).kind === 'measured').map(t => ({ t, x: xFor(t), y: yFor(infoFor(t).score), score: infoFor(t).score }));
          if (pts.length >= 2) {
            const pathD = monotoneSpline(pts, padT, padT + plotH);
            if (idx === 0) {
              const areaD = `${pathD} L${pts[pts.length - 1].x.toFixed(1)},${(padT + plotH).toFixed(1)} L${pts[0].x.toFixed(1)},${(padT + plotH).toFixed(1)} Z`;
              svg += `<path d="${areaD}" fill="url(#rulerAreaGrad)" />`;
            }
            svg += `<path d="${pathD}" fill="none" stroke="${color}" stroke-width="2.5" stroke-linecap="round" />`;
          }
          RULER_TIERS.forEach(t => {
            const info = infoFor(t), cx = xFor(t);
            const stat = (e.rep.rulerDiagnostics.tiers || []).find(x => x.tierTokens === t);
            if (info.kind === 'measured') {
              const cy = yFor(info.score);
              const subTxt = stat ? `<br/>MK-NIAH: ${fmtPct1(stat.mkNiahBps)} · MV-HOP: ${fmtPct1(stat.mvHopBps)} · FREQ: ${fmtPct1(stat.freqAggBps)} · QA: ${fmtPct1(stat.qaSynthBps)}` : '';
              const zoneTxt = info.score >= 8000 ? '✓ Über 80% — zuverlässig nutzbar' : (info.score >= 6000 ? '⚠ Unter 80% — erste Vergesslichkeit' : '✗ Stark abgefallen — nicht mehr verlässlich');
              const tip = esc(`<strong>${esc(e.displayName)} [${esc(e.reasoning)}] @ ${RULER_LABELS[t]}</strong><br/>Ø Score: <strong>${fmtPct(info.score)}</strong> (${zoneTxt})${subTxt}`);
              svg += `<circle cx="${cx.toFixed(1)}" cy="${cy.toFixed(1)}" r="4.5" fill="${color}" stroke="var(--bg-card)" stroke-width="1.4" data-tip-custom="${tip}" style="cursor:help" />`;
            } else if (info.kind === 'skipped_model') {
              const cy = yFor(450);
              const dPts = `${cx.toFixed(1)},${(cy - 5.5).toFixed(1)} ${(cx + 5.5).toFixed(1)},${cy.toFixed(1)} ${cx.toFixed(1)},${(cy + 5.5).toFixed(1)} ${(cx - 5.5).toFixed(1)},${cy.toFixed(1)}`;
              svg += `<polygon points="${dPts}" fill="var(--bg-card)" stroke="${color}" stroke-width="2" data-tip-custom="${esc(`<strong>${esc(e.displayName)} @ ${RULER_LABELS[t]}</strong><br/>Übersprungen (skipped_model): Modell-Limit n_ctx_train`)}" />`;
            } else if (info.kind === 'skipped_server') {
              const cy = yFor(450);
              const tPts = `${cx.toFixed(1)},${(cy - 5.5).toFixed(1)} ${(cx + 5.5).toFixed(1)},${(cy + 4.5).toFixed(1)} ${(cx - 5.5).toFixed(1)},${(cy + 4.5).toFixed(1)}`;
              svg += `<polygon points="${tPts}" fill="var(--bg-card)" stroke="${color}" stroke-width="2" data-tip-custom="${esc(`<strong>${esc(e.displayName)} @ ${RULER_LABELS[t]}</strong><br/>Übersprungen (skipped_server): Server/VRAM-Deckel`)}" />`;
            }
          });
          const ceiling = e.rep.rulerDiagnostics.effectiveMaxContextSize;
          if (ceiling && ceiling >= 32768 && ceiling <= 524288) {
            const cx = xFor(ceiling);
            svg += `<line x1="${cx.toFixed(1)}" y1="${padT}" x2="${cx.toFixed(1)}" y2="${height - padB}" stroke="${color}" stroke-dasharray="3,3" opacity="0.65" />`;
          }
          legendItems.push(`<span class="legend-item"><span class="legend-dot" style="background:${color}"></span>${esc(e.displayName)} (${esc(e.kvCacheKey)} · ${esc(e.reasoning)} · Eff ${e.effCtxK}k)</span>`);
        });
        svg += '</svg>';
        const shapeKey = '<span class="legend-item" style="margin-left:auto">● Gemessen &nbsp; ◇ Modell-Limit (skipped_model) &nbsp; △ Server-Cap (skipped_server)</span>';
        return `<div class="chart-box"><div class="chart-title"><span class="chart-title-left">A. RULER Retention-Hauptkurve (32k → 512k) ${helpBtn('chart_ruler_main')}</span><span class="badge badge-warn" data-tip="effctx" style="cursor:pointer">80% Zielzone</span></div><p class="chart-sub">Bleibt die Kurve oberhalb von 80%, behält die KI den Überblick. Darunter fängt sie an zu vergessen.</p>${svg}<div class="legend">${legendItems.join('')}${shapeKey}</div></div>`;
      }

      // Chart B: 4-Families Sub-Curves for selected run
      function buildFamiliesCard() {
        const selEntry = withRuler.find(e => e.rep.recordId === state.rulerFamilyRunId) || withRuler[0];
        const rd = selEntry.rep.rulerDiagnostics;
        const width = 620, height = 270, padL = 52, padR = 26, padT = 18, padB = 36;
        const plotW = width - padL - padR, plotH = height - padT - padB;
        const logMin = Math.log2(32768), logMax = Math.log2(524288);
        const xFor = t => padL + ((Math.log2(t) - logMin) / (logMax - logMin)) * plotW;
        const yFor = bps => padT + (1 - Math.max(0, Math.min(10000, bps)) / 10000) * plotH;

        const famDefs = [
          { key: 'mkNiahBps', label: 'MK-NIAH (Multi-Key Needle)', color: '#38bdf8' },
          { key: 'mvHopBps', label: 'MV-HOP (Multi-Value Variable Hop)', color: '#10b981' },
          { key: 'freqAggBps', label: 'FREQ-AGG (Häufigkeits-Aggregation)', color: '#f59e0b' },
          { key: 'qaSynthBps', label: 'QA-SYNTH (Dokument-Synthese)', color: '#f43f5e' }
        ];
        const execTiers = RULER_TIERS.map(t => (rd.tiers || []).find(x => x.tierTokens === t)).filter(x => x && x.executedCount > 0);
        let svg = `<svg viewBox="0 0 ${width} ${height}" width="100%" style="max-width:${width}px;height:auto;">`;
        [0, 2500, 5000, 7500, 10000].forEach(v => {
          const y = yFor(v);
          svg += `<line x1="${padL}" y1="${y}" x2="${width - padR}" y2="${y}" stroke="var(--grid-line)" />`;
          svg += `<text x="${padL - 8}" y="${y + 4}" fill="var(--text-muted)" font-size="10.5" text-anchor="end">${v / 100}%</text>`;
        });
        RULER_TIERS.forEach(t => {
          const x = xFor(t);
          svg += `<line x1="${x}" y1="${padT}" x2="${x}" y2="${height - padB}" stroke="var(--grid-line)" />`;
          svg += `<text x="${x}" y="${height - 13}" fill="var(--text-muted)" font-size="10.5" text-anchor="middle">${RULER_LABELS[t]}</text>`;
        });

        famDefs.forEach(f => {
          const pts = execTiers.map(st => ({ x: xFor(st.tierTokens), y: yFor(st[f.key] || 0), t: st.tierTokens, v: st[f.key] || 0 }));
          if (pts.length >= 2) {
            svg += `<path d="${monotoneSpline(pts, padT, padT + plotH)}" fill="none" stroke="${f.color}" stroke-width="2.3" />`;
          }
          pts.forEach(p => {
            const tip = esc(`<strong>${f.label} @ ${RULER_LABELS[p.t]}</strong><br/>Score: <strong>${fmtPct(p.v)}</strong>`);
            svg += `<circle cx="${p.x.toFixed(1)}" cy="${p.y.toFixed(1)}" r="4.2" fill="${f.color}" stroke="var(--bg-card)" stroke-width="1.3" data-tip-custom="${tip}" style="cursor:help" />`;
          });
        });
        svg += '</svg>';

        const opts = withRuler.map(e => `<option value="${esc(e.rep.recordId)}"${e.rep.recordId === selEntry.rep.recordId ? ' selected' : ''}>${esc(e.displayName)} · ${esc(e.kvCacheKey)} [${esc(e.reasoning)}]</option>`).join('');
        const leg = famDefs.map(f => `<span class="legend-item"><span class="legend-dot" style="background:${f.color}"></span>${f.label}</span>`).join('');
        return `<div class="chart-box"><div class="chart-title"><span class="chart-title-left">B. 4-Familien-Detailkurven ${helpBtn('chart_ruler_families')}</span><select id="ruler-fam-select" style="width:auto;max-width:260px;padding:4px 8px;font-size:0.76rem">${opts}</select></div><p class="chart-sub">Zeigt genau, woran das Gedächtnis zuerst scheitert: Fakten finden (MK), Ketten folgen (MV), Zählen (FREQ) oder Verknüpfen (QA).</p>${svg}<div class="legend">${leg}</div></div>`;
      }

      // Chart C: Depth Quartiles Q1..Q4
      function buildDepthCard() {
        const width = 620, height = 240, padL = 52, padR = 26, padT = 18, padB = 34;
        const plotW = width - padL - padR, plotH = height - padT - padB;
        const qLabels = ['Q1 (0–25% Anfang)', 'Q2 (25–50% Mitte)', 'Q3 (50–75% Mitte)', 'Q4 (75–100% Ende)'];
        const xForQ = i => padL + (i / 3) * plotW;
        const yFor = bps => padT + (1 - Math.max(0, Math.min(10000, bps)) / 10000) * plotH;
        let svg = `<svg viewBox="0 0 ${width} ${height}" width="100%" style="max-width:${width}px;height:auto;">`;
        [0, 2500, 5000, 7500, 10000].forEach(v => {
          const y = yFor(v);
          svg += `<line x1="${padL}" y1="${y}" x2="${width - padR}" y2="${y}" stroke="var(--grid-line)" />`;
          svg += `<text x="${padL - 8}" y="${y + 4}" fill="var(--text-muted)" font-size="10.5" text-anchor="end">${v / 100}%</text>`;
        });
        qLabels.forEach((ql, i) => {
          const x = xForQ(i);
          svg += `<line x1="${x}" y1="${padT}" x2="${x}" y2="${height - padB}" stroke="var(--grid-line)" />`;
          svg += `<text x="${x}" y="${height - 12}" fill="var(--text-muted)" font-size="10.2" text-anchor="${i === 0 ? 'start' : (i === 3 ? 'end' : 'middle')}">${ql}</text>`;
        });
        withRuler.slice(0, 6).forEach((e, idx) => {
          const color = PALETTE[idx % PALETTE.length];
          const dq = e.rep.rulerDiagnostics.depthQuartilesBps || [0, 0, 0, 0];
          const pts = dq.map((v, i) => ({ x: xForQ(i), y: yFor(v), v, q: qLabels[i] }));
          svg += `<path d="${monotoneSpline(pts, padT, padT + plotH)}" fill="none" stroke="${color}" stroke-width="2.2" />`;
          pts.forEach(p => {
            svg += `<circle cx="${p.x.toFixed(1)}" cy="${p.y.toFixed(1)}" r="4.2" fill="${color}" stroke="var(--bg-card)" stroke-width="1.2" data-tip-custom="${esc(`<strong>${esc(e.displayName)} [${esc(e.reasoning)}]</strong><br/>${p.q}: <strong>${fmtPct(p.v)}</strong>`)}" style="cursor:help" />`;
          });
        });
        svg += '</svg>';
        return `<div class="chart-box"><div class="chart-title"><span class="chart-title-left">C. Lost-in-the-Middle Tiefenkurve (MK-NIAH Q1–Q4) ${helpBtn('chart_ruler_depth')}</span><span class="badge" data-tip="chart_ruler_depth" style="cursor:pointer">Kontextposition</span></div><p class="chart-sub">Hängt die Kurve bei Q2/Q3 durch („U-Form“), vergisst die KI Infos aus der Mitte langer Dokumente.</p>${svg}</div>`;
      }

      // Chart D: Prefill & Generation Speed Curves over 32k..512k
      function buildSpeedCard() {
        const width = 620, height = 240, padL = 56, padR = 54, padT = 18, padB = 34;
        const plotW = width - padL - padR, plotH = height - padT - padB;
        const logMin = Math.log2(32768), logMax = Math.log2(524288);
        const xFor = t => padL + ((Math.log2(t) - logMin) / (logMax - logMin)) * plotW;

        let maxGen = 20, maxPref = 200;
        withRuler.forEach(e => (e.rep.rulerDiagnostics.tiers || []).forEach(st => {
          if (st.meanGenTokPerSec > maxGen) maxGen = st.meanGenTokPerSec;
          if (st.meanPrefillTokPerSec > maxPref) maxPref = st.meanPrefillTokPerSec;
        }));
        maxGen = Math.ceil(maxGen * 1.15);
        maxPref = Math.ceil(maxPref * 1.15);
        const yGen = v => padT + (1 - v / maxGen) * plotH;
        const yPref = v => padT + (1 - v / maxPref) * plotH;

        let svg = `<svg viewBox="0 0 ${width} ${height}" width="100%" style="max-width:${width}px;height:auto;">`;
        [0, 0.25, 0.5, 0.75, 1].forEach(frac => {
          const y = padT + (1 - frac) * plotH;
          svg += `<line x1="${padL}" y1="${y}" x2="${width - padR}" y2="${y}" stroke="var(--grid-line)" />`;
          svg += `<text x="${padL - 7}" y="${y + 4}" fill="var(--accent)" font-size="10" text-anchor="end">${Math.round(maxGen * frac)}</text>`;
          svg += `<text x="${width - padR + 7}" y="${y + 4}" fill="var(--amber)" font-size="10" text-anchor="start">${Math.round(maxPref * frac)}</text>`;
        });
        RULER_TIERS.forEach(t => {
          const x = xFor(t);
          svg += `<line x1="${x}" y1="${padT}" x2="${x}" y2="${height - padB}" stroke="var(--grid-line)" />`;
          svg += `<text x="${x}" y="${height - 12}" fill="var(--text-muted)" font-size="10.5" text-anchor="middle">${RULER_LABELS[t]}</text>`;
        });

        withRuler.slice(0, 6).forEach((e, idx) => {
          const color = PALETTE[idx % PALETTE.length];
          const tiers = (e.rep.rulerDiagnostics.tiers || []).filter(st => st.executedCount > 0);
          const genPts = tiers.filter(st => st.meanGenTokPerSec > 0).map(st => ({ x: xFor(st.tierTokens), y: yGen(st.meanGenTokPerSec), t: st.tierTokens, v: st.meanGenTokPerSec }));
          const prefPts = tiers.filter(st => st.meanPrefillTokPerSec > 0).map(st => ({ x: xFor(st.tierTokens), y: yPref(st.meanPrefillTokPerSec), t: st.tierTokens, v: st.meanPrefillTokPerSec }));
          if (genPts.length >= 2) svg += `<path d="${monotoneSpline(genPts, padT, padT + plotH)}" fill="none" stroke="${color}" stroke-width="2.3" />`;
          if (prefPts.length >= 2) svg += `<path d="${monotoneSpline(prefPts, padT, padT + plotH)}" fill="none" stroke="${color}" stroke-width="1.6" stroke-dasharray="4,3" opacity="0.78" />`;
          genPts.forEach(p => svg += `<circle cx="${p.x.toFixed(1)}" cy="${p.y.toFixed(1)}" r="4" fill="${color}" data-tip-custom="${esc(`<strong>${esc(e.displayName)} @ ${RULER_LABELS[p.t]}</strong><br/>Generation: <strong>${p.v.toFixed(1)} tok/s</strong>`)}" style="cursor:help" />`);
          prefPts.forEach(p => svg += `<rect x="${(p.x - 3).toFixed(1)}" y="${(p.y - 3).toFixed(1)}" width="6" height="6" fill="var(--bg-card)" stroke="${color}" stroke-width="1.8" data-tip-custom="${esc(`<strong>${esc(e.displayName)} @ ${RULER_LABELS[p.t]}</strong><br/>Prefill (Prompt): <strong>${p.v.toFixed(0)} tok/s</strong>`)}" style="cursor:help" />`);
        });
        svg += '</svg>';
        return `<div class="chart-box"><div class="chart-title"><span class="chart-title-left">D. Durchsatz-Kurven über Kontext (Gen &amp; Prefill tok/s) ${helpBtn('chart_ruler_speed')}</span><span class="badge" data-tip="kv_cache" style="cursor:pointer">KV-Cache-Skalierung</span></div><p class="chart-sub">Durchgezogen (links) = Schreibtempo der Antwort · Gestrichelt (rechts) = Lesetempo beim Einlesen langer Texte.</p>${svg}</div>`;
      }

      const parts = [];
      if (showAll || state.rulerView === 'retention') parts.push(buildRetentionCard());
      if (showAll || state.rulerView === 'families') parts.push(buildFamiliesCard());
      if (showAll || state.rulerView === 'depth') parts.push(buildDepthCard());
      if (showAll || state.rulerView === 'speed') parts.push(buildSpeedCard());

      container.className = gridClass;
      container.innerHTML = parts.join('');

      const famSel = document.getElementById('ruler-fam-select');
      if (famSel) {
        famSel.addEventListener('change', () => { state.rulerFamilyRunId = famSel.value; renderRulerSection(entries); });
      }
    }

    function renderReasoningSection(entries) {
      // 4A. Speed vs Harmonic Scatter
      const elSpeed = document.getElementById('speed-frontier-container');
      const speedPts = entries.filter(e => e.meanGen > 0);
      if (!speedPts.length) {
        elSpeed.innerHTML = '<div class="empty-state">Keine Geschwindigkeitsdaten (Gen tok/s) für Speed-vs-Score Scatter vorhanden.</div>';
      } else {
        const w = 520, h = 250, padL = 52, padR = 24, padT = 20, padB = 38;
        const pw = w - padL - padR, ph = h - padT - padB;
        const maxGen = Math.max(20, Math.ceil(Math.max(...speedPts.map(e => e.meanGen)) * 1.15));
        const maxThink = Math.max(100, ...speedPts.map(e => e.meanThink || 0));
        const xFor = g => padL + (g / maxGen) * pw;
        const yFor = bps => padT + (1 - Math.max(0, Math.min(10000, bps)) / 10000) * ph;
        let svg = `<svg viewBox="0 0 ${w} ${h}" width="100%" style="max-width:${w}px;height:auto;">`;
        [0, 2500, 5000, 7500, 10000].forEach(v => {
          const y = yFor(v);
          svg += `<line x1="${padL}" y1="${y}" x2="${w - padR}" y2="${y}" stroke="var(--grid-line)" />`;
          svg += `<text x="${padL - 7}" y="${y + 4}" fill="var(--text-muted)" font-size="10" text-anchor="end">${v / 100}%</text>`;
        });
        [0, 0.25, 0.5, 0.75, 1].forEach(f => {
          const x = padL + f * pw;
          svg += `<line x1="${x}" y1="${padT}" x2="${x}" y2="${h - padB}" stroke="var(--grid-line)" />`;
          svg += `<text x="${x}" y="${h - 14}" fill="var(--text-muted)" font-size="10" text-anchor="middle">${Math.round(maxGen * f)} tok/s</text>`;
        });
        speedPts.forEach((e, idx) => {
          const cx = xFor(e.meanGen), cy = yFor(e.compHarm);
          const color = PALETTE[idx % PALETTE.length];
          const r = 5.5 + Math.sqrt((e.meanThink || 0) / maxThink) * 8.5;
          const tip = esc(`<strong>${esc(e.displayName)} · ${esc(e.backend)} [${esc(e.reasoning)}]</strong><br/>Harmonic: <strong>${fmtPct(e.compHarm)}</strong><br/>Speed: <strong>${e.meanGen.toFixed(1)} tok/s</strong><br/>Think-Tok/Task: ${e.meanThink}`);
          svg += `<circle cx="${cx.toFixed(1)}" cy="${cy.toFixed(1)}" r="${r.toFixed(1)}" fill="${color}" fill-opacity="0.72" stroke="${color}" stroke-width="1.8" data-tip-custom="${tip}" style="cursor:help" />`;
          const anchor = cx > w - 120 ? 'end' : 'start';
          const lx = anchor === 'end' ? cx - r - 4 : cx + r + 4;
          svg += `<text x="${lx.toFixed(1)}" y="${(cy + 3).toFixed(1)}" fill="var(--text)" font-size="9.5" text-anchor="${anchor}">${esc(e.modelFamily.slice(0, 16))} [${esc(e.reasoning)}]</text>`;
        });
        svg += '</svg>';
        elSpeed.innerHTML = `<div class="chart-title"><span class="chart-title-left">Speed vs. Qualität Effizienz-Scatter ${helpBtn('chart_speed_scatter')}</span><span class="badge" data-tip="thinktok" style="cursor:pointer">Blasengröße = Think-Tokens</span></div><p class="chart-sub">Oben rechts = schnell UND schlau. Größere Blasen bedeuten mehr interne Grübelzeit pro Antwort.</p>${svg}`;
      }

      // 4B. Thinking Tokens per Pillar
      const elThinkP = document.getElementById('think-by-pillar-container');
      const topT = entries.slice(0, 6);
      const hasThinkPillar = topT.some(e => e.rep && e.rep.reasoningAnalytics && Object.keys(e.rep.reasoningAnalytics.meanThinkingTokensByPillar || {}).length > 0);
      if (!hasThinkPillar) {
        elThinkP.innerHTML = '<div class="empty-state">Keine Thinking-Token-Aufschlüsselung pro Säule in den gewählten Läufen.</div>';
      } else {
        const w = 520, rowH = 34, padL = 175, padR = 54, padT = 16, padB = 26;
        const h = padT + topT.length * rowH + padB, pw = w - padL - padR;
        const sums = topT.map(e => Object.values((e.rep.reasoningAnalytics && e.rep.reasoningAnalytics.meanThinkingTokensByPillar) || {}).reduce((a, b) => a + b, 0));
        const maxSum = Math.max(100, ...sums);
        let svg = `<svg viewBox="0 0 ${w} ${h}" width="100%" style="max-width:${w}px;height:auto;">`;
        topT.forEach((e, idx) => {
          const y = padT + idx * rowH + 6;
          const byP = (e.rep.reasoningAnalytics && e.rep.reasoningAnalytics.meanThinkingTokensByPillar) || {};
          const label = `${e.modelFamily} [${e.reasoning}]`;
          svg += `<text x="${padL - 8}" y="${y + 13}" fill="var(--text)" font-size="10.2" text-anchor="end">${esc(label.length > 26 ? label.slice(0, 25) + '…' : label)}</text>`;
          let curX = padL;
          PILLAR_META.forEach(pm => {
            const val = byP[pm.id] || 0;
            if (val <= 0) return;
            const segW = (val / maxSum) * pw;
            const tip = esc(`<strong>${esc(label)}</strong><br/>${pm.name}: <strong>${val} Think-Tok / Task</strong>`);
            svg += `<rect x="${curX.toFixed(1)}" y="${y}" width="${Math.max(2, segW).toFixed(1)}" height="16" rx="2" fill="${pm.color}" data-tip-custom="${tip}" style="cursor:help" />`;
            curX += segW;
          });
          svg += `<text x="${(curX + 6).toFixed(1)}" y="${y + 12}" fill="var(--text-muted)" font-size="10">${sums[idx]}</text>`;
        });
        svg += '</svg>';
        const leg = PILLAR_META.map(p => `<span class="legend-item"><span class="legend-dot" style="background:${p.color}"></span>${p.name}</span>`).join('');
        elThinkP.innerHTML = `<div class="chart-title"><span class="chart-title-left">Thinking-Tokens je Säule (Mittel pro Task) ${helpBtn('chart_think_pillar')}</span><span class="badge" data-tip="thinktok" style="cursor:pointer">Rechenaufwand</span></div><p class="chart-sub">Zeigt auf einen Blick, bei welchen Aufgaben das Modell am längsten nachdenkt (und Zeit verbraucht).</p>${svg}<div class="legend">${leg}</div>`;
      }

      // 4C. Multi-Reasoning Cohorts (Scaling & Pareto)
      const el = document.getElementById('reasoning-section-container');
      const cohorts = (DATA.cohortsByScope && DATA.cohortsByScope[state.scope]) || [];
      if (!cohorts.length) {
        el.innerHTML = '<div class="empty-state">Noch keine Multi-Reasoning-Sweep-Kohorten (&ge; 2 Reasoning-Levels für exakt dasselbe Modell + Backend + KV-Cache) in diesem Scope vorhanden. Tipp: Mit „Reasoning-Sweep starten“ in der Desktop-App Stufen wie <code>off → low → medium → high</code> vergleichen.</div>';
        return;
      }

      el.innerHTML = cohorts.map((c, cIdx) => {
        const pts = c.points || [];
        const maxTok = Math.max(100, ...pts.map(p => p.meanThinkingTokensPerItem || 0));
        const width = 500, height = 250, padL = 48, padR = 44, padT = 22, padB = 34;
        const plotW = width - padL - padR, plotH = height - padT - padB;
        const xScale = i => padL + (pts.length > 1 ? (i / (pts.length - 1)) * plotW : plotW / 2);
        const yScale = bps => padT + (1 - Math.max(0, Math.min(10000, bps)) / 10000) * plotH;
        const xTok = tok => padL + (tok / maxTok) * plotW;

        let curveSvg = `<svg viewBox="0 0 ${width} ${height}" width="100%" style="max-width:${width}px;height:auto;">`;
        [0, 2500, 5000, 7500, 10000].forEach(v => {
          const y = yScale(v);
          curveSvg += `<line x1="${padL}" y1="${y}" x2="${width - padR}" y2="${y}" stroke="var(--grid-line)" />`;
          curveSvg += `<text x="${padL - 6}" y="${y + 4}" fill="var(--text-muted)" font-size="10.2" text-anchor="end">${v / 100}%</text>`;
        });
        // Wilson CI Band
        if (pts.length >= 2) {
          const upper = pts.map((p, i) => `${xScale(i).toFixed(1)},${yScale(p.wilsonUpperBps || p.compositeHarmonicBps).toFixed(1)}`);
          const lower = [...pts].reverse().map((p, i) => `${xScale(pts.length - 1 - i).toFixed(1)},${yScale(p.wilsonLowerBps || p.compositeHarmonicBps).toFixed(1)}`);
          curveSvg += `<polygon points="${upper.concat(lower).join(' ')}" fill="var(--accent)" fill-opacity="0.12" />`;
          const sPts = pts.map((p, i) => ({ x: xScale(i), y: yScale(p.compositeHarmonicBps) }));
          curveSvg += `<path d="${monotoneSpline(sPts, padT, padT + plotH)}" fill="none" stroke="var(--accent)" stroke-width="2.6" />`;
        }
        pts.forEach((p, i) => {
          const cx = xScale(i), cy = yScale(p.compositeHarmonicBps);
          const fill = p.isRecommendedSweetSpot ? 'var(--green)' : (p.isParetoOptimal ? 'var(--accent)' : 'var(--text-muted)');
          const tip = esc(`<strong>${esc(p.displayLabel)}</strong><br/>Harmonic: <strong>${fmtPct(p.compositeHarmonicBps)}</strong><br/>Δ vs Basis: ${(p.deltaVsBaselineHarmonicBps/100).toFixed(2)} pp<br/>Think-Tok: ${p.meanThinkingTokensPerItem}<br/>Holm p: ${(p.holmAdjustedPValueVsBaselineBps/10000).toFixed(4)}`);
          curveSvg += `<circle cx="${cx.toFixed(1)}" cy="${cy.toFixed(1)}" r="${p.isRecommendedSweetSpot ? 6.2 : 4.5}" fill="${fill}" stroke="var(--bg-card)" stroke-width="1.4" data-tip-custom="${tip}" style="cursor:help" />`;
          curveSvg += `<text x="${cx.toFixed(1)}" y="${height - 12}" fill="var(--text-muted)" font-size="10.5" text-anchor="middle">${esc(p.reasoningLevel)}</text>`;
        });
        curveSvg += '</svg>';

        let paretoSvg = `<svg viewBox="0 0 ${width} ${height}" width="100%" style="max-width:${width}px;height:auto;">`;
        [0, 2500, 5000, 7500, 10000].forEach(v => {
          const y = yScale(v);
          paretoSvg += `<line x1="${padL}" y1="${y}" x2="${width - padR}" y2="${y}" stroke="var(--grid-line)" />`;
          paretoSvg += `<text x="${padL - 6}" y="${y + 4}" fill="var(--text-muted)" font-size="10.2" text-anchor="end">${v / 100}%</text>`;
        });
        const paretoPts = pts.filter(p => p.isParetoOptimal).sort((a, b) => a.meanThinkingTokensPerItem - b.meanThinkingTokensPerItem);
        if (paretoPts.length >= 2) {
          const pLine = paretoPts.map(p => `${xTok(p.meanThinkingTokensPerItem).toFixed(1)},${yScale(p.compositeHarmonicBps).toFixed(1)}`).join(' ');
          paretoSvg += `<polyline fill="none" stroke="var(--green)" stroke-width="2" stroke-dasharray="4,3" points="${pLine}" />`;
        }
        pts.forEach(p => {
          const cx = xTok(p.meanThinkingTokensPerItem), cy = yScale(p.compositeHarmonicBps);
          const fill = p.isRecommendedSweetSpot ? 'var(--green)' : (p.isParetoOptimal ? 'var(--accent)' : 'var(--amber)');
          const nearRight = cx > width - 95;
          const lblX = nearRight ? cx - 8 : cx + 8;
          const anchor = nearRight ? 'end' : 'start';
          const lblY = cy < padT + 14 ? cy + 13 : cy - 7;
          const tip = esc(`<strong>${esc(p.reasoningLevel)}${p.isRecommendedSweetSpot ? ' ★ Sweet-Spot' : (p.isParetoOptimal ? ' (Pareto)' : '')}</strong><br/>${p.meanThinkingTokensPerItem} Think-Tok → <strong>${fmtPct(p.compositeHarmonicBps)}</strong>`);
          paretoSvg += `<circle cx="${cx.toFixed(1)}" cy="${cy.toFixed(1)}" r="${p.isRecommendedSweetSpot ? 6.5 : 4.5}" fill="${fill}" data-tip-custom="${tip}" style="cursor:help" />`;
          paretoSvg += `<text x="${lblX.toFixed(1)}" y="${lblY.toFixed(1)}" fill="var(--text)" font-size="10" text-anchor="${anchor}">${esc(p.reasoningLevel)}${p.isRecommendedSweetSpot ? ' ★' : ''}</text>`;
        });
        paretoSvg += `<text x="${padL + plotW / 2}" y="${height - 10}" fill="var(--text-muted)" font-size="10.2" text-anchor="middle">Mean Thinking Tokens / Item (max ${maxTok})</text>`;
        paretoSvg += '</svg>';

        const rows = pts.map(p => {
          const badges = [];
          if (p.isRecommendedSweetSpot) badges.push('<span class="badge badge-sweet">★ Sweet-Spot</span>');
          else if (p.isParetoOptimal) badges.push('<span class="badge badge-pareto">Pareto</span>');
          const sig = p.reasoningLevel !== c.baselineLevel && p.holmAdjustedPValueVsBaselineBps <= 500
            ? `<span class="badge badge-sig">p=${(p.holmAdjustedPValueVsBaselineBps / 10000).toFixed(4)}</span>`
            : `p=${(p.holmAdjustedPValueVsBaselineBps / 10000).toFixed(4)}`;
          return `<tr><td><strong>${esc(p.displayLabel)}</strong></td><td>${badges.join(' ') || '—'}</td><td class="num mono"><strong>${fmtPct(p.compositeHarmonicBps)}</strong></td><td class="num mono">${(p.deltaVsBaselineHarmonicBps / 100).toFixed(2)} pp</td><td class="num mono">${p.meanThinkingTokensPerItem}</td><td class="num mono">${fmtPct(p.thinkingTokenShareBps)}</td><td class="num mono">${p.compositeHarmonicBpsPer1kThinkingTokens}</td><td class="num mono">${sig}</td><td class="num mono">${p.thinkingLoopCount} / ${p.truncatedInThinkingCount}</td></tr>`;
        }).join('');

        return `
          <div style="margin-top: 14px;">
            <h3 style="margin: 0 0 10px; font-size: 0.96rem;">Kohorte ${cIdx + 1}: ${esc(c.displayName)} · Sweet-Spot: <span class="badge badge-sweet" data-tip="pareto" style="cursor:pointer">★ ${esc(c.sweetSpotLevel)}</span></h3>
            <div class="chart-grid-2" style="margin-bottom: 12px;">
              <div class="chart-box"><div class="chart-title"><span class="chart-title-left">Scaling Curve (off → xhigh) + 95% Wilson CI Band ${helpBtn('chart_reasoning_scale')}</span></div><p class="chart-sub">Bleibt die nächste Stufe im schattierten Band (< 2 pp Plus), ist der Zuwachs meist nur Rauschen.</p>${curveSvg}</div>
              <div class="chart-box"><div class="chart-title"><span class="chart-title-left">Thinking-Token Pareto Frontier ${helpBtn('chart_pareto')}</span></div><p class="chart-sub">Grüne Linie = beste Preis-Leistung. ★ ist die schnellste Einstellung mit praktisch voller Qualität.</p>${paretoSvg}</div>
            </div>
            <div class="table-wrap"><table><thead><tr><th data-tip="reasoning_level">Level</th><th data-tip="pareto">Status</th><th class="num" data-tip="harmonic">Harmonic</th><th class="num" data-tip="delta_pp">Δ vs Basis</th><th class="num" data-tip="thinktok">Think Tok</th><th class="num" data-tip="think_share">Share</th><th class="num" data-tip="think_efficiency">bps / 1k Think</th><th class="num" data-tip="holm_p">Holm p</th><th class="num" data-tip="loops_trunc">Loops / Trunc</th></tr></thead><tbody>${rows}</tbody></table></div>
          </div>`;
      }).join('');
    }

    function renderPillarsDeepSection(entries) {
      // 5A. Code Hybrid Detail
      const elCode = document.getElementById('code-detail-container');
      const withCode = entries.filter(e => e.rep && e.rep.codeDiagnostics).slice(0, 6);
      if (!withCode.length) {
        elCode.innerHTML = '<div class="empty-state">Keine Code-Hybrid-Diagnosen vorhanden.</div>';
      } else {
        const langSet = [...new Set(withCode.flatMap(e => Object.keys(e.rep.codeDiagnostics.byLanguageBps || {})))].sort();
        const rows = withCode.map(e => {
          const cd = e.rep.codeDiagnostics;
          const langBadges = langSet.map(l => {
            const v = cd.byLanguageBps[l];
            return v !== undefined ? `<span class="badge" style="margin:1px 2px">${esc(l)}: ${fmtPct1(v)}</span>` : '';
          }).join('');
          return `
            <div style="padding:8px 0;border-bottom:1px solid var(--border)">
              <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;margin-bottom:4px;">
                <strong style="font-size:0.82rem">${esc(e.displayName)} [${esc(e.reasoning)}]</strong>
                <span class="mono" style="font-size:0.78rem">Pass@1 <strong>${fmtPct1(cd.passAt1Bps)}</strong> → Pass@2 <strong>${fmtPct1(cd.passAt2Bps)}</strong> (Rep. ${cd.selfRepairedCount})</span>
              </div>
              <div style="display:flex;gap:6px;align-items:center;margin-bottom:4px;">
                <div class="cell-bar-track" style="height:7px"><div class="cell-bar-fill" style="width:${(cd.passAt1Bps/100).toFixed(1)}%;background:var(--accent)"></div></div>
                <div class="cell-bar-track" style="height:7px"><div class="cell-bar-fill" style="width:${(cd.passAt2Bps/100).toFixed(1)}%;background:var(--green)"></div></div>
              </div>
              <div>${langBadges}</div>
            </div>`;
        }).join('');
        elCode.innerHTML = `<div class="chart-title"><span class="chart-title-left">5A. Code Hybrid — Pass@1 vs. Pass@2 Self-Repair &amp; Sprachen ${helpBtn('chart_code_detail')}</span><span class="badge badge-pareto" data-tip="code" style="cursor:pointer">T1–T4</span></div><p class="chart-sub">Blau = klappt beim ersten Schuss (Pass@1), Grün = nach automatischer Fehlerkorrektur (Pass@2).</p>${rows}`;
      }

      // 5B. BFCL Tools Detail
      const elBfcl = document.getElementById('bfcl-detail-container');
      const withBfcl = entries.filter(e => e.rep && e.rep.bfclDiagnostics).slice(0, 6);
      if (!withBfcl.length) {
        elBfcl.innerHTML = '<div class="empty-state">Keine BFCL Tool-Calling Diagnosen vorhanden.</div>';
      } else {
        const rows = withBfcl.map(e => {
          const bd = e.rep.bfclDiagnostics;
          const cats = Object.entries(bd.byCategoryBps || {}).sort((a, b) => a[0].localeCompare(b[0]));
          const catBars = cats.map(([cat, bps]) => {
            const plain = BFCL_CAT_PLAIN[cat] || 'Tool-Calling-Kategorie';
            const cTip = esc(`<strong>${esc(cat)}: ${fmtPct1(bps)}</strong><br/>${plain}<br/><b>Einordnung:</b> Jede Kategorie hat 4 Aufgaben (1 Aufgabe = 25%).`);
            return `
            <div style="display:grid;grid-template-columns:56px 1fr 48px;gap:6px;align-items:center;font-size:0.73rem;cursor:help" data-tip-custom="${cTip}">
              <span class="mono">${esc(cat)}</span>
              <div class="cell-bar-track" style="height:5px"><div class="cell-bar-fill" style="width:${(bps/100).toFixed(1)}%;background:${scoreColorCss(bps)}"></div></div>
              <span class="mono" style="text-align:right">${fmtPct1(bps)}</span>
            </div>`;
          }).join('');
          return `
            <div style="padding:8px 0;border-bottom:1px solid var(--border)">
              <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;margin-bottom:4px;">
                <strong style="font-size:0.82rem">${esc(e.displayName)} [${esc(e.reasoning)}]</strong>
                <span style="font-size:0.74rem"><span class="badge" data-tip="chart_bfcl_detail" style="cursor:help">Nat ${bd.nativeToolCallItems} / Fallb ${bd.textFallbackToolCallItems}</span> <span class="badge badge-sweet" data-tip="bfcl" style="cursor:help">Abst ${bd.abstentionPassCount}/${bd.abstentionTotalCount}</span></span>
              </div>
              ${catBars}
            </div>`;
        }).join('');
        elBfcl.innerHTML = `<div class="chart-title"><span class="chart-title-left">5B. BFCL Tool Calling — CAT-1..CAT-6 &amp; Abstention ${helpBtn('chart_bfcl_detail')}</span><span class="badge badge-sweet" data-tip="bfcl" style="cursor:pointer">Sandbox</span></div><p class="chart-sub">Hover über CAT-1..CAT-6 erklärt jede Kategorie. Abstention = ehrlich nachfragen statt halluzinieren.</p>${rows}`;
      }

      // 5C. BidiFlip + Interactive Quartet Matrix
      const elBidi = document.getElementById('bidi-section-container');
      const withBidi = entries.filter(e => e.rep && e.rep.bidiPerturbDiagnostics);
      if (!withBidi.length) {
        elBidi.innerHTML = '<div class="empty-state">Noch keine Bidirectional &amp; Perturbation Diagnosen vorhanden.</div>';
        return;
      }

      const bRows = withBidi.map(e => {
        const b = e.rep.bidiPerturbDiagnostics;
        return `
          <tr>
            <td><strong>${esc(e.displayName)}</strong> · ${esc(e.backend)} <span class="badge">${esc(e.reasoning)}</span></td>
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

      // Grouped 4-rate visual bar SVG + Quartet Matrix for top Bidi run
      const topB = withBidi[0].rep.bidiPerturbDiagnostics;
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

      elBidi.innerHTML = `
        <div class="chart-title"><span class="chart-title-left">5C. Bidirectional &amp; Perturbation Reasoning (BidiFlip) ${helpBtn('chart_bidi_detail')}</span><span class="badge badge-rose" style="border-color:#f43f5e;cursor:pointer" data-tip="bidi">FWD-Gated</span></div>
        <p class="chart-sub">Prüft echtes logisches Verstehen: vorwärts (FWD), rückwärts (INV), geänderte Ursache (True Flip) und Stabilität gegen Fülltext (False-Flip möglichst 0%).</p>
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
            <tbody>${bRows}</tbody>
          </table>
        </div>
        <div style="font-size:0.80rem;font-weight:700;margin-bottom:4px;">Quartett-Detailmatrix für #1 (${esc(withBidi[0].displayName)} [${esc(withBidi[0].reasoning)}]) — Hovern für Erwartung vs. Antwort:</div>
        <div class="quartet-grid">${qCards}</div>`;
    }

    function renderOneShotShowcase(scopedRuns) {
      const elToolbar = document.getElementById('oneshot-toolbar');
      const elContainer = document.getElementById('oneshot-showcase-container');
      const runs = scopedRuns.filter(r => (r.oneShotDiagnostics || (r.pillarScores && r.pillarScores.oneshot_repo)));
      if (!runs.length) {
        elToolbar.innerHTML = '';
        elContainer.innerHTML = '<div class="empty-state">Keine One-Shot Repo Ergebnisse im gewählten Scope vorhanden.</div>';
        return;
      }

      if (!state.oneShotRunId || !runs.some(r => r.recordId === state.oneShotRunId)) {
        state.oneShotRunId = runs[0].recordId;
      }
      const runA = runs.find(r => r.recordId === state.oneShotRunId) || runs[0];
      const runB = state.oneShotCompareId ? runs.find(r => r.recordId === state.oneShotCompareId) : null;

      const optA = runs.map(r => {
        const eff = effectiveOneShotForRun(r);
        return `<option value="${esc(r.recordId)}"${r.recordId === runA.recordId ? ' selected' : ''}>${esc(r.modelFamily)} (${esc(r.quant)}) · ${esc(r.backend)} [${esc(r.effectiveReasoningLevel)}] — ${fmtPct(eff.score)} (${eff.reviewed}/${eff.total} ★)</option>`;
      }).join('');
      const optB = `<option value="">Kein Side-by-Side Vergleich</option>` + runs.filter(r => r.recordId !== runA.recordId).map(r => `<option value="${esc(r.recordId)}"${runB && r.recordId === runB.recordId ? ' selected' : ''}>${esc(r.modelFamily)} (${esc(r.quant)}) [${esc(r.effectiveReasoningLevel)}]</option>`).join('');

      elToolbar.innerHTML = `
        <div class="control-field" style="min-width:300px;flex:1;">
          <label for="os-run-a">Inspizierter Lauf (Run A)</label>
          <select id="os-run-a">${optA}</select>
        </div>
        <div class="control-field" style="min-width:250px;flex:0.8;">
          <label for="os-run-b">Optional: Side-by-Side Vergleich (Run B)</label>
          <select id="os-run-b">${optB}</select>
        </div>
        <button type="button" class="btn btn-accent" id="export-draft-reviews-btn">⬇ Browser-Bewertungsentwurf exportieren (JSON)</button>
      `;

      document.getElementById('os-run-a').addEventListener('change', e => { state.oneShotRunId = e.target.value; renderOneShotShowcase(scopedRuns); });
      document.getElementById('os-run-b').addEventListener('change', e => { state.oneShotCompareId = e.target.value; renderOneShotShowcase(scopedRuns); });
      document.getElementById('export-draft-reviews-btn').addEventListener('click', () => {
        const drafts = loadDrafts()[runA.recordId] || {};
        const merged = { ...(runA.oneShotDiagnostics && runA.oneShotDiagnostics.manualReviews ? runA.oneShotDiagnostics.manualReviews : {}), ...drafts };
        const blob = new Blob([JSON.stringify(merged, null, 2)], { type: 'application/json' });
        const url = URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = `manual_reviews_${runA.runId || runA.recordId.slice(0, 8)}.json`;
        a.click();
        URL.revokeObjectURL(url);
      });

      const catalog = DATA.oneShotCatalog || [];
      const relRootA = (DATA.runRelPathsByRecordId && DATA.runRelPathsByRecordId[runA.recordId]) || '';
      const relRootB = runB && DATA.runRelPathsByRecordId ? (DATA.runRelPathsByRecordId[runB.recordId] || '') : '';
      const diagA = runA.oneShotDiagnostics || {};
      const artifactsA = diagA.artifacts || {};
      const reviewsA = diagA.manualReviews || {};
      const draftsA = loadDrafts()[runA.recordId] || {};
      const taskScoresA = diagA.taskScoresBps || {};

      const cards = catalog.map(cat => {
        const art = artifactsA[cat.id];
        const autoBps = taskScoresA[cat.id];
        const hasExecuted = autoBps !== undefined;
        const rev = draftsA[cat.id] || reviewsA[cat.id];
        const isDraft = Boolean(draftsA[cat.id]);
        const item = (runA.items || []).find(i => i.pillarId === 'oneshot_repo' && i.itemId.toUpperCase() === cat.id.toUpperCase());

        const previewUrl = (art && art.relativePreviewImagePath && relRootA) ? `${relRootA}/${art.relativePreviewImagePath}` : '';
        const entryUrlA = (art && art.relativeEntryPath && relRootA) ? `${relRootA}/${art.relativeEntryPath}` : '';
        const artB = runB && runB.oneShotDiagnostics && runB.oneShotDiagnostics.artifacts ? runB.oneShotDiagnostics.artifacts[cat.id] : null;
        const entryUrlB = (artB && artB.relativeEntryPath && relRootB) ? `${relRootB}/${artB.relativeEntryPath}` : '';

        const isHtml = cat.artifactType !== 'cpp20_win32';
        const previewHtml = previewUrl
          ? `<img src="${esc(previewUrl)}" alt="${esc(cat.title)} Screenshot" loading="lazy" onerror="this.style.display='none';this.nextElementSibling.style.display='flex';" /><div class="os-preview-fallback" style="display:none"><span>🖼 Vorschau-Screenshot nicht geladen</span></div>`
          : `<div class="os-preview-fallback"><strong style="color:#f8fafc">${cat.artifactType === 'cpp20_win32' ? '🎮 Natives C++20 Win32 / OpenGL Executable' : (hasExecuted ? '📄 HTML-Artefakt bereit (Vorschau im Vollbild)' : '⏳ Noch nicht abgefragt (in v0.1.0 Quick übersprungen)')}</strong><span>${esc(cat.controlsHint || '')}</span></div>`;

        const checkRows = (art && art.rubricBreakdown && art.rubricBreakdown.length)
          ? art.rubricBreakdown.map(chk => {
              const tip = esc(`<strong>${esc(chk.name)} (Gewicht ${chk.weight}%)</strong><br/>Score: ${fmtPct(chk.scoreBps)}<br/>Detail: ${esc(chk.detail)}`);
              return `<div class="os-check-row" data-tip-custom="${tip}"><span>${chk.passed ? '✓' : '✗'} ${esc(chk.name)}</span><span class="badge ${chk.passed ? 'badge-sweet' : 'badge-rose'} mono">${fmtPct1(chk.scoreBps)}</span></div>`;
            }).join('')
          : (hasExecuted ? `<div class="os-desc">Status: ${esc(item ? item.status : 'Ausgeführt')} · Auto-Score: ${fmtPct(autoBps)}</div>` : `<div class="os-desc">Dieser Task war im älteren 3-Task-Quick-Lauf noch nicht enthalten. In der Desktop-App über „Fehlende One-Shots nachholen“ abrufbar.</div>`);

        const manualBlock = rev
          ? `<div class="os-manual-box">
              <div style="display:flex;justify-content:space-between;align-items:center;">
                <strong>★ Manuelle Bewertung ${isDraft ? '(Browser-Entwurf)' : '(Gespeichert)'}</strong>
                <span class="badge badge-sweet mono">${fmtPct(rev.overallScoreBps)}</span>
              </div>
              <div class="os-dim-grid">
                <div class="os-dim-cell" style="cursor:help" data-tip-custom="<strong>Optik &amp; Design (0–10)</strong><br/>Sieht das Ergebnis ansprechend, modern und stimmig aus — oder billig/kaputt?">Optik<br/><strong>${rev.visualDesignScore10}/10</strong></div>
                <div class="os-dim-cell" style="cursor:help" data-tip-custom="<strong>Funktion &amp; Spielbarkeit (0–10)</strong><br/>Funktioniert alles flüssig beim Klicken/Spielen ohne Hänger oder Bugs?">Funktion<br/><strong>${rev.functionalityScore10}/10</strong></div>
                <div class="os-dim-cell" style="cursor:help" data-tip-custom="<strong>Kreativität &amp; Ideen (0–10)</strong><br/>Originelle Details, Humor, liebevolle Gestaltung statt Standard-Schablone?">Kreativität<br/><strong>${rev.creativityScore10}/10</strong></div>
                <div class="os-dim-cell" style="cursor:help" data-tip-custom="<strong>Prompt-Treue (0–10)</strong><br/>Wurden wirklich alle gewünschten Features aus der Aufgabenstellung umgesetzt?">Treue<br/><strong>${rev.promptFidelityScore10}/10</strong></div>
              </div>
              ${rev.notes ? `<div style="margin-top:6px;color:var(--text-muted)">„${esc(rev.notes)}“</div>` : ''}
            </div>`
          : `<div class="os-manual-box" style="opacity:0.85"><strong>☆ Noch nicht manuell bewertet</strong> — testen Sie das Ergebnis und vergeben Sie unten oder in der App eine Note.</div>`;

        const actionBtns = [];
        const isFileMultiFile = cat.artifactType === 'multifile_html' && window.location.protocol === 'file:';
        if (isHtml && entryUrlA) {
          actionBtns.push(`<button type="button" class="btn btn-sm btn-primary os-play-btn" data-task="${esc(cat.id)}" data-title="${esc(cat.title)}" data-url-a="${esc(entryUrlA)}" data-url-b="${esc(entryUrlB)}">▶ Live testen ${entryUrlB ? '(A vs B)' : '(Modal)'}</button>`);
          actionBtns.push(`<a class="btn btn-sm" href="${esc(entryUrlA)}" target="_blank" rel="noopener">↗ Neuer Tab</a>`);
          if (isFileMultiFile) {
            actionBtns.push(`<span class="badge badge-warn" data-tip-custom="<strong>ES-Module CORS-Hinweis (file:)</strong><br/>Dieses Projekt nutzt ES6-Module. Beim direkten Öffnen über <code>file:</code> blockieren Browser Modul-Imports per CORS.<br/>Bitte über <strong>One-Shot Studio ★</strong> in der PandaBench-App (lokaler HTTP-Server) oder über <code>start_pandalight_server.bat</code> im Run-Ordner starten.">⚠ HTTP/Server-Start nötig</span>`);
          }
        } else if (!isHtml && art && art.relativeEntryPath && relRootA) {
          actionBtns.push(`<span class="pill-badge mono" style="font-size:0.71rem" data-tip-custom="${esc(`<strong>Natives C++20 Executable</strong><br/>In der Desktop-App unter „One-Shot Studio &amp; Bewertung“ direkt per 1-Klick starten.<br/>Relativer Pfad: ${relRootA}/${art.relativeEntryPath}`)}">🎮 skategame.exe bereit (Start in App)</span>`);
        } else if (!isHtml && art && art.relativeSourcePath && relRootA) {
          actionBtns.push(`<a class="btn btn-sm" href="${esc(`${relRootA}/${art.relativeSourcePath}`)}" target="_blank" rel="noopener">📄 skategame.cpp</a>`);
        }

        const draftFormId = `draft-${cat.id}`;
        const v0 = rev ? rev.visualDesignScore10 : 8, f0 = rev ? rev.functionalityScore10 : 8, c0 = rev ? rev.creativityScore10 : 8, p0 = rev ? rev.promptFidelityScore10 : 8;

        return `
          <article class="os-card">
            <div class="os-preview">
              ${previewHtml}
              <span class="os-type-chip">${esc(cat.id)} · ${esc(cat.artifactType)}</span>
              <span class="os-score-chip mono" data-tip="oneshot" style="cursor:help">${hasExecuted ? `Auto ${fmtPct1(autoBps)}` : 'Nicht abgefragt'}</span>
            </div>
            <div class="os-body">
              <div>
                <h3 class="os-title">${esc(cat.title)}</h3>
                <p class="os-desc">${esc(cat.summary)}</p>
              </div>
              <div class="os-checks">${checkRows}</div>
              ${manualBlock}
              <details style="font-size:0.76rem">
                <summary style="cursor:pointer;color:var(--accent);font-weight:600">✎ Im Browser bewerten (Entwurf)</summary>
                <div id="${draftFormId}" style="margin-top:8px;display:grid;gap:6px;background:var(--bg-subtle);padding:8px;border-radius:8px;border:1px solid var(--border)">
                  <div style="display:grid;grid-template-columns:1fr 1fr;gap:6px">
                    <label>Optik (0–10): <input type="number" min="0" max="10" value="${v0}" class="df-v" style="width:55px;padding:3px" /></label>
                    <label>Funktion (0–10): <input type="number" min="0" max="10" value="${f0}" class="df-f" style="width:55px;padding:3px" /></label>
                    <label>Kreativität (0–10): <input type="number" min="0" max="10" value="${c0}" class="df-c" style="width:55px;padding:3px" /></label>
                    <label>Treue (0–10): <input type="number" min="0" max="10" value="${p0}" class="df-p" style="width:55px;padding:3px" /></label>
                  </div>
                  <input type="text" placeholder="Notiz / Kritik (z. B. Optik top, Physik hängt)..." value="${esc(rev ? rev.notes : '')}" class="df-n" style="padding:5px;font-size:0.76rem" />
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
      (recB.items || []).forEach(it => bMap.set(`${it.pillarId.toLowerCase()}__${it.itemId.toLowerCase()}`, it));

      const diffs = [], itemDiffs = [], buckets = new Map();
      let winsA = 0, winsB = 0, ties = 0, excluded = 0, sumThinkA = 0, sumThinkB = 0;

      for (const itA of (recA.items || [])) {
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

      // Holm-Bonferroni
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
        return;
      }

      if (!state.pairRecordA || !scopedRuns.some(r => r.recordId === state.pairRecordA)) state.pairRecordA = scopedRuns[0].recordId;
      if (!state.pairRecordB || !scopedRuns.some(r => r.recordId === state.pairRecordB) || state.pairRecordB === state.pairRecordA) {
        state.pairRecordB = (scopedRuns.find(r => r.recordId !== state.pairRecordA) || scopedRuns[0]).recordId;
      }

      const optsFor = selId => scopedRuns.map(r => `<option value="${esc(r.recordId)}"${r.recordId === selId ? ' selected' : ''}>${esc(r.modelFamily)} (${esc(r.quant)}) · ${esc(r.backend)} · ${esc(r.kvCacheKey)} [${esc(r.effectiveReasoningLevel)}] (${fmtPct(effectiveCompositesForRun(r).harmonic)})</option>`).join('');

      el.innerHTML = `
        <div class="pair-selectors">
          <div class="control-field"><label for="pair-run-a">Konfiguration A (Links/Rechts +)</label><select id="pair-run-a">${optsFor(state.pairRecordA)}</select></div>
          <div class="control-field"><label for="pair-run-b">Konfiguration B (Baseline −)</label><select id="pair-run-b">${optsFor(state.pairRecordB)}</select></div>
          <button type="button" class="btn" id="pair-swap-btn">⇄ A ↔ B tauschen</button>
        </div>
        <div id="pair-detail"></div>`;

      document.getElementById('pair-run-a').addEventListener('change', e => { state.pairRecordA = e.target.value; renderPairedSection(scopedRuns); });
      document.getElementById('pair-run-b').addEventListener('change', e => { state.pairRecordB = e.target.value; renderPairedSection(scopedRuns); });
      document.getElementById('pair-swap-btn').addEventListener('click', () => { [state.pairRecordA, state.pairRecordB] = [state.pairRecordB, state.pairRecordA]; renderPairedSection(scopedRuns); });

      const recA = scopedRuns.find(r => r.recordId === state.pairRecordA) || scopedRuns[0];
      const recB = scopedRuns.find(r => r.recordId === state.pairRecordB) || scopedRuns[1];
      const p = computeDynamicPair(recA, recB);

      // Diverging Butterfly SVG Chart
      const pcs = p.pillarComparisons || [];
      const bw = 660, padL = 140, padR = 64, labelGap = 58, padT = 22, padB = 26, rowH = 38;
      const bh = padT + Math.max(1, pcs.length) * rowH + padB;
      const halfW = (bw - padL - padR - labelGap * 2) / 2;
      const midX = padL + labelGap + halfW;
      const maxAbs = Math.max(1500, ...pcs.map(x => Math.abs(x.meanDiffBps)));
      let bSvg = `<svg viewBox="0 0 ${bw} ${bh}" width="100%" style="max-width:${bw}px;height:auto;">`;
      bSvg += `<line x1="${midX}" y1="${padT - 6}" x2="${midX}" y2="${bh - padB}" stroke="var(--border-strong)" stroke-width="1.5" />`;
      bSvg += `<text x="${midX - 8}" y="14" fill="var(--rose-text)" font-size="10" text-anchor="end">← B besser</text>`;
      bSvg += `<text x="${midX + 8}" y="14" fill="var(--green-text)" font-size="10" text-anchor="start">A besser →</text>`;

      pcs.forEach((pc, idx) => {
        const y = padT + idx * rowH + 6;
        const barW = (Math.abs(pc.meanDiffBps) / maxAbs) * halfW;
        const isPos = pc.meanDiffBps >= 0;
        const bx = isPos ? midX : midX - barW;
        const fill = isPos ? 'var(--green)' : 'var(--rose)';
        const sig = pc.holmAdjustedPValueBps <= 500 ? ' ★' : '';
        const absDiffPp = Math.abs(pc.meanDiffBps) / 100;
        const relHint = pc.holmAdjustedPValueBps <= 500
          ? '★ Statistisch belastbarer Unterschied (kein Rauschen)'
          : (absDiffPp < 2.5 ? 'Unter 2,5 pp — praktisch Gleichstand / Messrauschen' : 'Optischer Trend, aber bei dieser Aufgabenzahl statistisch noch nicht gesichert (Holm p > 0.05)');
        const tip = esc(`<strong>${esc(pc.displayName)}</strong><br/>A: ${fmtPct(pc.meanScoreABps)} vs B: ${fmtPct(pc.meanScoreBBps)}<br/>Diff: ${(pc.meanDiffBps >= 0 ? '+' : '') + (pc.meanDiffBps/100).toFixed(2)} pp<br/>Holm p: ${(pc.holmAdjustedPValueBps/10000).toFixed(4)} · Cliff's δ: ${(pc.cliffsDeltaBps/10000).toFixed(3)}<br/><b>Einordnung:</b> ${relHint}`);
        bSvg += `<text x="${padL - 8}" y="${y + 15}" fill="var(--text)" font-size="10.8" font-weight="600" text-anchor="end">${esc(pc.displayName)}${sig}</text>`;
        bSvg += `<rect x="${bx.toFixed(1)}" y="${y}" width="${Math.max(2, barW).toFixed(1)}" height="18" rx="3" fill="${fill}" data-tip-custom="${tip}" style="cursor:help" />`;
        const lx = isPos ? bx + Math.max(2, barW) + 6 : bx - 6;
        const anchor = isPos ? 'start' : 'end';
        bSvg += `<text x="${lx.toFixed(1)}" y="${y + 13}" fill="var(--text-muted)" font-size="10" class="mono" text-anchor="${anchor}">${(pc.meanDiffBps >= 0 ? '+' : '') + (pc.meanDiffBps / 100).toFixed(1)} pp</text>`;
      });
      bSvg += '</svg>';

      // Heatmap
      const hmGroups = PILLAR_META.map(pm => {
        const items = (p.itemDiffs || []).filter(d => d.pillarId.toLowerCase() === pm.id);
        if (!items.length) return '';
        const cells = items.map((it, idx) => {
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
          ? `✅ <strong>Klartext:</strong> ${leader} ist hier um <strong>${absOverallPp.toFixed(1)} Prozentpunkte</strong> besser — und der Vorteil ist statistisch abgesichert (p=${(p.exactSignPValueBps/10000).toFixed(4)}, kein bloßes Rauschen).`
          : (absOverallPp < 2.0
            ? `⚖️ <strong>Klartext:</strong> Nur ${absOverallPp.toFixed(1)} Prozentpunkte Unterschied (p=${(p.exactSignPValueBps/10000).toFixed(4)}) — das liegt voll im normalen Messrauschen. Im Alltag sind beide praktisch gleich stark.`
            : `🔍 <strong>Klartext:</strong> ${leader} liegt zwar um ${absOverallPp.toFixed(1)} Prozentpunkte vorne, aber der Vorzeichentest (p=${(p.exactSignPValueBps/10000).toFixed(4)}, Bilanz ${p.winsA} vs. ${p.winsB}) ist noch nicht sicher unter 0.05 — schau in die Heatmap rechts, ob einzelne große Ausreißer den Schnitt ziehen.`));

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
          <div class="chart-box"><div class="chart-title"><span class="chart-title-left">Säulen-Delta Butterfly-Diagramm (A − B) ${helpBtn('chart_butterfly')}</span><span class="badge" data-tip="holm_p" style="cursor:pointer">★ = p_Holm ≤ 0.05</span></div><p class="chart-sub">Grün rechts = A besser · Rot links = B besser · Kurze Balken (< 2–3 pp) sind meist Rauschen.</p>${bSvg}</div>
          <div class="chart-box"><div class="chart-title"><span class="chart-title-left">Item-Level Diff-Heatmap (+ = A gewinnt · − = B gewinnt) ${helpBtn('chart_heatmap')}</span><span class="badge" data-tip="shared_items" style="cursor:pointer">${p.sharedExecutedItems} Items</span></div><p class="chart-sub">Jedes Kästchen ist 1 einzelne Aufgabe — hovern zeigt Score A vs. B und Denkzeit.</p><div style="margin-top:6px">${hmGroups || '<div class="empty-state">Keine Item-Diffs im Archiv-Bundle enthalten.</div>'}</div></div>
        </div>
        <div class="table-wrap">
          <table>
            <thead><tr><th data-tip="harmonic">Säule</th><th class="num" data-tip="shared_items">Shared (Skip)</th><th class="num" data-tip="delta_pp">Mean A</th><th class="num" data-tip="delta_pp">Mean B</th><th class="num" data-tip="delta_pp">Diff (A−B)</th><th class="num" data-tip="wlt">W / L / T</th><th class="num" data-tip="cliffs">Cliff's δ</th><th class="num" data-tip="sign_p">Sign p</th><th class="num" data-tip="holm_p">Holm p</th></tr></thead>
            <tbody>${pRows}</tbody>
          </table>
        </div>`;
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

    function openHelpTopic(key) {
      const g = GLOSSARY[key];
      if (!g) { openFullGlossary(); return; }
      tooltip.classList.remove('visible');
      tooltip.setAttribute('aria-hidden', 'true');
      currentTipTarget = null;
      helpTitle.textContent = g.title;
      helpBody.innerHTML = `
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

    // Click on any ? button, info-chip, or clickable badge with data-tip opens the pinned help modal
    document.addEventListener('click', e => {
      const trigger = e.target.closest('.help-q[data-tip], .info-chip[data-tip], .pill-badge[data-tip], .badge[data-tip]');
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
      let x = ev.clientX + 16, y = ev.clientY + 16;
      if (x + rect.width + pad > window.innerWidth) x = Math.max(pad, ev.clientX - rect.width - 14);
      if (y + rect.height + pad > window.innerHeight) y = Math.max(pad, ev.clientY - rect.height - 14);
      tooltip.style.left = x + 'px';
      tooltip.style.top = y + 'px';
    }
    document.addEventListener('pointerover', e => {
      if (helpModal.classList.contains('open')) return;
      const t = e.target.closest('[data-tip], [data-tip-custom]');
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

    // RULER subtab buttons
    document.getElementById('ruler-view-tabs').querySelectorAll('button').forEach(btn => {
      btn.addEventListener('click', () => {
        document.getElementById('ruler-view-tabs').querySelectorAll('button').forEach(b => b.classList.remove('active'));
        btn.classList.add('active');
        state.rulerView = btn.dataset.rview;
        renderRulerSection(buildEntries());
      });
    });

    function updateModeBadge() {
      const labels = {
        human_preferred: 'One-Shot: Manuell bevorzugt ★',
        hybrid: 'One-Shot: 50:50 Hybrid',
        auto: 'One-Shot: Rein Automatisch'
      };
      document.getElementById('oneshot-mode-badge').textContent = labels[state.oneShotMode] || labels.human_preferred;
    }

    function render() {
      updateModeBadge();
      document.getElementById('record-count-badge').textContent = `${(DATA.records || []).length} Archived Runs`;
      renderReasonPills();
      const scopedRuns = getScopedAndSearchedRuns();
      const entries = buildEntries();
      renderExecKpis(entries, scopedRuns);
      renderLeaderboard(entries);
      renderProfilesSection(entries);
      renderRulerSection(entries);
      renderReasoningSection(entries);
      renderPillarsDeepSection(entries);
      renderOneShotShowcase(scopedRuns);
      renderPairedSection(scopedRuns);
    }

    elGroup.addEventListener('change', () => { state.groupBy = elGroup.value; render(); });
    elScope.addEventListener('change', () => { state.scope = elScope.value; state.reasonFilter = 'all'; render(); });
    elAgg.addEventListener('change', () => { state.aggregate = elAgg.value; render(); });
    elOsMode.addEventListener('change', () => { state.oneShotMode = elOsMode.value; render(); });
    elSearch.addEventListener('input', () => { state.search = elSearch.value; render(); });
    elThemeBtn.addEventListener('click', () => {
      const root = document.documentElement;
      const next = root.getAttribute('data-theme') === 'light' ? 'dark' : 'light';
      root.setAttribute('data-theme', next);
      elThemeBtn.textContent = next === 'light' ? 'Theme: Hell' : 'Theme: Dunkel';
    });

    render();
  })();
  </script>
</body>
</html>
""";

        return template;
    }

    private static ComparisonReportBundle BuildReportBundle(
        IReadOnlyList<ArchivedRunRecord> records,
        string reportsDir,
        ComparisonGroupBy requestedDefaultGroupBy,
        ComparisonGroupBy resolvedDefaultGroupBy,
        ComparisonScope defaultScope)
    {
        var runRelPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var fullReportsDir = Path.GetFullPath(reportsDir);
        var inferredDataRoot = Path.GetDirectoryName(Path.GetDirectoryName(fullReportsDir));

        var compactRecords = records
            .Select(r =>
            {
                string? resolvedRunDir = null;
                if (!string.IsNullOrWhiteSpace(inferredDataRoot) && !string.IsNullOrWhiteSpace(r.RunId))
                {
                    var siblingRunDir = Path.Combine(inferredDataRoot, "Runs", r.RunId);
                    if (Directory.Exists(siblingRunDir))
                    {
                        resolvedRunDir = siblingRunDir;
                    }
                }

                if (resolvedRunDir is null && !string.IsNullOrWhiteSpace(r.RunDirectory) && Directory.Exists(r.RunDirectory))
                {
                    resolvedRunDir = r.RunDirectory;
                }

                if (!string.IsNullOrWhiteSpace(resolvedRunDir))
                {
                    var fullRunDir = Path.GetFullPath(resolvedRunDir);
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

                return r with
                {
                    OneShotDiagnostics = r.OneShotDiagnostics?.WithRecalculatedScores()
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
            OneShotCatalog = BuildOneShotCatalog(),
            CohortsByScope = cohortsByScope,
            PairedComparisons = pairedComparisons
        };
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
            new() { Id = "OS-05", Slug = "skategame_cpp20", Title = "3D Splatter Skateboarding Game (Single-File C++20)", ArtifactType = "cpp20_win32", Summary = GetGermanSummaryForTask("OS-05"), ControlsHint = GetControlsHintForTask("OS-05") },
            new() { Id = "OS-06", Slug = "pandalight_rpg", Title = "PandaLight (Modular Procedural Pixel-Art Action RPG)", ArtifactType = "multifile_html", Summary = GetGermanSummaryForTask("OS-06"), ControlsHint = GetControlsHintForTask("OS-06") }
        ];
    }

    private static string GetGermanSummaryForTask(string taskId) => taskId.ToUpperInvariant() switch
    {
        "OS-01" => "Kreative deutsche Web-Landingpage mit magischem Dark-Design, Inline-SVGs, 3 Katzenprofilen (Leckerlis) und animiertem 0–100% Adoptions-Modal.",
        "OS-02" => "Echte HTML5-Canvas 7-Stufen-Physik-Kettenreaktion (Ball → Hebel → Würfel → Rampe → Schalter → Ventilator → Papierflieger) ohne Timer-Fakes.",
        "OS-03" => "100% Offline 12-Folien-Präsentation mit maßgeschneiderten SVG-Visualisierungen, striktem Buzzword-Verbot und 75–95-Wörter-Sprechernotizen.",
        "OS-04" => "Spielbarer Arcade-Shooter mit Web-Audio, Treibstoffphysik, 4 freischaltbaren Waffen, Überhitzung, Haltbarkeit und UFO-Drops.",
        "OS-05" => "Abhängigkeitsfreies Single-File C++20 Win32/OpenGL-3D-Spiel mit Physik, Ragdoll, Blut-Decals, NYC-Park und PCM-Audio.",
        "OS-06" => "Modulares Multi-File-HTML5-Action-RPG mit Stadt-Hub, Händler, Quests, prozeduralen Dungeons (Seed + Boss), Beleuchtung & LocalStorage.",
        _ => string.Empty
    };

    private static string GetControlsHintForTask(string taskId) => taskId.ToUpperInvariant() switch
    {
        "OS-01" => "Adopt-Buttons klicken & Fortschritts-Modal testen",
        "OS-02" => "Läuft automatisch & setzt nach 3 s zurück",
        "OS-03" => "Pfeiltasten / Space · O = Übersicht · N = Notizen",
        "OS-04" => "Enter = Start · Pfeile/WASD · Space = Schuss · 1–4 Waffen",
        "OS-05" => "Win32 OpenGL EXE · WASD / Pfeile / Space Ollie / R Respawn",
        "OS-06" => "WASD · Maus = Zielen/Angriff · E = Interagieren · I/M/Esc",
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
        public List<OneShotCatalogItem> OneShotCatalog { get; init; } = [];
        public Dictionary<string, IReadOnlyList<ReasoningScalingCohort>> CohortsByScope { get; init; } = new();
        public List<PairedComparisonResult> PairedComparisons { get; init; } = [];
    }
}
