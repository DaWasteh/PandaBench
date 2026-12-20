# PandaBench — Wissenschaftliche Methodik & Formale Spezifikation (`pandabench-v1`)

> **Version:** `0.1.9` · **Lizenz:** [MIT](../LICENSE) · **Suite:** `pandabench-v1` (`94` Full Tasks / `40` Quick Tasks)

Dieses Dokument beschreibt die mathematische Bewertung, die Kontext-Schutzmechanismen, die Reasoning-Pareto-Analytik, die statistische Signifikanzprüfung sowie die formale Lean-4-Verifikation von **PandaBench**.

---

## 1. Grundprinzipien & Deterministische Festkomma-Arithmetik

Um Rundungsdrift über Plattformen, Kulturen (`de-DE` vs. `en-US`) und IEEE-754-Fließkommapfade hinweg vollständig auszuschließen, rechnet PandaBench (`PandaBench.Core.FixedPointStats` & `ScoringKernel`) intern ausschließlich in **ganzzahligen Basis-Punkten (bps)** mit Skala **`10000` (`1.0000 = 100.00 %`)**:

$$\text{Clamp01Bps}(x) = \min\big(10000,\; \max(0,\; x)\big)$$

Alle Quotienten nutzen **exaktes Banker's Rounding (`RoundDivToEven`)**:
- Vorzeichenbereinigte Betragsdivision $|a| = q \cdot d + r$ ($0 \le r < d$).
- Ist $2r < d \implies q$; $2r > d \implies q + 1$; $2r = d \implies q$, falls $q$ gerade ist, sonst $q + 1$ (*round half to even*).
- Division durch $0$ liefert definiert $0$.

Dadurch stimmen C#-Auswertung (`BigInteger` / `Int128`) und die formalisierte Lean-4-Spezifikation (`verification/`) **bit-identisch** überein.

---

## 2. Composite-Metriken: Harmonisches vs. Arithmetisches Mittel

Die Suite `pandabench-v1` gewichtet die fünf Säulen **`code_hybrid`**, **`ruler_ctx`**, **`bfcl_tools`**, **`oneshot_repo`** und **`bidi_perturb`** exakt **1 : 1 : 1 : 1 : 1** (je `0.20`).

### Harmonischer Composite Index (`HarmonicCompositeBps`)
Für $K$ geklammerte Säulenwerte $p_1, \dots, p_K \in [0, 10000]$ gilt:
- Ist irgendein $p_i \le 0$, so ist `HarmonicCompositeBps = 0` (Totalausfall in einer Säule kann nicht durch Bestnoten in einer anderen verdeckt werden).
- Sonst über exakte ganzzahlige Hauptnenner-Arithmetik ($P = \prod_{i=1}^K p_i$):

$$\text{HarmonicCompositeBps} = \text{Clamp01Bps}\!\left(\text{RoundDivToEven}\!\left(K \cdot P,\; \sum_{i=1}^K \frac{P}{p_i}\right)\right)$$

### Arithmetischer Composite Index (`ArithmeticCompositeBps`)

$$\text{ArithmeticCompositeBps} = \text{RoundDivToEven}\!\left(\sum_{i=1}^K p_i,\; K\right)$$

**Offizielle Leaderboard-Qualifikation (`IsOfficialLive`)**: Nur vollständige Nicht-Import-Läufe (`!IsHistoricalImport && IsComplete`) qualifizieren sich für das offizielle Gesamtranking.

---

## 3. Die 5 Säulen im Detail

### 3.1 `code_hybrid` (`16` Full / `6` Quick)
Prüft echte Kompilier-, Ausführungs- und Patch-Fähigkeit über **Python**, **JavaScript (Node)**, **C# (.NET 10)**, **Rust (`rustc`)** und **MSVC C++20 (`cl`)**.

- **Schwierigkeits-Gewichte**: `T1 = 100`, `T2 = 150`, `T3 = 200`, `T4 = 250`.
- **Editing-Mechanik**: Edit-Tasks nutzen Aider-kompatible `SEARCH/REPLACE`-Blöcke bzw. Whole-File-Replacement (`ApplySearchReplaceOrWholeFile`).
- **2-Versuchs-Regel & Teillösungspunkte**:
  - Alle geheimen Assertions im 1. Versuch bestanden (`PASS_COUNT = P/T`, $P = T$): **`10000` bps**.
  - Reparatur im 2. Versuch nach Diagnose-Feedback: **`8000` bps**.
  - Kompiliert, aber nur $P < T$ Tests bestanden:

