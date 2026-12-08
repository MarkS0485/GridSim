# 5. Editing values

Every field of a record has a kind, taken from its schema: a whole number, a number, text, a list of allowed values, yes
/ no, or an object, list or map. This chapter gives the rules for each, what is refused, and how the value is written
back to the file. They are Core's rules, so the console and desktop editors apply them the same way.

## Entering a value

| | Console editor | Desktop editor |
|---|---|---|
| Start an edit | `Enter` on the field (typing replaces the value), or `F2` / `E` (keeps the current text) | click into the field's box |
| Accept | `Enter` | `Enter`, or leave the box |
| Cancel | `Esc` | `Esc` puts the stored value back |
| Pick from a list or yes / no | `Space` steps to the next value; `F4` / `P` picks | the field's drop-down |
| Reset to absent (the default) | `Del` | the field's `x` button, or **Edit > Reset field to absent** (`Ctrl+Backspace`) |
| An object, list or map field | `F2` / `E` edits it as JSON text | **OPEN** shows a nested object's form or a nested list in RECORDS; a map is edited as a whole from its field, as JSON |

A refused value leaves the field as it was and the message says why; in the desktop editor the box is marked in red
until you change or cancel it.

## The rules

- **Whole numbers** are digits with an optional minus sign, inside the 32-bit range.
- **Numbers** follow JSON: `1300`, `-0.5`, `1.2e-3`; no leading `+`, no leading zeros, no thousands separators, no comma
  decimal point. The editor writes the shortest form that reads back as exactly the same number, so `1300.0` is written
  `1300`. Every number is read and shown in the invariant culture, whatever the machine's regional settings.
- **The same value is no change.** Typing the value a field already holds (`0`, `0.0` or `0.00` over a zero) changes
  nothing and adds no undo step.
- **Text** is written as typed; only quotes, backslashes and control characters are escaped, so names with `&` or
  accented letters look like their neighbours in the file.
- **A list field** accepts one of its listed values, in any case; it is written in the schema's spelling.
- **Absent fields.** A field the record does not have shows what the loader uses instead: `(absent: "pv")`,
  `(absent: false)`, `(absent: derived, see help)`. Resetting a field removes the member from the record, so the loader's
  default applies again.

## What is refused

A change is refused, with the reason, when:

- the record would gain a schema error (a value out of range, the wrong type, a value not in a list);
- a bus field names a bus that does not exist (`G` in the console, or **Go > Go to bus...** in the desktop editor, finds
  the bus you meant);
- a line, transformer or asset-class name field names nothing.

A record's existing problems never block an edit to another of its fields: a case with problems can be repaired a field
at a time.

## Changes that move records

Changing a unit's name or type moves it to another station (units sharing a type and a name form one station); the
message says which. The tree and the record lists follow at once.

## Member-name spelling

The loader ignores the case of member names; the schema does not. A member spelt differently from the schema only by
case (`capacityMVA` for `capacityMva`) shows the state `spelt 'capacityMVA' (L normalises)` and is reported by the
check. Once its file has unsaved changes it cannot be saved until `L` (console) or **Edit > Normalise member-name
spelling** (`Ctrl+L`, desktop) rewrites the spelling to the schema's. A member the schema does not know at all is shown
`not in the schema (read-only)` and is left as it is.

## Undo

Each change is one undo step: `U` or `Ctrl+Z` undoes, `Shift+U` or `Ctrl+Y` redoes (console); `Ctrl+Z` and `Ctrl+Y` or
`Ctrl+Shift+Z` (desktop, where the Edit menu names the step: `Undo: generation.json: ...`). Up to 1000 steps are kept,
and they survive a save. A file whose changes are all undone is no longer modified.
