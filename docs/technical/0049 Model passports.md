# 49. Model passports

A model passport is a hash-chained record that travels with one power-system model. It records the model as GridSim
first read it and every change made to it after that: which operation, from which bits to which bits, through which
tool and build, and with what provenance. Anyone who has the model and its passport can check, offline and to the last
bit, that the model is the one the passport describes. They can also re-derive the model from its origin by replaying
the passport.

The passport is one of three records that support trust in a result. Each records something different:

| Record | Records | Chapter |
|---|---|---|
| Audit log (`gridsim-audit/1`) | which runs happened, with the hashes of their inputs; tamper-evident | [ch. 31](<0031 Audit log and diagnostics.md>) |
| Run journal (`gridsim-journal/1`) | how to re-run each run on a later build and compare it bit for bit | [ch. 42](<0042 Run journal and breaking-change validation.md>) |
| Model passport (`gridsim-passport/1`) | how the model each run read came to be | this chapter |

The design, its research basis (W3C PROV, in-toto and SLSA, C2PA, the CGMES model header, RFC 8785) and the owner's
decisions are in [design/model-passport.md](design/model-passport.md). This chapter specifies what is built. Phase 1 is
built: the Core library in `src/GridSim.Core/Passport/` and its tests. No verb, shell, file reader or result file uses it
yet. The phases still to build are listed under Limits.

## Model

### Two identities of a model

The passport identifies a model in two ways:

- **Model digest** (`ModelDigest`, scheme `gridsim-model-digest/1`): the SHA-256, in lower-case hex, of everything a
  `GridModel` holds. It tells you whether two models are the same model.
- **Files digest**: the SHA-256 of the bytes of the files the model was read from, or null when the model exists only in
  memory. It tells you whether two files are the same file.

The model digest is separate from `ModelFingerprint` (`gridsim-model-fingerprint/1`, [ch. 8](<0008 Provenance and invariants.md>)),
which stays unchanged. The two are built for different jobs:

| | `ModelFingerprint` | `ModelDigest` |
|---|---|---|
| Job | refuse pairing a result with another model, within one build | identify a model across builds, for its passport |
| Covers | the electrical network | everything the model holds: also its name, nominal frequency, bus layout coordinates, boundaries, authored asset dynamics, protection library and unit protection |
| Defined by | each record's `ToString()`, so a new record field changes it without a scheme change | an explicit, frozen list of fields; a new field forces a new scheme |
| Numbers | shortest round-trip decimal text | the 64 IEEE bits |
| Kept | in memory only | written into each passport entry |

### The digest encoding

`ModelDigest.Encode` writes bytes with no text formatting and no culture. SHA-256 of those bytes is the digest:

```
digest   = lower-hex( SHA256( str("gridsim-model-digest/1") ++ record(model) ) )

record   = 0xFE raw(shape name)  then, for each field in the scheme's order:  0xFD raw(field name) value
raw(s)   = int32-LE(byte length) ++ strict UTF-8 bytes of s           (an unpaired surrogate is refused)
str(s)   = 0x00 for null, else 0x01 ++ raw(s)
f64(x)   = int64-LE( BitConverter.DoubleToInt64Bits(x) )                (8 bytes; -0.0, +0.0 and NaN payloads distinct)
f64?(x)  = 0x00 for null, else 0x01 ++ f64(x)
int32    = 4 bytes little-endian
bool     = 0x00 / 0x01;   bool? = 0x00 false, 0x01 true, 0x02 null
enum     = str(member name), or str("#<number>") for an undefined value
optional = 0x00 for null, else 0x01 ++ record
list     = 0x00 for null, else 0x01 ++ int32 count ++ items in order
map      = 0x00 for null, else 0x01 ++ int32 count ++ (raw(key) value) for each key in ordinal order
```

The digest covers 37 shapes. `model` is first; its fields are `Name`, `FrequencyHz`, `BaseMva`, `DroppedGeneratorRows`,
then every element list (`Buses`, `AllGenerators`, `Branches`, `Oltcs`, `Boundaries`, the three DC link kinds, FACTS,
SVCs, induction machines, transformer flow controls, zero-sequence mutuals), then `AssetDynamics`, `Protections` and
`UnitProtection`. The complete field list of each shape is in `ModelDigest.Shapes`. The order rules are:

