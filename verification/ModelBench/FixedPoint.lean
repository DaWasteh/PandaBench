namespace ModelBench

/-- Scale factor for 4-decimal fixed-point basis points (`1.0000 = 10000`). -/
abbrev bpsScale : Nat := 10000

/-- Clamp an integer to `[lo, hi]`. -/
def clampInt (x lo hi : Int) : Int :=
  min hi (max lo x)

/-- Clamp a basis-point integer to `[0, 10000]`. -/
def clamp01Bps (x : Int) : Int :=
  clampInt x 0 10000

/-- Clamp a signed basis-point integer to `[-10000, 10000]`. -/
def clampSignedBps (x : Int) : Int :=
  clampInt x (-10000) 10000

theorem clampInt_le_hi (x lo hi : Int) : clampInt x lo hi ≤ hi := by
  unfold clampInt
  omega

theorem clampInt_ge_lo (x lo hi : Int) (h : lo ≤ hi) : lo ≤ clampInt x lo hi := by
  unfold clampInt
  omega

theorem clampInt_bounds (x lo hi : Int) (h : lo ≤ hi) :
    lo ≤ clampInt x lo hi ∧ clampInt x lo hi ≤ hi :=
  ⟨clampInt_ge_lo x lo hi h, clampInt_le_hi x lo hi⟩

theorem clampInt_mono {x y lo hi : Int} (h : x ≤ y) :
    clampInt x lo hi ≤ clampInt y lo hi := by
  unfold clampInt
  omega

theorem clampInt_eq_self {x lo hi : Int} (hlo : lo ≤ x) (hhi : x ≤ hi) :
    clampInt x lo hi = x := by
  unfold clampInt
  omega

theorem clamp01Bps_bounds (x : Int) : 0 ≤ clamp01Bps x ∧ clamp01Bps x ≤ 10000 :=
  clampInt_bounds x 0 10000 (by omega)

theorem clamp01Bps_mono {x y : Int} (h : x ≤ y) : clamp01Bps x ≤ clamp01Bps y :=
  clampInt_mono h

theorem clamp01Bps_eq_self {x : Int} (h0 : 0 ≤ x) (h1 : x ≤ 10000) :
    clamp01Bps x = x :=
  clampInt_eq_self h0 h1

theorem clamp01Bps_idempotent (x : Int) : clamp01Bps (clamp01Bps x) = clamp01Bps x :=
  clamp01Bps_eq_self (clamp01Bps_bounds x).1 (clamp01Bps_bounds x).2

theorem clampSignedBps_bounds (x : Int) : -10000 ≤ clampSignedBps x ∧ clampSignedBps x ≤ 10000 :=
  clampInt_bounds x (-10000) 10000 (by omega)

theorem clampSignedBps_mono {x y : Int} (h : x ≤ y) :
    clampSignedBps x ≤ clampSignedBps y :=
  clampInt_mono h

/--
Exact Banker's Rounding (`MidpointRounding.ToEven`, matching .NET `Math.Round`)
of the exact fraction `num / den`. Returns `0` if `den = 0`.
-/
def roundDivToEven (num : Int) (den : Nat) : Int :=
  if den == 0 then
    0
  else
    let a := num.natAbs
    let q := a / den
    let r := a % den
    let twiceR := 2 * r
    let mag :=
      if twiceR < den then q
      else if twiceR > den then q + 1
      else if q % 2 == 0 then q
      else q + 1
    if num < 0 then -((mag : Int)) else (mag : Int)

theorem roundDivToEven_zero_den (num : Int) : roundDivToEven num 0 = 0 := by
  simp [roundDivToEven]

theorem roundDivToEven_zero (den : Nat) : roundDivToEven 0 den = 0 := by
  unfold roundDivToEven
  split
  · rfl
  · rename_i hne
    have hden : 0 < den := Nat.pos_of_ne_zero (by intro h; simp [h] at hne)
    simp [hden]

theorem roundDivToEven_nonneg (num : Int) (den : Nat) (h : 0 ≤ num) :
    0 ≤ roundDivToEven num den := by
  unfold roundDivToEven
  split
  · omega
  · have hnotneg : ¬ (num < 0) := by omega
    simp [hnotneg]

