# The GridSim Case Editor Guide

The case editor opens a GridSim case (a v1 case folder, a v2 case manifest or a v2 network file), shows it as an
inventory (generation by fuel type and station, buses by voltage level, demand, lines, transformers and the rest), and
lets you change values, add, duplicate, delete and rename records, then save them back. It edits the files
themselves, byte for byte: a one-field change alters one value in one file and nothing else, so `git diff` shows
exactly what you did. Every save passes a gate that checks the changed files against their schemas and loads the whole
case as GridSim loads it, before anything reaches disk. The editor needs no licence for a case of any size.

It has two front ends over one engine: a full-screen console editor, `GridSim.SchemaEditor`, which also checks cases
from scripts and CI with `--check`, and a desktop editor, `GridSim.SchemaEditor.Gui`, with a section tree, a record
list and a property form side by side. The desktop editor is pre-release: it is built on the same GridSim.Core as every
other GridSim app and is not yet part of a release download.

## I. Starting

| Ch | Chapter | What it covers |
|---|---|---|
| 1 | [Introduction](<0001 Introduction.md>) | What the editor does, the two front ends, the engine they share, and the licence rule in one line. |
| 2 | [Getting started](<0002 Getting started.md>) | Getting either editor, opening a v1 folder, a v2 manifest or a network file, a first edit and save, a first check. |

## II. The two front ends

| Ch | Chapter | What it covers |
|---|---|---|
| 3 | [The desktop editor](<0003 The desktop editor.md>) | The window: header, CASE tree, RECORDS list, PROPERTIES form, the save-gate report and the status bar. |
| 4 | [The console editor](<0004 The console editor.md>) | The screen rows, moving through the hierarchy, forms, the message line and the prompts. |

## III. Editing

| Ch | Chapter | What it covers |
|---|---|---|
| 5 | [Editing values](<0005 Editing values.md>) | Numbers, text, lists and yes / no fields, absent fields and defaults, what is refused and why. |
| 6 | [Records](<0006 Records.md>) | Add, duplicate, delete, rename, where used, find, go to bus, undo and redo. |
| 7 | [The save gate](<0007 The save gate.md>) | The checks in order, the report, new warnings, the atomic write, Save As, and what happens when another program changes a file. |
| 8 | [v2 documents](<0008 v2 documents.md>) | Manifests and network files, the merged sections, the v2 checks and the loader note. |
| 9 | [The licence rule](<0009 The licence rule.md>) | The editor needs no licence; over 1,500 buses it warns that GridSim needs one to run the case. |

## IV. Automation and reference

| Ch | Chapter | What it covers |
|---|---|---|
| 10 | [Checking from scripts and CI](<0010 Checking from scripts and CI.md>) | `--check`, its report and its exit codes. |
| 11 | [Keyboard shortcuts](<0011 Keyboard shortcuts.md>) | Every key of both front ends, side by side. |
| 12 | [Worked examples](<0012 Worked examples.md>) | Editing and checking the bundled cases, with screenshots of the desktop editor. |
| 13 | [Limits and reference](<0013 Limits and reference.md>) | What the editor does not do, the files it reads and writes, and where its rules live. |
