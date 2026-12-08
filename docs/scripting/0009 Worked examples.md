# 9. Worked examples

Eight scripts on the WSCC 9-bus case, each with the output it printed. All eight are in the repository under
`docs/_captures/scripting/`, and each runs from the repository root with the root as the base folder:

```text
gridsim-script run docs/_captures/scripting/NAME.gss --base-dir .
```

They were run with `gridsim-script` 2.1.175 (chapter 2). The study values of example 5 are compared with the RC-5
command line's own verbs.

## 1. Losing a generator, live (`outage.gss`)

Loads case9, solves it, exports the solve, selects the live engine with a 20 ms step, schedules the loss of `G2` 100 ms
in, steps half a second and reports:

```text
GRAMMAR 1
# Lose generator G2 of the WSCC 9-bus case 100 ms into a live run and watch the frequency.
LOAD CASE "data/matpower/lib/case9.m" FREQUENCY 60 HZ
SOLVE POWERFLOW
EXPORT RESULT "results/outage-base.json"
SELECT ENGINE LIVE STEP 20 MS
AT 100 MS TRIP GENERATOR "G2"
STEP SIM 500 MS
REPORT SIM
```

```text
loaded "case9": 9 buses, 9 branches, 3 generators, 3 loads, base 100 MVA, 60 Hz, sha256 db4af3785d6a
power flow converged in 4 iterations, largest mismatch 1.640E-014 pu, losses 4.6410 MW, solver sparse-newton
exported 27997 bytes to "results/outage-base.json", sha256 c32b69ca9c33
engine LIVE selected: integration step 20 ms, nominal 60 Hz, flow solver Newton-Raphson (dense); script clock 0 ms
scheduled at 100 ms: TRIP GENERATOR "G2"
stepped 25 x 20 ms to t = 500 ms: frequency 58.398622 Hz, rocof -3.926716 Hz/s
t 500 ms, engine LIVE, step 20 ms
tick 24, frequency 58.398622 Hz, rocof -3.926716 Hz/s, generation 319.4347 MW, demand 315.0000 MW
```

Under `LIVE` the trip of `G2` also takes it out of the live network, so the generation the last tick reports is what
the remaining machines produce, with the losses of that network.

## 2. Loops, decisions and a procedure (`layers.gss`)

Loses line `4-5`, lists the lines above 60 % loading, and sheds load by a procedure when the voltage at bus 5 is low:

```text
GRAMMAR 1
# Lose line 4-5 of the WSCC 9-bus case, list the lines above 60 % loading, and take load off the weakest bus by procedure.
LOAD CASE "data/matpower/lib/case9.m" FREQUENCY 60 HZ
PROC shed(LOAD l, MW by)
  SET LOAD l P P OF LOAD l - by
END
TRIP LINE "4-5"
SOLVE POWERFLOW
LET limit = 0.6 PU
FOR EACH LINE ln WHERE LINE ln IS IN SERVICE AND LOADING OF LINE ln > limit
  PRINT LOADING OF LINE ln
END
IF VM OF BUS "5" < 0.95 PU
  CALL shed("L5", 10 MW)
  SOLVE POWERFLOW
  PRINT VM OF BUS "5"
ELSE
  PRINT VM OF BUS "5"
END
```

```text
loaded "case9": 9 buses, 9 branches, 3 generators, 3 loads, base 100 MVA, 60 Hz, sha256 db4af3785d6a
power flow converged in 4 iterations, largest mismatch 9.187E-012 pu, losses 6.1360 MW, solver sparse-newton
LOADING OF LINE ln = 0.632455532026636 PU
LOADING OF LINE ln = 0.653893297204988 PU
power flow converged in 4 iterations, largest mismatch 9.390E-013 pu, losses 5.3793 MW, solver sparse-newton
VM OF BUS "5" = 0.952920135919414 PU
```

The run record's `loops` member names the two lines that matched, its `decisions` member holds the comparison
`VM OF BUS "5" < 0.95 PU` with both values, and the call appears with its arguments as they ran.

## 3. A fault on an RMS run (`engines.gss`)

A bolted three-phase fault at bus 7 for 100 ms, as an RMS classical multi-machine run, stepped in two halves:

```text
GRAMMAR 1
# A three-phase fault at bus 7 of the WSCC 9-bus case, cleared after 100 ms, stepped as an RMS run.
LOAD CASE "data/matpower/lib/case9.m" FREQUENCY 60 HZ
SOLVE POWERFLOW
SELECT ENGINE RMS CLASSICAL STEP 5 MS WITH INERTIA 5 S
AT 100 MS FAULT BUS "7"
AT 200 MS CLEAR FAULT BUS "7"
STEP SIM 500 MS
REPORT SIM
STEP SIM 500 MS
REPORT SIM
```