theorem roundDivToEven_neg (num : Int) (den : Nat) :
    roundDivToEven (-num) den = -roundDivToEven num den := by
  unfold roundDivToEven
  split
  · simp
  · by_cases h0 : num = 0
    · subst h0
      simp
    · have hnat : (-num).natAbs = num.natAbs := Int.natAbs_neg num
      by_cases hneg : num < 0
      · have hnotneg : ¬ (-num < 0) := by omega
        simp only [hnat]
        split
        · split <;> omega
        · split <;> omega
      · have hposneg : -num < 0 := by omega
        simp only [hnat]
        split
        · split <;> omega
        · split <;> omega

theorem roundDivToEven_nonpos (num : Int) (den : Nat) (h : num ≤ 0) :
    roundDivToEven num den ≤ 0 := by
  have h1 : 0 ≤ roundDivToEven (-num) den := roundDivToEven_nonneg (-num) den (by omega)
  rw [roundDivToEven_neg] at h1
  omega

theorem roundDivToEven_le_bound (num : Int) (den k : Nat)
    (hden : 0 < den) (h0 : 0 ≤ num) (hub : num ≤ ((k * den : Nat) : Int)) :
    roundDivToEven num den ≤ (k : Int) := by
  unfold roundDivToEven
  have hden0 : (den == 0) = false := by
    cases den with
    | zero => omega
    | succ _ => rfl
  have hnotneg : ¬ (num < 0) := by omega
  simp only [hden0, Bool.false_eq_true, ↓reduceIte, hnotneg]
  have ha_le : num.natAbs ≤ k * den := by omega
  have hdiv_le : num.natAbs / den ≤ k := Nat.div_le_of_le_mul (by simpa [Nat.mul_comm] using ha_le)
  have hlt_or_eq : num.natAbs / den < k ∨ num.natAbs / den = k := Nat.lt_or_eq_of_le hdiv_le
  cases hlt_or_eq with
  | inl hlt =>
    split
    · omega
    · split
      · omega
      · split <;> omega
  | inr heq =>
    have hrem_zero : num.natAbs % den = 0 := by
      have hdm := Nat.div_add_mod num.natAbs den
      rw [heq, Nat.mul_comm] at hdm
      omega
    have hcond : 2 * (num.natAbs % den) < den := by omega
    simp [hcond, heq]

theorem roundDivToEven_ge_neg_bound (num : Int) (den k : Nat)
    (hden : 0 < den) (hlb : -((k * den : Nat) : Int) ≤ num) (h0 : num ≤ 0) :
    -((k : Int)) ≤ roundDivToEven num den := by
  have h := roundDivToEven_le_bound (-num) den k hden (by omega) (by omega)
  rw [roundDivToEven_neg] at h
  omega

theorem roundDivToEven_exact_mul (k : Int) (den : Nat) (hden : 0 < den) :
    roundDivToEven (k * (den : Int)) den = k := by
  have hden0 : (den == 0) = false := by
    cases den with
    | zero => omega
    | succ _ => rfl
  have aux : ∀ m : Nat, roundDivToEven ((m : Int) * (den : Int)) den = (m : Int) := by
    intro m
    unfold roundDivToEven
    have hnat : ((m : Int) * (den : Int)).natAbs = m * den := by
      have : (m : Int) * (den : Int) = ((m * den : Nat) : Int) := by
        rw [Int.natCast_mul]
      rw [this]
      exact Int.natAbs_natCast (m * den)
    have hnotneg : ¬ ((m : Int) * (den : Int) < 0) := by
      have : 0 ≤ (m : Int) * (den : Int) := Int.mul_nonneg (by omega) (by omega)
      omega
    simp only [hden0, Bool.false_eq_true, ↓reduceIte, hnotneg, hnat]
    have hq : (m * den) / den = m := Nat.mul_div_left m hden
    have hr : (m * den) % den = 0 := Nat.mul_mod_left m den
    simp [hq, hr, hden]
  cases k with
  | ofNat m =>
    simpa using aux m
  | negSucc m =>
    have hk : Int.negSucc m = -(((m + 1 : Nat) : Int)) := rfl
    rw [hk, Int.neg_mul, roundDivToEven_neg, aux (m + 1)]

