# 9. The licence rule

**The case editor needs no licence.** It opens, edits, checks and saves a case of any size, with or without a licence
installed. GridSim needs a licence to *run* a user case of more than 1,500 buses
([manual ch. 4, Licensing and activation](<../manual/0004 Licensing and activation.md>)), so when the editor checks or
saves a case over that size it adds a warning that says so:

```text
WARNING: This case has 2,227 buses. GridSim needs a licence to run cases over 1,500 buses (the case editor does not).
```

## What the warning does and does not do

- It is a **note** in the report of Check, Save and `--check`, never an error.
- It never stops a save and never changes the exit code of `--check`.
- It applies to a user case of more than 1,500 buses (1,501 and up); a case of 1,500 or fewer gets none.
- **Bundled Networks never count.** A bundled case is the shipped files themselves, by location and content: a case
  under `data/` whose files match the shipped-content manifest `data/bundled.sha256`, so `data/gb-full` (3,539 buses)
  checks with no warning (below). A copy outside `data/` is a user case and gets the warning; so does a bundled case after
  a save changes one of its files, the next time it is loaded.
- The licence is enforced where GridSim runs a case: the command line, the desktop and web apps, the scripting console.
  The RC-5 command line on a copy of `data/gb-synthetic` (2,227 buses) with the free tier:

  ```text
  gridsim pf gb-synthetic
  error: This network has 2,227 buses; your Personal licence allows 1,500. A larger licence removes the limit. Licences are free at present: ask mark@gridsimdigitaltwin.co.uk
  ```

## Where you see it

| Front end | Where |
|---|---|
| Console editor, `--check` | A `note:` line of the report: `  note: WARNING: This case has 3,539 buses. GridSim needs a licence to run cases over 1,500 buses (the case editor does not).` Exit code 0 when the check passes. |
| Console editor, F9 / F10 | The same note in the report screen. |
| Desktop editor | The message line, in amber after the headline, and an amber line in the **SAVE GATE** report under the `licence:` line. The header's **LICENCE** field names this machine's licence for information. |

The headline of a passing check does not claim a licence verdict: it reads `CHECK PASSED: the case loads and validates
(N buses).`

## In the bundled-case captures

From the repository's captures, `GridSim.SchemaEditor data/gb-full --check` on the bundled 3,539-bus case:

```text
CHECK PASSED: the case loads and validates (3539 buses).
  not part of the case (never written): README.md
```

No warning: the case is bundled. Chapter 12 shows the warning in the desktop editor on a copy of `data/gb-synthetic`.

## Which builds behave this way

The rule above is the editor's from 2.1.176 (breaking change B183), in the console editor and the desktop editor
alike, both built on the same GridSim.Core. Before it, the console editor refused a user case over the licence at
open: the 2.1.175 build prints `Licence refused the case at open (2227 buses): ...` for the same copy and exits 2.
