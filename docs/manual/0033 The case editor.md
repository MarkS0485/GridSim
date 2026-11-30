# 33. The case editor

The case editor opens a v1 case folder, a v2 case manifest or a v2 network file, shows the case as a hierarchy
(Generation, then fuel type, then station, then unit; Buses by voltage level; Demand; Lines; and so on), and lets you
change values, add, duplicate, delete and rename records, then save them back. It edits the files themselves, byte for
byte: a one-field change alters one value in one file and nothing else, so `git diff` shows exactly what you did. Every
change is checked against the schema, and every save against the loader (for a v1 case folder, or a v2 case manifest
that imports no library templates), before it reaches disk. A lone v2 network file, and a v2 manifest that imports
library templates, are checked against the v2 schemas and the editor's semantic checks only: the loader is not run on
save, the save report says so in a note, and you confirm the case with `gridsim validate` or `gridsim pf` (see
[Saving and checking](#saving-and-checking)).

It has two front ends over one engine: the console editor `GridSim.SchemaEditor` (full-screen, keyboard-driven, and
`--check` for scripts and CI) and a pre-release desktop editor `GridSim.SchemaEditor.Gui`, built against the RC-5
GridSim.Core.

**The full description is [The GridSim Case Editor Guide](<../editor/0000 Contents.md>).** This chapter is its
summary; each section below points to the chapter that covers it.

## Before you start

- Build the console editor from the source tree (`dotnet build src/GridSim.SchemaEditor -c Release`), or run it with
  `dotnet run --project src/GridSim.SchemaEditor -c Release --`. It needs a real console window of at least 80 columns by
  24 rows and refuses to start when its input or output is redirected; scripts use `--check` instead. See
  [Case Editor Guide ch. 2](<../editor/0002 Getting started.md>).
- The editor needs no licence: it opens, checks and saves a case of any size. GridSim needs one to run a user case of
  more than 1,500 buses (chapter 4), so when a case is over that size, Check and Save report a warning: "This case has
  N buses. GridSim needs a licence to run cases over 1,500 buses (the case editor does not)." The warning never stops a
  save and never changes the exit code. Bundled Networks never count, and a bundled case is the shipped files
  themselves: after a save that changes one of its files it no longer matches the shipped-content manifest
  `data/bundled.sha256`, and it counts like any user network the next time it is loaded. See
  [Case Editor Guide ch. 9, The licence rule](<../editor/0009 The licence rule.md>).
- Editing a bundled case (anything under `data/`) moves numbers that tests and documentation pin. The title bar shows
  `[BUNDLED]` and the first change says so once. Work on a copy unless you mean to change the shipped data.

## Worked example

`GridSim.SchemaEditor data/uk` opens the bundled UK case at its sections; Enter on Generation, `ccgt`, Pembroke CCGT and
its unit opens the unit's form, Enter on Capacity (MVA) edits it, and F10 saves through the gate. The screens of each
step are in [Case Editor Guide ch. 4, The console editor](<../editor/0004 The console editor.md>), and the same edit in
the desktop editor, with screenshots, is in [ch. 12, Worked examples](<../editor/0012 Worked examples.md>).

`--check` runs the save gate without opening the editor and without writing anything:

```
GridSim.SchemaEditor data/uk --check
```

```
CHECK PASSED: the case loads and validates (20 buses).
exit code 0
```

## Reading the screen

See [Case Editor Guide ch. 4, The screen](<../editor/0004 The console editor.md#the-screen>) for the console editor and
[ch. 3](<../editor/0003 The desktop editor.md>) for the desktop window.

## Keys

Every command has a plain letter as well as any function key; F1 or `?` lists them. Both front ends' keys are in
[Case Editor Guide ch. 11, Keyboard shortcuts](<../editor/0011 Keyboard shortcuts.md>).

## Editing values

See [Case Editor Guide ch. 5, Editing values](<../editor/0005 Editing values.md>).

## Adding, duplicating, deleting and renaming

See [Case Editor Guide ch. 6, Records](<../editor/0006 Records.md>).

## Saving and checking

F10 saves only the files you changed, after checking every file against disk, the changed files against their schemas,
and the whole case staged in a temporary folder and loaded as every `gridsim` verb loads it; any error and nothing is
written. Each file is written beside its target as `<file>.gridsim-new`, read back and compared, and only then renamed
over the target. F9 runs the same checks without writing; `--check` does so from the command line. Exit codes: 0 the
check passed; 1 the case cannot be read (a missing folder or file, malformed JSON); 2 a usage error or a console that
is not interactive (the licence never refuses in the editor); 3 the check found errors; 78 the telemetry guard refused
to start (the editor runs it before anything else, like every GridSim app; see
[technical ch. 35, section Telemetry](<../technical/0035 Deployment and security.md#telemetry>)). See
[Case Editor Guide ch. 7, The save gate](<../editor/0007 The save gate.md>) and
[ch. 10, Checking from scripts and CI](<../editor/0010 Checking from scripts and CI.md>).

## v2 documents

Give the editor a `*.case.json` manifest or a `*.network.json` file instead of a folder. See
[Case Editor Guide ch. 8, v2 documents](<../editor/0008 v2 documents.md>).

## Limits

See [Case Editor Guide ch. 13, Limits and reference](<../editor/0013 Limits and reference.md>).