private theorem roundDivToEven_interval_nonneg (x : Int) (den : Nat)
    (hden : 0 < den) (hx : 0 ≤ x) :
    ((2 * roundDivToEven x den - 1) * (den : Int) ≤ 2 * x ∧
      2 * x ≤ (2 * roundDivToEven x den + 1) * (den : Int)) ∧
    ((roundDivToEven x den).natAbs % 2 = 1 →
      (2 * roundDivToEven x den - 1) * (den : Int) < 2 * x ∧
      2 * x < (2 * roundDivToEven x den + 1) * (den : Int)) := by
  unfold roundDivToEven
  have hden0 : (den == 0) = false := by
    cases den with
    | zero => omega
    | succ _ => rfl
  have hnotneg : ¬ (x < 0) := by omega
  simp only [hden0, Bool.false_eq_true, ↓reduceIte, hnotneg]
  have hdm : den * (x.natAbs / den) + x.natAbs % den = x.natAbs := Nat.div_add_mod x.natAbs den
  have hrem_lt : x.natAbs % den < den := Nat.mod_lt x.natAbs hden
  generalize hq_eq : x.natAbs / den = q at *
  generalize hr_eq : x.natAbs % den = r at *
  have hx_eq : x = (den : Int) * (q : Int) + (r : Int) := by
    omega
  have hmul : ((2 * (q : Int) - 1) * (den : Int)) = 2 * ((den : Int) * (q : Int)) - (den : Int) := by
    rw [Int.sub_mul, Int.one_mul, Int.mul_assoc, Int.mul_comm (q : Int) (den : Int)]
  have hmul_add1 : ((2 * ((q + 1 : Nat) : Int) - 1) * (den : Int)) = 2 * ((den : Int) * (q : Int)) + (den : Int) := by
    have : (2 * ((q + 1 : Nat) : Int) - 1) = 2 * (q : Int) + 1 := by omega
    rw [this, Int.add_mul, Int.one_mul, Int.mul_assoc, Int.mul_comm (q : Int) (den : Int)]
  have hmul_p1 : ((2 * (q : Int) + 1) * (den : Int)) = 2 * ((den : Int) * (q : Int)) + (den : Int) := by
    rw [Int.add_mul, Int.one_mul, Int.mul_assoc, Int.mul_comm (q : Int) (den : Int)]
  have hmul_add1_p1 : ((2 * ((q + 1 : Nat) : Int) + 1) * (den : Int)) = 2 * ((den : Int) * (q : Int)) + 3 * (den : Int) := by
    have : (2 * ((q + 1 : Nat) : Int) + 1) = 2 * (q : Int) + 3 := by omega
    rw [this, Int.add_mul, Int.mul_assoc, Int.mul_comm (q : Int) (den : Int)]
  split
  · rename_i hlt
    refine ⟨⟨?_, ?_⟩, ?_⟩
    · rw [hmul]; omega
    · rw [hmul_p1]; omega
    · intro _; refine ⟨?_, ?_⟩
      · rw [hmul]; omega
      · rw [hmul_p1]; omega
  · split
    · rename_i hlt hgt
      refine ⟨⟨?_, ?_⟩, ?_⟩
      · rw [hmul_add1]; omega
      · rw [hmul_add1_p1]; omega
      · intro _; refine ⟨?_, ?_⟩
        · rw [hmul_add1]; omega
        · rw [hmul_add1_p1]; omega
    · split
      · rename_i hlt hgt hpar
        have hodd_false : ¬ (((q : Int)).natAbs % 2 = 1) := by
          have : q % 2 = 0 := by simpa using hpar
          omega
        refine ⟨⟨?_, ?_⟩, ?_⟩
        · rw [hmul]; omega
        · rw [hmul_p1]; omega
        · intro hodd; exact absurd hodd hodd_false
      · rename_i hlt hgt hpar
        have hqmod : q % 2 = 1 := by
          have : q % 2 ≠ 0 := by simpa using hpar
          omega
        have hodd_false : ¬ (((((q + 1 : Nat) : Int)).natAbs) % 2 = 1) := by
          have : (q + 1) % 2 = 0 := by omega
          simpa [Int.natAbs_natCast] using by omega
        refine ⟨⟨?_, ?_⟩, ?_⟩
        · rw [hmul_add1]; omega
        · rw [hmul_add1_p1]; omega
        · intro hodd; exact absurd hodd hodd_false

