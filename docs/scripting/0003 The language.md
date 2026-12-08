# 3. The language

A `.gss` script is grammar 1 of the GridSim scripting language: one statement per line, keywords in any case, names and
paths in double quotes, `#` for a comment. This chapter is the working tour, in the order a study uses it. The complete
grammar, with every statement, unit rule and reading in one place, is [chapter 13](<0013 Reference.md>).

## A session

A script runs against one session: the plant (the case as the script has edited it), the solved state (the last
`SOLVE POWERFLOW`), the selected engine and its clock, the scheduled events, and the named values and procedures.

```text
LOAD CASE "data/matpower/lib/case9.m" FREQUENCY 60 HZ
SOLVE POWERFLOW
TRIP LINE "4-5"
SOLVE POWERFLOW
REPORT BRANCHES
CLOSE LINE "4-5"
```

- `LOAD CASE "path" [FREQUENCY n HZ]` reads a MATPOWER, PSS/E RAW or JSON case and resets the session (solved state,
  engine, clock and events; named values and procedures stay). Relative paths start at the base folder: the script's
  folder, or `--base-dir`.
- `SOLVE POWERFLOW` solves the plant as it stands with Core's steady-state solver and default options. A solve that does
  not converge is an error, and the solved state stays as it was.
- `TRIP` and `CLOSE` take a `GENERATOR`, `LINE` or `LOAD` out of service and back. A tripped load keeps its set-point.
- `SET GENERATOR name P|Q|V value` and `SET LOAD name P|Q value` change a set-point.
- `REPORT BUSES`, `REPORT BRANCHES`, `REPORT ELEMENTS` and `REPORT SIM` print tables; `EXPORT RESULT "file"` writes the
  solved state as the Core solve export (`gridsim-solve-export/1`). A script never overwrites a file: an existing file
  with the same bytes is left alone, one with other bytes is an error.

An edit makes the solved state out of date. A report or reading that needs it is then refused until the next
`SOLVE POWERFLOW`, so an old number is never shown as current.

## Names

Names are fixed when the case is loaded and do not change when an element trips:

| Element | Name |
|---|---|
| Generator | Its model name, or `G<bus>` |
| Load | The bus name of a bus with demand, or `L<bus>` |
| Line (any branch, transformers included) | Its model name, or `<from>-<to>` |
| Bus | Its model name, or its number as text (`"5"`) |

A name met twice gets `#2`, then `#3`, in model order (parallel lines `1-4`, `1-4#2`). For case9 the generators are
`G1` to `G3`, the loads `L5`, `L7`, `L9`, the buses `"1"` to `"9"` and the lines `1-4`, `4-5`, and so on.
`REPORT ELEMENTS` lists the names of any case and needs no solve.

## Units

A unit is a type. The units are `MW`, `MVAR`, `MVA`, `PU`, `KV`, `HZ`, `MS`, `S` and `DEG`; a number may stand
without one (a count or a factor). Each position takes the units of one quantity:

| Position | Units |
|---|---|
| `SET ... P` | `MW` |
| `SET ... Q` | `MVAR` |
| `SET GENERATOR ... V` | `PU` (0.5 to 1.5) or `KV` |
| `STEP SIM`, `AT`, the `STEP` of `SELECT ENGINE` | `MS` or `S`, a whole number of microseconds |
| `LOAD CASE ... FREQUENCY` | `HZ`, 10 to 100 |

`SET LOAD "L5" P 90 MVAR` is refused at the value's line and column, before the statement runs. Arithmetic is decimal
and keeps units: `+` and `-` need the same unit on both sides (times mix `MS` and `S`), `*` needs a plain number on
one side, `/` divides by a plain number or by the same unit (giving a plain number). `ABS`, `MIN` and `MAX` are the
functions.

## Readings

A reading is a value from the session, with its unit:

```text
PRINT VM OF BUS "5"
PRINT LOADING OF LINE "8-9"
PRINT P OF GENERATOR "G2"
PRINT LOSSES
PRINT TIME
```

`VM`, `VA` (bus); `PFROM`, `QFROM`, `LOSS`, `LOADING` (line); `P`, `Q`, `V` (generator); `P`, `Q` (load); and `TIME`,
`FREQUENCY`, `LOSSES`, `GENERATION`, `DEMAND` for the system. A reading of the solved state needs a current solve. A
reading is a decimal with 15 significant digits, and comparisons in a script are exact on those decimals.

## Named values

```text
LET limit = 0.6 PU
LET margin = limit - LOADING OF LINE "8-9"
SET limit = 0.7 PU
```

`LET` makes a new value in the current scope; `SET name = ...` changes one that exists and keeps its unit. A value made
inside a block ends with it. The values made at the top level are listed in the run record. `P`, `Q`, `V` and `S` are
keywords, so they cannot name a value: use `p_gen` or `volts`.

