# 40. Model passports

A model passport is a record that travels with a network model. It says where the model came from and lists every
change made to it since, exact to the last bit: what was changed, from what value to what value, by which GridSim tool
and build, and on what evidence. Give someone the model and its passport, and they can check without contacting you
that the model is exactly the one the passport describes. They can also rebuild it from its starting point by
replaying every change.

Status: the passport library is built and tested in GridSim's core. No command, app or file reader writes a passport
yet. This chapter explains what a passport is, so you know what it will do and how it fits with the records you
already keep. The specification is in [technical ch. 49](<../technical/0049 Model passports.md>).

## Why a passport

GridSim already keeps two records about your work:

- The **audit log** ([ch. 26](<0026 Audit log, deployment and assurance.md>)) is a tamper-evident list of the runs that
  happened and the hashes of their inputs.
- The **run journal** ([ch. 36](<0036 Determinism and reproducibility.md>), and the `breaking-change` verb in
  [ch. 19](<0019 CLI reference.md>)) records each run so a later build can re-run it and compare the results bit for bit.

Neither one says how the model itself came to be. A run's input hash tells you which file a study read. It does not
tell you whether that file is the published IEEE case, a colleague's reconductoring study, or a copy someone hand-edited
last week. The passport answers that. With all three, you can trust a result's provenance end to end:

| Question | Answered by |
|---|---|
| Was this study run, on which inputs? | the audit log |
| Does it give the same numbers on today's build? | the run journal |
| Where did the model come from, and what was done to it? | the model passport |

## What a passport records

The first entry, the **origin**, records the model as GridSim first read it: the file format, the hash of the source
files, and a digest of the model that was read. Each later entry is one of these:

- an **edit**: the change made, with every value stored as its exact 64 bits, plus every knock-on change GridSim made
  with it. For example, a bus becomes PV when you add a generator to it, and the branches go with a bus you delete;
- a **note**: a statement that changes nothing, such as a reviewer's query;
- and, in a later release, a **rebase** (a change made outside GridSim, stated by hand), a **derive** (a model made
  from another model, such as a network equivalent) or a **merge** (a model made from several).

Each entry names the GridSim release, commit and build status that made it, and carries a provenance tag and note
([technical ch. 8](<../technical/0008 Provenance and invariants.md>)). An edit with no source behind it is
`CuratedPlaceholder` and must say `[VERIFY]`. A passport can tell you the weakest provenance any change gave the
model. That provenance only ever goes down: setting a value back to the published figure does not make the model
`Recorded` again.

## What you can rely on

- **Exact.** Every number is stored as its exact bits, never rounded or printed.
- **The same everywhere.** The same changes in the same order, on the same build, give the same passport bytes on any
  machine, operating system or language setting. No clock, user name or file path goes into what is hashed.
- **Tamper-evident.** Each entry carries the hash of the one before it. An edited, deleted, inserted, reordered or
  re-spaced entry is found at the exact entry. A passport cut short, or rewritten from the start, is found by an anchor
  kept somewhere the writer cannot reach. A passport can use the same anchor and signed-anchor files as the audit log.
- **Bound to its model.** A passport describes a model only when the model's digest equals the passport's last entry.
  A model changed outside GridSim no longer matches. GridSim calls the passport detached and refuses to record further
  changes until the outside change has been stated.
- **Replayable.** Replaying the passport re-runs every change from the origin and compares every value and digest bit
  for bit. The verdict is `Reproduced`, `NotReproduced` (naming the first entry that differs) or `CannotReplay` (with
  the reason). Replay catches what the hash chain alone cannot. If a recorded value is moved by one ulp and the whole
  chain is re-hashed, the passport still verifies, but replay reports `NotReproduced` at that entry.

## What a passport does not do

- It does not say the model is right. A passport proves what was done to a model, not that the model describes a real
  network.
- Unless it is signed, it does not prove who made a change or when. Like the audit log, anyone who can write the file
  can rewrite it from the start. Keep an anchor, or a signed anchor made with a key the writing machine does not hold,
  somewhere else.
- It does not replace the audit log or the run journal. Keep using both.

## Coming next

These follow in later releases, in this order:

1. The case editor, the scripting console, the scripting server and the AI tools record their edits into a passport,
   and `gridsim passport` verbs show, verify and replay one.
2. Every file reader writes an origin entry. CGMES export writes the model's lineage into the standard model header,
   and replay on a newer build explains a difference by a listed breaking change.
3. Result files name the passport of the model they were run on. This one changes the result file format, so it will be
   announced as a breaking change when it comes.

## See also

- [Technical ch. 49, Model passports](<../technical/0049 Model passports.md>): the format, the digest, the checks and the tests
- [Ch. 26, Audit log, deployment and assurance](<0026 Audit log, deployment and assurance.md>)
- [Ch. 33, The case editor](<0033 The case editor.md>)
- [Ch. 35, Scripting](<0035 Scripting.md>)
- [Ch. 36, Determinism and reproducibility](<0036 Determinism and reproducibility.md>)
