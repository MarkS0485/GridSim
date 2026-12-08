# How GridSim is verified

This is the one page that sets out, in full, what GridSim's evidence is, how it was produced and where it stops. Every
other page can then get on with showing what GridSim does. Read this before you rely on a number for a decision.

## In one paragraph

GridSim's numbers are verified. Its solvers are checked against independent tools solving the same equations
(pandapower, `pandapower.estimation`, published MATPOWER solutions, SciPy, OpenDSS and independent NumPy re-derivations),
and they agree to machine epsilon where the algorithms are the same. Its results are bit-identical across runs, CPU
tiers, parallel paths and the dense and sparse power-flow engines. Its frequency model replays recorded GB disturbances
through a credibility gate. What GridSim has not had is validation against a real power system: no model has been
compared with field measurements at any scale, and no commercial tool (PSS/E, PowerFactory, PowerWorld, PSCAD, EMTP) has
been compared with it. That is the honest boundary, and it is the only place it needs saying.

## The method

Three layers, from strongest to broadest.

1. **Independent re-derivation.** NumPy code rebuilds the network equations from the recorded inputs and asks whether
   GridSim's answer satisfies them. It stays valid where a second solver cannot converge.
2. **Corroboration against named tools.** GridSim is diffed against pandapower, MATPOWER's published solutions, SciPy
   and OpenDSS where those tools converge, with the gate stated in advance.
3. **The test suite.** Alternative numerical paths (dense and sparse, method and method) must give the same physics, and
   in the power flow the same bits. Tests are constitutional: none is loosened to let a change pass.

Four measures are used: residual, cross-implementation difference, bit identity and conditioning-scaled difference. The
full specification, with every instrument and gate, is [technical chapter 11](<../technical/0011 Validation.md>); the
commands that run them are [manual chapter 27](<../manual/0027 Validation tools.md>).

## The evidence

Every figure comes from a recorded run, with the script that measured it. `gridsim crossval <case>` repeats the
power-flow check on your machine.

**Power flow against pandapower 3.5.5.** Gate 4096 machine epsilons (9.09e-13) on voltage magnitude in per unit and angle
in radians; worst difference per case.

| Case | Vm (pu) | Va (rad) |
|---|---|---|
| case9 | 4.4e-16 | 7.0e-17 |
| case14 | 4.4e-16 | 1.1e-15 |
| case30 | 6.7e-16 | 1.7e-15 |
| case57 | 1.8e-15 | 3.5e-15 |
| case118 | 8.9e-16 | 2.7e-15 |
| case300 | 5.2e-14 | 8.7e-14 |
| gb-synthetic (2,227 buses) | 1.9e-14 | 3.9e-14 |
| gb-full (3,539 buses) | 3.3e-13 | 3.0e-13 |

**Other independent checks.**

| Check | Reference | Gate | Measured |
|---|---|---|---|
| case9 power flow | Published MATPOWER solution | Vm to 3 decimals, Va to 2, loss to 2 | Exact to those decimals; 4 iterations to a mismatch of 1.6e-14 pu; loss 4.641 MW |
| Swing equation | SciPy RK45 | 0.02 Hz/s; 0.05 Hz | 1.6e-4 Hz/s and 2.2e-4 Hz on a 1,320 MW loss |
| Classical multi-machine swing | SciPy | 1e-3 rad | 3.7e-8 rad on case9 |
| Small-signal eigenvalues | Independent Python sidecar | 4096 machine epsilons times eigenvector condition number | 3.1e-8 relative on case9, at a condition number of 1.9e10 |
| State estimation | `pandapower.estimation` | 1e-6 pu; 1e-5 deg | case14 5.56e-12 pu and 7.74e-11 deg; case30 4.44e-16 pu; case118 2.36e-13 pu |
| Impedance-stability rebuild | Independent Python sidecar | 4096 machine epsilons | Worst case 28.06 machine epsilons |
| Harmonic penetration | Independent Python sidecar | 4096 machine epsilons | 9.7e-17 pu |
| Quasi-static time series | OpenDSS | 1e-10 pu | 1.8e-11 pu daily; 7.9e-12 pu at 1 s steps |

The power-flow, harmonic, impedance and small-signal checks gate at 4096 machine epsilons. The state-estimation,
swing-equation, classical-swing and lake-conformance checks compare different algorithms or stopping rules, so they
gate at stated engineering tolerances (1e-6 pu for the estimator by default).

**Recorded events.** The 9 August 2019 disturbance (2,768 MW lost): simulated RoCoF -0.171 Hz/s against -0.170 recorded,
nadir 48.84 Hz against 48.80 Hz, verdict REPRODUCED
([dossier](evidence-gb-2019-08-09.md)). Against NESO's 1-second trace the per-sample RMSE is 0.099 Hz, above the 0.05 Hz
bar, so the trace check reads MARGINAL for trajectory shape. The 22 December 2023 event: verdict MARGINAL, RMSE 0.281 Hz
against the trace, with the reasons ([dossier](evidence-gb-2023-12-22.md)). A counterfactual runs only after its
baseline reproduces the recorded event, and nothing is tuned to pass the gate.