- **Element lists:** written in model order, because position is part of the model.
- **An asset-class library:** a map by name, so its classes are written sorted by the ordinal order of their names.
- **A class's parameters and provenance:** maps, written in key order.
- **Binding rules:** resolved in order, so they keep their order.
- **Unit protection:** the authored classes and unit blocks are written. `Resolved` is derived from them and is not
  written.

The method uses no reflection, because Core is AOT-compiled.

### The drift guard

Every public property of every shape is in one of two places: the shape's field list (it is written) or its derived
list (it is computed from written fields, such as `Generator.IsConverterInterfaced` or `GridModel.BusCount`). Two tests
check this by reflection, so a property added to a model record cannot be missed silently:

- `Drift_guard_every_public_property_of_every_shape_is_written_or_named_as_derived`;
- `Drift_guard_every_model_type_a_written_field_holds_has_a_shape`.

When either test fails, the fix is a new scheme, `gridsim-model-digest/2`. Builds keep computing `/1`, so old passports
still verify. The guard caught `Generator.ZeroSequenceZPu` (machine zero-sequence impedance from PSS/E sequence data)
while phase 1 was being written. The field is in `/1`.

### The entry

A passport is JSON Lines: UTF-8, no byte-order mark, one canonical compact object per line, each line ended by one LF.
Every member is always present, in this order:

```
{"format":"gridsim-passport/1","seq":1,"kind":"edit","scheme":"gridsim-model-digest/1",
 "before":{"model":"<64 lower hex>","files":null},"after":{"model":"<64 lower hex>","files":null},
 "tool":{"name":"gridsim-script","version":"2.1.176","commit":"<full sha>","buildStatus":"RELEASE"},
 "ops":[{"op":"set","element":"generator","key":"2:1","values":[{"attr":"pg","bits":"406460000000000e"}],
         "cascade":null,"format":null,"source":null,
         "effects":[{"rev":1,"element":"generator","key":"2:1","attr":"pg",
                     "before":{"type":"f64","value":"4064600000000000"},"after":"406460000000000e"}]}],
 "provenance":{"tag":"Synthetic","note":"hand edit for a study"},
 "parents":[],"links":{"audit":null,"journal":null,"record":null},
 "prevHash":"<64 upper hex or GENESIS>","hash":"<64 upper hex>"}
```

| Member | Rule |
|---|---|
| `kind` | `origin` (entry 0 only), `edit`, `note`, `rebase`, `derive` or `merge` |
| `scheme` | the model-digest scheme; every entry of a passport has the scheme of the entry before it |
| `before` | null for the origin; otherwise equal, member for member, to the previous entry's `after` |
| `after` | the model digest and the files digest after the entry |
| `tool` | the tool name, release, full commit and build status (`PassportTool.Current`) |
| `ops` | the replayable operations; `load` for an origin (`format`, `source`), `set`, `add` or `delete` for an edit (`element`, `key`, `values`, `cascade` for a delete) |
| `values` | each attribute given, with its double as 16 lower-case hex digits of its bits |
| `effects` | each attribute change the object model logged (`CaseEdit`): revision, element, key, attribute, the value before (typed `f64` bits, `str` or `null`) and the bits after. A cascade, or a bus that turns PV when a unit is added, appears as its own effect. |
| `provenance` | a `ProvenanceTag` name and a note. An output tag (`Counterfactual`, `UnvalidatedAtScale`) is refused. A `CuratedPlaceholder` note must contain `[VERIFY]`. |
| `parents` | for `derive` (exactly one) and `merge` (two or more): each parent passport's head hash and model digest; empty for every other kind |
| `links` | the hashes of the audit-log entry, journal entry or MCP study record that made the change, each optional |
| `hash` | `upper-hex(SHA256(body))`, where `body` is the canonical line without its `hash` member: the line up to its last `,"hash":`, closed with `}` |

The hashed body holds no clock, user, machine or path. The same changes, made in the same order on the same build,
therefore give the same passport bytes. Who made a change and when go in a signed anchor (below), not in the chain.