$$\text{Score} = \text{RoundDivToEven}(6000 \cdot P,\; T)$$

  - Kompilier-/Syntaxfehler: **`0` bps**.

### 3.2 `ruler_ctx` — Deterministischer Langkontext `32k–1M` (`32` Full / `12` Quick)
Synthetisiert pro Tier & Seed deterministische Langkontext-Prompts (`RulerGenerator` mit `SplitMix64` + `FNV-1a`, `baseSeed = 2026121301`) über 4 komplementäre Aufgabenfamilien:
1. **`MK-NIAH`** (Multi-Key Needle-in-a-Haystack)
2. **`MV-HOP`** (Multi-Variable Referential Hopping)
3. **`FREQ-AGG`** (Häufigkeits-/Aggregations-Zählung über das gesamte Dokument)
4. **`QA-SYNTH`** (Multi-Fakt-Synthese über verteilte Abschnitte)

**8 Kontext-Tiers (Full)** vs. **3 Tiers (Quick)**:
- Full: `32768` (`32k`), `65536` (`64k`), `131072` (`128k`), `262144` (`256k`), `430080` (`420k`), `524288` (`512k`), `786432` (`768k`), `1048576` (`1024k` / `1M`).
- Quick: `32768` (`32k`), `131072` (`128k`), `430080` (`420k`).
- Jede Stufe wird vorab über `/tokenize` (`CalibrateTokensAsync`) unter Berücksichtigung von `4096` Headroom-Tokens und `256` Safety-Margin-Tokens exakt kalibriert.

**Metriken (`ScoringKernel` & `RulerEvaluator`)**:
- **AUCC-8 (`RulerAucc8Bps`)** — logarithmisch-trapezgewichtete Area Under the Context Curve bis `1M` (abwärtskompatibel zu `AUCC-6` / `AUCC-7` für ältere 6-/7-Stufen-Läufe):

$$\text{AUCC-8} = \text{RoundDivToEven}\!\left(100\,c_{32} + 200\,c_{64} + 200\,c_{128} + 171\,c_{256} + 100\,c_{420} + 87\,c_{512} + 100\,c_{768} + 42\,c_{1024},\; 1000\right)$$

- **AUCC-6 (`RulerAucc6Bps`)**: Gewichte `[100, 200, 200, 171, 100, 29] / 800` (formal in Lean 4 bewiesen).
- **AUCC bis `420k` (`RulerAuccUpTo420kBps`)**: Gewichte `[100, 200, 200, 171, 71] / 742`.
- **Working Context `128k+` (`RulerWorking100kPlus8Bps` / `RulerWorking100kPlusBps`)**: Gewichte `[100, 171, 100, 87, 100, 42] / 600` über `(c128..c1024)` bzw. `[100, 171, 100, 29] / 400` über `(c128..c512)`.
- **Effective Context (`EffectiveContextK8` / `EffectiveContextK6`)**: Höchste Stufe $L \in \{32, 64, 128, 256, 420, 512, 768, 1024\}$, bis zu der *alle* Stufen $\le L$ mindestens **`8000` bps (`80.00 %`)** erreichen (sonst `0`).
- **Degradation Knee (`DegradationKneeK8` / `DegradationKneeK6`)**: Erste Stufe $L \in \{64, 128, 256, 420, 512, 768, 1024\}$, bei der der Abfall gegenüber dem 32k-Basiswert $c_{32} - c_L > 1000$ bps (`> 10.00 %`) überschreitet (sonst `0`, kein Knee).

#### Dual Context-Ceiling Anti-OOM Protection
Vor dem Versand einer RULER-Anfrage bestimmt `ServerRuntimeProbe` gemeinsam mit `GgufMetadataInspector`:

$$\text{EffectiveModelMaxContextSize} = \begin{cases} \lfloor \text{ModelTrainContextSize} \cdot \text{RopeScaleFactor} \rfloor & \text{falls } \text{RopeScaling} \neq \text{false} \land \text{RopeScaleFactor} > 1.0 \\ \text{ModelTrainContextSize} & \text{sonst} \end{cases}$$

