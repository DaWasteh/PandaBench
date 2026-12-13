import ModelBench.FixedPoint

namespace ModelBench

/-! ### Descriptive Statistics (`SummaryStats`) -/

/-- Descriptive summary over clamped `[0, 10000]` basis-point observations. -/
structure SummaryStats where
  count : Nat
  minBps : Int
  maxBps : Int
  meanBps : Int
  medianBps : Int
  sampleStdDevBps : Int
  semBps : Int
  deriving DecidableEq, Repr

private def sumIntList : List Int → Int
  | [] => 0
  | x :: xs => x + sumIntList xs

private theorem foldl_add_int_eq (xs : List Int) (init : Int) :
    xs.foldl (· + ·) init = init + sumIntList xs := by
  induction xs generalizing init with
  | nil => simp [sumIntList]
  | cons x xs ih =>
    simp only [List.foldl_cons, sumIntList]
    rw [ih (init + x)]
    omega

private def listMin (xs : List Int) : Int :=
  match xs with
  | [] => 0
  | x :: rest => rest.foldl min x

private def listMax (xs : List Int) : Int :=
  match xs with
  | [] => 0
  | x :: rest => rest.foldl max x

private def getAt : List Int → Nat → Int
  | [], _ => 0
  | x :: _, 0 => x
  | _ :: xs, k + 1 => getAt xs k

private theorem getAt_mem {xs : List Int} {k : Nat} (hk : k < xs.length) :
    getAt xs k ∈ xs := by
  induction xs generalizing k with
  | nil => simp at hk
  | cons x rest ih =>
    cases k with
    | zero => exact List.mem_cons.mpr (Or.inl rfl)
    | succ j =>
      simp only [getAt]
      exact List.mem_cons.mpr (Or.inr (ih (by simp at hk; omega)))

private theorem foldl_min_le_init (xs : List Int) (init : Int) :
    xs.foldl min init ≤ init := by
  induction xs generalizing init with
  | nil => simp
  | cons x rest ih =>
    simp only [List.foldl_cons]
    have := ih (min init x)
    omega

private theorem foldl_min_le_mem (xs : List Int) (init : Int) {y : Int} (hy : y ∈ xs) :
    xs.foldl min init ≤ y := by
  induction xs generalizing init with
  | nil => cases hy
  | cons x rest ih =>
    simp only [List.foldl_cons]
    rcases List.mem_cons.mp hy with rfl | hrest
    · have := foldl_min_le_init rest (min init y)
      omega
    · exact ih (min init x) hrest

private theorem foldl_max_ge_init (xs : List Int) (init : Int) :
    init ≤ xs.foldl max init := by
  induction xs generalizing init with
  | nil => simp
  | cons x rest ih =>
    simp only [List.foldl_cons]
    have := ih (max init x)
    omega

private theorem foldl_max_ge_mem (xs : List Int) (init : Int) {y : Int} (hy : y ∈ xs) :
    y ≤ xs.foldl max init := by
  induction xs generalizing init with
  | nil => cases hy
  | cons x rest ih =>
    simp only [List.foldl_cons]
    rcases List.mem_cons.mp hy with rfl | hrest
    · have := foldl_max_ge_init rest (max init y)
      omega
    · exact ih (max init x) hrest

private theorem listMin_le_mem {xs : List Int} {y : Int} (hy : y ∈ xs) :
    listMin xs ≤ y := by
  cases xs with
  | nil => cases hy
  | cons x rest =>
    unfold listMin
    rcases List.mem_cons.mp hy with rfl | hrest
    · exact foldl_min_le_init rest y
    · exact foldl_min_le_mem rest x hrest

private theorem mem_le_listMax {xs : List Int} {y : Int} (hy : y ∈ xs) :
    y ≤ listMax xs := by
  cases xs with
  | nil => cases hy
  | cons x rest =>
    unfold listMax
    rcases List.mem_cons.mp hy with rfl | hrest
    · exact foldl_max_ge_init rest y
    · exact foldl_max_ge_mem rest x hrest

private theorem sumIntList_bounds (xs : List Int) (lo hi : Int)
    (h : ∀ y ∈ xs, lo ≤ y ∧ y ≤ hi) :
    lo * (xs.length : Int) ≤ sumIntList xs ∧ sumIntList xs ≤ hi * (xs.length : Int) := by
  induction xs with
  | nil => simp [sumIntList]
  | cons x rest ih =>
    simp only [sumIntList, List.length_cons]
    have hx := h x (List.mem_cons.mpr (Or.inl rfl))
    have hrest := ih (fun y hy => h y (List.mem_cons.mpr (Or.inr hy)))
    have hlo : lo * ((rest.length + 1 : Nat) : Int) = lo * (rest.length : Int) + lo := by
      rw [Int.natCast_add, Int.natCast_one, Int.mul_add, Int.mul_one]
    have hhi : hi * ((rest.length + 1 : Nat) : Int) = hi * (rest.length : Int) + hi := by
      rw [Int.natCast_add, Int.natCast_one, Int.mul_add, Int.mul_one]
    rw [hlo, hhi]
    omega

/-- Compute exact descriptive summary over clamped `[0, 10000]` observations. -/
def summarize (xs : List Int) : SummaryStats :=
  let cs := xs.map clamp01Bps
  if cs.isEmpty then
    { count := 0, minBps := 0, maxBps := 0, meanBps := 0, medianBps := 0, sampleStdDevBps := 0, semBps := 0 }
  else
    let n := cs.length
    let s := cs.foldl (· + ·) 0
    let minV := listMin cs
    let maxV := listMax cs
    let meanV := roundDivToEven s n
    let sorted := cs.mergeSort (· ≤ ·)
    let medV :=
      if n % 2 == 1 then
        getAt sorted (n / 2)
      else
        roundDivToEven (getAt sorted (n / 2 - 1) + getAt sorted (n / 2)) 2
    let varNum := cs.foldl (fun acc x => acc + ((n : Int) * x - s) * ((n : Int) * x - s)) 0
    let sdV := if n ≤ 1 then 0 else isqrtFloor (roundDivToEven varNum (n * n * (n - 1))).natAbs
    let semV := if n ≤ 1 then 0 else isqrtFloor (roundDivToEven varNum (n * n * n * (n - 1))).natAbs
    { count := n, minBps := minV, maxBps := maxV, meanBps := meanV, medianBps := medV,
      sampleStdDevBps := sdV, semBps := semV }

