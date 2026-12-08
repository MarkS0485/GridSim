# 48. Precision tiers

GridSim's identity is bit-for-bit determinism ([chapter 46](<0046 Determinism - specification and evidence.md>)). Accelerators
(AMD MI300-class and similar) offer much more than FP64: FP64 vector and matrix units, FP32, TF32, FP16/BF16, and FP8/INT8
matrix cores. This chapter says which of those GridSim may use, for what, and what each guarantees. The contract is code:
`PrecisionTier` and `IPrecisionTiered` in `GridSim.Core.Abstractions`. Nothing here changes a default path: every existing solver
reads as Tier A and no output byte changes.

## 48.1 The tiers

| Tier | Arithmetic | May produce | Guarantee |
|---|---|---|---|
| **A** | FP64, no fused multiply-add, the CPU's operation order (on a device: the CPU's own plan, contraction off) | Reported numbers | Bit-identical to the CPU. May enter evidence (hashes, records, exports). |
| **B** | FP64 with reordering, FMA, tree or atomic reductions, vendor libraries; or FP32 factor + FP64 iterative refinement | Screens, rankings, intermediate states | Within a stated bound (machine epsilon, or the stated refinement tolerance). Bits may differ. Anything reported is re-derived on the CPU. |
| **C** | FP32 or TF32 | Pre-screens only | A provable guard band from a forward error bound. Everything inside the band, and everything reported, is confirmed in FP64. Final verdicts equal the FP64 screen. |
| **D** | FP8 or INT8 | ML surrogate and GDA inference only | The output is recorded as exact input bytes, never as physics. GridSim solves the physics. |

**Ruled out at every tier: FP16/BF16 factorisation of network matrices.** See 48.5.

## 48.2 Declaring a tier

`IPrecisionTiered.Tier` is an optional declaration on any solver or backend (it extends `ILinearSolver`, `IBatchedLinearSolver`,
`IBatchedSparseLinearSolver` and `IPairScreenBackend` without changing them). `PrecisionTiers.Of(object)` reads it. A type that does
not declare one is Tier A if it lives in `GridSim.Core` (the canonical CPU set) and Tier B otherwise: an undeclared external backend
(for instance a GPU backend that fuses multiply-adds) is not assumed canonical. `PrecisionTiers.MayEnterEvidence` is true for Tier A
only.

Evidence. `PairScreenResult.Tier` carries the backend's tier. The tier is deliberately NOT added to the JSON solve export
(`solver` field), the journal (`backend` field) or any hash input: those are pinned, so a field there would change output bytes.
Recording the tier in them is a separate, versioned change.

## 48.3 Workloads and tiers

| Workload | Tier A | Tier B | Tier C | Tier D |
|---|---|---|---|---|
| CPU solvers, all existing paths | yes (default) | - | - | - |
| Newton step on a device, recorded plan, contraction off | yes | - | - | - |
| Batched dense solve (`IBatchedLinearSolver`) | `CpuBatchedLuSolver` | `MixedPrecisionBatchedLuSolver` (opt-in) | - | - |
| N-2 / N-1-1 DC pair screen | `CpuPairScreenBackend` | device FP64 with FMA, within the `PairScreenMath` bound | `Fp32GuardedPairScreenBackend` (opt-in) | - |
| AC confirmation of flagged pairs, anything reported | CPU only | - | - | - |
| QSTS, dynamics, state estimation | CPU only (sequential, evidence-bearing) | - | - | - |
| ML surrogates, GDA experts | - | - | - | inference only, output recorded as input bytes |

## 48.4 Reference implementations

**Tier C: FP32 pair pre-screen** (`Fp32GuardedPairScreenBackend`, an `IPairScreenBackend`; opt-in, the default is
`CpuPairScreenBackend`). Per pair the float pass computes the post-outage flows in binary32 and settles the pair as secure only if
every monitored branch clears its limit by more than a guard band. Forward error (Higham, *Accuracy and Stability of Numerical
Algorithms*, 2nd ed., ch. 3): for a sum or dot product of n terms `|fl(x) - x| <= gamma_n * sum|terms|` with
`gamma_n = n u / (1 - n u)`, here `u = 2^-24` and n = 32 (about 14 operations and input roundings, with margin). The FP64 screen
flags a branch when `|post64| + b64 > limit (1 + 1e-9)`, with `b64` its own bound. Since `|post64| <= |post32| + e32 + b64`, a branch
is certainly not flagged when `|post32| + e32 + 2 b64 <= limit (1 + 1e-9)`, where `e32 = gamma_32 * S * A` (S the absolute-value sum,
A the cancellation amplification of `1 - L[k,m] L[m,k]`, both as in `PairScreenMath`), widened by 1e-9 relative plus 1e-30 absolute.
Every other pair (including every flagged one) is re-evaluated by `PairScreenMath.EvaluatePair` in FP64, as are islanded pairs and
any pair with a non-finite or very large input. The statuses, counts and findings equal the FP64 screen's exactly (tests compare
them bit for bit). The fraction of pairs that needed FP64 confirmation is `Fp64ConfirmationFraction`. This reference is on the CPU
to fix the contract; a device kernel adopts the same band.

**Tier B: mixed-precision iterative refinement** (`MixedPrecisionBatchedLuSolver`, an `IBatchedLinearSolver`; opt-in). Factor in
binary32; estimate kappa_1 with Hager's estimator; refuse the float route when `kappa * 2^-24 > 0.1` (about kappa above 1.7e6);
iterate `r = b - A x` in FP64, `c = solve32(r)`, `x += c` (Wilkinson, Moler; theory: Carson and Higham, SIAM J. Sci. Comput. 40,
2018). Accept when the last two corrections contracted (`||c_k|| <= 0.5 ||c_(k-1)||`) and `||c_k||_inf <= 1e-13 ||x||_inf`;
the remaining error is then at most about `||c_k||`, up to the limiting accuracy of an FP64 residual, O(n u64 cond(A, x)). No
contraction, a singular or overflowing float factor, an over-large condition estimate or ten iterations: the system falls back to the
full FP64 LU (bit-identical to `CpuBatchedLuSolver` for that system). The solver never claims bit-identity on the refined path, and
it declares Tier B.

## 48.5 Why FP16/BF16 factorisation is excluded

FP16 has a unit round-off of about 5e-4 and BF16 about 4e-3, with a narrow exponent range (FP16 overflows at 65504). A
factorisation under refinement converges only when `kappa * u_factor < 1`. Even optimistic power-flow Jacobians and admittance
matrices have kappa of 1e4 to 1e8, which is already at or past the FP32 limit and far past `1/u` for FP16 (about 2e3) or BF16
(about 2.5e2). Network matrices also mix per-unit magnitudes over many orders (a stiff slack tie beside a light radial line), which
FP16's range cannot hold without scaling that destroys the small entries. A guard band wide enough to be provable would flag nearly
everything, so there is no screening gain either. Low-precision matrix cores are therefore used only where the output is not physics
(Tier D) or where the decision is certified by a bound (Tier C, FP32/TF32).

## 48.6 Tests

`PrecisionTierContractTests`, `Fp32GuardedPairScreenTests` (case30 in both modes, case118, case300, case1354pegase at rating scale
1.5 on a candidate subset) and `MixedPrecisionBatchedLuSolverTests`.
