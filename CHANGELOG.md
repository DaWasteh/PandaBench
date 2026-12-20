# Changelog

Alle nennenswerten Änderungen an **PandaBench** werden in dieser Datei dokumentiert.
Das Format orientiert sich an [Keep a Changelog](https://keepachangelog.com/de/1.1.0/) und semantischer Versionierung.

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