**Benchmarks.** The RC4 AC power-flow comparison ran eight tools over 245 networks from a flat start. A timing counted
only when all ten attempts converged and an independent check on the original case put the residual at or below 1e-8 pu.
GridSim solved and passed 148 of the 245 (112 MATPOWER and PGLib cases and all 36 GridSim-Models networks); most of the
rest are cases no solver converged on from a flat start, or that the reader refused. The 109-case ranking leaves out
GridSim-only passes and cases without a qualifying result from another tool.

**Determinism.** The same build, case and settings give bit-identical CPU results across runs, supported operating
systems, architectures and instruction-set tiers. GridSim carries its own maths library (DetMath, a port of FDLIBM
5.3 checked against Java StrictMath), bans fused multiply-add from numerical paths and enforces both with a test that
reads the compiled code. The CI matrix checks the same pins across Linux and Windows x64 (normal, AVX2 off with FMA off,
hardware intrinsics off, forced AVX-512, forced 256-bit), macOS on Apple silicon and Linux and Windows ARM64; the forced
AVX-512 leg needs suitable hardware and reports NOT CHECKED when it is unavailable.

## What is not validated

- No GridSim model has been compared with field measurements at any scale. Agreement with another tool shows that the
  same equations were solved the same way; it does not show that the model matches a real power system.
- No commercial tool has been compared with GridSim, and feature availability does not establish equivalence to one.
- GridSim is written by an HPC engineer without electrical-engineering training, whose role is the code, and it claims no
  accuracy beyond the agreement measured above. Engineers' comparisons and bug reports are welcome.
- The RC-3 to RC-5 study jobs are tested on small analytical, constructed and synthetic cases. Outputs that need paid
  standard text are labelled AWAITING STANDARD TEXT.
- Battery chemistry presets are curated placeholders, not validated parameter sets.
- Study results are not compliance certificates.

## Determinism contract: scope and exceptions

- First-generation AMD Zen is repeatable on that CPU, but an observed exception to cross-machine bit identity.
- GPU solves are deterministic and repeatable on the same build and device, but not bit-identical to CPU solves: the
  device runs different algorithms. Measured against the CPU over 27 MATPOWER cases on an RTX A4000, the largest voltage
  magnitude difference is 1.45e-12 pu and the largest angle difference 5.2e-11 deg.
- Dense and sparse WLS state estimation use different factorisations; on the CPU every WLS and robust estimate takes the
  sparse step at every size. A GPU linear solver's dense step agrees with the sparse step to solver tolerance.
- Parallel loss allocation agrees with a sequential run to within 1e-6 MW, not bit for bit.
- The `cycle` verb is wall-clock bound and may finish a different set of jobs on different machines; run a study
  directly to pin its scope.
- Output paths, version fields and wall times can differ even when numerical results agree; compare the intended result
  fields.
- The contract is for one build and one .NET major version. A release that changes a numerical result labels it BREAKING
  CHANGE with the measured size; `breaking-change list` and the run journal check your stored results against it.

## Known limits

- The RC-3 to RC-5 study jobs are tested on small analytical, constructed and synthetic cases only; outputs that need
  paid standard text are labelled AWAITING STANDARD TEXT ([RC4.md](../../RC4.md), [RC5.md](../../RC5.md)).
- `acopf` is a DC-OPF dispatch with an AC loss loop, not a full AC-OPF: no voltage or reactive limits (use `acopf-full`
  for the full AC optimal power flow).
- In the IEC 60909 study, K_G / K_T exist as closed forms but are applied only when `--corrections` is given.
- IEC 61400-27-1 style Type 4A and 4B wind-turbine models are built from public sources (Dynawo and the CGMES DY
  definitions) and are not checked against the IEC text.
- Coupled harmonic power flow and harmonic state estimation run from the CLI (`harmonic-pf`, `harmonic-se`) but not
  from the apps, and both stay experimental: the converter coupling model is an assumed placeholder, and neither has been
  compared with field measurements. `harmonic-se` reads bus voltage phasors only (no branch currents).
- `cosim` couples an `emt3` study to an RMS phasor source (a source behind a line or impedance), not to the RMS
  transient kernel. `emt-partition` takes its own single-conductor network: the three-phase `emt3` lines cannot be cut.