theorem roundDivToEven_interval (x : Int) (den : Nat) (hden : 0 < den) :
    ((2 * roundDivToEven x den - 1) * (den : Int) ≤ 2 * x ∧
      2 * x ≤ (2 * roundDivToEven x den + 1) * (den : Int)) ∧
    ((roundDivToEven x den).natAbs % 2 = 1 →
      (2 * roundDivToEven x den - 1) * (den : Int) < 2 * x ∧
      2 * x < (2 * roundDivToEven x den + 1) * (den : Int)) := by
  by_cases hx : 0 ≤ x
  · exact roundDivToEven_interval_nonneg x den hden hx
  · have hpos : 0 ≤ -x := by omega
    have h := roundDivToEven_interval_nonneg (-x) den hden hpos
    rw [roundDivToEven_neg] at h
    have hnat : (-roundDivToEven x den).natAbs = (roundDivToEven x den).natAbs := Int.natAbs_neg _
    rw [hnat] at h
    have heq1 : (2 * -roundDivToEven x den - 1) * (den : Int) = -((2 * roundDivToEven x den + 1) * (den : Int)) := by
      have : 2 * -roundDivToEven x den - 1 = -(2 * roundDivToEven x den + 1) := by omega
      rw [this, Int.neg_mul]
    have heq2 : (2 * -roundDivToEven x den + 1) * (den : Int) = -((2 * roundDivToEven x den - 1) * (den : Int)) := by
      have : 2 * -roundDivToEven x den + 1 = -(2 * roundDivToEven x den - 1) := by omega
      rw [this, Int.neg_mul]
    rw [heq1, heq2] at h
    refine ⟨⟨?_, ?_⟩, ?_⟩
    · omega
    · omega
    · intro hodd
      have hs := h.2 hodd
      omega

/-- Global rational monotonicity of Banker's rounding (`a/d1 ≤ b/d2 → round(a/d1) ≤ round(b/d2)`). -/
theorem roundDivToEven_mono_rat (a b : Int) (d1 d2 : Nat)
    (hd1 : 0 < d1) (hd2 : 0 < d2) (h : a * (d2 : Int) ≤ b * (d1 : Int)) :
    roundDivToEven a d1 ≤ roundDivToEven b d2 := by
  let y1 := roundDivToEven a d1
  let y2 := roundDivToEven b d2
  by_cases hle : y1 ≤ y2
  · exact hle
  · exfalso
    have hy : y2 + 1 ≤ y1 := by omega
    have ha := roundDivToEven_interval a d1 hd1
    have hb := roundDivToEven_interval b d2 hd2
    have hd1p : (0 : Int) < (d1 : Int) := by omega
    have hd2p : (0 : Int) < (d2 : Int) := by omega
    have hd12 : (0 : Int) < (d1 : Int) * (d2 : Int) := Int.mul_pos hd1p hd2p
    have h1 : (2 * y1 - 1) * ((d1 : Int) * (d2 : Int)) ≤ 2 * a * (d2 : Int) := by
      have m := Int.mul_le_mul_of_nonneg_right ha.1.1 (by omega : (0 : Int) ≤ (d2 : Int))
      rw [Int.mul_assoc (2 * y1 - 1)] at m
      exact m
    have h2 : 2 * b * (d1 : Int) ≤ (2 * y2 + 1) * ((d1 : Int) * (d2 : Int)) := by
      have m := Int.mul_le_mul_of_nonneg_right hb.1.2 (by omega : (0 : Int) ≤ (d1 : Int))
      rw [Int.mul_assoc (2 * y2 + 1), Int.mul_comm (d2 : Int) (d1 : Int)] at m
      exact m
    have hab : 2 * a * (d2 : Int) ≤ 2 * b * (d1 : Int) := by
      rw [Int.mul_assoc 2 a, Int.mul_assoc 2 b]
      exact Int.mul_le_mul_of_nonneg_left h (by omega)
    by_cases hgap : y2 + 2 ≤ y1
    · have hbound : (2 * y1 - 1) * ((d1 : Int) * (d2 : Int)) ≤ (2 * y2 + 1) * ((d1 : Int) * (d2 : Int)) :=
        Int.le_trans h1 (Int.le_trans hab h2)
      have hcoeff : 2 * y1 - 1 ≤ 2 * y2 + 1 := Int.le_of_mul_le_mul_right hbound hd12
      omega
    · have heq : y2 + 1 = y1 := by omega
      have hopp : y1.natAbs % 2 = 1 ∨ y2.natAbs % 2 = 1 := by omega
      have hyeq : 2 * y2 + 1 = 2 * y1 - 1 := by omega
      rcases hopp with hodd1 | hodd2
      · have ha_strict : (2 * y1 - 1) * ((d1 : Int) * (d2 : Int)) < 2 * a * (d2 : Int) := by
          have m := Int.mul_lt_mul_of_pos_right (ha.2 hodd1).1 hd2p
          rw [Int.mul_assoc (2 * y1 - 1)] at m
          exact m
        rw [hyeq] at h2
        omega
      · have hb_strict : 2 * b * (d1 : Int) < (2 * y1 - 1) * ((d1 : Int) * (d2 : Int)) := by
          have m := Int.mul_lt_mul_of_pos_right (hb.2 hodd2).2 hd1p
          rw [Int.mul_assoc (2 * y2 + 1), Int.mul_comm (d2 : Int) (d1 : Int), hyeq] at m
          exact m
        omega

