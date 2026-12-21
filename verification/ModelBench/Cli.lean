import Lean.Data.Json
import ModelBench.FixedPoint
import ModelBench.PillarScoring
import ModelBench.CompositeIndex
import ModelBench.Statistics

namespace ModelBench.Cli

open Lean (Json)

private def getField (j : Json) (k : String) : Except String Json :=
  j.getObjVal? k

private def getOptionalField (j : Json) (k : String) : Option Json :=
  match j.getObjVal? k with
  | .ok v => if v.isNull then none else some v
  | .error _ => none

private def getFieldAlt (j : Json) (keys : List String) : Except String Json := do
  for k in keys do
    if let some v := getOptionalField j k then
      return v
  throw s!"missing field (tried {keys})"

private def parseDecimalInt (s : String) : Except String Int :=
  match s.trimAscii.toString.toInt? with
  | some n => pure n
  | none => throw s!"invalid integer string '{s}'"

private def parseIntFlexible (v : Json) : Except String Int :=
  match v.getInt? with
  | .ok n => pure n
  | .error _ =>
    match v.getStr? with
    | .ok s => parseDecimalInt s
    | .error err => throw s!"expected integer or integer string: {err}"

private def getStrField (j : Json) (k : String) : Except String String := do
  let v ← getField j k
  v.getStr?

private def getIntField (j : Json) (k : String) : Except String Int := do
  let v ← getField j k
  parseIntFlexible v

private def getIntFieldAlt (j : Json) (keys : List String) : Except String Int := do
  let v ← getFieldAlt j keys
  parseIntFlexible v

private def getNatField (j : Json) (k : String) : Except String Nat := do
  let n ← getIntField j k
  if n < 0 then throw s!"field '{k}' must be non-negative, got {n}"
  else pure n.toNat

private def getNatFieldAlt (j : Json) (keys : List String) : Except String Nat := do
  let n ← getIntFieldAlt j keys
  if n < 0 then throw s!"field in {keys} must be non-negative, got {n}"
  else pure n.toNat

private def getBoolField (j : Json) (k : String) : Except String Bool := do
  let v ← getField j k
  v.getBool?

private def getArrField (j : Json) (k : String) : Except String (Array Json) := do
  let v ← getField j k
  v.getArr?

private def getIntListAlt (j : Json) (keys : List String) : Except String (List Int) := do
  let v ← getFieldAlt j keys
  let arr ← v.getArr?
  let mut out : List Int := []
  for item in arr do
    out := out ++ [← parseIntFlexible item]
  pure out

private def unwrapPayload (root : Json) (keys : List String) : Json :=
  match keys.findSome? (fun k => getOptionalField root k) with
  | some v => v
  | none => root

private def checkEq [BEq α] [ToString α] (label : String) (expected actual : α) : Except String Unit :=
  if expected == actual then pure ()
  else throw s!"mismatch on {label}: C#={expected} vs Lean={actual}"

private def verifyDescriptiveStatsCase (j : Json) : Except String Unit := do
  let vals ← getIntListAlt j ["valuesBps", "values"]
  let stats := summarize vals
  checkEq "count" (← getNatField j "expectedCount") stats.count
  checkEq "minBps" (← getIntField j "expectedMinBps") stats.minBps
  checkEq "maxBps" (← getIntField j "expectedMaxBps") stats.maxBps
  checkEq "meanBps" (← getIntField j "expectedMeanBps") stats.meanBps
  checkEq "medianBps" (← getIntField j "expectedMedianBps") stats.medianBps
  checkEq "sampleStdDevBps" (← getIntField j "expectedSampleStdDevBps") stats.sampleStdDevBps
  checkEq "semBps" (← getIntField j "expectedSemBps") stats.semBps

private def verifyWilson95Case (j : Json) : Except String Unit := do
  let k ← getNatFieldAlt j ["successes", "k"]
  let n ← getNatFieldAlt j ["trials", "n"]
  let (lo, hi) := wilson95Bps k n
  checkEq "lowerBps" (← getIntField j "expectedLowerBps") lo
  checkEq "upperBps" (← getIntField j "expectedUpperBps") hi

