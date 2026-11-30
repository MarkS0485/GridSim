# 6. Engines and stepping

`SELECT ENGINE` picks the model that `STEP SIM` advances through time. Five engines carry eight models between them:
the live simulation, a lumped frequency swing, the protection bundle of a case, RMS multi-machine runs (classical,
subtransient, governed) and EMT (single-phase, three-phase). This chapter gives each model, its settings, which edits
it takes during a run, and the stepping rules that keep every step reproducible.

## Selecting an engine

```text
SELECT ENGINE kind [model] [STEP n MS|S] [WITH key value ...]
```

An engine that could have more than one model needs its model word, so a bare name never changes meaning. `WITH`
names settings, each once, typed. A setting outside its range, in the wrong unit, repeated, or not an option of the
engine is refused at validation, at the setting's column. `SELECT ENGINE` resets the clock to zero and drops scheduled
events.

| Engine | Core model | Default step | Settings | Edits during a run |
|---|---|---|---|---|
| `STATIC` | none | none | none | any (the plant only) |
| `LIVE` | `LiveSim` in hold-steady mode, the network re-solved every tick | 20 ms | `SOLVER AUTO\|DENSE\|SPARSE\|SWEEP`, `ASSETS ON\|OFF` | `TRIP`, `CLOSE`, `SET` on generators, loads and lines |
| `FREQUENCY LUMPED` | `FrequencyDynamics.Simulate`: one swing for the whole system | 20 ms | `DROOP n PU`, `RESPONSIVE n PU`, `GOVERNOR n S` | `TRIP`, `CLOSE`, `SET P` on generators and loads |
| `PROTECTION FREQUENCY` | `AssetFrequencyDynamics.Simulate`: the swing with the case's protection devices and asset fleet, frequency stages only | 20 ms | `DROOP`, `RESPONSIVE`, `GOVERNOR` | as `FREQUENCY` |
| `RMS CLASSICAL` | `ClassicalInit` and `ClassicalMultiMachine`: constant-E' machines on the reduced network, RK4 | 5 ms | `INERTIA n S`, `DAMPING n PU`, `SLIP n DEG` | `FAULT BUS`, `CLEAR FAULT BUS` (one fault window) |
| `RMS SUBTRANSIENT` | `RmsTransientStability.StudyEventsObserved`: six-state subtransient machines on the sparse full network, from a machine dynamic data file | 5 ms | `DYNAMICS "file"` (required), `SCHEMAS "folder"`, `SLIP n DEG` | `FAULT BUS`, `CLEAR FAULT BUS` (any number of windows) |
| `RMS GOVERNED` | the same, with the governors, exciters and stabilisers of the file | 5 ms | as `SUBTRANSIENT` | as `SUBTRANSIENT` |
| `EMT SINGLE_PHASE` | `EmtNetwork.FromGridModel` and `EmtEngine`: single-phase trapezoidal with critical damping adjustment | 0.1 ms | `SOURCE "bus"` | `FAULT BUS`, `CLEAR FAULT BUS` |
| `EMT THREE_PHASE` | `ThreePhaseEmtEngine`: abc nodes with coupled branches | 0.1 ms | `SOURCE "bus"`, `PROBE "bus"` | `FAULT BUS`, `CLEAR FAULT BUS` (one window per bus) |

## Each model

- **LIVE** starts at the plant as it stands. A trip, close or set-point change made while it is selected changes the
  network the live simulation re-solves from the next tick on, and (for infeed) the frequency swing. `ASSETS OFF` builds
  the engine without the authored asset fleet of a case that carries one; with the fleet running, a generator cannot be
  tripped or closed, because the fleet binds units by position (set-point changes and line and load edits are fine).
- **FREQUENCY LUMPED** and **PROTECTION FREQUENCY** treat the system as one mass. Inertia is the case's own; a case
  without inertia data (a MATPOWER file) takes the live simulation's substitute of 4 s on the machine ratings. Line
  edits, `SET Q` and `SET V` have no meaning for a lumped swing and are refused. `PROTECTION FREQUENCY` needs a case
  with a protection bundle and operates its devices (under-frequency load shedding, loss-of-mains trips). It evaluates
  frequency stages only and never skips a stage: a case whose devices or inverters carry voltage or loading stages is
  refused at selection, naming how many, and `LIVE` is the engine that evaluates those against the network.
- **RMS CLASSICAL** needs a current `SOLVE POWERFLOW`. Machines are the in-service generators with an inertia constant;
  a generator with none is held as a constant admittance, so a MATPOWER case needs `WITH INERTIA n S`, which gives that
  constant to every machine that has none. `DAMPING` is per unit on the system base, `SLIP` the angle from the
  inertia-weighted centre at which synchronism is declared lost (default 360 degrees). The transient reactance is
  Core's 0.30 pu default. One fault window per run.
- **RMS SUBTRANSIENT** and **RMS GOVERNED** read machine dynamic data from a `gridsim-dynamics/2` file (`DYNAMICS
  "file"`, relative to the base folder; `SCHEMAS "folder"` for the v2 schemas, found above the base folder or the
  program when not given). Core's loader checks the file against the schemas and binds its machines to the case's
  generators. The selection is refused, naming what is missing, when the file is not valid, a generator has no machine,
  a unit is converter plant, an integrated machine has no inertia constant, or (for `GOVERNED`) no machine has a
  governor. There is no fallback to `CLASSICAL`. `SUBTRANSIENT` uses the machines only; `GOVERNED` adds the governors
  and, where the file gives them, exciters and stabilisers. The dynamic data file is an input of the run record. A
  fault needs a time above 0 ms. PSS/E DYR data is read by the `STUDY RMS` and `STUDY CCT` statements of the STUDIES
  extension, not by these engines.
