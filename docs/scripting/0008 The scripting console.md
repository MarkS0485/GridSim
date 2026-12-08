# 8. The scripting console

The console is the scripting language a line at a time. Each line is parsed, checked and executed on its own, its
output is shown at once, and the session is recorded as a `.gss` file that runs again to the same state. The same
console runs in three places: `gridsim-script` in a terminal, a window of the desktop app, and the `/console` page of the
web app. None of them has a second interpreter: all three call `GridSim.Scripting`, so the same lines give the same
recording and the same run record, byte for byte.

## In a terminal

```text
gridsim-script [repl] [--base-dir DIR] [--confine] [--record-dir DIR]
```

- The prompt is `gss> `. `help` lists the verbs; `exit` ends the session.
- A line that opens a block (`FOR`, `IF`, `PROC`) changes the prompt to `...> `; the block runs when its `END` is
  entered.
- A refused line prints `refused: line N, column C: <stage> error: <reason>` and the session goes on, exactly as it was
  before the line.
- The session is recorded as `session-<UTC time>.gss` in the record folder (`--record-dir`, default `gridsim-sessions`
  under the base folder), and its run record is written beside it when the session ends. Chapter 5 shows a recorded
  session and its replay.
- `--base-dir` sets the folder relative paths start from (default: the current folder). `--confine` keeps every path a
  statement names inside it (see below).
- Up and Down walk the history where the terminal provides line editing.

The STUDIES extension is for scripts: the console reads grammar 1.

## In the desktop app

**File > Script console...** in the desktop app (`GridSim.App`, the `gridsim-app` download; RC-5 is
`gridsim-app-2.1.174`) opens the console as a window of its own:

- an input line (Up and Down walk the history) with an **Enter** button, and an output pane;
- a box for a `.gss` path with **Run file** and **Check only**;
- **Load open case**, which types `LOAD CASE` for the MATPOWER file or case folder open in the main window;
- **End session** and **Clear**.

A refusal is shown as `refused: line 4, column 1: validation error: ...` for a typed line and as
`file.gss:4:1: validation error: ...` for a file. The session is recorded as `session-<UTC time>.gss` and `.run.json`
in `Documents\GridSim\sessions` when it ends (by `exit`, **End session** or closing the window); a script file's run
record is written there as `NAME.run.json`. Statements run on a worker thread, one at a time, so the window stays
responsive. See [manual ch. 8](<../manual/0008 The desktop app.md>).

## In the web app

`/console` in the GridSim web host has a script box with **Run** and **Check only**, and an interactive session with
history that is recorded for download as the `.gss` and the `.run.json`. The host applies its role gate before a
statement runs:

| Verb | Needed |
|---|---|
| `GRAMMAR`, `LOAD CASE` (a model the catalogue lists), `REPORT`, `PRINT`, `LET`, assignment, and the check-only mode | any caller (Viewer) |
| `SOLVE POWERFLOW` | Analyst, as `POST /api/solve` |
| `TRIP`, `CLOSE`, `SET`, `FAULT`, `CLEAR FAULT`, `SELECT ENGINE`, `STEP SIM`, `AT`, and any `IF`, `FOR EACH`, `PROC` or `CALL` that contains one | Operator |
| `LOAD CASE` of a model under `results/` or `gda-out/` | Operator |
| `EXPORT RESULT`, `LOAD CASE` of a file or folder the catalogue does not list, `SELECT ENGINE ... SCHEMAS`, and a `DYNAMICS` file outside the folder of a model the catalogue lists | refused for every role (the web console reads and writes no other file) |

A script that holds a statement the caller may not run is refused whole, naming the line and column, before any of it
runs; a line typed in a session is refused the same way and the session goes on. Each role refusal is one
`AccessDenied` audit entry. The limits are stated on the page: a script of at most 64 KB; one `STEP SIM` of at most
100000 engine ticks and a session of 400000; at most 200000 statements, blocks and loop iterations and 4 M characters
of output in a session (output shown cut at 256 KB); an open block of at most 64 KB; one free solve slot; and the host's
solve timeout, checked before every statement, block and loop iteration (a statement already running finishes). The
page lists the models by paths relative to the console's folder, and messages name that folder as "the base folder",
never its absolute path. See [manual ch. 9](<../manual/0009 The web app and REST and WebSocket API.md>).

## The licence

A model that `LOAD CASE` reads is checked against the installed licence exactly as the `gridsim` command line checks
one: a Bundled Network is always admitted, and any other model must fit the licence's bus limit. A refusal is an
execution error at the `LOAD CASE` line with the message the command line prints. This holds in all three hosts.

## Confinement

`--confine` (on `run` and `repl`) confines the script to its base folder: a path that `LOAD CASE`, `EXPORT RESULT` or a
`DYNAMICS` or `SCHEMAS` setting names must lie inside it, and a network (UNC) path, a device path or a path through a
symbolic link or junction is refused with an execution error:

```text
studies.gss:3:11: execution error: LOAD CASE "../data/matpower/lib/case9.m" is refused: it is outside the base folder; this session is confined to its base folder
```

Use it to run a script someone else wrote. Without it, a relative path starts at the base folder and an absolute path
is taken as written. `gridsim-script` and the desktop window run with the rights of the user who starts them; the role
gate and the limits above belong to the web page.

## The hosting hooks

A program that hosts the console sets these on the library's `Session` (all additive; a host that sets none gets
`gridsim-script`'s behaviour):

| Hook | What it does |
|---|---|
| `Session.Gate` | Refuses a statement before it runs (the web role gate). |
| `Session.Limits` | Caps the engine ticks of a step and of a session, the statements, blocks and loop iterations and the output of a session, and carries a cancellation token checked before every statement, block and loop iteration. |
| `Session.Licence` | The licence gate of `LOAD CASE`. |
| `Session.ConfineToBaseDirectory` | The `--confine` rule. |
| `Session.HideBaseDirectory` | Keeps the base folder's absolute path out of messages. |
| `InteractiveConsole.MaxPendingChars` | Caps an open block. |
| `StatementEffects` | Says which statements change state. |

`gridsim-script` and the desktop window set the licence gate (and `--confine` its rule) and no limit.
