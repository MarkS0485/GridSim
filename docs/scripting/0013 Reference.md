# 13. Reference

Grammar 1 of the GridSim scripting language in full, the STUDIES extension, the compatibility promise, and the
command line. The run record is in [chapter 5](<0005 Recorded scripts and replay.md#the-run-record>), the engines in
[chapter 6](<0006 Engines and stepping.md>), the hosting hooks in [chapter 8](<0008 The scripting console.md#the-hosting-hooks>).

## Lexical rules

- One statement per line, except that `FOR`, `IF` and `PROC` open a block of lines closed by `END`. A line may be blank.
  `#` starts a comment that runs to the end of the line.
- Keywords and units are case-insensitive: `trip generator "G1"` is `TRIP GENERATOR "G1"`.
- A name or path is in double quotes and is case-sensitive. Inside the quotes `\"` is a double quote and `\\` is a
  backslash; no other escape exists.
- A number is digits and an optional decimal part (`12`, `90.5`). There is no exponent form and no thousands separator.
  A minus sign is an operator: `-12 MVAR` is the negation of a literal and is read as one number.
- Units are `MW`, `MVAR`, `MVA`, `PU`, `KV`, `HZ`, `MS`, `S` and `DEG`. A number may stand without a unit (a count or a
  factor).
- Punctuation is `+ - * / ( ) , = < > <= >= !=`.
- A value name (for `LET`, a loop variable, a procedure or a parameter) is a letter followed by letters, digits and
  underscores. It is case-sensitive and may not be a keyword: the verbs, `END`, `ELSE`, `WHERE`, `AND`, `OR`, `NOT`, the
  nouns, the readings (including the single letters `P`, `Q` and `V`), the engine names and the units (including `S`).
- The canonical form of a statement is upper-case keywords, single spaces, numbers without trailing zeros; a block is
  indented by two spaces per level and closed by `END`. The run record and the console's recording use it.

## Statements

| Statement | Effect |
|---|---|
| `GRAMMAR 1` | Optional first statement. Any other version number is refused. `GRAMMAR 1 WITH STUDIES` turns on the STUDIES extension. |
| `LOAD CASE "path" [FREQUENCY n HZ]` | Loads a case and resets the session (solved state, engine, clock and scheduled events; named values and procedures stay). `FREQUENCY` sets the nominal frequency of a MATPOWER file, which carries none (Core assumes 50 Hz without it); it is refused for other formats. Relative paths are taken from the base folder. |
| `SOLVE POWERFLOW` | Solves the plant as the script has left it, with the Core steady-state solver and its default options, and keeps the result as the solved state. A solve that does not converge is an error and the solved state stays as it was. |
| `TRIP GENERATOR\|LINE\|LOAD name` | Takes an element out of service. A tripped load keeps its set-point for `CLOSE`. `name` is a quoted name or a value that holds one. |
| `CLOSE GENERATOR\|LINE\|LOAD name` | Puts a tripped element back. |
| `SET GENERATOR name P\|Q\|V expression` | Sets a generator's active power (`MW`), reactive power (`MVAR`) or voltage set-point (`PU`, or `KV` on a bus with a base voltage). |
| `SET LOAD name P\|Q expression` | Sets a load's active power (`MW`, not negative) or reactive power (`MVAR`). |
| `FAULT BUS name` | A bolted three-phase fault at a bus. RMS and EMT engines only. |
| `FAULT BUS name TYPE [WITH R n PU X n PU]` | `TYPE` is `THREE_PHASE`, `SLG`, `LL` or `LLG`: a fault of that type at the bus, bolted or through the fault impedance (pu on the system base). RMS SUBTRANSIENT and GOVERNED only. |
| `CLEAR FAULT BUS name` | Clears it. |
| `REPORT BUSES` | Voltage magnitude and angle and net injection at every bus. |
| `REPORT BRANCHES` | From-end and to-end flows, loss and loading of every branch. |
| `REPORT ELEMENTS` | Every generator, load, line and bus by name, with its set-points and whether it is in service. Needs no solve. |
| `REPORT SIM` | The selected engine's script time and its state. |
| `EXPORT RESULT "file"` | Writes the solved state as the Core solve export (`gridsim-solve-export/1`) with an empty metadata block (no time, host or timing), UTF-8, `\n` line ends. An existing file with identical bytes is left alone; one with other bytes is an error. |
| `SELECT ENGINE kind [model] [STEP n MS\|S] [WITH key value ...]` | Selects the stepping engine. `RMS`, `EMT`, `FREQUENCY` and `PROTECTION` require their model word. Resets the clock to zero and drops scheduled events. |
| `STEP SIM expression` | Runs the given simulated time as whole integration steps. |
| `AT expression statement` | Schedules a `TRIP`, `CLOSE`, `SET`, `FAULT` or `CLEAR FAULT` at the script time given. |
| `LET name = expression` | A new named value in the current scope. |
| `SET name = expression` | A new value for a name that exists, in the unit it has. |
| `PRINT expression` | Shows a value. |
| `IF condition ... [ELSE ...] END` | Runs one of two bodies. |
| `FOR EACH noun name [WHERE condition] ... END` | Runs the body once for each element of the collection that satisfies the condition. |
| `PROC name[(type name, ...)] ... END` | Defines a procedure. |
| `CALL name[(argument, ...)]` | Runs a procedure. |

## Names

Names are fixed when the case is loaded and do not change when an element trips. A generator is its model name, or
`G<bus>`; a load is any bus with demand, named by the bus name, or `L<bus>`; a line is any branch, transformers
included, named by its model name, or `<from>-<to>`; a bus is its model name, or its number as text. A name met a second
time gets `#2`, then `#3`, in model order.

## Units by position

| Position | Accepted units |
|---|---|
| `LOAD CASE ... FREQUENCY` | `HZ`, from 10 to 100 |
| `SET ... P` | `MW` |
| `SET ... Q` | `MVAR` |
| `SET GENERATOR ... V` | `PU` (0.5 to 1.5) or `KV` |
| `STEP SIM`, `AT`, the `STEP` of `SELECT ENGINE` | `MS` or `S`; a whole number of microseconds |

A value in another unit is refused at validation, at the value's line and column. `MVA` and `DEG` are in the type
system; `DEG` is the unit of the bus angle reading and of the `SLIP` setting, and no grammar 1 statement takes `MVA`.

## Arithmetic

| Operation | Allowed when | Result |
|---|---|---|
| `a + b`, `a - b` | `a` and `b` have the same unit, or both are plain numbers, or both are times (`MS` and `S` mix; the result has the unit of `a`) | that unit |
| `a * b` | one side is a plain number | the unit of the other |
| `a / b` | `b` is a plain number; or `a` and `b` have the same unit (or both are times) | the unit of `a`; a plain number |
| `-a` | always | the unit of `a` |
| `ABS(a)`, `MIN(a, b)`, `MAX(a, b)` | `MIN` and `MAX` take the same unit twice | that unit |

`5 MW + 3 MVAR` is refused (`unit mismatch: cannot add MVAR to MW`), and so are `2 MW * 3 MW` and `2 / 3 MW`. Arithmetic
is decimal, so `3 * 20 MS` is exactly 60 000 microseconds. Division by zero and a result outside the range of a
decimal are execution errors at the operator.

## Readings

| Reading | Unit | Value |
|---|---|---|
| `P OF GENERATOR n`, `Q OF GENERATOR n` | `MW`, `MVAR` | The set-point; 0 when the generator is tripped. |
| `V OF GENERATOR n` | `PU` | The voltage set-point. |
| `P OF LOAD n`, `Q OF LOAD n` | `MW`, `MVAR` | The demand now (0 when tripped). |
| `VM OF BUS n`, `VA OF BUS n` | `PU`, `DEG` | Voltage magnitude and angle of the solved state. |
| `PFROM OF LINE n`, `QFROM OF LINE n`, `LOSS OF LINE n` | `MW`, `MVAR`, `MW` | From-end flows and loss of the solved state. |
| `LOADING OF LINE n` | `PU` | Loading as a fraction of the rating (1 is 100 %). |
| `TIME` | `MS` | The script clock. |
| `FREQUENCY` | `HZ` | The frequency at the end of the last step of the live, frequency or protection engine. An error before the first step. |
| `LOSSES` | `MW` | Real-power losses of the solved state. |
| `GENERATION`, `DEMAND` | `MW` | Sum of the in-service set-points; sum of the demand. |

The solved state a reading uses is the last `SOLVE POWERFLOW`, which must be current, or under `LIVE` the live network as
of the last step. A reading is a decimal with 15 significant digits.

## Conditions and size limits

A condition compares two expressions with `=`, `!=`, `<`, `<=`, `>` or `>=` (same unit on both sides; `TIME >= 0.1 S`
works because both are times), or tests a status: `GENERATOR n IS TRIPPED`, `LINE n IS IN SERVICE`, `LOAD n IS
TRIPPED`. Conditions combine with `NOT`, `AND` and `OR` (in that order of binding) and brackets.

Brackets, minus signs, `NOT` and the arguments of `ABS`, `MIN` and `MAX` nest at most 64 deep inside one another, and one
expression or condition is at most 256 operations deep (a chain `a + b + c` is two deep). A deeper one is a syntax
error at the token that goes past the limit.

## Blocks, scopes and procedures

- `IF`, `FOR EACH` and `PROC` open a block that ends at `END`; `IF` may have an `ELSE` body. Blocks nest to a depth of 8.
  `LOAD CASE`, `SELECT ENGINE`, `GRAMMAR` and `PROC` may not sit inside a block.
- A block is one statement: checked whole before it runs (units, scopes, literal names, the verb and the engine); if any
  statement in it fails at run time the session returns to the state before the block.
- `FOR EACH noun name [WHERE condition]` runs in model order over `GENERATOR`, `LINE`, `LOAD` or `BUS`. The collection is
  fixed when the loop starts; `WHERE` is evaluated for each element at its turn, against the state then.
- `LET` makes a value in the current scope (the session at the top level, otherwise the block). The name may not already
  name a value in scope. `SET name = ...` changes the value that exists, in whatever scope holds it, and keeps its unit. A
  value made inside a block ends with it; a loop variable ends with its iteration. A value holds a number or a quantity;
  a model element is held only by a loop variable or a procedure parameter.
- `PROC name(type name, ...)`: parameter types `GENERATOR`, `LINE`, `LOAD`, `BUS` or a unit. `CALL` passes one argument
  per parameter: a quoted name or a value that holds one, or an expression of the unit. A body sees its parameters and
  the session's named values as they are when it is called, not the caller's loop variables or locals. A procedure is
  defined once, checked when defined and again against the arguments at each call. A body may call a procedure defined
  later; no procedure may call itself, directly or through others (a script with a cycle is refused whole at the `CALL`
  that closes it; in the console, the definition that would close it is refused).

## The STUDIES extension

A script whose first statement is `GRAMMAR 1 WITH STUDIES` can run studies on the plant as it stands (after its `TRIP`,
`CLOSE` and `SET` edits) and read their results by name. Without that header nothing changes: `STUDY` is an unknown verb,
the words below are free names, and the run record is grammar 1's.

| Statement | Core entry point, as the CLI calls it | Readings |
|---|---|---|
| `STUDY CONTINGENCY AS a` | `nminus1`: every in-service branch out in turn, netted against the base case; per-bus voltage limits and rating A | `VIOLATIONS OF STUDY a` (outages that fail: with violations, islanded or not solved; a plain number), `WORST LOADING OF STUDY a` (largest post-outage loading of a solved outage, `PU` of rating A) |
| `STUDY SHORTCIRCUIT BUS "5" AS s` | `iec60909 --bus 5`: three-phase, maximum, tb 0.10 s, Tk 1.0 s, Method B, f0 the case's | `IK OF BUS "5" IN STUDY s` (Ik'', `KA`) |
| `STUDY OPF AS o` | `acopf-full`: the interior point, 150 iterations | `OBJECTIVE OF STUDY o` (cost per hour, a plain number), `P OF GENERATOR "G1" IN STUDY o` (`MW`) |
| `STUDY SCOPF AS c` | `scopf`: the DC preventive SCOPF over every branch outage, rating A, the fuel-type costs, constraint generation, 50 rounds | `OBJECTIVE OF STUDY c` (total cost per hour), `SECURED OF STUDY c` (outages secured); plain numbers |
| `STUDY RMS DYNAMICS "case.dyr" FAULT BUS "4" AT 0.1 S CLEAR AT 0.15 S FOR 3 S AS r` | `dynamics-study`: a bolted fault at the bus, cleared in place | `STABLE OF STUDY r` (1 or 0), `FINAL FREQUENCY OF STUDY r` (`HZ`, the reference machine at the end), `MIN VOLTAGE OF BUS "4" IN STUDY r` (`PU`, the least over the run) |
| `STUDY CCT DYNAMICS "case.dyr" FAULT BUS "4" AT 0.1 S FOR 3 S AS c` | `dynamics-study`: the critical clearing time of that fault, searched up to 1.0 s | `CCT OF STUDY c` (`S`, the longest clearing time found stable) |

- `REPORT STUDY a` prints a study's values. A study name may be run again; the readings then see the latest run. A study
  that has no answer (a base case or an OPF that does not converge) is an execution error and keeps nothing.
- `KA` is the unit of the `IK` reading only: no number can be written in it, but an `IK` reading can be stored, compared
  with another and divided by another.
- In such a script `STUDY`, `STUDIES`, `CONTINGENCY`, `SHORTCIRCUIT`, `OPF`, `AS`, `VIOLATIONS`, `WORST`, `OBJECTIVE`, `IK`
  and `KA` are keywords. `SCOPF`, `SECURED`, `CCT`, `DYNAMICS`, `STABLE`, `FINAL` and `VOLTAGE` are read as such only in
  place, so they can still name a value.
- `STUDY RMS` and `STUDY CCT` need a PSS/E `.raw` case and its DYR file. The case is read again from its file, checked
  against the SHA-256 `LOAD CASE` recorded, and parsed as the verb parses it; when the script has edited the plant, the
  plant as edited takes its place. The settings are fixed: initialisation 1e-8 pu and 100 iterations with unmodelled
  records refused, step 5 ms, slip limit 2 pi rad, angle spread 180 degrees, the first in-service machine as angle
  reference; CCT 18 halvings and 16 scan steps. The DYR file is recorded as an input.
- The run record gains `grammarExtensions: ["STUDIES"]` and a `studies` array (each value in round-trip text) only when
  the header is there; `grammarVersion` stays `1`. The console reads grammar 1.

## The grammar 1 compatibility promise

Grammar 1 is frozen for all of 2.x. A script that runs under it computes the same results, prints the same text and
writes the same record members in every later 2.x release, unless a bug in Core itself is fixed (Core's numerical
changes are announced in the changelog and move the results of the CLI verbs equally).

What is frozen:

- the statements, their word order and their canonical form, the units and the unit rules of every position, the
  arithmetic rules and the reading table, the naming rule for elements, and the order in which collections are visited;
- the meaning of each engine as named (`LIVE`, `FREQUENCY LUMPED`, `PROTECTION FREQUENCY`, `RMS CLASSICAL`,
  `RMS SUBTRANSIENT`, `RMS GOVERNED`, `EMT SINGLE_PHASE`, `EMT THREE_PHASE`), with their defaults and the event-landing
  rules of chapter 6;
- the words reserved in grammar 1 (the verbs, keywords, nouns, readings, units and the model words);
- the existing members and meanings of the run record (`gridsim-script-run/1`).

How additions stay additive:

- A new capability is a new statement, a new model word after an existing engine name, a new `WITH` setting, a new
  reading or a new unit, never a changed meaning for an existing form. Engines that could have more than one model
  require their model word, so a bare engine name is never a statement whose meaning can drift.
- A statement grammar 1 refuses (an unknown verb, model word or setting) may become accepted later; a statement grammar 1
  accepts is never refused later and never computes differently.
- A new keyword is recognised only where a keyword is expected, so a value name that works keeps working.
- The run record gains members and never loses or changes one. A new engine setting appears in `engines[].settings`
  only when the script sets it or the engine has it, and the defaults of existing settings do not change.
- Something that cannot be added without changing existing results gets a new model word, not a change to the old one.

The STUDIES header was refused by grammar 1 ("unexpected WITH"), so accepting it keeps the promise; `GRAMMAR 2` is
still refused.

## The command line

```text
gridsim-script run FILE.gss [--base-dir DIR] [--confine] [--record RUN.json]
gridsim-script check FILE.gss
gridsim-script [repl] [--base-dir DIR] [--confine] [--record-dir DIR]
gridsim-script --version | --help
```

| Command | What it does |
|---|---|
| `run` | Runs a file. The base folder is `--base-dir`, or the script's folder. `--record` writes the run record (over an existing file). |
| `check` | Parses the file and checks its procedures without running anything. Exit 0 or 1. |
| `repl` (or no command) | The console. The base folder is `--base-dir`, or the current folder; the recording goes to `--record-dir`, default `gridsim-sessions` under the base folder. |
| `--version` | `gridsim-script <version>, grammar 1`. |
| `--confine` | Every path a statement names must lie inside the base folder; network, device and linked paths are refused. |

Exit codes: 0 ok, 1 script refused, 2 usage or file error, 78 telemetry guard. A model `LOAD CASE` reads is checked
against the installed licence as the `gridsim` command line checks one.

## Limits

- The whole-horizon engines are re-run from t = 0 at every step; a long EMT run at a fine step, stepped in many small
  pieces, repeats work quadratically.
- `RMS CLASSICAL` is the classical model (constant EMF behind 0.30 pu transient reactance by default, one fault window).
  The dynamic models read `gridsim-dynamics/2` JSON only, integrate no converter plant and take no line, load or
  generator events.
- The EMT engines have fault switches only; line and equipment edits belong before `SELECT ENGINE`. The three-phase
  engine is a positive-sequence build with optional zero-sequence mutuals and one probe bus.
- `FREQUENCY LUMPED` and `PROTECTION FREQUENCY` solve no network, so they carry no voltages or flows.
- A named value holds a number or a quantity; there are no text values, lists or user-defined types.
- `gridsim-script` has no role gate: it runs with the rights of the user who starts it. Run a script from someone else
  with `--confine`.
