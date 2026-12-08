# 2. Getting started

This chapter gets a script running in a few minutes: where `gridsim-script` comes from, a first script on the WSCC
9-bus case, its output, and the run record it leaves.

## Which build you need

| Part of this guide | Runs on |
|---|---|
| `.gss` scripts and the console (chapters 3, 5, 6, 8 to 12) | `gridsim-script`, built from the source tree: `dotnet build src/GridSim.Scripting.Console -c Release`. The RC-5 downloads do not carry it as a separate program; the RC-5 desktop app (`gridsim-app-2.1.174`) has the same engine behind **File > Script console...** (chapter 8). |
| Python: `ModelSession` and `psspy` (chapters 4 and 7) | The RC-5 command line (`gridsim-2.1.174-win-x64` and the other platform downloads) and the `python/gridsim` package of the same tree. |

The script output in this guide was captured with `gridsim-script` 2.1.175, the build after RC-5, from the release
branch; grammar 1 is frozen, so a 2.1.174 build prints the same text (chapter 13, the compatibility promise). The
Python output was captured against the RC-5 command line, `gridsim 2.1.174+def46d29b724`.

## Build the console

```text
dotnet build src/GridSim.Scripting.Console -c Release
```

The program is `src/GridSim.Scripting.Console/bin/Release/net10.0/gridsim-script` (`gridsim-script.exe` on Windows).
This guide writes `gridsim-script` for it. Check it:

```text
gridsim-script --version
```

```text
gridsim-script 2.1.175, grammar 1
```

## A first script

Save this as `scripts/first.gss`, next to a `data/matpower/lib/case9.m` taken from the repository (any folder layout
works; paths in a script are relative to the script's folder unless `--base-dir` says otherwise):

```text
GRAMMAR 1
# Lose line 5-6 of the WSCC 9-bus case and see what it does to bus 5.
LOAD CASE "../data/matpower/lib/case9.m" FREQUENCY 60 HZ
SOLVE POWERFLOW
PRINT VM OF BUS "5"
TRIP LINE "5-6"
SOLVE POWERFLOW
PRINT VM OF BUS "5"
PRINT LOSSES
```

`GRAMMAR 1` is optional; it says which grammar the script is written in, and any other number is refused. `LOAD CASE`
reads a MATPOWER `.m` file, a PSS/E `.raw` file or a JSON case folder. A MATPOWER file carries no nominal frequency, so
`FREQUENCY 60 HZ` gives it one (without it Core takes 50 Hz).

Run it and keep the record:

```text
gridsim-script run scripts/first.gss --record results/first.run.json
```

```text
loaded "case9": 9 buses, 9 branches, 3 generators, 3 loads, base 100 MVA, 60 Hz, sha256 db4af3785d6a
power flow converged in 4 iterations, largest mismatch 1.640E-014 pu, losses 4.6410 MW, solver sparse-newton
VM OF BUS "5" = 1.01265432401778 PU
power flow converged in 4 iterations, largest mismatch 3.626E-012 pu, losses 9.4914 MW, solver sparse-newton
VM OF BUS "5" = 0.96386671746317 PU
LOSSES = 9.49138042427154 MW
```

`loaded` gives the case size, the base MVA, the nominal frequency and the first 12 hex digits of the case's SHA-256.
`power flow converged` gives the Newton iteration count, the largest mismatch, the losses and the solver Core chose.
`PRINT` shows the expression as written, an equals sign and the value with its unit. `TRIP` prints nothing.

The exit code is 0 when every statement ran, 1 when a statement was refused and 2 for a usage or file error.

## The run record

`results/first.run.json` is the evidence of the run. Its first members:

```text
schema                 gridsim-script-run/1
gridsimVersion         2.1.175
grammarVersion         1
scriptSha256           SHA-256 of the file's bytes
canonicalScriptSha256  SHA-256 of the statements that ran, in canonical form
modelSha256            db4af3785d6aa42effe0a528579f2003a4362ab2b2457a3e0f54d0529da7326a
```

then every statement with the SHA-256 of what it printed, the solver settings, and `result` (`status` `ok` or `error`).
Run the script again and the record is the same file, byte for byte. Chapter 5 lists every member; chapter 11 says what
the hashes prove.

## Check a script without running it

```text
gridsim-script check scripts/first.gss
```

```text
first.gss: grammar 1, syntax and procedures ok
```

`check` parses the whole file and checks its procedures (each defined once, no cycle). It reads no case, so it cannot
find a misspelt element name or a unit that does not fit a reading of the case; `run` checks those before each
statement executes.

## The console

`gridsim-script` with no arguments opens the console: the prompt is `gss> `, `help` lists the verbs and `exit` ends the
session. Every line is recorded to `gridsim-sessions/session-<UTC time>.gss` as you go. Chapter 8 covers it and the
console window of the desktop app.

## Python in one listing

With the RC-5 command line on the `PATH`, or named by the `GRIDSIM_CLI` environment variable:

```python
import sys; sys.path.insert(0, "python")   # the repository's python/ folder
import gridsim

with gridsim.ModelSession() as ms:
    case = ms.open("data/matpower/lib/case9.m")
    case.loads["9"].pd = 0.0
    r = case.solve()
    print(r.bus(9).vm, r.branch("8-9").p_from)
```

```text
1.0041364193108269 70.79005907861968
```

Chapter 7 covers the Python layer.

## Next

- [Chapter 3](<0003 The language.md>) walks through the language.
- [Chapter 9](<0009 Worked examples.md>) has eight scripts with their output.
