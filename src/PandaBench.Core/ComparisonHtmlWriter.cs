using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PandaBench.Core;

/// <summary>
/// Generates a 100% offline self-contained interactive <c>comparison.html</c> (with embedded
/// Base64 <c>PandaBench.png</c> favicon &amp; header emblem, inline SVG charts, dark/light themes,
/// and Lean-4 paired statistical comparison data) plus <c>comparison.csv</c> strictly inside
/// <c>&lt;ArchiveRoot&gt;\_reports\</c>.
/// </summary>
public static class ComparisonHtmlWriter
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
        var htmlContent = BuildHtml(records, defaultGroupBy, resolvedGroupBy, defaultScope);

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
        ComparisonGroupBy requestedDefaultGroupBy,
        ComparisonGroupBy resolvedDefaultGroupBy,
        ComparisonScope defaultScope)
    {
        var logoBase64 = LoadEmbeddedLogoBase64();
        var bundle = BuildReportBundle(records, requestedDefaultGroupBy, resolvedDefaultGroupBy, defaultScope);
        var bundleJson = EscapeJsonForScriptTag(JsonSerializer.Serialize(bundle, JsonOptions));

        var faviconTag = string.IsNullOrEmpty(logoBase64)
            ? string.Empty
            : $"<link rel=\"icon\" type=\"image/png\" href=\"data:image/png;base64,{logoBase64}\" />";

        var headerLogoHtml = string.IsNullOrEmpty(logoBase64)
            ? "<div class=\"brand-fallback\" aria-hidden=\"true\">PB</div>"
            : $"<img class=\"brand-logo\" src=\"data:image/png;base64,{logoBase64}\" alt=\"PandaBench Logo\" width=\"42\" height=\"42\" />";

        return $$"""
<!DOCTYPE html>
<html lang="de" data-theme="dark">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <title>PandaBench v{{BenchmarkDefaults.ToolVersion}} — Scientific LLM Comparison Report</title>
  {{faviconTag}}
  <style>
    :root {
      --bg: #0b0f17;
      --bg-elev: #121826;
      --bg-card: #161e2e;
      --bg-subtle: #1b2436;
      --border: #28344d;
      --text: #eef2ff;
      --text-muted: #9aa8c7;
      --accent: #38bdf8;
      --accent-2: #a78bfa;
      --green: #34d399;
      --amber: #fbbf24;
      --red: #f87171;
      --badge-bg: #1e293b;
      --shadow: 0 10px 30px rgba(0, 0, 0, 0.35);
      --grid-line: rgba(148, 163, 184, 0.16);
    }
    html[data-theme="light"] {
      --bg: #f4f7fb;
      --bg-elev: #ffffff;
      --bg-card: #ffffff;
      --bg-subtle: #edf2f8;
      --border: #cfd9e8;
      --text: #0f172a;
      --text-muted: #475569;
      --accent: #0284c7;
      --accent-2: #6d28d9;
      --green: #059669;
      --amber: #b45309;
      --red: #dc2626;
      --badge-bg: #e2e8f0;
      --shadow: 0 8px 24px rgba(15, 23, 42, 0.08);
      --grid-line: rgba(51, 65, 85, 0.14);
    }
    * { box-sizing: border-box; }
    body {
      margin: 0;
      font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, Inter, Arial, sans-serif;
      background: var(--bg);
      color: var(--text);
      line-height: 1.45;
    }
    .container {
      max-width: 1520px;
      margin: 0 auto;
      padding: 20px 24px 48px;
    }
    header.topbar {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      justify-content: space-between;
      gap: 16px;
      padding: 16px 20px;
      background: var(--bg-card);
      border: 1px solid var(--border);
      border-radius: 14px;
      box-shadow: var(--shadow);
      margin-bottom: 18px;
    }
    .brand {
      display: flex;
      align-items: center;
      gap: 14px;
    }
    .brand-logo {
      border-radius: 10px;
      border: 1px solid var(--border);
      object-fit: cover;
      background: var(--bg-subtle);
    }
    .brand-fallback {
      width: 42px;
      height: 42px;
      border-radius: 10px;
      background: var(--accent);
      color: #fff;
      font-weight: 800;
      display: grid;
      place-items: center;
    }
    .brand h1 {
      margin: 0;
      font-size: 1.25rem;
      letter-spacing: -0.01em;
    }
    .brand-sub {
      font-size: 0.82rem;
      color: var(--text-muted);
      margin-top: 2px;
    }
    .top-actions {
      display: flex;
      align-items: center;
      gap: 10px;
      flex-wrap: wrap;
    }
    .pill-badge {
      display: inline-flex;
      align-items: center;
      gap: 6px;
      padding: 4px 10px;
      border-radius: 999px;
      font-size: 0.76rem;
      font-weight: 600;
      background: var(--badge-bg);
      color: var(--text);
      border: 1px solid var(--border);
    }
    button.theme-btn {
      cursor: pointer;
      padding: 7px 14px;
      border-radius: 8px;
      border: 1px solid var(--border);
      background: var(--bg-subtle);
      color: var(--text);
      font-weight: 600;
      font-size: 0.84rem;
    }
    button.theme-btn:hover { border-color: var(--accent); }
    .controls {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(210px, 1fr));
      gap: 12px;
      padding: 14px 16px;
      background: var(--bg-card);
      border: 1px solid var(--border);
      border-radius: 12px;
      margin-bottom: 16px;
    }
    .control-field {
      display: flex;
      flex-direction: column;
      gap: 5px;
    }
    .control-field label {
      font-size: 0.75rem;
      font-weight: 700;
      text-transform: uppercase;
      letter-spacing: 0.04em;
      color: var(--text-muted);
    }
    select, input[type="search"] {
      width: 100%;
      padding: 8px 10px;
      border-radius: 8px;
      border: 1px solid var(--border);
      background: var(--bg-elev);
      color: var(--text);
      font-size: 0.86rem;
    }
    .reason-filter-bar {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 8px;
      margin-bottom: 18px;
    }
    .reason-pill {
      cursor: pointer;
      padding: 5px 12px;
      border-radius: 999px;
      border: 1px solid var(--border);
      background: var(--bg-card);
      color: var(--text-muted);
      font-size: 0.8rem;
      font-weight: 600;
    }
    .reason-pill.active {
      background: var(--accent);
      color: #06131f;
      border-color: var(--accent);
    }
    html[data-theme="light"] .reason-pill.active { color: #ffffff; }
    section.card {
      background: var(--bg-card);
      border: 1px solid var(--border);
      border-radius: 14px;
      padding: 18px 20px;
      margin-bottom: 18px;
      box-shadow: var(--shadow);
    }
    section.card h2 {
      margin: 0 0 4px;
      font-size: 1.08rem;
    }
    .section-desc {
      margin: 0 0 14px;
      font-size: 0.83rem;
      color: var(--text-muted);
    }
    .table-wrap {
      overflow-x: auto;
    }
    th, td {
      padding: 7px 7px;
      border-bottom: 1px solid var(--border);
      text-align: left;
      white-space: nowrap;
    }
    th {
      font-size: 0.72rem;
      text-transform: uppercase;
      letter-spacing: 0.03em;
      color: var(--text-muted);
      background: var(--bg-subtle);
      position: sticky;
      top: 0;
    }
    table {
      width: 100%;
      border-collapse: collapse;
      font-size: 0.80rem;
    }
    td.num, th.num { text-align: right; font-variant-numeric: tabular-nums; }
    tr:hover td { background: var(--bg-subtle); }
    .badge {
      display: inline-block;
      padding: 2px 8px;
      border-radius: 6px;
      font-size: 0.75rem;
      font-weight: 600;
      border: 1px solid var(--border);
      background: var(--badge-bg);
      color: var(--text);
    }
    .badge-sweet {
      background: rgba(52, 211, 153, 0.16);
      border-color: var(--green);
      color: var(--green);
    }
    .badge-pareto {
      background: rgba(56, 189, 248, 0.14);
      border-color: var(--accent);
      color: var(--accent);
    }
    .badge-sig {
      background: rgba(167, 139, 250, 0.16);
      border-color: var(--accent-2);
      color: var(--accent-2);
    }
    .badge-warn {
      background: rgba(251, 191, 36, 0.16);
      border-color: var(--amber);
      color: var(--amber);
    }
    .chart-grid-2 {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(460px, 1fr));
      gap: 16px;
    }
    .chart-box {
      background: var(--bg-elev);
      border: 1px solid var(--border);
      border-radius: 10px;
      padding: 12px;
      overflow-x: auto;
    }
    .chart-title {
      font-size: 0.86rem;
      font-weight: 700;
      margin: 0 0 8px;
    }
    .legend {
      display: flex;
      flex-wrap: wrap;
      gap: 10px;
      margin-top: 8px;
      font-size: 0.78rem;
      color: var(--text-muted);
    }
    .legend-item {
      display: inline-flex;
      align-items: center;
      gap: 6px;
    }
    .legend-dot {
      width: 10px;
      height: 10px;
      border-radius: 50%;
      display: inline-block;
    }
    .pair-selectors {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(260px, 1fr));
      gap: 12px;
      margin-bottom: 14px;
    }
    .verdict-box {
      padding: 12px 14px;
      border-radius: 10px;
      background: var(--bg-subtle);
      border: 1px solid var(--border);
      margin-bottom: 14px;
      font-size: 0.86rem;
    }
    .empty-state {
      padding: 20px;
      text-align: center;
      color: var(--text-muted);
      border: 1px dashed var(--border);
      border-radius: 10px;
      font-size: 0.88rem;
    }
    footer {
      margin-top: 24px;
      text-align: center;
      font-size: 0.8rem;
      color: var(--text-muted);
    }
  </style>
</head>
<body>
  <div class="container">
    <header class="topbar">
      <div class="brand">
        {{headerLogoHtml}}
        <div>
          <h1>PandaBench v{{BenchmarkDefaults.ToolVersion}} — Scientific LLM Comparison Report</h1>
          <div class="brand-sub" id="report-meta">Offline Self-Contained Report · Lean 4 Verified Fixed-Point Metrics</div>
        </div>
      </div>
      <div class="top-actions">
        <span class="pill-badge">MIT License</span>
        <span class="pill-badge" id="record-count-badge">0 Runs</span>
        <button type="button" class="theme-btn" id="theme-toggle">Theme: Dunkel / Hell</button>
      </div>
    </header>

    <div class="controls">
      <div class="control-field">
        <label for="group-by">Gruppierung</label>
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
        <label for="scope-select">Scope</label>
        <select id="scope-select">
          <option value="OfficialComparableOnly">Official Comparable Only</option>
          <option value="CompleteRuns">Complete Runs (inkl. Quick)</option>
          <option value="AllRuns">All Runs (inkl. Incomplete)</option>
        </select>
      </div>
      <div class="control-field">
        <label for="agg-select">Aggregation</label>
        <select id="agg-select">
          <option value="Mean">Mean</option>
          <option value="Median">Median</option>
          <option value="BestRun">Best Run</option>
          <option value="LatestRun">Latest Run</option>
        </select>
      </div>
      <div class="control-field">
        <label for="search-input">Filter / Suche</label>
        <input type="search" id="search-input" placeholder="Modell, Quant, Backend, KV..." />
      </div>
    </div>

    <div class="reason-filter-bar" id="reason-pills"></div>

    <section class="card">
      <h2>1. Leaderboard</h2>
      <p class="section-desc">Harmonic &amp; Arithmetic Composite (1:1:1:1:1), 95% Wilson CI, Dual Context Ceiling (Aktiv / Modell-Max), 5-Pillar Scores, Effektiver Kontext und Thinking-Token-Effizienz.</p>
      <div class="table-wrap" id="leaderboard-container"></div>
    </section>

    <section class="card">
      <h2>2. 5-Pillar Comparison Bars</h2>
      <p class="section-desc">Vergleich über alle fünf Säulen: Code Hybrid, RULER 32k–512k, BFCL Tools, One-Shot Repo und Bidirectional &amp; Perturbation.</p>
      <div class="chart-box" id="pillar-bars-container"></div>
    </section>

    <section class="card">
      <h2>3. RULER 32k → 64k → 128k → 256k → 420k → 512k Context &amp; KV-Cache Degradation</h2>
      <p class="section-desc">Log-Skala über 32k..512k Checkpoints mit 80%-Effektivitätsgrenze, Modell-n_ctx_train und Server-VRAM-Deckel.</p>
      <div class="chart-box" id="ruler-chart-container"></div>
    </section>

    <section class="card">
      <h2>4. Reasoning-Level Scaling &amp; Thinking-Token Pareto Frontier (off → xhigh)</h2>
      <p class="section-desc">Skalierungskurve, Thinking-Token vs. Harmonic-Score Pareto-Frontier (★ Sweet-Spot) sowie Holm-Bonferroni-adjustierte Signifikanz gegen Baseline.</p>
      <div id="reasoning-section-container"></div>
    </section>

    <section class="card">
      <h2>5. Bidirectional &amp; Perturbation Reasoning Breakdown</h2>
      <p class="section-desc">Question-Flipping (Fwd/Inv), Lasttragende Counterfactual-Perturbation (Cond. True Flip-Rate) und Invarianz-Stabilität (Cond. False-Flip Rate) unter Fwd-Gating.</p>
      <div class="table-wrap" id="bidi-section-container"></div>
    </section>

    <section class="card">
      <h2>6. Lean-4 Paired Statistical Comparison Matrix</h2>
      <p class="section-desc">Paarweiser Vergleich über gemeinsame ausgeführte Items (unter Ausschluss von Context-Limit-Skips) mit Bootstrap 95% CI, Cliff's δ, Exact Paired Sign Test und Holm-Bonferroni p-Werten.</p>
      <div id="paired-section-container"></div>
    </section>

    <footer>
      PandaBench v{{BenchmarkDefaults.ToolVersion}} · MIT License · Pure Offline Self-Contained Report
    </footer>
  </div>

  <script id="pandabench-data" type="application/json">{{bundleJson}}</script>
  <script>
  (() => {
    const DATA = JSON.parse(document.getElementById('pandabench-data').textContent);
    const RULER_TIERS = [32768, 65536, 131072, 262144, 430080, 524288];
    const RULER_LABELS = { 32768: '32k', 65536: '64k', 131072: '128k', 262144: '256k', 430080: '420k', 524288: '512k' };
    const REASON_RANK = { off: 0, minimal: 1, low: 2, medium: 3, high: 4, xhigh: 5, default: 10 };
    const PALETTE = ['#38bdf8', '#a78bfa', '#34d399', '#fbbf24', '#f87171', '#f472b6', '#2dd4bf', '#fb923c'];

    const state = {
      groupBy: DATA.requestedDefaultGroupBy || 'Auto',
      scope: DATA.defaultScope || 'CompleteRuns',
      aggregate: 'Mean',
      reasonFilter: 'all',
      search: ''
    };

    const elGroup = document.getElementById('group-by');
    const elScope = document.getElementById('scope-select');
    const elAgg = document.getElementById('agg-select');
    const elSearch = document.getElementById('search-input');
    const elThemeBtn = document.getElementById('theme-toggle');

    elGroup.value = state.groupBy;
    elScope.value = state.scope;
    elAgg.value = state.aggregate;

    function esc(s) {
      return String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
    }
    function fmtPct(bps) { return ((Number(bps) || 0) / 100).toFixed(2) + '%'; }
    function fmtCtx(n) {
      if (!n || n <= 0) return '—';
      return n % 1024 === 0 ? (n / 1024) + 'k' : (n >= 1000 ? (n / 1000).toFixed(1) + 'k' : String(n));
    }
    function normReason(v) {
      const t = String(v || 'default').trim().toLowerCase();
      return t || 'default';
    }
    function roundEven(num, den) {
      if (!den) return 0;
      const sign = (num < 0) !== (den < 0) ? -1 : 1;
      const a = Math.abs(Math.trunc(num));
      const b = Math.abs(Math.trunc(den));
      const q = Math.floor(a / b);
      const r = a % b;
      const twice = r * 2;
      let mag = q;
      if (twice > b || (twice === b && (q % 2 !== 0))) mag = q + 1;
      return sign * mag;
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

    function buildEntries() {
      const scoped = filterScope(DATA.records || [], state.scope);
      const filteredReason = state.reasonFilter === 'all'
        ? scoped
        : scoped.filter(r => normReason(r.effectiveReasoningLevel) === state.reasonFilter);
      const q = state.search.trim().toLowerCase();
      const searched = !q
        ? filteredReason
        : filteredReason.filter(r => [r.modelId, r.modelFamily, r.quant, r.backend, r.kvCacheKey, r.effectiveReasoningLevel]
            .some(f => String(f || '').toLowerCase().includes(q)));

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
          ? [...runs].sort((a, b) => b.compositeHarmonicBps - a.compositeHarmonicBps)[0]
          : runs[0];
        const src = (state.aggregate === 'BestRun' || state.aggregate === 'LatestRun') ? [rep] : runs;

        const compHarm = aggregateVals(src.map(r => r.compositeHarmonicBps), state.aggregate);
        const compArith = aggregateVals(src.map(r => r.compositeArithmeticBps), state.aggregate);
        const wilLo = aggregateVals(src.map(r => r.compositeWilsonLowerBps), state.aggregate);
        const wilHi = aggregateVals(src.map(r => r.compositeWilsonUpperBps), state.aggregate);

        const pScore = pid => {
          const vals = src.map(r => (r.pillarScores && r.pillarScores[pid]) ? r.pillarScores[pid].scoreBps : null).filter(v => v !== null);
          return vals.length ? aggregateVals(vals, state.aggregate) : 0;
        };

        const tiers = {};
        const tierInfo = {};
        for (const t of RULER_TIERS) {
          const tVals = [];
          const skipKinds = [];
          for (const r of src) {
            const rd = r.rulerDiagnostics;
            const found = (rd && rd.tiers || []).find(x => x.tierTokens === t);
            if (!found || (found.executedCount === 0 && found.skippedContextLimitCount === 0)) continue;
            if (found.executedCount > 0) {
              tVals.push(found.meanScoreBps);
            } else {
              const reason = String(rd.contextCeilingReason || r.contextLimitReason || '').toLowerCase();
              const isModelLimit = reason.includes('model')
                || (rd.modelNativeContextSize > 0 && t > rd.modelNativeContextSize && (!rd.serverContextSize || rd.modelNativeContextSize <= rd.serverContextSize));
              skipKinds.push(isModelLimit ? 'skipped_model' : 'skipped_server');
            }
          }
          const score = tVals.length ? aggregateVals(tVals, state.aggregate) : 0;
          tiers[t] = score;
          if (tVals.length > 0) {
            tierInfo[t] = { kind: 'measured', score };
          } else if (skipKinds.length > 0) {
            tierInfo[t] = { kind: skipKinds.includes('skipped_model') ? 'skipped_model' : 'skipped_server', score: 0 };
          } else {
            tierInfo[t] = { kind: 'untested', score: 0 };
          }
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
          hasBidi: src.some(r => Boolean((r.pillarScores && r.pillarScores['bidi_perturb']) || r.bidiPerturbDiagnostics)),
          bidi: pScore('bidi_perturb'),
          tiers,
          tierInfo,
          effCtxK,
          meanThink,
          shareBps,
          meanGen
        });
      }

      entries.sort((a, b) => b.compHarm - a.compHarm || b.compArith - a.compArith || a.meanThink - b.meanThink);
      entries.forEach((e, idx) => { e.rank = idx + 1; });
      return entries;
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
        btn.addEventListener('click', () => {
          state.reasonFilter = btn.dataset.level;
          render();
        });
      });
    }

    function renderLeaderboard(entries) {
      const el = document.getElementById('leaderboard-container');
      if (!entries.length) {
        el.innerHTML = '<div class="empty-state">Keine Runs für die aktuelle Filter-/Scope-Auswahl gefunden.</div>';
        return;
      }
      const rows = entries.map(e => `
        <tr>
          <td class="num"><strong>#${e.rank}</strong></td>
          <td><strong>${esc(e.modelFamily)}</strong></td>
          <td><span class="badge">${esc(e.quant)}</span></td>
          <td>${esc(e.backend)}</td>
          <td><span class="badge">${esc(e.kvCacheKey)}</span></td>
          <td><span class="badge badge-pareto">${esc(e.reasoning)}</span></td>
          <td>${fmtCtx(e.serverCtx)} / ${fmtCtx(e.modelCtx)}</td>
          <td class="num"><strong>${fmtPct(e.compHarm)}</strong></td>
          <td class="num">${fmtPct(e.compArith)}</td>
          <td class="num">${fmtPct(e.wilLo)}–${fmtPct(e.wilHi)}</td>
          <td class="num">${fmtPct(e.code)}</td>
          <td class="num">${fmtPct(e.ruler)}</td>
          <td class="num">${fmtPct(e.bfcl)}</td>
          <td class="num">${fmtPct(e.oneshot)}</td>
          <td class="num">${e.hasBidi ? fmtPct(e.bidi) : '—'}</td>
          <td class="num">${e.effCtxK}k</td>
          <td class="num">${e.meanThink}</td>
          <td class="num">${e.meanGen ? e.meanGen.toFixed(1) : '—'}</td>
          <td class="num">${e.runCount}</td>
        </tr>`).join('');
      el.innerHTML = `
        <table>
          <thead>
            <tr>
              <th class="num">#</th>
              <th>Modell</th>
              <th>Quant</th>
              <th>Backend</th>
              <th>KV</th>
              <th>Reasoning</th>
              <th>Aktiv / Max Ctx</th>
              <th class="num">Harmonic</th>
              <th class="num">Arith.</th>
              <th class="num">Wilson 95%</th>
              <th class="num">Code</th>
              <th class="num">RULER</th>
              <th class="num">BFCL</th>
              <th class="num">OneShot</th>
              <th class="num">BidiFlip</th>
              <th class="num">Eff Ctx</th>
              <th class="num">Think</th>
              <th class="num">tok/s</th>
              <th class="num">Runs</th>
            </tr>
          </thead>
          <tbody>${rows}</tbody>
        </table>`;
    }

    function renderPillarBars(entries) {
      const el = document.getElementById('pillar-bars-container');
      const top = entries.slice(0, 8);
      if (!top.length) { el.innerHTML = '<div class="empty-state">Keine Daten für Säulenvergleich.</div>'; return; }

      const width = 980, rowH = 44, padL = 325, padR = 45, padT = 26, padB = 30;
      const height = padT + top.length * rowH + padB;
      const plotW = width - padL - padR;
      const pillars = [
        { key: 'code', name: 'Code Hybrid', color: '#38bdf8' },
        { key: 'ruler', name: 'RULER 32k–512k', color: '#a78bfa' },
        { key: 'bfcl', name: 'BFCL Tools', color: '#34d399' },
        { key: 'oneshot', name: 'One-Shot Repo', color: '#fbbf24' },
        { key: 'bidi', name: 'Bidi & Perturb', color: '#f43f5e' }
      ];

      let svg = `<svg viewBox="0 0 ${width} ${height}" width="100%" style="max-width:${width}px;height:auto;">`;
      for (let g = 0; g <= 4; g++) {
        const x = padL + (plotW * g / 4);
        svg += `<line x1="${x}" y1="${padT}" x2="${x}" y2="${height - padB}" stroke="var(--grid-line)" />`;
        svg += `<text x="${x}" y="${height - 10}" fill="var(--text-muted)" font-size="11" text-anchor="middle">${g * 25}%</text>`;
      }

      top.forEach((e, idx) => {
        const y0 = padT + idx * rowH;
        const label = `${e.modelFamily} (${e.quant}) · ${e.backend} [${e.reasoning}]`;
        svg += `<text x="${padL - 8}" y="${y0 + 25}" fill="var(--text)" font-size="11" text-anchor="end">${esc(label.length > 50 ? label.slice(0, 49) + '…' : label)}</text>`;
        pillars.forEach((p, pi) => {
          const val = p.key === 'bidi' && !e.hasBidi ? 0 : (e[p.key] || 0);
          const bw = p.key === 'bidi' && !e.hasBidi ? 0 : Math.max(2, (val / 10000) * plotW);
          const by = y0 + 5 + pi * 7;
          const titleVal = p.key === 'bidi' && !e.hasBidi ? 'nicht gemessen' : fmtPct(val);
          svg += `<rect x="${padL}" y="${by}" width="${bw.toFixed(1)}" height="5.5" rx="2" fill="${p.color}"><title>${esc(label)} · ${p.name}: ${titleVal}</title></rect>`;
        });
      });
      svg += '</svg>';

      const legend = pillars.map(p => `<span class="legend-item"><span class="legend-dot" style="background:${p.color}"></span>${p.name}</span>`).join('');
      el.innerHTML = svg + `<div class="legend">${legend}</div>`;
    }

    function renderRulerChart(entries) {
      const el = document.getElementById('ruler-chart-container');
      const withRuler = entries.filter(e => e.rep && e.rep.rulerDiagnostics).slice(0, 8);
      if (!withRuler.length) {
        el.innerHTML = '<div class="empty-state">Keine RULER 32k–512k Daten in den gefilterten Runs vorhanden.</div>';
        return;
      }

      const width = 980, height = 320, padL = 56, padR = 30, padT = 24, padB = 42;
      const plotW = width - padL - padR, plotH = height - padT - padB;
      const logMin = Math.log2(32768), logMax = Math.log2(524288);
      const xFor = t => padL + ((Math.log2(t) - logMin) / (logMax - logMin)) * plotW;
      const yFor = bps => padT + (1 - Math.max(0, Math.min(10000, bps)) / 10000) * plotH;

      let svg = `<svg viewBox="0 0 ${width} ${height}" width="100%" style="max-width:${width}px;height:auto;">`;
      [0, 2000, 4000, 6000, 8000, 10000].forEach(v => {
        const y = yFor(v);
        const is80 = v === 8000;
        svg += `<line x1="${padL}" y1="${y}" x2="${width - padR}" y2="${y}" stroke="${is80 ? 'var(--amber)' : 'var(--grid-line)'}" ${is80 ? 'stroke-dasharray="5,4" stroke-width="1.5"' : ''} />`;
        svg += `<text x="${padL - 8}" y="${y + 4}" fill="${is80 ? 'var(--amber)' : 'var(--text-muted)'}" font-size="11" text-anchor="end">${v / 100}%</text>`;
      });

      RULER_TIERS.forEach(t => {
        const x = xFor(t);
        svg += `<line x1="${x}" y1="${padT}" x2="${x}" y2="${height - padB}" stroke="var(--grid-line)" />`;
        svg += `<text x="${x}" y="${height - 16}" fill="var(--text-muted)" font-size="11" text-anchor="middle">${RULER_LABELS[t]}</text>`;
      });

      const legendItems = [];
      withRuler.forEach((e, idx) => {
        const color = PALETTE[idx % PALETTE.length];
        const infoFor = t => (e.tierInfo && e.tierInfo[t]) ? e.tierInfo[t] : { kind: 'measured', score: e.tiers[t] || 0 };
        const measuredTiers = RULER_TIERS.filter(t => infoFor(t).kind === 'measured');
        if (measuredTiers.length >= 2) {
          const pts = measuredTiers.map(t => `${xFor(t).toFixed(1)},${yFor(infoFor(t).score).toFixed(1)}`).join(' ');
          svg += `<polyline fill="none" stroke="${color}" stroke-width="2.4" points="${pts}" />`;
        }
        RULER_TIERS.forEach(t => {
          const info = infoFor(t);
          const cx = xFor(t);
          if (info.kind === 'measured') {
            const cy = yFor(info.score);
            svg += `<circle cx="${cx.toFixed(1)}" cy="${cy.toFixed(1)}" r="4.2" fill="${color}"><title>${esc(e.displayName)} · ${esc(e.backend)} [${esc(e.kvCacheKey)} / ${esc(e.reasoning)}] @ ${RULER_LABELS[t]}: ${fmtPct(info.score)}</title></circle>`;
          } else if (info.kind === 'skipped_model') {
            const cy = yFor(450);
            const pts = `${cx.toFixed(1)},${(cy - 5.5).toFixed(1)} ${(cx + 5.5).toFixed(1)},${cy.toFixed(1)} ${cx.toFixed(1)},${(cy + 5.5).toFixed(1)} ${(cx - 5.5).toFixed(1)},${cy.toFixed(1)}`;
            svg += `<polygon points="${pts}" fill="none" stroke="${color}" stroke-width="2"><title>${esc(e.displayName)} · ${esc(e.backend)} [${esc(e.reasoning)}] @ ${RULER_LABELS[t]}: Übersprungen (Modell-Limit n_ctx_train)</title></polygon>`;
          } else if (info.kind === 'skipped_server') {
            const cy = yFor(450);
            const pts = `${cx.toFixed(1)},${(cy - 5.5).toFixed(1)} ${(cx + 5.5).toFixed(1)},${(cy + 4.5).toFixed(1)} ${(cx - 5.5).toFixed(1)},${(cy + 4.5).toFixed(1)}`;
            svg += `<polygon points="${pts}" fill="none" stroke="${color}" stroke-width="2"><title>${esc(e.displayName)} · ${esc(e.backend)} [${esc(e.reasoning)}] @ ${RULER_LABELS[t]}: Übersprungen (Server/VRAM-Deckel)</title></polygon>`;
          }
        });

        const ceiling = e.rep.rulerDiagnostics.effectiveMaxContextSize;
        if (ceiling && ceiling >= 32768 && ceiling <= 524288) {
          const cx = xFor(ceiling);
          svg += `<line x1="${cx.toFixed(1)}" y1="${padT}" x2="${cx.toFixed(1)}" y2="${height - padB}" stroke="${color}" stroke-dasharray="3,3" opacity="0.7" />`;
        }
        legendItems.push(`<span class="legend-item"><span class="legend-dot" style="background:${color}"></span>${esc(e.displayName)} · ${esc(e.backend)} (${esc(e.kvCacheKey)} · ${esc(e.reasoning)} · Eff ${e.effCtxK}k)</span>`);
      });

      svg += '</svg>';
      const shapeKey = '<span class="legend-item" style="margin-left:8px;opacity:0.85">● Gemessen &nbsp; ◇ Modell-Limit &nbsp; △ Server/VRAM-Cap</span>';
      el.innerHTML = svg + `<div class="legend">${legendItems.join('')}${shapeKey}</div>`;
    }

    function renderReasoningSection() {
      const el = document.getElementById('reasoning-section-container');
      const cohorts = (DATA.cohortsByScope && DATA.cohortsByScope[state.scope]) || [];
      if (!cohorts.length) {
        el.innerHTML = '<div class="empty-state">Noch keine Multi-Reasoning-Sweep-Kohorten (>= 2 Reasoning-Levels für dasselbe Modell + Backend + KV-Cache) in diesem Scope vorhanden.</div>';
        return;
      }

      el.innerHTML = cohorts.map((c, cIdx) => {
        const pts = c.points || [];
        const maxTok = Math.max(100, ...pts.map(p => p.meanThinkingTokensPerItem || 0));
        const width = 460, height = 240, padL = 48, padR = 46, padT = 22, padB = 34;
        const plotW = width - padL - padR, plotH = height - padT - padB;
        const xScale = i => padL + (pts.length > 1 ? (i / (pts.length - 1)) * plotW : plotW / 2);
        const yScale = bps => padT + (1 - Math.max(0, Math.min(10000, bps)) / 10000) * plotH;
        const xTok = tok => padL + (tok / maxTok) * plotW;

        let curveSvg = `<svg viewBox="0 0 ${width} ${height}" width="100%" style="max-width:${width}px;height:auto;">`;
        [0, 2500, 5000, 7500, 10000].forEach(v => {
          const y = yScale(v);
          curveSvg += `<line x1="${padL}" y1="${y}" x2="${width - padR}" y2="${y}" stroke="var(--grid-line)" />`;
          curveSvg += `<text x="${padL - 6}" y="${y + 4}" fill="var(--text-muted)" font-size="10.5" text-anchor="end">${v / 100}%</text>`;
        });
        const linePts = pts.map((p, i) => `${xScale(i).toFixed(1)},${yScale(p.compositeHarmonicBps).toFixed(1)}`).join(' ');
        curveSvg += `<polyline fill="none" stroke="var(--accent)" stroke-width="2.5" points="${linePts}" />`;
        pts.forEach((p, i) => {
          const cx = xScale(i), cy = yScale(p.compositeHarmonicBps);
          const fill = p.isRecommendedSweetSpot ? 'var(--green)' : (p.isParetoOptimal ? 'var(--accent)' : 'var(--text-muted)');
          curveSvg += `<circle cx="${cx.toFixed(1)}" cy="${cy.toFixed(1)}" r="${p.isRecommendedSweetSpot ? 6 : 4.5}" fill="${fill}"><title>${esc(p.displayLabel)}: ${fmtPct(p.compositeHarmonicBps)} (${p.meanThinkingTokensPerItem} tok)</title></circle>`;
          curveSvg += `<text x="${cx.toFixed(1)}" y="${height - 12}" fill="var(--text-muted)" font-size="10.5" text-anchor="middle">${esc(p.reasoningLevel)}</text>`;
        });
        curveSvg += '</svg>';

        let paretoSvg = `<svg viewBox="0 0 ${width} ${height}" width="100%" style="max-width:${width}px;height:auto;">`;
        [0, 2500, 5000, 7500, 10000].forEach(v => {
          const y = yScale(v);
          paretoSvg += `<line x1="${padL}" y1="${y}" x2="${width - padR}" y2="${y}" stroke="var(--grid-line)" />`;
          paretoSvg += `<text x="${padL - 6}" y="${y + 4}" fill="var(--text-muted)" font-size="10.5" text-anchor="end">${v / 100}%</text>`;
        });
        const paretoPts = pts.filter(p => p.isParetoOptimal).sort((a, b) => a.meanThinkingTokensPerItem - b.meanThinkingTokensPerItem);
        if (paretoPts.length >= 2) {
          const pLine = paretoPts.map(p => `${xTok(p.meanThinkingTokensPerItem).toFixed(1)},${yScale(p.compositeHarmonicBps).toFixed(1)}`).join(' ');
          paretoSvg += `<polyline fill="none" stroke="var(--green)" stroke-width="2" stroke-dasharray="4,3" points="${pLine}" />`;
        }
        pts.forEach(p => {
          const cx = xTok(p.meanThinkingTokensPerItem), cy = yScale(p.compositeHarmonicBps);
          const fill = p.isRecommendedSweetSpot ? 'var(--green)' : (p.isParetoOptimal ? 'var(--accent)' : 'var(--amber)');
          const nearRight = cx > width - 85;
          const lblX = nearRight ? cx - 7 : cx + 7;
          const anchor = nearRight ? 'end' : 'start';
          const lblY = cy < padT + 14 ? cy + 13 : cy - 7;
          paretoSvg += `<circle cx="${cx.toFixed(1)}" cy="${cy.toFixed(1)}" r="${p.isRecommendedSweetSpot ? 6.5 : 4.5}" fill="${fill}"><title>${esc(p.reasoningLevel)}: ${p.meanThinkingTokensPerItem} think tok -> ${fmtPct(p.compositeHarmonicBps)}</title></circle>`;
          paretoSvg += `<text x="${lblX.toFixed(1)}" y="${lblY.toFixed(1)}" fill="var(--text)" font-size="10" text-anchor="${anchor}">${esc(p.reasoningLevel)}${p.isRecommendedSweetSpot ? ' ★' : ''}</text>`;
        });
        paretoSvg += `<text x="${padL + plotW / 2}" y="${height - 10}" fill="var(--text-muted)" font-size="10.5" text-anchor="middle">Mean Thinking Tokens / Item (max ${maxTok})</text>`;
        paretoSvg += '</svg>';

        const rows = pts.map(p => {
          const badges = [];
          if (p.isRecommendedSweetSpot) badges.push('<span class="badge badge-sweet">★ Sweet-Spot</span>');
          else if (p.isParetoOptimal) badges.push('<span class="badge badge-pareto">Pareto</span>');
          const sig = p.reasoningLevel !== c.baselineLevel && p.holmAdjustedPValueVsBaselineBps <= 500
            ? `<span class="badge badge-sig">p=${(p.holmAdjustedPValueVsBaselineBps / 10000).toFixed(4)}</span>`
            : `p=${(p.holmAdjustedPValueVsBaselineBps / 10000).toFixed(4)}`;
          return `
            <tr>
              <td><strong>${esc(p.displayLabel)}</strong></td>
              <td>${badges.join(' ') || '—'}</td>
              <td class="num"><strong>${fmtPct(p.compositeHarmonicBps)}</strong></td>
              <td class="num">${(p.deltaVsBaselineHarmonicBps / 100).toFixed(2)} pp</td>
              <td class="num">${p.meanThinkingTokensPerItem}</td>
              <td class="num">${fmtPct(p.thinkingTokenShareBps)}</td>
              <td class="num">${p.compositeHarmonicBpsPer1kThinkingTokens}</td>
              <td class="num">${sig}</td>
              <td class="num">${p.thinkingLoopCount} / ${p.truncatedInThinkingCount}</td>
            </tr>`;
        }).join('');

        return `
          <div style="margin-bottom: 20px;">
            <h3 style="margin: 0 0 10px; font-size: 0.96rem;">Kohorte ${cIdx + 1}: ${esc(c.displayName)} · Sweet-Spot: <span class="badge badge-sweet">★ ${esc(c.sweetSpotLevel)}</span></h3>
            <div class="chart-grid-2" style="margin-bottom: 12px;">
              <div class="chart-box"><div class="chart-title">Scaling Curve (off → xhigh)</div>${curveSvg}</div>
              <div class="chart-box"><div class="chart-title">Thinking-Token Pareto Frontier</div>${paretoSvg}</div>
            </div>
            <div class="table-wrap">
              <table>
                <thead>
                  <tr>
                    <th>Level</th>
                    <th>Status</th>
                    <th class="num">Harmonic</th>
                    <th class="num">Δ vs Baseline</th>
                    <th class="num">Think Tok/Item</th>
                    <th class="num">Think Share</th>
                    <th class="num">bps / 1k Think</th>
                    <th class="num">Holm p vs Base</th>
                    <th class="num">Loops / Trunc</th>
                  </tr>
                </thead>
                <tbody>${rows}</tbody>
              </table>
            </div>
          </div>`;
      }).join('');
    }

    function renderBidiSection(entries) {
      const el = document.getElementById('bidi-section-container');
      const withBidi = entries.filter(e => e.rep && e.rep.bidiPerturbDiagnostics);
      if (!withBidi.length) {
        el.innerHTML = '<div class="empty-state">Noch keine Bidirectional &amp; Perturbation Diagnosen vorhanden.</div>';
        return;
      }
      const rows = withBidi.map(e => {
        const b = e.rep.bidiPerturbDiagnostics;
        return `
          <tr>
            <td><strong>${esc(e.displayName)}</strong> · ${esc(e.backend)} <span class="badge">${esc(e.reasoning)}</span></td>
            <td class="num"><strong>${fmtPct(b.pillarScoreBps)}</strong></td>
            <td class="num">${b.fullPassCount}/${b.totalQuartets}</td>
            <td class="num">${fmtPct(b.canonicalForwardBps)}</td>
            <td class="num">${fmtPct(b.condBidirectionalBps)}</td>
            <td class="num">${fmtPct(b.condFlipSensitivityBps)}</td>
            <td class="num">${fmtPct(b.condInvarianceBps)}</td>
            <td class="num">${fmtPct(b.condFalseFlipRateBps)}</td>
            <td class="num">${fmtPct(b.groundedBidirectionalBps)}</td>
          </tr>`;
      }).join('');
      el.innerHTML = `
        <table>
          <thead>
            <tr>
              <th>Konfiguration</th>
              <th class="num">BidiFlip</th>
              <th class="num">Full Pass</th>
              <th class="num">Canon. Fwd</th>
              <th class="num">Cond. Bidi</th>
              <th class="num">Cond. True Flip</th>
              <th class="num">Cond. Invariance</th>
              <th class="num">Cond. False-Flip</th>
              <th class="num">Grounded Bidi</th>
            </tr>
          </thead>
          <tbody>${rows}</tbody>
        </table>`;
    }

    function renderPairedSection() {
      const el = document.getElementById('paired-section-container');
      const pairs = DATA.pairedComparisons || [];
      if (!pairs.length) {
        el.innerHTML = '<div class="empty-state">Mindestens 2 vergleichbare Runs erforderlich für paarweise Lean-4-Statistik.</div>';
        return;
      }

      const options = pairs.map((p, i) => `<option value="${i}">${esc(p.labelA)}  vs  ${esc(p.labelB)}</option>`).join('');
      el.innerHTML = `
        <div class="pair-selectors">
          <div class="control-field">
            <label for="pair-select">Paar-Auswahl</label>
            <select id="pair-select">${options}</select>
          </div>
        </div>
        <div id="pair-detail"></div>`;

      const sel = document.getElementById('pair-select');
      const detail = document.getElementById('pair-detail');
      function drawPair() {
        const p = pairs[Number(sel.value) || 0];
        const pRows = (p.pillarComparisons || []).map(pc => `
          <tr>
            <td><strong>${esc(pc.displayName)}</strong></td>
            <td class="num">${pc.sharedItems} (${pc.excludedSkippedItems} skip)</td>
            <td class="num">${fmtPct(pc.meanScoreABps)}</td>
            <td class="num">${fmtPct(pc.meanScoreBBps)}</td>
            <td class="num">${(pc.meanDiffBps / 100).toFixed(2)} pp</td>
            <td class="num">${pc.winsA} / ${pc.winsB} / ${pc.ties}</td>
            <td class="num">${(pc.cliffsDeltaBps / 10000).toFixed(3)} (${esc(pc.cliffsMagnitude)})</td>
            <td class="num">${(pc.exactSignPValueBps / 10000).toFixed(4)}</td>
            <td class="num"><strong>${(pc.holmAdjustedPValueBps / 10000).toFixed(4)}</strong></td>
          </tr>`).join('');
        detail.innerHTML = `
          <div class="verdict-box">
            <strong>Lean-4 Verdict:</strong> ${esc(p.statisticalVerdict)}<br/>
            <span style="color:var(--text-muted)">Shared Executed: ${p.sharedExecutedItems} · Excluded Ctx-Skipped: ${p.excludedContextSkippedItems} · Wins A/B/Tie: ${p.winsA}/${p.winsB}/${p.ties} · Think Tok A vs B: ${p.meanThinkingTokensA} vs ${p.meanThinkingTokensB} (${p.meanThinkingTokensDiff >= 0 ? '+' : ''}${p.meanThinkingTokensDiff})</span>
          </div>
          <div class="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>Pillar</th>
                  <th class="num">Shared (Skip)</th>
                  <th class="num">Mean A</th>
                  <th class="num">Mean B</th>
                  <th class="num">Diff (A−B)</th>
                  <th class="num">W / L / T</th>
                  <th class="num">Cliff's δ</th>
                  <th class="num">Sign p</th>
                  <th class="num">Holm p</th>
                </tr>
              </thead>
              <tbody>${pRows}</tbody>
            </table>
          </div>`;
      }
      sel.addEventListener('change', drawPair);
      drawPair();
    }

    function render() {
      document.getElementById('record-count-badge').textContent = `${(DATA.records || []).length} Archived Runs`;
      renderReasonPills();
      const entries = buildEntries();
      renderLeaderboard(entries);
      renderPillarBars(entries);
      renderRulerChart(entries);
      renderReasoningSection();
      renderBidiSection(entries);
      renderPairedSection();
    }

    elGroup.addEventListener('change', () => { state.groupBy = elGroup.value; render(); });
    elScope.addEventListener('change', () => { state.scope = elScope.value; state.reasonFilter = 'all'; render(); });
    elAgg.addEventListener('change', () => { state.aggregate = elAgg.value; render(); });
    elSearch.addEventListener('input', () => { state.search = elSearch.value; render(); });
    elThemeBtn.addEventListener('click', () => {
      const root = document.documentElement;
      const next = root.getAttribute('data-theme') === 'light' ? 'dark' : 'light';
      root.setAttribute('data-theme', next);
      elThemeBtn.textContent = next === 'light' ? 'Theme: Hell (Light)' : 'Theme: Dunkel (Dark)';
    });

    render();
  })();
  </script>
</body>
</html>
""";
    }

    private static ComparisonReportBundle BuildReportBundle(
        IReadOnlyList<ArchivedRunRecord> records,
        ComparisonGroupBy requestedDefaultGroupBy,
        ComparisonGroupBy resolvedDefaultGroupBy,
        ComparisonScope defaultScope)
    {
        var compactRecords = records
            .Select(r => new ArchivedRunRecord
            {
                SchemaVersion = r.SchemaVersion,
                RecordId = r.RecordId,
                RunId = r.RunId,
                ToolVersion = r.ToolVersion,
                SuiteId = r.SuiteId,
                SuiteManifestSha256 = r.SuiteManifestSha256,
                SuiteProfile = r.SuiteProfile,
                IsHistoricalImport = r.IsHistoricalImport,
                IsComplete = r.IsComplete,
                IsOfficialComparable = r.IsOfficialComparable,
                StartedAt = r.StartedAt,
                CompletedAt = r.CompletedAt,
                ModelId = r.ModelId,
                ModelFamily = r.ModelFamily,
                Quant = r.Quant,
                QuantMethod = r.QuantMethod,
                ModelGroupKey = r.ModelGroupKey,
                Engine = r.Engine,
                EngineVersion = r.EngineVersion,
                Backend = r.Backend,
                KvCacheKey = r.KvCacheKey,
                FlashAttention = r.FlashAttention,
                ServerContextSize = r.ServerContextSize,
                ModelNativeContextSize = r.ModelNativeContextSize,
                EffectiveMaxContextSize = r.EffectiveMaxContextSize,
                ContextLimitReason = r.ContextLimitReason,
                RequestedReasoningLevel = r.RequestedReasoningLevel,
                EffectiveReasoningLevel = r.EffectiveReasoningLevel,
                ReasoningSource = r.ReasoningSource,
                ReasoningBudgetTokens = r.ReasoningBudgetTokens,
                Seed = r.Seed,
                CompositeArithmeticBps = r.CompositeArithmeticBps,
                CompositeHarmonicBps = r.CompositeHarmonicBps,
                CompositeWilsonLowerBps = r.CompositeWilsonLowerBps,
                CompositeWilsonUpperBps = r.CompositeWilsonUpperBps,
                PillarScores = r.PillarScores,
                RulerDiagnostics = r.RulerDiagnostics,
                CodeDiagnostics = r.CodeDiagnostics,
                BfclDiagnostics = r.BfclDiagnostics,
                OneShotDiagnostics = r.OneShotDiagnostics,
                BidiPerturbDiagnostics = r.BidiPerturbDiagnostics,
                ReasoningAnalytics = r.ReasoningAnalytics,
                MeanPrefillTokPerSec = r.MeanPrefillTokPerSec,
                MeanGenTokPerSec = r.MeanGenTokPerSec,
                TotalDurationMs = r.TotalDurationMs,
                RunDirectory = r.RunDirectory,
                CampaignId = r.CampaignId,
                CampaignItemLabel = r.CampaignItemLabel,
                Items = []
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
            CohortsByScope = cohortsByScope,
            PairedComparisons = pairedComparisons
        };
    }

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

        // First include within-cohort pairs (each reasoning level vs baseline and sweet spot).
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

        // Then include top distinct runs across leaderboard.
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

    private static string EscapeJsonForScriptTag(string json)
        => json
            .Replace("<", "\\u003C", StringComparison.Ordinal)
            .Replace(">", "\\u003E", StringComparison.Ordinal)
            .Replace("&", "\\u0026", StringComparison.Ordinal)
            .Replace("\u2028", "\\u2028", StringComparison.Ordinal)
            .Replace("\u2029", "\\u2029", StringComparison.Ordinal);

    private sealed record ComparisonReportBundle
    {
        public DateTimeOffset GeneratedAt { get; init; }
        public string ToolVersion { get; init; } = BenchmarkDefaults.ToolVersion;
        public ComparisonGroupBy RequestedDefaultGroupBy { get; init; }
        public ComparisonGroupBy ResolvedDefaultGroupBy { get; init; }
        public ComparisonScope DefaultScope { get; init; }
        public List<ArchivedRunRecord> Records { get; init; } = [];
        public Dictionary<string, IReadOnlyList<ReasoningScalingCohort>> CohortsByScope { get; init; } = new();
        public List<PairedComparisonResult> PairedComparisons { get; init; } = [];
    }
}
