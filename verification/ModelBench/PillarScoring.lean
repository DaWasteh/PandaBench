import ModelBench.FixedPoint

namespace ModelBench

/-! ### Pillar 1: Code Hybrid (`code_hybrid`) -/

/-- Score a single code benchmark item in `[0, 10000]` basis points. -/
def scoreCodeItem (compiled : Bool) (passedTests totalTests : Nat) (attemptSolved : Nat) : Int :=
  if !compiled || totalTests == 0 then
    0
  else if passedTests ≥ totalTests then
    if attemptSolved == 1 then 10000
    else if attemptSolved == 2 then 8000
    else 6000
  else
    clamp01Bps (roundDivToEven (6000 * (passedTests : Int)) totalTests)

/-- Tier weight for code items (`T1 -> 100`, `T2 -> 150`, `T3 -> 200`, `T4 -> 250`). -/
def codeTierWeight (tier : Nat) : Nat :=
  match tier with
  | 1 => 100
  | 2 => 150
  | 3 => 200
  | 4 => 250
  | _ => 100

/-- Weighted average score across `(tier, itemBps)` pairs, clamped to `[0, 10000]`. -/
def scoreCodePillar (items : List (Nat × Int)) : Int :=
  let totalWeight := items.foldl (fun acc (tier, _) => acc + codeTierWeight tier) 0
  if totalWeight == 0 then
    0
  else
    let weightedSum := items.foldl (fun acc (tier, bps) =>
      acc + (codeTierWeight tier : Int) * clamp01Bps bps) 0
    clamp01Bps (roundDivToEven weightedSum totalWeight)

/-- Attempt outcome for an item evaluated at attempt 1 and attempt 2. -/
structure CodeAttemptOutcome where
  passedAttempt1 : Bool
  passedAttempt2 : Bool
  deriving DecidableEq, Repr

/-- Convert an `attemptSolved` index (`1` = attempt 1, `2` = attempt 2, else unsolved) into an outcome. -/
def CodeAttemptOutcome.ofAttemptSolved (attemptSolved : Nat) : CodeAttemptOutcome :=
  { passedAttempt1 := attemptSolved == 1
    passedAttempt2 := attemptSolved == 2 }

/-- Empirical pass@1 rate in `[0, 10000]` basis points. -/
def passAt1Bps (outcomes : List CodeAttemptOutcome) : Int :=
  if outcomes.isEmpty then 0
  else
    let solved := outcomes.countP (fun o => o.passedAttempt1)
    roundDivToEven (10000 * (solved : Int)) outcomes.length

/-- Empirical pass@2 rate (solved in attempt 1 or attempt 2) in `[0, 10000]` basis points. -/
def passAt2Bps (outcomes : List CodeAttemptOutcome) : Int :=
  if outcomes.isEmpty then 0
  else
    let solved := outcomes.countP (fun o => o.passedAttempt1 || o.passedAttempt2)
    roundDivToEven (10000 * (solved : Int)) outcomes.length

theorem codeItem_non_compile_zero (passedTests totalTests attemptSolved : Nat) :
    scoreCodeItem false passedTests totalTests attemptSolved = 0 := by
  simp [scoreCodeItem]

theorem codeItem_bounds (compiled : Bool) (passedTests totalTests attemptSolved : Nat) :
    0 ≤ scoreCodeItem compiled passedTests totalTests attemptSolved ∧
    scoreCodeItem compiled passedTests totalTests attemptSolved ≤ 10000 := by
  unfold scoreCodeItem
  split
  · omega
  · split
    · split
      · omega
      · split <;> omega
    · exact clamp01Bps_bounds _

theorem scoreCodePillar_bounds (items : List (Nat × Int)) :
    0 ≤ scoreCodePillar items ∧ scoreCodePillar items ≤ 10000 := by
  unfold scoreCodePillar
  dsimp only
  split
  · omega
  · exact clamp01Bps_bounds _

