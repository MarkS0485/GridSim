# 4. The console editor

`GridSim.SchemaEditor` is a full-screen, keyboard-driven editor for a real console of at least 80 columns by 24 rows.
It shows one level of the case at a time, a list or a form, with a breadcrumb of where you are. Every command has a
plain letter as well as any function key, because terminals capture function keys and Ctrl chords.

The screens in this chapter are rendered by the editor's own renderer at 80 x 25, from the bundled `data/uk` case, by
the test that keeps them (`EditorScreenCaptureTests`, which writes them to `docs/_captures/case-editor/`). The version in
their title row is that of the build that rendered them; the layout is the same in every later build.

## The screen

| Row | What it shows |
|---|---|
| Top | Version, the case path and format (v1 or v2), the bus count, the licence tier when there is room, `[BUNDLED]` for a Bundled Network and `[MODIFIED: ...]` for files with unsaved changes (a count when the names do not fit). |
| Second | Where you are: `Case > Generation > ccgt > ...`. When it is too long the leading levels give way to `... > `. |
| Third | The column headers of the list. |
| Body | The list. The highlighted row is in reverse video. A `*` before a section marks unsaved changes in its file; a `*` after a fuel type marks units with no type member, which the loader reads as `ccgt`. |
| Message line | The last result or refusal, a question, a prompt, or the help for the highlighted row. |
| Bottom | The keys for the current mode. |

## The top level

The top level lists the case's sections, one per file the loader reads, with each file's record count. Files the
loader does not read are listed under "Not part of the case" and are never written.

```text
GRIDSIM CASE EDITOR 1.95.113  data/uk (v1)  20 buses  [BUNDLED]
Case
  section               records   file
  System                1         system.json
  Buses                 20        buses.json
  Generation            29        generation.json
  Demand                10        demand.json
  Lines                 14        transmission.json
  Transformers          10        transformer.json
  Tap changers          10        onloadtapchanger.json
  Asset classes         -         asset-classes.json (absent)
  Asset bindings        -         asset-bindings.json (absent)
  Protections           -         protections.json (absent)
  Boundaries            4         boundaries.json
  Not part of the case  0         files the loader does not read (never written)

Case opened. F1 lists the keys.
F1 Help  Enter Open  Esc Up  F2 Edit  U Undo  F9 Check  F10 Save  F12 Quit
```

(The blank rows of the 25-row screen are left out here and below.) A section whose file is absent shows `-`; its first
added record creates the file.

## Moving through the hierarchy

`Enter` (or `Right`) opens the highlighted row; `Esc`, `Backspace` or `Left` goes up one level. Generation opens as fuel
types, with their station and unit counts and the summed capacity:

```text
GRIDSIM CASE EDITOR 1.95.113  data/uk (v1)  20 buses  [BUNDLED]
Case > Generation
fuel type             stations  units   capacity MVA
biomass               1         1       2600.0
ccgt                  7         7       25000.0
hydro                 1         1       1300.0
interconnector        10        10      10300.0
nuclear               4         4       8100.0
offshore              2         2       10000.0
onshore               3         3       8000.0
solar                 1         1       4000.0

row 1/8
F1 Help  Enter Open  Esc Up  F2 Edit  U Undo  F9 Check  F10 Save  F12 Quit
```

A fuel type opens as its stations (units sharing a type and a name form one station):

```text
GRIDSIM CASE EDITOR 1.95.113  data/uk (v1)  20 buses  [BUNDLED]
Case > Generation > ccgt
station                                     units   capacity MVA
London CCGT                                 1       2000.0
Midlands CCGT (marginal)                    1       9000.0
North England CCGT                          1       2000.0
North Wales CCGT                            1       3000.0
Pembroke CCGT                               1       2000.0
South CCGT                                  1       3000.0
Yorkshire CCGT                              1       4000.0

row 1/7
F1 Help  Enter Open  Esc Up  F2 Edit  U Undo  F9 Check  F10 Save  F12 Quit
```

Buses open by voltage level, then as the buses of that level. `G` goes to a bus by id from anywhere; `J` jumps from a
bus field to the bus it names; `F` finds a name in every section; `/` filters the list (text anywhere in the row, any
case) and `F3` or `N` goes to the next row that matches.

