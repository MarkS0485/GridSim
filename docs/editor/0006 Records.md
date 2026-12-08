# 6. Records

Beyond editing fields, the editor adds, duplicates, deletes and renames records, and finds what refers to what. Each of
these is one undo step and keeps the case whole: an operation that would leave a reference dangling is refused, with
the records that block it named.

| Operation | Console | Desktop |
|---|---|---|
| Add a record | `Ins` or `A` | **ADD**, **Edit > Add record...** (`Ctrl+N`) |
| Duplicate | `F5` or `D` | **DUPLICATE**, `Ctrl+D` |
| Delete | `F8` or `X` (asks first) | **DELETE**, `Ctrl+Delete`, or `Delete` in the list (asks first) |
| Rename a station, or a key with every reference | `R` | **RENAME**, `F2` |
| Where used | `W` | **WHERE USED**, `Ctrl+U` |
| Find a name in every section | `F` | **Go > Find a name in every section...** (`Ctrl+Shift+F`) |
| Go to a bus by id | `G` | **Go > Go to bus...** (`Ctrl+G`) |
| Jump from a bus field to its bus | `J` | the **BUS** button beside the field |
| Filter the list | `/`, then `F3` or `N` for the next match | the filter box (`Ctrl+F`) |

## Add

Add puts a record in the list you are in, and asks for each required member the context does not supply:

- in a station, the name, type and bus of the selected unit are filled in;
- in a voltage level, the base voltage is filled in;
- a new bus gets the next free id;
- a section whose file does not exist yet is created by its first record.

The desktop editor asks in one dialog, with the required members marked `*` and each member's description beside it,
and refuses to go on while a required member is empty. The new record is checked like any edit.

## Duplicate

Duplicate copies the record directly after itself, keeping its layout in the file. A copied bus gets the next free id;
a copied line, transformer or asset class keeps its name, and the message reminds you to rename it, because names are
references.

## Delete

Delete asks first, and is refused while anything refers to the record:

```text
Delete refused: 4 record(s) refer to buses.json #0 bus 1 'North Scotland 400kV':
```

The message names the referrers; **Where used** lists them all, and selecting one opens it. The desktop editor lists the
referrers in the question itself, so you see what blocks the delete before you answer.

## Rename

- On a **station**, rename renames every unit of it.
- On a **key** (a bus id, a line, transformer or asset-class name), rename shows how many references follow and asks
  before it changes them all in one step. It is refused when the new key is already used, and for a line or transformer
  name shared by several branches when a boundary or protection refers to it, because those match by name only. Of the
  tap changers on a shared name, only those the solver assigns to the renamed branch follow it.

In a v2 case, references, renames and delete refusals span every network file of the case (chapter 8).

## Where used, find and go to bus

- **Where used** lists every record that refers to the selected one, with the field that refers; selecting one opens it.
- **Find** lists every record, in every section, whose name (or, for a tap changer, its transformer) contains the text,
  in any case.
- **Go to bus** opens the bus with that id; `J` (or **BUS**) opens the bus a field names.

## Undo and redo

Every operation above is one step of the same history as field edits (chapter 5): a rename that changed forty
references is undone with one `Ctrl+Z`.