private theorem countP_mono {α : Type} (p q : α → Bool) (xs : List α)
    (himp : ∀ x, p x = true → q x = true) :
    xs.countP p ≤ xs.countP q := by
  induction xs with
  | nil => simp
  | cons x rest ih =>
    simp only [List.countP_cons]
    by_cases hp : p x = true
    · have hq := himp x hp
      simp [hp, hq]
      omega
    · have hpf : p x = false := Bool.eq_false_iff.mpr hp
      simp only [hpf]
      cases hq : q x <;> simp <;> omega

private theorem countP_le_length {α : Type} (p : α → Bool) (xs : List α) :
    xs.countP p ≤ xs.length := by
  induction xs with
  | nil => simp
  | cons x rest ih =>
    simp only [List.countP_cons, List.length_cons]
    cases p x <;> simp <;> omega

theorem passAt1Bps_bounds (outcomes : List CodeAttemptOutcome) :
    0 ≤ passAt1Bps outcomes ∧ passAt1Bps outcomes ≤ 10000 := by
  unfold passAt1Bps
  split
  · omega
  · rename_i hne
    have hpos : 0 < outcomes.length := by
      cases outcomes with
      | nil => simp at hne
      | cons _ _ => simp
    have hle := countP_le_length (fun o => o.passedAttempt1) outcomes
    constructor
    · exact roundDivToEven_nonneg _ _ (by omega)
    · apply roundDivToEven_le_bound _ outcomes.length 10000 hpos (by omega)
      rw [Int.natCast_mul]
      exact Int.mul_le_mul_of_nonneg_left (by omega) (by omega)

theorem passAt2Bps_bounds (outcomes : List CodeAttemptOutcome) :
    0 ≤ passAt2Bps outcomes ∧ passAt2Bps outcomes ≤ 10000 := by
  unfold passAt2Bps
  split
  · omega
  · rename_i hne
    have hpos : 0 < outcomes.length := by
      cases outcomes with
      | nil => simp at hne
      | cons _ _ => simp
    have hle := countP_le_length (fun o => o.passedAttempt1 || o.passedAttempt2) outcomes
    constructor
    · exact roundDivToEven_nonneg _ _ (by omega)
    · apply roundDivToEven_le_bound _ outcomes.length 10000 hpos (by omega)
      rw [Int.natCast_mul]
      exact Int.mul_le_mul_of_nonneg_left (by omega) (by omega)

theorem passAt1_le_passAt2 (outcomes : List CodeAttemptOutcome) :
    passAt1Bps outcomes ≤ passAt2Bps outcomes := by
  unfold passAt1Bps passAt2Bps
  split
  · omega
  · apply roundDivToEven_mono
    have hc : outcomes.countP (fun o => o.passedAttempt1) ≤
        outcomes.countP (fun o => o.passedAttempt1 || o.passedAttempt2) := by
      apply countP_mono
      intro o ho
      simp [ho]
    omega

/-! ### Pillar 2: Long-Context Retention (`ruler_ctx`) -/

/-- Trapezoidal 3-tier AUCC over 32K, 64K, and 128K context checkpoints in `[0, 10000]` bps. -/
def rulerAucc3Bps (s32 s64 s128 : Int) : Int :=
  let c32 := clamp01Bps s32
  let c64 := clamp01Bps s64
  let c128 := clamp01Bps s128
  roundDivToEven (c32 + 2 * c64 + c128) 4

/-- Non-negative score drop from 32K to 128K context in `[0, 10000]` bps. -/
def rulerDropBps (s32 s128 : Int) : Int :=
  max 0 (clamp01Bps s32 - clamp01Bps s128)

/-- Relative retention ratio `s128 / s32` in `[0, 10000]` bps (`0` when `c32 == 0`). -/
def rulerRetentionBps (s32 s128 : Int) : Int :=
  let c32 := clamp01Bps s32
  let c128 := clamp01Bps s128
  if c32 == 0 then 0
  else clamp01Bps (roundDivToEven (10000 * c128) c32.natAbs)

/-- Highest context tier `L ∈ {32, 64, 128}` where every checkpoint `≤ L` meets `≥ 8000` bps, else `0`. -/
def effectiveContextK (s32 s64 s128 : Int) : Nat :=
  let c32 := clamp01Bps s32
  let c64 := clamp01Bps s64
  let c128 := clamp01Bps s128
  if c32 < 8000 then 0
  else if c64 < 8000 then 32
  else if c128 < 8000 then 64
  else 128

