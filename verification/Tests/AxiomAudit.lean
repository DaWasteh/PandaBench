import ModelBench

/-!
Axiom Audit: prints the exact axiom dependencies of all headline theorems.
Verification requires NO `sorryAx` and NO custom axioms (only Lean's standard
foundational axioms `propext`, `Classical.choice`, `Quot.sound`).
-/

-- FixedPoint
#print axioms ModelBench.roundDivToEven_zero_den
#print axioms ModelBench.roundDivToEven_nonneg
#print axioms ModelBench.roundDivToEven_le_bound
#print axioms ModelBench.roundDivToEven_neg
#print axioms ModelBench.roundDivToEven_mono_rat
#print axioms ModelBench.isqrtFloor_sq_le
#print axioms ModelBench.isqrtFloor_lt_sq_succ
#print axioms ModelBench.binom_symm
#print axioms ModelBench.binom_sum_eq_pow2
#print axioms ModelBench.binom_le_pow2

-- PillarScoring
#print axioms ModelBench.codeItem_non_compile_zero
#print axioms ModelBench.codeItem_bounds
#print axioms ModelBench.scoreCodePillar_bounds
#print axioms ModelBench.passAt1_le_passAt2
#print axioms ModelBench.rulerAucc3_bounds
#print axioms ModelBench.rulerAucc3_monotone
#print axioms ModelBench.rulerDrop_bounds
#print axioms ModelBench.rulerRetention_bounds
#print axioms ModelBench.effectiveContextK_sound
#print axioms ModelBench.rulerAucc6_bounds
#print axioms ModelBench.rulerAucc6_monotone
#print axioms ModelBench.rulerAuccUpTo420k_bounds
#print axioms ModelBench.rulerWorking100kPlus_bounds
#print axioms ModelBench.effectiveContextK6_sound
#print axioms ModelBench.degradationKneeK6_sound
#print axioms ModelBench.bfcl_abstention_gate
#print axioms ModelBench.bfcl_parallel_bounds
#print axioms ModelBench.bfcl_stateful_cap
#print axioms ModelBench.bfcl_stateful_bounds
#print axioms ModelBench.oneShot_compile_gate
#print axioms ModelBench.oneShot_neg_constraint_cap

-- Pillar 5: Bidirectional & Perturbation (`bidi_perturb`)
#print axioms ModelBench.quartetItem_canonical_gate
#print axioms ModelBench.quartetItem_bounds
#print axioms ModelBench.scoreQuartetPillar_bounds
#print axioms ModelBench.quartetItem_monotone
#print axioms ModelBench.canonicalForwardBps_bounds
#print axioms ModelBench.groundedBidirectionalBps_bounds
#print axioms ModelBench.groundedFlipSensitivityBps_bounds
#print axioms ModelBench.condFlipSensitivityBps_bounds
#print axioms ModelBench.groundedInvarianceBps_bounds
#print axioms ModelBench.condInvarianceBps_bounds
#print axioms ModelBench.condFalseFlipRateBps_bounds
#print axioms ModelBench.condFlipSensitivity_zero_if_canonical_fails
#print axioms ModelBench.condFlipSensitivity_ignores_failed_canonical
#print axioms ModelBench.groundedBidirectional_le_canonicalForward
#print axioms ModelBench.groundedFlip_le_canonicalForward
#print axioms ModelBench.groundedInvariance_le_canonicalForward

-- Pillar 6: Agentic Coding Harness (`agentic_harness`)
#print axioms ModelBench.agentic_compile_gate
#print axioms ModelBench.agentic_neg_constraint_cap
#print axioms ModelBench.agentic_unverified_cap
#print axioms ModelBench.agentic_self_verify_monotone
#print axioms ModelBench.agentic_bounds
#print axioms ModelBench.scoreAgenticPillar_bounds
#print axioms ModelBench.selfVerifiedRateBps_bounds

-- CompositeIndex
#print axioms ModelBench.arithmeticComposite_bounds
#print axioms ModelBench.harmonicComposite_bounds
#print axioms ModelBench.harmonicComposite_zero_if_zero_pillar
#print axioms ModelBench.am_hm_composite

-- Statistics & Pipeline Isolation
#print axioms ModelBench.min_le_mean
#print axioms ModelBench.mean_le_max
#print axioms ModelBench.min_le_median_le_max
#print axioms ModelBench.stddev_zero_of_constant
#print axioms ModelBench.wilson95_bounds
#print axioms ModelBench.wilson95_contains_mle
#print axioms ModelBench.passAtK_bounds
#print axioms ModelBench.passAtK_zero
#print axioms ModelBench.passAtK_all_pass
#print axioms ModelBench.passAtK_monotone_k
#print axioms ModelBench.cliffsDelta_bounds
#print axioms ModelBench.cliffsDelta_antisymm
#print axioms ModelBench.exactPairedSign_bounds
#print axioms ModelBench.exactPairedSign_symmetric
#print axioms ModelBench.holmBonferroni_length
#print axioms ModelBench.holmBonferroni_bounds
#print axioms ModelBench.holmBonferroni_ge_input
#print axioms ModelBench.historical_never_official_live
#print axioms ModelBench.incomplete_never_official_live