## A record's form

A unit opens as its form. Each row is one field in schema order: its label with the unit, the value exactly as stored
in the file, and its state. An absent field shows what the loader uses instead; the message line shows the help for the
highlighted field.

```text
GRIDSIM CASE EDITOR 1.95.113  data/uk (v1)  20 buses  [BUNDLED]
Case > Generation > ccgt > Pembroke CCGT (1 units) > #26 'Pembroke CCGT'
field                                 value                         state
Name                                  "Pembroke CCGT"
Bus                                   10                            required
Technology                            "ccgt"
Capacity (MVA)                        2000
Output (MW)                           (absent: derived, see help)
Capacity factor (0..1)                0.60
Voltage setpoint (pu)                 1.04
Minimum reactive power (Mvar)         (absent: derived, see help)
Maximum reactive power (Mvar)         (absent: derived, see help)
Inertia constant H (s)                5.0
Role                                  (absent: "pv")
Dynamics class                        (absent: derived, see help)
Converter interfaced                  (absent: derived, see help)
Converter fault current (x rated)     (absent: derived, see help)
Power-flow-only device                (absent: false)
Unit transformer reactance (pu on uni (absent: 0)
Grid forming                          (absent: false)

name: Unit or station name. Units sharing a type and a name form one station in
F1 Help  Enter Open  Esc Up  F2 Edit  U Undo  F9 Check  F10 Save  F12 Quit
```

The state column says `required` for a member the schema requires, `spelt 'X' (L normalises)` for a member whose name
differs from the schema's spelling only by case, and `not in the schema (read-only)` for a member the schema does not
know.

## Editing a field

`Enter` on a field starts an in-place edit, and typing replaces the value; `F2` or `E` keeps the current text instead.
The bottom row shows the line-editing keys:

```text
Capacity (MVA): Enter accepts, Esc cancels.
Enter Accept  Esc Cancel  Left/Right Move  Home/End  Bksp/Del Erase
```

`Enter` accepts. The value is checked, written as the shortest literal that reads back as the same number, and the
message line reports the change; the title bar shows the modified file:

```text
data/uk (v1)  20 buses  [BUNDLED]  [MODIFIED: 1 file(s)]
Case > Generation > ccgt > Pembroke CCGT (1 units) > #26 'Pembroke CCGT'
field                                 value                         state
Name                                  "Pembroke CCGT"
Bus                                   10                            required
Technology                            "ccgt"
Capacity (MVA)                        2100
...
capacityMva 2000 -> 2100 (U to undo). Note: this is a Bundled Network; tests and
F1 Help  Enter Open  Esc Up  F2 Edit  U Undo  F9 Check  F10 Save  F12 Quit
```

`Space` toggles a yes / no field or steps a list field to its next value; `F4` or `P` picks a value from the list;
`Del` resets a field to absent, so it takes its default. Chapter 5 has the rules for each kind of field.

## Refusals and questions

Integrity is enforced at each operation. Deleting a bus that generators, demands or branches refer to is refused, and the
message names the referrers (`W` lists them all):

```text
data/uk (v1)  20 buses  [BUNDLED]  [MODIFIED: 1 file(s)]
Case > Buses > 400 kV
#      id      name                          kV       type   vm
#0     1       North Scotland 400kV          400
#1     2       South Scotland 400kV          400
...
#9     10      South West & S Wales 400kV    400

Delete refused: 4 record(s) refer to buses.json #0 bus 1 'North Scotland 400kV':
F1 Help  Enter Open  Esc Up  F2 Edit  U Undo  F9 Check  F10 Save  F12 Quit
```

`F12` (or `Q`, `Esc` at the top, or `Ctrl+C`) quits. With unsaved changes it asks first:

```text
Unsaved changes (1 file(s)). Save before quitting? Y yes, N no, Esc cancel.
Answer with the letters shown  Esc Cancel
```

A question always names the letters it accepts; `Esc` cancels.

## Checking and saving

`F9` or `K` checks the case without writing; `F10` or `S` saves. Both run the save gate of chapter 7. A save that
fails lists its errors, and `Enter` on an error opens the record it names. `F1` or `?` lists every key (chapter 11).
