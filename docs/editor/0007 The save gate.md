# 7. The save gate

Nothing reaches disk without passing the save gate. Save writes only the files you changed, after checking the whole
case as GridSim will read it; Check runs the same checks and writes nothing. The gate is Core's (`SaveGate`), so the
console editor, the desktop editor and `--check` give the same verdict on the same case.

## The checks, in order

1. **No changes.** "No changes to save", and nothing is written.
2. **Changed on disk.** Any file of the case that changed on disk since it was opened (one you edited, or one someone
   else changed: another editor, a `git checkout`) refuses the save; reopen the case to see the other change. Save and
   Check both compare every file with disk, so the case that is saved is always the combination that was checked.
3. **Schemas and the loader.** The changed files are checked against their schemas (Check checks every file). The whole
   case is then staged in a temporary folder and loaded exactly as every `gridsim` verb loads it (a v1 case), or checked
   by the v2 checks and, for a case manifest that imports no library templates, the v2 loader (chapter 8). A user case
   of more than 1,500 buses gets the licence warning as a note (chapter 9); it does not stop the save. Warnings from the
   model's structural checks that the case did not have when it opened need an explicit yes.
4. **Any error refuses.** "NOT SAVED: n error(s). The files on disk are unchanged." The report lists the errors, and
   opening an error opens the record it names.
5. **The write.** Each file is written beside its target as `<file>.gridsim-new`, read back and compared, and only then
   renamed over the target. If anything fails part-way, the files already replaced are restored from memory and the
   message says so. A `.gridsim-new` file left behind by an interrupted save is reported the next time the case is
   opened.

A member name spelt differently from the schema is reported by the check; once that file has unsaved changes it cannot
be saved until the spelling is normalised (chapter 5).

## The report

The headline is one of:

| Headline | Meaning |
|---|---|
| `CHECK PASSED: the case loads and validates (20 buses).` | Check of a v1 case: schemas and loader pass. |
| `CHECK PASSED: the case validates (v2 schemas and semantic checks) (3 buses).` | Check of a v2 document. |
| `CHECK FAILED: 3 error(s).` | Check found errors; they follow. |
| `Saved 1 file(s): generation.json.` | Save passed and wrote the files named. |
| `NOT SAVED: 2 error(s). The files on disk are unchanged.` | Save found errors. |
| `NOT SAVED YET: the change adds 1 model warning(s) the case did not have. Save anyway?` | New structural warnings; answer yes to save. |
| `NOT SAVED: 1 file(s) changed on disk since opened: buses.json.` | Another program changed a file. |
| `No changes to save.` | Nothing to write. |

Then its lines: `error:` (file, JSON pointer and message), `new warning:`, `written:`, `note:` (the loader's verdict for a
v2 case, the licence warning, a leftover file, and after a save each `changed:` line), and the files that are not part
of the case and are never written.

In the console editor the report fills the screen after `F9` or `F10`, and `Enter` on an error opens its record. In
the desktop editor it opens as the **SAVE GATE** panel under the record list: the headline in green (passed or saved),
amber (needs a yes) or red (refused), a `licence:` line naming this machine's licence (for information: the editor checks
none), the licence warning in amber when it applies, then the lines above; double-click an error to open its record.
**HIDE** closes the panel.

## New warnings need a yes

A change can leave a case valid but add a warning from the model's structural checks that the case did not have when it
opened. The gate stops and asks: in the console `Y`
saves, in the desktop editor **SAVE ANYWAY** or **DO NOT SAVE**, with the new warnings listed. Once saved, those
warnings are part of the case's accepted set and are not asked about again.

## Save As (desktop editor)

**File > Save As...** (`Ctrl+Shift+S`) writes the case to a new place: a new or empty folder for a v1 case or a v2
manifest, a new file name for a lone network file. It copies the case as it is on disk (for a v1 folder, with the files
the loader does not read), opens the copy, carries every unsaved edit across as one undo step, and saves the copy
through the gate as an ordinary save. If the gate refuses, the copy holds the on-disk case and the window shows the
edits unsaved in the new place. A target that already holds files is refused. The console editor has no Save As: copy
the folder first.

## Quitting with unsaved changes

Both editors ask before they discard anything: the console at `F12` (`Y` save, `N` discard, `Esc` cancel), the desktop
editor at close, at **Close case** and before opening another case (**SAVE**, **DISCARD**, **CANCEL**, naming the files).