theorem roundDivToEven_mono {a b : Int} (den : Nat) (h : a ≤ b) :
    roundDivToEven a den ≤ roundDivToEven b den := by
  cases den with
  | zero => simp [roundDivToEven_zero_den]
  | succ d =>
    apply roundDivToEven_mono_rat a b (d + 1) (d + 1) (by omega) (by omega)
    exact Int.mul_le_mul_of_nonneg_right h (by omega)

/-- Exact floor integer square root. -/
def isqrtFloor (n : Nat) : Nat :=
  Nat.sqrt n

theorem isqrtFloor_zero : isqrtFloor 0 = 0 := by
  decide

theorem isqrtFloor_sq_le (n : Nat) : isqrtFloor n * isqrtFloor n ≤ n :=
  Nat.sqrt_le n

theorem isqrtFloor_lt_sq_succ (n : Nat) : n < (isqrtFloor n + 1) * (isqrtFloor n + 1) :=
  Nat.lt_succ_sqrt n

theorem le_isqrtFloor_of_sq_le {m n : Nat} (h : m * m ≤ n) : m ≤ isqrtFloor n := by
  apply Nat.le_of_not_lt
  intro hlt
  have hge : isqrtFloor n + 1 ≤ m := by omega
  have hsq : (isqrtFloor n + 1) * (isqrtFloor n + 1) ≤ m * m :=
    Nat.mul_le_mul hge hge
  have hlt_n := isqrtFloor_lt_sq_succ n
  omega

theorem isqrtFloor_mono {a b : Nat} (h : a ≤ b) : isqrtFloor a ≤ isqrtFloor b :=
  le_isqrtFloor_of_sq_le (Nat.le_trans (isqrtFloor_sq_le a) h)

/-- Exact power of 2 (`2^k`). -/
def pow2 : Nat → Nat
  | 0 => 1
  | k + 1 => 2 * pow2 k

theorem pow2_pos (k : Nat) : 0 < pow2 k := by
  induction k with
  | zero => simp [pow2]
  | succ k ih => simp [pow2]; omega

theorem pow2_eq (k : Nat) : pow2 k = 2 ^ k := by
  induction k with
  | zero => simp [pow2]
  | succ k ih =>
    simp only [pow2, ih, Nat.pow_succ]
    omega

