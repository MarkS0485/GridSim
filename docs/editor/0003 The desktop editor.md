# 3. The desktop editor

`GridSim.SchemaEditor.Gui` shows the case editor's views side by side in one window: the section tree, the record list
of the selected section and the form of the selected record. It is laid out as the GridSim desktop app is, with the
same control-room palette and fonts. It is pre-release: built on the same GridSim.Core as every other app (chapter 2), and the window
title and **Help > About** name the build.

The screenshots in this guide were taken of the pre-release build on Windows, at 1600 x 960, on copies of the bundled
cases outside `data/`.

![The desktop editor just after opening a copy of data/uk: the CASE tree with Buses expanded, the 400 kV buses in RECORDS, and bus 1's form in PROPERTIES](<../screenshots/editor/01-open-uk.png>)

*A copy of `data/uk` just opened: the window has gone to the 400 kV buses and selected bus 1. The header names the
case, its format (`V1 CASE FOLDER`) and this machine's licence; the lamp says `SAVED`; the status bar says
`Case opened.`*

## The window

| Part | What it shows |
|---|---|
| Menu bar | **File** (open, recent, save, save as, check, close), **Edit** (undo, redo, add, duplicate, delete, rename, reset a field, normalise spelling), **Go** (filter, find, go to bus, where used, back), **Help** (keys, about). Each item shows its key. |
| Header | **CASE**: the path opened. **FORMAT**: `V1 CASE FOLDER`, `V2 CASE MANIFEST` or `V2 NETWORK FILE`, with `(BUNDLED)` for a Bundled Network. **LICENCE**: this machine's licence, for information (the editor checks none). The status lamp at the right: green `SAVED`, amber `MODIFIED (n FILES)`, red `PROBLEMS (F9)` when the case opened with loader or schema problems. |
| CASE | The section tree: the case's sections with their record counts and files; Buses open into voltage levels, Generation into fuel types and stations. A `*` marks a section whose file has unsaved changes. Hover a row to see it in full. |
| RECORDS | The record list of the selected node, in the console editor's columns, with **BACK**, the filter box, and **ADD**, **DUPLICATE**, **DELETE**, **RENAME** and **WHERE USED**. The footer counts the rows (or the matches of the filter). |
| NETWORK MAP | A tab beside RECORDS. The network map is coming. |
| PROPERTIES | The form of the selected record: one row per field in schema order, its label and unit, a box, drop-down or **OPEN** button, the **BUS** button on a bus field and an `x` that resets the field to absent; the field's state under it (`required`, a spelling note). The help text of the focused field is at the bottom. |
| SAVE GATE | Opens under the list after a check or a save: the headline and the report (chapter 7). **HIDE** closes it. |
| Status bar | The last message (green, amber or red), and at the right the undo depth, the number of files and the bus count. |

On opening, the window goes to the first record list that has rows (for a v1 case, the buses of the highest voltage
level) and selects its first record, so the three panels are filled at once.

## Moving around

- Selecting a node in **CASE** shows its records in **RECORDS**; selecting a record shows its form in **PROPERTIES**.
- `Enter` or a double-click opens a row: a station opens its units, a record with nested lists opens them. `Backspace`,
  `Alt+Left` or **BACK** goes up.
- The filter box (`Ctrl+F`) keeps the rows that contain its text, in any case.
- **Go > Find a name in every section...** (`Ctrl+Shift+F`), **Go to bus...** (`Ctrl+G`) and **Where used** (`Ctrl+U`) put
  their results in RECORDS as a list; selecting a result opens its record.

## Editing

Click into a field, type, and press `Enter` (or leave the box). The value goes through the same checks as in the console
editor (chapter 5); a refused value is marked red and the message says why, and `Esc` puts the stored value back. A list
or yes / no field is a drop-down whose first entry is `(absent: ...)`. Each change is one undo step; the **Edit** menu
names the step that **Undo** and **Redo** would take.

![Pembroke CCGT's capacity changed from 2000 to 2100: the lamp reads MODIFIED (1 FILE), Generation carries a star, and the status bar reports the change](<../screenshots/editor/03-edited.png>)

*Capacity (MVA) of Pembroke CCGT changed from 2000 to 2100. The lamp reads `MODIFIED (1 FILE)`, the title bar ends in
`*`, `* Generation` marks the file with unsaved changes, the ccgt and station totals follow (25100.0, 2100.0), the
status bar says `capacityMva 2000 -> 2100 (U to undo).` and the undo depth is 1.*

## Checking and saving

**File > Check** (`F9`) runs the save gate without writing and opens the **SAVE GATE** report; **File > Save** (`Ctrl+S`
or `F10`) saves through it. The report's lines are those of chapter 7, with a `licence:` line first naming this
machine's licence, and the licence warning in amber after it when the case is a user case of more than 1,500 buses
(chapter 9). Double-click an error to open its record.

![The SAVE GATE report after Ctrl+S: Saved 1 file(s): generation.json, the licence line, written: generation.json and the changed note](<../screenshots/editor/04-saved.png>)

*After `Ctrl+S`: `Saved 1 file(s): generation.json.`, then the `licence:` line, `written: generation.json` and
`note: changed: generation.json /26 capacityMva: 2000 -> 2100`. The lamp is back to `SAVED`.*

**File > Save As...** (`Ctrl+Shift+S`) writes the case to a new or empty folder (or a new network file name) and goes on
there (chapter 7). **File > Close case** (`Ctrl+W`), opening another case and closing the window all ask first when
there are unsaved changes, naming the files.

## What it keeps

The recent-cases list (up to ten paths) in `GridSim/schema-editor/recent.txt` under the user's application-data folder,
or under `GRIDSIM_SCHEMA_EDITOR_HOME`. Nothing else, and nothing is sent anywhere: **Help > About** says "It sends nothing
anywhere: no telemetry, no analytics, no update check."