```text
loaded "case9": 9 buses, 9 branches, 3 generators, 3 loads, base 100 MVA, 60 Hz, sha256 db4af3785d6a
power flow converged in 4 iterations, largest mismatch 1.640E-014 pu, losses 4.6410 MW, solver sparse-newton
engine RMS selected: model classical; step 5000 us; inertia 5 s; damping 0 pu; slip limit 360 deg; model classical multi-machine (constant E', one fault window); script clock 0 ms
scheduled at 100 ms: FAULT BUS "7"
scheduled at 200 ms: CLEAR FAULT BUS "7"
stepped 100 x 5 ms to t = 500 ms: largest angle from centre 14.5957 deg, in synchronism
t 500 ms, engine RMS, step 5 ms
t 500 ms, 3 machine(s), rotor angle against the inertia-weighted centre (deg) and speed deviation (pu)
  "G1" angle -11.1317 deg, speed 1.4604E-002 pu
  "G2" angle 14.5957 deg, speed 4.7218E-003 pu
  "G3" angle -3.4640 deg, speed 1.2328E-002 pu
since t = 0: in synchronism; fault at bus 7 from 100 ms to 200 ms; events so far: 2
stepped 100 x 5 ms to t = 1000 ms: largest angle from centre 26.8550 deg, in synchronism
t 1000 ms, engine RMS, step 5 ms
t 1000 ms, 3 machine(s), rotor angle against the inertia-weighted centre (deg) and speed deviation (pu)
  "G1" angle -20.1622 deg, speed 1.0125E-002 pu
  "G2" angle 26.8550 deg, speed 1.1863E-002 pu
  "G3" angle -6.6928 deg, speed 9.7735E-003 pu
since t = 0: in synchronism; fault at bus 7 from 100 ms to 200 ms; events so far: 2
```

The same script with one `STEP SIM 1 S` in place of the two halves prints the same machine angles and speeds at
1000 ms (chapter 6, stepping the whole-horizon engines).

## 4. Three-phase EMT (`emt3.gss`)

A bolted three-phase fault at bus 5 for 10 ms, watched on the three phases of bus 5:

```text
GRAMMAR 1
# A bolted three-phase fault at bus 5 of the WSCC 9-bus case for 10 ms, watched on all three phases of bus 5.
LOAD CASE "data/matpower/lib/case9.m" FREQUENCY 60 HZ
SELECT ENGINE EMT THREE_PHASE WITH PROBE "5"
AT 10 MS FAULT BUS "5"
AT 20 MS CLEAR FAULT BUS "5"
STEP SIM 30 MS
REPORT SIM
```

```text
loaded "case9": 9 buses, 9 branches, 3 generators, 3 loads, base 100 MVA, 60 Hz, sha256 db4af3785d6a
engine EMT selected: model three-phase; step 100 us; source bus first generator; probe bus "5"; abc nodes, positive-sequence branches (zero-sequence mutual where the case gives R0 and X0), loads as constant impedance, a three-phase fault at every bus; script clock 0 ms
scheduled at 10 ms: FAULT BUS "5"
scheduled at 20 ms: CLEAR FAULT BUS "5"
stepped 300 x 0.1 ms to t = 30 ms: bus "5" phase peaks 3.442314, 3.436349, 0.992245 pu
t 30 ms, engine EMT, step 0.1 ms
t 30 ms, three-phase EMT at 0.1 ms steps, source at bus "1"; phase voltages (pu) at bus "5" and their largest magnitude since t = 0
  phase a v 0.046646 pu, peak 3.442314 pu
  phase b v -0.842633 pu, peak 3.436349 pu
  phase c v 0.795987 pu, peak 0.992245 pu
events so far: 2
```

## 5. Studies by name (`studies.gss`)

N-1, the fault level at bus 5 and the AC OPF of case9, then N-1 again with 200 MW from `G2`:

```text
GRAMMAR 1 WITH STUDIES
# N-1, fault level and OPF of the WSCC 9-bus case, then N-1 again with more output from G2.
LOAD CASE "data/matpower/lib/case9.m" FREQUENCY 60 HZ
STUDY CONTINGENCY AS n1
STUDY SHORTCIRCUIT BUS "5" AS sc
STUDY OPF AS o
PRINT VIOLATIONS OF STUDY n1
PRINT WORST LOADING OF STUDY n1
PRINT IK OF BUS "5" IN STUDY sc
PRINT OBJECTIVE OF STUDY o
PRINT P OF GENERATOR "G1" IN STUDY o
SET GENERATOR "G2" P 200 MW
STUDY CONTINGENCY AS n1
PRINT WORST LOADING OF STUDY n1
```

