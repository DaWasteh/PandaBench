# Contributing to PandaBench

Vielen Dank für dein Interesse an **PandaBench**! Beiträge zu Code, Benchmark-Tasks, formalen Lean-4-Beweisen, Dokumentation und reproduzierbaren Modell-Läufen sind herzlich willkommen.

---

## Arten von Beiträgen

- **Benchmark-Ergebnisse (`archive/pandabench-v1/`)**: Offizielle, vollständige (`isComplete: true`, `isOfficialComparable: true`) JSON-Archivdateien aus eigenen Läufen einreichen, damit das [Live-Auswertungsdashboard](https://dawasteh.github.io/PandaBench/) wächst.
- **Core / CLI / WPF-App**: Bugfixes, Backend-Kompatibilität (`llama.cpp`, AutoTuner, OpenAI-kompatible Server), Visualisierungen im HTML-Dashboard oder der Desktop-UI.
- **Formale Verifikation (`verification/`)**: Erweiterung der Lean-4-Beweise (`0 sorryAx`, ausschließlich Standard-Lean-Axiome).
- **Dokumentation**: Methodik-Erklärungen, Beispiele, Plattformhinweise.

---

## Entwicklungsumgebung & lokale Prüfungen

### Voraussetzungen
- **.NET 10 SDK** (`global.json`: `10.0.x`)
- Für vollständige `code_hybrid`- & `oneshot_repo`-Tests: `python`, `node`, `dotnet`, `rustc`, MSVC C++20 (`cl`), Chrome/Edge
- Optional für formale Verifikation: `elan` + Lean `v4.36.0` (automatisch über `verification/lean-toolchain`)

### Pflicht-Checks vor jedem Pull Request

```powershell
# 1. Clean Release-Build (0 Warnungen, 0 Fehler)
dotnet build PandaBench.slnx -c Release --no-incremental

# 2. Manifest-, SHA-256- & Toolchain-Prüfung
dotnet run --project src/PandaBench.Cli -c Release -- validate

# 3. Vollständige automatisierte Testsuite (12 Sektionen)
dotnet run --project src/PandaBench.Tests -c Release

# 4. Öffentliches Auswertungs-HTML testen
dotnet run --project src/PandaBench.Cli -c Release -- compare --archive archive --no-materialize --out public
```

Bei Änderungen an `verification/` oder `ScoringKernel.cs` / `FixedPointStats.cs` zusätzlich:

```powershell
cd verification
lake build
lake env lean Tests/AxiomAudit.lean
cd ..
dotnet run --project src/PandaBench.Cli -c Release -- export-verification-suite --out artifacts/verification-cases
verification\.lake\build\bin\pandabench-verify.exe --dir artifacts/verification-cases
```

---

## Benchmark-Läufe zum öffentlichen Dashboard beitragen

1. Führe einen vollständigen offiziellen Lauf (`--profile full`) aus.
2. Kopiere die erzeugte JSON-Datei aus `%LOCALAPPDATA%\PandaBench\BenchmarkArchive\pandabench-v1\` in `archive/pandabench-v1/`.
3. **Optional (empfohlen für Live-One-Shot-Vorschauen)**: Kopiere die web-fähigen One-Shot-Dateien (`index.html`, `preview.png`, CSS/JS-Assets und `skategame.cpp` – ohne `.exe`/`.bat`/`compile_log.txt`) aus `%LOCALAPPDATA%\PandaBench\Runs\<runId>\oneshot\` nach `archive/runs/<runId>/oneshot/`. `pandabench compare --archive archive --out public` bündelt diese automatisch für GitHub Pages.
4. **Datenschutz-Check**: Setze `"runDirectory": ""` in der kopierten JSON-Datei, sodass keine lokalen Benutzerpfade (`C:\Users\...`) im Repository landen.
5. Prüfe die Generierung lokal mit:
   ```powershell
   dotnet run --project src/PandaBench.Cli -c Release -- compare --archive archive --no-materialize --out public
   ```
6. Öffne einen Pull Request mit kurzen Angaben zu Hardware, Engine-Version (`llama.cpp`-Commit), Quantisierung und Reasoning-Einstellung.

---

## Konventionen

- **Zeilenenden**: LF für alle Quell-, JSON-, Markdown-, Lean- und YAML-Dateien (durch `.gitattributes` erzwungen, damit Byte-SHA-256-Hashes über Windows/Linux identisch bleiben); CRLF nur für `.bat` / `.vbs`.
- **Commits**: Conventional Commits (`feat: ...`, `fix: ...`, `docs: ...`, `ci: ...`, `refactor: ...`).
- **Lizenz**: Alle Beiträge stehen unter der [MIT-Lizenz](LICENSE).