- **EMT SINGLE_PHASE** energises the network from one ideal AC source at the nominal frequency, at the first generator
  bus or the bus given by `SOURCE`. Loads are constant impedances; every bus has an open fault switch, so the network is
  the same whatever faults the script applies. It records every bus voltage.
- **EMT THREE_PHASE** builds the network from the case: each in-service branch as a coupled three-phase R-L branch with
  its charging as per-phase capacitors, each bus's demand and shunt as per-phase impedances, and one ideal three-phase
  source at the first generator bus (or `SOURCE`). A branch with `R0` and `X0` gives the coupled form whose
  zero-sequence impedance is the case's; without them zero-sequence equals positive. Transformer taps, phase shifts and
  negative demand are refused. Faults are bolted three-phase faults at a bus, one window per bus, and the engine records
  the three phase voltages of one `PROBE` bus (the first bus by default).
- **PROTECTION FULL is not provided.** Voltage and loading stages need a network solve at every step, and the Core path
  that feeds network state to protection devices and the asset fleet is `LiveSim`, which `SELECT ENGINE LIVE` drives
  (with `ASSETS ON`, the default). `PROTECTION FREQUENCY` therefore refuses what it cannot evaluate and names `LIVE`.

## Events

`AT t statement` schedules a `TRIP`, `CLOSE`, `SET`, `FAULT` or `CLEAR FAULT` at script time `t`:

```text
SELECT ENGINE RMS CLASSICAL STEP 5 MS WITH INERTIA 5 S
AT 100 MS FAULT BUS "7"
AT 200 MS CLEAR FAULT BUS "7"
STEP SIM 500 MS
```

- `FAULT BUS name` is a bolted three-phase fault, for the RMS and EMT engines. `FAULT BUS name TYPE [WITH R n PU X n
  PU]`, with `TYPE` one of `THREE_PHASE`, `SLG`, `LL`, `LLG`, is a fault of that type, bolted or through the impedance
  (pu on the system base), for `RMS SUBTRANSIENT` and `GOVERNED` only.
- An event applies at the start of the step that begins at `t`, so it always lands on a step boundary. An event at the
  current script time applies at the start of the next `STEP SIM`; events at the same time apply in script order; an
  event at or after the end of a step stays scheduled for a later one; an event cannot be scheduled in the past.
- An immediate edit or fault while an engine is selected happens at the current script time and is felt from the next
  step.

## Stepping

The integration step is fixed for the life of the engine. A `STEP SIM` duration, an `AT` time and the step itself must
all be whole multiples of it; any other value is refused at validation, naming the step. `STEP SIM n` takes `n / step`
integration steps.

The events a `STEP SIM` will apply are checked, in order, before the engine moves. If one cannot apply (it trips an
element a previous event already tripped, or clears a fault that is not there), the statement is refused at that
event's line and column and nothing has moved. If the live engine fails part-way (a network solve that does not
converge), it is rebuilt and replayed to the state before the statement; the live simulation is deterministic, so the
rebuild is bit-identical.

### Stepping the whole-horizon engines

The live simulation is driven one tick at a time. `FREQUENCY`, `PROTECTION`, `RMS` and `EMT` are computed over a whole
time range, so they are stepped by deterministic re-run: a step to a new time re-runs the engine from t = 0 to that time
with every event so far, checks that the part already shown is reproduced to the bit (a digest of the earlier part of
the new run must equal the digest taken when it was first shown, or the step fails), and reports only the new interval.
Because the engine is a pure function of its settings and events, stepping 100 ms ten times, or 1 s once, gives the
same numbers at 1 s. To keep the earlier part untouched, an event at time `t` acts from the step that begins at `t`:
for `RMS` its edge sits a few millionths of a step after `t` (the second stage of that step's RK4), for `EMT` it is
applied one step later in the run's own clock.

The cost grows with the time reached, so a long EMT run at a fine step, stepped in many small pieces, repeats work
quadratically. Step in a few large pieces when only the end matters.

## Reports under an engine

Under `STATIC` and the whole-horizon engines, `REPORT BUSES` and `REPORT BRANCHES` show the last `SOLVE POWERFLOW`,
which must be current. Under `LIVE`, once a step has run, they show the live network's solved state as of the last step,
with a first line naming the script time and tick (`live network as of the last step, t = 100 ms (tick 4)`); before the
first step they show the last solve. The readings `VM`, `VA`, `PFROM`, `QFROM`, `LOSS`, `LOADING` and `LOSSES` use the
same state. `EXPORT RESULT` always writes the last `SOLVE POWERFLOW`. `FREQUENCY` reads the frequency at the end of the
last step of the live, frequency or protection engine, and is an error before the first step.

`REPORT SIM` prints the engine's script time and state: the last tick of the live engine, or the summary of the last
run of another engine. Chapter 9 has a `REPORT SIM` of the live, RMS and three-phase EMT engines.
