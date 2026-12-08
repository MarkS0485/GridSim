# 35. Scripting

`gridsim-script` runs GridSim from a text script, one statement per line, the way a person would type it at a console:
load a case, solve it, trip a generator, step a simulation, run a study, report, export. The language has loops over
the elements of a case (`FOR EACH`), decisions (`IF`), named values with unit-checked arithmetic (`LET`) and named
procedures (`PROC`, `CALL`); five engines with eight models can be stepped. Every interactive session is saved as a
`.gss` file, so anything done by hand can be run again byte for byte, and every run leaves a record (JSON) naming the
GridSim version, the grammar version, the SHA-256 of the script and of the model, every decision and loop, and the
SHA-256 of every output. Python programs reach the same engine through `gridsim.ModelSession` and `gridsim.psspy`.

**The full description is [The GridSim Scripting Guide](<../scripting/0000 Contents.md>).** This chapter is its
summary; each section below points to the chapter that covers it.

## Before you start

`gridsim-script` is built from the source tree: `dotnet build src/GridSim.Scripting.Console -c Release` gives
`src/GridSim.Scripting.Console/bin/Release/net10.0/gridsim-script`. The desktop app's **File > Script console...** runs
the same engine. See [Scripting Guide ch. 2, Getting started](<../scripting/0002 Getting started.md>).

## Worked example

`docs/_captures/scripting/outage.gss` loses generator `G2` of case9 100 ms into a live run:

