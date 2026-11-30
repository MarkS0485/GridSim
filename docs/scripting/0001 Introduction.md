# 1. Introduction

GridSim's scripting engine runs a power-system session from text. It loads a case, edits it, solves it, steps one of
eight dynamic models through time, runs contingency, short-circuit, OPF and dynamic studies, prints readings and
exports results, all in a language with units, loops, decisions and procedures. The same engine serves a script file,
an interactive console and the console panels of the desktop and web apps, and every run leaves a record that lets
anyone check later that the same script, on the same model and build, gave the same answer to the bit.

## What it gives you

- **One statement per action.** `TRIP LINE "4-5"`, `SOLVE POWERFLOW`, `STEP SIM 500 MS`. A script reads like the
  log of a study, and the console is the same language typed a line at a time.
- **Units that are types.** `SET LOAD "L5" P 90 MVAR` is refused before anything runs, at the line and column of the
  value: the active power of a load takes `MW`. Arithmetic keeps its units: `5 MW + 3 MVAR` is refused, `3 * 20 MS` is
  exactly 60 ms.
- **Loops and decisions over the case.** `FOR EACH LINE ln WHERE LOADING OF LINE ln > 0.6 PU`, `IF VM OF BUS "5" <
  0.95 PU`, named values (`LET`) and procedures (`PROC`, `CALL`). Every script terminates: there is no `WHILE`, no
  recursion and no unbounded loop.
- **Studies by name.** With `GRAMMAR 1 WITH STUDIES` a script runs N-1 contingency, IEC 60909 short circuit, AC OPF,
  DC SCOPF and PSS/E-data RMS studies and reads their results (`WORST LOADING OF STUDY n1`). The numbers are the CLI
  verbs' own: the same Core code runs.
- **Eight stepping models.** The live simulation, a lumped frequency swing, the protection bundle of a case, RMS
  classical, subtransient and governed multi-machine runs, and single-phase and three-phase EMT.
- **A record of every run.** The run record (`gridsim-script-run/1`) names the GridSim version, the grammar version,
  the SHA-256 of the script, of its canonical form and of the model, every statement, decision, loop, event and step,
  and the SHA-256 of everything printed or exported. It holds no clock reading, host name or absolute path, so two runs
  of the same script on the same model and build give the same record, byte for byte.
- **Recorded sessions.** An interactive session is saved as a `.gss` file as you type; a refused line is kept as a
  comment so the line numbers hold. Run the file and you reach the same session.
- **A frozen grammar.** Grammar 1 is frozen for all of 2.x: a script that runs today computes the same results, prints
  the same text and writes the same record members in every later 2.x release (chapter 13 states the promise).

## Three ways in

| Route | What it is | Chapter |
|---|---|---|
| A `.gss` script | `gridsim-script run study.gss`: a file of statements, run start to finish, with a run record. | 2, 3, 9 |
| The console | `gridsim-script` with no arguments, or **File > Script console...** in the desktop app, or `/console` in the web app: the same language, a line at a time, recorded as you go. | 8 |
| Python | `gridsim.ModelSession` opens a case over `gridsim rpc --protocol 2`; reading an attribute asks the host, assigning one edits the case; `gridsim.psspy` maps a listed subset of psspy calls onto it. | 4, 7 |

The scripting language and the Python object model are two views of one design. Both edit an immutable model by
replacing records, both refuse an edit that would make the case invalid and leave it unchanged, and both ask the same
Core entry points for every number. A script is the better tool when the study should be readable by someone who does
not program and its record should prove what ran; Python is the better tool when the study needs data structures,
files or libraries the language does not have.

## How it is built

The engine is the library `GridSim.Scripting`, which references `GridSim.Core` only. `gridsim-script`
(`GridSim.Scripting.Console`) is a thin executable over it; the desktop app and the web app host the same library, so
the same lines give the same recording and the same run record, byte for byte, in all three. The library reads Core and
changes nothing in it that an existing caller can see. The Python package is `python/gridsim` in the repository,
standard library only.

Like every GridSim program, `gridsim-script` runs the telemetry guard before anything else and exits with code 78 if it
refuses ([technical ch. 35, section Telemetry](<../technical/0035 Deployment and security.md#telemetry>)). It sends
nothing anywhere.

## Where to read more

- The user manual's [ch. 35, Scripting](<../manual/0035 Scripting.md>) is the one-page summary of this guide.
- [Technical ch. 41](<../technical/0041 Scripting object model and API.md>) is the design of the object model, rpc
  protocol level 2, the Python layer and the STUDIES extension, with how each was verified.
- [Manual ch. 19, section Python](<../manual/0019 CLI reference.md#python>) is the reference for the Python package
  and the full psspy table.