## Decisions and loops

```text
FOR EACH LINE ln WHERE LINE ln IS IN SERVICE AND LOADING OF LINE ln > limit
  PRINT LOADING OF LINE ln
END
IF VM OF BUS "5" < 0.95 PU
  CALL shed("L5", 10 MW)
ELSE
  PRINT VM OF BUS "5"
END
```

- A condition compares two expressions of the same unit (`=`, `!=`, `<`, `<=`, `>`, `>=`) or tests a status
  (`GENERATOR n IS TRIPPED`, `LINE n IS IN SERVICE`), combined with `NOT`, `AND`, `OR` and brackets.
- `FOR EACH GENERATOR|LINE|LOAD|BUS name [WHERE condition]` visits the elements in model order. The collection is fixed
  when the loop starts; the `WHERE` is evaluated for each element at its turn, so an earlier iteration can change a
  later answer. In the body the loop variable stands wherever a quoted name of that noun is accepted.
- Blocks nest to a depth of 8. `LOAD CASE`, `SELECT ENGINE`, `GRAMMAR` and `PROC` stand on their own line, never in a
  block, so the case and the engine are the same for every statement of a block.
- A block is one statement: it is checked whole before it runs, and if any statement in it fails the session returns
  to the state before the block.

## Procedures

```text
PROC shed(LOAD l, MW by)
  SET LOAD l P P OF LOAD l - by
END
CALL shed("L5", 10 MW)
```

Parameter types are `GENERATOR`, `LINE`, `LOAD`, `BUS` or a unit. A procedure sees its parameters and the session's
named values, not the caller's loop variables or locals. It is defined once and never redefined, and no procedure may
call itself, directly or through others: a script with a cycle is refused whole, before anything runs.

## Engines

`SELECT ENGINE` picks what `STEP SIM` advances, `AT t statement` schedules a trip, close, set-point change or fault,
and `REPORT SIM` prints the engine's state:

```text
SELECT ENGINE LIVE STEP 20 MS
AT 100 MS TRIP GENERATOR "G2"
STEP SIM 500 MS
REPORT SIM
```

Chapter 6 covers the eight models, their settings and how stepping works.

## Studies

A script that opens with `GRAMMAR 1 WITH STUDIES` can run studies on the plant as it stands and read their results:

```text
GRAMMAR 1 WITH STUDIES
LOAD CASE "data/matpower/lib/case9.m" FREQUENCY 60 HZ
STUDY CONTINGENCY AS n1
STUDY SHORTCIRCUIT BUS "5" AS sc
IF VIOLATIONS OF STUDY n1 > 0
  PRINT WORST LOADING OF STUDY n1
END
PRINT IK OF BUS "5" IN STUDY sc
```

| Statement | Runs | Readings |
|---|---|---|
| `STUDY CONTINGENCY AS a` | `nminus1` | `VIOLATIONS OF STUDY a`, `WORST LOADING OF STUDY a` (`PU`) |
| `STUDY SHORTCIRCUIT BUS "5" AS s` | `iec60909 --bus 5` | `IK OF BUS "5" IN STUDY s` (`KA`) |
| `STUDY OPF AS o` | `acopf-full` | `OBJECTIVE OF STUDY o`, `P OF GENERATOR "G1" IN STUDY o` (`MW`) |
| `STUDY SCOPF AS c` | `scopf` | `OBJECTIVE OF STUDY c`, `SECURED OF STUDY c` |
| `STUDY RMS DYNAMICS "f.dyr" FAULT BUS "4" AT 0.1 S CLEAR AT 0.15 S FOR 3 S AS r` | `dynamics-study` | `STABLE OF STUDY r`, `FINAL FREQUENCY OF STUDY r`, `MIN VOLTAGE OF BUS "4" IN STUDY r` |
| `STUDY CCT DYNAMICS "f.dyr" FAULT BUS "4" AT 0.1 S FOR 3 S AS c` | `dynamics-study` | `CCT OF STUDY c` (`S`) |

The same Core code runs as for the CLI verb, with its default options, so the values are the verb's. Chapter 9 runs
one such script and compares it with the RC-5 verbs; chapter 13 has the rules of the extension.

## What the language does not have

No `WHILE`, no recursion, no clock, no random numbers, and no file or network access beyond the named verbs (`LOAD CASE`
reads a case, `EXPORT RESULT` writes one, and the `DYNAMICS` and `SCHEMAS` settings of `SELECT ENGINE` are read). A
value holds a number or a quantity: there are no text values, lists or user-defined types. These limits are what make
every script terminate and every run reproducible; for anything beyond them, drive `gridsim-script` or the object model
from Python (chapters 7 and 10).
