# Changelog

Alle nennenswerten Änderungen an **PandaBench** werden in dieser Datei dokumentiert.
Das Format orientiert sich an [Keep a Changelog](https://keepachangelog.com/de/1.1.0/) und semantischer Versionierung.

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