Chain hashes are upper-case hex, as in the audit log, so the audit log's `AuditAnchor`, `AuditAnchorFile` and
`SignedAuditAnchor` (v2: count, head, first-entry hash, signing time, ECDSA P-256 with an off-host key) serve a passport
unchanged. Model and files digests are lower-case, as `ModelFingerprint` is.

### Chain rules

These are checked when an entry is built (`ModelPassport.Build`) and again when a passport is read:

- The first entry is an `origin` with no `before` and `prevHash` `GENESIS`. No later entry is an origin.
- Each later entry's `before` equals the previous entry's `after`, and its scheme equals the previous entry's scheme.
- A `note` carries no operation and leaves both digests unchanged.
- An `edit` carries at least one operation.
- Only `derive` (one parent) and `merge` (two or more) name parents.

### Verification

`PassportFile.VerifyBytes` (and `Verify`, which reads a file a writer may be holding) stops at the first failure and
reports the entry where it occurred, in the same check order as the audit log's verifier:

| Order | Check | Detects |
|---|---|---|
| 0 | no byte-order mark | a re-save by another program |
| 1 | the line ends in LF | a torn write, a truncated copy |
| 2 | the line is not empty | an inserted or deleted blank line |
| 3 | the line does not end in CR | a CRLF re-save |
| 4 | the line parses, every field rule holds, and it equals its canonical re-encoding | damaged, mistyped, extra, re-ordered or re-spaced members |
| 5 | `seq` equals the line's position | a deletion, insertion or reordering |
| 6 | `prevHash` equals the previous hash | an earlier entry edited and rehashed, removed or moved |
| 7 | the stored hash equals the recomputed hash | an edited entry |
| 8 | the chain rules | a well-hashed forgery that breaks the model's history (a note that changes the model, a gap) |
| 9 | the anchor, when given | tail truncation, a whole-passport rewrite |

A passport is bound to a model when the model's digest equals the head entry's `after.model`.
`ModelPassport.RequireBound` refuses a model that is not bound and reports it as detached: something changed the model
outside the recording, or it is a different model.

### Recording

`PassportRecorder` wraps a `CaseEditor` ([ch. 41](<0041 Scripting object model and API.md>)) over a passport and,
optionally, a `PassportWriter`:

1. It checks that the editor's model is still the model it last recorded. If not, the passport is detached and the
   change is refused.
2. It checks the provenance before the model changes, so a refused tag changes nothing.
3. It applies the operation through `PassportOps.Apply`, the one function that replay also uses. The values travel as
   their bits, and the effects are read back from the editor's log. An operation the editor refuses throws, and
   nothing is recorded.
4. It computes the model digest after the change, builds the entry, writes it to the file (flushed to disk), and only
   then accepts it in memory.

Recording changes no bit of the model. The test `Recording_changes_no_bit_of_the_model` compares a recorded and an
unrecorded editor after the same three edits, byte for byte on the digest encoding, and on `ModelFingerprint`.

### The writer

`PassportWriter` follows `AuditLogWriter`:

- It holds an exclusive lock on `<passport>.lock` for its whole life.
- It verifies the existing file, against an anchor when one is given, before it appends anything. It refuses a file
  that does not verify and leaves it untouched.
- It appends only an entry that follows the file's head, and flushes each one to disk before returning.
- After a write fails part-way it is faulted and refuses every later append.

### Replay

`PassportReplay.Replay(entries, origin)` re-runs the history on a fresh `CaseEditor` (revision 0) over the origin
model, with the same element keys the recording used:

- **The origin:** the model's digest must equal the origin entry's `after.model`.
- **Each edit:** every operation is re-applied through `PassportOps.Apply`. Its values and effects must equal the
  recorded ones and the model digest after the edit must equal `after.model`, all to the bit.
- **Notes:** skipped.

| Verdict | Meaning |
|---|---|
| `Reproduced` | every operation re-ran and every effect and digest came out bit for bit |
| `NotReproduced` | an operation re-ran but an effect or digest differs; the result names the entry, the first difference and how many entries reproduced before it |
| `CannotReplay` | an entry this build cannot re-run: another digest scheme, an origin editor that was already edited, an operation the object model does not replay, or a `rebase`, `derive` or `merge` entry |