private def verifyPassAtKCase (j : Json) : Except String Unit := do
  let n ← getNatField j "n"
  let c ← getNatField j "c"
  let k ← getNatField j "k"
  let actual := passAtKBps n c k
  checkEq "passAtKBps" (← getIntField j "expectedPassAtKBps") actual

private def verifyCliffsDeltaCase (j : Json) : Except String Unit := do
  let xs ← getIntListAlt j ["xsBps", "xs"]
  let ys ← getIntListAlt j ["ysBps", "ys"]
  let expected ← getIntField j "expectedDeltaBps"
  let actual := cliffsDeltaBps xs ys
  checkEq "cliffsDeltaBps" expected actual
  checkEq "cliffsDeltaBps_antisymm" (-expected) (cliffsDeltaBps ys xs)

private def verifyPairedSignCase (j : Json) : Except String Unit := do
  let winsA ← getNatField j "winsA"
  let winsB ← getNatField j "winsB"
  let expected ← getIntField j "expectedPValueBps"
  let actual := exactPairedSignPValueBps winsA winsB
  checkEq "pValueBps" expected actual
  checkEq "pValueBps_symm" expected (exactPairedSignPValueBps winsB winsA)

private def verifyHolmBonferroniCase (j : Json) : Except String Unit := do
  let pVals ← getIntListAlt j ["pValuesBps", "pValues"]
  let expected ← getIntListAlt j ["expectedAdjustedBps", "expectedPValuesBps"]
  let actual := holmBonferroniBps pVals
  checkEq "adjustedLength" expected.length actual.length
  let mut idx : Nat := 0
  for (expV, actV) in expected.zip actual do
    checkEq s!"adjusted[{idx}]" expV actV
    idx := idx + 1

private def verifyCompositeCase (j : Json) : Except String Unit := do
  let pillars ← getIntListAlt j ["pillarScoresBps", "pillars"]
  let arith := arithmeticCompositeBps pillars
  let harm := harmonicCompositeBps pillars
  checkEq "arithmeticCompositeBps" (← getIntField j "expectedArithmeticBps") arith
  checkEq "harmonicCompositeBps" (← getIntField j "expectedHarmonicBps") harm
  if harm > arith then
    throw s!"AM-HM invariant violated: harmonic={harm} > arithmetic={arith}"

private def verifyRulerCtxCase (j : Json) : Except String Unit := do
  let s32 ← getIntField j "score32kBps"
  let s64 ← getIntField j "score64kBps"
  let s128 ← getIntField j "score128kBps"
  checkEq "aucc3Bps" (← getIntField j "expectedAucc3Bps") (rulerAucc3Bps s32 s64 s128)
  checkEq "dropBps" (← getIntField j "expectedDropBps") (rulerDropBps s32 s128)
  checkEq "retentionBps" (← getIntField j "expectedRetentionBps") (rulerRetentionBps s32 s128)
  checkEq "effectiveContextK" (← getNatField j "expectedEffectiveContextK") (effectiveContextK s32 s64 s128)

private def verifyRulerCtx6Case (j : Json) : Except String Unit := do
  let s32 ← getIntField j "score32kBps"
  let s64 ← getIntField j "score64kBps"
  let s128 ← getIntField j "score128kBps"
  let s256 ← getIntField j "score256kBps"
  let s420 ← getIntField j "score420kBps"
  let s512 ← getIntField j "score512kBps"
  checkEq "aucc6Bps" (← getIntField j "expectedAucc6Bps") (rulerAucc6Bps s32 s64 s128 s256 s420 s512)
  checkEq "auccUpTo420kBps" (← getIntField j "expectedAuccUpTo420kBps") (rulerAuccUpTo420kBps s32 s64 s128 s256 s420)
  checkEq "working100kPlusBps" (← getIntField j "expectedWorking100kPlusBps") (rulerWorking100kPlusBps s128 s256 s420 s512)
  checkEq "drop512kBps" (← getIntField j "expectedDrop512kBps") (rulerDropBps s32 s512)
  checkEq "retention512kBps" (← getIntField j "expectedRetention512kBps") (rulerRetentionBps s32 s512)
  checkEq "effectiveContextK6" (← getNatField j "expectedEffectiveContextK6") (effectiveContextK6 s32 s64 s128 s256 s420 s512)
  checkEq "degradationKneeK6" (← getNatField j "expectedDegradationKneeK6") (degradationKneeK6 s32 s64 s128 s256 s420 s512)

