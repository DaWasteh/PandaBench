import ModelBench.FixedPoint

namespace ModelBench

/-- Arithmetic mean composite across clamped `[0, 10000]` pillar scores (`0` if empty). -/
def arithmeticCompositeBps (pillars : List Int) : Int :=
  if pillars.isEmpty then 0
  else
    let sum := pillars.foldl (fun acc p => acc + clamp01Bps p) 0
    roundDivToEven sum pillars.length

/--
Exact harmonic mean composite across clamped `[0, 10000]` pillar scores:
returns `0` if `pillars` is empty or any clamped pillar is `≤ 0`.
Uses the exact integer common-denominator form `K * P / ∑ (P / p_i)` where `P = ∏ p_i`.
-/
def harmonicCompositeBps (pillars : List Int) : Int :=
  let cs := pillars.map clamp01Bps
  if cs.isEmpty || cs.any (fun p => decide (p ≤ 0)) then 0
  else
    let ps : List Nat := cs.map Int.natAbs
    let P : Nat := ps.foldl (fun (acc p : Nat) => acc * p) 1
    let denomSum : Nat := ps.foldl (fun (acc p : Nat) => acc + P / p) 0
    clamp01Bps (roundDivToEven ((ps.length : Int) * (P : Int)) denomSum)

private def sumNat : List Nat → Nat
  | [] => 0
  | x :: xs => x + sumNat xs

private def prodNat : List Nat → Nat
  | [] => 1
  | x :: xs => x * prodNat xs

private def sumInt : List Int → Int
  | [] => 0
  | x :: xs => x + sumInt xs

private theorem foldl_add_nat_eq (xs : List Nat) (init : Nat) :
    xs.foldl (· + ·) init = init + sumNat xs := by
  induction xs generalizing init with
  | nil => simp [sumNat]
  | cons x xs ih =>
    simp only [List.foldl_cons, sumNat]
    rw [ih (init + x)]
    omega

private theorem foldl_mul_nat_eq (xs : List Nat) (init : Nat) :
    xs.foldl (· * ·) init = init * prodNat xs := by
  induction xs generalizing init with
  | nil => simp [prodNat]
  | cons x xs ih =>
    simp only [List.foldl_cons, prodNat]
    rw [ih (init * x), Nat.mul_assoc]

private theorem foldl_add_div_eq (P : Nat) (xs : List Nat) (init : Nat) :
    xs.foldl (fun acc p => acc + P / p) init = init + sumNat (xs.map (fun p => P / p)) := by
  induction xs generalizing init with
  | nil => simp [sumNat]
  | cons x xs ih =>
    simp only [List.foldl_cons, List.map_cons, sumNat]
    rw [ih (init + P / x)]
    omega

private theorem foldl_add_clamped_eq (xs : List Int) (init : Int) :
    xs.foldl (fun acc p => acc + clamp01Bps p) init = init + sumInt (xs.map clamp01Bps) := by
  induction xs generalizing init with
  | nil => simp [sumInt]
  | cons x xs ih =>
    simp only [List.foldl_cons, List.map_cons, sumInt]
    rw [ih (init + clamp01Bps x)]
    omega

private theorem sumInt_map_clamp_bounds (xs : List Int) :
    0 ≤ sumInt (xs.map clamp01Bps) ∧ sumInt (xs.map clamp01Bps) ≤ ((xs.length * 10000 : Nat) : Int) := by
  induction xs with
  | nil => simp [sumInt]
  | cons x xs ih =>
    simp only [List.map_cons, sumInt, List.length_cons]
    have hx := clamp01Bps_bounds x
    have hmul : ((xs.length + 1) * 10000 : Nat) = xs.length * 10000 + 10000 := by
      rw [Nat.add_mul, Nat.one_mul]
    rw [hmul, Int.natCast_add]
    omega