theorem min_le_mean (xs : List Int) (hne : xs ≠ []) :
    (summarize xs).minBps ≤ (summarize xs).meanBps := by
  unfold summarize
  dsimp only
  have hne_cs : (xs.map clamp01Bps).isEmpty = false := by
    cases xs with
    | nil => contradiction
    | cons _ _ => rfl
  simp only [hne_cs, Bool.false_eq_true, ↓reduceIte]
  have hlen : 0 < (xs.map clamp01Bps).length := by
    cases xs with
    | nil => contradiction
    | cons _ _ => simp
  rw [foldl_add_int_eq, Int.zero_add]
  have hb := sumIntList_bounds (xs.map clamp01Bps) (listMin (xs.map clamp01Bps)) (listMax (xs.map clamp01Bps))
    (fun y hy => ⟨listMin_le_mem hy, mem_le_listMax hy⟩)
  have hmono := roundDivToEven_mono_rat
    (listMin (xs.map clamp01Bps) * ((xs.map clamp01Bps).length : Int))
    (sumIntList (xs.map clamp01Bps))
    (xs.map clamp01Bps).length
    (xs.map clamp01Bps).length
    hlen hlen
    (Int.mul_le_mul_of_nonneg_right hb.1 (by omega))
  rw [roundDivToEven_exact_mul _ _ hlen] at hmono
  exact hmono

theorem mean_le_max (xs : List Int) (hne : xs ≠ []) :
    (summarize xs).meanBps ≤ (summarize xs).maxBps := by
  unfold summarize
  dsimp only
  have hne_cs : (xs.map clamp01Bps).isEmpty = false := by
    cases xs with
    | nil => contradiction
    | cons _ _ => rfl
  simp only [hne_cs, Bool.false_eq_true, ↓reduceIte]
  have hlen : 0 < (xs.map clamp01Bps).length := by
    cases xs with
    | nil => contradiction
    | cons _ _ => simp
  rw [foldl_add_int_eq, Int.zero_add]
  have hb := sumIntList_bounds (xs.map clamp01Bps) (listMin (xs.map clamp01Bps)) (listMax (xs.map clamp01Bps))
    (fun y hy => ⟨listMin_le_mem hy, mem_le_listMax hy⟩)
  have hmono := roundDivToEven_mono_rat
    (sumIntList (xs.map clamp01Bps))
    (listMax (xs.map clamp01Bps) * ((xs.map clamp01Bps).length : Int))
    (xs.map clamp01Bps).length
    (xs.map clamp01Bps).length
    hlen hlen
    (Int.mul_le_mul_of_nonneg_right hb.2 (by omega))
  rw [roundDivToEven_exact_mul _ _ hlen] at hmono
  exact hmono

theorem min_le_median_le_max (xs : List Int) (hne : xs ≠ []) :
    (summarize xs).minBps ≤ (summarize xs).medianBps ∧
    (summarize xs).medianBps ≤ (summarize xs).maxBps := by
  unfold summarize
  dsimp only
  have hne_cs : (xs.map clamp01Bps).isEmpty = false := by
    cases xs with
    | nil => contradiction
    | cons _ _ => rfl
  simp only [hne_cs, Bool.false_eq_true, ↓reduceIte]
  let cs := xs.map clamp01Bps
  let sorted := cs.mergeSort (· ≤ ·)
  have hlen_pos : 0 < cs.length := by
    cases xs with
    | nil => contradiction
    | cons _ _ => simp [cs]
  have hslen : sorted.length = cs.length := (List.mergeSort_perm cs (· ≤ ·)).length_eq
  have hmem_bounds : ∀ y ∈ sorted, listMin cs ≤ y ∧ y ≤ listMax cs := by
    intro y hy
    have hycs : y ∈ cs := (List.mem_mergeSort).mp hy
    exact ⟨listMin_le_mem hycs, mem_le_listMax hycs⟩
  split
  · rename_i hodd
    have hk : cs.length / 2 < sorted.length := by rw [hslen]; omega
    exact hmem_bounds _ (getAt_mem hk)
  · rename_i heven
    have hn2 : 2 ≤ cs.length := by
      have hmod : cs.length % 2 ≠ 1 := by
        intro h1
        have : (cs.length % 2 == 1) = true := by simp [h1]
        exact heven this
      omega
    have hk1 : cs.length / 2 - 1 < sorted.length := by rw [hslen]; omega
    have hk2 : cs.length / 2 < sorted.length := by rw [hslen]; omega
    have hb1 := hmem_bounds _ (getAt_mem hk1)
    have hb2 := hmem_bounds _ (getAt_mem hk2)
    have hlo := roundDivToEven_mono_rat (listMin cs * ((2 : Nat) : Int))
      (getAt sorted (cs.length / 2 - 1) + getAt sorted (cs.length / 2)) 2 2 (by omega) (by omega)
      (by omega)
    have hhi := roundDivToEven_mono_rat
      (getAt sorted (cs.length / 2 - 1) + getAt sorted (cs.length / 2)) (listMax cs * ((2 : Nat) : Int))
      2 2 (by omega) (by omega) (by omega)
    rw [roundDivToEven_exact_mul _ 2 (by omega)] at hlo hhi
    exact ⟨hlo, hhi⟩

private theorem foldl_var_replicate (n : Nat) (v s : Int) (hv : (n : Int) * v = s) :
    ∀ init : Int, ∀ k : Nat,
      (List.replicate k v).foldl (fun acc x => acc + ((n : Int) * x - s) * ((n : Int) * x - s)) init = init := by
  intro init k
  induction k generalizing init with
  | zero => simp
  | succ k ih =>
    simp only [List.replicate_succ, List.foldl_cons, hv, Int.sub_self, Int.mul_zero, Int.add_zero]
    exact ih init

private theorem foldl_add_replicate (v : Int) (k : Nat) (init : Int) :
    (List.replicate k v).foldl (· + ·) init = init + (k : Int) * v := by
  induction k generalizing init with
  | zero => simp
  | succ k ih =>
    simp only [List.replicate_succ, List.foldl_cons]
    rw [ih (init + v)]
    have hcast : ((k + 1 : Nat) : Int) * v = (k : Int) * v + v := by
      rw [Int.natCast_add, Int.natCast_one, Int.add_mul, Int.one_mul]
    omega

theorem stddev_zero_of_constant (c : Int) (n : Nat) :
    (summarize (List.replicate n c)).sampleStdDevBps = 0 := by
  unfold summarize
  dsimp only
  have hmap : (List.replicate n c).map clamp01Bps = List.replicate n (clamp01Bps c) := by
    induction n with
    | zero => simp
    | succ k ih => simp [List.replicate_succ, ih]
  rw [hmap]
  split
  · rfl
  · rename_i hne
    have hlen : (List.replicate n (clamp01Bps c)).length = n := List.length_replicate
    rw [hlen]
    have hs : (List.replicate n (clamp01Bps c)).foldl (· + ·) 0 = (n : Int) * clamp01Bps c := by
      rw [foldl_add_replicate, Int.zero_add]
    rw [hs]
    rw [foldl_var_replicate n (clamp01Bps c) ((n : Int) * clamp01Bps c) rfl 0 n]
    simp [roundDivToEven_zero, isqrtFloor_zero]

/-! ### Wilson 95% Binomial Confidence Interval (`z = 1.96 = 49 / 25`) -/

