# 13. Limits and reference

## Limits

- A name is drawn one character per column in the console editor; wide East Asian characters would misalign the columns.
- v2 generators are one merged list, not the fuel type and station tree of a v1 case, and v2 template references are
  not renamed with the templates.
- The console editor has no Save As: copy the folder first. The desktop editor's Save As writes to a new or empty
  folder, or a new file name for a lone network file.
- A lone v2 network file, and a v2 manifest that imports library templates, are checked against the v2 schemas and the
  semantic checks only; the loader is not run on save, and the report says so (chapter 8).
- The loader refuses an unknown or null bus type or generator role, a boundary branch naming no branch, and a boundary
  branch name that several branches share, naming the file, the element and the value; the editor's schema refuses the
  first two as you type.
- The desktop editor is pre-release: it is built with the solution on the same GridSim.Core as every other GridSim
  app, but it is not yet in a release download. Its **NETWORK MAP** tab is a placeholder: the network map is coming.

## The files

| What | Where |
|---|---|
| The case | The folder, manifest or network file you open. Only the files you changed are written, each through `<file>.gridsim-new`, read back and renamed into place. |
| Files of a v1 folder the loader does not read | Listed as "Not part of the case"; never written. |
| A leftover `.gridsim-new` | Reported when the case is next opened; check it and delete it. |
| The staged copy a check loads | A temporary folder, removed afterwards. |
| The desktop editor's recent list | `GridSim/schema-editor/recent.txt` under the user's application-data folder, or under `GRIDSIM_SCHEMA_EDITOR_HOME`; up to ten paths. |

Nothing else is written, and nothing is sent anywhere.

## Where the rules live

| Rule | Code |
|---|---|
| Opening a case, the pre-flight, the undo history | `CaseSession` (GridSim.Core, `IO/Json/CaseEditing`) |
| Every edit, add, duplicate, delete, rename, normalise | `CaseOps` |
| The save gate, its stages and the licence warning | `SaveGate`, `SaveReport` |
| The atomic write | `CaseCommitter` |
| The lossless JSON layer that edits a file byte for byte | GridSim.Core, `IO/Json/Lossless` |
| The section tree, record lists and forms | `src/GridSim.SchemaEditor/Ui/Views`, shown by both front ends |
| The console screen and keys | `src/GridSim.SchemaEditor/Ui` |
| The desktop window | `src/GridSim.SchemaEditor.Gui` |

The design is [technical: case editor design](../technical/design/case-editor.md). The files the editor edits are
described in [manual ch. 2](<../manual/0002 Loading networks.md>), [manual ch. 31](<../manual/0031 Exports and formats.md>)
and [technical ch. 28](<../technical/0028 The v2 JSON schema.md>).

## Command line

```text
GridSim.SchemaEditor <case-folder | x.case.json | x.network.json> [--check]
GridSim.SchemaEditor --version | --help
GridSim.SchemaEditor.Gui [case-folder | x.case.json | x.network.json]
```

Exit codes of the console editor: 0 ok, 1 input error, 2 usage (or a console that is not interactive), 3 check failed,
78 telemetry guard. The desktop editor runs the same telemetry guard first and exits 78 if it refuses.
