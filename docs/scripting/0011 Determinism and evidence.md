# 11. Determinism and evidence

GridSim gives the same bits on every run, every machine and every CPU tier
([Understanding GridSim determinism](<../Understanding GridSim determinism.md>)). The scripting layer keeps that
property and makes it checkable: a run record names everything that determines the result and hashes everything the
run produced, so a second run either matches it exactly or shows where it differs. This chapter says what the hashes
prove and how to use them.

## Two runs of one script

`outage.gss` (chapter 9, example 1) run twice, each with a record:

```text
gridsim-script run docs/_captures/scripting/outage.gss --base-dir . --record results/outage.run.json
gridsim-script run docs/_captures/scripting/outage.gss --base-dir . --record results/outage-again.run.json
```

```text
4d300250c69231cf7420e32ab44c3efc03a47df3eb0a8adac4532be1c12aaa1d  results/outage.run.json
4d300250c69231cf7420e32ab44c3efc03a47df3eb0a8adac4532be1c12aaa1d  results/outage-again.run.json
```

The two records are the same file. The second run's `EXPORT RESULT` found `results/outage-base.json` with identical
bytes and left it alone. The record holds no clock reading, host name or absolute path, so nothing in it moves between
runs unless the script, the model, the build or the result does. (The console's own session file names are UTC times;
they are file names, not record content.)

## What each hash covers

| Hash | Equal in two runs when |
|---|---|
| `scriptSha256` | the script files have the same bytes |
| `canonicalScriptSha256` | the statements that ran mean the same: comments, spacing and keyword case do not move it |
| `modelSha256` | the case that was loaded last has the same bytes (for a case folder, the same sorted file hashes) |
| `inputs[].sha256` | each case and dynamic data file read has the same bytes |
| `statements[].outputSha256` | each statement printed the same text |
| `outputs[].sha256` | each report, print and export has the same bytes |
| `steps[].seriesSha256` | each step's primary series (frequency; rotor angle and speed; bus voltages) has the same 64-bit values, in order |

`final` values and study values are written as the shortest decimal that reads back as the same double, so equal text
means equal bits.

### Restyling a script

`weakest.gss` with `load case` in lower case and `solve   powerflow   # again` for its `SOLVE POWERFLOW`, against the
original:

```text
script False canonical True outputs True
```

The file hash changed; the canonical hash and every output hash did not. The canonical hash is the one to compare when
the question is "did the same study run".

## Re-running a result later

To check a result from a run record:

1. Get the build the record names (`gridsimVersion`), and the case: its SHA-256 must equal `modelSha256` (and each
   `inputs[].sha256`).
2. Get the script: its SHA-256 must equal `scriptSha256`, or at least its canonical form must give
   `canonicalScriptSha256`.
3. Run it with `--record` and compare `outputs[].sha256` and `steps[].seriesSha256`. Equal hashes are equal results,
   to the bit.

A recorded console session is a script, so the same check applies to work done by hand (chapter 5 compares a session
with its replay).

## Across builds and across paths

Grammar 1 is frozen for all of 2.x (chapter 13): the same script prints the same text and writes the same record
members in every later 2.x build, unless a bug in Core itself is fixed, which the changelog announces and which moves
the results of the CLI verbs equally. Between two builds, `gridsimVersion` differs and so does the record file; compare
the output and series hashes, which do not name the build.

The numbers do not depend on the route taken to them. In this guide:

- `low` of `weakest.gss`, 0.995630858048294 PU, is the 15-digit decimal of the voltage at bus 9 that the Python
  `ModelSession` reads from the RC-5 host as 0.9956308580482943 (chapter 7).
- The losses with line `5-6` out, 9.49138042427154 MW, are the same in a first script (chapter 2), a console session
  (chapter 5) and a generated batch (chapter 10).
- The STUDIES readings of chapter 9 are the RC-5 verbs' own values: the same Core code runs.
- `p_from_mw` of branch `8-9` after the bus 9 edit is 70.79005907861968 MW over rpc level 2 (chapter 4) and through
  `ModelSession` (chapter 2).

## Evidence a reviewer can use

A study handed to someone else is the script, the case and the run record. The reviewer checks the case and script
hashes, re-runs, and compares output hashes; any difference is located by the first statement whose `outputSha256`
differs. The `decisions` and `loops` members show every branch the script took and every element it visited, so a
reviewer can follow the study without running it. The record and the export carry no time, host or user: they can be
published as they are.