$$\text{EffectiveTestableContextSize} = \min\big(\text{ContextSize},\; \text{EffectiveModelMaxContextSize}\big)$$

1. Überschreitet eine Stufe (Prompt + `4096` Headroom + `256` Safety Margin) `EffectiveModelMaxContextSize`, wird sie **mit `0` HTTP-Aufrufen** als **`SkippedModelContextLimit`** mit `0` bps gewertet.
2. Überschreitet sie das aktive Server-Kontextfenster (`ContextSize`), wird sie vorab als **`SkippedServerContextLimit`** markiert (Schutz vor VRAM-OOM).
3. **Dynamischer HTTP-400/413-Cutoff**: Meldet das Backend während der Ausführung `exceed_context_size_error` (`IsContextExceededException`), brechen diese Stufe sowie alle größeren Tiers sofort sauber mit **`SkippedServerContextLimit`** ab.

### 3.3 `bfcl_tools` — Tool-Calling & Stateful Sandboxes (`24` Full / `8` Quick)
Bewertet strukturierte Funktionsaufrufe über **4 Domänen** (`CloudClusterOps`, `TreasuryLedger`, `SupplyChainErp`, `SmartGridIoT`) und **6 Kategorien (`CAT-1`..`CAT-6`)**:

- **`CAT-1` / `CAT-2`**: Verschachtelte JSON-Schema-Validierung und disambiguierte Parameterextraktion.
- **`CAT-3` (Parallel Calls)**: Reihenfolgeunabhängiges $O(k^3)$ **Ungarisches Bipartites Matching** (`ScoreSingleCallMatchBps`) mit F1-artiger Item-Formel:

$$\text{ScoreBfclParallelItem} = \text{Clamp01Bps}\!\left(\text{RoundDivToEven}\!\left(2 \cdot \text{matchedSumBps},\; \text{expected} + \text{actual}\right)\right)$$

- **`CAT-4` (Abstention Hard Gate)**: Wenn ein Tool gar nicht oder nur unvollständig ausführbar ist, erzwingt `ScoreBfclAbstention` ein striktes Null-Call-Gate — jeder fälschlich abgesetzte Tool-Call erzwingt **`0` bps**; saubere Ablehnung ohne Tool-Call erzwingt **`10000` bps**.
- **`CAT-5` / `CAT-6` (Stateful Chaining & Transient Error Recovery)**: Kombination aus Sandbox-Endzustand und AST-Validität; kritische Invarianten-Verletzung deckelt die Punktzahl hart auf **`3500` bps** (`ScoreBfclStatefulItem`).

### 3.4 `oneshot_repo` (`6` Full / `6` Quick)
Bewertet alle 6 Original-Generierungen (`OS-01`..`OS-06`) durch automatisierte End-to-End-Ausführung **plus** persistente spielbare Artefakte & manuelle visuelle Qualitätsbewertung (`OneShotArtifactStore`):
- **Live-Headless-Browser via Chrome/Edge CDP (`HeadlessBrowserVerifier`)**: Prüft DOM, Layout-Overflow, `prefers-reduced-motion`, interaktive Klick-/Tastaturzustände, `0` unerwartete externe Netzwerkanfragen, Laufzeitfehlerfreiheit und erfasst ein `1280×720` **`preview.png`** Vorschaubild.
- **Native Compiler-Prüfung & Startskripte**: z. B. `OS-05` unter **MSVC `cl /std:c++20`** inkl. persistentem `skategame.cpp`, `skategame.exe` & `compile_and_run.bat`; Multi-File ES-Module (`OS-06`) mit `start_pandalight_server.bat` / integriertem `LocalStaticHttpServer`.
- **Hartes Gate & Negative Constraints (`ScoreOneShotItem`)**:
  - Kompilierungs-/Grundstruktur-Fehler $\implies$ **`0` bps**.
  - Verstoß gegen negative Vorgaben (z. B. >2 Timer in `OS-02` statt Physik-Loop, Buzzwords in `OS-03`, verbotene C++-Header in `OS-05`) deckelt auf maximal **`2500` bps**.