private def parseCodeTier (v : Json) : Except String Nat := do
  match v.getInt? with
  | .ok n =>
    if n < 0 then throw s!"tier must be non-negative, got {n}"
    else pure n.toNat
  | .error _ =>
    let s ← v.getStr?
    match s.trimAscii.toString.toUpper with
    | "T1" | "1" => pure 1
    | "T2" | "2" => pure 2
    | "T3" | "3" => pure 3
    | "T4" | "4" => pure 4
    | other => throw s!"unknown code tier '{other}'"

private def verifyCodeHybridSection (cj : Json) : Except String Unit := do
  let itemsArr ← getArrField cj "items"
  let mut weightedPairs : List (Nat × Int) := []
  let mut outcomes : List CodeAttemptOutcome := []
  let mut idx : Nat := 0
  for itemJson in itemsArr do
    let tier ← parseCodeTier (← getField itemJson "tier")
    let compiled ← getBoolField itemJson "compiled"
    let passedTests ← getNatField itemJson "passedTests"
    let totalTests ← getNatField itemJson "totalTests"
    let attemptSolved ← getNatField itemJson "attemptSolved"
    let itemBps := scoreCodeItem compiled passedTests totalTests attemptSolved
    checkEq s!"codeItem[{idx}].itemBps" (← getIntField itemJson "expectedItemBps") itemBps
    let p1 ← match getOptionalField itemJson "passedAttempt1" with
      | some v => v.getBool?
      | none => pure (compiled && passedTests ≥ totalTests && attemptSolved == 1)
    let p2 ← match getOptionalField itemJson "passedAttempt2" with
      | some v => v.getBool?
      | none => pure (compiled && passedTests ≥ totalTests && attemptSolved == 2)
    weightedPairs := weightedPairs ++ [(tier, itemBps)]
    outcomes := outcomes ++ [{ passedAttempt1 := p1, passedAttempt2 := p2 }]
    idx := idx + 1
  checkEq "codePillarBps" (← getIntField cj "expectedPillarBps") (scoreCodePillar weightedPairs)
  checkEq "codePassAt1Bps" (← getIntField cj "expectedPassAt1Bps") (passAt1Bps outcomes)
  checkEq "codePassAt2Bps" (← getIntField cj "expectedPassAt2Bps") (passAt2Bps outcomes)

private def verifyBfclSection (bj : Json) : Except String Unit := do
  let mut checkedAny := false
  if let some abstArrJson := getOptionalField bj "abstentions" then
    let arr ← abstArrJson.getArr?
    let mut idx : Nat := 0
    for aj in arr do
      let actual := scoreBfclAbstention (← getNatField aj "emittedToolCalls") (← getBoolField aj "hasAbstentionText")
      checkEq s!"bfclAbstention[{idx}]" (← getIntField aj "expectedBps") actual
      idx := idx + 1
    checkedAny := true
  if let some parArrJson := getOptionalField bj "parallel" then
    let arr ← parArrJson.getArr?
    let mut idx : Nat := 0
    for pj in arr do
      let actual := scoreBfclParallelItem (← getNatField pj "matchedSumBps")
        (← getNatField pj "expectedCount") (← getNatField pj "actualCount")
      checkEq s!"bfclParallel[{idx}]" (← getIntField pj "expectedBps") actual
      idx := idx + 1
    checkedAny := true
  if let some stArrJson := getOptionalField bj "stateful" then
    let arr ← stArrJson.getArr?
    let mut idx : Nat := 0
    for sj in arr do
      let actual := scoreBfclStatefulItem (← getIntField sj "sandboxMatchBps")
        (← getIntField sj "astValidBps") (← getBoolField sj "criticalInvariantViolated")
      checkEq s!"bfclStateful[{idx}]" (← getIntField sj "expectedBps") actual
      idx := idx + 1
    checkedAny := true
  if !checkedAny then
    throw "bfclTools section contained no abstentions, parallel, or stateful arrays"