/--
Exact Wilson 95% binomial confidence interval (`z = 1.96 = 49/25`) in `[0, 10000]` bps.
Uses common denominator `n * (1250 * n + 4802)` so the radical argument is exact integer arithmetic.
-/
def wilson95Bps (k n : Nat) : Int × Int :=
  if n == 0 then (0, 0)
  else
    let k' := min k n
    let D := n * (1250 * n + 4802)
    let T_center := n * 10000 * (1250 * k' + 2401)
    let R := isqrtFloor (100000000 * 2401 * (2500 * n * k' * (n - k') + 2401 * n * n))
    let lo := clamp01Bps (roundDivToEven ((T_center : Int) - (R : Int)) D)
    let hi := clamp01Bps (roundDivToEven ((T_center : Int) + (R : Int)) D)
    (lo, hi)

theorem wilson95_bounds (k n : Nat) :
    let (lo, hi) := wilson95Bps k n
    0 ≤ lo ∧ lo ≤ hi ∧ hi ≤ 10000 := by
  unfold wilson95Bps
  dsimp only
  split
  · omega
  · have hlo := clamp01Bps_bounds (roundDivToEven
      (((n * 10000 * (1250 * min k n + 2401) : Nat) : Int) -
        ((isqrtFloor (100000000 * 2401 * (2500 * n * min k n * (n - min k n) + 2401 * n * n)) : Nat) : Int))
      (n * (1250 * n + 4802)))
    have hhi := clamp01Bps_bounds (roundDivToEven
      (((n * 10000 * (1250 * min k n + 2401) : Nat) : Int) +
        ((isqrtFloor (100000000 * 2401 * (2500 * n * min k n * (n - min k n) + 2401 * n * n)) : Nat) : Int))
      (n * (1250 * n + 4802)))
    have hmono : clamp01Bps (roundDivToEven
        (((n * 10000 * (1250 * min k n + 2401) : Nat) : Int) -
          ((isqrtFloor (100000000 * 2401 * (2500 * n * min k n * (n - min k n) + 2401 * n * n)) : Nat) : Int))
        (n * (1250 * n + 4802))) ≤
      clamp01Bps (roundDivToEven
        (((n * 10000 * (1250 * min k n + 2401) : Nat) : Int) +
          ((isqrtFloor (100000000 * 2401 * (2500 * n * min k n * (n - min k n) + 2401 * n * n)) : Nat) : Int))
        (n * (1250 * n + 4802))) :=
      clamp01Bps_mono (roundDivToEven_mono _ (by omega))
    exact ⟨hlo.1, hmono, hhi.2⟩

theorem wilson95_contains_mle (k n : Nat) (hn : 0 < n) (hk : k ≤ n) :
    let (lo, hi) := wilson95Bps k n
    lo ≤ roundDivToEven (10000 * (k : Int)) n ∧
    roundDivToEven (10000 * (k : Int)) n ≤ hi := by
  unfold wilson95Bps
  dsimp only
  have hn0 : (n == 0) = false := by
    cases n with
    | zero => omega
    | succ _ => rfl
  simp only [hn0, Bool.false_eq_true, ↓reduceIte, Nat.min_eq_left hk]
  let D : Nat := n * (1250 * n + 4802)
  let T_center : Nat := n * 10000 * (1250 * k + 2401)
  let R : Nat := isqrtFloor (100000000 * 2401 * (2500 * n * k * (n - k) + 2401 * n * n))
  let mle : Int := roundDivToEven (10000 * (k : Int)) n
  have hD_pos : 0 < D := Nat.mul_pos hn (by omega)
  have hmle_0 : 0 ≤ mle := roundDivToEven_nonneg _ _ (by omega)
  have hmle_1 : mle ≤ 10000 := by
    apply roundDivToEven_le_bound _ n 10000 hn (by omega)
    rw [Int.natCast_mul]
    exact Int.mul_le_mul_of_nonneg_left (by omega) (by omega)
  let diff : Nat := if 2 * k ≤ n then n - 2 * k else 2 * k - n
  have hdiff_le : diff ≤ n := by
    dsimp only [diff]
    split <;> omega
  have hsq_diff : (10000 * 2401 * diff) * (10000 * 2401 * diff) ≤
      100000000 * 2401 * (2500 * n * k * (n - k) + 2401 * n * n) := by
    have hd_sq : diff * diff ≤ n * n := Nat.mul_le_mul hdiff_le hdiff_le
    have hstep : (10000 * 2401 * diff) * (10000 * 2401 * diff) =
        100000000 * 2401 * (2401 * (diff * diff)) := by
      ac_rfl
    rw [hstep]
    apply Nat.mul_le_mul_left
    have h1 : 2401 * (diff * diff) ≤ 2401 * (n * n) := Nat.mul_le_mul_left 2401 hd_sq
    have h2 : 2401 * (n * n) = 2401 * n * n := by rw [Nat.mul_assoc]
    omega
  have hR_ge : 10000 * 2401 * diff ≤ R := le_isqrtFloor_of_sq_le hsq_diff
  have hR_int : 10000 * 2401 * (diff : Int) ≤ (R : Int) := by
    have := Int.ofNat_le.mpr hR_ge
    simpa [Int.natCast_mul] using this
  have hdiff_abs1 : (n : Int) - 2 * (k : Int) ≤ (diff : Int) := by
    dsimp only [diff]; split <;> omega
  have hdiff_abs2 : 2 * (k : Int) - (n : Int) ≤ (diff : Int) := by
    dsimp only [diff]; split <;> omega
  have hid : (T_center : Int) * (n : Int) - 10000 * (k : Int) * (D : Int) =
      10000 * 2401 * (n : Int) * ((n : Int) - 2 * (k : Int)) := by
    have hc10000 : ((10000 : Nat) : Int) = 10000 := rfl
    have hc1250 : ((1250 : Nat) : Int) = 1250 := rfl
    have hc2401 : ((2401 : Nat) : Int) = 2401 := rfl
    have hc4802 : ((4802 : Nat) : Int) = 4802 := rfl
    have h1 : (T_center : Int) * (n : Int) =
        1250 * 10000 * (n : Int) * (n : Int) * (k : Int) + 10000 * 2401 * (n : Int) * (n : Int) := by
      dsimp only [T_center]
      simp only [Int.natCast_mul, Int.natCast_add, hc10000, hc1250, hc2401]
      rw [Int.mul_add, Int.add_mul]
      ac_rfl
    have h2 : 10000 * (k : Int) * (D : Int) =
        1250 * 10000 * (n : Int) * (n : Int) * (k : Int) + 10000 * 2401 * (n : Int) * (2 * (k : Int)) := by
      dsimp only [D]
      simp only [Int.natCast_mul, Int.natCast_add, hc1250, hc4802]
      rw [Int.mul_add, Int.mul_add]
      have ha : 10000 * (k : Int) * ((n : Int) * (1250 * (n : Int))) =
          1250 * 10000 * (n : Int) * (n : Int) * (k : Int) := by ac_rfl
      have hb : 10000 * (k : Int) * ((n : Int) * 4802) =
          10000 * 2401 * (n : Int) * (2 * (k : Int)) := by
        have h4802 : (4802 : Int) = 2401 * 2 := by omega
        rw [h4802]; ac_rfl
      rw [ha, hb]
    rw [h1, h2, Int.mul_sub]
    omega
  have hRn_ge1 : 10000 * 2401 * (n : Int) * ((n : Int) - 2 * (k : Int)) ≤ (R : Int) * (n : Int) := by
    have h1 := Int.mul_le_mul_of_nonneg_left hdiff_abs1 (by omega : (0 : Int) ≤ 10000 * 2401 * (n : Int))
    have h2 : 10000 * 2401 * (n : Int) * (diff : Int) = (10000 * 2401 * (diff : Int)) * (n : Int) := by ac_rfl
    have hm := Int.mul_le_mul_of_nonneg_right hR_int (by omega : (0 : Int) ≤ (n : Int))
    rw [← h2] at hm
    exact Int.le_trans h1 hm
  have hRn_ge2 : 10000 * 2401 * (n : Int) * (2 * (k : Int) - (n : Int)) ≤ (R : Int) * (n : Int) := by
    have h1 := Int.mul_le_mul_of_nonneg_left hdiff_abs2 (by omega : (0 : Int) ≤ 10000 * 2401 * (n : Int))
    have h2 : 10000 * 2401 * (n : Int) * (diff : Int) = (10000 * 2401 * (diff : Int)) * (n : Int) := by ac_rfl
    have hm := Int.mul_le_mul_of_nonneg_right hR_int (by omega : (0 : Int) ≤ (n : Int))
    rw [← h2] at hm
    exact Int.le_trans h1 hm
  have hneg_id : 10000 * (k : Int) * (D : Int) - (T_center : Int) * (n : Int) =
      10000 * 2401 * (n : Int) * (2 * (k : Int) - (n : Int)) := by
    have h1 : 10000 * 2401 * (n : Int) * (2 * (k : Int) - (n : Int)) =
        -(10000 * 2401 * (n : Int) * ((n : Int) - 2 * (k : Int))) := by
      rw [← Int.mul_neg]; congr 1; omega
    rw [h1, ← hid]
    omega
  have hlo_cross : ((T_center : Int) - (R : Int)) * (n : Int) ≤ (10000 * (k : Int)) * (D : Int) := by
    rw [Int.sub_mul]
    omega
  have hhi_cross : (10000 * (k : Int)) * (D : Int) ≤ ((T_center : Int) + (R : Int)) * (n : Int) := by
    rw [Int.add_mul]
    omega
  have hlo_raw := roundDivToEven_mono_rat ((T_center : Int) - (R : Int)) (10000 * (k : Int)) D n hD_pos hn hlo_cross
  have hhi_raw := roundDivToEven_mono_rat (10000 * (k : Int)) ((T_center : Int) + (R : Int)) n D hn hD_pos hhi_cross
  change clamp01Bps (roundDivToEven ((T_center : Int) - (R : Int)) D) ≤ mle ∧
    mle ≤ clamp01Bps (roundDivToEven ((T_center : Int) + (R : Int)) D)
  constructor
  · unfold clamp01Bps clampInt; omega
  · unfold clamp01Bps clampInt; omega