- **Manuelle 4-Achsen-Bewertung ★ (`manual_reviews.json`)**:
  - Nach realem Testen (Browser / EXE) bewertet der Nutzer `Optik`, `Funktionalität`, `Kreativität` und `Prompt-Treue` (`0..10`, $\text{OverallScoreBps} = \text{RoundDivToEven}((\sum x_i) \cdot 1000, 4)$).
  - Neben rein automatischen Scores (`Auto`) werden **`HumanPreferredPillarScoreBps`** (manuelle Note wo vorhanden, sonst Auto) sowie **`HybridPillarScoreBps`** (`50:50`-Mischung) umschaltbar ausgewiesen.

### 3.5 `bidi_perturb` — Bidirectional Question-Flipping & Counterfactual Perturbation (`16` Full / `8` Quick)
Prüft über **16 deterministische Reasoning-Quartets** (`64` Prompts Full / `32` Quick über `EXEC-TRACE`, `SAT-CSP`, `SCM-DIAG`, `ALGO-INV` × `T1..T4` in gemischten, isolierten Einzelturn-Chats), ob ein Modell kohärent schließt statt Vorwärts-Heuristiken auswendig zu lernen:
- **`Q_fwd`** (*Forward Deduction*): reguläre Vorwärtsableitung $Q_{\text{fwd}} \mapsto y$.
- **`Q_inv`** (*Question-Flipping / Abduction*): eindeutige Rückwärtsabduktion $Q_{\text{inv}}(y) \mapsto x$.
- **`Q_cf`** (*Load-Bearing Counterfactual*): Intervention am Mechanismus mit garantiert anderem Ergebnis $y' \neq y$.
- **`Q_iso`** (*Meaning-Preserving Invariance*): Umbenennung + De-Morgan/Reordering + balancierte irrelevante Decoys mit identischem Zielwert $y$.

**Kanonisches Vorwärts-Gate (`ScoreQuartetItem`)**:

$$\text{ScoreQuartetItem}(f, v, c, s) = \begin{cases} 0 & \text{falls } \neg f \\ 2000 + 3000\,\mathbb{I}[v] + 3000\,\mathbb{I}[c] + 2000\,\mathbb{I}[s] & \text{sonst} \end{cases}$$

Dadurch erhalten reine Rate-Flips oder zufällige Rückwärts-Treffer bei gescheiterter Vorwärts-Aufgabe strikt `0` bps. Zusätzlich werden bedingte Diagnoseraten (`CanonicalForwardBps`, `CondBidirectionalBps`, *Cond. True Flip-Rate* `CondFlipSensitivityBps`, `CondInvarianceBps`, *Cond. False-Flip Rate* `CondFalseFlipRateBps`) sowie deren unkonditionale Grounded-Gegenstücke separat ausgewiesen.

---

## 4. Reasoning-Level Sweeps & Pareto-Effizienz

`PandaBench.Core` unterstützt 7 explizite Reasoning-Stufen (`ReasoningLevel`):
`default`, `off`, `minimal`, `low`, `medium`, `high`, `xhigh` (optional plus `--reasoning-budget <int>`).

`ReasoningAnalyticsCalculator` & `ComparisonReport.BuildReasoningScalingCohorts` aggregieren pro Kohorte (`Model + Quant + Backend + KV`) über alle gemessenen Reasoning-Levels:
- **`MeanThinkingTokensPerItem`**, **`TruncatedInThinkingCount`**, **`HarmonicScorePer1kThinkingTokens`** und **`ScoreGainPer1kThinkingTokens`** relativ zur niedrigsten gemessenen Reasoning-Stufe (bevorzugt `off`).
- **Pareto-Frontier**: Eine Stufe ist Pareto-optimal, wenn keine andere Stufe desselben Modells gleichzeitig einen höheren `Harmonic`-Score *und* geringere oder gleiche Thinking-Tokens benötigt (bei strenger Verbesserung in mindestens einer der beiden Achsen).
- **Empfohlener Sweet-Spot (`IsRecommendedSweetSpot`)**: Diejenige Pareto-optimale Stufe innerhalb von **`200` bps (`2.00 %`)** unterhalb des maximalen Pareto-Harmonic-Scores mit dem **geringsten Thinking-Token-Aufwand**.

---

## 5. AutoTuner v5.8.0 Kampagnen & Abwärts-Kontext-Cap