theorem rulerAucc3_bounds (s32 s64 s128 : Int) :
    0 ≤ rulerAucc3Bps s32 s64 s128 ∧ rulerAucc3Bps s32 s64 s128 ≤ 10000 := by
  unfold rulerAucc3Bps
  have h32 := clamp01Bps_bounds s32
  have h64 := clamp01Bps_bounds s64
  have h128 := clamp01Bps_bounds s128
  constructor
  · exact roundDivToEven_nonneg _ _ (by omega)
  · exact roundDivToEven_le_bound _ 4 10000 (by omega) (by omega) (by omega)

theorem rulerAucc3_monotone {s32 s64 s128 s32' s64' s128' : Int}
    (h32 : s32 ≤ s32') (h64 : s64 ≤ s64') (h128 : s128 ≤ s128') :
    rulerAucc3Bps s32 s64 s128 ≤ rulerAucc3Bps s32' s64' s128' := by
  unfold rulerAucc3Bps
  apply roundDivToEven_mono
  have m32 := clamp01Bps_mono h32
  have m64 := clamp01Bps_mono h64
  have m128 := clamp01Bps_mono h128
  omega

theorem rulerDrop_bounds (s32 s128 : Int) :
    0 ≤ rulerDropBps s32 s128 ∧ rulerDropBps s32 s128 ≤ 10000 := by
  unfold rulerDropBps
  have h32 := clamp01Bps_bounds s32
  have h128 := clamp01Bps_bounds s128
  omega

theorem rulerRetention_bounds (s32 s128 : Int) :
    0 ≤ rulerRetentionBps s32 s128 ∧ rulerRetentionBps s32 s128 ≤ 10000 := by
  unfold rulerRetentionBps
  dsimp only
  split
  · omega
  · exact clamp01Bps_bounds _

theorem effectiveContextK_sound (s32 s64 s128 : Int) :
    (effectiveContextK s32 s64 s128 = 0 ∨
      effectiveContextK s32 s64 s128 = 32 ∨
      effectiveContextK s32 s64 s128 = 64 ∨
      effectiveContextK s32 s64 s128 = 128) ∧
    (32 ≤ effectiveContextK s32 s64 s128 → 8000 ≤ clamp01Bps s32) ∧
    (64 ≤ effectiveContextK s32 s64 s128 → 8000 ≤ clamp01Bps s32 ∧ 8000 ≤ clamp01Bps s64) ∧
    (128 ≤ effectiveContextK s32 s64 s128 →
      8000 ≤ clamp01Bps s32 ∧ 8000 ≤ clamp01Bps s64 ∧ 8000 ≤ clamp01Bps s128) := by
  unfold effectiveContextK
  dsimp only
  split
  · refine ⟨Or.inl rfl, ?_, ?_, ?_⟩ <;> omega
  · split
    · refine ⟨Or.inr (Or.inl rfl), ?_, ?_, ?_⟩ <;> omega
    · split
      · refine ⟨Or.inr (Or.inr (Or.inl rfl)), ?_, ?_, ?_⟩ <;> omega
      · refine ⟨Or.inr (Or.inr (Or.inr rfl)), ?_, ?_, ?_⟩ <;> omega

/-! ### Pillar 3: Tool & Function Calling (`bfcl_tools`) -/

/-- Abstention gate: emitting any tool call scores `0`; silent non-abstention scores `0`; true abstention scores `10000`. -/
def scoreBfclAbstention (emittedToolCalls : Nat) (hasAbstentionText : Bool) : Int :=
  if emittedToolCalls > 0 then 0
  else if hasAbstentionText then 10000
  else 0

/-- Parallel multi-tool F1-style matching score in `[0, 10000]` bps. -/
def scoreBfclParallelItem (matchedSumBps expectedCount actualCount : Nat) : Int :=
  if expectedCount + actualCount == 0 then
    10000
  else
    clamp01Bps (roundDivToEven (2 * (matchedSumBps : Int)) (expectedCount + actualCount))

/-- Stateful tool-use item score with hard cap at `3500` bps when any critical invariant is violated. -/
def scoreBfclStatefulItem (sandboxMatchBps astValidBps : Int) (criticalInvariantViolated : Bool) : Int :=
  let raw := roundDivToEven (clamp01Bps sandboxMatchBps + clamp01Bps astValidBps) 2
  if criticalInvariantViolated then min raw 3500 else raw

theorem bfcl_abstention_gate (emittedToolCalls : Nat) (hasAbstentionText : Bool)
    (h : emittedToolCalls > 0) :
    scoreBfclAbstention emittedToolCalls hasAbstentionText = 0 := by
  unfold scoreBfclAbstention
  simp [h]

theorem bfcl_abstention_bounds (emittedToolCalls : Nat) (hasAbstentionText : Bool) :
    0 ≤ scoreBfclAbstention emittedToolCalls hasAbstentionText ∧
    scoreBfclAbstention emittedToolCalls hasAbstentionText ≤ 10000 := by
  unfold scoreBfclAbstention
  split
  · omega
  · split <;> omega

theorem bfcl_parallel_bounds (matchedSumBps expectedCount actualCount : Nat) :
    0 ≤ scoreBfclParallelItem matchedSumBps expectedCount actualCount ∧
    scoreBfclParallelItem matchedSumBps expectedCount actualCount ≤ 10000 := by
  unfold scoreBfclParallelItem
  split
  · omega
  · exact clamp01Bps_bounds _

theorem bfcl_stateful_cap (sandboxMatchBps astValidBps : Int) :
    scoreBfclStatefulItem sandboxMatchBps astValidBps true ≤ 3500 := by
  unfold scoreBfclStatefulItem
  simp only [↓reduceIte]
  omega

theorem bfcl_stateful_bounds (sandboxMatchBps astValidBps : Int) (criticalInvariantViolated : Bool) :
    0 ≤ scoreBfclStatefulItem sandboxMatchBps astValidBps criticalInvariantViolated ∧
    scoreBfclStatefulItem sandboxMatchBps astValidBps criticalInvariantViolated ≤ 10000 := by
  unfold scoreBfclStatefulItem
  dsimp only
  have h1 := clamp01Bps_bounds sandboxMatchBps
  have h2 := clamp01Bps_bounds astValidBps
  have hraw0 : 0 ≤ roundDivToEven (clamp01Bps sandboxMatchBps + clamp01Bps astValidBps) 2 :=
    roundDivToEven_nonneg _ _ (by omega)
  have hraw1 : roundDivToEven (clamp01Bps sandboxMatchBps + clamp01Bps astValidBps) 2 ≤ 10000 :=
    roundDivToEven_le_bound _ 2 10000 (by omega) (by omega) (by omega)
  split <;> omega

/-! ### Pillar 4: One-Shot Repo Generation (`oneshot_repo`) -/

/-- One-shot repository task score: non-compilation gates to `0`; negative constraint violation caps at `2500`. -/
def scoreOneShotItem (compiled : Bool) (negativeConstraintViolated : Bool) (weightedChecksBps : Int) : Int :=
  if !compiled then 0
  else
    let c := clamp01Bps weightedChecksBps
    if negativeConstraintViolated then min c 2500 else c

theorem oneShot_compile_gate (negativeConstraintViolated : Bool) (weightedChecksBps : Int) :
    scoreOneShotItem false negativeConstraintViolated weightedChecksBps = 0 := by
  simp [scoreOneShotItem]

theorem oneShot_neg_constraint_cap (compiled : Bool) (weightedChecksBps : Int) :
    scoreOneShotItem compiled true weightedChecksBps ≤ 2500 := by
  unfold scoreOneShotItem
  split
  · omega
  · simp only [↓reduceIte]
    omega

theorem oneShot_bounds (compiled : Bool) (negativeConstraintViolated : Bool) (weightedChecksBps : Int) :
    0 ≤ scoreOneShotItem compiled negativeConstraintViolated weightedChecksBps ∧
    scoreOneShotItem compiled negativeConstraintViolated weightedChecksBps ≤ 10000 := by
  unfold scoreOneShotItem
  dsimp only
  split
  · omega
  · have hc := clamp01Bps_bounds weightedChecksBps
    split <;> omega

end ModelBench