Replay catches what structural verification cannot. If a recorded value is moved by one ulp and the chain is then
re-hashed, the result still verifies, but replay reports `NotReproduced` at that entry
(`Replay_reproduces_every_digest_and_names_the_first_entry_that_does_not`).

### Effective provenance

`ModelPassport.EffectiveProvenance` is `ProvenanceTrust.Weakest` over the tags of the origin and every change since.
Notes are left out, because they change nothing. The result is an upper bound: a change that was later overwritten
still counts. The tag can therefore be weaker than strictly necessary, but never stronger, because trust only moves
down ([ch. 8](<0008 Provenance and invariants.md>)).

## Parameters and defaults

| Name | Value | Source symbol |
|---|---|---|
| Passport format tag | `gridsim-passport/1` | `PassportFile.FormatTag` |
| Digest scheme | `gridsim-model-digest/1` | `ModelDigest.Scheme` |
| Genesis | `GENESIS` | `PassportFile.Genesis` |
| Chain hash | SHA-256, upper-case hex | `PassportFile.ComputeHash` |
| Model and files digests | SHA-256, lower-case hex | `ModelDigest.Of` |
| Value encoding | 16 lower-case hex digits of the IEEE bits | `PassportOps.Bits`, `PassportOps.FromBits` |
| Longest entry | 16 MiB | `PassportFile.MaxEntryBytes` |
| Lock file | `<passport>.lock` | `PassportWriter.Open` |

## Invariants

Every test is in `tests/GridSim.Tests/ModelPassportTests.cs`.

| Invariant | Pinned by |
|---|---|
| The digest is 64 lower-case hex digits, repeats for two loads of a case, and differs between cases | `Digest_is_64_lower_hex_and_the_same_for_two_loads_of_a_case` |
| The digest does not depend on the thread culture (`de-DE`, `tr-TR`, `fr-FR`, `ar-SA`) | `Digest_does_not_depend_on_the_thread_culture` |
| One ulp in a double and the sign of a zero each change the digest | `One_ulp_in_any_double_and_the_sign_of_zero_change_the_digest` |
| The digest covers the name and layout, which the fingerprint leaves out | `Digest_covers_what_the_fingerprint_leaves_out` |
| A map is digested in key order whatever its insertion order | `A_map_is_digested_in_key_order_whatever_order_it_was_built_in` |
| The encoding is the documented one, byte for byte, for a one-bus model built by hand | `The_encoding_is_byte_for_byte_the_documented_one_for_a_bare_model` |
| Every public property of every shape is written or named as derived, and every model type a field holds has a shape | `Drift_guard_every_public_property_of_every_shape_is_written_or_named_as_derived`, `Drift_guard_every_model_type_a_written_field_holds_has_a_shape` |
| A recorded passport verifies, is plain ASCII, and reads back to the same bytes | `A_recorded_passport_verifies_and_reads_back_to_the_same_bytes` |
| The same changes give the same passport bytes | `The_same_changes_give_the_same_passport_bytes` |
| Recording changes no bit of the model | `Recording_changes_no_bit_of_the_model` |
| Every value survives to the bit, through the bits form (10,000 seeded doubles and the awkward ones), a recorded edit, a read-back and a replay | `Every_value_survives_the_passport_to_the_bit` |
| A refused change (unknown attribute, output tag, placeholder without `[VERIFY]`) records nothing and changes nothing | `A_refused_change_records_nothing_and_changes_nothing` |
| A model changed behind the recorder is detached and refused | `A_model_changed_behind_the_recorder_is_detached_and_refused` |
| Effective provenance is the weakest change and never rises | `Effective_provenance_is_the_weakest_change_and_never_rises` |
| Cascades and automatic bus-type changes are effects and replay | `Cascades_and_automatic_changes_are_recorded_as_effects_and_replay` |
| Each kind of damage is found at its own entry | `An_edited_entry_is_found_at_that_entry`, `An_edited_and_rehashed_entry_is_found_at_the_next_entry`, `Deletion_reordering_blank_lines_crlf_a_bom_a_torn_line_and_respacing_are_each_found` |
| Tail truncation and a whole rewrite are caught by the anchor, and only by it | `Tail_truncation_and_a_whole_rewrite_are_caught_by_the_anchor_only` |
| The chain rules hold for a correctly hashed forgery | `Chain_rules_hold_even_for_a_correctly_hashed_forgery` |
| Replay reproduces every digest and names the first entry that does not (a one-ulp forgery included) | `Replay_reproduces_every_digest_and_names_the_first_entry_that_does_not` |
| Replay refuses an already-edited origin and an unknown scheme | `Replay_refuses_an_origin_that_was_already_edited_and_entries_it_cannot_run` |
| The writer is durable, single, and leaves a damaged passport untouched | `The_writer_appends_durably_holds_one_lock_and_refuses_a_damaged_file` |
| The audit log's anchor file and v2 signed anchor serve a passport unchanged | `The_audit_logs_anchor_file_and_signed_anchor_serve_a_passport_unchanged` |