Für matrixbasierte Vergleiche (`Models × Runtimes × KV-Cache × Reasoning-Levels`) steuert `CampaignRunner`:
1. Optionales Abwärts-Clamping über `--max-ctx-cap` (`ComputeDownwardOnlyContextPatch`): Ein größerer Kontext (z. B. `524288`) wird auf das VRAM-Limit (z. B. `430080` / `420k`) begrenzt, während kleinere Kontexte (z. B. `262144`) **niemals nach oben** überschrieben werden. Bei Parallel-KV-Konfigurationen (`kv_unified`) wird `effective_ctx_per_slot` aus `status.launch` berücksichtigt.
2. Manueller Server-Schutz (`managed_by = "manual"` / `409 manual_server_protected`) mit explizitem `--force-stop`, `runtime_id`-Matching (`ResolveRuntimeIdForModel`) vor Generic-Backend-Fallbacks, und automatischer Rücksetzung geänderter Modell-Einstellungen nach `--stop-when-done` im 30s-Cleanup-Fenster (`ResetModelSettingsAfterSweep`), sofern `--no-reset` nicht aktiv ist.

---

## 6. Statistische Inferenz & Konfidenzintervalle

Alle Vergleichsberichte (`ComparisonReport.ComputePairedComparison`, CLI `stats-compare`, HTML-Bericht) verwenden exakt definierte nichtparametrische Verfahren aus `FixedPointStats`:

1. **Wilson-95%-Konfidenzintervall (`Wilson95Bps`)**:
   Exaktes binomiales Intervall mit $z = 1.96 = \frac{49}{25}$ in Basis-Punkten $[0, 10000]$ via ganzzahligem Quadratwurzel-Floor (`IsqrtFloor`).
2. **Unbiased `pass@k` (`PassAtKBps`)**:
   $1 - \frac{\binom{n-c}{k}}{\binom{n}{k}}$ über exakt gekürzte fallende Produkte (`FallingProd`) und `RoundDivToEven`.
3. **Deskriptive Maße (`DescriptiveStatsSummary`)**:
   `Min`, `Max`, `Mean`, `Median`, unverzerrte Stichproben-Standardabweichung (`SampleStdDevBps`, Nenner $n - 1$) und `SEM`.
4. **Cliff's Delta (`CliffsDeltaBps`)**:
   $$\delta = \frac{\#(x_i > y_j) - \#(x_i < y_j)}{|X|\cdot |Y|} \in [-10000,\; 10000]\text{ bps}$$
   Klassifikation (`InterpretCliffsDelta`): `< 1470` *negligible*, `< 3300` *small*, `< 4740` *medium*, $\ge 4740$ *large*.
5. **Exakter gepaarter Sign- / McNemar-Test (`ExactPairedSignPValueBps`)**:
   Über diskordante Paare $(a, b)$ mit $n = a + b$, $k = \min(a, b)$:

   $$p = \min\!\left(10000,\; \text{RoundDivToEven}\!\left(10000 \cdot 2 \sum_{i=0}^{k} \binom{n}{i},\; 2^n\right)\right)$$

6. **Holm-Bonferroni-Korrektur (`HolmBonferroniBps`)**:
   Schrittweise Step-down-Adjustierung der 5 Pillar-$p$-Werte zur Kontrolle der Family-Wise Error Rate.
7. **Deterministisches Gepaartes Bootstrap-95%-CI (`PairedBootstrapMeanDiff95Bps`)**:
   `2000` Resamples mit deterministischem `SplitMix64` (`seed = 20261213`), geordnete Quantilindizes via `RoundDivToEven(25 * (iterations - 1), 1000)`.

---

## 7. Formale Verifikation in Lean 4

Unter `verification/` (`leanprover/lean4:v4.36.0`) existiert eine vollständige formale Referenzspezifikation mit **157 bewiesenen Theoremen und Lemmata**:
- `FixedPoint.lean` (46 Sätze/Lemmata)
- `PillarScoring.lean` (47 Sätze/Lemmata)
- `Statistics.lean` (48 Sätze/Lemmata)
- `CompositeIndex.lean` (16 Sätze/Lemmata)

Das Audit-Modul `Tests/AxiomAudit.lean` verifiziert **`70`** exportierte Sätze ohne `sorryAx` (ausschließlich Standard-Lean-Axiome). Über `pandabench export-verification-suite --out <dir>` und `verification\.lake\build\bin\pandabench-verify.exe --dir <dir>` lässt sich die bit-genaue Parität zwischen C#-Laufzeit und Lean-4-Referenz jederzeit belegen.