private def verifyOneShotArray (arr : Array Json) : Except String Unit := do
  let mut idx : Nat := 0
  for oj in arr do
    let actual := scoreOneShotItem (← getBoolField oj "compiled")
      (← getBoolField oj "negativeConstraintViolated") (← getIntField oj "weightedChecksBps")
    checkEq s!"oneShot[{idx}]" (← getIntField oj "expectedBps") actual
    idx := idx + 1

private def verifyOfficialLiveSection (pj : Json) : Except String Unit := do
  let recsArr ← getArrField pj "records"
  let mut records : List SuiteRecord := []
  for rj in recsArr do
    records := records ++ [{
      isHistoricalImport := ← getBoolField rj "isHistoricalImport"
      isComplete := ← getBoolField rj "isComplete"
      modelKey := ← getStrField rj "modelKey"
      compositeBps := ← getIntField rj "compositeBps"
    }]
  let expKeysArr ← getArrField pj "expectedOfficialLiveModelKeys"
  let mut expKeys : List String := []
  for kj in expKeysArr do
    expKeys := expKeys ++ [← kj.getStr?]
  let actualKeys := (filterOfficialLive records).map (·.modelKey)
  checkEq "officialLiveCount" expKeys.length actualKeys.length
  let mut idx : Nat := 0
  for (ek, ak) in expKeys.zip actualKeys do
    checkEq s!"officialLive[{idx}]" ek ak
    idx := idx + 1

private def verifyBidiPerturbSection (bpj : Json) : Except String Unit := do
  let qArr ← getArrField bpj "quartets"
  let mut outcomes : List QuartetOutcome := []
  let mut idx : Nat := 0
  for qj in qArr do
    let tier ← parseCodeTier (← getField qj "tier")
    let fwdPass ← getBoolField qj "fwdPass"
    let invPass ← getBoolField qj "invPass"
    let cfPass ← getBoolField qj "cfPass"
    let isoPass ← getBoolField qj "isoPass"
    let itemBps := scoreQuartetItem fwdPass invPass cfPass isoPass
    checkEq s!"quartet[{idx}].itemBps" (← getIntField qj "expectedItemBps") itemBps
    outcomes := outcomes ++ [{
      tier := tier
      fwdPass := fwdPass
      invPass := invPass
      cfPass := cfPass
      isoPass := isoPass
    }]
    idx := idx + 1
  checkEq "bidiPillarBps" (← getIntField bpj "expectedPillarBps") (scoreQuartetPillar outcomes)
  checkEq "bidiCanonicalForwardBps" (← getIntField bpj "expectedCanonicalForwardBps") (canonicalForwardBps outcomes)
  checkEq "bidiRawInverseBps" (← getIntField bpj "expectedRawInverseBps") (rawInverseBps outcomes)
  checkEq "bidiGroundedBidirectionalBps" (← getIntField bpj "expectedGroundedBidirectionalBps") (groundedBidirectionalBps outcomes)
  checkEq "bidiCondBidirectionalBps" (← getIntField bpj "expectedCondBidirectionalBps") (condBidirectionalBps outcomes)
  checkEq "bidiGroundedFlipSensitivityBps" (← getIntField bpj "expectedGroundedFlipSensitivityBps") (groundedFlipSensitivityBps outcomes)
  checkEq "bidiCondFlipSensitivityBps" (← getIntField bpj "expectedCondFlipSensitivityBps") (condFlipSensitivityBps outcomes)
  checkEq "bidiGroundedInvarianceBps" (← getIntField bpj "expectedGroundedInvarianceBps") (groundedInvarianceBps outcomes)
  checkEq "bidiCondInvarianceBps" (← getIntField bpj "expectedCondInvarianceBps") (condInvarianceBps outcomes)
  checkEq "bidiCondFalseFlipRateBps" (← getIntField bpj "expectedCondFalseFlipRateBps") (condFalseFlipRateBps outcomes)

