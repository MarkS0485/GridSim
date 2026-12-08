# 38. Your first hour

This chapter is a guided first hour with GridSim, written for five kinds of reader: a student, an academic, an
engineer, a planner, and a developer or integrator who wires GridSim into other software. Each section is a sequence of
steps that takes about an hour. Each step gives you the command, the real output you will see on your own screen, a
reading guide for that output, a comparable run to set beside it, the reason the step matters to your kind of work, and
where to go next in the manual. Every command runs on a built-in case or a case that ships in `data/`, so you need
nothing but GridSim itself. Pick your section and start at its first step; the sections do not depend on each other.

## Before you start

- **GridSim installed**, from a release archive or a source build ([ch. 1](<0001 Getting started.md>)). In this
  chapter `gridsim` means that program. Check it with `gridsim --version`, which prints the release number and the
  commit it was built from.
- **`gridsim` on your PATH.** Unpack the archive, then either run every command from that folder (`.\gridsim` in
  PowerShell, `./gridsim` on Linux and macOS) or put the folder on your PATH for the terminal window you are using.
  PowerShell: `$env:Path += ";C:\GridSim\gridsim-2.1.174-win-x64"` (use your own folder). Linux and macOS:
  `export PATH="$PATH:$HOME/gridsim-2.1.174-linux-x64"`. Keep `data/` beside the program, because it finds its cases
  there; to make the change permanent use Windows' Environment Variables settings or your shell profile.
- **`--once`.** `gridsim case9 --once` solves the case once, prints the report and exits. Without `--once` a bare case
  name starts GridSim's live loop, which keeps solving and redrawing until you press a key, so every report command in
  this chapter that takes a bare case name carries it. Verbs such as `fault` and `nminus1` run once without it.
- **An empty folder to work in.** Open a terminal there. The commands that write a file write it into this folder,
  or under `results/` in it.
- **No licence** is needed: every case in this chapter is well inside the free Personal tier
  ([ch. 4](<0004 Licensing and activation.md>)).
