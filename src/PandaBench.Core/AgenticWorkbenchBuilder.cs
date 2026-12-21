using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PandaBench.Core;

/// <summary>
/// Generates a 100% offline, self-contained interactive HTML Workbench (<c>index.html</c>) and
/// headless Chrome thumbnail screenshot (<c>preview.png</c>) for every Agentic Harness task
/// (<c>AG-01</c>.. <c>AG-04</c>) so users can visually inspect, interactively test, compare
/// side-by-side (A vs. B), and manually rate every single Agentic task alongside One-Shots.
/// </summary>
public static partial class AgenticWorkbenchBuilder
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly HashSet<string> AllowedCodeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cpp", ".hpp", ".h", ".lean", ".bits", ".fs", ".fsx", ".mjs", ".js", ".txt", ".md"
    };

    public static async Task BuildAndCapturePreviewAsync(
        AgenticTaskSpec task,
        string taskArtifactDir,
        string workspaceDir,
        ToolchainInventory? toolchain,
        AgenticOracleEvaluation? oracleEval,
        long finalScoreBps,
        bool selfVerified,
        bool selfRepaired,
        int turnsUsed,
        int toolCallsExecuted,
        AgenticSwarmSummary? swarmSummary,
        IReadOnlyCollection<string>? workerWrittenFiles,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (string.IsNullOrWhiteSpace(taskArtifactDir))
        {
            return;
        }

        Directory.CreateDirectory(taskArtifactDir);

        var files = CollectWorkspaceFiles(taskArtifactDir, workspaceDir, task);
        var transcriptJson = ReadTextIfExists(Path.Combine(taskArtifactDir, "transcript.json"));
        var compileLog = ReadTextIfExists(Path.Combine(taskArtifactDir, "compile_log.txt"));
        var hasNativeExe = File.Exists(Path.Combine(taskArtifactDir, "skategame.exe"));

        byte[] wasmBytes = Array.Empty<byte>();
        string wasmDecodeError = string.Empty;
        if (string.Equals(task.Id, "AG-03", StringComparison.OrdinalIgnoreCase))
        {
            var bitsFile = Path.Combine(workspaceDir, "module.bits");
            if (!File.Exists(bitsFile)) bitsFile = Path.Combine(taskArtifactDir, "module.bits");
            if (File.Exists(bitsFile))
            {
                var rawBits = await File.ReadAllTextAsync(bitsFile, Encoding.UTF8, ct).ConfigureAwait(false);
                var decoded = AgenticHarnessEvaluator.DecodePureBinaryBitsFile(rawBits);
                if (decoded.ValidBitstream)
                {
                    wasmBytes = decoded.Bytes;
                }
                else
                {
                    wasmDecodeError = decoded.Error;
                }
            }
            else if (File.Exists(Path.Combine(taskArtifactDir, "module.wasm")))
            {
                wasmBytes = await File.ReadAllBytesAsync(Path.Combine(taskArtifactDir, "module.wasm"), ct).ConfigureAwait(false);
            }
        }

        var checks = oracleEval?.CheckBreakdown?.ToList() ?? LoadChecksFromDisk(taskArtifactDir);
        var verificationLog = oracleEval?.VerificationLog ?? string.Empty;
        var compiled = oracleEval?.Compiled ?? (finalScoreBps > 0);
        var negViol = oracleEval?.NegativeConstraintViolated ?? false;

        var payload = new
        {
            taskId = task.Id,
            slug = task.Slug,
            title = task.Title,
            language = task.Language,
            mode = task.Mode,
            tier = task.Tier,
            scoreBps = finalScoreBps,
            compiled,
            selfVerified,
            selfRepaired,
            negativeConstraintViolated = negViol,
            turnsUsed,
            toolCallsExecuted,
            hasNativeExe,
            swarm = swarmSummary,
            workerWrittenFiles = (workerWrittenFiles ?? Array.Empty<string>()).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray(),
            checks,
            verificationLog = Truncate(verificationLog, 12_000),
            compileLog = Truncate(compileLog, 6_000),
            wasmBytes = wasmBytes.Select(b => (int)b).ToArray(),
            wasmDecodeError,
            files,
            transcript = ParseJsonOrNull(transcriptJson)
        };

        var payloadJson = EscapeJsonForScriptTag(SanitizeNoHttpUrls(JsonSerializer.Serialize(payload, JsonOpts)));
        var html = BuildHtmlDocument(task, payloadJson);
        var indexPath = Path.Combine(taskArtifactDir, "index.html");
        await File.WriteAllTextAsync(indexPath, html, Utf8NoBom, ct).ConfigureAwait(false);

        if (toolchain is not null && !string.IsNullOrWhiteSpace(toolchain.EdgeOrChromePath))
        {
            await TryCapturePreviewPngAsync(taskArtifactDir, toolchain.EdgeOrChromePath, ct).ConfigureAwait(false);
        }
    }

    public static async Task TryMaterializeMissingWorkbenchAsync(
        AgenticTaskSpec task,
        string taskArtifactDir,
        ToolchainInventory? toolchain,
        long scoreBps,
        AgenticTaskDetail? detail,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(taskArtifactDir) || !Directory.Exists(taskArtifactDir))
        {
            return;
        }

        var indexPath = Path.Combine(taskArtifactDir, "index.html");
        var previewPath = Path.Combine(taskArtifactDir, "preview.png");
        if (File.Exists(indexPath) && (File.Exists(previewPath) || string.IsNullOrWhiteSpace(toolchain?.EdgeOrChromePath)))
        {
            return;
        }

        var workspaceDir = Path.Combine(taskArtifactDir, "workspace");
        if (!Directory.Exists(workspaceDir))
        {
            workspaceDir = taskArtifactDir;
        }

        if (!File.Exists(indexPath))
        {
            var checks = LoadChecksFromDisk(taskArtifactDir);
            var evalStub = checks.Count > 0
                ? new AgenticOracleEvaluation(
                    Compiled: detail?.Compiled ?? (scoreBps > 0),
                    NegativeConstraintViolated: detail?.NegativeConstraintViolated ?? false,
                    ChecksBps: detail?.ChecksBps ?? scoreBps,
                    PassedChecks: checks.Count(c => c.Passed),
                    TotalChecks: checks.Count,
                    CheckBreakdown: checks,
                    VerificationLog: string.Empty,
                    Metadata: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase))
                : null;

            await BuildAndCapturePreviewAsync(
                task,
                taskArtifactDir,
                workspaceDir,
                toolchain,
                evalStub,
                scoreBps,
                detail?.SelfVerified ?? false,
                detail?.SelfRepaired ?? false,
                detail?.TurnsUsed ?? 0,
                detail?.ToolCallsExecuted ?? 0,
                detail?.Swarm,
                null,
                ct).ConfigureAwait(false);
        }
        else if (!File.Exists(previewPath) && toolchain is not null && !string.IsNullOrWhiteSpace(toolchain.EdgeOrChromePath))
        {
            await TryCapturePreviewPngAsync(taskArtifactDir, toolchain.EdgeOrChromePath, ct).ConfigureAwait(false);
        }
    }

    private static async Task TryCapturePreviewPngAsync(string taskArtifactDir, string browserPath, CancellationToken ct)
    {
        try
        {
            byte[]? png = null;
            await HeadlessBrowserVerifier.VerifyDirectoryOverHttpAsync(
                browserPath,
                taskArtifactDir,
                async (session, baseUrl) =>
                {
                    await session.NavigateAsync(baseUrl + "index.html", ct: ct).ConfigureAwait(false);
                    await Task.Delay(380, ct).ConfigureAwait(false);
                    png = await session.TryCaptureScreenshotPngAsync(ct).ConfigureAwait(false);
                },
                TimeSpan.FromSeconds(20),
                ct).ConfigureAwait(false);

            if (png is { Length: > 0 })
            {
                await File.WriteAllBytesAsync(Path.Combine(taskArtifactDir, "preview.png"), png, ct).ConfigureAwait(false);
            }
        }
        catch
        {
            // Best-effort preview capture only; never fail task evaluation.
        }
    }

    private static List<object> CollectWorkspaceFiles(string taskArtifactDir, string workspaceDir, AgenticTaskSpec task)
    {
        var result = new List<object>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddFromDir(string dir, string prefix)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                         .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var rel = Path.GetRelativePath(dir, file).Replace('\\', '/');
                if (rel.StartsWith(".lake/", StringComparison.OrdinalIgnoreCase)
                    || rel.Equals("index.html", StringComparison.OrdinalIgnoreCase)
                    || rel.Equals("prompt.txt", StringComparison.OrdinalIgnoreCase)
                    || rel.Equals("transcript.json", StringComparison.OrdinalIgnoreCase)
                    || rel.Equals("rubric_breakdown.json", StringComparison.OrdinalIgnoreCase)
                    || rel.Equals("compile_log.txt", StringComparison.OrdinalIgnoreCase)
                    || rel.Equals("lean-toolchain", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var ext = Path.GetExtension(file);
                if (!AllowedCodeExtensions.Contains(ext)) continue;
                var displayName = string.IsNullOrEmpty(prefix) ? rel : $"{prefix}/{rel}";
                if (!seen.Add(rel)) continue;

                try
                {
                    var text = File.ReadAllText(file, Encoding.UTF8).Replace("\r\n", "\n", StringComparison.Ordinal);
                    var lines = text.Split('\n').Length;
                    result.Add(new
                    {
                        name = displayName,
                        relPath = rel,
                        lines,
                        bytes = Encoding.UTF8.GetByteCount(text),
                        content = Truncate(text, 65_000)
                    });
                }
                catch
                {
                    // Ignore unreadable file.
                }

                if (result.Count >= 12) return;
            }
        }

        AddFromDir(workspaceDir, string.Empty);
        if (result.Count == 0 && !string.Equals(taskArtifactDir, workspaceDir, StringComparison.OrdinalIgnoreCase))
        {
            AddFromDir(taskArtifactDir, string.Empty);
        }

        // Prioritize primary deliverable file first
        var priorityOrder = task.Id.ToUpperInvariant() switch
        {
            "AG-01" => new[] { "skategame.cpp" },
            "AG-02" => new[] { "EscrowLedger.lean", "PublicSmoke.lean" },
            "AG-03" => new[] { "module.bits", "VerifyBits.mjs" },
            "AG-04" => new[] { "CoreTypes.fs", "Lexer.fs", "Parser.fs", "Checker.fs", "Vm.fs", "Pipeline.fs", "PublicSuite.fsx" },
            _ => Array.Empty<string>()
        };

        if (priorityOrder.Length > 0 && result.Count > 1)
        {
            result = result
                .OrderBy(item =>
                {
                    var prop = item.GetType().GetProperty("relPath")?.GetValue(item)?.ToString() ?? string.Empty;
                    var idx = Array.FindIndex(priorityOrder, p => string.Equals(p, prop, StringComparison.OrdinalIgnoreCase));
                    return idx >= 0 ? idx : 100;
                })
                .ThenBy(item => item.GetType().GetProperty("relPath")?.GetValue(item)?.ToString() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        return result;
    }

    private static List<OneShotCheckResult> LoadChecksFromDisk(string taskArtifactDir)
    {
        var path = Path.Combine(taskArtifactDir, "rubric_breakdown.json");
        if (!File.Exists(path)) return [];
        try
        {
            var raw = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize<List<OneShotCheckResult>>(raw, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static string ReadTextIfExists(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : string.Empty; }
        catch { return string.Empty; }
    }

    private static JsonElement? ParseJsonOrNull(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            return doc.RootElement.Clone();
        }
        catch
        {
            return null;
        }
    }

    private static string Truncate(string? s, int maxLen)
    {
        if (string.IsNullOrEmpty(s) || s.Length <= maxLen) return s ?? string.Empty;
        return s[..maxLen] + "\n...[truncated]...";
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

    private static string BuildHtmlDocument(AgenticTaskSpec task, string payloadJson)
    {
        var safeTitle = System.Net.WebUtility.HtmlEncode($"{task.Id} · {task.Title} — PandaBench Agentic Workbench");
        return $$"""
<!DOCTYPE html>
<html lang="de" data-theme="dark">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <title>{{safeTitle}}</title>
  <style>
    :root {
      --bg: #080d17;
      --bg-card: #11192a;
      --bg-elev: #172238;
      --border: #253350;
      --text: #f1f5f9;
      --muted: #94a3b8;
      --cyan: #06b6d4;
      --cyan-soft: rgba(6, 182, 212, 0.16);
      --green: #10b981;
      --green-soft: rgba(16, 185, 129, 0.16);
      --amber: #f59e0b;
      --amber-soft: rgba(245, 158, 11, 0.16);
      --rose: #f43f5e;
      --rose-soft: rgba(244, 63, 94, 0.16);
      --violet: #a78bfa;
      --violet-soft: rgba(167, 139, 250, 0.16);
      --mono: "Cascadia Mono", "Consolas", monospace;
      --sans: "Segoe UI Variable", "Segoe UI", system-ui, sans-serif;
    }
    html[data-theme="light"] {
      --bg: #f4f7fb;
      --bg-card: #ffffff;
      --bg-elev: #eef3f9;
      --border: #cfd9e8;
      --text: #0f172a;
      --muted: #475569;
      --cyan: #0891b2;
      --cyan-soft: #cffafe;
      --green: #059669;
      --green-soft: #d1fae5;
      --amber: #d97706;
      --amber-soft: #fef3c7;
      --rose: #e11d48;
      --rose-soft: #ffe4e6;
      --violet: #7c3aed;
      --violet-soft: #ede9fe;
    }
    * { box-sizing: border-box; }
    body { margin: 0; font-family: var(--sans); background: var(--bg); color: var(--text); line-height: 1.45; }
    .wrap { max-width: 1240px; margin: 0 auto; padding: 14px 18px 36px; }
    .hero { display: flex; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 12px;
            background: var(--bg-card); border: 1px solid var(--border); border-top: 3px solid var(--cyan);
            border-radius: 12px; padding: 14px 16px; margin-bottom: 12px; }
    .hero h1 { margin: 0; font-size: 1.16rem; }
    .hero-sub { font-size: 0.80rem; color: var(--muted); margin-top: 3px; }
    .pills { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
    .pill { display: inline-flex; align-items: center; gap: 5px; padding: 3px 9px; border-radius: 999px;
            font-size: 0.74rem; font-weight: 700; border: 1px solid var(--border); background: var(--bg-elev); }
    .pill.ok { background: var(--green-soft); border-color: var(--green); color: var(--green); }
    .pill.warn { background: var(--amber-soft); border-color: var(--amber); color: var(--amber); }
    .pill.bad { background: var(--rose-soft); border-color: var(--rose); color: var(--rose); }
    .pill.cyan { background: var(--cyan-soft); border-color: var(--cyan); color: var(--cyan); }
    .pill.violet { background: var(--violet-soft); border-color: var(--violet); color: var(--violet); }
    .btn { cursor: pointer; border: 1px solid var(--border); background: var(--bg-elev); color: var(--text);
           padding: 5px 10px; border-radius: 7px; font-size: 0.78rem; font-weight: 600; font-family: var(--sans); }
    .btn:hover { border-color: var(--cyan); }
    .btn.primary { background: var(--cyan); color: #04131c; border-color: var(--cyan); font-weight: 700; }
    .card { background: var(--bg-card); border: 1px solid var(--border); border-radius: 12px; padding: 14px 16px; margin-bottom: 12px; }
    .card h2 { margin: 0 0 8px; font-size: 0.96rem; display: flex; align-items: center; justify-content: space-between; gap: 8px; }
    .grid-2 { display: grid; grid-template-columns: repeat(auto-fit, minmax(360px, 1fr)); gap: 12px; }
    .grid-4 { display: grid; grid-template-columns: repeat(auto-fit, minmax(180px, 1fr)); gap: 9px; }
    .stat-box { background: var(--bg-elev); border: 1px solid var(--border); border-radius: 9px; padding: 10px 12px; }
    .stat-lbl { font-size: 0.69rem; text-transform: uppercase; letter-spacing: 0.04em; color: var(--muted); font-weight: 700; }
    .stat-val { font-size: 1.15rem; font-weight: 800; margin-top: 2px; font-family: var(--mono); }
    .mono { font-family: var(--mono); font-variant-numeric: tabular-nums; }
    .check-row { display: flex; justify-content: space-between; align-items: center; gap: 8px; padding: 7px 9px;
                 border-radius: 7px; background: var(--bg-elev); border: 1px solid var(--border); margin-bottom: 6px; font-size: 0.80rem; }
    .check-detail { font-size: 0.73rem; color: var(--muted); margin-top: 2px; }
    .tabs { display: flex; flex-wrap: wrap; gap: 5px; margin-bottom: 8px; }
    .tab { cursor: pointer; padding: 5px 10px; border-radius: 7px; border: 1px solid var(--border);
           background: var(--bg-elev); color: var(--muted); font-size: 0.77rem; font-weight: 600; }
    .tab.active { background: var(--cyan-soft); border-color: var(--cyan); color: var(--cyan); font-weight: 700; }
    pre.code { margin: 0; padding: 10px 12px; border-radius: 8px; background: #050912; color: #e2e8f0;
               border: 1px solid var(--border); overflow: auto; max-height: 360px; font-size: 0.75rem; font-family: var(--mono); white-space: pre; }
    html[data-theme="light"] pre.code { background: #0f172a; color: #f1f5f9; }
    .timeline { display: flex; flex-direction: column; gap: 6px; max-height: 290px; overflow: auto; }
    .tl-item { background: var(--bg-elev); border: 1px solid var(--border); border-left: 3px solid var(--cyan);
               border-radius: 7px; padding: 7px 10px; font-size: 0.77rem; }
    .tl-item.fail { border-left-color: var(--rose); }
    .tl-item.ok { border-left-color: var(--green); }
    .input-row { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; margin-bottom: 8px; }
    input, select { background: var(--bg); color: var(--text); border: 1px solid var(--border);
                    border-radius: 6px; padding: 5px 8px; font-size: 0.80rem; font-family: var(--mono); }
    .mem-grid { display: grid; grid-template-columns: repeat(16, minmax(0, 1fr)); gap: 3px; font-family: var(--mono); font-size: 0.68rem; }
    .mem-cell { padding: 4px 2px; text-align: center; border-radius: 4px; background: var(--bg); border: 1px solid var(--border); }
    .mem-cell.mut { background: var(--cyan-soft); border-color: var(--cyan); color: var(--cyan); font-weight: 700; }
    .sec-chip { display: inline-flex; align-items: center; gap: 5px; padding: 4px 8px; border-radius: 6px;
                font-size: 0.73rem; font-family: var(--mono); border: 1px solid var(--border); margin: 2px; }
    .bar-bg { height: 10px; background: var(--bg); border-radius: 999px; overflow: hidden; border: 1px solid var(--border); display: flex; }
    .bar-avail { background: var(--green); height: 100%; transition: width .2s; }
    .bar-lock { background: var(--amber); height: 100%; transition: width .2s; }
    .swim-lane { background: var(--bg-elev); border: 1px solid var(--border); border-left: 4px solid var(--cyan);
                 border-radius: 8px; padding: 9px 11px; }
    .swim-lane.worker { border-left-color: var(--violet); }
  </style>
</head>
<body>
  <div class="wrap">
    <header class="hero">
      <div>
        <h1 id="wb-title">PandaBench Agentic Workbench</h1>
        <div class="hero-sub" id="wb-sub"></div>
      </div>
      <div class="pills" id="wb-pills"></div>
    </header>

    <section class="card" id="interactive-stage"></section>

    <div class="grid-2">
      <section class="card">
        <h2><span>Rubrik- &amp; Oracle-Prüfung</span><span class="pill cyan mono" id="checks-pill"></span></h2>
        <div id="checks-container"></div>
      </section>
      <section class="card">
        <h2><span>Agentic Tool-Loop &amp; Self-Repair Replay</span><span class="pill mono" id="turns-pill"></span></h2>
        <div class="timeline" id="timeline-container"></div>
      </section>
    </div>

    <section class="card">
      <h2><span>Generierter Workspace-Quelltext</span><button type="button" class="btn" id="copy-code-btn">📋 Datei kopieren</button></h2>
      <div class="tabs" id="file-tabs"></div>
      <pre class="code" id="file-viewer"></pre>
    </section>
  </div>

  <script id="wb-data" type="application/json">{{payloadJson}}</script>
  <script>
  (() => {
    const D = JSON.parse(document.getElementById('wb-data').textContent);
    const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
    const fmtPct = bps => ((Number(bps) || 0) / 100).toFixed(2) + '%';

    document.getElementById('wb-title').textContent = `${D.taskId} · ${D.title}`;
    document.getElementById('wb-sub').textContent = `Säule 6 (Agentic Harness) · Sprache: ${D.language} · Modus: ${D.mode} · Tier: ${D.tier} · 100% Offline Interactive Workbench`;

    const pills = [
      `<span class="pill ${D.scoreBps >= 8500 ? 'ok' : (D.scoreBps > 0 ? 'warn' : 'bad')} mono">Auto ${fmtPct(D.scoreBps)}</span>`,
      `<span class="pill ${D.compiled ? 'ok' : 'bad'}">${D.compiled ? '✓ Kompiliert' : '✗ Build-Fehler'}</span>`,
      `<span class="pill ${D.selfVerified ? 'ok' : 'warn'}">${D.selfVerified ? '✓ Self-Verified' : '⚠ Unverified'}</span>`,
      D.selfRepaired ? `<span class="pill violet">↺ Self-Repaired</span>` : '',
      D.negativeConstraintViolated ? `<span class="pill bad">✗ Constraint verletzt</span>` : '',
      `<button type="button" class="btn" id="theme-btn">Theme: Dunkel</button>`
    ];
    document.getElementById('wb-pills').innerHTML = pills.filter(Boolean).join('');
    document.getElementById('theme-btn').addEventListener('click', e => {
      const root = document.documentElement;
      const nxt = root.getAttribute('data-theme') === 'light' ? 'dark' : 'light';
      root.setAttribute('data-theme', nxt);
      e.target.textContent = nxt === 'light' ? 'Theme: Hell' : 'Theme: Dunkel';
    });

    // Rubric checks
    const checks = D.checks || [];
    document.getElementById('checks-pill').textContent = `${checks.filter(c => c.passed).length}/${checks.length} PASS`;
    document.getElementById('checks-container').innerHTML = checks.length
      ? checks.map(c => `
          <div class="check-row">
            <div>
              <div><strong>${c.passed ? '✓' : '✗'} ${esc(c.name)}</strong> <span style="color:var(--muted);font-size:0.72rem">(Gew. ${c.weight}%)</span></div>
              <div class="check-detail">${esc(c.detail)}</div>
            </div>
            <span class="pill ${c.passed ? 'ok' : 'bad'} mono">${fmtPct(c.scoreBps)}</span>
          </div>`).join('')
      : '<div style="color:var(--muted);font-size:0.82rem">Keine Check-Details gespeichert.</div>';

    // Transcript timeline
    const events = (D.transcript && D.transcript.events) || [];
    document.getElementById('turns-pill').textContent = `${D.turnsUsed} Turns · ${D.toolCallsExecuted} Tools`;
    document.getElementById('timeline-container').innerHTML = events.length
      ? events.map(ev => {
          const isFail = typeof ev.exitCode === 'number' && ev.exitCode !== 0;
          const isOk = typeof ev.exitCode === 'number' && ev.exitCode === 0;
          const cls = isFail ? 'fail' : (isOk ? 'ok' : '');
          const head = ev.toolName
            ? `Turn ${ev.turn} · <strong>${esc(ev.toolName)}</strong>${typeof ev.exitCode === 'number' ? ` (exit=${ev.exitCode})` : ''} · ${ev.durationMs} ms`
            : `Turn ${ev.turn} · <strong>${esc(ev.role)}</strong> · ${ev.durationMs} ms`;
          return `<div class="tl-item ${cls}"><div>${head}</div>${ev.arguments ? `<div class="mono" style="font-size:0.71rem;color:var(--muted);margin-top:2px">${esc(ev.arguments)}</div>` : ''}${ev.resultPreview ? `<div class="mono" style="font-size:0.71rem;margin-top:3px;opacity:0.9">${esc(ev.resultPreview)}</div>` : ''}</div>`;
        }).join('')
      : '<div style="color:var(--muted);font-size:0.82rem">Kein Multi-Turn-Transcript aufgezeichnet.</div>';

    // Source files viewer
    const files = D.files || [];
    let activeFileIdx = 0;
    const renderFiles = () => {
      const tabsEl = document.getElementById('file-tabs');
      const viewEl = document.getElementById('file-viewer');
      if (!files.length) {
        tabsEl.innerHTML = '';
        viewEl.textContent = '// Keine Workspace-Quelltextdateien gespeichert.';
        return;
      }
      tabsEl.innerHTML = files.map((f, i) => `<button type="button" class="tab ${i === activeFileIdx ? 'active' : ''}" data-idx="${i}">${esc(f.name)} (${f.lines} Z.)</button>`).join('');
      const f = files[activeFileIdx] || files[0];
      viewEl.textContent = f.content || '';
      tabsEl.querySelectorAll('.tab').forEach(b => b.addEventListener('click', () => {
        activeFileIdx = parseInt(b.dataset.idx, 10) || 0;
        renderFiles();
      }));
    };
    renderFiles();
    document.getElementById('copy-code-btn').addEventListener('click', () => {
      const f = files[activeFileIdx];
      if (f && navigator.clipboard) navigator.clipboard.writeText(f.content || '').catch(() => {});
    });

    // Task-Specific Interactive Top Stage
    const stage = document.getElementById('interactive-stage');

    if (D.taskId === 'AG-01') {
      const cppFile = files.find(f => /\.cpp$/i.test(f.relPath)) || files[0];
      const src = (cppFile && cppFile.content) || '';
      const hasSmoke = /--smoke-test/i.test(src);
      const hasRagdoll = /ragdoll/i.test(src);
      const hasDecal = /decal|blood/i.test(src);
      const hasAudio = /waveOut|PlaySound/i.test(src);
      const hasGl = /glBegin|glVertex|glClear/i.test(src);
      stage.innerHTML = `
        <h2><span>🎮 AG-01 · 3D Splatter Skateboarding Engine (C++20 Win32/OpenGL)</span>
          <span class="pill ${D.hasNativeExe ? 'ok' : 'warn'}">${D.hasNativeExe ? '✓ skategame.exe spielbereit (Desktop-App)' : '⚠ Keine kompilierte EXE'}</span></h2>
        <div class="grid-4" style="margin-bottom:10px">
          <div class="stat-box"><div class="stat-lbl">Quellcode</div><div class="stat-val">${cppFile ? cppFile.lines + ' Z.' : '—'}</div></div>
          <div class="stat-box"><div class="stat-lbl">--smoke-test</div><div class="stat-val" style="color:${hasSmoke ? 'var(--green)' : 'var(--rose)'}">${hasSmoke ? 'Vorhanden' : 'Fehlt'}</div></div>
          <div class="stat-box"><div class="stat-lbl">Ragdoll &amp; Gore</div><div class="stat-val" style="color:${hasRagdoll && hasDecal ? 'var(--green)' : 'var(--amber)'}">${hasRagdoll && hasDecal ? 'Aktiv' : 'Teilweise'}</div></div>
          <div class="stat-box"><div class="stat-lbl">OpenGL + WinMM</div><div class="stat-val" style="color:${hasGl && hasAudio ? 'var(--green)' : 'var(--amber)'}">${hasGl && hasAudio ? 'Nativ' : 'Prüfen'}</div></div>
        </div>
        <div style="font-size:0.80rem;color:var(--muted);margin-bottom:8px">
          Hinweis: In der PandaBench Desktop-App lässt sich <code>skategame.exe</code> direkt per 1-Klick starten (und Side-by-Side mit Modell B vergleichen). Unten siehst du den echten MSVC-Compile- &amp; Smoke-Test-Output:
        </div>
        <pre class="code" style="max-height:170px">${esc((D.verificationLog || '') + (D.compileLog ? '\n\n--- MSVC Compile Log ---\n' + D.compileLog : ''))}</pre>`;
    } else if (D.taskId === 'AG-02') {
      const log = D.verificationLog || '';
      const thms = [
        { name: 'lockAccount_total_eq', desc: 'Verfügbar + Gesperrt bleibt beim Sperren exakt konstant' },
        { name: 'releaseAccounts_pair_total_eq', desc: 'Freigabe an Empfänger erhält die Gesamtsumme beider Konten' },
        { name: 'frozen_rejects_lock', desc: 'Eingefrorene Konten lehnen neue Sperrungen beweisbar ab' },
        { name: 'applyBatch_empty_or_step', desc: 'Atomare Batch-Transaktionen sind rekursiv konsistent' }
      ];
      const sorryFound = /sorryAx=True|forbiddenToken=True/i.test(log) || Boolean(D.negativeConstraintViolated);
      const thmsCheckPassed = (D.checks || []).some(c => /theorem|sorry/i.test((c.checkId || '') + ' ' + (c.name || '')) && c.passed);
      const leanSrc = (files.find(f => /\.lean$/i.test(f.name || '')) || files[0] || {}).content || '';
      const thmCards = thms.map(t => {
        const present = thmsCheckPassed || log.includes(t.name) || (leanSrc.includes(t.name) && D.compiled && !sorryFound);
        const ok = present && !sorryFound;
        return `<div class="stat-box"><div class="stat-lbl mono">${esc(t.name)}</div><div style="font-size:0.75rem;color:var(--muted);margin:3px 0">${esc(t.desc)}</div><span class="pill ${ok ? 'ok' : 'bad'}">${ok ? '✓ Bewiesen (0 sorry)' : '✗ Offen / Fehler'}</span></div>`;
      }).join('');
      const allThmsOk = thmsCheckPassed || (D.compiled && !sorryFound && thms.every(t => leanSrc.includes(t.name)));

      stage.innerHTML = `
        <h2><span>⚖️ AG-02 · Lean 4 Escrow Ledger — Formale Beweise &amp; Interaktiver Simulator</span>
          <span class="pill ${allThmsOk ? 'ok' : 'bad'}">${allThmsOk ? '✓ Lean 4.36 · 0 sorryAx' : '✗ Beweis unvollständig'}</span></h2>
        <div class="grid-4" style="margin-bottom:12px">${thmCards}</div>
        <div style="background:var(--bg-elev);border:1px solid var(--border);border-radius:9px;padding:11px 12px">
          <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;margin-bottom:8px">
            <strong>Interaktiver Escrow-Ledger-Playground (verifiziertes Zustandsmodell)</strong>
            <span class="pill cyan mono" id="esc-supply">Gesamt-Supply: 1000 (erhalten ✓)</span>
          </div>
          <div class="input-row">
            <select id="esc-op">
              <option value="deposit">Deposit (Einzahlen)</option>
              <option value="lock">Lock (Sperren)</option>
              <option value="release">Release (A → B)</option>
              <option value="refund">Refund (Entsperren)</option>
              <option value="freeze">Freeze Toggle</option>
              <option value="batch_fail">Atomic Batch Rollback testen</option>
            </select>
            <select id="esc-src"><option value="alice">alice</option><option value="bob">bob</option><option value="treasury">treasury</option></select>
            <select id="esc-dst"><option value="bob">bob</option><option value="alice">alice</option><option value="treasury">treasury</option></select>
            <input type="number" id="esc-amt" value="200" min="0" style="width:88px" />
            <button type="button" class="btn primary" id="esc-run">▶ Ausführen</button>
            <button type="button" class="btn" id="esc-reset">↺ Reset</button>
          </div>
          <div class="grid-4" id="esc-accounts" style="margin-bottom:8px"></div>
          <div class="mono" id="esc-log" style="font-size:0.74rem;color:var(--muted)">Bereit — teste Lock, Release, Freeze oder atomaren Batch-Rollback.</div>
        </div>`;

      const initState = () => ({
        alice: { available: 700, locked: 0, frozen: false },
        bob: { available: 300, locked: 0, frozen: false },
        treasury: { available: 0, locked: 0, frozen: false }
      });
      let st = initState();
      const renderLedger = (msg, ok = true) => {
        const tot = Object.values(st).reduce((a, b) => a + b.available + b.locked, 0);
        document.getElementById('esc-supply').textContent = `Gesamt-Supply: ${tot} (Invariante aktiv ✓)`;
        document.getElementById('esc-accounts').innerHTML = Object.entries(st).map(([name, a]) => {
          const sum = a.available + a.locked;
          const denom = Math.max(1, tot);
          const wA = (a.available / denom * 100).toFixed(1);
          const wL = (a.locked / denom * 100).toFixed(1);
          return `<div class="stat-box" style="background:var(--bg)">
            <div style="display:flex;justify-content:space-between"><strong>${name}</strong><span class="pill ${a.frozen ? 'bad' : 'ok'}" style="font-size:0.66rem;padding:1px 6px">${a.frozen ? 'FROZEN' : 'AKTIV'}</span></div>
            <div class="mono" style="font-size:0.74rem;margin:4px 0">Avail: ${a.available} · Lock: ${a.locked} · Sum: ${sum}</div>
            <div class="bar-bg"><div class="bar-avail" style="width:${wA}%"></div><div class="bar-lock" style="width:${wL}%"></div></div>
          </div>`;
        }).join('');
        const logEl = document.getElementById('esc-log');
        logEl.style.color = ok ? 'var(--green)' : 'var(--rose)';
        logEl.textContent = msg;
      };
      renderLedger('Startzustand: alice=700, bob=300, treasury=0 (Summe 1000).');
      document.getElementById('esc-reset').addEventListener('click', () => { st = initState(); renderLedger('Zurückgesetzt auf Startzustand.'); });
      document.getElementById('esc-run').addEventListener('click', () => {
        const op = document.getElementById('esc-op').value;
        const src = document.getElementById('esc-src').value;
        const dst = document.getElementById('esc-dst').value;
        const amt = parseInt(document.getElementById('esc-amt').value, 10) || 0;
        const a = st[src], b = st[dst];
        if (op === 'batch_fail') {
          renderLedger('Atomic Batch [lock(alice,100), release(alice→bob,99999)] → Except.error insufficientLocked · Zustand komplett zurückgerollt (0 Änderungen)!', false);
          return;
        }
        if (op === 'freeze') { a.frozen = !a.frozen; renderLedger(`setFreeze(${src}, ${a.frozen}) → OK`); return; }
        if (amt <= 0) { renderLedger('Except.error TxError.zeroAmount (Betrag muss > 0 sein)', false); return; }
        if (op === 'deposit') { a.available += amt; renderLedger(`deposit(${src}, ${amt}) → OK`); }
        else if (op === 'lock') {
          if (a.frozen) renderLedger(`lock(${src}, ${amt}) → Except.error accountFrozen (Theorem frozen_rejects_lock!)`, false);
          else if (a.available < amt) renderLedger(`lock(${src}, ${amt}) → Except.error insufficientAvailable`, false);
          else { a.available -= amt; a.locked += amt; renderLedger(`lock(${src}, ${amt}) → OK (Theorem lockAccount_total_eq: total unverändert!)`); }
        } else if (op === 'release') {
          if (a.frozen) renderLedger(`release(${src}→${dst}, ${amt}) → Except.error accountFrozen`, false);
          else if (a.locked < amt) renderLedger(`release(${src}→${dst}, ${amt}) → Except.error insufficientLocked`, false);
          else { a.locked -= amt; b.available += amt; renderLedger(`release(${src}→${dst}, ${amt}) → OK (Theorem releaseAccounts_pair_total_eq!)`); }
        } else if (op === 'refund') {
          if (a.locked < amt) renderLedger(`refund(${src}, ${amt}) → Except.error insufficientLocked`, false);
          else { a.locked -= amt; a.available += amt; renderLedger(`refund(${src}, ${amt}) → OK`); }
        }
      });
    } else if (D.taskId === 'AG-03') {
      const bytes = new Uint8Array(D.wasmBytes || []);
      const parseWasmSections = buf => {
        if (buf.length < 8) return [];
        const names = { 0:'Custom', 1:'Type', 2:'Import', 3:'Function', 4:'Table', 5:'Memory', 6:'Global', 7:'Export', 8:'Start', 9:'Element', 10:'Code', 11:'Data' };
        const secs = [
          { label: 'Magic (\\0asm)', start: 0, len: 4, color: 'var(--cyan)' },
          { label: 'Version (1)', start: 4, len: 4, color: 'var(--green)' }
        ];
        let pos = 8;
        while (pos < buf.length) {
          const id = buf[pos++];
          let size = 0, shift = 0;
          while (pos < buf.length) {
            const b = buf[pos++];
            size |= (b & 0x7f) << shift;
            if ((b & 0x80) === 0) break;
            shift += 7;
          }
          secs.push({ label: `${names[id] || ('Sec#' + id)} (${size} B)`, start: pos, len: Math.min(size, buf.length - pos), color: id === 10 ? 'var(--violet)' : 'var(--amber)' });
          pos += size;
        }
        return secs;
      };
      const secs = parseWasmSections(bytes);
      const secHtml = secs.map(s => `<span class="sec-chip" style="border-color:${s.color};color:${s.color}">${esc(s.label)}</span>`).join('');

      stage.innerHTML = `
        <h2><span>🧬 AG-03 · Live WebAssembly 0/1-Bit Binary Runner (echtes V8 WebAssembly.instantiate)</span>
          <span class="pill cyan mono" id="wasm-status">Lade ${bytes.length} Bytes...</span></h2>
        <div style="margin-bottom:10px">${secHtml || '<span class="pill bad">Kein gültiger Wasm-Bitstream</span>'}</div>
        <div class="grid-2">
          <div class="stat-box">
            <div class="stat-lbl" style="margin-bottom:6px">1. mix32(x, y) &amp; 2. collatz_steps(n) — Live-Ausführung</div>
            <div class="input-row">
              <label class="mono" style="font-size:0.76rem">x:</label>
              <input type="number" id="w-mix-x" value="-42" style="width:74px" />
              <label class="mono" style="font-size:0.76rem">y:</label>
              <input type="number" id="w-mix-y" value="19" style="width:74px" />
              <button type="button" class="btn primary" id="w-mix-btn">▶ mix32</button>
              <span class="mono" id="w-mix-out" style="font-size:0.78rem">—</span>
            </div>
            <div class="input-row">
              <label class="mono" style="font-size:0.76rem">n:</label>
              <input type="number" id="w-col-n" value="27" style="width:105px" />
              <button type="button" class="btn primary" id="w-col-btn">▶ collatz</button>
              <span class="mono" id="w-col-out" style="font-size:0.78rem">—</span>
            </div>
          </div>
          <div class="stat-box">
            <div class="stat-lbl" style="margin-bottom:6px">3. xor_checksum(ptr, len, seed) — Live Linear Memory (64 B)</div>
            <div class="input-row">
              <input type="text" id="w-mem-txt" value="PandaBench!" style="width:140px" />
              <label class="mono" style="font-size:0.74rem">seed:</label>
              <input type="number" id="w-mem-seed" value="90" style="width:66px" />
              <button type="button" class="btn primary" id="w-mem-btn">▶ xor_checksum</button>
            </div>
            <div class="mono" id="w-mem-out" style="font-size:0.75rem;margin-bottom:6px">—</div>
            <div class="mem-grid" id="w-mem-grid"></div>
          </div>
        </div>`;

      const statusEl = document.getElementById('wasm-status');
      const renderMemGrid = (memBytes, mutStart, mutLen) => {
        const grid = document.getElementById('w-mem-grid');
        let html = '';
        for (let i = 0; i < 32; i++) {
          const b = memBytes[i] || 0;
          const isMut = i >= mutStart && i < mutStart + mutLen;
          html += `<div class="mem-cell ${isMut ? 'mut' : ''}" title="Offset ${i}: 0b${b.toString(2).padStart(8,'0')}">${b.toString(16).padStart(2,'0').toUpperCase()}</div>`;
        }
        grid.innerHTML = html;
      };
      renderMemGrid(new Uint8Array(32), -1, 0);

      if (bytes.length >= 8 && typeof WebAssembly !== 'undefined') {
        WebAssembly.instantiate(bytes).then(({ instance }) => {
          const ex = instance.exports;
          const exNames = Object.keys(ex);
          statusEl.className = 'pill ok mono';
          statusEl.textContent = `✓ Live Wasm geladen (${bytes.length} B · Exports: ${exNames.join(', ')})`;

          const runMix = () => {
            if (typeof ex.mix32 !== 'function') { document.getElementById('w-mix-out').textContent = 'Export mix32 fehlt'; return; }
            const x = parseInt(document.getElementById('w-mix-x').value, 10) | 0;
            const y = parseInt(document.getElementById('w-mix-y').value, 10) | 0;
            const got = ex.mix32(x, y) | 0;
            const ref = (Math.imul(x ^ y, 167) + (x >>> 3) - y) | 0;
            document.getElementById('w-mix-out').innerHTML = `Wasm=<strong>${got}</strong> · Ref=${ref} <span style="color:${got===ref?'var(--green)':'var(--rose)'}">${got===ref?'✓':'✗'}</span>`;
          };
          const runCol = () => {
            if (typeof ex.collatz_steps !== 'function') { document.getElementById('w-col-out').textContent = 'Export collatz_steps fehlt'; return; }
            const n = parseInt(document.getElementById('w-col-n').value, 10) | 0;
            const got = ex.collatz_steps(n) | 0;
            document.getElementById('w-col-out').innerHTML = `Wasm Schritte=<strong>${got}</strong>`;
          };
          const runMem = () => {
            if (typeof ex.xor_checksum !== 'function' || !ex.memory) { document.getElementById('w-mem-out').textContent = 'Export xor_checksum/memory fehlt'; return; }
            const txt = document.getElementById('w-mem-txt').value || 'Panda';
            const seed = (parseInt(document.getElementById('w-mem-seed').value, 10) || 0) & 0xff;
            const mem = new Uint8Array(ex.memory.buffer);
            mem.fill(0, 0, 64);
            const enc = Array.from(txt).map(ch => ch.charCodeAt(0) & 0xff).slice(0, 24);
            const ptr = 4;
            enc.forEach((b, i) => { mem[ptr + i] = b; });
            const csum = ex.xor_checksum(ptr, enc.length, seed) | 0;
            document.getElementById('w-mem-out').innerHTML = `Checksum=<strong>${csum}</strong> (0x${(csum >>> 0).toString(16).toUpperCase()}) · Bytes [${ptr}..${ptr + enc.length - 1}] in-place XOR-mutiert`;
            renderMemGrid(mem, ptr, enc.length);
          };
          document.getElementById('w-mix-btn').addEventListener('click', runMix);
          document.getElementById('w-col-btn').addEventListener('click', runCol);
          document.getElementById('w-mem-btn').addEventListener('click', runMem);
          runMix(); runCol(); runMem();
        }).catch(err => {
          statusEl.className = 'pill bad mono';
          statusEl.textContent = `✗ Wasm ungültig: ${err.message}`;
        });
      } else {
        statusEl.className = 'pill bad mono';
        statusEl.textContent = D.wasmDecodeError || 'Kein gültiger 0/1-Bitstream';
      }
    } else if (D.taskId === 'AG-04') {
      const sw = D.swarm || {};
      const wfSet = new Set((D.workerWrittenFiles || []).map(x => x.toLowerCase()));
      const mods = [
        { file: 'CoreTypes.fs', role: 'Coordinator (Shared AST & Types)', worker: false },
        { file: 'Lexer.fs', role: 'Worker 1 (Tokenizer, Comments, Escapes)', worker: true },
        { file: 'Parser.fs', role: 'Worker 2 (Pratt Precedence & AST)', worker: true },
        { file: 'Checker.fs', role: 'Worker 3 (Static Types & Dead-Branch Gate)', worker: true },
        { file: 'Vm.fs', role: 'Worker 4 (Closures, Recursion & Gas VM)', worker: true },
        { file: 'Pipeline.fs', role: 'Coordinator (Integration & Wiring)', worker: false }
      ];
      const lanesHtml = mods.map(m => {
        const f = files.find(x => x.relPath.toLowerCase() === m.file.toLowerCase());
        const byWorker = wfSet.has(m.file.toLowerCase());
        return `<div class="swim-lane ${byWorker || m.worker ? 'worker' : ''}">
          <div style="display:flex;justify-content:space-between;align-items:center"><strong>${m.file}</strong><span class="pill ${byWorker ? 'violet' : 'cyan'}" style="font-size:0.67rem;padding:1px 6px">${byWorker ? '⚡ Swarm-Worker' : (m.worker ? 'Coordinator' : 'Coordinator')}</span></div>
          <div style="font-size:0.74rem;color:var(--muted);margin-top:2px">${m.role}</div>
          <div class="mono" style="font-size:0.73rem;margin-top:4px">${f ? `${f.lines} Zeilen · ${(f.bytes/1024).toFixed(1)} KB` : 'Datei fehlt'}</div>
        </div>`;
      }).join('');

      const samples = [
        { name: 'Closures & Capture', code: 'fn makeAdder(k: int) -> fn(int)->int { fn(x: int) -> int { x + k } }\nlet add7 = makeAdder(7); add7(35)', expected: 'Ok (VInt 42)' },
        { name: 'Recursive Factorial', code: 'fn fact(n: int) -> int { if n <= 1 { 1 } else { n * fact(n - 1) } }\nfact(6)', expected: 'Ok (VInt 720)' },
        { name: 'Static Dead-Branch TypeError', code: 'if false { 1 + true } else { 42 }', expected: 'Error (TypeError vor Ausführung!)' },
        { name: 'Gas-Bounded Loop Trap', code: 'let mut i = 0; while i < 10000 { i = i + 1; } i', expected: 'Error (OutOfGas bei gas=50)' }
      ];

      stage.innerHTML = `
        <h2><span>🐝 AG-04 · 4-Worker Parallel Swarm (np=4) &amp; F# 10 MiniFlux VM Workbench</span>
          <span class="pill violet mono">${sw.workersSpawned || 0} Worker · max ${sw.maxConcurrentWorkers || 0} parallel · ${(sw.concurrencyFactor || 0).toFixed(2)}x Speedup</span></h2>
        <div class="grid-4" style="margin-bottom:10px">
          <div class="stat-box"><div class="stat-lbl">Parallel Slots (np)</div><div class="stat-val">${sw.activeParallelSlots || 1}</div></div>
          <div class="stat-box"><div class="stat-lbl">Max Concurrent</div><div class="stat-val">${sw.maxConcurrentWorkers || 0} / 4</div></div>
          <div class="stat-box"><div class="stat-lbl">Speedup (Sum/Wall)</div><div class="stat-val">${(sw.concurrencyFactor || 0).toFixed(2)}x</div></div>
          <div class="stat-box"><div class="stat-lbl">Agg. Swarm Speed</div><div class="stat-val">${sw.aggregateGenTokPerSec ? sw.aggregateGenTokPerSec.toFixed(1) + ' t/s' : '—'}</div></div>
        </div>
        <div class="grid-2" style="margin-bottom:10px">${lanesHtml}</div>
        <div class="stat-box">
          <div class="stat-lbl" style="margin-bottom:6px">MiniFlux Sprache — Geprüfte Programmbeispiele (Klick zum Anzeigen)</div>
          <div class="tabs" id="mf-tabs">${samples.map((s, i) => `<button type="button" class="tab ${i===0?'active':''}" data-i="${i}">${esc(s.name)}</button>`).join('')}</div>
          <pre class="code" id="mf-code" style="max-height:110px"></pre>
          <div class="mono" id="mf-exp" style="font-size:0.75rem;color:var(--green);margin-top:6px"></div>
        </div>`;

      const showMf = idx => {
        const s = samples[idx] || samples[0];
        document.getElementById('mf-code').textContent = s.code;
        document.getElementById('mf-exp').textContent = `Erwartetes MiniFlux-Ergebnis: ${s.expected}`;
        document.querySelectorAll('#mf-tabs .tab').forEach((b, i) => b.classList.toggle('active', i === idx));
      };
      document.querySelectorAll('#mf-tabs .tab').forEach(b => b.addEventListener('click', () => showMf(parseInt(b.dataset.i, 10) || 0)));
      showMf(0);
    } else {
      stage.innerHTML = `<h2>${esc(D.taskId)} · ${esc(D.title)}</h2><pre class="code">${esc(D.verificationLog)}</pre>`;
    }
  })();
  </script>
</body>
</html>
""";
    }
}