## Source map

| File | Type | Responsibility |
|---|---|---|
| `src/GridSim.Core/Passport/ModelDigest.cs` | `ModelDigest`, `DigestWriter` | the scheme, its shapes and the byte encoding |
| `src/GridSim.Core/Passport/PassportEntry.cs` | `PassportEntry` and its parts, `PassportException` | the records |
| `src/GridSim.Core/Passport/PassportFile.cs` | `PassportFile`, `PassportVerification` | encoding, hash, strict parse, chain rules, verification |
| `src/GridSim.Core/Passport/ModelPassport.cs` | `ModelPassport`, `PassportOps`, `PassportRecorder` | the chain in memory, the one apply function, recording |
| `src/GridSim.Core/Passport/PassportWriter.cs` | `PassportWriter` | the single durable writer |
| `src/GridSim.Core/Passport/PassportReplay.cs` | `PassportReplay`, `PassportReplayResult` | re-execution and its verdicts |

## Limits

- **Phase 1 is Core only.** No CLI verb, shell, reader or result file writes or reads a passport yet. These are not
  built:
  - phase 2: the editing tools (CaseEditor in the scripting console, rpc and MCP; the schema editor's byte patches)
    recording through the library, and the `gridsim passport` verbs;
  - phase 3: origin entries from every reader with a files digest, CGMES lineage in `Model.Supersedes` and
    `Model.DependentOn`, the `rebase`, `derive` and `merge` operations, and the `REPRODUCED-UNDER-CHANGE` verdict
    against the breaking-change map;
  - phase 4: runs naming the passport head of each input. This would add fields to existing result files and move
    pinned hashes, so it is a separate decision for the owner.
- **Only the object model's set, add and delete replay.** A `CaseEditor` holds the demand of a tripped load outside the
  `GridModel`, so replay always starts from the origin and never from a saved intermediate model.
- **Replay needs the recording's element keys.** It must be given an origin editor built with the same element keys,
  including the PSS/E machine and branch identities when the case came from a RAW file.
- **Effective provenance is an upper bound.** It is taken over every change, not per element.
- **An unsigned passport proves the sequence of changes, not who made them or when.** Anyone who can write the file can
  rewrite it end to end. Only an anchor kept out of their reach, or a signature made with an off-host key, detects that.
  This is the same limit as the audit log.

## See also

- [Design: the model passport](design/model-passport.md)
- [Ch. 8, Provenance and invariants](<0008 Provenance and invariants.md>): the tags, the downgrade-only rule and `ModelFingerprint`
- [Ch. 31, Audit log and diagnostics](<0031 Audit log and diagnostics.md>): the chain, anchors and signed anchors the passport reuses
- [Ch. 41, Scripting object model and API](<0041 Scripting object model and API.md>): the `CaseEditor` the recorder wraps
- [Ch. 42, Run journal and breaking-change validation](<0042 Run journal and breaking-change validation.md>): re-running runs across builds
- [Ch. 46, Determinism: specification and evidence](<0046 Determinism - specification and evidence.md>)
- User manual: [ch. 40, Model passports](<../manual/0040 Model passports.md>)