theorem arithmeticComposite_bounds (pillars : List Int) :
    0 ≤ arithmeticCompositeBps pillars ∧ arithmeticCompositeBps pillars ≤ 10000 := by
  unfold arithmeticCompositeBps
  dsimp only
  split
  · omega
  · rename_i hne
    have hpos : 0 < pillars.length := by
      cases pillars with
      | nil => simp at hne
      | cons _ _ => simp
    rw [foldl_add_clamped_eq, Int.zero_add]
    have hb := sumInt_map_clamp_bounds pillars
    constructor
    · exact roundDivToEven_nonneg _ _ hb.1
    · apply roundDivToEven_le_bound _ pillars.length 10000 hpos hb.1
      rw [Nat.mul_comm]
      exact hb.2

theorem harmonicComposite_bounds (pillars : List Int) :
    0 ≤ harmonicCompositeBps pillars ∧ harmonicCompositeBps pillars ≤ 10000 := by
  unfold harmonicCompositeBps
  dsimp only
  split
  · omega
  · exact clamp01Bps_bounds _

theorem harmonicComposite_zero_if_clamped_nonpos (pillars : List Int)
    {p : Int} (hp : p ∈ pillars) (hle : clamp01Bps p ≤ 0) :
    harmonicCompositeBps pillars = 0 := by
  unfold harmonicCompositeBps
  dsimp only
  have hmem : clamp01Bps p ∈ pillars.map clamp01Bps := List.mem_map.mpr ⟨p, hp, rfl⟩
  have hany : (pillars.map clamp01Bps).any (fun c => decide (c ≤ 0)) = true :=
    List.any_eq_true.mpr ⟨clamp01Bps p, hmem, decide_eq_true hle⟩
  simp [hany]

theorem harmonicComposite_zero_if_zero_pillar (pillars : List Int)
    {p : Int} (hp : p ∈ pillars) (hle : p ≤ 0) :
    harmonicCompositeBps pillars = 0 := by
  have hclamp : clamp01Bps p ≤ 0 := by
    unfold clamp01Bps clampInt
    omega
  exact harmonicComposite_zero_if_clamped_nonpos pillars hp hclamp

private theorem mem_dvd_prodNat {x : Nat} {xs : List Nat} (hx : x ∈ xs) : x ∣ prodNat xs := by
  induction xs with
  | nil => cases hx
  | cons y rest ih =>
    simp only [prodNat]
    rcases List.mem_cons.mp hx with rfl | hrest
    · exact Nat.dvd_mul_right x (prodNat rest)
    · exact Nat.dvd_mul_left_of_dvd (ih hrest) y

private theorem prodNat_pos {xs : List Nat} (hpos : ∀ x ∈ xs, 0 < x) : 0 < prodNat xs := by
  induction xs with
  | nil => simp [prodNat]
  | cons y rest ih =>
    simp only [prodNat]
    exact Nat.mul_pos (hpos y (List.mem_cons.mpr (Or.inl rfl)))
      (ih (fun z hz => hpos z (List.mem_cons.mpr (Or.inr hz))))