/-! ### Unbiased `pass@k` Estimator -/

/-- Falling product `∏_{i=0}^{k-1} (m - i)`. -/
def fallingProd (m : Nat) : Nat → Nat
  | 0 => 1
  | k + 1 => fallingProd m k * (m - k)

private theorem fallingProd_pos {m k : Nat} (hk : k ≤ m) : 0 < fallingProd m k := by
  induction k with
  | zero => simp [fallingProd]
  | succ j ih =>
    simp only [fallingProd]
    exact Nat.mul_pos (ih (by omega)) (by omega)

private theorem fallingProd_mono {m1 m2 : Nat} (k : Nat) (h : m1 ≤ m2) :
    fallingProd m1 k ≤ fallingProd m2 k := by
  induction k with
  | zero => simp [fallingProd]
  | succ j ih =>
    simp only [fallingProd]
    exact Nat.mul_le_mul ih (by omega)

private theorem fallingProd_zero_base {k : Nat} (hk : 1 ≤ k) : fallingProd 0 k = 0 := by
  cases k with
  | zero => omega
  | succ j => simp [fallingProd]

/-- Unbiased `pass@k` estimator `1 - C(n - c, k) / C(n, k)` in `[0, 10000]` bps. -/
def passAtKBps (n c k : Nat) : Int :=
  if n == 0 || k == 0 || k > n then 0
  else
    let c' := min c n
    let prodTotal := fallingProd n k
    let prodFail := fallingProd (n - c') k
    roundDivToEven (10000 * ((prodTotal : Int) - (prodFail : Int))) prodTotal

theorem passAtK_bounds (n c k : Nat) :
    0 ≤ passAtKBps n c k ∧ passAtKBps n c k ≤ 10000 := by
  unfold passAtKBps
  dsimp only
  split
  · omega
  · rename_i hbad
    have hkn : k ≤ n := by
      by_cases hgt : k > n
      · simp [hgt] at hbad
      · omega
    have hpos : 0 < fallingProd n k := fallingProd_pos hkn
    have hle : fallingProd (n - min c n) k ≤ fallingProd n k :=
      fallingProd_mono k (by omega)
    constructor
    · exact roundDivToEven_nonneg _ _ (by omega)
    · apply roundDivToEven_le_bound _ (fallingProd n k) 10000 hpos (by omega)
      rw [Int.natCast_mul]
      have hdiff : (fallingProd n k : Int) - (fallingProd (n - min c n) k : Int) ≤ (fallingProd n k : Int) := by
        omega
      exact Int.mul_le_mul_of_nonneg_left hdiff (by omega)

theorem passAtK_zero (n k : Nat) : passAtKBps n 0 k = 0 := by
  unfold passAtKBps
  dsimp only
  split
  · rfl
  · simp [Nat.sub_zero, Int.sub_self, roundDivToEven_zero]

theorem passAtK_all_pass (n k : Nat) (hn : 0 < n) (hk1 : 1 ≤ k) (hkn : k ≤ n) :
    passAtKBps n n k = 10000 := by
  unfold passAtKBps
  dsimp only
  have hn0 : (n == 0) = false := by cases n with | zero => omega | succ _ => rfl
  have hk0 : (k == 0) = false := by cases k with | zero => omega | succ _ => rfl
  have hnotgt : decide (k > n) = false := decide_eq_false (by omega)
  simp only [hn0, hk0, hnotgt, Bool.false_or, Bool.false_eq_true, ↓reduceIte,
    Nat.min_self, Nat.sub_self]
  rw [fallingProd_zero_base hk1]
  have hpos : 0 < fallingProd n k := fallingProd_pos hkn
  simp only [Int.natCast_zero, Int.sub_zero]
  exact roundDivToEven_exact_mul 10000 (fallingProd n k) hpos

private theorem passAtK_step_k (n c k : Nat) (hk1 : 1 ≤ k) (hk_next : k + 1 ≤ n) :
    passAtKBps n c k ≤ passAtKBps n c (k + 1) := by
  unfold passAtKBps
  dsimp only
  have hn0 : (n == 0) = false := by cases n with | zero => omega | succ _ => rfl
  have hk0 : (k == 0) = false := by cases k with | zero => omega | succ _ => rfl
  have hk1_0 : ((k + 1) == 0) = false := rfl
  have hng1 : decide (k > n) = false := decide_eq_false (by omega)
  have hng2 : decide (k + 1 > n) = false := decide_eq_false (by omega)
  simp only [hn0, hk0, hk1_0, hng1, hng2, Bool.false_or, Bool.false_eq_true, ↓reduceIte]
  let c' := min c n
  let pt := fallingProd n k
  let pf := fallingProd (n - c') k
  have hpt_pos : 0 < pt := fallingProd_pos (by omega)
  have hnk_pos : 0 < n - k := by omega
  have hpt1_pos : 0 < fallingProd n (k + 1) := fallingProd_pos hk_next
  have hpt_step : fallingProd n (k + 1) = pt * (n - k) := rfl
  have hpf_step : fallingProd (n - c') (k + 1) = pf * (n - c' - k) := rfl
  have hfactor : n - c' - k ≤ n - k := by omega
  apply roundDivToEven_mono_rat _ _ pt (fallingProd n (k + 1)) hpt_pos hpt1_pos
  rw [hpt_step, hpf_step]
  have h1 : pf * (n - c' - k) ≤ pf * (n - k) := Nat.mul_le_mul_left pf hfactor
  have h1_int : (pf : Int) * ((n - c' - k : Nat) : Int) ≤ (pf : Int) * ((n - k : Nat) : Int) := by
    have := Int.ofNat_le.mpr h1
    simpa [Int.natCast_mul] using this
  have hpt_nonneg : 0 ≤ (pt : Int) := by omega
  have hmul : 10000 * ((pt : Int) * (pf : Int) * ((n - c' - k : Nat) : Int)) ≤
      10000 * ((pt : Int) * (pf : Int) * ((n - k : Nat) : Int)) := by
    apply Int.mul_le_mul_of_nonneg_left _ (by omega)
    rw [Int.mul_assoc (pt : Int), Int.mul_assoc (pt : Int)]
    exact Int.mul_le_mul_of_nonneg_left h1_int hpt_nonneg
  simp only [Int.natCast_mul, Int.mul_sub, Int.sub_mul] at hmul ⊢
  have hid1 : 10000 * (pt : Int) * ((pt : Int) * ((n - k : Nat) : Int)) -
      10000 * (pf : Int) * ((pt : Int) * ((n - k : Nat) : Int)) =
      10000 * ((pt : Int) * (pt : Int) * ((n - k : Nat) : Int)) -
      10000 * ((pt : Int) * (pf : Int) * ((n - k : Nat) : Int)) := by
    ac_rfl
  have hid2 : 10000 * ((pt : Int) * ((n - k : Nat) : Int)) * (pt : Int) -
      10000 * ((pf : Int) * ((n - c' - k : Nat) : Int)) * (pt : Int) =
      10000 * ((pt : Int) * (pt : Int) * ((n - k : Nat) : Int)) -
      10000 * ((pt : Int) * (pf : Int) * ((n - c' - k : Nat) : Int)) := by
    ac_rfl
  rw [hid1, hid2]
  omega

theorem passAtK_monotone_k (n c k1 k2 : Nat)
    (hk1 : 1 ≤ k1) (hk12 : k1 ≤ k2) (hk2n : k2 ≤ n) :
    passAtKBps n c k1 ≤ passAtKBps n c k2 := by
  have hdiff : ∀ d : Nat, k1 + d ≤ n → passAtKBps n c k1 ≤ passAtKBps n c (k1 + d) := by
    intro d
    induction d with
    | zero => intro _; exact Int.le_refl _
    | succ d ih =>
      intro hkd
      have hprev := ih (by omega)
      have hstep := passAtK_step_k n c (k1 + d) (by omega) (by omega)
      exact Int.le_trans hprev hstep
  have h := hdiff (k2 - k1) (by omega)
  have hkeq : k1 + (k2 - k1) = k2 := by omega
  rw [hkeq] at h
  exact h

/-! ### Cliff's Delta Effect Size (`[-10000, 10000]` bps) -/

def cliffsGtCount (xs ys : List Int) : Nat :=
  xs.foldl (fun acc x => acc + ys.countP (fun y => decide (y < x))) 0

def cliffsLtCount (xs ys : List Int) : Nat :=
  xs.foldl (fun acc x => acc + ys.countP (fun y => decide (x < y))) 0

/-- Exact Cliff's delta effect size `(#(x > y) - #(x < y)) / (|xs| * |ys|)` in `[-10000, 10000]` bps. -/
def cliffsDeltaBps (xs ys : List Int) : Int :=
  let gt := cliffsGtCount xs ys
  let lt := cliffsLtCount xs ys
  roundDivToEven (10000 * ((gt : Int) - (lt : Int))) (xs.length * ys.length)

private theorem countP_le_len {α : Type} (p : α → Bool) (xs : List α) :
    xs.countP p ≤ xs.length := by
  induction xs with
  | nil => simp
  | cons x xs ih =>
    simp only [List.countP_cons, List.length_cons]
    cases p x <;> simp <;> omega

private theorem foldl_countP_eq {α β : Type} (f : α → List β → Nat) (xs : List α) (ys : List β) (init : Nat) :
    xs.foldl (fun acc x => acc + f x ys) init = init + xs.foldl (fun acc x => acc + f x ys) 0 := by
  induction xs generalizing init with
  | nil => simp
  | cons x xs ih =>
    simp only [List.foldl_cons]
    rw [ih (init + f x ys), ih (0 + f x ys)]
    omega

private theorem cliffsGtCount_le (xs ys : List Int) :
    cliffsGtCount xs ys ≤ xs.length * ys.length := by
  unfold cliffsGtCount
  induction xs with
  | nil => simp
  | cons x rest ih =>
    simp only [List.foldl_cons, List.length_cons]
    rw [foldl_countP_eq]
    have hc := countP_le_len (fun y => decide (y < x)) ys
    rw [Nat.add_mul, Nat.one_mul]
    omega

private theorem cliffsLtCount_le (xs ys : List Int) :
    cliffsLtCount xs ys ≤ xs.length * ys.length := by
  unfold cliffsLtCount
  induction xs with
  | nil => simp
  | cons x rest ih =>
    simp only [List.foldl_cons, List.length_cons]
    rw [foldl_countP_eq]
    have hc := countP_le_len (fun y => decide (x < y)) ys
    rw [Nat.add_mul, Nat.one_mul]
    omega

private theorem cliffsLtCount_cons_right (ys : List Int) (x : Int) (rest : List Int) :
    cliffsLtCount ys (x :: rest) =
      ys.countP (fun y => decide (y < x)) + cliffsLtCount ys rest := by
  unfold cliffsLtCount
  have hgen : ∀ l : List Int, ∀ i1 i2 : Nat,
      l.foldl (fun acc y => acc + (x :: rest).countP (fun z => decide (y < z))) (i1 + i2) =
        i1 + l.countP (fun y => decide (y < x)) +
          l.foldl (fun acc y => acc + rest.countP (fun z => decide (y < z))) i2 := by
    intro l
    induction l with
    | nil => intro i1 i2; simp
    | cons y ys' ih =>
      intro i1 i2
      rw [List.foldl_cons, List.foldl_cons]
      by_cases hyx : y < x
      · have hcy : (x :: rest).countP (fun z => decide (y < z)) =
            1 + rest.countP (fun z => decide (y < z)) := by
          rw [List.countP_cons]
          simp [hyx]
          omega
        have hc2 : (y :: ys').countP (fun w => decide (w < x)) =
            ys'.countP (fun w => decide (w < x)) + 1 := by
          rw [List.countP_cons]
          simp [hyx]
        rw [hcy, hc2]
        have hstep : i1 + i2 + (1 + rest.countP (fun z => decide (y < z))) =
            (i1 + 1) + (i2 + rest.countP (fun z => decide (y < z))) := by omega
        rw [hstep, ih (i1 + 1) (i2 + rest.countP (fun z => decide (y < z)))]
        omega
      · have hcy : (x :: rest).countP (fun z => decide (y < z)) =
            rest.countP (fun z => decide (y < z)) := by
          rw [List.countP_cons]
          simp [hyx]
        have hc2 : (y :: ys').countP (fun w => decide (w < x)) =
            ys'.countP (fun w => decide (w < x)) := by
          rw [List.countP_cons]
          simp [hyx]
        rw [hcy, hc2]
        have hstep : i1 + i2 + rest.countP (fun z => decide (y < z)) =
            i1 + (i2 + rest.countP (fun z => decide (y < z))) := by omega
        rw [hstep, ih i1 (i2 + rest.countP (fun z => decide (y < z)))]
  simpa using hgen ys 0 0

private theorem cliffsGtCount_swap (xs ys : List Int) :
    cliffsGtCount xs ys = cliffsLtCount ys xs := by
  induction xs with
  | nil =>
    unfold cliffsGtCount cliffsLtCount
    induction ys with
    | nil => rfl
    | cons y rest ih =>
      simp only [List.foldl_cons, List.countP_nil, Nat.add_zero]
      exact ih
  | cons x rest ih =>
    unfold cliffsGtCount
    simp only [List.foldl_cons]
    rw [foldl_countP_eq, Nat.zero_add]
    change ys.countP (fun y => decide (y < x)) + cliffsGtCount rest ys = _
    rw [ih, cliffsLtCount_cons_right]

theorem cliffsDelta_bounds (xs ys : List Int) :
    -10000 ≤ cliffsDeltaBps xs ys ∧ cliffsDeltaBps xs ys ≤ 10000 := by
  unfold cliffsDeltaBps
  dsimp only
  by_cases hden : xs.length * ys.length = 0
  · rw [hden, roundDivToEven_zero_den]
    omega
  · have hpos : 0 < xs.length * ys.length := Nat.pos_of_ne_zero hden
    have hgt := cliffsGtCount_le xs ys
    have hlt := cliffsLtCount_le xs ys
    by_cases h0 : 0 ≤ (cliffsGtCount xs ys : Int) - (cliffsLtCount xs ys : Int)
    · have hub : 10000 * ((cliffsGtCount xs ys : Int) - (cliffsLtCount xs ys : Int)) ≤
          ((10000 * (xs.length * ys.length) : Nat) : Int) := by
        rw [Int.natCast_mul]
        omega
      have hlo := roundDivToEven_nonneg (10000 * ((cliffsGtCount xs ys : Int) - (cliffsLtCount xs ys : Int)))
        (xs.length * ys.length) (by omega)
      have hhi := roundDivToEven_le_bound (10000 * ((cliffsGtCount xs ys : Int) - (cliffsLtCount xs ys : Int)))
        (xs.length * ys.length) 10000 hpos (by omega) hub
      omega
    · have hneg : (cliffsGtCount xs ys : Int) - (cliffsLtCount xs ys : Int) ≤ 0 := by omega
      have hlb : -((10000 * (xs.length * ys.length) : Nat) : Int) ≤
          10000 * ((cliffsGtCount xs ys : Int) - (cliffsLtCount xs ys : Int)) := by
        rw [Int.natCast_mul]
        omega
      have hlo := roundDivToEven_ge_neg_bound (10000 * ((cliffsGtCount xs ys : Int) - (cliffsLtCount xs ys : Int)))
        (xs.length * ys.length) 10000 hpos hlb (by omega)
      have hhi := roundDivToEven_nonpos (10000 * ((cliffsGtCount xs ys : Int) - (cliffsLtCount xs ys : Int)))
        (xs.length * ys.length) (by omega)
      omega

theorem cliffsDelta_antisymm (xs ys : List Int) :
    cliffsDeltaBps ys xs = -cliffsDeltaBps xs ys := by
  unfold cliffsDeltaBps
  dsimp only
  have h1 := cliffsGtCount_swap ys xs
  have h2 := cliffsGtCount_swap xs ys
  rw [h1, ← h2, Nat.mul_comm ys.length xs.length]
  have hneg : 10000 * ((cliffsLtCount xs ys : Int) - (cliffsGtCount xs ys : Int)) =
      -(10000 * ((cliffsGtCount xs ys : Int) - (cliffsLtCount xs ys : Int))) := by
    omega
  rw [hneg, roundDivToEven_neg]

/-! ### Exact Two-Sided Paired Sign / McNemar Test -/

/-- Exact two-sided binomial / McNemar p-value over discordant counts `(winsA, winsB)` in `[0, 10000]` bps. -/
def exactPairedSignPValueBps (winsA winsB : Nat) : Int :=
  let n := winsA + winsB
  if n == 0 then 10000
  else
    let k := min winsA winsB
    let tailSum := (List.range (k + 1)).foldl (fun acc i => acc + binom n i) 0
    clamp01Bps (roundDivToEven (10000 * 2 * (tailSum : Int)) (pow2 n))

theorem exactPairedSign_bounds (winsA winsB : Nat) :
    0 ≤ exactPairedSignPValueBps winsA winsB ∧
    exactPairedSignPValueBps winsA winsB ≤ 10000 := by
  unfold exactPairedSignPValueBps
  dsimp only
  split
  · omega
  · exact clamp01Bps_bounds _

theorem exactPairedSign_symmetric (a b : Nat) :
    exactPairedSignPValueBps a b = exactPairedSignPValueBps b a := by
  unfold exactPairedSignPValueBps
  dsimp only
  rw [Nat.add_comm a b, Nat.min_comm a b]

/-! ### Holm-Bonferroni Multiple-Comparison Adjustment -/

private def withIndexAux {α : Type} (i : Nat) : List α → List (Nat × α)
  | [] => []
  | x :: xs => (i, x) :: withIndexAux (i + 1) xs

private def holmStepDown (m rank : Nat) (prevMax : Int) : List (Nat × Int) → List (Nat × Int)
  | [] => []
  | (origIdx, p) :: rest =>
    let rem := m - rank
    let scaled := clamp01Bps (p * (rem : Int))
    let adj := max prevMax scaled
    (origIdx, adj) :: holmStepDown m (rank + 1) adj rest

/--
Step-down Holm-Bonferroni p-value adjustment in `[0, 10000]` bps.
Sorts clamped `(p, idx)` ascending, takes cumulative max of `clamp01Bps (p * (m - rank))`,
and restores original input order.
-/
def holmBonferroniBps (pValues : List Int) : List Int :=
  let m := pValues.length
  let clamped := pValues.map clamp01Bps
  let indexed := withIndexAux 0 clamped
  let sorted := indexed.mergeSort fun a b =>
    if a.2 != b.2 then a.2 ≤ b.2 else a.1 ≤ b.1
  let adjusted := holmStepDown m 0 0 sorted
  (List.range m).map fun i =>
    match adjusted.find? (fun pair => pair.1 == i) with
    | some (_, v) => v
    | none => 0

theorem holmBonferroni_length (pValues : List Int) :
    (holmBonferroniBps pValues).length = pValues.length := by
  unfold holmBonferroniBps
  simp [List.length_map, List.length_range]

private theorem withIndexAux_mem_spec (offset : Nat) (xs : List Int) :
    (∀ (idx : Nat) (p : Int), (idx, p) ∈ withIndexAux offset xs →
      offset ≤ idx ∧ idx < offset + xs.length ∧
      ∃ (j : Nat) (hj : j < xs.length), idx = offset + j ∧ p = xs[j]) ∧
    (∀ (j : Nat) (hj : j < xs.length), (offset + j, xs[j]) ∈ withIndexAux offset xs) := by
  induction xs generalizing offset with
  | nil =>
    constructor
    · intro _ _ h; cases h
    · intro j hj; simp at hj
  | cons x rest ih =>
    have hrec := ih (offset + 1)
    constructor
    · intro idx p hmem
      simp only [withIndexAux, List.mem_cons] at hmem
      rcases hmem with heq | hrest
      · injection heq with hidx hp
        subst hidx hp
        refine ⟨Nat.le_refl _, by simp, 0, by simp, rfl, rfl⟩
      · rcases hrec.1 idx p hrest with ⟨hle, hlt, j, hj, hidx_eq, hp_eq⟩
        refine ⟨by omega, by simp; omega, j + 1, by simp; omega, by omega, ?_⟩
        simpa using hp_eq
    · intro j hj
      cases j with
      | zero =>
        simp only [withIndexAux, Nat.add_zero, List.mem_cons]
        exact Or.inl rfl
      | succ k =>
        simp only [withIndexAux, List.mem_cons]
        right
        have hk : k < rest.length := by simp at hj; omega
        have hm := hrec.2 k hk
        have hidx : offset + 1 + k = offset + (k + 1) := by omega
        rw [hidx] at hm
        exact hm

private theorem holmStepDown_mem_bounds (m rank : Nat) (prevMax : Int) (xs : List (Nat × Int))
    (hprev : 0 ≤ prevMax ∧ prevMax ≤ 10000)
    {idx : Nat} {v : Int} (hmem : (idx, v) ∈ holmStepDown m rank prevMax xs) :
    0 ≤ v ∧ v ≤ 10000 := by
  induction xs generalizing rank prevMax with
  | nil => cases hmem
  | cons pair rest ih =>
    simp only [holmStepDown, List.mem_cons] at hmem
    have hsc := clamp01Bps_bounds (pair.2 * ((m - rank : Nat) : Int))
    have hadj : 0 ≤ max prevMax (clamp01Bps (pair.2 * ((m - rank : Nat) : Int))) ∧
        max prevMax (clamp01Bps (pair.2 * ((m - rank : Nat) : Int))) ≤ 10000 := by
      omega
    rcases hmem with heq | hrest
    · injection heq with _ hv
      subst hv
      exact hadj
    · exact ih (rank + 1) _ hadj hrest

private theorem holmStepDown_exists_for_mem (m rank : Nat) (prevMax : Int) (xs : List (Nat × Int))
    {idx : Nat} {p : Int} (hmem : (idx, p) ∈ xs) :
    ∃ v, (idx, v) ∈ holmStepDown m rank prevMax xs := by
  induction xs generalizing rank prevMax with
  | nil => cases hmem
  | cons pair rest ih =>
    simp only [holmStepDown, List.mem_cons]
    rcases List.mem_cons.mp hmem with rfl | hrest
    · exact ⟨_, Or.inl rfl⟩
    · rcases ih (rank + 1) _ hrest with ⟨v, hv⟩
      exact ⟨v, Or.inr hv⟩

private theorem holmStepDown_ge_input (m rank : Nat) (prevMax : Int) (xs : List (Nat × Int))
    (hprev : 0 ≤ prevMax)
    (hlen : rank + xs.length ≤ m)
    (hxs : ∀ (idx : Nat) (p : Int), (idx, p) ∈ xs → 0 ≤ p ∧ p ≤ 10000)
    {idx : Nat} {v : Int} (hmem : (idx, v) ∈ holmStepDown m rank prevMax xs) :
    ∃ p, (idx, p) ∈ xs ∧ p ≤ v := by
  induction xs generalizing rank prevMax with
  | nil => cases hmem
  | cons pair rest ih =>
    simp only [holmStepDown, List.mem_cons] at hmem
    have hpair := hxs pair.1 pair.2 (List.mem_cons.mpr (Or.inl rfl))
    have hrem_pos : 1 ≤ m - rank := by simp at hlen; omega
    have hmul : pair.2 ≤ pair.2 * ((m - rank : Nat) : Int) := by
      have hm : pair.2 * 1 ≤ pair.2 * ((m - rank : Nat) : Int) :=
        Int.mul_le_mul_of_nonneg_left (by omega) hpair.1
      simpa using hm
    have hcl_ge : pair.2 ≤ clamp01Bps (pair.2 * ((m - rank : Nat) : Int)) := by
      unfold clamp01Bps clampInt
      omega
    have hadj_ge : pair.2 ≤ max prevMax (clamp01Bps (pair.2 * ((m - rank : Nat) : Int))) := by
      omega
    rcases hmem with heq | hrest
    · injection heq with hidx hv
      subst hidx hv
      exact ⟨pair.2, List.mem_cons.mpr (Or.inl rfl), hadj_ge⟩
    · have hadj_0 : 0 ≤ max prevMax (clamp01Bps (pair.2 * ((m - rank : Nat) : Int))) := by omega
      have hrest_spec : ∀ (i : Nat) (q : Int), (i, q) ∈ rest → 0 ≤ q ∧ q ≤ 10000 :=
        fun i q hq => hxs i q (List.mem_cons.mpr (Or.inr hq))
      have hrec := ih (rank + 1) _ hadj_0 (by simp at hlen; omega) hrest_spec hrest
      rcases hrec with ⟨p, hp_mem, hp_le⟩
      exact ⟨p, List.mem_cons.mpr (Or.inr hp_mem), hp_le⟩

private theorem withIndexAux_length {α : Type} (offset : Nat) (xs : List α) :
    (withIndexAux offset xs).length = xs.length := by
  induction xs generalizing offset with
  | nil => simp [withIndexAux]
  | cons _ rest ih => simp [withIndexAux, ih (offset + 1)]

private theorem holmBonferroni_mem_bounds (pValues : List Int) {v : Int}
    (hv : v ∈ holmBonferroniBps pValues) : 0 ≤ v ∧ v ≤ 10000 := by
  unfold holmBonferroniBps at hv
  dsimp only at hv
  rcases List.mem_map.mp hv with ⟨k, _, hk_eq⟩
  rw [← hk_eq]
  cases hfind : (holmStepDown pValues.length 0 0 ((withIndexAux 0 (pValues.map clamp01Bps)).mergeSort
      fun a b => if a.2 != b.2 then a.2 ≤ b.2 else a.1 ≤ b.1)).find? (fun pair => pair.1 == k) with
  | none => dsimp only; omega
  | some pair =>
    have hmem := List.mem_of_find?_eq_some hfind
    exact holmStepDown_mem_bounds pValues.length 0 0 _ (by omega) hmem

theorem holmBonferroni_bounds (pValues : List Int) (i : Nat)
    (hi : i < (holmBonferroniBps pValues).length) :
    0 ≤ (holmBonferroniBps pValues)[i] ∧ (holmBonferroniBps pValues)[i] ≤ 10000 :=
  holmBonferroni_mem_bounds pValues (List.getElem_mem hi)

theorem holmBonferroni_ge_input (pValues : List Int) (i : Nat) (hi : i < pValues.length) :
    clamp01Bps pValues[i] ≤
      (holmBonferroniBps pValues)[i]'(by rw [holmBonferroni_length]; exact hi) := by
  unfold holmBonferroniBps
  dsimp only
  simp only [List.getElem_map, List.getElem_range]
  let clamped := pValues.map clamp01Bps
  let indexed := withIndexAux 0 clamped
  let cmp : Nat × Int → Nat × Int → Bool := fun a b => if a.2 != b.2 then a.2 ≤ b.2 else a.1 ≤ b.1
  let sorted := indexed.mergeSort cmp
  let adjusted := holmStepDown pValues.length 0 0 sorted
  have hi_cl : i < clamped.length := by simp [clamped, hi]
  have hmem_idx : (i, clamped[i]) ∈ indexed := by
    simpa [Nat.zero_add] using (withIndexAux_mem_spec 0 clamped).2 i hi_cl
  have hmem_sort : (i, clamped[i]) ∈ sorted := (List.mem_mergeSort).mpr hmem_idx
  have hex_adj : ∃ v, (i, v) ∈ adjusted :=
    holmStepDown_exists_for_mem pValues.length 0 0 sorted hmem_sort
  cases hfind : adjusted.find? (fun pair => pair.1 == i) with
  | none =>
    exfalso
    rcases hex_adj with ⟨v, hv⟩
    have hnone := (List.find?_eq_none.mp hfind) (i, v) hv
    simp at hnone
  | some pair =>
    have hkey : (pair.1 == i) = true := List.find?_some (p := fun p : Nat × Int => p.1 == i) hfind
    have hp1 : pair.1 = i := by simpa using hkey
    have hmem_adj : (pair.1, pair.2) ∈ adjusted := List.mem_of_find?_eq_some hfind
    have hlen : 0 + sorted.length ≤ pValues.length := by
      have hperm : sorted.length = indexed.length := (List.mergeSort_perm indexed cmp).length_eq
      rw [Nat.zero_add, hperm, withIndexAux_length]
      simp [clamped]
    have hbounds : ∀ (idx : Nat) (p : Int), (idx, p) ∈ sorted → 0 ≤ p ∧ p ≤ 10000 := by
      intro idx p hp_sort
      have hp_idx : (idx, p) ∈ indexed := (List.mem_mergeSort).mp hp_sort
      rcases (withIndexAux_mem_spec 0 clamped).1 idx p hp_idx with ⟨_, _, j, hj, _, hp_eq⟩
      rw [hp_eq]
      have hcl_mem : clamped[j] ∈ clamped := List.getElem_mem hj
      rcases List.mem_map.mp hcl_mem with ⟨x, _, hx_eq⟩
      rw [← hx_eq]
      exact clamp01Bps_bounds x
    rcases holmStepDown_ge_input pValues.length 0 0 sorted (by omega) hlen hbounds hmem_adj with
      ⟨p, hp_sort, hp_le⟩
    have hp_idx : (pair.1, p) ∈ indexed := (List.mem_mergeSort).mp hp_sort
    rcases (withIndexAux_mem_spec 0 clamped).1 pair.1 p hp_idx with ⟨_, _, j, hj, hidx_eq, hp_eq⟩
    have hj_eq : j = i := by omega
    subst hj_eq
    have hcl_eq : clamped[j] = clamp01Bps pValues[j] := by
      simp [clamped]
    rw [hp_eq, hcl_eq] at hp_le
    exact hp_le

/-! ### Pipeline Isolation (`SuiteRecord` & Official Live Filtering) -/

/-- Run record stored in the PandaBench benchmark database / report pipeline. -/
structure SuiteRecord where
  isHistoricalImport : Bool
  isComplete : Bool
  modelKey : String
  compositeBps : Int
  deriving DecidableEq, Repr

/-- Official live leaderboard eligibility predicate: only complete non-historical runs qualify. -/
def isOfficialLive (r : SuiteRecord) : Bool :=
  !r.isHistoricalImport && r.isComplete

/-- Filter a suite record list down to official live comparable records. -/
def filterOfficialLive (records : List SuiteRecord) : List SuiteRecord :=
  records.filter isOfficialLive

theorem historical_never_official_live (records : List SuiteRecord) {r : SuiteRecord}
    (hr : r ∈ filterOfficialLive records) : r.isHistoricalImport = false := by
  unfold filterOfficialLive isOfficialLive at hr
  have hf := (List.mem_filter.mp hr).2
  simp only [Bool.and_eq_true, Bool.not_eq_true'] at hf
  exact hf.1

theorem incomplete_never_official_live (records : List SuiteRecord) {r : SuiteRecord}
    (hr : r ∈ filterOfficialLive records) : r.isComplete = true := by
  unfold filterOfficialLive isOfficialLive at hr
  have hf := (List.mem_filter.mp hr).2
  simp only [Bool.and_eq_true] at hf
  exact hf.2

theorem not_mem_filterOfficialLive_of_historical (records : List SuiteRecord) {r : SuiteRecord}
    (hh : r.isHistoricalImport = true) : r ∉ filterOfficialLive records := by
  intro hmem
  have := historical_never_official_live records hmem
  rw [hh] at this
  cases this

theorem not_mem_filterOfficialLive_of_incomplete (records : List SuiteRecord) {r : SuiteRecord}
    (hi : r.isComplete = false) : r ∉ filterOfficialLive records := by
  intro hmem
  have := incomplete_never_official_live records hmem
  rw [hi] at this
  cases this

end ModelBench