private def verifyAgenticHarnessSection (ahj : Json) : Except String Unit := do
  let itemsArr ← getArrField ahj "items"
  let mut outcomes : List AgenticTaskOutcome := []
  let mut idx : Nat := 0
  for itemJson in itemsArr do
    let tier ← parseCodeTier (← getField itemJson "tier")
    let compiled ← getBoolField itemJson "compiled"
    let selfVerified ← getBoolField itemJson "selfVerified"
    let negViol ← getBoolField itemJson "negativeConstraintViolated"
    let checksBps ← getIntField itemJson "checksBps"
    let itemBps := scoreAgenticItem compiled selfVerified negViol checksBps
    checkEq s!"agentic[{idx}].itemBps" (← getIntField itemJson "expectedItemBps") itemBps
    outcomes := outcomes ++ [{
      tier := tier
      compiled := compiled
      selfVerified := selfVerified
      negativeConstraintViolated := negViol
      checksBps := checksBps
    }]
    idx := idx + 1
  checkEq "agenticPillarBps" (← getIntField ahj "expectedPillarBps") (scoreAgenticPillar outcomes)
  checkEq "agenticSelfVerifiedRateBps" (← getIntField ahj "expectedSelfVerifiedRateBps") (selfVerifiedRateBps outcomes)

private def verifyPillarScoresCase (j : Json) : Except String Unit := do
  let mut verifiedSections : Nat := 0
  if let some cj := getOptionalField j "codeHybrid" then
    verifyCodeHybridSection cj
    verifiedSections := verifiedSections + 1
  if let some bj := getOptionalField j "bfclTools" then
    verifyBfclSection bj
    verifiedSections := verifiedSections + 1
  if let some oj := getOptionalField j "oneShotRepo" then
    match oj.getArr? with
    | .ok arr => verifyOneShotArray arr
    | .error _ => verifyOneShotArray (← getArrField oj "items")
    verifiedSections := verifiedSections + 1
  if let some pj := getOptionalField j "pipelineIsolation" then
    verifyOfficialLiveSection pj
    verifiedSections := verifiedSections + 1
  if let some bpj := getOptionalField j "bidiPerturb" then
    verifyBidiPerturbSection bpj
    verifiedSections := verifiedSections + 1
  if let some ahj := getOptionalField j "agenticHarness" then
    verifyAgenticHarnessSection ahj
    verifiedSections := verifiedSections + 1
  if verifiedSections == 0 then
    throw "pillar_scores case contained no recognized pillar sections (codeHybrid, bfclTools, oneShotRepo, pipelineIsolation, bidiPerturb, agenticHarness)"

/-- Parse and verify a single JSON verification envelope emitted by `export-verification-suite`. -/
def verifyEnvelopeJson (content : String) : Except String String := do
  let cleaned := if content.startsWith "\uFEFF" then (content.drop 1).toString else content
  let root ← Json.parse cleaned
  let caseKind ← getStrField root "caseKind"
  let caseId ← getStrField root "caseId"
  match caseKind with
  | "descriptive_stats" =>
    verifyDescriptiveStatsCase (unwrapPayload root ["descriptiveStats", "descriptive_stats", "payload"])
  | "wilson95" =>
    verifyWilson95Case (unwrapPayload root ["wilson95", "payload"])
  | "pass_at_k" =>
    verifyPassAtKCase (unwrapPayload root ["passAtK", "pass_at_k", "payload"])
  | "cliffs_delta" =>
    verifyCliffsDeltaCase (unwrapPayload root ["cliffsDelta", "cliffs_delta", "payload"])
  | "paired_sign" =>
    verifyPairedSignCase (unwrapPayload root ["pairedSign", "paired_sign", "payload"])
  | "holm_bonferroni" =>
    verifyHolmBonferroniCase (unwrapPayload root ["holmBonferroni", "holm_bonferroni", "payload"])
  | "composite" =>
    verifyCompositeCase (unwrapPayload root ["composite", "payload"])
  | "ruler_ctx" =>
    verifyRulerCtxCase (unwrapPayload root ["rulerCtx", "ruler_ctx", "payload"])
  | "ruler_ctx6" =>
    verifyRulerCtx6Case (unwrapPayload root ["rulerCtx6", "ruler_ctx6", "payload"])
  | "pillar_scores" =>
    verifyPillarScoresCase (unwrapPayload root ["pillarScores", "pillar_scores", "payload"])
  | other =>
    throw s!"unknown caseKind '{other}'"
  pure s!"PASS {caseKind}:{caseId}"

end ModelBench.Cli