- **Exit codes are verdicts.** `0` means success. `3` means the study ran and its verdict failed (`NOT SECURE`, a
  solve that did not converge); it is a finding, not a crash. `2` is a usage error. The full table is in
  [ch. 19](<0019 CLI reference.md#parsing-rules-and-exit-codes>).
- **The output blocks are real.** Every console block below was captured from the GridSim 2.1.174 RC-5 release build for
  Windows (`gridsim-2.1.174-win-x64.zip` from the public release, its SHA-256 checked against `SHA256SUMS.txt`), so the
  build status reads `RELEASE`. A build you compiled yourself prints `UNSUPPORTED BUILD` and a different commit in its
  `tool` field; the numbers in this chapter are the same.
  Long output is trimmed to the lines worth your attention, and a line of `...` marks each trim. Figures are quoted to
  the digits the console prints, and a path that was written on the capture machine shows with its folder cut to `...`, as in `...\same.json`. Your screen
  shows the same numbers: set it beside the page and tick them off.
- **Where the limits are written.** What each check does and does not establish is on one page,
  [How GridSim is verified](<../validation/how-gridsim-is-verified.md>).

## Student

You are learning how power systems behave. This hour solves a small network, compares the exact and the
simplified power flow, and then breaks the network three ways: a lost generator, a short circuit and a fault that
lasts too long. It ends by replaying a real disturbance.

### Step 1: solve the WSCC 9-bus network

```
gridsim case9 --once
```

**What you see.** The report for the textbook WSCC 9-bus network, exactly as it prints:

```
$ gridsim case9 --once
GridSim  -  IEEE 9-bus (WSCC)
9 buses  9 branches  3 generators  base 100 MVA  60 Hz
========================================================================
Converged (4 NR iters, 0 OLTC passes, max mismatch 1.64E-014 p.u.)
Generator output 0.32 GW  Demand 0.32 GW  Losses 4.6 MW  Inertia 7.5 GVAs

Bus  Name                            kV    Vm(pu)  Va(deg)    P(MW)   Q(MVAr)
------------------------------------------------------------------------------
  1                                 345   1.040     0.00      71.6      27.0
  2                                 345   1.025     9.28     163.0       6.7
  3                                 345   1.025     4.66      85.0     -10.9
  4                                 345   1.026    -2.22      -0.0       0.0
  5                                 345   1.013    -3.69     -90.0     -30.0
  6                                 345   1.032     1.97       0.0      -0.0
  7                                 345   1.016     0.73    -100.0     -35.0
  8                                 345   1.026     3.72       0.0       0.0
  9                                 345   0.996    -3.99    -125.0     -50.0

Most-loaded branches:
  8-2                              163 MW    65.3%
  5-6                               61 MW    42.3%
  8-9                               87 MW    34.8%
  7-8                               76 MW    30.7%
  1-4                               72 MW    30.6%

Voltage range: 0.996 - 1.040 p.u. (in band)
Total losses: 4.64 MW, -92.16 MVAr
Protection simulation: no relay would operate on this state (generic settings).
[exit 0]
```

*Generic settings.* The protection lines above come from generic relay settings, not the settings of any real scheme. Read them as a screen of the case, not of your relays.

**How to read it.**

- The header line tells you the network is 9 buses, 9 branches and 3 generators on a 100 MVA base at 60 Hz.
- `Converged (4 NR iters ...)` is Newton's method finishing in four passes with a leftover error of 1.64E-014 per
  unit. Four iterations and a mismatch near 1E-014 is what a healthy small case looks like.
- `Generator output 0.32 GW  Demand 0.32 GW  Losses 4.6 MW` is the energy balance in one line: supply exceeds demand
  by exactly the losses.
- The bus table gives each bus its voltage in per unit (`Vm`), its angle in degrees (`Va`), and the real and reactive
  power injected into the network (`P`, `Q`). A generator shows a positive `P`, a load a negative one, and a plain
  junction a zero: buses 4, 6 and 8 carry no load or generation, which is why their `P` is `0.0` (the `-0.0` is
  a rounding residue of -6.8E-013 MW).
- Bus 1 is the slack bus. It produces 71.6 MW because it makes up whatever the other two generators (163.0 and 85.0
  MW) leave over after the 315.0 MW of demand and 4.641 MW of losses: 315.0 + 4.641 - 163.0 - 85.0 = 71.641.
- Buses 2 and 3 hold 1.025 pu: they are the generator (PV) buses. The load (PQ) buses take the voltage the network
  gives them, between 0.996 pu at bus 9 (the heaviest load, 125 MW) and 1.032 pu at bus 6.
- Angles tell you the direction of flow: power runs from the higher angle to the lower. Bus 2 sits at +9.28 degrees and
  pushes power towards the load buses at negative angles.
- `Most-loaded branches` ranks the lines by percentage of rating. Branch 8-2 carries 163 MW, 65.3% of its rating:
  all of generator 2's output.

**Compare.** The same command on two larger textbook networks. Set the summary lines side by side:

| | case9 | case14 | case30 |
|---|---|---|---|
| Buses, branches, generators | 9, 9, 3 | 14, 20, 5 | 30, 41, 6 |
| System frequency | 60 Hz | 50 Hz | 50 Hz |
| Newton iterations | 4 | 2 | 3 |
| Final mismatch (per unit) | 1.64E-014 | 1.32E-010 | 9.57E-010 |
| Total losses | 4.64 MW | 13.39 MW | 2.44 MW |
| Losses as a share of generation | 1.45% | 4.92% | 1.28% |
| Voltage range | 0.996 - 1.040 (in band) | 1.010 - 1.090 (OUT OF BAND) | 0.961 - 1.000 (in band) |
| Heaviest branch | 8-2 at 65.3% | none (no ratings in the data) | 6-8 at 108.8% |

Two things stand out. The bigger network is not the lossier one: case14 loses 4.92% of what it generates and case30
1.28%, because losses depend on the impedances the power crosses and how heavily the lines carry it, not on the count of buses. And case30 is the first
network in this chapter with an overloaded branch, 6-8 at 108.8%, and GridSim's closing lines say so:

```
Most-loaded branches:
  6-8                               25 MW   108.8%
  21-22                             20 MW    95.4%
...
Voltage range: 0.961 - 1.000 p.u. (in band)
Total losses: 2.44 MW, -6.79 MVAr
Protection simulation: 2 event(s) suggested  -  e.g. on branch 6-8, relay 49 (Thermal overload) would likely operate (branch 6-8 loaded to 109% of Rat ...
```

*Generic settings.* The protection lines above come from generic relay settings, not the settings of any real scheme. Read them as a screen of the case, not of your relays.

Step 3 comes back to case14, and the other sections use all three networks.

**Why it matters.** This is the textbook power flow: the slack bus makes up whatever the losses turn out to be, the
generator (PV) buses hold their voltage, and the load (PQ) buses take the voltage the network gives them. After this
step you can read any GridSim report: the same table, in the same order, comes out for a 9-bus classroom case and for
a 20-bus model of Great Britain.

**Next.** [Ch. 5, Running power flows](<0005 Running power flows.md>) reads every line of this report.

### Step 2: compare with the DC power flow

```
gridsim dcpf case9
```

**What you see.** The linear (DC) power flow on the same network:

```
$ gridsim dcpf case9
DC power flow - IEEE 9-bus (WSCC) (9 buses, 9 branches)  [linear: series reactance only; R, charging, shunts, taps and phase shifts ignored; |V| = 1 pu; lossless]
  island ref bus 1          9 buses  demand      315.0 MW  scheduled generation      320.3 MW  reference injects       67.0 MW
  0 of 9 rated branch(es) above 100% of RateA
  largest flows:
      branch 6     8-2                   8 -> 2         -163.00 MW     65.2% of 250 MVA
      branch 7     8-9                   8 -> 9           86.97 MW     34.8% of 250 MVA
      branch 3     3-6                   3 -> 6           85.00 MW     28.3% of 300 MVA
      branch 5     7-8                   7 -> 8          -76.03 MW     30.4% of 250 MVA
      branch 0     1-4                   1 -> 4           67.00 MW     26.8% of 250 MVA
      branch 2     5-6                   5 -> 6          -61.03 MW     40.7% of 150 MVA
      branch 8     9-4                   9 -> 4          -38.03 MW     15.2% of 250 MVA
      branch 1     4-5                   4 -> 5           28.97 MW     11.6% of 250 MVA
      branch 4     6-7                   6 -> 7           23.97 MW     16.0% of 150 MVA
[exit 0]
```

**How to read it.**

- The bracket in the header lists what the DC model throws away: resistance, line charging, shunts, taps and phase
  shifts. It also fixes every voltage at 1 pu and is `lossless`.
- `reference injects 67.0 MW`. The reference (slack) bus makes up demand minus the other scheduled units:
  315.0 - 163.0 - 85.0 = 67.0 MW. With no losses there is nothing more to make up.
- `0 of 9 rated branch(es) above 100% of RateA` is the loading verdict, and the list shows the nine flows largest
  first. A negative flow means the power runs against the arrow printed: `8 -> 2  -163.00 MW` is 163 MW going from bus
  2 to bus 8.

**Compare.** The DC answer beside the AC answer of step 1, for the same case and for case14 (`gridsim dcpf case14`):

| | AC (step 1) | DC (this step) | What the gap is |
|---|---|---|---|
| case9: slack bus produces | 71.6 MW | 67.0 MW | 4.6 MW: the AC losses (4.641 MW) |
| case14: slack bus produces | 232.4 MW | 219.0 MW | 13.4 MW: the AC losses (13.39 MW) |
| case9 branch 8-2 | 163 MW, 65.3% | 163.00 MW, 65.2% | none worth drawing |
| case9 branch 8-9 | 87 MW, 34.8% | 86.97 MW, 34.8% | none |
| case9 branch 7-8 | 76 MW, 30.7% | 76.03 MW, 30.4% | small |
| case9 branch 5-6 | 61 MW, 42.3% | 61.03 MW, 40.7% | reactive flow, which DC ignores |
| case9 branch 1-4 | 72 MW, 30.6% | 67.00 MW, 26.8% | all of the loss gap: this branch carries the slack |

The slack output is the cleanest test of what DC leaves out: in both networks the AC slack exceeds the DC slack by the
AC loss figure, to the digit. Every flow is within 5 MW of its AC value, and the one that moves most is the branch
that leaves the slack bus. The DC run of case14 prints `0 of 0 rated branch(es)`: the case carries no branch ratings,
so its loading column reads `unrated`.

**Why it matters.** DC power flow is a single linear solve, which makes it the right tool for questions that need
thousands of answers fast, and this comparison tells you exactly how far to trust it: MW flows, yes; voltages and
losses, never. Seeing the gap on a network small enough to check by hand is how you learn that a loss is a quantity
only the AC model can see.

**Next.** [Ch. 6, OPF, CPF, taps, distribution factors and losses](<0006 OPF, CPF, taps, distribution factors and losses.md>).

### Step 3: find a voltage problem

```
gridsim case14 --once
```

**What you see.** The IEEE 14-bus network, trimmed to the lines that matter:

```
$ gridsim case14 --once
GridSim  -  IEEE 14-bus
14 buses  20 branches  5 generators  base 100 MVA  50 Hz
========================================================================
Converged (2 NR iters, 0 OLTC passes, max mismatch 1.32E-010 p.u.)
Generator output 0.27 GW  Demand 0.26 GW  Losses 13.4 MW  Inertia not in the data (no generator H)

Bus  Name                            kV    Vm(pu)  Va(deg)    P(MW)   Q(MVAr)
------------------------------------------------------------------------------
...
  6                                   -   1.070   -14.22     -11.2       5.2
  7                                   -   1.062   -13.36       0.0       0.0
  8                                   -   1.090   -13.36       0.0      17.6
...
kV '-': base voltage not in the data for 14 of 14 bus(es) (the case gives 0).

Voltage range: 1.010 - 1.090 p.u. (OUT OF BAND)
Total losses: 13.39 MW, 8.94 MVAr
Protection simulation: no relay would operate on this state (generic settings).
[exit 0]
```

*Generic settings.* The protection lines above come from generic relay settings, not the settings of any real scheme. Read them as a screen of the case, not of your relays.

**How to read it.**

- It converges in two iterations. The network is lightly stressed, so Newton's method needs very little.
- The verdict `Voltage range: 1.010 - 1.090 p.u. (OUT OF BAND)` applies the global band of 0.94 to 1.06 pu to every
  bus. Three buses exceed 1.06 pu: bus 8 at 1.090 and bus 6 at 1.070, both generator set points, and bus 7 at 1.062,
  which sits next to bus 8 and follows it.
- The `kV` column shows `-` and the note under the table says why: this MATPOWER case does not give base voltages.
  GridSim says so instead of inventing one.
- `Inertia not in the data (no generator H)` is the same honesty applied to dynamics: the case carries no inertia
  constants, so GridSim prints no inertia rather than a zero. case9 has them (7.5 GVAs in step 1).

**Compare.** The three networks of step 1 against the band:

| Network | Lowest bus | Highest bus | Verdict | Why |
|---|---|---|---|---|
| case9 | 0.996 pu | 1.040 pu | in band | the slack and generator set points are all at or below 1.04 |
| case14 | 1.010 pu | 1.090 pu | OUT OF BAND | three buses above 1.06 pu, set by the case's own data |
| case30 | 0.961 pu | 1.000 pu | in band | the lowest bus, bus 8, is still above the 0.94 pu floor |

**Why it matters.** A converged power flow is not a healthy one: a solution can exist and still break the voltage band.
Looking at the range line first, before the bus table, is the habit that catches this. GridSim also keeps the habit for
you by saying when the data does not give a value, which is how a student learns what a case file does and does not
carry.

**Next.** [Ch. 2, Loading networks](<0002 Loading networks.md>) for what each case format carries.

### Step 4: lose the largest generator

```
gridsim trip uk
```

**What you see.** The reduced 10-zone model of Great Britain loses its largest unit:

```
$ gridsim trip uk
GridSim  -  contingency on GB reduced (10-zone)
================================================================
Tripped:        Hinkley Point Nuclear  (2880 MW lost, nuclear)
System inertia: 171.7 -> 158.9 GVAs after the trip
Peak RoCoF:     -0.453 Hz/s  (largest |df/dt| over the run)
Nadir:          48.340 Hz  (t+6.9 s)
Settling:       49.144 Hz

50.05 Hz |***+==-:,,..           ....,,,::::-----=========------------::::| 48.34 Hz (nadir)

...at HALF the inertia (79.5 GVAs): RoCoF -0.906 Hz/s, nadir 47.879 Hz

Frequency protection on this trajectory (G99 Issue 2 Table 10.1 settings; system-wide, not per site):
  81U  Underfrequency       holds: run minimum frequency 48.340 Hz (>47.5 Hz)
  81O  Overfrequency        holds: run maximum frequency 50.000 Hz (<52.0 Hz)
  81R  RoCoF                holds: peak |df/dt| 0.453 Hz/s (<1.00 Hz/s)
  78   Vector shift / LoM   not evaluated: vector shift / loss-of-mains needs a voltage-angle transient; this run is a frequency (centre-of-inertia) trajectory with no bus voltage angle
[exit 0]
```

**How to read it.**

- `Tripped` names the unit and the power lost: Hinkley Point Nuclear, 2880 MW.
- `System inertia: 171.7 -> 158.9 GVAs after the trip` is the stored rotating energy before and after. The tripped
  unit takes its own share of the inertia with it.
- `Peak RoCoF: -0.453 Hz/s` is the steepest fall of frequency. It follows from the lost power and the inertia left
  alone: RoCoF = f0 x lost power / (2 x inertia left) = 50 x 2.880 / (2 x 158.9) = 0.453 Hz/s.
- `Nadir: 48.340 Hz (t+6.9 s)` is the lowest frequency reached and when. `Settling: 49.144 Hz` is where it levels off
  once the response has acted.
- The strip chart is the frequency against time, from 50.05 Hz to the nadir. It falls fast, bottoms out at the nadir
  and recovers.
- The `...at HALF the inertia` line repeats the run with half the stored energy: the RoCoF doubles to -0.906 Hz/s
  (50 x 2.880 / (2 x 79.5)) and the nadir drops to 47.879 Hz.
- The frequency protection block checks the trajectory against the relay settings of the G99 standard: each relay
  `holds` here, and `78` (vector shift) says plainly it is `not evaluated` because this run has no voltage angle.

**Compare.** Three different losses on the same network. Name a unit after the case to choose it:

```
gridsim trip uk Torness
gridsim trip uk Midlands
```

| | Torness Nuclear | Hinkley Point Nuclear | Midlands CCGT |
|---|---|---|---|
| Power lost | 1125 MW | 2880 MW | 5625 MW |
| Inertia after the trip | 166.7 GVAs | 158.9 GVAs | 126.7 GVAs |
| Peak RoCoF | -0.169 Hz/s | -0.453 Hz/s | -1.110 Hz/s |
| Nadir | 49.363 Hz | 48.340 Hz | 46.486 Hz |
| Settling frequency | 49.674 Hz | 49.144 Hz | 48.225 Hz |
| RoCoF at half the inertia | -0.337 Hz/s | -0.906 Hz/s | -2.220 Hz/s |
| Frequency protection | every relay holds | every relay holds | 81U and 81R would operate |

The Midlands loss is the one to look at. A loss five times the size of Torness gives a RoCoF 6.6 times larger, because
it also removes more inertia. Its frequency protection block reads:

```
Frequency protection on this trajectory (G99 Issue 2 Table 10.1 settings; system-wide, not per site):
  81U  Underfrequency       WOULD OPERATE: run minimum frequency 46.486 Hz is below the 47.5 Hz underfrequency pickup
  81O  Overfrequency        holds: run maximum frequency 50.000 Hz (<52.0 Hz)
  81R  RoCoF                WOULD OPERATE: peak |df/dt| 1.110 Hz/s exceeds the 1.00 Hz/s RoCoF trip
  78   Vector shift / LoM   not evaluated: vector shift / loss-of-mains needs a voltage-angle transient; this run is a frequency (centre-of-inertia) trajectory with no bu ...
```

Its peak RoCoF of 1.110 Hz/s is above the 1.00 Hz/s trip setting, and its nadir of 46.486 Hz is below the 47.5 Hz
underfrequency pickup. A run that crosses a protection setting says so in capital letters, and the largest loss is the
only one that does.

**Why it matters.** The first rate of change of frequency depends only on the lost power and the stored rotating
energy (inertia). Halve the inertia and the RoCoF doubles: that is the system operator's problem as synchronous
machines are replaced by converters. Three runs and a halved-inertia line on every one of them give you the whole
argument for why a grid with less inertia is harder to run.

**Next.** [Ch. 14, Frequency studies](<0014 Frequency studies.md>) and [ch. 11](<0011 Contingency analysis.md>).

### Step 5: put a short circuit on a bus

```
gridsim fault case9 --bus 7
gridsim fault case9 --bus 7 --zf 0.5
```

**What you see.** A balanced three-phase fault at bus 7, bolted (no fault impedance), trimmed to the header and the
fastest relays:

```
$ gridsim fault case9 --bus 7
Balanced three-phase fault  -  case9  bus 7  Zf=j0.000 pu
  fault current: 9.26 pu (1.55 kA)   Thevenin Z: 0.1098 pu   faulted bus voltage: 0.000 pu
  (generator subtransient reactance synthesised at 0.20 pu; positive-sequence, so three-phase only)
  relays operating on the faulted state: 17
  | device | function | location | quantity | pickup | time | basis |
  |--------|----------|----------|----------|--------|------|-------|
  | 50 | Instantaneous overcurrent | branch 6-7 | 2.655 xIn | 2.500 | inst | branch 6-7 current 2.65x rated exceeds th ...
  | 87 | Differential | bus 7 | 9.256 pu | 0.100 | inst | busbar differential 9.26E+000 pu at bus 7 exceeds the 0.10 p ...
  | 21-Z2 | Distance | branch 6-7 | 0.103 pu | 0.127 | 0.30s | branch 6-7 apparent Z 0.103 pu is inside Zone 2 (reach ...
  | 21-Z2 | Distance | branch 7-8 | 0.073 pu | 0.091 | 0.30s | branch 7-8 apparent Z 0.073 pu is inside Zone 2 (reach ...
  | 51 | Time overcurrent | branch 6-7 | 2.655 xIn | 1.200 | 0.87s | branch 6-7 current 2.65x rated over the 1.20x pic ...
  | 51 | Time overcurrent | branch 7-8 | 2.084 xIn | 1.200 | 1.26s | branch 7-8 current 2.08x rated over the 1.20x pic ...
  | 51 | Time overcurrent | branch 8-2 | 1.621 xIn | 1.200 | 2.32s | branch 8-2 current 1.62x rated over the 1.20x pic ...
...

PROTECTION SIMULATION: a three-phase fault at bus 7 would drive 17 relay operation(s) - primary clearance by 87 (Diffe ...
[exit 0]
```

Then the same fault through 0.5 pu of fault reactance:

```
$ gridsim fault case9 --bus 7 --zf 0.5
Balanced three-phase fault  -  case9  bus 7  Zf=j0.500 pu
  fault current: 1.67 pu (0.28 kA)   Thevenin Z: 0.1098 pu   faulted bus voltage: 0.836 pu
  (generator subtransient reactance synthesised at 0.20 pu; positive-sequence, so three-phase only)
  relays operating on the faulted state: 1
  | device | function | location | quantity | pickup | time | basis |
  |--------|----------|----------|----------|--------|------|-------|
  | 87 | Differential | bus 7 | 1.671 pu | 0.100 | inst | busbar differential 1.67E+000 pu at bus 7 exceeds the 0.10 pu bias pickup (internal fault) |

PROTECTION SIMULATION: a three-phase fault at bus 7 would drive 1 relay operation(s) - primary clearance by 87 (Differential) on bus 7, instantaneously.
[exit 0]
```

*Generic settings.* The relay settings behind `fault` are generic too: the table is a screen of the case, not of your relays.

**How to read it.**

- `fault current: 9.26 pu (1.55 kA)` is the current into the fault. One per unit of current at 345 kV on a 100 MVA
  base is 0.1673 kA, and 9.256 x 0.1673 = 1.55 kA.
- `Thevenin Z: 0.1098 pu` is the impedance of the whole network as seen from the fault. The fault current is the
  prefault voltage at bus 7 (1.016 pu) divided by it: 1.016 / 0.1098 = 9.25 pu. The printed impedance is rounded; the
  exact current, 9.256 pu, shows in the `87` row.
- `faulted bus voltage: 0.000 pu` is the bolted fault pulling bus 7 to zero. Every other bus sags too: bus 8 falls to
  0.380 pu and bus 6 to 0.408 pu, and the highest voltage in the table, bus 4, is still down at 0.706 pu.
- Each row of the relay table is a protection element that would operate: the device number (50 instantaneous
  overcurrent, 87 differential, 21 distance, 51 time overcurrent, 49 thermal, 27 undervoltage), where it is, the
  measured quantity against its pickup, and how fast it acts. `inst` is instant; `0.30s`, `0.87s` and `2.32s` are the
  delays.
- The closing line names the primary clearance, the `87` busbar differential, which clears the fault instantaneously.
  The slower 21 and 51 elements are the back-up.
- With 0.5 pu of fault reactance the current falls to 1.67 pu: 1.016 / (0.1098 + 0.5) = 1.67. Bus 7 stays at 0.836 pu
  (1.67 x 0.5), and only the differential element operates.

**Compare.** The bolted fault at two more buses (`gridsim fault case9 --bus 5`, `gridsim fault case9 --bus 1`), set
beside bus 7 and the fault through 0.5 pu:

| Fault | Thevenin Z | Fault current | Relay elements operating | Primary clearance |
|---|---|---|---|---|
| bus 7, bolted | 0.1098 pu | 9.26 pu, 1.55 kA | 17 | 87 at bus 7 |
| bus 5, bolted | 0.1226 pu | 8.26 pu, 1.38 kA | 16 | 87 at bus 5 |
| bus 1, bolted (the slack generator's bus) | 0.0621 pu | 16.75 pu, 2.80 kA | 12 | 87 at bus 1 |
| bus 7, through 0.5 pu | 0.1098 pu | 1.67 pu, 0.28 kA | 1 | 87 at bus 7 |

A fault on the generator's own bus draws the most current, 2.80 kA, because the generator sits right behind it and the
impedance is the smallest: 0.0621 pu against 0.1098 pu at bus 7. A fault out in the network draws less: 1.55 kA at
bus 7 and 1.38 kA at bus 5. The fault through 0.5 pu drops to 1.67 pu and leaves one relay element operating, which is
why a high-impedance fault is the hard case for protection settings.

**Why it matters.** Fault current is set by the Thevenin impedance behind the fault (0.1098 pu here) plus the fault's
own impedance, and protection sees only the current and voltage it is given. You can predict the answer with a
calculator, then confirm it on the screen, which is how short-circuit analysis becomes intuitive.

**Next.** [Ch. 12, Faults, short circuit and protection grading](<0012 Faults, short circuit and protection grading.md>).

### Step 6: find how long a fault may last

```
gridsim stability case9 --screen
```

**What you see.** The three generator buses ranked by critical clearing time, with the long explanatory footer
trimmed:

```
$ gridsim stability case9 --screen
GridSim  -  TRANSIENT STABILITY SCREEN (classical multi-machine)  *  WSCC-9
==================================================================
3 machines (0 converter / power-flow-only / zero-inertia units held)  *  3 generator-bus faults  *  X'd = Anderson-Fouad

 Rank  Fault bus   CCT (ms)
    1          3        302   <- most critical
    2          2        312   NON-MONOTONE: holds again at 320 ms
    3          1        498   NON-MONOTONE: holds again at 502 ms

Self-clearing 3-phase fault at each generator bus; lower critical clearing time = less margin.
```

**How to read it.**

- `3 machines ... X'd = Anderson-Fouad` says the study treats each generator as a classical swinging machine behind
  its transient reactance, with the published Anderson-Fouad values.
- `Rank` orders the faults from the least margin to the most. `CCT (ms)` is the critical clearing time: the longest a
  fault at that bus can stay on before the machines lose synchronism. Bus 3 is first at 302 ms and is marked
  `most critical`.
- `NON-MONOTONE: holds again at 320 ms` is a warning on buses 2 and 1. The CCT reported is the first clearing time that
  loses synchronism, found from below. A slightly longer time can hold again by luck of the swing, and GridSim tells you
  so rather than letting you read a longer time as safe.
- The footer, trimmed here, states the resolution (2 ms) and the window (5 s after the fault clears).

**Compare.** The single-bus run gives the bracket and the machine data. Here is bus 2:

```
$ gridsim stability case9 --fault-bus 2
GridSim  -  TRANSIENT STABILITY (classical multi-machine)  *  WSCC-9
==================================================================
3 machines (0 converter / power-flow-only / zero-inertia units held)  *  fault bus 2  *  X'd = Anderson-Fouad

  Bus   H sys (s)   |E'| pu  delta0 (deg)
    1      58.509     1.047           0.9
    2      12.288     1.034          14.8
    3       3.853     1.017          11.3

Critical clearing time for a 3-phase fault at bus 2:  312 ms
...
  (bracket: clearing at 312 ms holds synchronism, at 314 ms it is lost)
  NON-MONOTONE: clearing at 320 ms holds synchronism again (a stable pocket above the first loss); the reported CCT is the first loss from below, so do not read a longer ...
```

| Fault at | CCT | Clearing 2 ms later | Non-monotone |
|---|---|---|---|
| bus 3 (H 3.853 s) | 302 ms | loses synchronism at 304 ms | no |
| bus 2 (H 12.288 s) | 312 ms | loses synchronism at 314 ms | yes, holds again at 320 ms |
| bus 1 (H 58.509 s) | 498 ms | loses synchronism at 500 ms | yes, holds again at 502 ms |
| bus 7 (a load bus) | 550 ms | loses synchronism at 552 ms | yes, holds again at 558 ms |

Bus 3 has the smallest inertia constant, 3.853 s against 58.509 s at bus 1, so its machine accelerates fastest and the
fault has the least time to clear. A fault at the load bus 7 is further from any generator and leaves 550 ms. (For the
bus 3 row the screen above reads `most critical` with no note; its own run prints the bracket 302 ms and 304 ms and no
`NON-MONOTONE` line.)

**Why it matters.** The CCT is the longest a fault can stay on before the machines lose synchronism. Compare it with
the clearing time your protection achieves: the difference is your margin. The `NON-MONOTONE` note warns that a longer
clearing time can happen to hold again; it is never a safe design point.

**Next.** [Ch. 15, RMS, modal and impedance stability](<0015 RMS, modal and impedance stability.md>).

### Step 7: replay a real disturbance

```
gridsim replay-event gb-2019-08-09 --out results/replay-gb-2019-08-09
```

**What you see.** The 9 August 2019 loss of Hornsea and Little Barford, run against the model and compared with what
the grid recorded, with the provenance and trace lines trimmed:

```
$ gridsim replay-event gb-2019-08-09 --out results/replay-gb-2019-08-09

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

**How to read it.**

- `total loss: 2768 MW` against `pre-event inertia: 215.0 GVA.s` is the whole event: a large infeed lost from a system
  with that much stored rotating energy.
- `RoCoF` is the rate of change of frequency just after the loss. The model gives -0.171 Hz/s and the record -0.170,
  1 % apart. Less inertia would make it steeper.
- `Nadir` is the lowest frequency reached: 48.84 Hz in the model, 48.80 Hz in the record, 0.04 Hz apart.
- `Nadir envelope` moves the model's uncertain constants through their stated ranges. The recorded nadir lies inside,
  so the model is consistent with the record within its own error bars.
- `BELOW STATUTORY (49.5 Hz)` says the frequency went below the statutory limit, as it did on the day.
- `VERDICT: REPRODUCED` is the gate. The exit code is 0, and the counterfactual verbs now accept this event.

**Compare.** The 22 December 2023 event on the same command reads `MARGINAL` and exits 3: RoCoF -0.123 against -0.102
Hz/s (20 % out) and nadir 48.98 against 49.27 Hz (0.30 Hz out). GridSim does not adjust the model to make it pass, and
refuses the counterfactual verbs on that event until the baseline matches.

**Why it matters.** A model is worth trusting only to the extent that it reproduces a real event, and here you can
see the comparison and the verdict, including a case where the model does not match. The replay is history, so it
runs anywhere.

**Next.** [Ch. 18, Replaying recorded events](<0018 Replaying recorded events.md>), then
[ch. 39, Teaching exercises](<0039 Teaching exercises.md>) for three exercises built on this and the cases above.

## Academic

You want results you can publish, repeat and defend. This hour shows that a run repeats to the last bit, how to
compare two result files, how to audit a solution against the physical laws, and how GridSim's answers line up with
published references and with pandapower.

### Step 1: repeat a run to the last bit

```
gridsim pf case30 --json same.json
sha256sum same.json
gridsim pf case30 --json same.json
sha256sum same.json
```

On Windows PowerShell use `Get-FileHash same.json` in place of `sha256sum`.

A caveat before you compare anything: the hash printed below is not the one you will see. The result file records the
program that wrote it and the arguments it was given, so its hash depends on your build and your file names. What has
to match is your own two hashes, one from each run.

**What you see.** The console report, with a line on stderr saying the file was written (trimmed here to the header and
the last lines):

```
$ gridsim pf case30 --json same.json
Power flow - IEEE 30-bus (30 buses)
  converged in 3 iteration(s), mismatch 9.57E-010 pu   losses 2.444 MW / -6.785 MVAr
  voltage range 0.9606 - 1.0000 pu
...
[pf] wrote ...\same.json
[exit 0]
```

Then the two hashes, one after each run:

```
7645cfc061cfbe03308be2f177d611f6b26e0255902174d7d6db5a10243bfe88 *same.json
7645cfc061cfbe03308be2f177d611f6b26e0255902174d7d6db5a10243bfe88 *same.json
```

The result file the run wrote starts like this:

```
{
  "schema": "gridsim-cli-result/1",
  "tool": "gridsim 2.1.174+def46d29b72474087d1aafcec2c2a2ae4c464bbe",
  "buildStatus": "RELEASE",
  "verb": "pf",
  "args": [
    "pf",
    "case30",
    "--json",
    "same.json"
  ],
  "exitCode": 0,
  "summary": {
    "case": "IEEE 30-bus",
    "buses": 30,
    "converged": true,
    "iterations": 3,
    "max_mismatch_pu": 9.569994241509505E-10,
    "loss_mw": 2.443803129740818,
    "loss_mvar": -6.785194368223477,
    "vmin_pu": 0.9606237083908941,
    "vmax_pu": 1,
    "distributed_slack": null,
    "switched_shunts": null,
    "shunts_settled": null
```

**How to read it.**

- `converged in 3 iteration(s), mismatch 9.57E-010 pu   losses 2.444 MW / -6.785 MVAr` is the study in one line: the
  iteration count, the final error and the real and reactive losses.
- The two SHA-256 lines are identical. Equal hashes mean equal bits: every number in the file, to its last digit, came
  out the same on the second run.
- The file is the record you cite. `tool` carries the release number and the commit that produced the numbers, and
  `buildStatus` says whether that is a release (`RELEASE`, as in these captures) or any other build (`UNSUPPORTED BUILD`). `args` is the command that was run, and `summary` and `tables` hold the results at
  full precision: `2.443803129740818` MW, not 2.44.

**Compare.** What changes a hash and what does not, from the runs of this step and the next:

| Run | Hash against `same.json` | Why |
|---|---|---|
| `pf case30 --json same.json`, run again | identical | same program, same case, same arguments |
| `pf case30 --json run1.json` | different | the file name is part of the recorded arguments |
| `pf case30 --json run2.json` | different from `run1.json` too | again only the file name differs (step 2 shows it) |
| `pf case14 --json c14.json` | different | a different case, so different numbers |

The file name decides the hash, so keep it the same when you want to compare hashes, and use `result-diff` (step 2)
when you want to compare content.

**Why it matters.** A reviewer who runs your command gets your numbers, to the last bit: on another day, another thread
count, another CPU tier or another operating system. That turns a table in a paper from a claim into something a
reader can reproduce in a minute, and the hash is the receipt you put in the supplementary material.

**Next.** [Ch. 36, Determinism and reproducibility](<0036 Determinism and reproducibility.md>), including its three
stated exceptions.

### Step 2: compare two result files

```
gridsim pf case30 --json run1.json
gridsim pf case30 --json run2.json
gridsim result-diff run1.json run2.json
```

**What you see.** The comparison of two runs of the same command:

```
$ gridsim result-diff run1.json run2.json
result-diff gridsim-result-diff/1
a  ...\run1.json
b  ...\run2.json
FIRST      CHANGED $.args[3]  "run1.json" -> "run2.json"
result: 1 difference
[exit 3]
```

**How to read it.**

- `result-diff gridsim-result-diff/1` is the report format. `a` and `b` are the two files compared.
- `FIRST CHANGED $.args[3] "run1.json" -> "run2.json"` names the field that differs by its path in the document and
  prints both values. This is the only difference: the argument carrying the file name.
- `result: 1 difference` is the verdict, and the exit code is 3. A difference is a finding, not a crash, so a script
  can gate on it.

**Compare.** Two runs that differ for a real reason. First the same case with the real-power balance shared among all
six generators (`--distributed-slack pmax`) instead of landing on the reference bus:

```
gridsim pf case30 --distributed-slack pmax --json ds.json
gridsim result-diff run1.json ds.json
```

```
$ gridsim result-diff run1.json ds.json
result-diff gridsim-result-diff/1
a  ...\run1.json
b  ...\ds.json
FIRST      LENGTHCHANGED $.args  4 -> 6
           CHANGED $.args[2]  "--json" -> "--distributed-slack"
           CHANGED $.args[3]  "run1.json" -> "pmax"
           CHANGED $.summary.max_mismatch_pu  9.569994241509505E-10 -> 9.236393871958626E-10  (198472854667264 ulp, abs 3.3360036955087935E-11)
           CHANGED $.summary.loss_mw  2.443803129740818 -> 2.4170110841534065  (60330323261980 ulp, abs 0.02679204558741155)
           CHANGED $.summary.loss_mvar  -6.785194368223477 -> -6.851264931554258  (74388841099166 ulp, abs 0.06607056333078098)
           CHANGED $.summary.vmin_pu  0.9606237083908941 -> 0.9607678808836508  (1298590369313 ulp, abs 0.0001441724927567778)
           TYPECHANGED $.summary.distributed_slack  null -> "pmax"
...
... 17 more not listed (--max-differences)
result: 117 differences
[exit 3]
```

Then a different case altogether (`result-diff run1.json c14.json`, case30 against case14):

```
FIRST      CHANGED $.args[1]  "case30" -> "case14"
           CHANGED $.args[3]  "run1.json" -> "c14.json"
           CHANGED $.summary.case  "IEEE 30-bus" -> "IEEE 14-bus"
           CHANGED $.summary.buses  30 -> 14  (5066549580791808 ulp, abs 16)
           CHANGED $.summary.iterations  3 -> 2  (2251799813685248 ulp, abs 1)
           CHANGED $.summary.max_mismatch_pu  9.569994241509505E-10 -> 1.3157486905557292E-10  (13048507929722880 ulp, abs 8.25424 ...
           CHANGED $.summary.loss_mw  2.443803129740818 -> 13.393272357432002  (11043985872282483 ulp, abs 10.949469227691184)
           CHANGED $.summary.loss_mvar  -6.785194368223477 -> 8.937543870467078  (9240546476094818588 ulp, abs 15.722738238690555)
           CHANGED $.summary.vmin_pu  0.9606237083908941 -> 1.01  (399706100709708 ulp, abs 0.04937629160910595)
           CHANGED $.summary.vmax_pu  1 -> 1.09  (405323966463345 ulp, abs 0.09000000000000008)
```

| Comparison | Differences | What moved |
|---|---|---|
| `run1.json` against `run2.json` | 1 | the file name in the arguments |
| case30 against the distributed-slack run | 117 | losses 2.4438 to 2.4170 MW; the reference bus output 25.97 to 24.11 MW; the five other units take 1.83 MW of the balance |
| case30 against case14 | the whole document | every number: this is not the same study |

Each difference carries its distance in units in the last place (`ulp`) for numbers, so you can tell a one-bit
disagreement from a real change. The `distributed-slack` comparison is the kind a paper reports: one option changed,
and exactly the numbers that depend on it moved.

**Why it matters.** `result-diff` compares every number as an IEEE double, so "the same to three decimals" stops
being the standard of agreement. You can show that two runs agree exactly, or point to the first field where they do
not.

**Next.** [Result files](<0019 CLI reference.md#result-files>) and [result-diff](<0019 CLI reference.md#result-diff>)
in the CLI reference.

### Step 3: audit a solution against the laws

```
gridsim physics-check case14
```

**What you see.** The ten laws, with the long explanatory text of each row cut at 170 characters and laws 5 and 7 left
out:

```
$ gridsim physics-check case14
Physics-law audit  -  case14  (14 buses, converged=True, tol 1.0E-006 MVA = BaseMva 100 x 1e-8)
| # | law | status | residual | unit | detail |
|---|-----|--------|----------|------|--------|
| 1 | Conservation of energy | Holds | 2.38E-013 | MW | independent dissipation 13.393272 MW (branch 13.3933 + shunt 0.0000) vs reported loss 13.393272 MW |
| 2 | Ohm's law | Holds | 9.59E-014 | MVA | independent per-branch flow vs solver-reported line flow |
| 3 | Joule heating | Holds | 2.34E-013 | MW | total network loss 13.393272 MW vs reported 13.393272 MW |
| 4 | Faraday induction | Constitutive | - | - | embodied in transformer tap ratio and generator EMF E' = V + jX'I; no field model to check |
...
| 6 | Kirchhoff's current law | Holds | 2.01E-009 | MW | network real injection vs specified, at constrained buses |
...
| 8 | Complex power S = V I* | Holds | 1.32E-008 | MVA | same residual as law 6, reactive component included at 9 PQ bus(es), by the bus types the solve ended with |
| 9 | AC phase & frequency synchronism | NotApplicable | - | Hz | NOT SCORED: steady-state snapshot at 50 Hz with no trajectory; law 9 is scored only when a dynamics call ...
| 10 | Gauss's law / Coulomb | NotModeled | - | - | field/geometry law outside a positive-sequence phasor model; not represented |

GATE: PASS  -  state is physically admissible (all hard laws hold).
[exit 0]
```

**How to read it.**

- The first line says how the audit was set up: 14 buses, converged, with a tolerance of 1E-006 MVA (the base of 100
  MVA times 1E-8).
- Each law has a status. `Holds` means the residual is inside the tolerance. The residual column is how far from
  perfect the law is, and the numbers here, from 1E-013 to 1.32E-008, are rounding noise.
- Law 1 is the conservation of energy: the audit adds up the dissipation branch by branch and compares it with the loss
  the solver reported, 13.393272 MW both ways, to 2.38E-013 MW. Law 6, Kirchhoff's current law, is the one the solver
  itself drives to zero, so it has the largest residual, 2.01E-009 MW, and still sits far inside the tolerance.
- `Constitutive` and `NotApplicable` are honest labels: law 4 is built into the transformer model and cannot be
  checked from outside, and law 9 (frequency synchronism) is not scored on a steady-state snapshot. `NotModeled` is
  the field law the positive-sequence model does not represent. None of these is a pass that was not earned.
- `GATE: PASS` means every hard law holds. A failed gate exits 3.

**Compare.** The same audit on case9 (`gridsim physics-check case9`), set beside case14:

| Law | case9 residual | case14 residual |
|---|---|---|
| 1 Conservation of energy | 2.84E-014 MW | 2.38E-013 MW |
| 2 Ohm's law | 4.26E-014 MVA | 9.59E-014 MVA |
| 3 Joule heating | 1.60E-014 MW | 2.34E-013 MW |
| 6 Kirchhoff's current law | 1.71E-012 MW | 2.01E-009 MW |
| 8 Complex power S = V I* | 1.71E-012 MVA | 1.32E-008 MVA |
| Total loss, audit against solver | 4.641021 MW both | 13.393272 MW both |
| Gate | PASS | PASS |

The residuals grow with the size of the network and the loading, and every one stays inside the tolerance: the largest,
1.32E-008 MVA, is 76 times below the 1.0E-006 limit. The audit also differs honestly between the two: law 9 reports a steady-state snapshot at 60 Hz for case9
and at 50 Hz for case14.

**Why it matters.** The check recomputes the losses and flows independently of the solver, so a reviewer does not
have to trust the solver's own convergence report. A table of ten laws and ten residuals is a paragraph in your methods
section that writes itself.

**Next.** [Ch. 27, Validation tools](<0027 Validation tools.md>).

### Step 4: match a published optimal power flow

```
gridsim acopf-full case9
```

**What you see.** The full AC optimal power flow (primal-dual interior point) on case9:

```
$ gridsim acopf-full case9
AC-OPF (full AC, primal-dual interior point) - IEEE 9-bus (WSCC) (9 buses, 3 units)
  converged in 11 iteration(s)  objective 5296.69 cost units/h  generation 318.307 MW  load 315.000 MW  losses 3.307 MW
  dispatch (largest 3 of 3 units):
      unit 1    bus 2          134.32 MW       0.05 MVAr
      unit 2    bus 3           94.19 MW     -22.62 MVAr
      unit 0    bus 1           89.80 MW      12.94 MVAr
  nodal prices (cost units/MWh; reactive per MVArh): highest 24.9985 at bus 9, lowest 24.0345 at bus 2
      bus 9      LMP    24.9985  reactive    0.1116  V 1.0717 pu    -4.616 deg
      bus 5      LMP    24.9985  reactive    0.0266  V 1.0844 pu    -3.982 deg
      bus 4      LMP    24.7559  reactive    0.0044  V 1.0942 pu    -2.463 deg
      bus 1      LMP    24.7557  reactive    0.0000  V 1.1000 pu    -0.000 deg
      bus 7      LMP    24.2539  reactive    0.0355  V 1.0895 pu    -1.197 deg
      bus 6      LMP    24.0759  reactive    0.0000  V 1.1000 pu     0.602 deg
      bus 3      LMP    24.0759  reactive   -0.0000  V 1.0866 pu     3.249 deg
      bus 8      LMP    24.0345  reactive    0.0000  V 1.1000 pu     0.905 deg
      bus 2      LMP    24.0345  reactive   -0.0000  V 1.0974 pu     4.893 deg
  binding constraints: 3
      Vmax bus 8                            shadow price 77.4572
      Vmax bus 6                            shadow price 75.3287
      Vmax bus 1                            shadow price 8.3844
[exit 0]
```

**How to read it.**

- `converged in 11 iteration(s)  objective 5296.69 cost units/h` is the cheapest total cost of meeting the load while
  honouring every limit. The generation of 318.307 MW is the 315.000 MW load plus 3.307 MW of losses.
- The dispatch table gives each unit's real and reactive output at the optimum: unit 1 at bus 2 is the largest at
  134.32 MW, unit 2 at bus 3 produces 94.19 MW and absorbs 22.62 MVAr, and unit 0 at bus 1 produces 89.80 MW.
- The nodal prices are the marginal cost of one more MW at each bus. They span 24.0345 at bus 2 to 24.9985 at buses 5
  and 9, and the spread between buses is the cost of delivering power to them.
- `binding constraints: 3` are the limits that cost money: the voltage upper limits at buses 8, 6 and 1. The shadow
  price says how much the objective would fall per unit of relaxation. The optimiser raised those buses to the 1.1 pu
  ceiling (see the `V` column) to cut the losses. The reference angle at bus 1 is zero
  to the printed digits; it prints as `-0.000`.

**Compare.** Three optimal-dispatch answers for the same case, with the MATPOWER figures the manual quotes for the
full AC OPF (the `.m` file carries the cost curves: `gridsim acopf case9.m --costs case`, `gridsim dcopf case9.m
--costs case`):

| | DC OPF (no losses) | AC with loss loop | Full AC OPF |
|---|---|---|---|
| Total cost | 5,216.03 | 5,310.47 | 5296.69 |
| Losses | 0 (lossless model) | 3.906 MW | 3.307 MW |
| Bus 1 | 86.56 MW | 87.79 MW | 89.80 MW |
| Bus 2 | 134.38 MW | 135.96 MW | 134.32 MW |
| Bus 3 | 94.06 MW | 95.16 MW | 94.19 MW |
| MATPOWER `runopf` | not applicable | not applicable | 5296.69; 89.80, 134.32, 94.19 MW |

The full AC column is the figure MATPOWER's `runopf` prints for the same case: objective 5296.69 per hour and
dispatch 89.80, 134.32 and 94.19 MW, the same to the digits printed. The DC model is cheaper only because it cannot
see the 3.3 MW of losses, and the loss-loop version is dearer because it carries 3.906 MW of losses where the full AC optimum, free to raise
voltages, carries 3.307 MW. Set against a different network, `gridsim acopf-full case14` converges in 11 iterations as well, with an objective of 8081.53,
generation of 268.287 MW against 259.000 MW load, and 5 binding constraints including a generator minimum.

**Why it matters.** These are the figures MATPOWER's `runopf` prints for the same case, so you can check GridSim
against a reference your field already trusts. Citing a result that matches a published one, with the command that
reproduces it, is a stronger sentence than "we verified the solver".

**Next.** [Ch. 6](<0006 OPF, CPF, taps, distribution factors and losses.md>), which also covers `acopf-opt` and
`acscopf`.

### Step 5: find the loadability limit

```
gridsim cpf case9
```

**What you see.** The continuation power flow:

```
$ gridsim cpf case9
CPF - IEEE 9-bus (WSCC) (9 buses)  [load scaled uniformly, slack absorbs the balance]
  max loadability lambda = 2.373046875  (base demand 315.0 MW -> 747.5 MW at the last converged point; nose bracketed to 0.001)
  margin 137.30% above base load
[exit 0]
```

**How to read it.**

- `load scaled uniformly, slack absorbs the balance` states the loading direction: every load rises by the same
  factor, and the slack bus supplies the extra.
- `max loadability lambda = 2.373046875` is the largest factor at which the power flow still solves. The base demand of
  315.0 MW becomes 315.0 x 2.373046875 = 747.5 MW at the last point that converged.
- `nose bracketed to 0.001` is the precision of the search: the nose of the PV curve lies within 0.001 of that lambda.
- `margin 137.30% above base load` is the distance to collapse as a percentage: 100 x (2.373046875 - 1).

**Compare.** The same continuation on the other two networks:

| | case9 | case14 | case30 |
|---|---|---|---|
| Base demand | 315.0 MW | 259.0 MW | 189.2 MW |
| Maximum loadability lambda | 2.373046875 | 1.759765625 | 2.359375 |
| Demand at the nose | 747.5 MW | 455.8 MW | 446.4 MW |
| Margin above base load | 137.30% | 75.98% | 135.94% |

case14 reaches its limit with 75.98% of headroom, case9 with 137.30%: the 14-bus network has 61.3 percentage points less
headroom than the 9-bus one. A coarser
search (`--step 0.5 --min-step 0.01`) returns a looser lambda of 2.359375 in 13 power flows instead of 20, which is the
trade you make when a study needs thousands of these.

**Why it matters.** The continuation power flow traces the system to the nose of the PV curve, where the voltage gives
way: a standard result in voltage stability teaching and research. You get the number, and the three-line explanation
of it, without writing a continuation solver.

**Next.** [cpf](<0019 CLI reference.md#cpf>) in the CLI reference, for the step controls and the PV curve export.

### Step 6: cross-check with pandapower

```
gridsim crossval case9
```

This needs a Python with `pandapower` installed (`pip install pandapower`); point `GRIDSIM_PYTHON` at it if it is not
the first Python on your `PATH`.

**What you see.** GridSim solves the case, hands the solution to pandapower, and compares:

```
$ gridsim crossval case9
[crossval] solved 'case9' (converged, 5 iters) -> results\crossval-case9\solve-export.json
[crossval] solve tolerance 1E-14 pu (the tightest of 1e-8 ... 1e-15 that converged; final mismatch 3.668E-015 pu)
[crossval] Python: ...\python.exe (from GRIDSIM_PYTHON)

=== Cross-validation vs pandapower: case9 ===
  buses compared: 9
  max |delta Vm|: 5.551E-016 pu   max |delta Va|: 9.301E-017 rad (5.329E-015 deg)
  tolerance: 9.095E-013 pu, 9.095E-013 rad   -> AGREES

  -> ...\crossval-case9
[exit 0]
```

**How to read it.**

- GridSim solves the case again at the tightest tolerance that converges (`1E-14 pu`, 5 iterations), so the comparison
  is not limited by its own stopping rule.
- `buses compared: 9` and the two maxima are the result: the largest voltage magnitude difference is 5.551E-016 pu and
  the largest angle difference 9.301E-017 rad, which is 5.329E-015 degrees.
- The tolerance, 9.095E-013, is 4096 machine epsilons. The result is more than three orders of magnitude inside it, and
  the verdict is `-> AGREES`.
- The last line is the folder holding the solve export, `results\crossval-case9`.

**Compare.** The same cross-check on case14, and what you see when pandapower is missing:

```
$ gridsim crossval case14
...
=== Cross-validation vs pandapower: case14 ===
  buses compared: 14
  max |delta Vm|: 4.441E-016 pu   max |delta Va|: 1.085E-015 rad (6.217E-014 deg)
  tolerance: 9.095E-013 pu, 9.095E-013 rad   -> AGREES
```

```
$ gridsim crossval case9
...
[crossval] Python: ...\Python312\python.exe (from PATH (...\Python312))
[crossval] sidecar unavailable (...\Python312\python.exe): crossval: SKIPPED (exit 77): the Python package 'numpy' is not installed in ...\Python312\python.exe (No module named 'numpy'). Nothing was validated. Install it (pip install numpy) or run this script with an interpreter that has it.
           install pandapower into that interpreter (pip install pandapower), or point GRIDSIM_PYTHON at one that has it (or activate its virtual environment). The export is at results\crossval-case9\solve-export.json.
[exit 77]
```

| | case9 | case14 |
|---|---|---|
| Buses compared | 9 | 14 |
| Largest voltage magnitude difference | 5.551E-016 pu | 4.441E-016 pu |
| Largest angle difference | 9.301E-017 rad | 1.085E-015 rad |
| Tolerance | 9.095E-013 | 9.095E-013 |
| Verdict | AGREES | AGREES |

Without a Python that has pandapower the verb writes the solve export, says why it skipped and exits 77. Nothing was
compared, and it says so (the sidecar's own message reads "Nothing was validated"); an automated pipeline can treat 77 as "skipped" without mistaking it for a pass.

Two published references sit beside pandapower, and both match. For case9 the published MATPOWER solution has the slack
bus at 71.64 MW and the total loss at 4.641 MW, and GridSim's own power flow prints 71.641 MW and 4.641021 MW (step 1
of the Student section and the `loss_mw` field of the result file). The MATPOWER OPF figures were set beside GridSim's
in step 4.

**Why it matters.** An independent solver reaching the same state, to rounding, is evidence a reviewer can rerun.
Three references (pandapower, MATPOWER's power flow and MATPOWER's OPF), each repeatable from a command line, is the
cross-check paragraph of your paper.

**Next.** [Ch. 27, Validation tools](<0027 Validation tools.md>) for the residual check and the other sidecars, and
[How GridSim is verified](<../validation/how-gridsim-is-verified.md>) for the whole record.

## Engineering

You design or assess plant and protection. This hour covers a GB model with tap changers, fault currents and relay
operation, the IEC 60909 duty, relay grading, critical clearing time and the model exchange round trip.

### Step 1: solve the reduced GB model

```
gridsim uk --once
```

**What you see.** The 10-zone GB model, 20 buses at 400 kV and 132 kV, trimmed to the header, three buses, the boundary
table and the closing lines:

```
$ gridsim uk --once
GridSim  -  GB reduced (10-zone)
20 buses  24 branches  29 generators  base 10000 MVA  50 Hz
========================================================================
Converged (3 NR iters, 3 OLTC passes, max mismatch 1.29E-011 p.u.)
Generator output 39.56 GW  Demand 39.50 GW  Losses 55.6 MW  Inertia 171.7 GVAs

Bus  Name                            kV    Vm(pu)  Va(deg)    P(MW)   Q(MVAr)
------------------------------------------------------------------------------
...
  6  Midlands 400kV                 400   1.040     0.00    4890.6     885.0
...
  8  London & South East 400kV      400   1.040    -0.28    4100.0    2403.8
...
108  London & South East 132kV      132   1.002    -2.66   -8500.0   -2130.3
...
Boundary                          Flow(MW)  Limit(MW)  Loading
----------------------------------------------------------------
B4 Upper North (Scotland)           1550      3200    48.4%
B6 Scotland-England (SCOTEX)        2322      6600    35.2%
B7/B8 North-Midlands                1247     12000    10.4%
SW Peninsula & S Wales (expor...      3051      4500    67.8%

Most-loaded branches:
  T6 GSP Midlands                 6508 MW    84.6%
  T3 GSP N England                5505 MW    81.7%
  T8 GSP London & SE              8513 MW    80.7%
  T4 GSP Yorkshire                4504 MW    77.8%
  T7 GSP East Anglia              3002 MW    77.7%

Voltage range: 0.998 - 1.040 p.u. (in band)
Total losses: 55.57 MW, -5918.65 MVAr
Protection simulation: 1 event(s) suggested  -  e.g. on Moyle, relay 32 (Reverse power) would likely operate (Moyle is absorbing 150.0 MW (reverse/motoring past the 5 MW pickup)). Run `protection-chec ...
[exit 0]
```

*Generic settings.* The protection lines above come from generic relay settings, not the settings of any real scheme. Read them as a screen of the case, not of your relays.

**How to read it.**

- `20 buses  24 branches  29 generators  base 10000 MVA  50 Hz` is the model. Each zone has a 400 kV and a 132 kV bus,
  joined by a grid supply point (GSP) transformer.
- `Converged (3 NR iters, 3 OLTC passes ...)`: the Newton solve ran, and an outer loop stepped the on-load tap changers
  (OLTC) of the ten GSP transformers three times until each controlled bus sat inside its deadband. The result is the
  tap-settled state, not a flat start.
- The 400 kV buses all sit at 1.040 pu, the generator set point. The 132 kV buses sit between 0.998 and 1.010 pu: that
  is the OLTC doing its job on the demand side.
- `Boundary` is the loading of the transmission boundaries against their limits. B6, the Scotland-England boundary
  (SCOTEX), carries 2322 MW against 6600 MW: 35.2%. The busiest is the South West peninsula at 67.8%.
- `Most-loaded branches` ranks the transformers: `T6 GSP Midlands` carries 6508 MW, 84.6% of its rating.
- The protection line is a passive check of the solved state against generic relay settings. It names one event: the
  reverse-power element (`32`) on the Moyle interconnector would operate, because Moyle is absorbing 150.0 MW past its
  5 MW pickup.

**Compare.** The same command on a case with no tap changers, and on the loaded boundaries:

| | case9 (step 1 of the Student section) | uk (this step) |
|---|---|---|
| Converged | 4 NR iters, 0 OLTC passes | 3 NR iters, 3 OLTC passes |
| Base | 100 MVA, 60 Hz | 10000 MVA, 50 Hz |
| Generation, demand | 0.32 GW, 0.32 GW | 39.56 GW, 39.50 GW |
| Losses | 4.6 MW | 55.6 MW |
| Inertia | 7.5 GVAs | 171.7 GVAs |
| Voltage range | 0.996 - 1.040 (in band) | 0.998 - 1.040 (in band) |
| Protection simulation | no relay would operate | 1 event: relay 32 on Moyle |

| Boundary | Flow | Limit | Loading |
|---|---|---|---|
| B4 Upper North (Scotland) | 1550 MW | 3200 MW | 48.4% |
| B6 Scotland-England (SCOTEX) | 2322 MW | 6600 MW | 35.2% |
| B7/B8 North-Midlands | 1247 MW | 12000 MW | 10.4% |
| SW Peninsula & S Wales | 3051 MW | 4500 MW | 67.8% |

The GB model loses 55.6 MW against case9's 4.6 MW, and its tap-changer loop takes three passes to settle the GSP
transformers where case9 has none to run. The report layout is the same for both, so the case you already know is the
template for the one you do not.

**Why it matters.** The three OLTC passes are the on-load tap changers stepping the ten grid supply point transformers
until their controlled buses sit inside their deadbands. A power flow that ignores the taps gives a distribution
voltage the real system would never hold. The protection line is a passive check of every solved state, so you meet
a reverse-power condition in the base case rather than in the field.

**Next.** [Ch. 5, Running power flows](<0005 Running power flows.md>) and [ch. 2](<0002 Loading networks.md>) for
the GB models.

### Step 2: see which relays operate for a fault

```
gridsim fault case9 --bus 7
```

**What you see.** The whole protection picture for a bolted three-phase fault at bus 7, with the `basis` column cut:

```
$ gridsim fault case9 --bus 7
Balanced three-phase fault  -  case9  bus 7  Zf=j0.000 pu
  fault current: 9.26 pu (1.55 kA)   Thevenin Z: 0.1098 pu   faulted bus voltage: 0.000 pu
  (generator subtransient reactance synthesised at 0.20 pu; positive-sequence, so three-phase only)
  relays operating on the faulted state: 17
  | device | function | location | quantity | pickup | time | basis |
  |--------|----------|----------|----------|--------|------|-------|
  | 50 | Instantaneous overcurrent | branch 6-7 | 2.655 xIn | 2.500 | inst | branch 6-7 current 2.65x rated exce ...
  | 87 | Differential | bus 7 | 9.256 pu | 0.100 | inst | busbar differential 9.26E+000 pu at bus 7 exceeds the ...
  | 21-Z2 | Distance | branch 6-7 | 0.103 pu | 0.127 | 0.30s | branch 6-7 apparent Z 0.103 pu is inside Zone 2 ( ...
  | 21-Z2 | Distance | branch 7-8 | 0.073 pu | 0.091 | 0.30s | branch 7-8 apparent Z 0.073 pu is inside Zone 2 ( ...
  | 51 | Time overcurrent | branch 6-7 | 2.655 xIn | 1.200 | 0.87s | branch 6-7 current 2.65x rated over the 1.2 ...
  | 51 | Time overcurrent | branch 7-8 | 2.084 xIn | 1.200 | 1.26s | branch 7-8 current 2.08x rated over the 1.2 ...
  | 51 | Time overcurrent | branch 8-2 | 1.621 xIn | 1.200 | 2.32s | branch 8-2 current 1.62x rated over the 1.2 ...
  | 49 | Thermal overload | branch 6-7 | 1.084 xRateA | 1.000 | 1711.28s | branch 6-7 loaded to 108% of RateA (1 ...
  | 49 | Thermal overload | branch 8-2 | 1.016 xRateA | 1.000 | 3126.35s | branch 8-2 loaded to 102% of RateA (2 ...
  | 27 | Undervoltage | bus 7 | 0.000 pu | 0.800 | - | Vm 0.000 pu at bus 7 is below the 0.80 pu undervoltage pi ...
  | 27 | Undervoltage | bus 8 | 0.380 pu | 0.800 | - | Vm 0.380 pu at bus 8 is below the 0.80 pu undervoltage pi ...
  | 27 | Undervoltage | bus 6 | 0.408 pu | 0.800 | - | Vm 0.408 pu at bus 6 is below the 0.80 pu undervoltage pi ...
  | 27 | Undervoltage | bus 3 | 0.573 pu | 0.800 | - | Vm 0.573 pu at bus 3 is below the 0.80 pu undervoltage pi ...
  | 27 | Undervoltage | bus 9 | 0.575 pu | 0.800 | - | Vm 0.575 pu at bus 9 is below the 0.80 pu undervoltage pi ...
  | 27 | Undervoltage | bus 5 | 0.593 pu | 0.800 | - | Vm 0.593 pu at bus 5 is below the 0.80 pu undervoltage pi ...
  | 27 | Undervoltage | bus 2 | 0.627 pu | 0.800 | - | Vm 0.627 pu at bus 2 is below the 0.80 pu undervoltage pi ...
  | 27 | Undervoltage | bus 4 | 0.706 pu | 0.800 | - | Vm 0.706 pu at bus 4 is below the 0.80 pu undervoltage pi ...

PROTECTION SIMULATION: a three-phase fault at bus 7 would drive 17 relay operation(s) - primary clearance by 87 ...
```

*Generic settings.* The relay settings behind this table are generic, not those of any real scheme.

**How to read it.**

- `fault current: 9.26 pu (1.55 kA)` is the initial fault current. `Thevenin Z` is the impedance behind the fault, and
  the line under it says the generator subtransient reactance is synthesised at 0.20 pu, because the case carries no
  fault data. The study is positive-sequence, so it is three-phase only.
- The table lists the 17 elements that operate, fastest first. The `pickup` column is the setting and `quantity` the
  value seen: the `50` instantaneous element sees 2.655 times the rated current against a 2.500 setting, the `87`
  differential sees 9.256 pu against 0.100.
- `time` is the operating time: `inst` for the instantaneous elements, `0.30s` for the distance zone 2 (`21-Z2`), and
  `0.87s`, `1.26s` and `2.32s` for the IEC standard-inverse overcurrent (`51`) on the three branches that feed the
  fault. The back-up is graded: the branch carrying the most current trips first.
- The `49` thermal elements trip after 1711 s and 3126 s, a reminder that a fault left on would overheat the lines
  long after it should have been cleared. The `27` undervoltage elements show `-` for a time: they flag the voltage
  depression and carry no delay.
- The closing line names the primary clearance: `87 (Differential) on bus 7, instantaneously`.

**Compare.** The same fault at bus 5 and at bus 1 (`gridsim fault case9 --bus 5`, `gridsim fault case9 --bus 1`):

| | Fault at bus 7 | Fault at bus 5 | Fault at bus 1 |
|---|---|---|---|
| Fault current | 9.26 pu, 1.55 kA | 8.26 pu, 1.38 kA | 16.75 pu, 2.80 kA |
| Elements operating | 17 | 16 | 12 |
| `50` instantaneous | yes, branch 6-7 | no | no |
| `87` differential | inst | inst | inst |
| `21-Z2` distance, 0.30 s | branches 6-7, 7-8 | branches 4-5, 5-6 | branch 1-4 |
| `51` time overcurrent | 0.87 s, 1.26 s, 2.32 s | 1.29 s, 1.33 s, 1.99 s | 3.70 s, 20.77 s |
| `49` thermal | 1711 s, 3126 s | 982 s, 1292 s | none |
| `27` undervoltage | 8 buses | 8 buses | 8 buses |

At bus 1 the generator is behind the fault: only branch 1-4 and the far branch 5-6 see enough current to pick up, and
the back-up `51` takes 20.77 s on the remote branch where bus 7's back-up takes 2.32 s. At bus 5 three branches pick
up and every `51` operates inside two seconds. The same network, three different
protection pictures: the right answer depends on where the fault is.

**Why it matters.** It shows the whole protection picture for one fault, with the reason each element operates. The
settings are generic, so read it as a screen of the case, not of your scheme. The screen tells you which functions
see a fault, and how their times compare, before you take a single setting from your own scheme into the tool.

**Next.** [Ch. 12](<0012 Faults, short circuit and protection grading.md>), which also places your own 50/51, 67, 21
and 87L devices.

### Step 3: the IEC 60909 short-circuit duty

```
gridsim iec60909 case9 --bus 7
```

**What you see.** The maximum three-phase short-circuit current to IEC 60909 at bus 7:

```
$ gridsim iec60909 case9 --bus 7
IEC 60909 - IEEE 9-bus (WSCC), bus 7, three-phase, Maximum (60 Hz, tb 0.1 s, Tk 1 s)
  Ik''  = 1.647443765211713 kA  (9.844424248659447 pu)
  ip    = 4.659674632018803 kA  (kappa 2, R/X 0.05915009488255799, meshed network: 1.15 x kappa(R/X), Method B)
  Ib    = 1.630308759669193 kA    Ik = 1.647443765211713 kA  (near a generator, fed from several sources: IEC 60909-0 Ik = Ik''M, the initial current without motors; no motors are modelled)
  Ith   = 1.686527169992305 kA  (m 0.048010143260821356)    idc(tb) = 0.2505472887517318 kA
  Zth   = 0.006597803772079406 + j0.1115434182342275 pu
[exit 0]
```

**How to read it.**

- The first line states the study: IEC 60909, bus 7, three-phase, maximum case, 60 Hz, a breaking time `tb` of 0.1 s
  and a thermal time `Tk` of 1 s.
- `Ik''` is the initial symmetrical short-circuit current: 1.6474 kA, which is 9.844 pu.
- `ip` is the peak current, the largest instantaneous value including the DC offset: 4.6597 kA. It follows from `Ik''`
  through the peak factor `kappa`. Here `kappa` is 2, the cap, because the network is meshed and the standard's
  Method B gives 1.15 x kappa(R/X), which is above 2 at the fault-loop R/X of 0.0592.
- `Ib` is the symmetrical breaking current at 0.1 s, 1.6303 kA, below `Ik''` because the generator contributions decay
  in that time. `Ik` is the steady-state current, 1.6474 kA.
- `Ith` is the thermal equivalent current for the 1 s duration, 1.6865 kA, and `idc(tb)` is the DC component at the
  breaking time, 0.2505 kA.
- `Zth` is the Thevenin impedance in per unit: 0.0066 + j0.1115.

**Compare.** The same standard at three buses, and the step 2 `fault` current for the same buses:

| | bus 7 | bus 5 | bus 1 |
|---|---|---|---|
| `Ik''` | 1.6474 kA | 1.4684 kA | 2.9344 kA |
| `ip` | 4.6597 kA | 4.1438 kA | 8.2997 kA |
| `kappa` | 2 | 1.9954 | 2 |
| fault-loop `R/X` | 0.0592 | 0.1050 | 0.0194 |
| `Ib` | 1.6303 kA | 1.4684 kA | 2.3509 kA |
| `Ith` | 1.6865 kA | 1.4882 kA | 3.1412 kA |
| `idc(tb)` | 0.2505 kA | 0.0396 kA | 1.9945 kA |
| `fault` verb, step 2 | 1.55 kA | 1.38 kA | 2.80 kA |

Three things to read from the contrast. At bus 5, far from the generators, the breaking current equals `Ik''`: no
decay, because the fault is not near a generator, and `kappa` falls below its cap (1.9954) because the R/X is higher.
At bus 1, next to the slack generator, the breaking current falls from 2.9344 kA to 2.3509 kA and the DC component is
1.9945 kA, which is where a breaker's asymmetrical duty is set. And the `fault` verb gives a lower current than the standard at every bus.

**Why it matters.** This is the standard calculation for switchgear duty: the peak, breaking and thermal currents are
the three numbers a breaker or a busbar is rated against. It differs from step 2's 1.55 kA because the two answer
different questions: `fault` starts from the solved prefault state, while `iec60909` follows the standard's equivalent
voltage source method. You get both from one program, with the same case, and one table to read them from.

**Next.** [iec60909](<0019 CLI reference.md#iec60909>) in the CLI reference: all buses, the branch contributions,
the minimum case and breaker checks.

### Step 4: assess a fault through an impedance

```
gridsim protection-check case9 --fault-bus 7 --zf 0.5
```

**What you see.** The same assessment with 0.5 pu of fault reactance, the table cut to its first columns:

```
$ gridsim protection-check case9 --fault-bus 7 --zf 0.5
Protection assessment  -  case9  (9 buses)  three-phase fault at bus 7, Zf=j0.500 pu  [passive; prefault solve unchanged]
  fault current: 1.67 pu (0.28 kA)   Thevenin Z: 0.1098 pu
  (generator subtransient reactance synthesised at 0.20 pu; positive-sequence, so three-phase only)
  operating elements: 1
  | device | function | location | quantity | pickup | time | basis |
  |--------|----------|----------|----------|--------|------|-------|
  | 87 | Differential | bus 7 | 1.671 pu | 0.100 | inst | busbar differential 1.67E+000 pu at bus 7 exceeds the 0.10 pu bias pickup (internal fault) |
  not evaluated without a trajectory or the needed sequence data: 81U (Underfrequency); 81O (Overfrequency); 81R (RoCoF); 78 (Vector shift / LoM); 50N/51N/21N/46 (Ground / negative-sequence)

PROTECTION SIMULATION suggests 1 protection event(s) would occur. e.g. on bus 7, relay 87 (Differential) would likely operate: busbar differential 1.67E+000 pu at bus 7 exceeds the 0.10 pu bias pickup (internal fault).
[exit 0]
```

*Generic settings.* `protection-check` also uses generic relay settings, so its events are a screen of the case, not of your relays.

**How to read it.**

- `[passive; prefault solve unchanged]` says the check only looks at the solved state and a fault current: it changes
  nothing and runs no time-domain simulation.
- `fault current: 1.67 pu (0.28 kA)`: 1.016 / (0.1098 + 0.5). The high-impedance fault is under a fifth of the bolted one.
- `operating elements: 1`: only the `87` differential, which has a 0.10 pu pickup and sees 1.671 pu.
- The `not evaluated` line is the check being straight with you. The frequency elements (81U, 81O, 81R), vector shift
  (78) and the earth and negative-sequence elements (50N/51N/21N/46) need a trajectory or sequence data this run does not
  have, so they are listed as not judged instead of as healthy.

**Compare.** Three fault impedances at bus 7 (`--zf 0.1` and no `--zf` give the other two):

| Fault impedance | Fault current | Elements operating | What operates |
|---|---|---|---|
| none (bolted) | 9.26 pu, 1.55 kA | 17 | 50, 87, two 21-Z2, three 51, two 49, eight 27 |
| `--zf 0.1` | 4.87 pu, 0.81 kA | 8 | 87, one 51 (3.26 s), six 27 |
| `--zf 0.5` | 1.67 pu, 0.28 kA | 1 | 87 |

As the fault impedance rises the overcurrent and distance elements drop out one by one, then the undervoltage
elements, and only the differential is left. At 0.1 pu the `51` on branch 6-7 sees 1.486 times its rating against a
1.20 pickup and takes 3.26 s, where at the bolted fault it took 0.87 s. The instantaneous `50` and the `21-Z2` distance
elements are gone.

**Why it matters.** A high-impedance fault can leave the overcurrent elements below pickup. The check says plainly
which functions it has not evaluated rather than reporting them as healthy, so a settings review can tell the
difference between "this element sees it" and "this element has not been asked".

**Next.** [protection-check](<0019 CLI reference.md#protection-check>) in the CLI reference, including `--cascade`.

### Step 5: grade three overcurrent relays

```
gridsim grade --chain iec-si:400:0.1,iec-si:400:0.3,iec-si:400:0.6 --current 1647,4000
```

**What you see.** Three IEC standard-inverse relays on a radial feeder, downstream first, graded at the 1647 A of step 3
and at 4000 A:

```
$ gridsim grade --chain iec-si:400:0.1,iec-si:400:0.3,iec-si:400:0.6 --current 1647,4000
Overcurrent grading  -  3 relays (downstream first), CTI 0.4 s
  R1: IecStandardInverse, pickup 400, time dial 0.1
  R2: IecStandardInverse, pickup 400, time dial 0.3
  R3: IecStandardInverse, pickup 400, time dial 0.6

  fault current 1647
  | pair | primary s | backup s | margin s | verdict |
  |------|-----------|----------|----------|---------|
  | R1->R2 | 0.4876 | 1.4629 | 0.9753 | OK |
  | R2->R3 | 1.4629 | 2.9259 | 1.4629 | OK |

  fault current 4000
  | pair | primary s | backup s | margin s | verdict |
  |------|-----------|----------|----------|---------|
  | R1->R2 | 0.2971 | 0.8912 | 0.5941 | OK |
  | R2->R3 | 0.8912 | 1.7824 | 0.8912 | OK |

GRADED: every pair coordinated at every current; binding margin 0.5941 s (CTI 0.4 s).
[exit 0]
```

**How to read it.**

- The first lines are the chain: each relay is a curve family (`IecStandardInverse`), a pickup current in amperes (400)
  and a time dial (0.1, 0.3 and 0.6). The coordination time interval (CTI) is 0.4 s.
- For each fault current the table pairs each relay with its backup. `primary s` is how long the downstream relay takes,
  `backup s` how long the upstream one takes, and `margin s` the difference. At 1647 A, R1 takes 0.4876 s and R2 1.4629 s:
  a margin of 0.9753 s.
- The verdict is `OK` while the margin is at least the CTI. The binding margin, the smallest in the table, is 0.5941 s
  at 4000 A, against a CTI of 0.4 s.
- You can check a row by hand with the IEC standard-inverse curve, t = TMS x 0.14 / ((I / Is)^0.02 - 1). For R1 at 1647
  A: (1647 / 400)^0.02 = 1.02871, and 0.1 x 0.14 / 0.02871 = 0.4876 s.

**Compare.** Move the middle relay's time dial from 0.3 to 0.15 (`gridsim grade --chain
iec-si:400:0.1,iec-si:400:0.15,iec-si:400:0.6 --current 1647,4000`):

```
  R1: IecStandardInverse, pickup 400, time dial 0.1
  R2: IecStandardInverse, pickup 400, time dial 0.15
  R3: IecStandardInverse, pickup 400, time dial 0.6

  fault current 1647
  | pair | primary s | backup s | margin s | verdict |
  |------|-----------|----------|----------|---------|
  | R1->R2 | 0.4876 | 0.7315 | 0.2438 | NOT COORDINATED (margin below CTI) |
  | R2->R3 | 0.7315 | 2.9259 | 2.1944 | OK |

  fault current 4000
  | pair | primary s | backup s | margin s | verdict |
  |------|-----------|----------|----------|---------|
  | R1->R2 | 0.2971 | 0.4456 | 0.1485 | NOT COORDINATED (margin below CTI) |
  | R2->R3 | 0.4456 | 1.7824 | 1.3368 | OK |

NOT GRADED: at least one pair is not coordinated (see above).
[exit 3]
```

| Chain (time dials) | Binding margin | Verdict | Exit code |
|---|---|---|---|
| 0.1, 0.3, 0.6 | 0.5941 s at 4000 A | GRADED | 0 |
| 0.1, 0.15, 0.6 | 0.1485 s at 4000 A | NOT GRADED: R1->R2 below the 0.4 s CTI at both currents | 3 |

The margin between R1 and R2 falls from 0.9753 s to 0.2438 s at 1647 A and from 0.5941 s to 0.1485 s at 4000 A, both
below the 0.4 s interval. The tool does not just say that the chain fails: it names the pair and the current.

**Why it matters.** Three IEC standard-inverse relays graded at the fault currents you computed in step 3 give a
coordination study in one command. The binding margin is the one to watch against your coordination time interval. A
changed time dial and a re-run take seconds, and the exit code means a script can check every setting change.

**Next.** [grade](<0019 CLI reference.md#grade>) in the CLI reference for the other curve families.

### Step 6: the critical clearing time

```
gridsim stability case9 --fault-bus 2
```

**What you see.** The classical stability study of a three-phase fault at bus 2, with the trailing footnotes cut:

```
$ gridsim stability case9 --fault-bus 2
GridSim  -  TRANSIENT STABILITY (classical multi-machine)  *  WSCC-9
==================================================================
3 machines (0 converter / power-flow-only / zero-inertia units held)  *  fault bus 2  *  X'd = Anderson-Fouad

  Bus   H sys (s)   |E'| pu  delta0 (deg)
    1      58.509     1.047           0.9
    2      12.288     1.034          14.8
    3       3.853     1.017          11.3

Critical clearing time for a 3-phase fault at bus 2:  312 ms
(the longest the fault can persist before the fleet loses synchronism on self-clear)
  (bracket: clearing at 312 ms holds synchronism, at 314 ms it is lost)
  NON-MONOTONE: clearing at 320 ms holds synchronism again (a stable pocket above the first loss); the reported CCT is the first loss from below, so do not read a longer clearing time as saf ...
```

**How to read it.**

- The machine table gives each generator's inertia constant `H`, the internal voltage `|E'|` and the starting rotor
  angle `delta0`. Bus 1 is the heavy machine at 58.509 s, bus 3 the light one at 3.853 s.
- `Critical clearing time ... 312 ms` is the longest the fault can stay on before the machines lose synchronism.
- The bracket gives the evidence: clearing at 312 ms holds synchronism, at 314 ms it is lost. The resolution is the 2 ms
  integration step.
- `NON-MONOTONE` says that clearing at 320 ms holds again, a stable pocket above the first loss. The reported CCT is the
  first loss from below, and it is never a longer, luckier time.

**Compare.** The CCT at other buses (`gridsim stability case9 --fault-bus 3` and `--fault-bus 7`), beside the relay
clearing times of step 2:

| Fault at | CCT | Note |
|---|---|---|
| bus 3 | 302 ms | bracket 302 ms holds, 304 ms lost |
| bus 2 | 312 ms | holds again at 320 ms |
| bus 1 | 498 ms | holds again at 502 ms |
| bus 7 | 550 ms | holds again at 558 ms |

For the fault at bus 7, step 2 lists the clearing times of the elements that see it: the `87` differential is instant,
the `21-Z2` distance element takes 0.30 s, and the first `51` back-up takes 0.87 s. The first two clear inside the
550 ms CCT; the 0.87 s back-up does not. That is the answer to "is this protection fast enough?" for this case, and it
needs no more than two commands.

**Why it matters.** Compare the CCT with your protection's total clearing time. The note is a warning: above the CCT,
a clearing time that happens to hold is not a safe design point. The stability limit sets the slowest clearing your
scheme may have, and this step puts the number next to the relay times that must meet it.

**Next.** [Ch. 15](<0015 RMS, modal and impedance stability.md>) for the RMS (GENROU) model, exciters and machine data
files.

### Step 7: hand the model to another tool

```
gridsim convert case9 case9.raw
gridsim pf case9.raw --top 3
```

**What you see.** The conversion, then the power flow of the file it wrote:

```
$ gridsim convert case9 case9.raw
converted case9 -> case9.raw: 9 buses, 3 generators (0 out of service), 9 branches
  note: 3 generator(s) carry dynamics or fault data (inertia, type, X''d, a dynamics class); RAW holds the power-flow record only.
  note: 3 generator(s) carry a cost curve (gencost), which RAW cannot hold; not written.
  round trip: the written case solves bit-identically (converged; 9 bus voltages and angles, 9 line flows and the losses compared bit for bit, study options with the OLTC loop)
  round trip: compared in the file's branch order (lines, then transformers); the input in its own order solves to the same bits too
[exit 0]
```

```
$ gridsim pf case9.raw --top 3
Power flow - case9 (9 buses)
  converged in 4 iteration(s), mismatch 1.64E-014 pu   losses 4.641 MW / -92.160 MVAr
  voltage range 0.9956 - 1.0400 pu
  lowest voltages:
      bus 9      0.9956 pu     -3.989 deg
      bus 5      1.0127 pu     -3.687 deg
      bus 7      1.0159 pu      0.728 deg
[exit 0]
```

**How to read it.**

- `converted case9 -> case9.raw: 9 buses, 3 generators (0 out of service), 9 branches` is the content written.
- Each `note:` line says what the target format cannot hold. PSS/E RAW has no place for the generators' dynamics or fault
  data, and no place for cost curves, so GridSim lists both and writes neither.
- `round trip: the written case solves bit-identically` is the proof: GridSim read the file it wrote, solved it and
  compared 9 voltages and angles, 9 line flows and the losses bit for bit against the original.
- The second command solves the RAW file directly: 4 iterations, a mismatch of 1.64E-014 pu and 4.641 MW of losses, the
  figures of step 1 of the Student section.

**Compare.** The same case written as a MATPOWER file (`gridsim convert case9 case9.m`):

```
$ gridsim convert case9 case9.m
converted case9 -> case9.m: 9 buses, 3 generators (0 out of service), 9 branches
  note: 3 generator(s) carry a name, type, inertia H or dynamics / fault data that MATPOWER's gen columns cannot hold; not written.
  round trip: the written case solves bit-identically (converged; 9 bus voltages and angles, 9 line flows and the losses compared bit for bit, study options with the OLTC loop)
[exit 0]
```

| | PSS/E RAW | MATPOWER `.m` |
|---|---|---|
| Written | 9 buses, 3 generators, 9 branches | 9 buses, 3 generators, 9 branches |
| Not written | dynamics and fault data; generator cost curves | name, type, inertia H and dynamics or fault data |
| Round trip | bit-identical | bit-identical |
| Power flow of the written file | 4 iterations, 1.64E-014 pu, 4.641 MW | solved bit-identically at write time |

`convert` never writes over an existing case, so give a new name to run it again.

**Why it matters.** Every conversion is proved by reading the written file back and solving both to the same bits, and
what the target format loses is listed, not dropped silently. You can hand a model to a colleague on another tool and
tell them exactly what did and did not travel with it.

**Next.** [convert](<0019 CLI reference.md#convert>) in the CLI reference (MATPOWER, RAW 33 to 36, RAWX, UCTE-DEF,
CGMES, JSON) and [ch. 31, Exports and formats](<0031 Exports and formats.md>).

## Planning

You study whether a network is secure today and what it can take tomorrow. This hour runs N-1 and loss-of-infeed
screens on the GB model, the cheapest secure dispatch, distribution factors, a hosting capacity study and a report you
can file.

### Step 1: N-1 on the GB model

```
gridsim nminus1 uk
```

**What you see.** Every single branch outage on the reduced GB model, with the middle rows of each group cut:

```
$ gridsim nminus1 uk
GridSim  -  N-1 branch screening: GB reduced (10-zone)
==========================================================================
Base case: secure (no violation before any outage).
Outage                          Status        MaxLoad  WorstBnd  Vmin   Vmax
--------------------------------------------------------------------------
L1-2 N-S Scotland               ISLANDED      islanded
L2-3 B6 boundary                ISLANDED      islanded
...
T10 GSP SW & S Wales (tx)       ISLANDED      islanded
L3-4 N England-Yorks            secure           85%      68%  0.998  1.040
L3-5 N England-N Wales          secure           85%      68%  0.998  1.040
...
L5-10 N Wales-SW                secure           85%      68%  0.998  1.040
--------------------------------------------------------------------------
24 outages screened  12 secure  0 with violations  12 islanded
Verdict: NOT SECURE, 12 insecure outage(s) (exit 3).
[exit 3]
```

**How to read it.**

- `Base case: secure (no violation before any outage)` comes first, and it matters: a base case that already breaks a
  limit would be reported once at the top and not blamed on each outage.
- Each row is one outage. `Status` is `secure`, `VIOLATION` (with a count) or `ISLANDED`. `MaxLoad` is the highest
  branch loading afterwards, `WorstBnd` the highest boundary loading, and `Vmin` and `Vmax` the voltage range.
- 12 rows are `ISLANDED`: the two lines that carry Scotland (`L1-2`, `L2-3`) and the ten single grid supply point
  transformers (`T1` to `T10`). The reduced model feeds each zone's 132 kV bus through one transformer, so losing it
  disconnects the zone.
- 12 rows are `secure`, and they read alike: 85% maximum branch loading, 68% boundary loading, voltages 0.998 to 1.040.
  The meshed 400 kV lines are well backed up, and the most loaded element (`T6 GSP Midlands`) and the worst boundary
  barely move for any of them. The percentages are rounded; the result file in step 6 holds the digits (the worst
  boundary is 67.7857% after `L3-4` and 67.7905% after `L3-5`).
- The last line is the verdict, `NOT SECURE, 12 insecure outage(s) (exit 3)`, and the process exits with 3.

**Compare.** The same screen on the IEEE 30-bus case (`gridsim nminus1 case30`), which starts from an overloaded branch:

```
$ gridsim nminus1 case30
GridSim  -  N-1 branch screening: IEEE 30-bus
==========================================================================
Base case: 1 pre-existing violation(s), reported once here and not counted against any outage: branch 6-8 109%
Outage                          Status        MaxLoad  WorstBnd  Vmin   Vmax
--------------------------------------------------------------------------
12-13                           ISLANDED      islanded
25-26                           ISLANDED      islanded
6-8                             VIOLATIONx3     142%       0%  0.864  1.000
...
--------------------------------------------------------------------------
41 outages screened  23 secure  16 with violations  2 islanded
(23 of the secure outages are 'base only': they add no violation, but the base case's own violations remain in their state)
  8-28: makes base-case violation(s) worse: branch 6-8 135%
Verdict: NOT SECURE, 1 base-case violation(s) and 18 insecure outage(s) (exit 3).
[exit 3]
```

| | uk (this step) | case30 |
|---|---|---|
| Base case | secure | 1 pre-existing violation: branch 6-8 at 109% |
| Outages screened | 24 | 41 |
| `secure` | 12 | 23, all `base only` |
| With violations | 0 | 16 |
| `ISLANDED` | 12 | 2 (`12-13`, `25-26`) |
| Worst result | islanding | `6-8` out: three violations, 142% loading, 0.864 pu |
| Exit code | 3 | 3 |

The two networks fail differently. The GB model is strong in the mesh and fragile in the radial links: nothing
overloads, but twelve outages cut a zone off. case30 islands on only two outages but runs warm: the base case is over
its rating, 16 outages push a branch or a voltage out of limits, and `8-28` makes the existing violation worse
(135%). The report separates what was already wrong from what the outage causes.

**Why it matters.** The verdict is the exit code, so a script or a pipeline can gate on it. A planner reads the verdict
for the decision, `NOT SECURE`, and the table for the reason: here, which outages isolate demand, which overload, and
which only inherit a problem the base case already had.

**Next.** [Ch. 11, Contingency analysis](<0011 Contingency analysis.md>) for N-2, N-1-1, sweeps and stress runs.

### Step 2: screen every loss of infeed

```
gridsim screen uk --top 6
```

**What you see.** The six largest losses of infeed, ranked by RoCoF:

```
$ gridsim screen uk --top 6
GridSim  -  N-1 RoCoF screening: GB reduced (10-zone)
==========================================================================
System inertia 171.7 GVAs  demand 39.50 GW  limits: RoCoF 0.125 Hz/s, statutory 49.5 Hz
--------------------------------------------------------------------------
Lost infeed                       MW   Inertia(rem)   RoCoF   Nadir   Verdict
--------------------------------------------------------------------------
Midlands CCGT (marginal)         5625    126.7 GVAs  -1.110   46.49  LFDD RISK
East Anglia Offshore Wind        4000    171.7 GVAs  -0.582   47.76  LFDD RISK
Hinkley Point Nuclear            2880    158.9 GVAs  -0.453   48.34  LFDD RISK
Yorkshire CCGT                   2400    151.7 GVAs  -0.396   48.59  LFDD RISK
Heysham Nuclear                  2160    162.1 GVAs  -0.333   48.76  LFDD RISK
South Scotland Onshore Wind      2000    171.7 GVAs  -0.291   48.88  <49.5 Hz
--------------------------------------------------------------------------
28 credible single losses screened  19 breach a limit  worst RoCoF -1.110 Hz/s (Midlands CCGT (marginal))
binding case needs >= 1125.0 GVAs spinning for 0.125 Hz/s (has 126.7, headroom -998.3 GVAs)
Verdict: NOT SECURE, 19 of 28 single loss(es) breach a limit (exit 3).
[exit 3]
```

**How to read it.**

- The header sets the study: the system inertia of 171.7 GVAs at a demand of 39.50 GW, against a RoCoF limit of
  0.125 Hz/s and a statutory frequency floor of 49.5 Hz.
- Each row is one credible single loss: the power lost, the inertia left, the peak RoCoF, the nadir and a verdict.
  `LFDD RISK` marks the five worst losses (risk of low-frequency demand disconnection); `<49.5 Hz` marks a breach of
  the floor without that.
- Inertia does not move for the wind loss. East Anglia Offshore Wind loses 4000 MW and leaves 171.7 GVAs, because a
  converter-connected unit contributes no rotating inertia. Its RoCoF of -0.582 Hz/s is still the second worst.
- `binding case needs >= 1125.0 GVAs spinning for 0.125 Hz/s (has 126.7, headroom -998.3 GVAs)` turns the worst row into
  a requirement: the inertia that would hold the worst loss to the limit is 50 x 5.625 / (2 x 0.125) = 1125 GVAs, and
  the system has 126.7.
- The verdict `NOT SECURE, 19 of 28 single loss(es) breach a limit (exit 3)` counts the whole list, not the six shown.

**Compare.** The full list with `--top 28` shows where the screen turns from breach to `ok`:

```
Lost infeed                       MW   Inertia(rem)   RoCoF   Nadir   Verdict
--------------------------------------------------------------------------
Midlands CCGT (marginal)         5625    126.7 GVAs  -1.110   46.49  LFDD RISK
...
Hinkley Point Nuclear            2880    158.9 GVAs  -0.453   48.34  LFDD RISK
...
Torness Nuclear                  1125    166.7 GVAs  -0.169   49.36  <49.5 Hz
...
Viking Link                       910    171.7 GVAs  -0.132   49.49  <49.5 Hz
North Sea Link                    770    171.7 GVAs  -0.112   49.57  ok
...
EWIC                              150    171.7 GVAs  -0.022   49.92  ok
--------------------------------------------------------------------------
28 credible single losses screened  19 breach a limit  worst RoCoF -1.110 Hz/s (Midlands CCGT (marginal))
binding case needs >= 1125.0 GVAs spinning for 0.125 Hz/s (has 126.7, headroom -998.3 GVAs)
Verdict: NOT SECURE, 19 of 28 single loss(es) breach a limit (exit 3).
```

| Loss | MW | RoCoF | Nadir | Verdict |
|---|---|---|---|---|
| Midlands CCGT (marginal) | 5625 | -1.110 Hz/s | 46.49 Hz | LFDD RISK |
| Hinkley Point Nuclear | 2880 | -0.453 Hz/s | 48.34 Hz | LFDD RISK |
| Torness Nuclear | 1125 | -0.169 Hz/s | 49.36 Hz | <49.5 Hz |
| Viking Link | 910 | -0.132 Hz/s | 49.49 Hz | <49.5 Hz |
| North Sea Link | 770 | -0.112 Hz/s | 49.57 Hz | ok |
| EWIC | 150 | -0.022 Hz/s | 49.92 Hz | ok |

Nineteen of the 28 losses breach a limit, and the line falls between Viking Link (910 MW, nadir 49.49 Hz) and North Sea
Link (770 MW, nadir 49.57 Hz). The same Hinkley Point loss was step 4 of the Student section, where the
frequency protection of the standard generator settings held; the screen applies the planning limits instead, a RoCoF of
0.125 Hz/s and a floor of 49.5 Hz, and calls it `LFDD RISK`. The two answers are both right: they answer different
questions.

**Why it matters.** It ranks the credible single losses against the RoCoF and frequency limits in one pass, so you see
which infeeds set the response and inertia requirement. A security decision starts with the largest infeed, and here
a single table says which one it is and by how much the system falls short.

**Next.** [screen](<0019 CLI reference.md#screen>) in the CLI reference and [ch. 14](<0014 Frequency studies.md>).

### Step 3: the cheapest secure dispatch

```
gridsim dcopf uk --top 3
```

**What you see.** The DC optimal power flow on the GB model:

```
$ gridsim dcopf uk --top 3
DC-OPF - GB reduced (10-zone) (20 buses)  [cheapest secure dispatch]
  demand 39,500 MW  generation 39,500 MW  total cost 705,500 GBP/h  (network-constrained redispatch applied)
  dispatch (by output):
      gen bus 7       8,000.0 MW  @     1 GBP/MWh
      gen bus 2       4,000.0 MW  @     1 GBP/MWh
      gen bus 9       4,000.0 MW  @     1 GBP/MWh
  binding line limits:
      branch 1    L2-3 B6 boundary  4,400.0 MW / 4,400 MVA
[exit 0]
```

**How to read it.**

- `demand 39,500 MW  generation 39,500 MW  total cost 705,500 GBP/h` is the cheapest way to meet demand: GridSim
  balances the system and prices it. `network-constrained redispatch applied` says the dispatch has been adjusted so no
  line limit is broken.
- `dispatch (by output)` lists the largest units (`--top 3` shows three): 8,000 MW at bus 7, 4,000 MW at bus 2 and 4,000
  MW at bus 9, each at 1 GBP/MWh.
- `binding line limits` is the point of the study. The B6 Scotland-England boundary, branch `L2-3`, is at its 4,400 MW
  limit. That one limit is what the network, not the merit order, decides.

**Compare.** Ask for the prices as well (`gridsim dcopf uk --prices --top 20` lists every bus):

```
  binding line limits:
      branch 1    L2-3 B6 boundary  4,400.0 MW / 4,400 MVA
  nodal prices (LMP, GBP/MWh, lossless DC): 20 bus(es), highest 60.0000 at bus 3, lowest 5.0000 at bus 102
      bus 3      LMP    60.0000  (energy 60.0000, congestion 0.0000)
...
      bus 1      LMP     5.0000  (energy 60.0000, congestion -55.0000)
...
  line shadow prices (GBP/MWh per MW of extra rating):
      branch 1    L2-3 B6 boundary  4,400.0 MW / 4,400 MVA  shadow price 55.0000
```

| Region | Buses | Nodal price | Of which energy | Of which congestion |
|---|---|---|---|---|
| England and Wales | 16 buses (3 to 10 and 103 to 110) | 60.0000 GBP/MWh | 60.0000 | 0.0000 |
| Scotland | 4 buses (1, 2, 101 and 102) | 5.0000 GBP/MWh | 60.0000 | -55.0000 |

The B6 limit splits GB into two price zones. Scotland, whose cheap generation cannot all cross the boundary, prices at 5
GBP/MWh; everything south of the boundary prices at 60. The difference, 55 GBP/MWh, is the shadow price of the line: the
value of one more megawatt of B6 rating. The Scottish zone exports exactly its limit: 7,200 MW dispatched at buses 1 and
2 against 2,800 MW of demand at buses 101 and 102 is 4,400 MW.

**Why it matters.** The binding constraint is the B6 Scotland-England boundary: the network, not the merit order, sets
the dispatch there. A reinforcement case for that boundary has its value written next to it: 55 GBP/MWh for every
megawatt of extra rating, on this model.

**Next.** [Ch. 6](<0006 OPF, CPF, taps, distribution factors and losses.md>) for prices (`--prices`), case costs and the
AC OPF.

### Step 4: distribution factors

```
gridsim ptdf uk --bus 8 --top 5
```

**What you see.** Where one megawatt injected at bus 8 (London and South East) flows:

```
$ gridsim ptdf uk --bus 8 --top 5
PTDF - GB reduced (10-zone) (20 buses): +1 MW injected at bus 8 (withdrawn at slack 6) flows on:
    branch 8    6->8           PTDF -0.4539  (-45.4%)
    branch 9    7->8           PTDF -0.2867  (-28.7%)
    branch 11   8->9           PTDF  0.2594  ( 25.9%)
    branch 10   6->9           PTDF -0.2038  (-20.4%)
    branch 7    6->7           PTDF -0.1985  (-19.9%)
[exit 0]
```

**How to read it.**

- The sentence under the header sets the transfer: +1 MW injected at bus 8 and withdrawn at the slack, bus 6
  (Midlands).
- Each row is a branch and its power transfer distribution factor (PTDF). Branch 8, from bus 6 to bus 8, carries -45.4%
  of the injection: the injection at 8 flows towards the Midlands along that branch.
- A negative factor means the flow runs against the branch's direction. The five branches carry -45.4%, -28.7%, +25.9%,
  -20.4% and -19.9%: the megawatt does not all take the shortest path, it splits across the mesh.

**Compare.** The same injection at bus 1 (North Scotland; `gridsim ptdf uk --bus 1 --top 5`):

```
$ gridsim ptdf uk --bus 1 --top 5
PTDF - GB reduced (10-zone) (20 buses): +1 MW injected at bus 1 (withdrawn at slack 6) flows on:
    branch 0    1->2           PTDF  1.0000  (100.0%)
    branch 1    2->3           PTDF  1.0000  (100.0%)
    branch 2    3->4           PTDF  0.5599  ( 56.0%)
    branch 3    3->5           PTDF  0.4401  ( 44.0%)
    branch 4    4->6           PTDF  0.3862  ( 38.6%)
[exit 0]
```

| Injection at | Largest factor | Where it goes |
|---|---|---|
| bus 8, London | 45.4% on branch 6->8 | spread over the mesh: five branches carry 19.9% to 45.4% |
| bus 1, North Scotland | 100.0% on branches 1->2 and 2->3 | the whole megawatt crosses B6, then splits 56.0% / 44.0% at bus 3 |

Bus 8 sits in the middle of the mesh, so power is shared. Bus 1 is at the end of a radial chain: every megawatt must
cross branch 1->2 and branch 2->3, which is the B6 boundary from step 3, before the mesh shares it. That is why a
new generator in the north of Scotland is a B6 question, and why the Scottish zone prices at 5 GBP/MWh in step 3.

**Why it matters.** Power transfer distribution factors show where new generation or demand at a node goes, before
you run a full study. A connection request can be screened against the boundaries it loads in the time it takes to type
one line.

**Next.** [ptdf](<0019 CLI reference.md#ptdf>) and [lodf](<0019 CLI reference.md#lodf>) in the CLI reference.

### Step 5: hosting capacity on a distribution feeder

```
gridsim hosting case33bw.m --buses 6,18,33 --max-mw 10 --tolerance-mw 0.01
```

**What you see.** How much PV three buses of the 33-bus Baran-Wu feeder can take, with the reader notes cut to the ones
that matter:

```
$ gridsim hosting case33bw.m --buses 6,18,33 --max-mw 10 --tolerance-mw 0.01
note: case33bw.m: nominal frequency not given (MATPOWER files carry none); assumed 50 Hz - pass the real value if this is, for example, a 60 Hz system (gridsim: --frequency-hz 60).
...
note: case33bw.m: raw engineering units detected (branch impedance in ohms, demand in kW / kVAr, as in the published distribution feeders); converted to per-unit and MW: R and X divided by Zbase = baseKV^2 / baseMVA ...
...
Hosting capacity (PV, snapshot method) - case33bw (33 buses), engine Backward-forward sweep
  3 candidate bus(es), search 0..10 MW to 0.01 MW, 33 size evaluations in 0.07 s (1 thread(s))
  snapshots (demand x, resource x): (0.3, 1), (1, 1)
  limits: 0.94-1.06 pu, loading 100 %, no reverse-power check
  the base case already breaks 16 limit(s) (counted only where the resource makes them worse): bus 9 at 0.9351 pu for 1 s; bus 10 at 0.9292 pu for 1 s; bus 11 at 0.9284 pu for 1 s ...
  bus        hosting MW  fails at MW  limiting constraint
  18             1.3184       1.3281  overvoltage: bus 18 at 1.0603 pu for 1 s
  33              2.168       2.1777  overvoltage: bus 33 at 1.0600 pu for 1 s
  6              5.8887       5.8984  overvoltage: bus 6 at 1.0601 pu for 1 s
[exit 0]
```

**How to read it.**

- The `note:` lines come from reading the MATPOWER file: it gives no nominal frequency, so 50 Hz is assumed, and its
  impedances are in ohms and its demand in kW, so GridSim converts them to per unit and megawatts and says so.
- `snapshots (demand x, resource x): (0.3, 1), (1, 1)` are the two operating points tested for PV: minimum demand with
  full sun and full demand with full sun. `limits: 0.94-1.06 pu, loading 100 %` are the criteria.
- `the base case already breaks 16 limit(s) (counted only where the resource makes them worse)` is the study being
  straight with you: the feeder has low-voltage buses (bus 9 at 0.9351 pu, bus 10 at 0.9292 pu) before any PV is
  added, and those are not blamed on the new connection.
- The table is the answer: the largest PV each bus hosts, the size at which it first fails, and the constraint that
  stops it. Bus 18 hosts the least, 1.3184 MW, and fails at 1.3281 MW on overvoltage at bus 18 itself.

**Compare.** The same three buses with the inverters running a volt-var function (`--pv-function volt-var`), and with
added demand instead of PV (`--resource load`):

| Bus | PV at unity power factor | PV with volt-var | Increase | Added load |
|---|---|---|---|---|
| 18 | 1.3184 MW | 2.0117 MW | 52.6% | 0 MW |
| 33 | 2.168 MW | 3.2813 MW | 51.4% | 0 MW |
| 6 | 5.8887 MW | 7.998 MW | 35.8% | 0 MW |

```
Hosting capacity (added load, snapshot method) - case33bw (33 buses), engine Backward-forward sweep
  3 candidate bus(es), search 0..10 MW to 0.01 MW, 33 size evaluations in 0.07 s (1 thread(s))
  snapshots (demand x, resource x): (1, 1)
  limits: 0.94-1.06 pu, loading 100 %, no reverse-power check
  the base case already breaks 16 limit(s) (counted only where the resource makes them worse): bus 9 at 0.9351 pu for 1 s; bus 10 at 0.9292 pu for 1 s; bus 11 at 0.9284 pu for 1 s ...
  bus        hosting MW  fails at MW  limiting constraint
  6                   0       0.0098  undervoltage: bus 9 at 0.9349 pu for 1 s
  18                  0       0.0098  undervoltage: bus 9 at 0.9348 pu for 1 s
  33                  0       0.0098  undervoltage: bus 9 at 0.9349 pu for 1 s
[exit 0]
```

The limiting constraint is overvoltage at the bus itself in every PV case, and an inverter that absorbs reactive power
as the voltage rises lifts the limit by 36% to 53%. The added-load run reads differently: hosting is 0 MW at all
three buses, `fails at 0.0098 MW` with `undervoltage: bus 9 at 0.9349 pu`. The feeder already breaks its voltage floor
at bus 9, so any extra demand makes a violation worse, and the study stops at the first step.

**Why it matters.** The far end of a feeder hosts the least. Existing problems are listed, not blamed on the new
connection. A volt-var setting is worth 0.7 to 2.1 MW per bus on this feeder, which is the argument a connection
offer can use.

**Next.** [Ch. 34, Time series and hosting capacity](<0034 Time series and hosting capacity.md>) for time series
studies and inverter functions.

### Step 6: a report you can file

```
gridsim nminus1 uk --json uk-n1.json
gridsim report --template-for uk-n1.json --out uk-n1-template.json
gridsim report uk-n1-template.json uk-n1.json --out uk-n1.html
```

**What you see.** The N-1 run of step 1 (exit 3, with the result document written), then the two report commands:

```
$ gridsim nminus1 uk --json uk-n1.json
...
Verdict: NOT SECURE, 12 insecure outage(s) (exit 3).
[nminus1] wrote ...\uk-n1.json
[exit 3]
```

```
$ gridsim report --template-for uk-n1.json --out uk-n1-template.json
report: wrote ...\uk-n1-template.json
[exit 0]
```

```
$ gridsim report uk-n1-template.json uk-n1.json --out uk-n1.html
report: wrote ...\uk-n1.html
[exit 0]
```

The page is self-contained HTML (6753 bytes in the capture, no script). Its text, laid out for reading, is:

```
Study report: nminus1
Summary
  Verb: nminus1               Exit code: 3
  case: GB reduced (10-zone)  scope: every branch
  base_case_violations: 0     screened: 24
  secure: 12                  with_violations: 0
  islanded: 12                not_solved: 0
  verdict: NOT SECURE
outages
  outage | status | converged | max_loading_pct | worst_boundary_pct | vmin_pu | vmax_pu | ...
  L1-2 N-S Scotland | ISLANDED | no | n/a | n/a | n/a | n/a | ...
  ...
  L3-4 N England-Yorks | secure | yes | 84.5724 | 67.7857 | 0.9980 | 1.0400 | 0 | ...
...
Template SHA-256: ec9195ccfbe886da20efc7f24ab35dedcc6c54fde5f216eabb1eecaf51bfaa24
Result SHA-256:   4bf5536ed887843d109f9ac397f95fe87d6cd0b216ee29a0a9aaf8827ab9d725
Generator: gridsim-report/1 (GridSim 2.1.174)
```

**How to read it.**

- The first command exits 3: the study ran, the verdict failed, and `--json` still wrote the result document.
- `report --template-for` writes a default template for that result, with a summary section of values and an outage
  table. You edit the template to say what your report should contain, and the result stays untouched.
- `report: wrote ...\uk-n1.html` is the rendering. The report fills the template from the result and, at the foot,
  records the SHA-256 of both, and the generator version.
- The table carries the full precision that the console rounded: 84.5724% maximum loading, and a worst boundary of
  67.7857% for the outage `L3-4`.

**Compare.** Render the same template and result again under a new name (`report` never writes over an existing file):

| Render | File | SHA-256 |
|---|---|---|
| first | `uk-n1.html` | `1e97f9d31b7ae50f2ac6e0f2fdc09987d6fd62bf2966dfd3234ad1e5e3bf664b` |
| second | `uk-n1-b.html` | `1e97f9d31b7ae50f2ac6e0f2fdc09987d6fd62bf2966dfd3234ad1e5e3bf664b` |

The two files are identical, byte for byte, so a report can be regenerated at any time and a reviewer can confirm that
what you filed is what the run produced.

**Why it matters.** The report records the SHA-256 of its template and result, so the filed report can be traced to the
exact run behind it. For a regulator or a design review, that is the difference between a chart in a slide and
evidence you can reproduce.

**Next.** [report](<0019 CLI reference.md#report>), and [study-case](<0019 CLI reference.md#study-case>) and
[planning-study](<0019 CLI reference.md#planning-study>) for dated variations and scenarios run as one batch.

## Developer and integrator

You want GridSim's numbers inside your own scripts, services or AI tools. This hour covers the result document, exit
codes, the resident `rpc` endpoint over a pipe and over a socket, the Python package, the MCP server and the .NET
library, `GridSim.Core`, which runs in your own process. The [integration guide](<../integration/0000 Contents.md>) is
the full book for the last three.

### Step 1: read a result document

```
gridsim pf case14 --json pf14.json
```

**What you see.** The usual console report, and a file, `pf14.json`. The console, trimmed:

```
$ gridsim pf case14 --json pf14.json
Power flow - IEEE 14-bus (14 buses)
  converged in 2 iteration(s), mismatch 1.32E-010 pu   losses 13.393 MW / 8.938 MVAr
  voltage range 1.0100 - 1.0900 pu
...
[pf] wrote ...\pf14.json
[exit 0]
```

The start of `pf14.json`:

```
{
  "schema": "gridsim-cli-result/1",
  "tool": "gridsim 2.1.174+def46d29b72474087d1aafcec2c2a2ae4c464bbe",
  "buildStatus": "RELEASE",
  "verb": "pf",
  "args": [
    "pf",
    "case14",
    "--json",
    "pf14.json"
  ],
  "exitCode": 0,
  "summary": {
    "case": "IEEE 14-bus",
    "buses": 14,
    "converged": true,
    "iterations": 2,
    "max_mismatch_pu": 1.3157486905557292E-10,
    "loss_mw": 13.393272357432002,
    "loss_mvar": 8.937543870467078,
    "vmin_pu": 1.01,
    "vmax_pu": 1.09,
    "distributed_slack": null,
    "switched_shunts": null,
    "shunts_settled": null
  },
```

**How to read it.**

- `schema` names the document format, `gridsim-cli-result/1`. A consumer checks it before reading anything else.
- `tool` is the release and the commit that produced the numbers, and `buildStatus` is `RELEASE` for a release build and
  `UNSUPPORTED BUILD` for any other, such as a build you compile yourself. These captures come from the release build.
- `verb`, `args` and `exitCode` record the command and its outcome, so the file is self-describing.
- `summary` holds the headline numbers by name: `converged`, `iterations`, `loss_mw`, `vmin_pu`, `vmax_pu`. Numbers
  are written in round-trip form: `13.393272357432002` is every digit the solver computed, not the 13.393 the console
  rounds to.
- `tables` holds the rows. For `pf`, `buses` has one object per bus with `vm_pu`, `va_deg`, `p_inj_mw` and
  `q_inj_mvar`; the first is the slack bus, at 1.06 pu and 232.39327235325797 MW.

**Compare.** The same command on case9 (`gridsim pf case9 --json pf9.json`), field by field:

| Field | case14 | case9 |
|---|---|---|
| `summary.case` | `IEEE 14-bus` | `IEEE 9-bus (WSCC)` |
| `summary.converged` | `true` | `true` |
| `summary.iterations` | 2 | 4 |
| `summary.max_mismatch_pu` | 1.3157486905557292E-10 | 1.639919196257382E-14 |
| `summary.loss_mw` | 13.393272357432002 | 4.641021474482841 |
| `summary.vmin_pu` | 1.01 | 0.9956308580482943 |
| `summary.vmax_pu` | 1.09 | 1.04 |
| `tables.buses[0].p_inj_mw` | 232.39327235325797 | 71.64102147448249 |

Same keys, same types, different values: one parser reads both. The bus 1 figure of case9, 71.64102147448249 MW, is the
slack output that step 1 of the Student section printed as 71.6.

**Why it matters.** Every number is written in round-trip form, so reading the file gives exactly the bits GridSim
computed: no console scraping, no regular expression that breaks when a column is reworded. A dashboard, a test or a
notebook can load the document with whatever JSON library it already has.

**Next.** [Result files](<0019 CLI reference.md#result-files>) in the CLI reference lists every verb that writes one.

### Step 2: use the exit code

```
gridsim nminus1 uk
gridsim trip --top 5
```

Read the exit code with `echo $?` (bash) or `$LASTEXITCODE` (PowerShell).

**What you see.** The first command prints the N-1 table of step 1 of the Planning section and exits 3. The second
refuses to run:

```
$ gridsim trip --top 5
error: trip does not take --top (it is not one of trip's flags, so it would be silently ignored). Run 'gridsim trip --help' for the flags trip takes, or see docs/manual/0019 CLI reference.md.
[exit 2]
```

**How to read it.**

- `nminus1 uk` exits 3: the study ran and its verdict is `NOT SECURE`. A finding is a result, not a crash, so the
  process still produced a full report.
- `trip --top 5` exits 2. `--top` is a flag of other verbs, but `trip` does not take it, and GridSim refuses to run
  rather than ignore it silently. The message names the verb, the flag and how to see the flags the verb does take.
- Both messages are on the console. A script reads the number.

**Compare.** Other exit codes from the same installed build:

| Command | Exit | Meaning |
|---|---|---|
| `gridsim pf case9` | 0 | converged |
| `gridsim nminus1 uk` | 3 | ran; verdict `NOT SECURE` |
| `gridsim result-diff run1.json run2.json` | 3 | ran; the files differ |
| `gridsim pf case9 --frobnicate` | 2 | usage: `unknown flag '--frobnicate' (misspelled?)` |
| `gridsim pf nosuchcase` | 2 | usage: `unknown case 'nosuchcase'`, and the list of built-in names |
| `gridsim trip --top 5` | 2 | usage: `trip does not take --top` |
| `gridsim result-diff nofile.json nofile2.json` | 1 | a file could not be read |
| `gridsim crossval case9` without pandapower | 77 | skipped: nothing was compared |

The two usage errors read like this (the first is cut at 220 characters, as the case list is long):

```
$ gridsim pf nosuchcase
error loading case 'nosuchcase': unknown case 'nosuchcase' (built-in names: case118, case14, case145, case24, case30, case300, case57, case9, cigre, gb, gb-full, gb-network-2224, gb-reduced, gb-reduced-29, gb-synthetic, ...
[exit 2]
```

```
$ gridsim pf case9 --frobnicate
error: unknown flag '--frobnicate' (misspelled?). Run 'gridsim pf --help' for the flags pf takes, or see docs/manual/0019 CLI reference.md.
[exit 2]
```

In a pipeline, test for 0 as pass, 3 as a finding to report and 2 or 1 as a defect in the call. 77 means the check did
not run, and it stays distinct from both a pass and a failure.

**Why it matters.** A flag GridSim does not know, or a flag of another verb, stops the run instead of being ignored, and
a failed verdict is never reported as success. A pipeline can trust both: a typo in a CI file fails the build and does
not quietly run the wrong study.

**Next.** [Parsing rules and exit codes](<0019 CLI reference.md#parsing-rules-and-exit-codes>).

### Step 3: keep a case loaded with `rpc`

Save these four lines as `rpc-in.jsonl`:

```
{"id":1,"op":"hello"}
{"id":2,"op":"load","case":"case9"}
{"id":3,"op":"solve","handle":"case-1"}
{"id":4,"op":"shutdown"}
```

```
gridsim rpc < rpc-in.jsonl
```

In PowerShell: `Get-Content rpc-in.jsonl | gridsim rpc`.

**What you see.** Four response lines, one per request (the long arrays of the `solve` answer are cut at 330
characters):

```
$ gridsim rpc < rpc-in.jsonl
{"protocol":"gridsim-rpc/1","id":1,"op":"hello","status":"ok","exitCode":0,"case_sha256":null,"result":{"protocol":"gridsim-rpc/1","tool":"gridsim 2.1.174+def46d29b72474087d1aafcec2c2a2ae4c464bbe","build_status":"RELEASE","operations":["hello","load","release","solve","stats","run-verb","line-constants","shutdown"]}}
{"protocol":"gridsim-rpc/1","id":2,"op":"load","status":"ok","exitCode":0,"case_sha256":"9f6fa0c6d7e1705de278958c53c7005b5ec6ca14de0089d061a8cbe0fbf2037e","result":{"handle":"case-1","case":"IEEE 9-bus (WSCC)","buses":9,"branches":9,"case_identity":"built-in-name"}}
{"protocol":"gridsim-rpc/1","id":3,"op":"solve","status":"ok","exitCode":0,"case_sha256":"9f6fa0c6d7e1705de278958c53c7005b5ec6ca14de0089d061a8cbe0fbf2037e","result":{"case":"IEEE 9-bus (WSCC)","converged":true,"iterations":4,"max_mismatch_pu":1.639919196257382E-14,"loss_mw":4.641021474482841,"loss_mvar":-92.16012521906433,"bus": ...
{"protocol":"gridsim-rpc/1","id":4,"op":"shutdown","status":"ok","exitCode":0,"case_sha256":null,"result":{"stopping":true}}
[exit 0]
```

**How to read it.**

- Every response repeats the `protocol` (`gridsim-rpc/1`) and the request `id`, and carries a `status` (`ok`) and an
  `exitCode`. Match answers to requests by `id`.
- `hello` lists the operations the host offers (`hello`, `load`, `release`, `solve`, `stats`, `run-verb`,
  `line-constants`, `shutdown`) and the build status.
- `load` returns the handle `case-1`, the case name, its bus and branch counts and `case_sha256`, the hash of the case
  that was loaded: a record of exactly which network answered.
- `solve` returns `converged`, `iterations`, `max_mismatch_pu`, `loss_mw` and `loss_mvar` and the bus voltages, angles and
  injections as parallel arrays indexed by the `bus` array.
- `shutdown` ends the session.

**Compare.** The `solve` answer beside the `pf --json` result for the same case:

| Quantity | `rpc` solve | `pf case9 --json` |
|---|---|---|
| iterations | 4 | 4 |
| `max_mismatch_pu` | 1.639919196257382E-14 | 1.639919196257382E-14 |
| `loss_mw` | 4.641021474482841 | 4.641021474482841 |
| bus 1 injection, MW | 71.64102147448249 | 71.64102147448249 |

The numbers are the same to the last digit whichever way you ask. The difference is the cost: `pf --json` loads the case,
solves it and exits, and `rpc` loads once and solves as many times as you ask.

**Why it matters.** `rpc` holds loaded cases between requests over standard input and output, with no network at all,
and gives the same digits `pf --json` writes. `run-verb` runs any other verb through the same session. A service that
answers many questions about one network pays the load once.

**Next.** [rpc](<0019 CLI reference.md#rpc>) in the CLI reference, including the editable object model of
`--protocol 2`. Step 7 below uses the `--listen` socket.

### Step 4: drive GridSim from Python

The `python/gridsim` package is in the source repository (standard library only). From a checkout, with
`GRIDSIM_CLI` set to your `gridsim` program if it is not on the `PATH`:

```
import sys; sys.path.insert(0, "python")
import gridsim
r = gridsim.GridSim().pf("case14")
print(r.exit_code, r.summary["loss_mw"], r.table("buses")[0]["vm_pu"])
with gridsim.Session() as s:
    print(s.load("case9").solve())
```

**What you see.**

```
0 13.393272357432002 1.06
SolveResult(case='IEEE 9-bus (WSCC)', converged=True, iterations=4, buses=9)
```

**How to read it.**

- The first line is a one-shot verb. `GridSim().pf("case14")` runs `pf` and returns the result document as Python objects:
  `r.exit_code` is 0, `r.summary["loss_mw"]` is 13.393272357432002, and `r.table("buses")[0]["vm_pu"]` is the slack
  voltage, 1.06. These are the values of `pf14.json` in step 1.
- The second line comes from a `Session`, one resident `rpc` host. `s.load("case9")` loads the case and `.solve()`
  returns a `SolveResult` with the case name, `converged`, the iteration count and the number of buses.
- The `with` block starts the host and shuts it down on exit, so there is nothing to clean up.

**Compare.** Both calls on both cases, from one script:

```
import sys; sys.path.insert(0, "python")
import gridsim
for case in ("case9", "case14"):
    r = gridsim.GridSim().pf(case)
    print(case, r.exit_code, r.summary["loss_mw"], r.table("buses")[0]["p_inj_mw"])
with gridsim.Session() as s:
    print(s.load("case9").solve())
    print(s.load("case14").solve())
```

```
case9 0 4.641021474482841 71.64102147448249
case14 0 13.393272357432002 232.39327235325797
SolveResult(case='IEEE 9-bus (WSCC)', converged=True, iterations=4, buses=9)
SolveResult(case='IEEE 14-bus', converged=True, iterations=2, buses=14)
```

The first two lines are the `loss_mw` and slack injection of the two result files in step 1, to the digit. The last two
come from one session that loaded a case and then another, with no restart between them.

**Why it matters.** `GridSim` runs a verb and returns its result document as Python objects; `Session` keeps one host
running for many calls on a case. The numbers are the same bits as the command line, so a notebook, a test suite and a
shell script all see one answer.

**Next.** [Python](<0019 CLI reference.md#python>) in the CLI reference, including `ModelSession` and the `psspy`
subset.

### Step 5: connect an AI assistant

GridSim ships an MCP server that lets an AI tool load, solve, check and report on cases, with an evidence block (build,
case hash, result hash) on every answer. The server is the `mcp/gridsim-mcp` folder of the GridSim repository (it is not
in the release archives) and needs `uv`. Register it with Claude Code, with `<GridSim install folder>` and
`<plugin folder>` replaced by your own paths ([ch. 37](<0037 Using GridSim from AI tools (MCP).md>) has the other clients):

```
claude mcp add --env GRIDSIM_MCP_CLI="<GridSim install folder>/gridsim" --transport stdio gridsim -- uv run --quiet --script "<plugin folder>/server/main.py"
claude mcp list
```

Then ask the assistant to run `preflight` first.

How the pieces connect: the MCP server talks to your AI tool over standard input and output (stdio), and to GridSim by
starting `gridsim rpc --protocol 2` and exchanging JSON lines over that process's pipe, the same kind of endpoint as
step 3. The web host's `/ws/sim` WebSocket is a different thing: it only streams simulations. MCP over a WebSocket is
planned, not built.

**How to read it.** This step has no console block because the output is the assistant's, and it depends on your tool.
What to look for is the evidence block on each answer: the build, the case hash and the result hash. They are the same
kind of record as the `tool` field, the `case_sha256` and the file hash you have just met: with them, an answer that
came through an assistant can be checked against a run you make yourself on the command line.

**Why it matters.** An assistant that calls a deterministic solver gives answers you can verify, not answers you must
trust. The evidence block is the handle for checking an answer against a run of your own.

**Next.** [Ch. 37, Using GridSim from AI tools (MCP)](<0037 Using GridSim from AI tools (MCP).md>),
[integration guide ch. 21](<../integration/0021 How the MCP server uses GridSim.md>) and
[ch. 35, Scripting](<0035 Scripting.md>) for recorded `.gss` scripts.

### Step 6: call the library from your own .NET process

The engines behind every verb are a .NET library, `GridSim.Core`, so a .NET program can solve without starting a child
process. The NuGet package is not published yet; from a checkout of the repository you add a project reference to
`src/GridSim.Core/GridSim.Core.csproj`. The integration guide's tested sample does exactly that behind one web route
([chapter 2](<../integration/0002 Getting started.md>)). With the .NET SDK the repository pins in `global.json`:

```
dotnet run --project samples/AspNetCore/src/GridSimSample --urls http://127.0.0.1:5581
curl http://127.0.0.1:5581/start/case9
```

**What you see.** The route solves the WSCC 9-bus case and answers JSON. Trimmed:

```
{"converged": true, "iterations": 4, "buses": [{"id": 1, "vm": 1.04, "vaDeg": 0}, ...], "lossMw": 4.641021474482841}
```

**How to read it.** Four iterations and 4.641021474482841 MW of losses are the numbers of step 3, to the digit: the
library is the code the command line runs. The sample makes one `SteadyStateSolver` per request because an engine keeps
per-solve state; the model, parsed once, is immutable and shared.

**Why it matters.** In process there is no pipe, no token and no second program to deploy, and
`PowerFlowOptions.Cancellation` can stop a solve within one Newton iteration. Chapter 22 of the guide helps you choose
between in process and out of process.

**Next.** The [integration guide](<../integration/0000 Contents.md>), starting at chapters 1 to 3, and chapter 22,
choosing in-process or out-of-process.

### Step 7: reach `rpc` over a socket

Step 3 used a pipe. The same host can serve one TCP connection on a loopback address, with a per-host token, for a
client that is not its parent process:

```
gridsim rpc --listen 127.0.0.1:0 --idle-seconds 0
```

The host prints one line naming the port it chose and the file that holds the token, then waits. This short Python
client (standard library only, `gridsim` on your PATH) starts a host, reads that line and the token, connects, and sends
requests with `"token"` in each. Save it as `rpc-socket.py` and run `python rpc-socket.py`:

```
import json, socket, subprocess

host = subprocess.Popen(["gridsim", "rpc", "--listen", "127.0.0.1:0", "--idle-seconds", "0"],
                        stdout=subprocess.PIPE, text=True)
first = json.loads(host.stdout.readline())
print(first["protocol"], first["listening"])
token = open(first["token_file"]).read().strip()
address, port = first["listening"].rsplit(":", 1)
with socket.create_connection((address, int(port))) as s, s.makefile("rw") as f:
    def ask(**request):
        f.write(json.dumps({**request, "token": token}) + "\n")
        f.flush()
        return json.loads(f.readline())
    print(ask(id=1, op="hello")["status"])
    loaded = ask(id=2, op="load", case="case9")
    solved = ask(id=3, op="solve", handle=loaded["result"]["handle"])
    print(solved["status"], solved["result"]["iterations"], solved["result"]["loss_mw"])
    ask(id=4, op="shutdown")
host.wait(timeout=30)
```

**What you see.** The port differs on every run:

```
$ python rpc-socket.py
gridsim-rpc/1 127.0.0.1:57732
ok
ok 4 4.641021474482841
[exit 0]
```

**How to read it.** The first line is the host's own announcement: protocol `gridsim-rpc/1` and the address it bound. Each
request is one JSON object on one line, each answer likewise, and the token (written to a file only you can read) rides in
every request. The answer to `solve` is step 3's: 4 iterations, 4.641021474482841 MW. The host refuses any address that
is not loopback unless you pass `--allow-non-loopback` (and then only a private IPv4 address), because the token and the
data travel unencrypted.

**Why it matters.** A resident GridSim can serve a process that did not start it, such as a broker in front of many
clients. This is the socket the integration guide's ASP.NET Core broker uses; it is not the `/ws/sim` WebSocket, which
only streams a simulation to a browser.

**Next.** [Integration guide ch. 16](<../integration/0016 Out of process - the two socket interfaces.md>) (the two
interfaces), [ch. 17](<../integration/0017 The rpc protocol reference.md>) (the protocol) and
[ch. 19](<../integration/0019 A broker in ASP.NET Core.md>) (a broker).

## Pitfalls

- **Exit 3 is not a crash.** `nminus1`, `screen` and `result-diff` exit 3 when the verdict fails or the files differ.
  Read the last line.
- **Some verbs never overwrite.** `convert`, `report`, `case-diff` and `result-diff --out` refuse an existing output;
  give a new name. `--json` replaces its own earlier file.
- **`crossval` exit 77** means the Python check could not run (no Python, or no pandapower). Nothing was compared.
- **`trip` with one name.** `gridsim trip uk` trips the largest eligible unit of `uk`; `gridsim trip case14` exits 2
  because case14 has no inertia data ([ch. 11](<0011 Contingency analysis.md>)).
- **A hash follows the arguments.** Two `--json` files from the same case differ if their file names differ, because
  the file records its own command. Compare content with `result-diff`.

## Limits

- The protection settings behind `fault`, `protection-check` and the solve report are generic, and the frequency
  response constants behind `trip` and `screen` are literature values not fitted to a measured trip. Each verb's
  chapter says so in full. The record of what GridSim has been checked against, and what that does not establish, is
  [How GridSim is verified](<../validation/how-gridsim-is-verified.md>).
- The Python package is in the source repository, not in the release archives.

## See also

- [Ch. 1, Getting started](<0001 Getting started.md>) - install, build and the first solve
- [Ch. 19, CLI reference](<0019 CLI reference.md>) - every verb, flag and exit code
- [Ch. 36, Determinism and reproducibility](<0036 Determinism and reproducibility.md>) - what repeats bit for bit
- [Ch. 37, Using GridSim from AI tools (MCP)](<0037 Using GridSim from AI tools (MCP).md>) - the MCP server
- [Ch. 39, Teaching exercises](<0039 Teaching exercises.md>) - three exercises for students and lecturers
- [How GridSim is verified](<../validation/how-gridsim-is-verified.md>) - what each check does and does not establish
- [Technical manual contents](<../technical/0000 Contents.md>) - the models and equations behind each step
