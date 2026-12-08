# The GridSim Scripting Guide

GridSim can be driven from a script as well as from a command line or a window. A `.gss` script is a list of the
things a person would do at a console: load a case, solve it, trip a line, step a simulation, run a contingency study,
print a value, export a result. Every interactive session is saved as a script, so anything done by hand can be run
again byte for byte, and every run leaves a record that names the build, the script, the model and the SHA-256 of
every output. Python programs reach the same engine through an object model over `gridsim rpc`, with a psspy-style
layer for code written against PSS/E's API. Nothing is computed twice: a script, a Python program and the command
line ask the same Core entry points, and the numbers come back as the bits GridSim computed.

Every listing in this guide was run, and the output shown is what it printed. Chapter 2 says which build each part
needs. Where GridSim's evidence comes from and where it stops is on one page,
[How GridSim is verified](../validation/how-gridsim-is-verified.md).

## I. Starting

| Ch | Chapter | What it covers |
|---|---|---|
| 1 | [Introduction](<0001 Introduction.md>) | What the scripting engine is, what it gives you, and the three ways in: `.gss` scripts, the console, Python. |
| 2 | [Getting started](<0002 Getting started.md>) | Getting `gridsim-script`, the first script, running it, keeping its run record. |

## II. The language and the model

| Ch | Chapter | What it covers |
|---|---|---|
| 3 | [The language](<0003 The language.md>) | Grammar 1 in practice: statements, names, units, readings, loops, decisions, values, procedures, studies. |
| 4 | [The object model](<0004 The object model.md>) | `CaseEditor` in Core: element kinds, keys, attributes, edits, adds and deletes, and protocol level 2 of `gridsim rpc`. |
| 5 | [Recorded scripts and replay](<0005 Recorded scripts and replay.md>) | The session recording, the run record and its members, re-running a session, comparing two runs. |
| 6 | [Engines and stepping](<0006 Engines and stepping.md>) | The eight stepping models, their settings, events, and how a whole-horizon engine is stepped by re-run. |
| 7 | [Python sessions and psspy](<0007 Python sessions and psspy.md>) | `ModelSession`, `Case` and `LoadFlowResult`, and the psspy-style subset with its return codes. |
| 8 | [The scripting console](<0008 The scripting console.md>) | `gridsim-script repl`, the console in the desktop app and in the web app, and what each host allows. |

## III. Using it

| Ch | Chapter | What it covers |
|---|---|---|
| 9 | [Worked examples](<0009 Worked examples.md>) | Eight scripts on the bundled cases, each with the output it printed. |
| 10 | [Automation recipes](<0010 Automation recipes.md>) | Batch studies, parameter sweeps, reports, and driving `gridsim-script` from Python or PowerShell. |
| 11 | [Determinism and evidence](<0011 Determinism and evidence.md>) | What the hashes in a run record prove, re-running a result later, and comparing builds. |
| 12 | [Errors](<0012 Errors.md>) | The three stages, what each refusal looks like, exit codes, and how a session is left after a failure. |

## IV. Reference

| Ch | Chapter | What it covers |
|---|---|---|
| 13 | [Reference](<0013 Reference.md>) | Grammar 1 in full, the STUDIES extension, the compatibility promise, the run record, the command line and the hosting hooks. |
