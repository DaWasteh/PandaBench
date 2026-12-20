<p align="center">
  <img src="src/assets/PandaBench.png" alt="PandaBench Logo" width="120" />
</p>

<h1 align="center">PandaBench</h1>

<p align="center">
  <strong>Wissenschaftliche Multi-Pillar-Benchmark-Suite für lokale LLMs (OpenAI-kompatibel / <code>llama-server</code> / AutoTuner v5.8.0)</strong>
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-emerald.svg" alt="License: MIT" /></a>
  <a href="https://github.com/DaWasteh/PandaBench/actions/workflows/ci.yml"><img src="https://github.com/DaWasteh/PandaBench/actions/workflows/ci.yml/badge.svg" alt="CI" /></a>
  <a href="https://github.com/DaWasteh/PandaBench/actions/workflows/formal-verification.yml"><img src="https://github.com/DaWasteh/PandaBench/actions/workflows/formal-verification.yml/badge.svg" alt="Formal Verification (Lean 4)" /></a>
  <a href="https://github.com/DaWasteh/PandaBench/actions/workflows/pages.yml"><img src="https://github.com/DaWasteh/PandaBench/actions/workflows/pages.yml/badge.svg" alt="Comparison Page" /></a>
  <a href="https://github.com/DaWasteh/PandaBench/releases/latest"><img src="https://img.shields.io/github/v/release/DaWasteh/PandaBench?color=blue" alt="Latest Release" /></a>
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4" alt=".NET 10" />
  <img src="https://img.shields.io/badge/Formal_Verification-Lean_4.36-blue" alt="Lean 4.36" />
  <img src="https://img.shields.io/badge/Suite-pandabench--v1_(94_Tasks)-teal" alt="pandabench-v1" />
</p>

<p align="center">
  🌐 <strong>Live-Auswertungsdashboard (GitHub Pages):</strong>
  <a href="https://dawasteh.github.io/PandaBench/">https://dawasteh.github.io/PandaBench/</a>
  &nbsp;·&nbsp;
  📦 <strong>Windows Standalone Download:</strong>
  <a href="https://github.com/DaWasteh/PandaBench/releases/latest">Latest Release</a>
</p>

---

## Überblick

**PandaBench v0.1.9** misst die reale Engineering-, Langkontext- (`32k–1M`), Tool-Calling-, One-Shot-Repo- sowie Bidirektionale &amp; Perturbations-Reasoning-Qualität lokaler Sprachmodelle (z. B. über `llama.cpp` / `llama-server` oder AutoTuner v5.8.0) mit **deterministischer Seed-Kontrolle**, **Dual Context-Ceiling Anti-OOM-Schutz**, **One-Shot Studio mit spielbaren Artefakten &amp; manueller Bewertung ★**, **Tab-basiertem HTML-Dashboard mit Modell-Toggles, innerem Plot-Zoom/Pan, Klick-Großansicht (Lightbox) &amp; laienfreundlichen `?`-Erklärungen**, **Reasoning-Level-Sweeps &amp; Pareto-Analytik** sowie **formal in Lean 4 verifizierter Basis-Punkt-Mathematik (bps)**.

### Orthogonalität zum [`SuperCalc Sicherheitsbenchmark`](https://github.com/DaWasteh/SuperCalc-Sicherheitsbenchmark)

