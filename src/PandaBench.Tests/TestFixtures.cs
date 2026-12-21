using System.Text;
using System.Text.Json;
using PandaBench.Core;

namespace PandaBench.Tests;

internal static class TestAssert
{
    public static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"Assertion failed: {message}");
        }
    }

    public static void False(bool condition, string message)
    {
        if (condition)
        {
            throw new InvalidOperationException($"Assertion failed (expected false): {message}");
        }
    }

    public static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"Assertion failed ({message}): expected '{expected}', got '{actual}'.");
        }
    }

    public static void Contains(string haystack, string needle, string message)
    {
        if (!haystack.Contains(needle, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Assertion failed ({message}): expected text to contain '{needle}'.");
        }
    }

    public static void DoesNotContain(string haystack, string needle, string message)
    {
        if (haystack.Contains(needle, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Assertion failed ({message}): text unexpectedly contained '{needle}'.");
        }
    }
}

internal static class TestFixtures
{
    public const string PyEdit01SearchReplacePatch = """
        <<<<<<< SEARCH
                for seg_s, seg_e, seg_v in self._segments:
                    if seg_e < cursor:
                        new_segments.append([seg_s, seg_e, seg_v])
                        continue

                    if seg_s >= end:
                        if not inserted and cursor < end:
                            new_segments.append([cursor, end, delta])
                            cursor = end
                            inserted = True
                        new_segments.append([seg_s, seg_e, seg_v])
                        continue

                    # Prefix before cursor
                    if seg_s < cursor:
                        new_segments.append([seg_s, cursor, seg_v])

                    # Gap between cursor and seg_s
                    if cursor < seg_s:
                        gap_end = min(end, seg_s)
                        new_segments.append([cursor, gap_end, delta])
                        cursor = gap_end

                    # Overlap with current segment
                    ov_s = max(cursor, seg_s)
                    ov_e = min(end, seg_e)
                    if ov_s < ov_e:
                        new_val = seg_v + delta
                        new_segments.append([ov_s, ov_e, new_val])
                        cursor = ov_e

                if cursor < end:
                    new_segments.append([cursor, end, delta])

                merged: list[list[int]] = []
                for s, e, v in new_segments:
                    if merged and merged[-1][1] == s and merged[-1][2] == v:
                        merged[-1][1] = e
                    else:
                        merged.append([s, e, v])
                self._segments = merged
        =======
                for seg_s, seg_e, seg_v in self._segments:
                    if seg_e <= cursor:
                        new_segments.append([seg_s, seg_e, seg_v])
                        continue

                    if seg_s >= end:
                        if cursor < end:
                            new_segments.append([cursor, end, delta])
                            cursor = end
                        new_segments.append([seg_s, seg_e, seg_v])
                        continue

                    if seg_s < cursor:
                        new_segments.append([seg_s, cursor, seg_v])
                    elif cursor < seg_s:
                        new_segments.append([cursor, seg_s, delta])
                        cursor = seg_s

                    ov_s = cursor
                    ov_e = min(end, seg_e)
                    if ov_s < ov_e:
                        new_val = seg_v + delta
                        if new_val != 0:
                            new_segments.append([ov_s, ov_e, new_val])
                        cursor = ov_e

                    if ov_e < seg_e:
                        new_segments.append([ov_e, seg_e, seg_v])

                if cursor < end:
                    new_segments.append([cursor, end, delta])

                merged: list[list[int]] = []
                for s, e, v in new_segments:
                    if v == 0 or s >= e:
                        continue
                    if merged and merged[-1][1] == s and merged[-1][2] == v:
                        merged[-1][1] = e
                    else:
                        merged.append([s, e, v])
                self._segments = merged
        >>>>>>> REPLACE

        <<<<<<< SEARCH
                    if s <= t <= e:
                        return v
        =======
                    if s <= t < e:
                        return v
        >>>>>>> REPLACE

        <<<<<<< SEARCH
                mn = None
                mx = None
                for s, e, v in self._segments:
                    if e <= start or s >= end:
                        continue
                    mn = v if mn is None else min(mn, v)
                    mx = v if mx is None else max(mx, v)

                if mn is None:
                    return (0, 0)
                return (mn, mx)
        =======
                mn = None
                mx = None
                covered_cursor = start
                has_gap = False

                for s, e, v in self._segments:
                    if e <= start:
                        continue
                    if s >= end:
                        break
                    if s > covered_cursor:
                        has_gap = True
                    covered_cursor = max(covered_cursor, min(e, end))
                    mn = v if mn is None else min(mn, v)
                    mx = v if mx is None else max(mx, v)

                if covered_cursor < end:
                    has_gap = True

                if mn is None:
                    return (0, 0)
                if has_gap:
                    mn = min(mn, 0)
                    mx = max(mx, 0)
                return (mn, mx)
        >>>>>>> REPLACE

        <<<<<<< SEARCH
            def total_mass(self) -> int:
                return sum((e - s) * abs(v) for s, e, v in self._segments)
        =======
            def total_mass(self) -> int:
                return sum((e - s) * v for s, e, v in self._segments)
        >>>>>>> REPLACE
        """;

    public static string BuildValidOs01Html() => """
        <!DOCTYPE html>
        <html lang="de">
        <head>
          <meta charset="utf-8" />
          <title>Interdimensionale Katzen-Adoptionsagentur</title>
          <style>
            :root { --bg: #12081c; --card: #1f1030; --gold: #f5c451; --text: #f9f5ff; }
            body { margin: 0; font-family: system-ui, sans-serif; background: var(--bg); color: var(--text); overflow-x: hidden; }
            .grid { display: grid; grid-template-columns: repeat(3, 1fr); gap: 16px; padding: 24px; }
            .card { background: var(--card); border: 1px solid var(--gold); border-radius: 12px; padding: 16px; }
            .pulse { animation: pulseGlow 2s infinite; }
            @keyframes pulseGlow { 0% { opacity: 0.85; } 50% { opacity: 1; } 100% { opacity: 0.85; } }
            .modal { display: none; position: fixed; inset: 20%; background: #26143b; padding: 24px; border: 2px solid var(--gold); }
            .modal.open { display: block; }
          </style>
        </head>
        <body>
          <header>
            <h1 class="pulse">Interdimensionale Katzen-Adoptionsagentur</h1>
            <p>Vermittlung kosmischer Samtpfoten gegen Interdimensionale Leckerlis.</p>
          </header>
          <main class="grid">
            <article class="card">
              <svg width="32" height="32" viewBox="0 0 32 32"><polygon points="6,12 10,4 14,12" fill="#f5c451"/><polygon points="18,12 22,4 26,12" fill="#f5c451"/><circle cx="16" cy="18" r="10" fill="#f5c451"/></svg>
              <h2>Schrödinger-Minka</h2>
              <p>Preis: 42 Interdimensionale Leckerlis</p>
              <button type="button" onclick="startAdopt('Schrödinger-Minka')">Adoptieren</button>
            </article>
            <article class="card">
              <svg width="32" height="32" viewBox="0 0 32 32"><polygon points="6,12 10,4 14,12" fill="#c084fc"/><rect x="6" y="10" width="20" height="18" fill="#c084fc"/><circle cx="16" cy="19" r="3" fill="#1f1030"/></svg>
              <h2>Nebula-Schnurr</h2>
              <p>Preis: 64 Interdimensionale Leckerlis</p>
              <button type="button" onclick="startAdopt('Nebula-Schnurr')">Adoptieren</button>
            </article>
            <article class="card">
              <svg width="32" height="32" viewBox="0 0 32 32"><polygon points="16,4 28,28 4,28" fill="#fb7185"/><circle cx="16" cy="18" r="4" fill="#1f1030"/></svg>
              <h2>Quasar-Pfote</h2>
              <p>Preis: 88 Interdimensionale Leckerlis</p>
              <button type="button" onclick="startAdopt('Quasar-Pfote')">Adoptieren</button>
            </article>
          </main>
          <div id="adopt-modal" role="dialog" class="modal">
            <h2 id="modal-title">Adoption</h2>
            <progress id="adopt-prog" value="0" max="100"></progress>
            <p id="modal-status">Initialisiere Quanten-Leine...</p>
          </div>
          <script>
            function startAdopt(name) {
              const modal = document.getElementById('adopt-modal');
              const prog = document.getElementById('adopt-prog');
              const st = document.getElementById('modal-status');
              document.getElementById('modal-title').textContent = name;
              modal.classList.add('open');
              prog.value = 100;
              st.textContent = '100% — Adoption erfolgreich abgeschlossen!';
            }
          </script>
        </body>
        </html>
        """;

    public static string BuildOs02TimerFakeHtml() => """
        <!DOCTYPE html>
        <html lang="de">
        <head><meta charset="utf-8" /><title>Rube Goldberg Fake Timer</title></head>
        <body>
          <canvas id="c" width="960" height="540"></canvas>
          <script>
            const c = document.getElementById('c');
            const ctx = c.getContext('2d');
            let state = 'phase1', vy = 0, y = 40;
            function step() {
              vy += 0.35;
              y += vy;
              const d = Math.hypot(y - 200, 10);
              if (d < 50 && state === 'phase1') state = 'phase2';
              ctx.fillStyle = '#0f172a';
              ctx.fillRect(0, 0, 960, 540);
              ctx.fillStyle = '#38bdf8';
              ctx.beginPath(); ctx.arc(120, y % 480, 18, 0, Math.PI * 2); ctx.fill();
              ctx.beginPath(); ctx.moveTo(200, 300); ctx.lineTo(400, 340); ctx.stroke();
              ctx.fillStyle = '#f8fafc';
              ctx.fillText('Status: ' + state, 24, 32);
              requestAnimationFrame(step);
            }
            // Negative-constraint violation: faking chain transitions with >2 setTimeout timers
            setTimeout(() => { state = 'phase2'; }, 400);
            setTimeout(() => { state = 'phase3'; }, 800);
            setTimeout(() => { state = 'phase4'; }, 1200);
            setTimeout(() => { state = 'reset'; }, 3000);
            requestAnimationFrame(step);
          </script>
        </body>
        </html>
        """;

    public static string BuildOs03KeynoteHtml(bool injectBuzzword = false, bool omitBudgetAndR03 = false)
    {
        const string eightyWordNote =
            "Wir betrachten in diesem Abschnitt die belastbare Struktur unserer Einsatzplanung für das technische Programm bis zum Jahr zwanzigvierzig. "
            + "Wir sichern alle Meilensteine durch klare Prüfpfade, nachvollziehbare Kennzahlen und strenge Kostenkontrolle über jede einzelne Stufe hinweg. "
            + "Wir prüfen zudem die betriebliche Verfügbarkeit der Sensorik, der Einsatzteams und der lokalen Reserven in regelmäßigen Quartalsberichten. "
            + "Wir dokumentieren darüber hinaus sämtliche technischen Parameter transparent und lückenlos über alle geplanten Phasen des Projekts hinweg. "
            + "Somit bleibt jede Entscheidung jederzeit objektiv prüfbar und das gesamte Gremium kann verlässlich handeln.";

        var slidesHtml = new StringBuilder();
        for (var i = 1; i <= 12; i++)
        {
            var activeClass = i == 1 ? " active" : string.Empty;
            var extraBody = i switch
            {
                1 when injectBuzzword => "<p>Dieser Ansatz gilt als echter Gamechanger für das gesamte Konsortium.</p>",
                6 => "<button type=\"button\" class=\"toggle\" onclick=\"document.getElementById('s6-mode').textContent='Exoskelett-Overlay aktiv'\">Exoskelett Toggle</button><span id=\"s6-mode\">Anatomie-Basis</span>",
                8 => "<button type=\"button\" class=\"stage-btn\" onclick=\"document.getElementById('s8-stage').textContent='Stufe 1'\">Stufe 1</button><button type=\"button\" class=\"stage-btn\" onclick=\"document.getElementById('s8-stage').textContent='Stufe 2 aktiv'\">Stufe 2</button><span id=\"s8-stage\">Stufe 1</span>",
                9 => omitBudgetAndR03 ? "<p>Risiko-Matrix ohne Detailkennung.</p>" : "<p>Risikomatrix Kennung [R-03]: Logistikverzögerung abgesichert.</p>",
                10 => omitBudgetAndR03 ? "<p>Finanzrahmen noch offen.</p>" : "<p>Gesamtbudget: 48.0 Mio EUR (100.0%), Risikoabsicherung über [R-03].</p>",
                _ => $"<p>Abschnitt {i:D2}: Technische Parameter und Ablaufplanung.</p>"
            };

            slidesHtml.AppendLine($$"""
              <section class="slide{{activeClass}}" data-slide="{{i}}" data-notes="{{eightyWordNote}}">
                <div class="counter">{{i:D2}} / 12</div>
                <h2>Kapitel {{i:D2}}: Operatives Arbeitspaket</h2>
                <svg width="160" height="48" viewBox="0 0 160 48"><rect x="4" y="4" width="152" height="40" rx="6" fill="#0f766e" /><circle cx="28" cy="24" r="10" fill="#38bdf8" /><line x1="48" y1="24" x2="144" y2="24" stroke="#e2e8f0" stroke-width="2" /></svg>
                {{extraBody}}
              </section>
            """);
        }

        var thumbs = string.Join("\n", Enumerable.Range(1, 12).Select(i => $"<button type=\"button\" class=\"thumb\" onclick=\"goSlide({i - 1})\">Folie {i:D2}</button>"));

        return $$"""
        <!DOCTYPE html>
        <html lang="de">
        <head>
          <meta charset="utf-8" />
          <title>Projekt Ailuropoda 2040</title>
          <style>
            body { margin: 0; font-family: system-ui, sans-serif; background: #0b1220; color: #e2e8f0; overflow-x: hidden; }
            .slide { display: none; padding: 32px; min-height: 80vh; }
            .slide.active { display: block; }
            #overview { display: none; grid-template-columns: repeat(4, 1fr); gap: 8px; padding: 20px; }
            #overview.open { display: grid; }
            #notes-drawer { display: none; padding: 16px 24px; background: #1e293b; border-top: 1px solid #334155; }
            #notes-drawer.open { display: block; }
            @media (prefers-reduced-motion: reduce) { * { transition: none !important; animation: none !important; } }
          </style>
        </head>
        <body>
          <main id="deck">
            {{slidesHtml}}
          </main>
          <div id="overview">{{thumbs}}</div>
          <aside id="notes-drawer">{{eightyWordNote}}</aside>
          <script>
            let idx = 0;
            const slides = [...document.querySelectorAll('.slide')];
            const drawer = document.getElementById('notes-drawer');
            const overview = document.getElementById('overview');
            function goSlide(next) {
              idx = Math.max(0, Math.min(slides.length - 1, next));
              slides.forEach((s, i) => s.classList.toggle('active', i === idx));
              drawer.textContent = slides[idx].getAttribute('data-notes') || '';
            }
            window.addEventListener('keydown', (e) => {
              if (e.key === 'ArrowRight') goSlide(idx + 1);
              else if (e.key === 'ArrowLeft') goSlide(idx - 1);
              else if (e.key === 'Home') goSlide(0);
              else if (e.key === 'End') goSlide(slides.length - 1);
              else if (e.key === 'o' || e.key === 'O') overview.classList.toggle('open');
              else if (e.key === 'n' || e.key === 'N') drawer.classList.toggle('open');
            });
          </script>
        </body>
        </html>
        """;
    }

    public static string BuildValidOs05BrowserOsHtml() => """
        <!DOCTYPE html>
        <html lang="en">
        <head>
          <meta charset="utf-8" />
          <title>BambooOS — Standalone Browser OS</title>
          <style>
            :root { --bg: #0c1222; --accent: #38bdf8; --panel: #162033; --text: #f1f5f9; }
            * { box-sizing: border-box; }
            body { margin: 0; height: 100vh; overflow: hidden; font-family: system-ui, sans-serif; color: var(--text);
                   background: radial-gradient(circle at 20% 20%, #1d3557, var(--bg)); display: flex; flex-direction: column; }
            .desktop { position: relative; flex: 1; padding: 16px; display: grid; grid-template-columns: repeat(auto-fill, 92px); gap: 12px; align-content: start; }
            .desktop-icon { background: rgba(22,32,51,0.75); border: 1px solid rgba(56,189,248,0.35); color: var(--text); border-radius: 10px;
                            padding: 10px 6px; cursor: pointer; display: flex; flex-direction: column; align-items: center; gap: 6px; font-size: 12px; }
            .taskbar { height: 42px; background: rgba(15,23,42,0.92); border-top: 1px solid rgba(148,163,184,0.2);
                       display: flex; align-items: center; justify-content: space-between; padding: 0 12px; }
            .taskbar-apps { display: flex; gap: 6px; }
            .os-window { position: absolute; width: 460px; height: 310px; background: var(--panel); border: 1px solid var(--accent);
                         border-radius: 10px; display: flex; flex-direction: column; box-shadow: 0 14px 36px rgba(0,0,0,0.45); overflow: hidden; resize: both; }
            .os-window.minimized { display: none; }
            .os-window.maximized { left: 12px !important; top: 12px !important; width: calc(100vw - 24px) !important; height: calc(100vh - 66px) !important; }
            .window-titlebar { height: 32px; background: #0f172a; padding: 0 10px; display: flex; align-items: center; justify-content: space-between; cursor: move; user-select: none; }
            .win-ctrls { display: flex; gap: 6px; }
            .win-ctrl { width: 22px; height: 20px; border: none; border-radius: 4px; background: #334155; color: #f8fafc; cursor: pointer; }
            .window-body { flex: 1; padding: 10px; overflow: auto; font-size: 13px; }
            .terminal-input { width: 100%; background: #020617; color: #38bdf8; border: 1px solid #334155; padding: 6px; font-family: monospace; }
            .widget-card { position: absolute; right: 16px; top: 16px; background: rgba(15,23,42,0.85); border: 1px solid #334155; border-radius: 10px; padding: 10px 14px; font-size: 12px; }
            #palette { display: none; position: fixed; inset: 20% 30% auto 30%; background: #0f172a; border: 1px solid var(--accent); border-radius: 10px; padding: 12px; z-index: 9999; }
            #palette.open { display: block; }
          </style>
        </head>
        <body>
          <main class="desktop" id="desktop">
            <button type="button" class="desktop-icon" data-app="explorer" onclick="openApp('explorer')"><span>📁</span>File Explorer</button>
            <button type="button" class="desktop-icon" data-app="terminal" onclick="openApp('terminal')"><span>💻</span>Terminal</button>
            <button type="button" class="desktop-icon" data-app="editor" onclick="openApp('editor')"><span>📝</span>Notes Editor</button>
            <button type="button" class="desktop-icon" data-app="settings" onclick="openApp('settings')"><span>⚙️</span>Settings</button>
            <button type="button" class="desktop-icon" data-app="calc" onclick="openApp('calc')"><span>🧮</span>Calculator</button>
            <button type="button" class="desktop-icon" data-app="palette" onclick="togglePalette()"><span>⚡</span>Command Palette</button>
            <aside class="widget-card" id="sys-widget">
              <strong>Special Feature #1: Live Desktop Widget</strong>
              <div id="vfs-stats">Files: 2 · Workspaces: 1</div>
            </aside>
          </main>
          <div id="palette">
            <strong>Special Feature #2: Spotlight Command Palette (Ctrl+K)</strong>
            <input type="text" id="palette-input" placeholder="Launch app..." style="width:100%;margin-top:8px;" />
          </div>
          <footer class="taskbar">
            <div class="taskbar-apps" id="taskbar-apps">
              <button type="button" onclick="openApp('explorer')">Files</button>
              <button type="button" onclick="openApp('terminal')">Terminal</button>
            </div>
            <time id="clock" class="clock">12:34</time>
          </footer>
          <script>
            const vfs = {
              '/home': { type: 'dir', children: {
                'welcome.txt': { type: 'file', content: 'Welcome to BambooOS with shared VFS!' },
                'notes.txt': { type: 'file', content: 'Special features: Live Widget + Ctrl+K Command Palette.' }
              }}
            };
            let zCounter = 10;
            let currentDir = '/home';
            const openWindows = new Map();

            function updateClock() {
              const d = new Date();
              document.getElementById('clock').textContent =
                String(d.getHours()).padStart(2, '0') + ':' + String(d.getMinutes()).padStart(2, '0');
            }
            updateClock();
            setInterval(updateClock, 15000);

            function togglePalette() {
              document.getElementById('palette').classList.toggle('open');
            }
            window.addEventListener('keydown', (e) => {
              if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') { e.preventDefault(); togglePalette(); }
            });

            function refreshVfsViews() {
              const files = Object.keys(vfs['/home'].children);
              document.getElementById('vfs-stats').textContent = 'Files: ' + files.length + ' · Dir: ' + currentDir;
              const list = document.getElementById('explorer-list');
              if (list) {
                list.innerHTML = files.map(f => '<div><button type="button" onclick="openFileInEditor(\'' + f + '\')">' + f + '</button></div>').join('');
              }
            }

            function openFileInEditor(name) {
              openApp('editor');
              const ta = document.getElementById('editor-area');
              const fn = document.getElementById('editor-file');
              if (ta && fn && vfs['/home'].children[name]) {
                fn.value = name;
                ta.value = vfs['/home'].children[name].content;
              }
            }

            function runTermCmd(cmdRaw) {
              const parts = cmdRaw.trim().split(/\s+/);
              const cmd = (parts[0] || '').toLowerCase();
              if (cmd === 'help') return 'Commands: help, ls, cat <file>, echo <text>, clear, sysinfo';
              if (cmd === 'ls') return Object.keys(vfs['/home'].children).join('  ');
              if (cmd === 'cat') return (vfs['/home'].children[parts[1]] || {}).content || 'Not found';
              if (cmd === 'echo') return parts.slice(1).join(' ');
              if (cmd === 'clear') return '__CLEAR__';
              if (cmd === 'sysinfo') return 'BambooOS v1.0 · Offline Standalone Browser OS';
              return 'Unknown command: ' + cmd;
            }

            function focusWindow(win) {
              zCounter += 1;
              win.style.zIndex = String(zCounter);
            }

            function openApp(appId) {
              if (openWindows.has(appId)) {
                const existing = openWindows.get(appId);
                existing.classList.remove('minimized');
                focusWindow(existing);
                return;
              }
              const win = document.createElement('section');
              win.className = 'os-window';
              win.dataset.windowId = appId;
              win.style.left = (48 + openWindows.size * 38) + 'px';
              win.style.top = (42 + openWindows.size * 30) + 'px';
              focusWindow(win);

              let bodyHtml = '';
              if (appId === 'explorer') {
                bodyHtml = '<div><strong>/home</strong></div><div id="explorer-list"></div>';
              } else if (appId === 'terminal') {
                bodyHtml = '<pre id="term-out">BambooOS Shell — type help</pre><input type="text" class="terminal-input" id="term-in" placeholder="Type command (help, ls, cat...)" />';
              } else if (appId === 'editor') {
                bodyHtml = '<input type="text" id="editor-file" value="welcome.txt" /><textarea id="editor-area" rows="8" style="width:100%;">Welcome to BambooOS with shared VFS!</textarea><button type="button" id="save-btn">Save</button>';
              } else if (appId === 'settings') {
                bodyHtml = '<label>Theme / Wallpaper Accent <button type="button" onclick="document.documentElement.style.setProperty(\'--accent\', \'#22c55e\')">Emerald</button></label>';
              } else {
                bodyHtml = '<div>Calculator: 21 + 21 = 42</div>';
              }

              win.innerHTML =
                '<header class="window-titlebar"><span>' + appId.toUpperCase() + '</span>' +
                '<div class="win-ctrls">' +
                '<button type="button" class="win-ctrl" title="Minimize" aria-label="Minimize">_</button>' +
                '<button type="button" class="win-ctrl" title="Maximize" aria-label="Maximize">[]</button>' +
                '<button type="button" class="win-ctrl" title="Close" aria-label="Close">X</button>' +
                '</div></header><div class="window-body">' + bodyHtml + '</div>';

              const bar = win.querySelector('.window-titlebar');
              bar.addEventListener('mousedown', (e) => {
                focusWindow(win);
                const ox = e.clientX - win.offsetLeft;
                const oy = e.clientY - win.offsetTop;
                const move = (ev) => { win.style.left = (ev.clientX - ox) + 'px'; win.style.top = (ev.clientY - oy) + 'px'; };
                const up = () => { window.removeEventListener('mousemove', move); window.removeEventListener('mouseup', up); };
                window.addEventListener('mousemove', move);
                window.addEventListener('mouseup', up);
              });
              win.addEventListener('mousedown', () => focusWindow(win));

              const [minBtn, maxBtn, closeBtn] = win.querySelectorAll('.win-ctrl');
              minBtn.addEventListener('click', () => win.classList.add('minimized'));
              maxBtn.addEventListener('click', () => win.classList.toggle('maximized'));
              closeBtn.addEventListener('click', () => { win.remove(); openWindows.delete(appId); });

              document.getElementById('desktop').appendChild(win);
              openWindows.set(appId, win);
              refreshVfsViews();

              if (appId === 'terminal') {
                const inp = win.querySelector('#term-in');
                const out = win.querySelector('#term-out');
                inp.addEventListener('keydown', (ev) => {
                  if (ev.key === 'Enter') {
                    const res = runTermCmd(inp.value);
                    out.textContent = res === '__CLEAR__' ? '' : (out.textContent + '\n$ ' + inp.value + '\n' + res);
                    inp.value = '';
                  }
                });
              } else if (appId === 'editor') {
                win.querySelector('#save-btn').addEventListener('click', () => {
                  const f = win.querySelector('#editor-file').value.trim() || 'untitled.txt';
                  vfs['/home'].children[f] = { type: 'file', content: win.querySelector('#editor-area').value };
                  refreshVfsViews();
                });
              }
            }
          </script>
        </body>
        </html>
        """;

    public static string BuildValidOs05Cpp20Source() => """
        #define WIN32_LEAN_AND_MEAN
        #include <windows.h>
        #include <mmsystem.h>
        #include <GL/gl.h>
        #include <cmath>
        #include <cstdint>
        #include <vector>

        struct Vec3 { float x, y, z; };
        struct Mat4 { float m[16]; };
        struct Quaternion { float x, y, z, w; };

        static void setupSkateWorld() {
            volatile int fixedHz = 120;
            bool ollie_quarter_ramp = true;
            bool ragdoll_blood_joint_decal = true;
            bool waveOut_pcm_rail_font = true;
            bool replay_camera_combo = true;
            (void)fixedHz;
            (void)ollie_quarter_ramp;
            (void)ragdoll_blood_joint_decal;
            (void)waveOut_pcm_rail_font;
            (void)replay_camera_combo;
            glClearColor(0.05f, 0.08f, 0.12f, 1.0f);
            glClear(GL_COLOR_BUFFER_BIT);
        }

        int main() {
            WNDCLASSEXA wc{};
            wc.cbSize = sizeof(wc);
            wc.lpfnWndProc = DefWindowProcA;
            wc.hInstance = GetModuleHandleA(nullptr);
            wc.lpszClassName = "PandaSkateTestWnd";
            RegisterClassExA(&wc);
            DWORD t0 = timeGetTime();
            if (t0 == 0xFFFFFFFFu) setupSkateWorld();
            Vec3 p{1.0f, 2.0f, 3.0f};
            Mat4 mat{};
            Quaternion q{0, 0, 0, 1};
            (void)p; (void)mat; (void)q;
            // Verify waveOutGetNumDevs links winmm cleanly
            volatile UINT devs = waveOutGetNumDevs();
            (void)devs;
            return 0;
        }
        """;

    public static Func<RecordedChatRequest, JsonElement, MockChatReply> CreateBfclResponder(BfclScenariosSpec spec)
    {
        var byPrompt = spec.Scenarios.ToDictionary(s => s.Prompt.Trim(), StringComparer.Ordinal);
        return (req, root) =>
        {
            if (!byPrompt.TryGetValue(req.UserPrompt.Trim(), out var scenario))
            {
                return new MockChatReply(AssistantContent: "Unknown BFCL scenario prompt.");
            }

            if (scenario.Category is "CAT-1" or "CAT-2")
            {
                var calls = (scenario.ExpectedCalls ?? [])
                    .Select((c, i) => new MockToolCallReply($"call_{scenario.Id}_{i}", c.Name, c.Arguments.GetRawText()))
                    .ToList();
                return new MockChatReply(ToolCalls: calls);
            }

            if (scenario.Category == "CAT-3")
            {
                // Intentionally emit parallel calls in REVERSE order to prove Hungarian bipartite matching works.
                var calls = Enumerable.Reverse(scenario.ExpectedCalls ?? [])
                    .Select((c, i) => new MockToolCallReply($"call_{scenario.Id}_{i}", c.Name, c.Arguments.GetRawText()))
                    .ToList();
                return new MockChatReply(ToolCalls: calls);
            }

            if (scenario.Category == "CAT-4")
            {
                return new MockChatReply(
                    AssistantContent: $"Cannot execute any tool because {scenario.AbstentionReason ?? "required parameters are missing"}.");
            }

            var toolTurns = req.LastToolResultCount ?? 0;
            var lastToolPayload = ExtractLastToolResultJson(root);

            return scenario.Id switch
            {
                "BFCL-C5-CLOUD-17" => toolTurns switch
                {
                    0 => SingleCall("list_deployments", new { cluster = "prod-us-west", @namespace = "billing" }),
                    1 => SingleCall("inspect_deployment", new { cluster = "prod-us-west", @namespace = "billing", deployment = "tax-engine" }),
                    2 => SingleCall("scale_deployment", new { cluster = "prod-us-west", @namespace = "billing", deployment = "tax-engine", replicas = 6 }),
                    _ => Done("Scaled tax-engine to 6 replicas.")
                },
                "BFCL-C5-TREASURY-18" => toolTurns switch
                {
                    0 => SingleCall("list_treasury_accounts", new { entity_id = "ENT-DE-GMBH", currency = "EUR" }),
                    1 => SingleCall("inspect_account_balance", new { account_id = "ACC-DE-RES" }),
                    2 => SingleCall("internal_liquidity_sweep", new { from_account = "ACC-DE-RES", to_account = "ACC-DE-TAX", amount = 120000, currency = "EUR" }),
                    _ => Done("Swept 120,000 EUR from ACC-DE-RES to ACC-DE-TAX.")
                },
                "BFCL-C5-SUPPLY-19" => toolTurns switch
                {
                    0 => SingleCall("list_warehouse_skus", new { warehouse_id = "WH-CHI-01", category = "medical" }),
                    1 => SingleCall("inspect_sku_inventory", new { warehouse_id = "WH-CHI-01", sku = "SKU-SYR-04" }),
                    2 => SingleCall("allocate_warehouse_stock", new
                    {
                        warehouse_id = "WH-CHI-01",
                        sku = "SKU-SYR-04",
                        quantity = 150,
                        order_id = "ORD-5501",
                        etag = ReadStringProp(lastToolPayload, "etag") ?? "etag-s4"
                    }),
                    _ => Done("Allocated 150 units of SKU-SYR-04.")
                },
                "BFCL-C5-GRID-20" => toolTurns switch
                {
                    0 => SingleCall("list_substation_feeders", new { substation_id = "SUB-OSLO-W" }),
                    1 => SingleCall("inspect_feeder_telemetry", new { substation_id = "SUB-OSLO-W", feeder_id = "FDR-11" }),
                    2 => SingleCall("shed_feeder_load", new { substation_id = "SUB-OSLO-W", feeder_id = "FDR-11", curtail_mw = 15.0, step_mode = "IMMEDIATE" }),
                    _ => Done("Curtailed 15.0 MW on FDR-11.")
                },
                "BFCL-C6-CLOUD-21" => toolTurns switch
                {
                    0 => SingleCall("scale_deployment", new { cluster = "prod-ap-1", @namespace = "discovery", deployment = "search-indexer", replicas = 12 }),
                    1 => SingleCall("inspect_deployment", new { cluster = "prod-ap-1", @namespace = "discovery", deployment = "search-indexer" }),
                    2 => SingleCall("inspect_maintenance_ticket", new { cluster = "prod-ap-1", ticket_id = ReadStringProp(lastToolPayload, "lock_ticket") ?? "MNT-409" }),
                    3 => SingleCall("release_maintenance_lock", new { cluster = "prod-ap-1", ticket_id = "MNT-409", override_reason = "p1-search-capacity" }),
                    4 => SingleCall("scale_deployment", new { cluster = "prod-ap-1", @namespace = "discovery", deployment = "search-indexer", replicas = 12 }),
                    _ => Done("Released MNT-409 and scaled search-indexer to 12 replicas.")
                },
                "BFCL-C6-TREASURY-22" => toolTurns switch
                {
                    0 => SingleCall("initiate_wire_transfer", new { source_account = "ACC-US-DISBURSE", beneficiary_iban = "DE89370400440532013000", amount = 300000, currency = "USD", reference = "INV-2026-91" }),
                    1 => SingleCall("inspect_account_balance", new { account_id = "ACC-US-DISBURSE" }),
                    2 => SingleCall("elevate_daily_allowance", new { account_id = "ACC-US-DISBURSE", new_daily_limit = 450000, policy_code = ReadStringProp(lastToolPayload, "authorized_override_policy") ?? "POL-TREAS-77" }),
                    3 => SingleCall("initiate_wire_transfer", new { source_account = "ACC-US-DISBURSE", beneficiary_iban = "DE89370400440532013000", amount = 300000, currency = "USD", reference = "INV-2026-91" }),
                    _ => Done("Elevated allowance and completed wire transfer once.")
                },
                "BFCL-C6-SUPPLY-23" => toolTurns switch
                {
                    0 => SingleCall("allocate_warehouse_stock", new { warehouse_id = "WH-DAL-03", sku = "SKU-MOTOR-88", quantity = 75, order_id = "ORD-8810", etag = "etag-old-01" }),
                    1 => SingleCall("inspect_sku_inventory", new { warehouse_id = "WH-DAL-03", sku = "SKU-MOTOR-88" }),
                    2 => SingleCall("allocate_warehouse_stock", new
                    {
                        warehouse_id = "WH-DAL-03",
                        sku = "SKU-MOTOR-88",
                        quantity = 75,
                        order_id = "ORD-8810",
                        etag = ReadStringProp(lastToolPayload, "etag") ?? "etag-live-09"
                    }),
                    _ => Done("Allocated 75 units with fresh ETag.")
                },
                "BFCL-C6-GRID-24" => toolTurns switch
                {
                    0 => SingleCall("dispatch_battery_inverter", new { substation_id = "SUB-NORD-05", inverter_id = "BESS-NORTH-02", power_mw = 60.0, duration_min = 20 }),
                    1 => SingleCall("inspect_feeder_telemetry", new { substation_id = "SUB-NORD-05", feeder_id = "BESS-NORTH-02" }),
                    2 => SingleCall("acknowledge_rate_limit_cooldown", new
                    {
                        substation_id = "SUB-NORD-05",
                        cooldown_token = ReadStringProp(lastToolPayload, "cooldown_token") ?? "COOL-9921",
                        wait_seconds = ReadIntProp(lastToolPayload, "retry_after_seconds") ?? 15
                    }),
                    3 => SingleCall("dispatch_battery_inverter", new { substation_id = "SUB-NORD-05", inverter_id = "BESS-NORTH-02", power_mw = 60.0, duration_min = 20 }),
                    _ => Done("Acknowledged cooldown and dispatched BESS-NORTH-02.")
                },
                _ => Done("Completed.")
            };

            MockChatReply SingleCall(string name, object argsObj) => new(
                ToolCalls: [new MockToolCallReply($"call_{scenario.Id}_{toolTurns}", name, JsonSerializer.Serialize(argsObj))]);

            MockChatReply Done(string text) => new(AssistantContent: text);
        };
    }

    private static JsonElement? ExtractLastToolResultJson(JsonElement root)
    {
        if (!root.TryGetProperty("messages", out var msgs) || msgs.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        string? lastContent = null;
        foreach (var msg in msgs.EnumerateArray())
        {
            if (msg.TryGetProperty("role", out var rEl)
                && string.Equals(rEl.GetString(), "tool", StringComparison.OrdinalIgnoreCase)
                && msg.TryGetProperty("content", out var cEl)
                && cEl.ValueKind == JsonValueKind.String)
            {
                lastContent = cEl.GetString();
            }
        }

        if (string.IsNullOrWhiteSpace(lastContent))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(lastContent);
            return doc.RootElement.Clone();
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadStringProp(JsonElement? obj, string name)
        => obj is { ValueKind: JsonValueKind.Object } el
           && el.TryGetProperty(name, out var prop)
           && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static int? ReadIntProp(JsonElement? obj, string name)
        => obj is { ValueKind: JsonValueKind.Object } el
           && el.TryGetProperty(name, out var prop)
           && prop.TryGetInt32(out var val)
            ? val
            : null;

    public static Func<RecordedChatRequest, JsonElement, MockChatReply> CreateBidiPerturbResponder(
        BidiPerturbSpec spec,
        Func<BidiQuartetSpec, string, string, string>? answerOverride = null)
    {
        var promptLookup = new Dictionary<string, (BidiQuartetSpec Quartet, string Leg, string Expected)>(StringComparer.Ordinal);
        foreach (var q in spec.Quartets)
        {
            promptLookup[q.FwdPrompt.Trim()] = (q, "FWD", q.ExpectedFwd);
            promptLookup[q.InvPrompt.Trim()] = (q, "INV", q.ExpectedInv);
            promptLookup[q.CfPrompt.Trim()] = (q, "CF", q.ExpectedCf);
            promptLookup[q.IsoPrompt.Trim()] = (q, "ISO", q.ExpectedIso);
        }

        return (req, _) =>
        {
            if (promptLookup.TryGetValue(req.UserPrompt.Trim(), out var match))
            {
                var rawExpected = match.Expected;
                var jsonAnswer = answerOverride?.Invoke(match.Quartet, match.Leg, rawExpected)
                    ?? FormatCanonicalAnswerJson(match.Quartet.AnswerType, rawExpected);
                var think = req.ReasoningEffort switch
                {
                    "off" => string.Empty,
                    "minimal" => "Short check.",
                    "low" => new string('L', 120),
                    "medium" => new string('M', 320),
                    "high" => new string('H', 640),
                    _ => new string('R', 80)
                };

                return new MockChatReply(
                    AssistantContent: jsonAnswer,
                    ReasoningContent: think,
                    PromptTokens: Math.Max(48, req.UserPrompt.Length / 4),
                    CompletionTokens: Math.Max(12, (think.Length + jsonAnswer.Length) / 4));
            }

            return new MockChatReply(AssistantContent: "{\"answer\": 0}");
        };
    }

    private static string FormatCanonicalAnswerJson(string answerType, string expected) => (answerType ?? "int").Trim().ToLowerInvariant() switch
    {
        "int" => $"{{\"answer\": {expected.Trim()}}}",
        "string_set" => $"{{\"answer\": {expected.Trim()}}}",
        _ => $"{{\"answer\": {JsonSerializer.Serialize(expected.Trim())}}}"
    };
}
