# 1. Introduction

A GridSim case is a set of JSON files: buses, generation, demand, lines, transformers, tap changers, boundaries and
the rest for a v1 case folder; a manifest and its network files for a v2 case. The case editor is the tool for changing
those files by hand without hunting through thousands of lines of JSON, and without breaking anything GridSim reads.

## What it does

- **Opens any GridSim case document.** A v1 case folder (`buses.json`, `generation.json`, ...), a v2 case manifest
  (`*.case.json`, `gridsim-case/2`) with every network file it lists, or a single v2 network file (`*.network.json`,
  `gridsim-network/2`).
- **Shows the case as an inventory.** Generation by fuel type, then station, then unit; buses by voltage level; demand,
  lines, transformers, tap changers, asset classes and bindings, protections and boundaries; each record as a form of
  its fields in schema order, with the help text of the highlighted field.
- **Edits in place, byte for byte.** A change rewrites one value in one file and nothing else: spacing, member order,
  number formats and the rest of the file stay as they were. A number is written as the shortest literal that reads back
  as the same number.
- **Keeps the case whole at every step.** A change that would give a record a schema error, point a bus field at a bus
  that does not exist, or leave a line or transformer name naming nothing is refused with the reason. A delete is refused
  while anything refers to the record; a rename of a key changes every reference in one step.
- **Checks before it writes.** Save stages the whole case in a temporary folder and loads it exactly as every `gridsim`
  verb loads it. Any error and nothing is written; the report lists the errors and opens the record each names. A
  passing save writes each file beside its target, reads it back, compares it and only then renames it into place.
- **Needs no licence.** It opens, checks and saves a case of any size. GridSim needs a licence to run a user case of
  more than 1,500 buses, so over that size the report carries a warning that says so (chapter 9).
- **Sends nothing anywhere.** No telemetry, no analytics, no update check. Like every GridSim program it runs the
  telemetry guard before anything else and exits with code 78 if it refuses
  ([technical ch. 35, section Telemetry](<../technical/0035 Deployment and security.md#telemetry>)).

## Two front ends, one engine

| | Console editor | Desktop editor |
|---|---|---|
| Program | `GridSim.SchemaEditor` | `GridSim.SchemaEditor.Gui` |
| Runs in | a real console of at least 80 x 24 (Windows Terminal, the Windows console host, a Unix terminal) | a window (Avalonia; run on Windows for this guide) |
| Shows | one level at a time: a list or a form, with a breadcrumb | three panels at once: the section tree, the record list, the form |
| For scripts and CI | `--check` runs the save gate and sets the exit code | interactive only; use the console editor's `--check` |
| Extras | every command has a plain letter as well as a function key | Save As to a new folder, a recent-cases list, a network map tab (coming) |
| Status | released with GridSim | pre-release: built on the same GridSim.Core, not yet in a release download |

Both front ends are presentation only. The format engine (the lossless JSON layer, the schema catalogue, the case
session with its undo history, the operations and the save gate) is GridSim.Core's, and the desktop editor shows the
console editor's own views (the section tree, the record lists and their columns, the schema-driven form), linked from
its source rather than copied. So the two refuse the same edits with the same messages, and pass or refuse the same
saves.

## Where to read more

- The user manual's [ch. 33, The case editor](<../manual/0033 The case editor.md>) is the one-page summary of this
  guide.
- [Technical: case editor design](../technical/design/case-editor.md) is the design of the engine.
- [Manual ch. 2, Loading networks](<../manual/0002 Loading networks.md>) and [technical ch. 28, The v2 JSON
  schema](<../technical/0028 The v2 JSON schema.md>) describe the files the editor edits.
