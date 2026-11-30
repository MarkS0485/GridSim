# 5. Recorded scripts and replay

Two files come out of scripting: the **recording**, a `.gss` file of what was typed at a console, and the **run
record**, a JSON document of what a run did. A recording run as a script reaches the same session; a run record says
exactly which script, model and build produced which outputs. This chapter shows both, with a real session.

## A recorded console session

The console records every line as it is entered. A session on case9, typed at `gss> ` (here fed from a file so the
listing is exact; chapter 8 covers the console):

```text
gridsim-script repl --base-dir . --record-dir sessions
```

```text
gridsim-script 2.1.175, grammar 1; recording to W:\Claude\scratch\guides-run\base\sessions\session-20261129-205154.gss
type statements, 'help' for the verbs, 'exit' to finish
gss> loaded "case9": 9 buses, 9 branches, 3 generators, 3 loads, base 100 MVA, 60 Hz, sha256 db4af3785d6a
gss> power flow converged in 4 iterations, largest mismatch 1.640E-014 pu, losses 4.6410 MW, solver sparse-newton
gss> refused: line 5, column 17: validation error: unit mismatch: expected MW, got MVAR
gss> gss> power flow converged in 4 iterations, largest mismatch 3.626E-012 pu, losses 9.4914 MW, solver sparse-newton
gss> VM OF BUS "5" = 0.96386671746317 PU
gss> ...> ...> P OF GENERATOR g = 72.3 MW
P OF GENERATOR g = 163 MW
P OF GENERATOR g = 85 MW
gss> verbs: GRAMMAR, LOAD, SOLVE, TRIP, CLOSE, SET, REPORT, EXPORT, SELECT, STEP, AT, FAULT, CLEAR, FOR, IF, LET, PROC, CALL, PRINT; FOR, IF and PROC open a block closed by END; see the manual chapter "Scripting"
gss> session recorded: W:\Claude\scratch\guides-run\base\sessions\session-20261129-205154.gss
run record: W:\Claude\scratch\guides-run\base\sessions\session-20261129-205154.run.json
```

The lines typed were `LOAD CASE`, `SOLVE POWERFLOW`, a `SET LOAD "L5" P 90 MVAR` with the wrong unit, `TRIP LINE
"5-6"`, `SOLVE POWERFLOW`, `PRINT VM OF BUS "5"`, a three-line `FOR EACH GENERATOR` block, `help` and `exit`. The
recording:

```text
# gridsim-script console session, recorded; refused lines are kept as comments
GRAMMAR 1
LOAD CASE "data/matpower/lib/case9.m" FREQUENCY 60 HZ
SOLVE POWERFLOW
# REFUSED (5:17) unit mismatch: expected MW, got MVAR
# SET LOAD "L5" P 90 MVAR
TRIP LINE "5-6"
SOLVE POWERFLOW
PRINT VM OF BUS "5"
FOR EACH GENERATOR g
PRINT P OF GENERATOR g
END
```

- It starts with `GRAMMAR 1`. A line or block that ran is written as typed.
- A refused line is written as two comments, the error and the text, so the recording keeps its line numbers and, run
  again, reaches the same session. `help` and `exit` are not statements and are not recorded.
- The file is `session-<UTC time>.gss` in the record folder (`--record-dir`, default `gridsim-sessions` under the base
  folder). When the session ends, its run record is written beside it as `session-<UTC time>.run.json`.

## Replay

Run the recording as a script, from the same base folder:

```text
gridsim-script run sessions/session-20261129-205154.gss --base-dir . --record results/replay.run.json
```

```text
loaded "case9": 9 buses, 9 branches, 3 generators, 3 loads, base 100 MVA, 60 Hz, sha256 db4af3785d6a
power flow converged in 4 iterations, largest mismatch 1.640E-014 pu, losses 4.6410 MW, solver sparse-newton
power flow converged in 4 iterations, largest mismatch 3.626E-012 pu, losses 9.4914 MW, solver sparse-newton
VM OF BUS "5" = 0.96386671746317 PU
P OF GENERATOR g = 72.3 MW
P OF GENERATOR g = 163 MW
P OF GENERATOR g = 85 MW
```

Comparing the session's run record with the replay's (a few lines of Python over the two JSON files):

```text
scriptSha256           equal  1327e3875dcd0b14...
canonicalScriptSha256  equal  71e08666a280a3db...
modelSha256            equal  db4af3785d6aa42e...
outputs[].sha256       equal  (4 outputs)
statements[].outputSha256 equal
```

The session and its replay are the same run.

## The run record

`gridsim-script run FILE.gss --record RUN.json` writes it; the console writes one when the session ends. Its schema is
`gridsim-script-run/1`:

| Member | Content |
|---|---|
| `gridsimVersion` | `BuildInfo.Version` of the build that ran the script. |
| `grammarVersion` | `"1"`. |
| `grammarExtensions` | `["STUDIES"]`, only when the script opens with `GRAMMAR 1 WITH STUDIES`. |
| `scriptSha256` | SHA-256 of the script file's bytes. |
| `canonicalScriptSha256` | SHA-256 of the canonical form of the statements that ran, one per line. Comments, spacing and keyword case do not move it; a change of meaning does. |
| `modelSha256` | SHA-256 of the case loaded last (a file's bytes; for a case folder, the hash of its sorted file hashes). `null` when no case was loaded. |
| `inputs` | Each LOAD: sequence number, line, kind (`matpower`, `psse-raw`, `json-folder`, and `dynamics` for a dynamic data file), the path as written, SHA-256. |
| `solver` | Power-flow solver name and options (`tolerancePu`, `maxIterations`, `flatStart`, `enforceQLimits`, `maxQLimitPasses`, `retryFromDcStart`), the engine, and for the live engine its flow solver, `integrationStepUs`, `nominalHz` and `liveSimSeed`. |
| `statements` | Every statement that ran, in order: sequence number, line, column, script time in microseconds, canonical text, the SHA-256 of what it printed, and inside a block or procedure its `depth` and, when names or values were filled in, its `resolved` text. A block or call has an entry of its own before its body's. |
| `engines` | Every `SELECT ENGINE`: engine, step in microseconds and every effective setting. |
| `procedures` | Every `PROC`: name, header and the SHA-256 of the canonical body. |
| `decisions` | Every `IF`: the condition, the values compared, and the outcome. |
| `loops` | Every `FOR EACH`: the noun, the `WHERE` condition, the number of elements and the names that matched, in order. |
| `events` | Every scheduled event as applied: the step statement that applied it, its time in microseconds, its text and the line that scheduled it. |
| `steps` | Every `STEP SIM`: from and to (microseconds), tick count, engine, final values (`final`, shortest round-trip decimal text) and `seriesSha256`, the SHA-256 of the engine's primary series over the new interval. `finalFrequencyHz`, `finalRocofHzPerS` and `frequencySeriesSha256` repeat the frequency values for engines that have one. |
| `studies` | With the STUDIES extension: each study's name, kind and values in round-trip text. |
| `variables` | The named values at the end, by name, with their units. |
| `outputs` | Every REPORT, PRINT and EXPORT: kind, name, size and SHA-256. |
| `result` | `status` (`ok` or `error`), `finalClockUs`, and for an error its line, column, phase and message. |

The record holds no clock reading, host name or absolute path of its own. A path appears as it is written in the
script.

### What a record shows of loops and decisions

From the run of `weakest.gss` in chapter 9, the `loops`, `decisions` and `variables` members:

```text
"loops": [
 { "seq": 5, "line": 6, "noun": "BUS", "where": "", "elements": 9,
   "matched": ["1", "2", "3", "4", "5", "6", "7", "8", "9"] },
 { "seq": 20, "line": 12, "noun": "GENERATOR", "where": "P OF GENERATOR g > 100 MW", "elements": 3,
   "matched": ["G2"] } ],
"decisions": [
 { "seq": 6, "line": 7, "condition": "VM OF BUS b < low", "evaluated": "1.04 PU < 2 PU is true", "result": true },
 { "seq": 8, "line": 7, "condition": "VM OF BUS b < low", "evaluated": "1.025 PU < 1.04 PU is true", "result": true },
 ... ],
"variables": [ { "name": "low", "value": "0.995630858048294 PU" } ]
```

(Reformatted from the file; the members and values are as written.) A reader of the record sees every comparison the
script made and every element a loop visited, without running it.

### A step

From the run of `outage.gss` (chapter 9):

```text
"steps": [ { "seq": 7, "line": 8, "fromUs": 0, "toUs": 500000, "ticks": 25, "engine": "LIVE",
  "final": { "frequencyHz": "58.398622295312286", "rocofHzPerS": "-3.926715697558872" },
  "seriesSha256": "0d8df7a63596ca4a44bede9a3936568d7a1c4d08efed1eed583cbf4f612b8136", ... } ]
```

The printed frequency, 58.398622 Hz, is rounded for the screen; `final` holds the shortest decimal that reads back as
the same double, and `seriesSha256` covers every value of the series, by its 64-bit pattern, in order.

## Comparing two runs

`scriptSha256`, `canonicalScriptSha256`, `modelSha256`, every `outputs[].sha256` and every `steps[].seriesSha256` of
two runs are equal exactly when their scripts, models and results are. Chapter 11 uses this to check a result later and
across builds.
