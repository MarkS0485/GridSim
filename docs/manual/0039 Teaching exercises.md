# 39. Teaching exercises

Three short exercises for a student working alone or a lecturer setting coursework. Each is built on something GridSim
already does well, uses only a built-in case or a built-in event, and runs in a few minutes. Every exercise gives the
learning goal, what you need first, the commands, the real output of the release build, questions to ask, a model
answer and an extension. [Ch. 38](<0038 Your first hour.md>) is the place to start if you have not used GridSim yet; its
student tab carries the same 2019 replay as exercise 3.

The output shown was produced by `gridsim 2.1.174` (the Windows release archive). Timestamps, folder names and the
machine banner differ on yours.

## Before you start

- GridSim installed and `gridsim` on your PATH ([ch. 38](<0038 Your first hour.md#before-you-start>)).
- Per-unit values and the idea of a power-flow solve ([ch. 1](<0001 Getting started.md>)) for exercise 1.
- The habit of reading the last line of a report and the exit code, for exercises 2 and 3.

## Exercise 1: a green gate is not a physical model

**Learning goal.** A converged power flow and a passed law audit describe the solved state. They do not show that the
model is physical. Passivity (a resistor never makes energy) is a property of the data, and GridSim reports it
separately from the gate.

**Prerequisites.** Per-unit; what "converged" means.

**Steps.**

```
gridsim case145 --once
gridsim physics-check case9
gridsim physics-check case145
```

**What you see.** `case145` solves and exits 0 (`Converged (6 NR iters, 0 OLTC passes, max mismatch 1.35E-009 p.u.)`).
The audit of `case9` lists law 5 as `Constitutive` (`all branches passive (I^2 R >= 0)`) and ends `GATE: PASS`. The
audit of `case145`:

```
$ gridsim physics-check case145
Physics-law audit  -  case145  (145 buses, converged=True, tol 1.0E-006 MVA = BaseMva 100 x 1e-8)
| # | law | status | residual | unit | detail |
|---|-----|--------|----------|------|--------|
| 1 | Conservation of energy | Holds | 2.91E-011 | MW | independent dissipation 74802.589870 MW (branch -1829.8883 + shunt 76632.4782) vs reported loss 74802.589870 MW |
| 2 | Ohm's law | Holds | 3.24E-012 | MVA | independent per-branch flow vs solver-reported line flow |
| 3 | Joule heating | Holds | 2.91E-011 | MW | total network loss 74802.589870 MW vs reported 74802.589870 MW |
...
| 5 | Ampere's law (passivity) | Violated | 2.80E+002 | MW | NON-PASSIVE branch in the model: most-negative branch loss -2.80E+002 MW (R < 0 in the data) |
| 6 | Kirchhoff's current law | Holds | 1.35E-007 | MW | network real injection vs specified, at constrained buses |
...
GATE: PASS  -  state is physically admissible (all hard laws hold).
[exit 0]
```

**Questions.**

1. Which law is `Violated`, and why does the gate still say `PASS`?
2. What would a negative `R` mean physically, and where in the data is it?
3. The reported total loss is 74802.6 MW on a case that generates 357.85 GW. Is that figure a physical loss?

**Model answer.**

1. Law 5, Ampere's law (passivity). The gate reads the hard laws on a converged state; law 5 is reported but is a
   property of the model, not of the solved state. The equations were solved correctly (laws 1 to 3 and 6 hold to
   rounding), but the data they were given is not physical.
2. A branch with `R < 0` generates real power as current flows through it, which no passive line or transformer can do.
   The audit names the most-negative branch loss, -280 MW; the branch losses sum to -1829.9 MW, so the total loss is
   carried by the shunts.
3. No. Treat the case as a numerical test case. The solver reproduced its arithmetic, which is what the gate
   certifies.

**Extension.** Convert a case to a file (`gridsim convert case9 mycopy.m`), set one branch `R` negative in a text
editor and run `physics-check` on the copy. Predict which law changes before you run it. [Ch. 27](<0027 Validation tools.md>)
lists the laws; [technical ch. 16](<../technical/0016 Physics conformance and the constrained estimator.md>) gives the
residual definitions.

## Exercise 2: break a copy

**Learning goal.** See how a network fails in each of the usual ways, and read the message GridSim gives when it
refuses or cannot converge, without touching the original case.

**Prerequisites.** Exercise 1's way of reading reports; [ch. 11](<0011 Contingency analysis.md>) helps.

**What `break_it` is.** `break_it` is a tool of the MCP server ([ch. 37](<0037 Using GridSim from AI tools (MCP).md>)).
It works on a copy of the loaded case and offers six failures: `trip_branch`, `trip_generator`, `overload` (every load
times a factor, default 3), `remove_slack`, `island_bus` and `fault`. It returns GridSim's own message, what happened
and the matching entry of [ch. 30, Troubleshooting](<0030 Troubleshooting.md>). The case itself is not changed. An AI
assistant calls it for you ("break case9 by islanding bus 4"). Without an assistant you reach the same failures with
command-line verbs, on a file copy:

| `break_it` action | Command-line equivalent |
|---|---|
| `trip_branch`, `island_bus` | `gridsim nminus1 <copy>` (every branch in turn) |
| `trip_generator` | `gridsim trip <case> <generator>` (a case with inertia data) |
| `overload` | `gridsim stress <copy>` (scales every load until the flow stops converging) |
| `fault` | `gridsim fault <copy> --bus <id>` |

**Steps.**

```
gridsim convert case9 copy9.m
gridsim nminus1 copy9.m
gridsim stress copy9.m --to 6 --step 0.5 --out stress9
gridsim fault copy9.m --bus 5
```

`convert` writes the copy and proves it: the written case must solve bit for bit as the original. The built-in case is
never edited.

**What you see.**

```
$ gridsim convert case9 copy9.m
converted case9 -> copy9.m: 9 buses, 3 generators (0 out of service), 9 branches
  note: 3 generator(s) carry a name, type, inertia H or dynamics / fault data that MATPOWER's gen columns cannot hold; not written.
  round trip: the written case solves bit-identically (converged; 9 bus voltages and angles, 9 line flows and the losses compared bit for bit, study options with the OLTC loop)

$ gridsim nminus1 copy9.m
GridSim  -  N-1 branch screening: copy9
==========================================================================
Base case: secure (no violation before any outage).
Outage                          Status        MaxLoad  WorstBnd  Vmin   Vmax
--------------------------------------------------------------------------
1-4                             ISLANDED      islanded
3-6                             ISLANDED      islanded
8-2                             ISLANDED      islanded
9-4                             VIOLATIONx1      71%       0%  0.839  1.040
4-5                             secure           65%       0%  0.942  1.040
5-6                             secure           66%       0%  0.964  1.040
6-7                             secure           66%       0%  0.978  1.040
7-8                             secure           71%       0%  0.969  1.040
8-9                             secure           97%       0%  0.938  1.040
--------------------------------------------------------------------------
9 outages screened  5 secure  1 with violations  3 islanded
Verdict: NOT SECURE, 4 insecure outage(s) (exit 3).

$ gridsim stress copy9.m --to 6 --step 0.5 --out stress9
| Case | Buses | Max loadability (x base) | Vmin at collapse | Notes |
|------|------:|-------------------------:|-----------------:|-------|
| copy9.m | 9 | 2.50 | 0.723 |  |

$ gridsim fault copy9.m --bus 5
Balanced three-phase fault  -  copy9.m  bus 5  Zf=j0.000 pu
  fault current: 8.26 pu (1.38 kA)   Thevenin Z: 0.1226 pu   faulted bus voltage: 0.000 pu
...
PROTECTION SIMULATION: a three-phase fault at bus 5 would drive 16 relay operation(s) - primary clearance by 87 (Differential) on bus 5, instantaneously.
```

`stress` also prints a banner and progress lines, and `fault` prints the 16 relay rows; both are trimmed here. A
`.m` file carries no nominal frequency, so each command adds a `note:` that 50 Hz is assumed.

**Questions.**

1. Three outages are `ISLANDED`. Which branches, and what do they have in common?
2. What goes wrong when 9-4 is lost?
3. `stress` found 2.50 times base load. What does the `Vmin at collapse` of 0.723 pu tell you about how the network
   fails?
4. The fault at bus 5 drives 16 relay operations. Which one clears it first?

**Model answer.**

1. 1-4, 3-6 and 8-2. Each connects one generator bus to the rest of the network by a single branch, so opening it cuts
   the generator off. Case 9 has no second path from any generator.
2. A voltage violation: the lowest bus voltage falls to 0.839 pu, below the band, with loading at 71%. The other
   six outages keep every voltage and rating inside limits.
3. The network fails by voltage: reactive power runs out as load rises and voltage drops across the network
   before the solver stops converging, which is what a voltage-collapse limit looks like. `stress` enforces reactive
   limits so that the collapse is real.
4. The 87 differential on bus 5, instantaneously. The distance and overcurrent elements are backups that operate in
   0.3 s or more.

**Extension.** With an AI assistant, ask for `break_it` with `island_bus` on bus 4 and compare its message with the
`nminus1` rows above. Then raise `overload` to a factor of 5 and read the Troubleshooting entry it quotes.

## Exercise 3: replay a real event, and a verdict that is not Reproduced

**Learning goal.** Compare a model with a recorded disturbance, read the verdict, and see what GridSim does when the
baseline does not match.

**Prerequisites.** Frequency, inertia and RoCoF ([ch. 14](<0014 Frequency studies.md>)); the verdict scale in
[ch. 18](<0018 Replaying recorded events.md>).

**Steps.** A replay runs on a recorded event, which is history, and runs anywhere.

```
gridsim replay-event gb-2019-08-09 --out results/replay-gb-2019-08-09
gridsim replay-event gb-2023-12-22 --out results/replay-gb-2023-12-22
gridsim scenario --event gb-2023-12-22 --out results/scenario-gb-2023-12-22
```

**What you see.** The 9 August 2019 event (the report is trimmed of its provenance and trace lines):

```
=== Replay: GB 9 Aug 2019 disturbance (Hornsea + Little Barford) ===
  pre-event inertia: 215.0 GVA.s   demand: 21.1 GW   total loss: 2768 MW
  inferred inertia from recorded RoCoF: 223.7 GVA.s (cross-check vs 215.0)

  RoCoF:  sim  -0.171   recorded  -0.170 Hz/s   (1 % error)
  Nadir:  sim   48.84   recorded   48.80 Hz   (0.04 Hz error)
  Nadir envelope (declared-uncertainty corners): [48.20, 49.17] Hz - recorded INSIDE (consistent within the model's own error bars)
  assessment: BELOW STATUTORY (49.5 Hz)

  VERDICT: REPRODUCED  - baseline reproduces the record; counterfactuals unlocked.
[exit 0]
```

The 22 December 2023 event:

```
=== Replay: GB 22 Dec 2023 excursion (IFA + Cottam, settlement-measured) ===
  pre-event inertia: 161.0 GVA.s   demand: 22.4 GW   total loss: 1345 MW
  inferred inertia from recorded RoCoF: 193.6 GVA.s (cross-check vs 161.0)
  RoCoF:  sim  -0.123   recorded  -0.102 Hz/s   (20 % error)
  Nadir:  sim   48.98   recorded   49.27 Hz   (0.30 Hz error)
  Nadir envelope (declared-uncertainty corners): [48.65, 49.20] Hz - recorded OUTSIDE (a constant the corners don't cover - e.g. the inertia basis - is off)
  assessment: BELOW STATUTORY (49.5 Hz)

  VERDICT: MARGINAL  - NOT reproduced; do not run counterfactuals until the baseline matches (check [VERIFY] figures / tolerances).
[exit 3]
```

and the counterfactual command on it:

```
GATE FAILED: Refusing to run counterfactuals: the no-device baseline is 'Marginal', not 'Reproduced'. Reproduce reality first. Marginal: RoCoF sim -0.123 vs rec -0.102 Hz/s (20 % err); nadir sim 48.98 vs rec 49.27 Hz (0.30 Hz err); RMSE n/a (no trace)
[exit 3]
```

**Questions.**

1. How close is the 2019 replay, and what does `Reproduced` allow?
2. The simulated 2019 nadir is 48.84 Hz and the recorded one 48.80 Hz. Which way is the error?
3. Why is 2023 `Marginal`, and what does the nadir envelope line add?
4. GridSim could close the 2023 gap by changing the inertia. Why does it not?

**Model answer.**

1. RoCoF within 1% (-0.171 against -0.170 Hz/s) and the nadir 0.04 Hz away, both inside the tolerances (15% and
   0.15 Hz). `Reproduced` unlocks the counterfactual verbs for the event.
2. The model's nadir is higher than the recorded one, so it is slightly optimistic. Four hundredths of a hertz is
   small, but note the direction whenever you judge risk from a result.
3. The 2023 RoCoF is 20% out and the nadir 0.30 Hz out: inside twice the tolerances but outside the tolerances, so
   `Marginal`. The recorded nadir lies outside the envelope built from the model's own uncertain constants, so no
   setting inside them closes the gap; a constant they do not cover, such as the inertia basis, is the likely cause.
4. Fitting the inertia until the gate passes would make the gate prove nothing. The record carries the published
   figure, reports `Marginal` against it and keeps every counterfactual on that event locked
   ([ch. 18](<0018 Replaying recorded events.md>)).

**Extension.** Run `gridsim scenario --event gb-2019-08-09 --out results/scenario-gb-2019-08-09` and read what the
counterfactual changes ([ch. 20](<0020 Counterfactuals.md>)). Then explain in your own words why the 2019 verdict
allows that run and the 2023 verdict refuses it.

## Pitfalls

- **Exit 3 is a result, not a crash.** `nminus1`, a `Marginal` replay and a refused counterfactual all exit 3. Read
  the last line.
- **A `.m` copy loses names and inertia.** `convert` to `.m` drops generator names, inertia and fault data, so `trip`
  on `copy9.m` finds no unit to trip. Run `trip` on the built-in case.

## See also

- [Ch. 38, Your first hour](<0038 Your first hour.md>) - the guided hour these exercises follow
- [Ch. 18, Replaying recorded events](<0018 Replaying recorded events.md>) - verdicts and tolerances
- [Ch. 27, Validation tools](<0027 Validation tools.md>) - the physics-law audit
- [Ch. 37, Using GridSim from AI tools (MCP)](<0037 Using GridSim from AI tools (MCP).md>) - `break_it` and the other tools
- [Ch. 30, Troubleshooting](<0030 Troubleshooting.md>) - the entries `break_it` quotes