```text
gridsim-script run docs/_captures/scripting/outage.gss --base-dir . --record results/outage.run.json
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

The exit code is 0 when every statement ran, 1 when a statement was refused (the message names its line and column),
and 2 for a usage or file error. Like every GridSim app, `gridsim-script` runs the telemetry guard before anything else
and exits with code 78 if it refuses (see [technical ch. 35, section Telemetry](<../technical/0035 Deployment and security.md#telemetry>)).

### Loops, decisions, values and procedures

`layers.gss` lists the lines above a loading limit and sheds load by a procedure when a voltage is low.
[Scripting Guide ch. 9](<../scripting/0009 Worked examples.md>) has it and seven more scripts, each with its output.

### Another engine

`engines.gss` (RMS) and `emt3.gss` (three-phase EMT) step the dynamic engines; see
[Scripting Guide ch. 6, Engines and stepping](<../scripting/0006 Engines and stepping.md>).

## Reading the output

What each line means, and the run record (`gridsim-script-run/1`) member by member:
[Scripting Guide ch. 5, Recorded scripts and replay](<../scripting/0005 Recorded scripts and replay.md>).

## Grammar 1

Grammar 1 is the language described in [Scripting Guide ch. 3, The language](<../scripting/0003 The language.md>) and,
in full, [ch. 13, Reference](<../scripting/0013 Reference.md>). A script may open with `GRAMMAR 1`; any other number is
refused. Every script terminates: there is no `WHILE`, no unbounded loop, no recursion, and no clock, random number,
file or network access beyond the named verbs.

### Lexical rules

See [Scripting Guide ch. 13, Lexical rules](<../scripting/0013 Reference.md#lexical-rules>).

### Statements

See [Scripting Guide ch. 13, Statements](<../scripting/0013 Reference.md#statements>).

### Names

A generator is its model name or `G<bus>`, a load the bus name or `L<bus>`, a line its model name or `<from>-<to>`, a
bus its model name or its number as text; a repeat gets `#2`, `#3`. See
[Scripting Guide ch. 13, Names](<../scripting/0013 Reference.md#names>).

### Units and arithmetic

A unit is a type; each position accepts the units of one quantity. See
[Scripting Guide ch. 13, Units by position](<../scripting/0013 Reference.md#units-by-position>) and
[Arithmetic](<../scripting/0013 Reference.md#arithmetic>).

### Readings

See [Scripting Guide ch. 13, Readings](<../scripting/0013 Reference.md#readings>).

### Conditions

See [Scripting Guide ch. 13, Conditions and size limits](<../scripting/0013 Reference.md#conditions-and-size-limits>).

### Blocks

`IF`, `FOR EACH` and `PROC` open a block closed by `END`; a block is checked whole and runs as one statement. See
[Scripting Guide ch. 13, Blocks, scopes and procedures](<../scripting/0013 Reference.md#blocks-scopes-and-procedures>).

### Named values and scopes

`LET` makes a value in the current scope; `SET name = ...` changes one and keeps its unit. Same section of ch. 13.

### Procedures

`PROC` defines a procedure once; no procedure may call itself, directly or through others. Same section of ch. 13.

### Engines

`STATIC`, `LIVE`, `FREQUENCY LUMPED`, `PROTECTION FREQUENCY`, `RMS CLASSICAL`, `RMS SUBTRANSIENT`, `RMS GOVERNED`,
`EMT SINGLE_PHASE` and `EMT THREE_PHASE`. See [Scripting Guide ch. 6](<../scripting/0006 Engines and stepping.md>).

### Stepping

The whole-horizon engines are stepped by deterministic re-run, so stepping 100 ms ten times, or 1 s once, gives the
same numbers at 1 s. See [Scripting Guide ch. 6, Stepping](<../scripting/0006 Engines and stepping.md#stepping>).

### Reports and the solved state

See [Scripting Guide ch. 6, Reports under an engine](<../scripting/0006 Engines and stepping.md#reports-under-an-engine>).

### Grammar 1 compatibility promise

Grammar 1 is frozen for all of 2.x: a script that runs under it computes the same results, prints the same text and
writes the same record members in every later 2.x release, unless a bug in Core itself is fixed. The full promise is
[Scripting Guide ch. 13, The grammar 1 compatibility promise](<../scripting/0013 Reference.md#the-grammar-1-compatibility-promise>).

### The STUDIES extension

A script whose first statement is `GRAMMAR 1 WITH STUDIES` runs N-1 contingency, IEC 60909 short circuit, AC OPF, DC
SCOPF and PSS/E-data RMS and CCT studies on the plant as it stands and reads their results by name. See
[Scripting Guide ch. 13, The STUDIES extension](<../scripting/0013 Reference.md#the-studies-extension>); Python programs
reach the same studies through `gridsim.ModelSession` and `psspy` ([ch. 19](<0019 CLI reference.md#python>)).

### Stages and failure

Syntax, then procedures, then validation and execution per statement; a refusal leaves the session exactly as it was.
See [Scripting Guide ch. 12, Errors](<../scripting/0012 Errors.md>).

### The console

`gridsim-script` with no arguments (or `repl`) opens an interactive session, recorded as `session-<UTC time>.gss`.
See [Scripting Guide ch. 8, The scripting console](<../scripting/0008 The scripting console.md>).

### The console panels

The desktop app (**File > Script console...**) and the web app (`/console`) host the same console, with the web host's
role gate and limits. See [Scripting Guide ch. 8](<../scripting/0008 The scripting console.md>),
[ch. 8](<0008 The desktop app.md>) and [ch. 9](<0009 The web app and REST and WebSocket API.md>).

## Variations

Batch studies, parameter sweeps and reports: [Scripting Guide ch. 10, Automation recipes](<../scripting/0010 Automation recipes.md>).

## Pitfalls

See [Scripting Guide ch. 12, Pitfalls](<../scripting/0012 Errors.md#pitfalls>).

## Limits

See [Scripting Guide ch. 13, Limits](<../scripting/0013 Reference.md#limits>).

## See also

- [The GridSim Scripting Guide](<../scripting/0000 Contents.md>).
- [Technical ch. 41, Scripting object model and API](<../technical/0041 Scripting object model and API.md>).
- Chapter 2, loading networks; chapter 5, running power flows; chapter 14, frequency studies; chapter 31, exports and
  formats (the solve export that `EXPORT RESULT` writes).