private theorem pair_harmonic_ineq (P x y : Nat) (hdx : x ∣ P) (hdy : y ∣ P) :
    2 * P ≤ x * (P / y) + y * (P / x) := by
  have hpx : x * (P / x) = P := Nat.mul_div_cancel' hdx
  have hpy : y * (P / y) = P := Nat.mul_div_cancel' hdy
  let u : Int := ((x * (P / y) : Nat) : Int)
  let v : Int := ((y * (P / x) : Nat) : Int)
  have huv : u * v = (P : Int) * (P : Int) := by
    have hnat : (x * (P / y)) * (y * (P / x)) = P * P := by
      calc
        (x * (P / y)) * (y * (P / x)) = (x * (P / x)) * (y * (P / y)) := by ac_rfl
        _ = P * P := by rw [hpx, hpy]
    have := congrArg (fun n : Nat => (n : Int)) hnat
    simpa [u, v, Int.natCast_mul] using this
  have hsq : 0 ≤ (u - v) * (u - v) := by
    by_cases h : 0 ≤ u - v
    · exact Int.mul_nonneg h h
    · have hn : 0 ≤ -(u - v) := by omega
      rw [← Int.neg_mul_neg]
      exact Int.mul_nonneg hn hn
  have hid : (u + v) * (u + v) = (u - v) * (u - v) + 4 * (u * v) := by
    rw [Int.add_mul, Int.mul_add, Int.mul_add, Int.sub_mul, Int.mul_sub, Int.mul_sub, Int.mul_comm v u]
    omega
  have h4p : 4 * ((P : Int) * (P : Int)) ≤ (u + v) * (u + v) := by
    rw [hid, huv]
    omega
  by_cases hle : 2 * (P : Int) ≤ u + v
  · exact Int.ofNat_le.mp (by simpa [u, v] using hle)
  · exfalso
    have hlt : u + v < 2 * (P : Int) := by omega
    have hu0 : 0 ≤ u := by omega
    have hv0 : 0 ≤ v := by omega
    have hmul_lt : (u + v) * (u + v) < (2 * (P : Int)) * (2 * (P : Int)) := by
      have h1 : (u + v) * (u + v) ≤ (u + v) * (2 * (P : Int)) :=
        Int.mul_le_mul_of_nonneg_left (by omega) (by omega)
      have h2 : (u + v) * (2 * (P : Int)) < (2 * (P : Int)) * (2 * (P : Int)) := by
        by_cases hp0 : (P : Int) = 0
        · omega
        · exact Int.mul_lt_mul_of_pos_right hlt (by omega)
      exact Int.lt_of_le_of_lt h1 h2
    have h2p : (2 * (P : Int)) * (2 * (P : Int)) = 4 * ((P : Int) * (P : Int)) := by
      rw [Int.mul_assoc, Int.mul_comm (P : Int) (2 * (P : Int)), Int.mul_assoc]
      omega
    omega

private theorem cross_sum_ge (P x : Nat) (xs : List Nat) (hdx : x ∣ P)
    (hxs : ∀ y ∈ xs, y ∣ P) :
    2 * xs.length * P ≤ x * sumNat (xs.map (fun y => P / y)) + sumNat xs * (P / x) := by
  induction xs with
  | nil => simp [sumNat]
  | cons y rest ih =>
    simp only [List.length_cons, List.map_cons, sumNat]
    have hdy : y ∣ P := hxs y (List.mem_cons.mpr (Or.inl rfl))
    have hrest : ∀ z ∈ rest, z ∣ P := fun z hz => hxs z (List.mem_cons.mpr (Or.inr hz))
    have hpair := pair_harmonic_ineq P x y hdx hdy
    have hrec := ih hrest
    have hrhs : x * (P / y + sumNat (rest.map (fun y => P / y))) + (y + sumNat rest) * (P / x) =
        (x * (P / y) + y * (P / x)) + (x * sumNat (rest.map (fun y => P / y)) + sumNat rest * (P / x)) := by
      rw [Nat.mul_add, Nat.add_mul]
      omega
    have hlhs : 2 * (rest.length + 1) * P = 2 * P + 2 * rest.length * P := by
      rw [Nat.mul_add, Nat.mul_one, Nat.add_mul]
      omega
    rw [hrhs, hlhs]
    omega