theorem pow2_mono {a b : Nat} (h : a ≤ b) : pow2 a ≤ pow2 b := by
  rw [pow2_eq, pow2_eq]
  exact Nat.pow_le_pow_right (by omega) h

/-- Mathematical specification of binomial coefficients via Pascal's recurrence. -/
def binomPascal : Nat → Nat → Nat
  | _, 0 => 1
  | 0, _ + 1 => 0
  | n + 1, k + 1 => binomPascal n k + binomPascal n (k + 1)

theorem binomPascal_gt {n k : Nat} (h : n < k) : binomPascal n k = 0 := by
  induction n generalizing k with
  | zero =>
    cases k with
    | zero => omega
    | succ k' => simp [binomPascal]
  | succ n ih =>
    cases k with
    | zero => omega
    | succ k' =>
      simp only [binomPascal]
      rw [ih (by omega), ih (by omega)]

theorem binomPascal_self (n : Nat) : binomPascal n n = 1 := by
  induction n with
  | zero => simp [binomPascal]
  | succ n ih =>
    simp only [binomPascal, ih, binomPascal_gt (by omega : n < n + 1)]

theorem binomPascal_symm {n k : Nat} (hk : k ≤ n) :
    binomPascal n (n - k) = binomPascal n k := by
  induction n generalizing k with
  | zero =>
    have : k = 0 := by omega
    subst this
    simp [binomPascal]
  | succ n ih =>
    cases k with
    | zero =>
      simp only [Nat.sub_zero, binomPascal_self, binomPascal]
    | succ j =>
      by_cases hjn : j = n
      · subst hjn
        simp [binomPascal, binomPascal_self, binomPascal_gt (by omega : j < j + 1)]
      · have hjlt : j < n := by omega
        have hsub : n + 1 - (j + 1) = (n - (j + 1)) + 1 := by omega
        have hsub2 : n - j = (n - (j + 1)) + 1 := by omega
        rw [hsub, binomPascal, binomPascal]
        have h1 : binomPascal n (n - (j + 1)) = binomPascal n (j + 1) := ih (by omega)
        have h2 : binomPascal n ((n - (j + 1)) + 1) = binomPascal n j := by
          rw [← hsub2]
          exact ih (by omega)
        rw [h1, h2, Nat.add_comm]

theorem binomPascal_one (n : Nat) : binomPascal n 1 = n := by
  induction n with
  | zero => simp [binomPascal]
  | succ n ih =>
    show binomPascal n 0 + binomPascal n 1 = n + 1
    rw [binomPascal, ih]
    omega

theorem binomPascal_succ_mul (n k : Nat) :
    (k + 1) * binomPascal (n + 1) (k + 1) = (n + 1) * binomPascal n k := by
  induction n generalizing k with
  | zero =>
    cases k with
    | zero => simp [binomPascal]
    | succ k' => simp [binomPascal]
  | succ n ih =>
    cases k with
    | zero =>
      rw [Nat.zero_add, Nat.one_mul, binomPascal_one (n + 2), binomPascal, Nat.mul_one]
    | succ j =>
      have h1 := ih j
      have h2 := ih (j + 1)
      have hdef1 : binomPascal (n + 2) (j + 2) =
          binomPascal (n + 1) (j + 1) + binomPascal (n + 1) (j + 2) := rfl
      have hdef2 : binomPascal (n + 1) (j + 1) =
          binomPascal n j + binomPascal n (j + 1) := rfl
      have hsplit : (j + 1 + 1) * binomPascal (n + 1) (j + 1) =
          (j + 1) * binomPascal (n + 1) (j + 1) + binomPascal (n + 1) (j + 1) :=
        Nat.succ_mul (j + 1) (binomPascal (n + 1) (j + 1))
      have hrhs : (n + 1 + 1) * binomPascal (n + 1) (j + 1) =
          (n + 1) * binomPascal (n + 1) (j + 1) + binomPascal (n + 1) (j + 1) :=
        Nat.succ_mul (n + 1) (binomPascal (n + 1) (j + 1))
      show (j + 1 + 1) * (binomPascal (n + 1) (j + 1) + binomPascal (n + 1) (j + 2)) =
          (n + 1 + 1) * binomPascal (n + 1) (j + 1)
      rw [Nat.mul_add, hsplit, h1, h2, hrhs]
      have hcombine : (n + 1) * binomPascal n j + (n + 1) * binomPascal n (j + 1) =
          (n + 1) * binomPascal (n + 1) (j + 1) := by
        rw [← Nat.mul_add, ← hdef2]
      omega