- CGMES DL, GL, SC and DY profiles are written for bus-branch cases in CGMES 2.4.15 and, with `--model bus-branch`, in
  CGMES 3.0, with six DY models (GENROU, GENSAL, GENCLS, SEXS, SCRX, TGOV1). The CGMES 3.0 bus-branch export covers what
  the 2.4.15 export covers; it has not been checked with the ENTSO-E QoCDC platform or a vendor import. On the four
  public CGMES 3.0 "Simple" shape files (61970-600-2 Equipment, Topology, SteadyStateHypothesis and StateVariables,
  cardinality and datatype checks only) the case14 export selects 189 focus nodes and fails only the
  `GeneratingUnit.normalPF` count, which the case does not hold. The "Complex" CGMES-AP files (61970-301, -452, -456,
  -457 and the others) hold SHACL-SPARQL constraints, which GridSim does not evaluate: they are NOT CHECKED, and they find
  more on case14 (line containment and base voltage checks among them). `cgmes-conform` runs eleven hand-coded checks,
  and `cgmes-shacl` runs the SHACL Core subset of the shape files and lists every SHACL-SPARQL constraint it meets as NOT
  CHECKED by shape, so neither is a conformity certificate.
- DNP3 and IEC 61850 GOOSE are handled at the framing level only.
- The radial three-phase sweep (`dist3ph`) is experimental. The meshed `dist3ph-mesh` is not marked so; its IEEE
  123-node reference values are not confirmed against a published solution.
- Placed protection devices: `sc-trace`, `fault-line` and `protection-audit` evaluate phase overcurrent (50/51) only and
  report distance, directional, earth-fault and differential devices as not evaluated; `protection-eval` and
  `protection-grade` evaluate them all. The static unbalanced fault takes a fault reactance only (no fault resistance).
  Distance schemes are logic on static fault phasors (no channel failure, current-reversal guard, echo or weak infeed);
  power-swing blocking reads a positive-sequence trace and has no out-of-step tripping; mutual compensation covers
  parallel lines between the same two buses. The 87T covers two-winding units on fundamental phasors (no inrush or
  harmonic restraint), and the 87B is low-impedance with ideal CTs. CVT transients, CT saturation, high-impedance 87B and
  line charging compensation are not modelled, and 21, 67 and 87 do not act inside the RMS study.
- The dynamic-model library is a PSS/E-compatible subset, not the full PSS/E library. RMS unbalanced faults are a
  positive-sequence representation: negative-sequence braking torque and per-phase detail are not modelled.
- Delayed coupling in the distributed-inertia model (the propagation overlay) is experimental and off by default; it
  perturbs the centre of inertia, so the machine-epsilon reduction to the classical swing equation holds only with the
  overlay off. See [distributed inertia](distributed-inertia.md).
- GPU results are outside the bit-identity contract.
- Role-based access control is enforced on the web solve surface (`POST /api/solve`, `GET /api/topology` and every
  `/ws/sim` control frame) through `GridSim:AnonymousRole` or a `GridSim.<role>` claim; the command-line verbs do not
  apply it, and the replay-only configuration is the production exposure control.
- The distrusted-source control is built as a library primitive and is not reachable from the CLI or the apps.
- The web host (`GridSim:BridgeReconnect`) and the desktop app (`BridgeAutoReconnect`) drive the bridge reconnect backoff
  schedule when the setting is on. It is off by default, and there is no service failover.
- Secrets can be read from the environment or a one-file-per-secret directory (`Secrets:Directory`); no OS keychain or
  vault backend ships.
- Security-event alerting is a JSON-lines incident file (`--incident-log`, `Audit:IncidentLogPath`); routing it to a SOC
  or notification system is the deployer's. The assurance documents list each gap.

## The 169-hour horizon

Every dated input (a measurement file, a synchrophasor stream, live RTU telemetry, a recorded event) passes the horizon
guard, and anything newer than 169 hours is refused, never estimated or filled in. GridSim therefore cannot produce a
state of the grid less than a week old. It is a code invariant, not a setting, and a clock option can only make it
stricter. It is a boundary on use, not a gap in the evidence: see [UnderstandingRestrictions.md](../../UnderstandingRestrictions.md).

## Regulated use

A network operator (TSO, ESO or DNO) that uses GridSim in a regulated activity needs its regulator's approval; that case
is the operator's to make. The documents in [`docs/assurance/`](../assurance/caf-mapping.md) set out what has been
verified and how, to support it.

## Reporting what you find

Run GridSim against a case you trust and send the result, agreement or not, to mark@gridsimdigitaltwin.co.uk with the
version (`gridsim --version`), the operating system and the input. Comparisons with other tools are the evidence that
moves this page forward.

## Where the rest of the record lives

- [Technical chapter 11, Validation](<../technical/0011 Validation.md>): every instrument, gate and measurement.
- [Manual chapter 27, Validation tools](<../manual/0027 Validation tools.md>): the commands.
- [Manual chapter 36, Determinism and reproducibility](<../manual/0036 Determinism and reproducibility.md>).
- [Technical chapter 46, Determinism - specification and evidence](<../technical/0046 Determinism - specification and evidence.md>).
- [GB event dossiers](evidence-gb-2019-08-09.md), [inertia placement](studies/inertia-placement.md) and the other
  [studies](studies/summer-minimum-voltage.md).
- [Assurance documents](../assurance/caf-mapping.md): security and standards mappings.
