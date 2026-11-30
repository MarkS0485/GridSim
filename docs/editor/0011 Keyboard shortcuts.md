# 11. Keyboard shortcuts

Both front ends do the same things; their keys follow their platforms. The console editor gives every command a plain
letter as well as any function key, because terminals capture function keys and Ctrl chords; `F1` or `?` lists them.
The desktop editor follows desktop conventions and shows its keys beside each menu item; **Help > Keys** (`F1`) lists
them. `F9` (check) and `F10` (save) work in both.

## Side by side

| Action | Console editor | Desktop editor |
|---|---|---|
| Open a case folder | (on the command line) | `Ctrl+O` |
| Open a v2 manifest or network file | (on the command line) | `Ctrl+Shift+O` |
| Move | `Up`, `Down`, `PgUp`, `PgDn`, `Home`, `End` | the arrow keys in the tree and the list; `Tab` between panels |
| Open the row; on a field, edit it | `Enter` or `Right` (typing replaces the value) | `Enter` or double-click |
| Up one level | `Esc`, `Backspace` or `Left` (at the top: quit) | `Backspace` in the list, `Alt+Left`, or **BACK** |
| Edit a field keeping its text | `F2` or `E` | click into the field |
| Accept / cancel a field edit | `Enter` / `Esc` | `Enter` or leave the box / `Esc` |
| Toggle a yes / no field, or step a list field | `Space` | the drop-down |
| Pick a value of a list or yes / no field | `F4` or `P` | the drop-down |
| Reset a field to absent | `Del` | `Ctrl+Backspace`, or the field's `x` |
| Add a record | `Ins` or `A` | `Ctrl+N` |
| Duplicate the record | `F5` or `D` | `Ctrl+D` |
| Delete the record (asks first) | `F8` or `X` | `Ctrl+Delete`, or `Delete` in the list |
| Rename a station, or a key with every reference | `R` | `F2` |
| Filter the list | `/` (an empty filter shows all) | `Ctrl+F` |
| Next row matching the filter | `F3` or `N` | (the list shows only the matches) |
| Find a name in every section | `F` | `Ctrl+Shift+F` |
| Go to a bus by id | `G` | `Ctrl+G` |
| Jump from a bus field to that bus | `J` | the field's **BUS** button |
| Where used | `W` | `Ctrl+U` |
| Undo | `U` or `Ctrl+Z` | `Ctrl+Z` |
| Redo | `Shift+U` or `Ctrl+Y` | `Ctrl+Y` or `Ctrl+Shift+Z` |
| Normalise member-name spelling | `L` | `Ctrl+L` |
| Check the case (no write) | `F9` or `K` | `F9` |
| Save | `F10` or `S` | `Ctrl+S` or `F10` |
| Save As | (none: copy the folder) | `Ctrl+Shift+S` |
| Close the case | (quit) | `Ctrl+W` |
| Quit (asks about unsaved changes) | `F12`, `Q` or `Ctrl+C` | `Alt+F4`, or close the window |
| List the keys | `F1` or `?` | `F1` |

## While a field is being edited (console)

```text
Enter Accept  Esc Cancel  Left/Right Move  Home/End  Bksp/Del Erase
```

## When the editor asks a question (console)

The message line names the letters it accepts (`Y yes, N no, Esc cancel`), and the bottom row says
`Answer with the letters shown  Esc Cancel`.

## The desktop editor's Keys dialog

The text **Help > Keys** shows, as the program holds it:

```text
Ctrl+O open a case folder;  Ctrl+Shift+O open a v2 manifest or network file
Ctrl+S (or F10) save through the gate;  Ctrl+Shift+S save as;  F9 check without writing;  Ctrl+W close the case
Ctrl+Z undo;  Ctrl+Y (or Ctrl+Shift+Z) redo
Ctrl+N add a record;  Ctrl+D duplicate;  Ctrl+Delete (Delete in the list) delete;  F2 rename;  Ctrl+L normalise spelling
Ctrl+F filter the list;  Ctrl+Shift+F find a name everywhere;  Ctrl+G go to a bus;  Ctrl+U where used
In the list: Enter or double-click opens, Backspace or Alt+Left goes up.  In a field: Enter applies, Esc puts the value back.
```
