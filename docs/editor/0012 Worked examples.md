# 12. Worked examples

Four examples on copies of the bundled cases, in the pre-release desktop editor (Windows, 1600 x 960), with what each
step showed. The copies were made in a working folder outside `data/`, so they are user cases: the editor does not mark them `(BUNDLED)`, and the 2,227-bus copy gets the
licence warning. The console editor does the same with the keys of chapter 4.

## 1. Change a unit's capacity and save

On a copy of `data/uk`.

**Find the unit.** In **CASE**, open **Generation** and **ccgt**, and select **Pembroke CCGT**. RECORDS lists its one
unit (`#26 Pembroke CCGT 10 ccgt 2000 ... 0.60 5.0`); selecting it fills PROPERTIES with the unit's form, every field in
schema order. Fields the record does not have show what the loader uses instead (`absent: derived: capacityMva x
capacityFactor`, `(absent: "pv")`).

![Pembroke CCGT selected under Generation > ccgt: its row in RECORDS and its form in PROPERTIES, with Capacity (MVA) 2000](<../screenshots/editor/02-unit-form.png>)

**Edit.** Click into **Capacity (MVA)**, type `2100` and press `Enter`. The message line says
`capacityMva 2000 -> 2100 (U to undo).`, the lamp turns amber (`MODIFIED (1 FILE)`), and the totals in the tree follow:
ccgt `25100.0`, Pembroke CCGT `2100.0` (chapter 3 shows the screen).

**Save.** `Ctrl+S`. The **SAVE GATE** report opens:

```text
Saved 1 file(s): generation.json.
licence: Personal | unregistered | 1,500 buses | no expiry
written: generation.json
note: changed: generation.json /26 capacityMva: 2000 -> 2100
```

**What changed on disk.** A diff of the copy against an untouched copy of `data/uk`:

```text
diff -r uk-original/generation.json uk/generation.json
37c37
<   { "name": "Pembroke CCGT",               "bus": 10, "type": "ccgt",         "capacityMva": 2000, "capacityFactor": 0.60, "voltageSetpoint": 1.04, "inertiaH": 5.0 },
---
>   { "name": "Pembroke CCGT",               "bus": 10, "type": "ccgt",         "capacityMva": 2100, "capacityFactor": 0.60, "voltageSetpoint": 1.04, "inertiaH": 5.0 },
```

One value in one line of one file. The column alignment, the `0.60` and `5.0` written with their trailing zeros, and
every other line of the eight files are as they were.

## 2. What refers to a bus

On the same copy: in **CASE** select **Buses > 400 kV**, select bus 1 (`North Scotland 400kV`) and press
**WHERE USED** (`Ctrl+U`). RECORDS lists the four records that name it, with the field that does:

```text
4 reference(s); select one to edit it
generation.json #0 'North Scotland Hydro'  (bus)
generation.json #1 'North Scotland Onshore Wind'  (bus)
transmission.json #0 'L1-2 N-S Scotland'  (from)
transformer.json #0 'T1 GSP N Scotland'  (from)
```

![Where used for bus 1: four references in RECORDS, two generators, a line and a transformer](<../screenshots/editor/05-where-used.png>)

These four are why a delete of bus 1 is refused (`Delete refused: 4 record(s) refer to buses.json #0 bus 1 'North
Scotland 400kV': ...`, chapter 6), and they are what a rename of bus 1 would change in one step.

## 3. A case over 1,500 buses

On a copy of `data/gb-synthetic` (2,227 buses). It opens like any case; the tree shows the buses by voltage level (400 kV
32, 275 kV 31, 132 kV 106, 33 kV 278, 11 kV 1532, 6.6 kV 248). **File > Check** (`F9`):

```text
CHECK PASSED: the case loads and validates (2227 buses).
licence: Personal | unregistered | 1,500 buses | no expiry
WARNING: This case has 2,227 buses. GridSim needs a licence to run cases over 1,500 buses (the case editor does not).
not part of the case (never written): README.md
```

![F9 on a 2,227-bus copy of gb-synthetic: CHECK PASSED in green, and the licence warning in amber in the report and the status bar](<../screenshots/editor/06-check-licence-warning.png>)

The check passed: the warning is a note, in amber, and would not stop a save. This machine's licence is the free
Personal tier (1,500 buses), which the editor shows and does not check. The GridSim command line refuses to run the same
copy on that licence (chapter 9).

## 4. A v2 case manifest

On a copy of `docs/_captures/networks/inputs/v2-two-bus/` (`two-bus.case.json` and `two-bus.network.json`). The format
reads `V2 CASE MANIFEST`; the tree shows the manifest (`Case (manifest) 1 two-bus.case.json`), the network sections
with the file each comes from, and `Network files 1`. Field labels are the v2 member names (`baseKv`, `vaDeg`,
`vminPu`). `F9`:

```text
CHECK PASSED: the case validates (v2 schemas and semantic checks) (2 buses).
licence: Personal | unregistered | 1,500 buses | no expiry
note: the v2 loader reads the case (staged copy, dispatch on, as every verb loads it).
```

![F9 on the two-bus v2 case: CHECK PASSED, and the note that the v2 loader read the case](<../screenshots/editor/07-check-v2.png>)

The manifest imports no library templates, so the gate ran the v2 loader on a staged copy and says so (chapter 8).

## The same in the console editor

`--check` gives the same verdicts from a script (chapter 10). The text screens of example 1 in the console editor are in
chapter 4.
