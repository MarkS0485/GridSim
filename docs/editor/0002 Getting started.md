# 2. Getting started

This chapter gets either editor running, opens each kind of case document, makes a first change and saves it, and
checks a case from the command line.

## Getting the editors

| Front end | How to get it |
|---|---|
| Console editor | Build it from the source tree: `dotnet build src/GridSim.SchemaEditor -c Release`. The program is `src/GridSim.SchemaEditor/bin/Release/net10.0/GridSim.SchemaEditor` (`.exe` on Windows). Without building first, `dotnet run --project src/GridSim.SchemaEditor -c Release --` followed by the arguments runs it. |
| Desktop editor (pre-release) | Build it from the source tree: `dotnet build src/GridSim.SchemaEditor.Gui -c Release`. The program is `src/GridSim.SchemaEditor.Gui/bin/Release/net10.0/GridSim.SchemaEditor.Gui` (`.exe` on Windows). It is in `GridSim.slnx` and uses the same GridSim.Core as every other GridSim app, but it is not yet in a release download. |

This guide writes `GridSim.SchemaEditor` and `GridSim.SchemaEditor.Gui` for the two programs.

## Opening a case

Both programs take one case on the command line. A folder is a v1 case; a file is a v2 document:

```text
GridSim.SchemaEditor data/uk                                  a v1 case folder
GridSim.SchemaEditor path/to/case.case.json                   a v2 case manifest and the network files it lists
GridSim.SchemaEditor path/to/network.network.json             a single v2 network file
GridSim.SchemaEditor.Gui data/uk                              the same three forms, in the desktop editor
```

The desktop editor also opens with no argument, empty, and then:

- **File > Open case folder...** (`Ctrl+O`) picks a v1 case folder;
- **File > Open case manifest or network file...** (`Ctrl+Shift+O`) picks a `*.case.json` or `*.network.json` file;
- **File > Recent** lists the last ten cases opened (a plain text file in the user's application-data folder,
  `GridSim/schema-editor/recent.txt`, or under `GRIDSIM_SCHEMA_EDITOR_HOME` when that is set; it is local only).

When a case opens, the editor runs a pre-flight: the loader (for a v1 case) or the v2 checks, and the schemas. The
message line says `Case opened.`, or what the loader or the checks find wrong with the case as it stands
(`The loader refuses this case as it is: ...`, `3 schema problem(s) (Check, F9, lists them).`), and names any
`.gridsim-new` file an interrupted save left behind. A case with problems still opens, so you can fix them.

The console editor needs a real console: it refuses to start when its input or output is redirected, and says to use
`--check` instead.

## A bundled case is the shipped data

The cases under `data/` are Bundled Networks: tests and documentation pin their numbers. The editor marks one
`[BUNDLED]` (console) or `(BUNDLED)` after the format (desktop), and the first change says so once. Work on a copy unless
you mean to change the shipped data:

```text
xcopy /e /i data\uk C:\work\uk          (Windows)
cp -r data/uk ~/work/uk                  (Linux, macOS)
```

A copy outside `data/` is a user case. A bundled case whose files a save changes no longer matches the shipped-content
manifest `data/bundled.sha256`, and counts like any user network the next time it is loaded (chapter 9).

## A first change

In the desktop editor, on a copy of `data/uk`:

1. In **CASE**, open **Generation**, then **ccgt**, then **Pembroke CCGT**. The record list shows the station's unit.
2. Select the unit. **PROPERTIES** shows its form: one row per field, in schema order, with its label and unit.
3. Click into **Capacity (MVA)**, type `2100` and press `Enter`. The status bar reports `capacityMva 2000 -> 2100`, the
   header lamp turns amber (`MODIFIED (1 FILE)`) and the section's row gains a `*`.
4. **File > Save** (`Ctrl+S`). The **SAVE GATE** panel opens with the report: `Saved 1 file(s): generation.json.`

In the console editor the same change is `Enter` on Generation, ccgt, Pembroke CCGT and the unit, then `Enter` on
Capacity (MVA), `2100`, `Enter`, then `F10` (or `S`). Chapter 12 walks through it with the screens.

A diff of the copy against the original then shows one changed line in `generation.json`, with the record's column
alignment kept:

```text
-  { "name": "Pembroke CCGT",               "bus": 10, "type": "ccgt",         "capacityMva": 2000, "capacityFactor": 0.60, "voltageSetpoint": 1.04, "inertiaH": 5.0 },
+  { "name": "Pembroke CCGT",               "bus": 10, "type": "ccgt",         "capacityMva": 2100, "capacityFactor": 0.60, "voltageSetpoint": 1.04, "inertiaH": 5.0 },
```

## A first check

`--check` runs the save gate without opening the editor and without writing anything, and sets the exit code:

```text
GridSim.SchemaEditor data/uk --check
```

```text
CHECK PASSED: the case loads and validates (20 buses).
exit code 0
```

Chapter 10 covers `--check` and its exit codes.

## Next

- [Chapter 3](<0003 The desktop editor.md>) tours the desktop window.
- [Chapter 4](<0004 The console editor.md>) tours the console screen.