PandaBench ist bewusst **orthogonal** zum *[SuperCalc Sicherheitsbenchmark](https://github.com/DaWasteh/SuperCalc-Sicherheitsbenchmark)* konzipiert:

| Dimension | `SuperCalc Sicherheitsbenchmark` | `PandaBench (pandabench-v1)` |
| :--- | :--- | :--- |
| **Fokus** | C++20 Static-Analysis, Vulnerability-Detection &amp; Code-Security-Audit inkl. Run-3 Truth-Audit | Schreibende Polyglot-Coding-, Langkontext-, Tool-Calling-, One-Shot- &amp; Bidi-Reasoning-Leistung |
| **Aufgabenklassen** | Statische Schwachstellenanalyse in C++20-Codebases, Vulnerability-Audits &amp; Run-3 Truth-Audit (False-Positive-/Halluzinations-Prüfung) | Multi-Language Code Hybrid, RULER 32k–1M, BFCL Tool-Calling, One-Shot Repos, Bidi &amp; Perturbation |
| **Kontexttiefe** | Fokussierte C++20-Audit- &amp; Vulnerability-Codebases (Code-Reading &amp; Sicherheitsanalyse) | Langkontext-Stresstest von **32k bis 1M** Tokens mit kalibriertem Token-Budget |
| **Auswertung** | Vulnerability-Detection-, False-Positive- &amp; Run-3-Truth-Audit-Metriken | Deterministische Ausführungs-Orakel, CDP-Headless-Browser, MSVC, Fwd-gegatete Quartets, Lean-4-bps-Statistik |

Beide Suites ergänzen sich direkt: Während *SuperCalc* tiefgehende C++20-Static-Analysis- und Vulnerability-Detection-Qualität inkl. Run-3 Truth-Audit abprüft, quantifiziert *PandaBench* die breite schreibende Engineering-, Tool-Calling-, Langkontext- und bidirektionale Logikkonsistenz bis an das physikalische Kontext- und VRAM-Limit.

---

## Die 5 gleichgewichteten Säulen (`1 : 1 : 1 : 1 : 1` / je `0.20`)

Die Gesamtwertung (`CompositeHarmonicBps`) bildet das **harmonische Mittel** über alle 5 Pillars (je Gewicht `0.20`, zusätzlich wird das arithmetische Mittel `CompositeArithmeticBps` ausgewiesen). Dadurch verhindert ein starker Einzelwert, dass ein Totalausfall in einem anderen Bereich kaschiert wird.

| Pillar | Full (`94`) | Quick (`40`) | Inhalt & Verifikation |
| :--- | :---: | :---: | :--- |
| **`code_hybrid`** | 16 | 6 | Polyglottes Coding & Patching über **Python**, **JavaScript (Node)**, **C# (.NET 10)**, **Rust** und **MSVC C++20**. Gewichtete Schwierigkeitsstufen (`T1=100`, `T2=150`, `T3=200`, `T4=250`), Aider-`SEARCH/REPLACE`-Editing, 2-Versuchs-Regeneration (`10000` bps bei Versuch 1, `8000` bps bei Versuch 2, partiell kompiliert `6000 × passed / total`). |
| **`ruler_ctx`** | 32 | 12 | Deterministischer Langkontext-Benchmark (`SplitMix64` + `FNV-1a`) über 4 Task-Typen (**`MK-NIAH`**, **`MV-HOP`**, **`FREQ-AGG`**, **`QA-SYNTH`**) und 8 Stufen (**`32k`**, **`64k`**, **`128k`**, **`256k`**, **`420k`**, **`512k`**, **`768k`**, **`1M`**; Quick: `32k`, `128k`, `420k`). Kalibriert gegen `/tokenize` mit `4096` Headroom- und `256` Safety-Margin-Tokens. Auswertet `AUCC-8`/`AUCC-6`, `EffectiveContextK` (`≥ 80%`) und `DegradationKneeK`. |
| **`bfcl_tools`** | 24 | 8 | Agentic Tool-Calling über 6 Kategorien (**`CAT-1`..`CAT-6`**) und 4 deterministische In-Memory-Sandboxes (**`CloudClusterOps`**, **`TreasuryLedger`**, **`SupplyChainErp`**, **`SmartGridIoT`**). Exaktes $O(k^3)$ **Ungarisches Matching** bei Parallelausführung (`CAT-3`), Null-Call-Hard-Gate bei Abstention (`CAT-4`) sowie Invarianten-Deckel (`3500` bps) bei State/Recovery-Ketten (`CAT-5`/`CAT-6`). |
| **`oneshot_repo`** | 6 | 6 | Alle 6 komplexen Original-One-Shot-Artefakte (`OS-01`..`OS-06`: Web-App, Rube-Goldberg, 12-Slide-Keynote, Asteroids, C++20 3D Skate, PandaLight RPG) laufen in Full **und** Quick. Dauerhafte Speicherung spielbarer Dateien + `preview.png` unter `Runs/<id>/oneshot/`, One-Shot Studio & **manuelle 4-Achsen-Bewertung ★** (`HumanPreferred` / `Hybrid` / `Auto`), plus Headless Chrome/Edge CDP & MSVC C++20 Gates (`2500` bps Cap bei Negative-Constraint-Verstößen). |
| **`bidi_perturb`** | 16 | 8 | **Bidirektionales Question-Flipping & Perturbations-Robustheit**: `16` deterministische Quartets (`64` isolierte Prompts Full / `32` Quick in deterministisch gemischter Einzelturn-Reihenfolge) über `EXEC-TRACE`, `SAT-CSP`, `SCM-DIAG` und `ALGO-INV`. Misst mit kanonischem `fwdPass`-Gate (`2000 + 3000·inv + 3000·cf + 2000·iso` bps, `0` bei `!fwdPass`) Vorwärts- vs. Rückwärts-Abduktion (`Cond. Bidi`), lasttragende Counterfactual-Sensitivität (*Cond. True Flip-Rate*) sowie bedeutungserhaltende Invarianz (*Cond. False-Flip Rate*). |

---

## Dual Context-Ceiling Anti-OOM Protection

Ein häufiger Fehler bei lokalen LLM-Benchmarks sind Server-Crashes (OOM) oder unbrauchbare RoPE-Extrapolationen jenseits des trainierten Kontextfensters. PandaBench erzwingt vor **jeder** RULER-Stufe ein zweistufiges, konservatives Kontext-Limit (`ServerRuntimeProbe` + `GgufMetadataInspector` + `RulerEvaluator`):

$$\text{EffectiveTestableContextSize} = \min\Big(\text{ActiveServerContextSize},\; \text{EffectiveModelMaxContextSize}\Big)$$

1. **Trainiertes Modell-Limit (`n_ctx_train`)**: Gelesen aus GGUF-Metadaten / `/props` / `/v1/models` bzw. AutoTuner (`NCtxTrain`, inklusive RoPE-Skalierungsfaktor `ModelTrainContextSize * RopeScaleFactor`, sofern `RopeScaling != false && RopeScaleFactor > 1.0`). Liegt eine RULER-Stufe (Prompt + `4096` Headroom + `256` Safety Margin) darüber, wird sie **ohne einzigen HTTP-Request** sauber als `SkippedModelContextLimit` markiert.
2. **Aktives Server-/VRAM-Limit (`n_ctx`)**: Überschreitet der Bedarf das aktuelle Server-Kontextfenster, wird die Stufe vorab als `SkippedServerContextLimit` übersprungen (keine OOM-Risiken).
3. **Dynamischer HTTP-400/413-Cutoff**: Meldet ein Server trotz Vorabprüfung `exceed_context_size_error`, markiert PandaBench diese sowie alle noch größeren Tiers derselben Anfragekette sofort als `SkippedServerContextLimit`, ohne größere Stufen unnötig anzufragen.

---

## Reasoning-Level Testing, Sweeps & Pareto-Effizienz

PandaBench unterstützt die vollständige Steuerung von Reasoning-/Thinking-Modi über OpenAI-kompatible Chat-Endpunkte:

- **7 diskrete Levels (`ReasoningLevel`)**: `default`, `off`, `minimal`, `low`, `medium`, `high`, `xhigh` sowie optionales Token-Budget (`--reasoning-budget <tokens>`).
- **Saubere Wire-Protokoll-Steuerung**: `off` setzt explizit `enable_thinking: false` (plus Reasoning-Suppression-Payload), `minimal`..`xhigh` senden `reasoning_effort` und `chat_template_kwargs` mit automatischem HTTP-400/422-Fallback auf Standard-Requests, falls ein Backend bestimmte Keys nicht kennt.
- **Reasoning-Sweeps (`--reasoning-sweep`)**: Vergleicht dasselbe Modell & denselben Seed systematisch über mehrere Denk-Stufen hinweg (`BenchmarkRunner.RunReasoningSweepAsync`).
- **Pareto-Effizienz & Sweet-Spot-Erkennung (`ReasoningAnalyticsCalculator` & `ComparisonReport.BuildReasoningScalingCohorts`)**:
  - Misst `MeanThinkingTokensPerItem`, `HarmonicScorePer1kThinkingTokens`, `ScoreGainPer1kThinkingTokens` vs. `off`/`lowest` und `TruncatedInThinkingCount`.
  - Ermittelt automatisch die **Pareto-Frontier** (höchster Harmonic Score bei geringstem Thinking-Token-Verbrauch) sowie den **`RecommendedSweetSpot`** (diejenige Pareto-optimale Stufe innerhalb von **`200 bps` (`2.00 %`)** des maximalen Pareto-Harmonic-Scores mit den geringsten Thinking-Tokens).

---

## AutoTuner v5.8.0 Kampagnen-Orchestrierung

Mit `pandabench campaign` (oder über die Desktop-UI) steuert PandaBench lokale **[AutoTuner](https://github.com/DaWasteh/Auto-Tuner) v5.8.0**-Instanzen vollautomatisch über `AutoTunerClient` (`/health`, `/api/v1/models`, `/api/v1/runtimes`, `/api/v1/status`, `/api/v1/models/{id}/settings`, `/api/v1/switch`, `/api/v1/stop`, `/api/v1/lora-adapters`):

- **Mehrdimensionale Matrix**: `Models × Runtimes × KV-Cache Sweep (f16, q8_0, q4_0, …) × Reasoning-Level Sweep (off .. xhigh)`.
- **v5.8.0 Unified-KV, Manual-Server-Schutz & Per-Slot-Kontext**: Respektiert `managed_by = "manual"` (`409 manual_server_protected`, explizites `--force-stop`), unterscheidet `effective_ctx_per_slot` bei `--parallel` / `--kv-unified` (`Auto` / `On` / `Off`), setzt bei `"off"` zusätzlich `reasoning_budget = 0` und prüft beim Aufräumen `runtime_id` sowie `BaselineKnown`.
- **Abwärts-Kontext-Cap (`--max-ctx-cap`)**: `ComputeDownwardOnlyContextPatch` kappt große Kontexte streng **nur nach unten** (z. B. `524288 -> 430080` für VRAM-Schonung bei `420k`), hebt aber kleinere Modell-Konfigurationen (z. B. `262144`) **niemals** künstlich an.
- **Saubere Rücksetzung**: Nach Abschluss des Sweeps stoppt `CampaignRunner` ggf. zuerst gemäß `--stop-when-done` (30s Cleanup-Budget) und stellt anschließend die gespeicherte KV-/Kontext-/Reasoning-Baseline (inkl. `custom1..custom4`-Slots via `PATCH`) wieder her (abschaltbar via `--no-reset`).

---

## Formale Verifikation in Lean 4 (`leanprover/lean4:v4.36.0`)

Alle Kernmetriken in `PandaBench.Core` (`ScoringKernel` & `FixedPointStats`) sind **1:1 bit-identisch** zur formalisierten Festkomma-Spezifikation (`bps`, `10000 = 100.00 %`, exakte `RoundDivToEven`-Banker's-Rounding) in `verification/`:

- **4 formale Module mit 157 bewiesenen Sätzen & Lemmata**:
  - `FixedPoint.lean` (46 Theoreme/Lemmata: `roundDivToEven`, `isqrtFloor`, `wilson95Bps`)
  - `PillarScoring.lean` (47 Theoreme/Lemmata: Code-, RULER-AUCC6-, BFCL-, OneShot- & Quartet-`bidi_perturb`-Invariants)
  - `Statistics.lean` (48 Theoreme/Lemmata: `cliffsDeltaBps`, `exactPairedSignPValueBps`, `holmBonferroniBps`, `pairedBootstrapMeanDiff95Bps`)
  - `CompositeIndex.lean` (16 Theoreme/Lemmata: harmonisches vs. arithmetisches Mittel, Pareto-Schranken)
- **Axiom-Audit (`Tests/AxiomAudit.lean`)**: **`70`** formal auditierte Theoreme mit **`0` `sorryAx`** (ausschließlich Standard-Lean-Axiome).
- **Differential-Testing**: `export-verification-suite` exportiert JSON-Testvektoren gegen den nativen Lean-4-Verifier `verification\.lake\build\bin\pandabench-verify.exe` (`ModelBench.Cli`), sodass C#-Implementierung und Lean-4-Referenz jederzeit gegeneinander geprüft werden können.

---

## Schnellstart (Windows)

### 0. Fertiges Standalone-Release (ohne .NET SDK)

1. Im Bereich **[Releases](https://github.com/DaWasteh/PandaBench/releases/latest)** das Archiv `PandaBench-win-x64-vX.Y.Z.zip` (Desktop-App) oder `PandaBench-cli-win-x64-vX.Y.Z.zip` (CLI) herunterladen.
2. ZIP komplett in einen Ordner entpacken (`PandaBench.App.exe` und `benchmarks\` zusammen lassen) und `PandaBench.App.exe` doppelklicken.

### 1. Aus dem Quellcode bauen & Desktop-App starten

```bat
:: 1. Build (Release) & Vorab-Check über Setup-Skript
setup.bat

:: 2a. Desktop-App direkt starten
start.bat

:: 2b. Oder fensterlos über VBS-Wrapper starten
wscript start.vbs

:: Optional: Lokales Standalone-Release (PandaBench.exe im Projektordner + artifacts\standalone\PandaBench-win-x64\) erzeugen
publish.bat
```

Die Desktop-App (`PandaBench.App.exe`) speichert Benutzerdaten, Läufe und Archive standardmäßig unter `%LOCALAPPDATA%\PandaBench` (konfigurierbar via `PANDABENCH_DATA_ROOT`).

### 2. CLI- & Test-Suite direkt via .NET 10 bauen und prüfen

```powershell
# Release-Build für CLI & Tests
dotnet build src\PandaBench.Cli\PandaBench.Cli.csproj -c Release --no-incremental
dotnet build src\PandaBench.Tests\PandaBench.Tests.csproj -c Release --no-incremental

# Manifest-, SHA-256-, Toolchain- & native 16/16 CodeHybrid-Selbstprüfung
dotnet run --project src\PandaBench.Cli -c Release -- validate --self-test-tasks

# Vollständige automatisierte Testsuite (7 Testsektionen inkl. Lean-4-Differentialtest & Headless CDP)
dotnet run --project src\PandaBench.Tests -c Release
```

---

## CLI-Referenz (`PandaBench CLI v0.1.9`)

Exit-Codes: **`0`** = Erfolg, **`1`** = Laufzeit-/Benchmark-Fehler, **`2`** = Argument-/Verwendungsfehler.

| Befehl | Beschreibung & wichtigste Optionen |
| :--- | :--- |
| **`validate`** | Prüft `suite_manifest.json` (SHA-256), `ToolchainLocator` (`python`, `node`, `dotnet`, `rustc`, `msvc`, `browser`, `lake`, `lean`). Mit **`--self-test-tasks`** werden zusätzlich alle `16/16` `code_hybrid`-Referenzlösungen nativ kompiliert/ausgeführt sowie RULER (`32k..512k`), BFCL-Szenarien und alle `16` `bidi_perturb`-Quartets geprüft. Optional: `--asset-root <dir>`, `--data-root <dir>`. |
| **`models`** | Fragt `--server <url>` (Standard `http://127.0.0.1:1234`, `--api-key <key>`) ab und zeigt Modell-IDs, `n_ctx_train`, aktives Server-`n_ctx`, `EffectiveTestableContextSize` + `ContextLimitReason`, KV-Cache, Backend und aufgelöstes `ReasoningLevel`. |
| **`run`** | Führt Einzel- oder Mehrfachläufe bzw. Reasoning-Sweeps auf `--server <url> --model <id>` aus.<br/>Optionen: `--profile full\|quick\|code\|ruler\|bfcl\|oneshot\|bidi`, `--reasoning-effort default\|off\|minimal\|low\|medium\|high\|xhigh`, `--reasoning-sweep <csv>`, `--reasoning-budget <int>`, `--ruler-tiers 32k,64k,...`, `--repeats <n>`, `--seed <n>`, `--max-tokens <n>`, `--timeout <sec>`, `--api-key <key>`, `--quant <str>`, `--data-root <dir>`. |
| **`autotuner`** | Ermittelt laufende AutoTuner-v5.8.0-Instanz (`--url <url>`, `--token <tok>`) inkl. Version, `managed_by`, `kv_unified`, `effective_ctx_per_slot`, VRAM-Belegung, Modellen (`ContextWindow`, `NCtxTrain`, `ParamsB`) und Runtimes. |
| **`campaign`** | Orchestriert automatisierte AutoTuner-Sweeps.<br/>Optionen: `--autotuner-url <url>`, `--token <tok>`, `--models <id1,id2\|all>`, `--runtimes <rt1,rt2>`, `--kv-sweep default,f16,q8_0,q4_0`, `--reasoning-sweep off,low,medium,high,xhigh`, `--reasoning-budget <int>`, `--max-ctx-cap <tokens>` (z. B. `420k` / `430080`), `--profile full\|quick`, `--repeats <n>`, `--force-restart`, `--no-reset`, `--stop-when-done`, `--force-stop`, `--data-root <dir>`. |
| **`augment-pillar`** | Reicht fehlende oder übersprungene Evaluierungen gezielt für einzelne (`--record <id>`), alle unergänzten abgeschlossenen Läufe (`--all-missing`), gezielte Tasks (`--tasks OS-01,OS-03`) oder übersprungene RULER-Tiers (`--skipped-only`) nach, aktualisiert 5-Pillar-Composite, `run_result.json` / `run_summary.md` sowie `_reports/comparison.*`. |
| **`archive-list`** | Zeigt das Leaderboard aus dem Archiv (`--group-by auto\|model\|reasoning\|kv\|backend\|full`, `--scope official\|complete\|all`, `--aggregate mean\|median\|best\|latest`, `--reasoning <level>`, `--data-root <dir>`). |
| **`stats-compare`** | Vergleicht zwei archivierte Läufe (`--a <recordIdOrPrefix> --b <recordIdOrPrefix>`, `--data-root <dir>`) mit gepaartem Sign-Test, 95-%-Bootstrap-CI, Cliff's Delta, Holm-Bonferroni je Pillar und Thinking-Token-Differenz. |
| **`compare`** | Materialisiert fehlende spielbare One-Shot-Artefakte & Vorschau-Screenshots (sofern nicht `--no-materialize`) und generiert das interaktive offline-fähige HTML-Dashboard (`comparison.html` mit Tab-Navigation, Modell-Toggles, innerem Plot-Zoom/Pan, Hover-Glossar, 5-Säulen-Radar, glatten RULER-/Pareto-Kurven, Butterfly-Delta, One-Shot Showcase & CSV-Export). Optionen: `--group-by ...`, `--no-materialize`, `--archive <dir>`, `--out <dir>`, `--data-root <dir>`. |
| **`export-verification-suite`** | Exportiert deterministische JSON-Prüfvektoren für `pandabench-verify.exe --dir <dir>` via `--out <dir>`. |
| **`seed-demo-archive`** | Erstellt ein isoliertes Demo-Archiv (inkl. `Runs/`-Artefakten) für UI- und Report-Inspektion unter `--data-root <dir>` *(Sicherheits-Guard: verweigert das Repository-Verzeichnis)*. |

---

## Öffentliches Auswertungsdashboard (GitHub Pages)

Das interaktive Auswertungs-HTML wird automatisch über [`.github/workflows/pages.yml`](.github/workflows/pages.yml) aus den archivierten Läufen unter [`archive/pandabench-v1/`](archive/pandabench-v1/) gebaut und unter **<https://dawasteh.github.io/PandaBench/>** veröffentlicht:

```powershell
# Öffentliches Dashboard lokal aus archive/ generieren
dotnet run --project src/PandaBench.Cli -c Release -- compare --archive archive --no-materialize --out public
```

---

## Dokumentation, Changelog & Lizenz

- **Live-Dashboard**: <https://dawasteh.github.io/PandaBench/>
- **Methodik & Mathematik**: [docs/METHODOLOGY.md](docs/METHODOLOGY.md)
- **Änderungshistorie**: [CHANGELOG.md](CHANGELOG.md)
- **Mitwirken & Ergebnisse einreichen**: [CONTRIBUTING.md](CONTRIBUTING.md)
- **Lizenz**: [MIT License](LICENSE) (`Copyright (c) 2026 PandaBench Contributors`)
