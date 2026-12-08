# 8. v2 documents

Give the editor a `*.case.json` manifest (`gridsim-case/2`) or a `*.network.json` file (`gridsim-network/2`) instead of
a folder, and it edits the v2 form of a case ([technical ch. 28, The v2 JSON schema](<../technical/0028 The v2 JSON schema.md>)).

## Opening

- A **manifest** opens with every network file it lists. A listed file outside the manifest's folder, or listed twice,
  is refused; a listed file that does not exist opens as absent and is reported.
- A **network file** opens on its own.

The top level shows a Case form for the manifest, then the network sections merged across the network files (with a
file column when there is more than one), then the list of network files. Bus references, renames and delete refusals
span every network file of the case. v2 generators are one merged list, not the fuel type and station tree of a v1 case.

The motor and fault-sequence arrays of a network file (`motors`, `lineWindings`, `machineZeroSequence`,
`zeroSequenceMutuals`) are not sections: the editor keeps them as written. Their references still count. A bus a motor
sits on, and a line a `lineWindings` or `zeroSequenceMutuals` entry names, cannot be deleted while named, and renaming
the bus or line renames it in those entries too. A generator a `machineZeroSequence` entry names keeps its name (a
generator name has no Rename): change or remove the entry first.

## What a v2 save checks

The manifest and every network file are checked against their schemas, then the case as a whole:

- every listed network file exists;
- bus ids are unique and bus references resolve;
- line and transformer names and boundary names are unique (generators may share names, as stations do);
- each ZIP triple sums to 1;
- a motor's bus exists; a `lineWindings` or `zeroSequenceMutuals` line names exactly one line (of the lines, as the
  loader reads them) and a `machineZeroSequence` generator exactly one generator; no line has two `lineWindings`
  entries and no generator two `machineZeroSequence` entries;
- a tap changer, boundary branch or protection target that names no branch is a warning;
- a provenance tag that is an output tag (`Counterfactual`, `UnvalidatedAtScale`) written anywhere in a case file is
  refused.

Then the **v2 loader** runs on a staged copy of a case manifest: a case the loader refuses is refused at save with the
loader's message, and the report notes the verdict.

## The loader note

The report always says whether the v2 loader read the case, and when it did not, why. Real `--check` notes:

A case manifest that imports nothing (`docs/_captures/networks/inputs/v2-two-bus/two-bus.case.json`):

```text
  note: the v2 loader reads the case (staged copy, dispatch on, as every verb loads it).
```

A lone network file (`docs/_captures/v2-schema/inputs/small/small.network.json`):

```text
  note: a v2 save is checked against the v2 schemas and the editor's semantic checks only; the v2 loader is not run on save of a lone network file (the loader reads a case manifest), so load the case (for example gridsim validate or pf) to confirm GridSim reads it.
```

A manifest that imports library templates (`docs/_captures/v2-schema/inputs/small/small.case.json`):

```text
  note: a v2 save is checked against the v2 schemas and the editor's semantic checks only; the v2 loader is not run on save of a case that imports library templates (imports resolve against the data folder of the program that loads the case), so load the case (for example gridsim validate or pf) to confirm GridSim reads it.
```

A manifest that imports library templates is not loaded because its imports resolve against the shipped data folder of
the program that loads it, which the editor cannot know. Confirm such a case, and a lone network file, with
`gridsim validate` or `gridsim pf`.

## A v2 case that fails

`docs/_captures/v2-schema/inputs/refused/schema.case.json` has three schema errors in its network file:

```text
CHECK FAILED: 3 error(s).
  error: schema.network.json /buses/0: missing required member 'baseKv'.
  error: schema.network.json /buses/1/type: value "swing" is not one of the allowed values ["pq", "pv", "slack"].
  error: schema.network.json /generators/0/capacityMVA: unknown member 'capacityMVA' is not allowed here. Allowed: name, bus, type, template, capacityMva, outputMw, capacityFactor, voltageSetpoint, qMinMvar, qMaxMvar, inertiaH, role, powerFlowOnly, unitTransformerXPu, converter, subtransientXdPu, negativeSeqXPu, inService, pMinMw, pMaxMw, qOutputMvar, protectionTemplate.
  note: a v2 save is checked against the v2 schemas and the editor's semantic checks only; the v2 loader is not run on save while the schema, semantic or licence checks fail; fix those, then save or check again.
```

Exit code 3. Each error names the file, the JSON pointer of the record and the reason; in the editor, opening the error
opens the record.

These notes and errors were printed by `GridSim.SchemaEditor --check` 2.1.175. That build's headlines add "and is within
the licence" after "validates", a licence verdict the editor no longer makes (chapter 9); the errors and notes are the
same.

## Limits

- v2 template references are not renamed with the templates.
- A manifest that imports library templates, and a lone network file, are checked by the schemas and the semantic checks
  only, as the notes say.