private theorem am_hm_cross_mul (P : Nat) (xs : List Nat)
    (hxs : ∀ x ∈ xs, x ∣ P) :
    xs.length * xs.length * P ≤ sumNat xs * sumNat (xs.map (fun x => P / x)) := by
  induction xs with
  | nil => simp [sumNat]
  | cons x rest ih =>
    simp only [List.length_cons, List.map_cons, sumNat]
    have hdx : x ∣ P := hxs x (List.mem_cons.mpr (Or.inl rfl))
    have hrest : ∀ y ∈ rest, y ∣ P := fun y hy => hxs y (List.mem_cons.mpr (Or.inr hy))
    have hxx : x * (P / x) = P := Nat.mul_div_cancel' hdx
    have hcross := cross_sum_ge P x rest hdx hrest
    have hrec := ih hrest
    have hexp : (x + sumNat rest) * (P / x + sumNat (rest.map (fun y => P / y))) =
        x * (P / x) + (x * sumNat (rest.map (fun y => P / y)) + sumNat rest * (P / x)) +
          sumNat rest * sumNat (rest.map (fun y => P / y)) := by
      simp only [Nat.add_mul, Nat.mul_add]
      omega
    have hlhs : (rest.length + 1) * (rest.length + 1) * P =
        P + (2 * rest.length) * P + rest.length * rest.length * P := by
      simp only [Nat.add_mul, Nat.mul_add, Nat.mul_one, Nat.one_mul]
      rw [Nat.mul_assoc 2 rest.length P]
      omega
    rw [hexp, hxx, hlhs]
    omega

private theorem sumInt_eq_sumNat_natAbs (cs : List Int) (hpos : ∀ c ∈ cs, 0 < c) :
    sumInt cs = (sumNat (cs.map Int.natAbs) : Int) := by
  induction cs with
  | nil => simp [sumInt, sumNat]
  | cons c rest ih =>
    simp only [sumInt, List.map_cons, sumNat]
    have hc : 0 < c := hpos c (List.mem_cons.mpr (Or.inl rfl))
    have hrest : ∀ z ∈ rest, 0 < z := fun z hz => hpos z (List.mem_cons.mpr (Or.inr hz))
    rw [ih hrest, Int.natCast_add]
    omega