```text
loaded "case9": 9 buses, 9 branches, 3 generators, 3 loads, base 100 MVA, 60 Hz, sha256 db4af3785d6a
study n1 (CONTINGENCY) done
study sc (SHORTCIRCUIT) done
study o (OPF) done
VIOLATIONS OF STUDY n1 = 4
WORST LOADING OF STUDY n1 = 0.970062978289942 PU
IK OF BUS "5" IN STUDY sc = 1.15578646066527 KA
OBJECTIVE OF STUDY o = 5296.68652362981
P OF GENERATOR "G1" IN STUDY o = 89.7986138124872 MW
study n1 (CONTINGENCY) done
WORST LOADING OF STUDY n1 = 1.20276373786581 PU
```

The same values from the RC-5 command line, `gridsim 2.1.174`, on the same file:

| Script reading | RC-5 verb | RC-5 prints |
|---|---|---|
| `VIOLATIONS OF STUDY n1` = 4 | `gridsim nminus1 case9.m` | `Verdict: NOT SECURE, 4 insecure outage(s)` (three islanded, one with a violation) |
| `WORST LOADING OF STUDY n1` = 0.970062978289942 PU | the same run | `8-9  secure  97%`, the largest post-outage loading of a solved outage |
| `IK OF BUS "5" IN STUDY sc` = 1.15578646066527 KA | `gridsim iec60909 case9.m --bus 5` | `Ik''  = 1.1557864606652732 kA` |
| `OBJECTIVE OF STUDY o` = 5296.68652362981 | `gridsim acopf-full case9.m` | `objective 5296.69 cost units/h` |
| `P OF GENERATOR "G1" IN STUDY o` = 89.7986138124872 MW | the same run | `unit 0  bus 1  89.80 MW` |

A reading is a decimal of 15 significant digits, so `IK` shows the verb's double rounded there. The run record keeps
each study value in round-trip text, the verb's own bits.

## 6. A parameter sweep by procedure (`sweep.gss`)

Grammar 1 has no counting loop. A sweep over a few values is a procedure called once per value, which keeps every step
in the run record:

```text
GRAMMAR 1
# Add load at bus 5 of the WSCC 9-bus case in 30 MW steps and watch the voltage and the losses.
LOAD CASE "data/matpower/lib/case9.m" FREQUENCY 60 HZ
PROC try(MW extra)
  SET LOAD "L5" P P OF LOAD "L5" + extra
  SOLVE POWERFLOW
  PRINT P OF LOAD "L5"
  PRINT VM OF BUS "5"
  PRINT LOSSES
  SET LOAD "L5" P P OF LOAD "L5" - extra
END
CALL try(0 MW)
CALL try(30 MW)
CALL try(60 MW)
CALL try(90 MW)
```

```text
loaded "case9": 9 buses, 9 branches, 3 generators, 3 loads, base 100 MVA, 60 Hz, sha256 db4af3785d6a
power flow converged in 4 iterations, largest mismatch 1.640E-014 pu, losses 4.6410 MW, solver sparse-newton
P OF LOAD "L5" = 90 MW
VM OF BUS "5" = 1.01265432401778 PU
LOSSES = 4.64102147448284 MW
power flow converged in 4 iterations, largest mismatch 2.237E-014 pu, losses 5.0660 MW, solver sparse-newton
P OF LOAD "L5" = 120 MW
VM OF BUS "5" = 1.00720150085471 PU
LOSSES = 5.06602879245509 MW
power flow converged in 4 iterations, largest mismatch 3.709E-014 pu, losses 5.7737 MW, solver sparse-newton
P OF LOAD "L5" = 150 MW
VM OF BUS "5" = 1.00064256431265 PU
LOSSES = 5.77368757515224 MW
power flow converged in 4 iterations, largest mismatch 1.759E-013 pu, losses 6.7833 MW, solver sparse-newton
P OF LOAD "L5" = 180 MW
VM OF BUS "5" = 0.992884085318164 PU
LOSSES = 6.78328995110012 MW
```

The procedure puts the load back after each solve, so every call starts from the same plant. For a sweep of many values,
generate the calls, or drive one script per value from Python (chapter 10).

## 7. Searching the case (`weakest.gss`)

The bus with the lowest voltage, and the generators above 100 MW:

```text
GRAMMAR 1
# Find the bus with the lowest voltage of the WSCC 9-bus case, and the generators above 100 MW.
LOAD CASE "data/matpower/lib/case9.m" FREQUENCY 60 HZ
SOLVE POWERFLOW
LET low = 2 PU
FOR EACH BUS b
  IF VM OF BUS b < low
    SET low = VM OF BUS b
  END
END
PRINT low
FOR EACH GENERATOR g WHERE P OF GENERATOR g > 100 MW
  PRINT P OF GENERATOR g
END
```

