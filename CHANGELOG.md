# Changelog

Alle nennenswerten Änderungen an **PandaBench** werden in dieser Datei dokumentiert.
Das Format orientiert sich an [Keep a Changelog](https://keepachangelog.com/de/1.1.0/) und semantischer Versionierung.

---

## [0.2.0] – 2026-12-21

### Hinzugefügt
- **Neue 6. gleichgewichtete Säule `agentic_harness` (`1 : 1 : 1 : 1 : 1 : 1`, Suite `pandabench-v1` erweitert auf `98` Full / `44` Quick Tasks)**:
  - **Eingefrorener, nativer Pi-inspirierter Coding-Agent-Harness** (`AgenticHarnessEvaluator`) direkt in `PandaBench.Core` (`list_dir`, `read_file`, `write_file`, `edit_file`, `run_command` + `spawn_subagents` bis `np=4`).
  - **4 komplementäre Aufgaben ohne Sprachduplikate** (alle in Full & Quick aktiv):
    - **`AG-01` (`skategame_cpp20`, Tier `T3`, C++20)**: 3D Splatter Skateboarding Engine (Win32/OpenGL/WinMM, 0 externe Abhängigkeiten) mit `--smoke-test`-Modus und MSVC-`cl.exe`-Verifikation (aus One-Shot in den Agentic-Harness verschoben, damit Modelle ihren Code iterativ kompilieren & prüfen können).
    - **`AG-02` (`lean4_verified_ledger`, Tier `T4`, Lean 4.36.0)**: Formal verifiziertes Escrow- & Capability-Ledger mit 4 Soundness-Theoremen und strengem `0 sorry` / `0 axiom` / `0 unsafe`-Gate.
    - **`AG-03` (`wasm_binary_bits`, Tier `T4`, Raw `0`/`1`-Bit WebAssembly v1)**: Handgeschriebenes WebAssembly-Binärmodul in reinem Binärcode (`module.bits`) mit Anti-Loophole-Sandbox (kein Compiler/Skript/Shell, nur `write_file` auf `module.bits` + `node VerifyBits.mjs`) und verstecktem V8-Orakel (`mix32`, `collatz_steps`, `xor_checksum`).
    - **`AG-04` (`swarm_fsharp_bytecode_vm`, Tier `T4`, F# 4-Worker-Swarm `np=4`)**: Paralleler 4-Worker-Swarm für einen 6-Modul-MiniFlux-Bytecode-Compiler + gas-begrenzte VM (`CoreTypes.fs`, `Lexer.fs`, `Parser.fs`, `Checker.fs`, `Vm.fs`, `Pipeline.fs`).
- **AutoTuner `np=4` Parallel-Swarm-Steuerung (`AutoTunerSwarmParallelController`)**:
  - Schaltet AutoTuner während `AG-04` automatisch auf `parallel_enabled=true, parallel_count=4, kv_unified="on"` (mit abwärtsgerichtetem Kontext-Guard `<= 262144`) und stellt den Ausgangszustand nach Abschluss sauber wieder her.
- **Neuer `OS-05` (*Standalone Browser OS*) in `oneshot_repo`**:
  - Ersetzt den C++20-Skate-Task im One-Shot-Pillar durch ein design-offenes Einzeldatei-Browser-OS (Multi-Window-Manager, geteiltes VFS, File Explorer, Terminal, Editor, Settings + **2 frei vom Modell gewählte Spezial-OS-Features**), live verifiziert im Headless-Chrome/Edge-CDP-Browser.
- **Interaktive Agentic-Workbenches & vereinte manuelle 4-Achsen-Bewertung ★ (`OS-01..06` + `AG-01..04`)**:
  - `AgenticWorkbenchBuilder` erzeugt für jeden Agentic-Task eine eigenständige Offline-HTML-Workbench (`agentic/<TaskId>_<Slug>/index.html`) + `preview.png`: Live-V8-`WebAssembly.instantiate()`-Runner für `AG-03`, interaktiver Escrow-Simulator für `AG-02`, 4-Worker-Swarm-Swimlane für `AG-04` und Architektur-/Telemetry-Inspektor + nativer `skategame.exe`-Start für `AG-01`.
  - WPF-App (`Studio & Bewertung ★`, 8 KPI-Karten, `3×2`-Säulen-Grid) und `comparison.html` (6-Säulen-Hexagon-Radar, Agentic-/Swarm-Panel, vereinter 10-Task-Showcase `OS + AG`) unterstützen durchgängig `HumanPreferred`, `Hybrid (50:50)` und `Auto`.
- **Lean-4-Verifikation & Offline-Re-Scoring (`--rescore-saved`)**:
  - `PillarScoring.lean`, `Cli.lean` und `Tests/AxiomAudit.lean` um `scoreAgenticItem` & `scoreAgenticPillar` erweitert (**`77`** auditierte Theoreme, **`0` `sorryAx`**, bit-identische C#-Differentialparität).
  - Neues CLI-Flag `augment-pillar --pillar oneshot_repo --tasks OS-05 --rescore-saved` erlaubt deterministische Offline-Neubewertung gespeicherter Artefakte ohne LLM-Aufrufe und ohne Erhöhung von `RequeryCount`.
- **Statische JS-Qualitätsprüfung (`.fallowrc.json`)**:
  - PandaBench-eigene JS-/MJS-Skripte mit `fallow` auditiert (`0` Dead Code, `0` Duplikate, Maintainability Index `92.7`) und `.fallowrc.json` im Repository hinterlegt.
- **Öffentliches v0.2.0-Archiv aktualisiert (`archive/`)**:
  - **Muse-Glimmer-1.5-30B (`Q5_K_XL`, HIP/ROCm, `b13505` / `b13565`)**: `98/98` Tasks, **85,07 % Harmonic** (`86,48 %` Arithmetik) — `OS-05` (*NOVA OS*) `100,00 %`, `AG-01` `82,00 %` (kompilierte `skategame.exe`), `AG-02` `100,00 %` (`0 sorryAx`), `AG-03` `100,00 %` (5 Turns), `AG-04` `0,00 %` (`Agentic = 69,89 %`, `0` Retries).
  - **Qwen4-35B-A3B (`IQ3_S`, Vulkan, `b13417` / `b13565`)**: `98/98` Tasks, **66,82 % Harmonic** (`70,33 %` Arithmetik) — `OS-05` (*MOTH-9 OS*) `100,00 %`, `AG-01` `25,00 %`, `AG-02` `60,00 %`, `AG-03` `100,00 %`, `AG-04` `0,00 %` (4/4 Swarm-Worker mit `3,04×` Parallel-Speedup bei `109,81 tok/s`; `Agentic = 47,37 %`, `↻1` unverändert nur aus `OS-06`).

### Geändert & Behoben
- **`OS-05`-Verifier gehärtet**: `TodoStubRegex` und `ContainsNativeBrowserDialogCall` verhindern False-Positives bei JS-Eigenschaften (`placeholder: '...'`), VFS-Beispieldateien (`'todo.txt'`) und eigenen In-OS-Dialogmodulen (`Sheet.confirm`/`function confirm`), und `EvaluateOs05BrowserOsAsync` wartet CSS-Fensteranimationen (`450 ms`) ab und erkennt auch `.win`-Klassen zuverlässig.
- **Test-Suite auf 16/16 Suiten erweitert** (neu: `AgenticHarness_PiTools_Cpp20_Lean4_WasmBits_And_SwarmNp4` sowie `OS-05`-Regressions-Guards).

---

## [0.1.9] – 2026-12-20

### Hinzugefügt
- **Lokale Standalone-`PandaBench.exe` & eingebettete Suite (`BundledSuite`)**:
  - `publish.bat` erstellt direkt eine gebrandete `PandaBench.exe` mit eingebettetem 7-Auflösungen-Logo im Standalone-Ordner (`artifacts\standalone\PandaBench-win-x64\PandaBench.exe`) sowie im Repository-Root (`PandaBench.exe`, per `.gitignore` ignoriert).
  - `benchmarks/pandabench-v1` wird zusätzlich als Embedded Resource in `PandaBench.Core` eingebettet und bei isolierten Starts außerhalb des Checkouts automatisch nach `%LOCALAPPDATA%\PandaBench\BundledAssets\0.1.9` materialisiert.
- **Einheitlicher Benchmark-Datenpool zwischen `PandaBench.exe`, `start.bat`, `dotnet run` & CLI**:
  - Alle Startwege teilen sich konsistent `%LOCALAPPDATA%\PandaBench` (`Runs`, `BenchmarkArchive`, `settings.json`).
  - Beim Start synchronisiert `ArchiveStore.SyncRepositorySeedToUserPool` fehlende getrackte Public-Archivläufe und spielbare One-Shot-Artefakte aus `archive/` zerstörungsfrei in den Benutzer-Datenpool.
- **Per-Task-Checkpointing, optimierte Säulen-Reihenfolge & Live-Archiv-/Website-Streaming**:
  - Standard-Ausführungsreihenfolge (`PillarId.ExecutionOrder`): `oneshot_repo` → `bfcl_tools` → `bidi_perturb` → `code_hybrid` → `ruler_ctx`, inkl. atomarer Per-Task-Checkpoints (`run_result.json`, `run_summary.md` mit `## Task Results`, Archiv-JSON und `_reports/comparison.html`) nach jedem abgeschlossenen Einzeltask.
  - `Archiv & HTML-Dashboard`, `Säulen, RULER & Reasoning` und `comparison.html` zeigen laufende Runs sofort live an (automatischer `AllRuns`-Scope, `⏳ Live (N)`-Badge, debounced `FileSystemWatcher` für prozessübergreifende CLI-Updates sowie optionaler Browser-Auto-Update-Schalter).
- **Gezählte Task-Retry-/Re-Query-Nachverfolgung (`↻N`)**:
  - Nachträgliche Neuabfragen bereits regulär ausgewerteter Einzeltasks (`Passed` / `Partial` / `Failed`) werden über `RequeryCount`, `RequeryNote`, `RequeriedTaskCount`, `TotalRequeryCount` und `RequeryAuditLog` dauerhaft dokumentiert und mit `↻N`-Badges + Audit-Tooltip in CLI, WPF-App (`Übersicht`, `One-Shot Studio`, `Archiv`), `run_summary.md` und `comparison.html` sichtbar gemacht.
  - Fehlende Säulen-/Task-Backfills, Kontextlimit-Skips (`Skipped*` / `--skipped-only`), Crash-Fehler (`Error`) und automatische `ServerCrashRecovery`-Neustarts werden ausdrücklich **nicht** als Retry gezählt.
- **Öffentliches Benchmark-Archiv (`archive/`) erweitert**:
  - **Muse-Glimmer-1.5-30B (UD-Q5_K_XL, HIP/ROCm, `llama.cpp b13505`, KV `q8_0`)**: vollständiger Official-Full-Lauf (`94/94`, **84,04 % Harmonic**, `86,46 %` Arithmetik — Code `93,22 %`, RULER `32k–1M` `78,75 %`, BFCL `97,92 %`, One-Shot `63,50 %`, Bidi & Perturb `98,93 %`) inkl. spielbarer One-Shot-Web-Artefakte & Vorschau-Screenshots.
  - **Qwen4-35B-A3B (IQ3_S, Vulkan, `llama.cpp b13417` + gezählter Retry #1 auf `b13541`)**: `OS-06` (*PandaLight RPG*) auf `b13541-vulkan-llama-cpp` nachgeprüft (`0,00 %` → `60,00 % Partial`, One-Shot `54,54 %`, Harmonic `68,52 %`, transparent als `↻1` im Archiv & Dashboard ausgewiesen).

### Geändert & Behoben
- **Multi-Turn-Reasoning & strikte Jinja-Tool-Argumente**: `ChatMessageInput.ReasoningContent` bewahrt Thinking-Blöcke über mehrstufige BFCL-Tool-Dialoge (`CAT-5`/`CAT-6`) mit automatischem HTTP-400/422-Fallback; leere `tool_calls[].function.arguments` werden robust zu `"{}"` normalisiert.
- **Erweiterte Testabdeckung**: 15/15 automatisierte Testsuiten (`PandaBench.Tests`, neu: `SharedDataPool_BundledAssets_And_MultiTurnReasoningPreservation`, `PerTask_Checkpoint_And_Pillar_ExecutionOrder`, `TaskRequeryProvenance_And_LiveDashboardStreaming`).

---

## [0.1.8] – 2026-12-18

### Hinzugefügt
- **RULER Langkontext-Stufen bis 1M (`768k` & `1024k`)**: Suite `pandabench-v1` von `86` auf `94` Full Tasks (`ruler_ctx`: `24` → `32`) erweitert, inkl. `RulerAucc7Bps` / `RulerAucc8Bps`, `EffectiveContextK7` / `EffectiveContextK8`, `DegradationKneeK7` / `DegradationKneeK8` und `RulerWorking100kPlus7/8Bps`.
- **Gezielter Backfill übersprungener RULER-Tiers & Einzel-Tasks**: Neue CLI-Optionen `--skipped-only` und `--tasks <id1,id2>` für `augment-pillar` sowie `BenchmarkRunner.AugmentArchivedRunWithSkippedRulerAsync` inkl. Pre-Flight-Kontextprüfung.
- **Tab-basiertes HTML-Dashboard & innerer Plot-Zoom**: `comparison.html` in dedizierte Reiter (`Übersicht`, `Profile`, `RULER`, `Reasoning`, `Säulen`, `One-Shot`, `Gepaart`) gegliedert, mit Modell-Sichtbarkeits-Toggle-Leiste sowie innerem Plot-Zoom/Pan bei fest sichtbaren Achsen und live skalierenden Achsenwerten.
- **Desktop-App UI-Verbesserungen**: Persistierte Spaltenbreiten (`OverviewColumnWidths`), verbesserte DataGrid-Spaltengripper, Scrollbar-Feinschliff und verfeinerte RULER-/One-Shot-Ansichten.
- **GitHub Public-Release-Infrastruktur**:
  - `.github/workflows/ci.yml` (Windows .NET 10 Full Suite + Ubuntu Cross-Platform Build & Manifest-Validierung)
  - `.github/workflows/formal-verification.yml` (Lean 4.36.0 Proofs, Axiom-Audit mit `0 sorryAx`, C#-Differential-Verifier)
  - `.github/workflows/pages.yml` (automatische Generierung & Deployment des Auswertungs-Dashboards auf GitHub Pages)
  - `.github/workflows/release.yml` (Standalone-Windows-GUI & CLI-Bundles mit `SHA256SUMS.txt`)
  - CLI `compare --archive <dir> --out <dir>` für isolierte CI-/Pages-Exporte sowie Entfernung lokaler Workstation-Pfade aus dem generierten HTML-Report.
  - `.gitattributes` mit einheitlicher LF-Normalisierung für plattformübergreifend identische SHA-256-Manifest-Prüfsummen.

### Geändert & Gehärtet
- `OneShotEvaluator` um vorläufige Artefakt-Persistierung und robustere Fehler-Task-Diagnosen gehärtet.
- `OutputLoopDetector` weiter gegen degenerierte Schleifenmuster verstärkt.

---

## [0.1.7] – 2026-12-17

### Hinzugefügt
- **Per-Pillar-Checkpointing & universelles 5-Pillar-Resume/Augment** (`BenchmarkRunner`, `CampaignRunner`, `augment-pillar`).
- **Length-Truncation-Retry-Guard** bei abgeschnittenen Modellantworten.
- **Post-Prefill SSE Stream-Stall Watchdog** & automatische AutoTuner-Wiederherstellung bei hängenden Streams.

---

## [0.1.6] – 2026-12-17

### Geändert & Gehärtet
- Alle 5 Säulen (`code_hybrid`, `ruler_ctx`, `bfcl_tools`, `oneshot_repo`, `bidi_perturb`) gegen Score-Sättigung gehärtet und Testabdeckung erweitert.

---

## [0.1.5] – 2026-12-16

### Behoben
- Direktes Mausrad-Zoomen im HTML-Dashboard, Textselektions-Guard beim Drag-Pan sowie vollständige Klick-Großansicht-Abdeckung (Lightbox).

---

## [0.1.4] – 2026-12-16

### Hinzugefügt
- Klick-Großansicht (Lightbox) für Charts & KPIs, X-Y-SVG-Zoom/Pan mit Auto-Reset und UX-Skalierung für 60+ Modelle im HTML-Vergleichsreport.

---

## [0.1.3] – 2026-12-16

### Behoben & Hinzugefügt
- Streaming-Suffix-Loop-Phasen-Reset korrigiert, Drifting-Numeric-Loop-Guard ergänzt sowie `--resume` und `--max-tokens` für `campaign` hinzugefügt.

---

## [0.1.2] – 2026-12-16

### Hinzugefügt
- Laienfreundliche Hover-/Klick-`?`-Erklärungen, vollständiges Glossar-Modal und Noise-/Unsicherheits-Hinweise im HTML-Dashboard.

---

## [0.1.1] – 2026-12-15

### Hinzugefügt & Verbessert
- **One-Shot Studio** in der WPF-App inkl. persistenter spielbarer Artefakte, Retro-Materialisierung via CLI (`compare`) und manueller 4-Achsen-Bewertung ★ (`HumanPreferred` / `Hybrid` / `Auto`).
- Butterfly-Delta-Chart, 5-Säulen-Radar, glatte RULER-/Pareto-Kurven und One-Shot-Showcase im HTML-Dashboard.

---

## [0.1.0] – 2026-12-14

### Hinzugefügt
- Initiales **PandaBench**-Release (MIT-Lizenz):
  - 5 gleichgewichtete Säulen (`code_hybrid`, `ruler_ctx` `32k–512k`, `bfcl_tools`, `oneshot_repo`, `bidi_perturb`).
  - Dual Context-Ceiling Anti-OOM-Schutz (`n_ctx_train` + aktives `n_ctx` + dynamischer HTTP-400/413-Cutoff).
  - Reasoning-Level-Sweeps (`default`, `off`, `minimal`, `low`, `medium`, `high`, `xhigh`) mit Pareto-Frontier & Sweet-Spot-Erkennung.
  - AutoTuner-v5.8.0-Kampagnen-Orchestrierung (`CampaignRunner`).
  - Formale Lean-4-Verifikation (`leanprover/lean4:v4.36.0`, 157 bewiesene Theoreme/Lemmata, 70 auditierte Sätze mit `0 sorryAx`) und bit-identisches C#-Differential-Testing.
  - WPF-Desktop-App (`PandaBench.App`), Cross-Platform-CLI (`PandaBench.Cli`) und automatisierte Test-Suite (`PandaBench.Tests`).
