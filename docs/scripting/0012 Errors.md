# 12. Errors

A script either runs every statement or stops at the first one it cannot run, says where and why, and leaves the
session exactly as it was before that statement. This chapter shows the three stages a script passes through, what a
refusal looks like at each, and the exit codes. Every message below is real output of `gridsim-script` 2.1.175 on case9.

## Three stages

1. **Syntax.** The whole text is parsed first. A syntax error anywhere refuses the script and nothing runs.
2. **Procedures.** The procedures are checked: each defined once, no call cycle.
3. **Per statement: validation, then execution.** Each top-level statement is checked as a whole (a case is loaded,
   every literal name exists, the verb, noun and engine go together, every unit fits, every named value exists) and
   then executed, each simple statement inside it checked against the state it runs in (ranges, whole multiples of
   the step, events in the past).

An error names the file, line and column, the stage (`syntax`, `validation` or `execution`) and the reason, and stops
the script. The session is left exactly as it was before the failing top-level statement: the plant, the solved state,
the engine and its internal state, the clock, the scheduled events, the named values and the run log. The statement's
output is discarded.

## What each looks like

A unit that does not fit (`refused.gss`, chapter 9 runs the rest):

```text
loaded "case9": 9 buses, 9 branches, 3 generators, 3 loads, base 100 MVA, 60 Hz, sha256 db4af3785d6a
power flow converged in 4 iterations, largest mismatch 1.640E-014 pu, losses 4.6410 MW, solver sparse-newton
refused.gss:4:17: validation error: unit mismatch: expected MW, got MVAR
```

An expression left open (`PRINT VM OF BUS "5" +`): nothing runs, not even the `LOAD CASE` before it:

```text
syntax.gss:4:22: syntax error: expected a value (a number with its unit, a name, a reading), found end of line
```

A name the case does not have:

```text
noname.gss:3:16: validation error: no generator named "G7" in case "case9"; REPORT ELEMENTS lists the names
```

A report after an edit, before a new solve:

```text
stale.gss:5:1: execution error: the solved state is out of date: the model was edited after the last solve; run SOLVE POWERFLOW again
```

A power flow that does not converge (2000 MW at bus 5):

```text
diverge.gss:4:1: execution error: the power flow did not converge (MaxIterations, largest mismatch 1.641E+001 pu after 30 iterations); the solved state is unchanged
```

An export over a file with other content:

```text
overwrite.gss:5:15: execution error: "results/case9-base.json" already exists with different content; a script never overwrites a file (remove it first)
```

A path outside the base folder under `--confine`:

```text
studies.gss:3:11: execution error: LOAD CASE "../data/matpower/lib/case9.m" is refused: it is outside the base folder; this session is confined to its base folder
```

A grammar this build does not implement:

```text
g2.gss:1:9: syntax error: this build implements grammar 1, the script asks for grammar 2
```

A study with no answer (`STUDY SHORTCIRCUIT` on the MATPOWER case14, whose buses carry no base voltage):

```text
studies.gss:5:1: execution error: STUDY SHORTCIRCUIT: fault bus 5 has no base kV; IEC 60909 needs a nominal voltage.
```

In the console the same refusal reads `refused: line 5, column 17: validation error: ...` and the session goes on.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | Every statement ran (for `check`: syntax and procedures ok). |
| 1 | A statement was refused, at any stage. |
| 2 | A usage or file error: no file given, an unknown option, a script file that cannot be read. |
| 78 | The telemetry guard refused to start ([technical ch. 35, section Telemetry](<../technical/0035 Deployment and security.md#telemetry>)). |

A usage error prints the usage and exits 2:

```text
usage:
  gridsim-script run FILE.gss [--base-dir DIR] [--confine] [--record RUN.json]
  gridsim-script check FILE.gss
  gridsim-script [repl] [--base-dir DIR] [--confine] [--record-dir DIR]
  gridsim-script --version | --help
  --confine: refuse any path a statement names outside the base folder (and network, device and linked paths)
exit codes: 0 ok, 1 script refused, 2 usage or file error, 78 telemetry guard
```

A missing script file:

```text
error: Could not find file 'W:\Claude\scratch\guides-run\base\scripts\nope.gss'.
```

## The run record of a failed run

A run that stops still writes its record when `--record` is given: `result.status` is `error`, with the line, column,
phase and message, and `statements` lists what ran before the failure. Compare records of failed runs as of any other:
the same script on the same model fails at the same place with the same message.

## Pitfalls

- A MATPOWER file without `FREQUENCY` is a 50 Hz case: Core assumes 50 Hz for a file that carries no frequency.
- `REPORT BUSES` after an edit and before a new `SOLVE POWERFLOW` is refused under `STATIC`: the old numbers are not
  shown as current.
- A `SOLVE POWERFLOW` that does not converge keeps the trips that led to it; `CLOSE` the element or `SET` a smaller load
  and solve again. Under `LIVE` a step whose network solve does not converge fails the same way.
- Paths start at the base folder (the script's folder for `run`), not the shell's current folder.
- `P`, `Q`, `V` and `S` are keywords and cannot name a value.
- With the live engine's asset fleet running, a generator trip or close is refused; select `LIVE WITH ASSETS OFF` to
  trip generators of a case that carries authored assets.
- Expressions nest at most 64 deep and one expression is at most 256 operations deep; a deeper one is a syntax error at
  the token that goes past the limit. Split it with `LET`.