theorem binomPascal_step {n k : Nat} (hk : k ≤ n) :
    (k + 1) * binomPascal n (k + 1) = (n - k) * binomPascal n k := by
  have h := binomPascal_succ_mul n k
  have hdef : binomPascal (n + 1) (k + 1) = binomPascal n k + binomPascal n (k + 1) := rfl
  rw [hdef, Nat.mul_add] at h
  have hdecomp : n + 1 = (k + 1) + (n - k) := by omega
  have hmul : (n + 1) * binomPascal n k = (k + 1) * binomPascal n k + (n - k) * binomPascal n k := by
    rw [hdecomp, Nat.add_mul]
  rw [hmul] at h
  omega

private def binomLoop (n k' i acc : Nat) : Nat :=
  if i < k' then
    binomLoop n k' (i + 1) (acc * (n - i) / (i + 1))
  else
    acc
termination_by k' - i

/-- Exact binomial coefficient `C(n, k)` computed in `O(min(k, n - k))` falling-product steps. -/
def binom (n k : Nat) : Nat :=
  if k > n then 0
  else
    let k' := min k (n - k)
    binomLoop n k' 0 1

private theorem binomLoop_eq (n k' i : Nat) (hi : i ≤ k') (hk : k' ≤ n) :
    binomLoop n k' i (binomPascal n i) = binomPascal n k' := by
  have hrem : ∀ d, k' - i = d → binomLoop n k' i (binomPascal n i) = binomPascal n k' := by
    intro d
    induction d generalizing i with
    | zero =>
      intro hd
      have hieq : i = k' := by omega
      subst hieq
      unfold binomLoop
      simp
    | succ d ih =>
      intro hd
      have hilt : i < k' := by omega
      unfold binomLoop
      simp only [hilt, ↓reduceIte]
      have hstep := binomPascal_step (by omega : i ≤ n)
      have hdiv : binomPascal n i * (n - i) / (i + 1) = binomPascal n (i + 1) := by
        rw [Nat.mul_comm, ← hstep, Nat.mul_comm (i + 1)]
        exact Nat.mul_div_left (binomPascal n (i + 1)) (by omega)
      rw [hdiv]
      exact ih (i + 1) (by omega) (by omega)
  exact hrem (k' - i) rfl

theorem binom_eq_binomPascal (n k : Nat) : binom n k = binomPascal n k := by
  unfold binom
  split
  · rename_i hgt
    exact (binomPascal_gt (by omega : n < k)).symm
  · rename_i hle
    have hkn : k ≤ n := by omega
    have hloop := binomLoop_eq n (min k (n - k)) 0 (Nat.zero_le _) (by omega)
    have h0 : binomPascal n 0 = 1 := by simp [binomPascal]
    rw [h0] at hloop
    rw [hloop]
    by_cases hcmp : k ≤ n - k
    · simp [Nat.min_eq_left hcmp]
    · have hcmp2 : n - k ≤ k := by omega
      rw [Nat.min_eq_right hcmp2]
      exact binomPascal_symm hkn

theorem binom_symm (n k : Nat) (hk : k ≤ n) : binom n (n - k) = binom n k := by
  rw [binom_eq_binomPascal, binom_eq_binomPascal]
  exact binomPascal_symm hk

theorem binom_pos {n k : Nat} (hk : k ≤ n) : 0 < binom n k := by
  rw [binom_eq_binomPascal]
  induction n generalizing k with
  | zero =>
    have : k = 0 := by omega
    subst this
    simp [binomPascal]
  | succ n ih =>
    cases k with
    | zero => simp [binomPascal]
    | succ j =>
      simp only [binomPascal]
      have := ih (by omega : j ≤ n)
      omega

private theorem foldl_range_binom_eq (n m : Nat) :
    (List.range m).foldl (fun acc k => acc + binom n k) 0 =
    (List.range m).foldl (fun acc k => acc + binomPascal n k) 0 := by
  have hgen : ∀ l : List Nat, ∀ init : Nat,
      l.foldl (fun acc k => acc + binom n k) init =
      l.foldl (fun acc k => acc + binomPascal n k) init := by
    intro l
    induction l with
    | nil => intro _; rfl
    | cons a t _ =>
      intro init
      simp only [List.foldl_cons, binom_eq_binomPascal]
  exact hgen _ _

private theorem foldl_range_binom_succ (n : Nat) :
    ∀ m, m ≤ n + 1 →
      (List.range (m + 1)).foldl (fun acc k => acc + binomPascal (n + 1) k) 0 =
        (List.range m).foldl (fun acc k => acc + binomPascal n k) 0 +
          (List.range (m + 1)).foldl (fun acc k => acc + binomPascal n k) 0 := by
  intro m hm
  induction m with
  | zero =>
    simp [List.range_succ, binomPascal]
  | succ j ih =>
    have h1 := ih (by omega)
    have hL : (List.range (j + 2)).foldl (fun acc k => acc + binomPascal (n + 1) k) 0 =
        (List.range (j + 1)).foldl (fun acc k => acc + binomPascal (n + 1) k) 0 +
          binomPascal (n + 1) (j + 1) := by
      rw [List.range_succ, List.foldl_append, List.foldl_cons, List.foldl_nil]
    have hR1 : (List.range (j + 1)).foldl (fun acc k => acc + binomPascal n k) 0 =
        (List.range j).foldl (fun acc k => acc + binomPascal n k) 0 + binomPascal n j := by
      rw [List.range_succ, List.foldl_append, List.foldl_cons, List.foldl_nil]
    have hR2 : (List.range (j + 2)).foldl (fun acc k => acc + binomPascal n k) 0 =
        (List.range (j + 1)).foldl (fun acc k => acc + binomPascal n k) 0 + binomPascal n (j + 1) := by
      rw [List.range_succ, List.foldl_append, List.foldl_cons, List.foldl_nil]
    have hpas : binomPascal (n + 1) (j + 1) = binomPascal n j + binomPascal n (j + 1) := rfl
    rw [hL, h1, hR1, hR2, hpas]
    omega

theorem binom_sum_eq_pow2 (n : Nat) :
    (List.range (n + 1)).foldl (fun acc k => acc + binom n k) 0 = pow2 n := by
  rw [foldl_range_binom_eq]
  induction n with
  | zero => simp [List.range_succ, binomPascal, pow2]
  | succ n ih =>
    have hstep := foldl_range_binom_succ n (n + 1) (Nat.le_refl _)
    rw [hstep]
    have htail :
        (List.range (n + 2)).foldl (fun acc k => acc + binomPascal n k) 0 =
          (List.range (n + 1)).foldl (fun acc k => acc + binomPascal n k) 0 := by
      rw [List.range_succ, List.foldl_append, List.foldl_cons, List.foldl_nil]
      rw [binomPascal_gt (by omega : n < n + 1), Nat.add_zero]
    rw [htail, ih]
    simp [pow2]
    omega

private theorem binomPascal_le_range_sum (n k : Nat) :
    ∀ m, k < m →
      binomPascal n k ≤ (List.range m).foldl (fun acc j => acc + binomPascal n j) 0 := by
  intro m hkm
  induction m with
  | zero => omega
  | succ j ih =>
    rw [List.range_succ, List.foldl_append, List.foldl_cons, List.foldl_nil]
    by_cases heq : k = j
    · subst heq; omega
    · have := ih (by omega); omega

theorem binom_le_pow2 (n k : Nat) : binom n k ≤ pow2 n := by
  rw [binom_eq_binomPascal]
  by_cases hkn : k ≤ n
  · rw [← binom_sum_eq_pow2 n, foldl_range_binom_eq]
    exact binomPascal_le_range_sum n k (n + 1) (by omega)
  · rw [binomPascal_gt (by omega : n < k)]
    exact Nat.zero_le _

end ModelBench