/-- Fundamental AM-HM inequality for PandaBench composites: harmonic mean never exceeds arithmetic mean. -/
theorem am_hm_composite (ps : List Int) :
    harmonicCompositeBps ps ≤ arithmeticCompositeBps ps := by
  have harith := arithmeticComposite_bounds ps
  unfold harmonicCompositeBps
  dsimp only
  split
  · exact harith.1
  · rename_i hcond
    have hnotEmpty : (ps.map clamp01Bps).isEmpty = false := by
      by_cases h1 : (ps.map clamp01Bps).isEmpty = true
      · simp [h1] at hcond
      · exact Bool.eq_false_iff.mpr h1
    have hnotAny : (ps.map clamp01Bps).any (fun p => decide (p ≤ 0)) = false := by
      by_cases h2 : (ps.map clamp01Bps).any (fun p => decide (p ≤ 0)) = true
      · simp [h2] at hcond
      · exact Bool.eq_false_iff.mpr h2
    have hpos_cs : ∀ c ∈ ps.map clamp01Bps, 0 < c := by
      intro c hc
      by_cases hle : c ≤ 0
      · have hany : (ps.map clamp01Bps).any (fun p => decide (p ≤ 0)) = true :=
          List.any_eq_true.mpr ⟨c, hc, decide_eq_true hle⟩
        simp [hany] at hnotAny
      · omega
    have hne_ps : ps ≠ [] := by
      intro hnil
      subst hnil
      simp at hnotEmpty
    have hlen_pos : 0 < ps.length := by
      cases ps with
      | nil => contradiction
      | cons _ _ => simp
    let nats := (ps.map clamp01Bps).map Int.natAbs
    have hn_pos : ∀ x ∈ nats, 0 < x := by
      intro x hx
      rcases List.mem_map.mp hx with ⟨c, hc, rfl⟩
      have := hpos_cs c hc
      omega
    have hP_pos : 0 < prodNat nats := prodNat_pos hn_pos
    have hP_eq : nats.foldl (fun acc p => acc * p) 1 = prodNat nats := by
      rw [foldl_mul_nat_eq, Nat.one_mul]
    have hD_eq : nats.foldl (fun acc p => acc + (nats.foldl (fun acc p => acc * p) 1) / p) 0 =
        sumNat (nats.map (fun p => prodNat nats / p)) := by
      rw [hP_eq, foldl_add_div_eq, Nat.zero_add]
    have hD_pos : 0 < sumNat (nats.map (fun p => prodNat nats / p)) := by
      cases hnats : nats with
      | nil =>
        have : ps = [] := by
          cases ps with
          | nil => rfl
          | cons _ _ => simp [nats] at hnats
        contradiction
      | cons x0 rest =>
        simp only [List.map_cons, sumNat]
        have hx0_mem : x0 ∈ nats := by rw [hnats]; exact List.mem_cons.mpr (Or.inl rfl)
        have hx0_pos : 0 < x0 := hn_pos x0 hx0_mem
        have hx0_dvd : x0 ∣ prodNat nats := mem_dvd_prodNat hx0_mem
        have hq_pos : 0 < prodNat nats / x0 := by
          rcases hx0_dvd with ⟨q, hq⟩
          rw [hq, Nat.mul_div_right _ hx0_pos]
          cases q with
          | zero => simp at hq; omega
          | succ q' => omega
        rw [← hnats]
        omega
    have hcross := am_hm_cross_mul (prodNat nats) nats (fun x hx => mem_dvd_prodNat hx)
    have hnats_len : nats.length = ps.length := by simp [nats]
    have hsum_eq : sumInt (ps.map clamp01Bps) = (sumNat nats : Int) :=
      sumInt_map_clamp_bounds ps |>.1 |> fun _ => sumInt_eq_sumNat_natAbs (ps.map clamp01Bps) hpos_cs
    have harith_eq : arithmeticCompositeBps ps =
        roundDivToEven (sumInt (ps.map clamp01Bps)) ps.length := by
      unfold arithmeticCompositeBps
      have hne_bool : ps.isEmpty = false := by
        cases ps with
        | nil => contradiction
        | cons _ _ => rfl
      simp [hne_bool, foldl_add_clamped_eq]
    have hcross_int : ((nats.length : Int) * (prodNat nats : Int)) * (ps.length : Int) ≤
        (sumInt (ps.map clamp01Bps)) * (sumNat (nats.map (fun p => prodNat nats / p)) : Int) := by
      rw [hsum_eq, hnats_len]
      have h1 := Int.ofNat_le.mpr hcross
      rw [hnats_len] at h1
      rw [Int.natCast_mul, Int.natCast_mul, Int.natCast_mul] at h1
      rw [Int.mul_assoc, Int.mul_comm (prodNat nats : Int) (ps.length : Int), ← Int.mul_assoc]
      exact h1
    have hmono := roundDivToEven_mono_rat
      ((nats.length : Int) * (prodNat nats : Int))
      (sumInt (ps.map clamp01Bps))
      (sumNat (nats.map (fun p => prodNat nats / p)))
      ps.length
      hD_pos
      hlen_pos
      hcross_int
    rw [← hD_eq, ← hP_eq] at hmono
    rw [← harith_eq] at hmono
    have hnonneg : 0 ≤ roundDivToEven ((nats.length : Int) * ((nats.foldl (fun (acc p : Nat) => acc * p) 1 : Nat) : Int))
        (nats.foldl (fun (acc p : Nat) => acc + (nats.foldl (fun (acc p : Nat) => acc * p) 1) / p) 0) :=
      roundDivToEven_nonneg _ _ (Int.mul_nonneg (Int.natCast_nonneg _) (Int.natCast_nonneg _))
    have hclamp_le : ∀ z : Int, 0 ≤ z → clamp01Bps z ≤ z := by
      intro z hz
      unfold clamp01Bps clampInt
      omega
    exact Int.le_trans (hclamp_le _ hnonneg) hmono

end ModelBench