```text
loaded "case9": 9 buses, 9 branches, 3 generators, 3 loads, base 100 MVA, 60 Hz, sha256 db4af3785d6a
power flow converged in 4 iterations, largest mismatch 1.640E-014 pu, losses 4.6410 MW, solver sparse-newton
low = 0.995630858048294 PU
P OF GENERATOR g = 163 MW
```

`low` is the voltage of bus 9. `PRINT` shows the expression as written, so inside a loop it shows the loop variable's
name; the run record's `loops` member names the element (`"matched": ["G2"]`), and chapter 5 shows that member for this
run.

## 8. A report and an export (`report.gss`)

```text
GRAMMAR 1
# A one-page report of the WSCC 9-bus case: elements, buses and branches, and the solve export.
LOAD CASE "data/matpower/lib/case9.m" FREQUENCY 60 HZ
REPORT ELEMENTS
SOLVE POWERFLOW
REPORT BUSES
REPORT BRANCHES
EXPORT RESULT "results/case9-base.json"
```

```text
loaded "case9": 9 buses, 9 branches, 3 generators, 3 loads, base 100 MVA, 60 Hz, sha256 db4af3785d6a
generators
  "G1" bus 1 P 72.3000 MW Q 27.0300 MVAR V 1.0400 PU in service
  "G2" bus 2 P 163.0000 MW Q 6.5400 MVAR V 1.0250 PU in service
  "G3" bus 3 P 85.0000 MW Q -10.9500 MVAR V 1.0250 PU in service
loads
  "L5" bus 5 P 90.0000 MW Q 30.0000 MVAR in service
  "L7" bus 7 P 100.0000 MW Q 35.0000 MVAR in service
  "L9" bus 9 P 125.0000 MW Q 50.0000 MVAR in service
lines
  "1-4" 1 to 4 in service
  "4-5" 4 to 5 in service
  "5-6" 5 to 6 in service
  "3-6" 3 to 6 in service
  "6-7" 6 to 7 in service
  "7-8" 7 to 8 in service
  "8-2" 8 to 2 in service
  "8-9" 8 to 9 in service
  "9-4" 9 to 4 in service
buses
  "1" id 1 base 345.00 KV
  "2" id 2 base 345.00 KV
  "3" id 3 base 345.00 KV
  "4" id 4 base 345.00 KV
  "5" id 5 base 345.00 KV
  "6" id 6 base 345.00 KV
  "7" id 7 base 345.00 KV
  "8" id 8 base 345.00 KV
  "9" id 9 base 345.00 KV
power flow converged in 4 iterations, largest mismatch 1.640E-014 pu, losses 4.6410 MW, solver sparse-newton
bus        Vm(pu)    Va(deg)     Pinj(MW)   Qinj(MVAr)
1        1.040000     0.0000      71.6410      27.0459
2        1.025000     9.2800     163.0000       6.6537
3        1.025000     4.6648      85.0000     -10.8597
4        1.025788    -2.2168      -0.0000       0.0000
5        1.012654    -3.6874     -90.0000     -30.0000
6        1.032353     1.9667       0.0000      -0.0000
7        1.015883     0.7275    -100.0000     -35.0000
8        1.025769     3.7197       0.0000       0.0000
9        0.995631    -3.9888    -125.0000     -50.0000
line             from    to     Pfrom(MW)  Qfrom(MVAr)     Pto(MW)    Qto(MVAr)  Ploss(MW)  Load(%)
1-4                 1     4       71.6410      27.0459    -71.6410    -23.9231     0.0000    30.63
4-5                 4     5       30.7037       1.0300    -30.5373    -16.5434     0.1664    13.89
5-6                 5     6      -59.4627     -13.4566     60.8166    -18.0748     1.3538    42.30
3-6                 3     6       85.0000     -10.8597    -85.0000     14.9553     0.0000    28.77
6-7                 6     7       24.1834       3.1195    -24.0954    -24.2958     0.0880    22.81
7-8                 7     8      -75.9046     -10.7042     76.3799     -0.7973     0.4753    30.66
8-2                 8     2     -163.0000       9.1781    163.0000      6.6537     0.0000    65.30
8-9                 8     9       86.6201      -8.3808    -84.3202    -11.3128     2.3000    34.81
9-4                 9     4      -40.6798     -38.6872     40.9374     22.8931     0.2575    22.46
exported 27997 bytes to "results/case9-base.json", sha256 c32b69ca9c33
```

`REPORT ELEMENTS` needs no solve. The export is the same 27997 bytes, with the same SHA-256, as example 1's: the same
case and solve give the same file. Run the script a second time and it exits 0: `results/case9-base.json` exists with
identical bytes, so it is left alone. Change the case and run it again, and the export is refused, because a script
never overwrites a file with other content.
