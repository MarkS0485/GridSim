# The model passport (design)

Status: the owner accepted the recommended option of every decision (D1 to D7) on 2026-12-07. Phase 1 (Core only) is
built in `src/GridSim.Core/Passport/` and tested in `tests/GridSim.Tests/ModelPassportTests.cs`; phases 2 to 5 are not
built. Written against GridSim 2.1.176 (`main` at 11c9fed8).

A model passport is a record that travels with one power-system model from the moment GridSim first reads it, and
records every change made to it after that: what changed, from what bits to what bits, through which tool, on which
build, and with what provenance. Anyone holding the model and its passport can check, offline and to the last bit, that
the model in their hands is exactly the one the passport describes, and can re-derive it from its origin by replaying
the passport.

## Problem

GridSim already proves a great deal about runs and builds, and little about models:

- The audit log (`gridsim-audit/1`, [ch. 31](<../0031 Audit log and diagnostics.md>)) is a tamper-evident record of
  *runs* of four verbs. It hashes a case's bytes as an input, but says nothing about how that case came to be.
- The run journal ([ch. 42](<../0042 Run journal and breaking-change validation.md>)) records *runs* for re-execution
  across builds. It is a convenience log with no hash chain, by its own statement.
- `ModelFingerprint` (`src/GridSim.Core/Model/ModelFingerprint.cs`) gives an in-memory identity of a model's
  electrical content and refuses pairing a result with another model. It is never written to disk, it leaves out names,
  boundaries, asset dynamics and protection, and it is defined by each record's `ToString()`, so it silently changes
  meaning whenever a record gains a field. It cannot be a durable identity across builds as it stands.
- `CaseEditor.Edits` (`src/GridSim.Core/Api/CaseEditor.cs`) keeps an ordered edit log in memory for the scripting
  object model, the rpc host and the MCP `case_history` tool. It dies with the process.
- The case editor (`GridSim.SchemaEditor`, [design note](case-editor.md)) edits case files as exact byte patches with
  exact inverses, and writes nothing about the edit beyond the new bytes.
- The MCP study record (`gridsim-mcp-record/1`) chains tool calls in a session, including edits, but it belongs to a
  session, not to the model, and does not leave with the model.
- Provenance tags (`ProvenanceTag`, [ch. 8](<../0008 Provenance and invariants.md>)) label data with a downgrade-only
  trust order, but a case file carries tags only on asset-class parameters; network elements carry none
  ([ch. 28](<../0028 The v2 JSON schema.md>): "the values are the case author's").

So today a reader who receives a case cannot answer: where did this model come from, what has been done to it since,
by which tools and builds, and is the file in front of me the result of exactly those steps? The NASA-STD-7009 framing
in `docs/assurance/nasa-std-7009-credibility.md` (sections 4, "Input pedigree", and 8, "Management") names this gap.

## Goals

1. **One passport per model, travelling with it.** It moves with the file when the file is copied, mailed or archived.
2. **Every change recorded**, whichever tool made it: import, the case editor, the scripting object model, the rpc
   host and MCP tools, the CLI's converting verbs, network reduction and merging.
3. **Bit-exact and deterministic.** The same model and the same changes in the same order give the same passport,
   byte for byte, on every machine, culture, OS and CPU tier GridSim supports. Every number is recorded as its exact
   IEEE 754 binary64 bits; there is no rounding anywhere in the passport.
4. **Verifiable two ways.** (a) Structurally: the chain is intact and the model's digest equals the passport's head.
   (b) By re-execution: replaying the recorded operations from the origin on this build reproduces every intermediate
   digest bit for bit, which is the same standard `breaking-change validate` and `record_replay` already hold.
5. **In Core and reusable.** One library, `GridSim.Core.Passport`, used by every shell (CLI, desktop, web, schema
   editor, scripting, rpc, MCP). No shell keeps a second implementation, as `AuditLog.ComputeHash` is one function today.
6. **Provenance stays honest.** The passport computes the model's effective provenance by the existing
   downgrade-only rules (`ProvenanceTrust`); an edit can never raise a tag.
7. **Nothing existing moves.** No existing output byte, schema, enum member or test changes in the first phases (see
   "The test rule" below).

## Non-goals

- Proving that a model is *right*. A passport proves what was done to a model, not that it describes a real grid. A
  passport never says "validated".
- Proving who made a change, or when, without a signature. Unsigned actor and time fields are statements, as the audit
  log's `actor` and `runUtc` are today (ch. 31, Limits).
- Replacing the audit log, the journal or the study record. Each keeps its job; the passport links to them by hash.
- Versioning arbitrary files. The passport covers GridSim models (the formats GridSim loads into a `GridModel`).

## What the outside world already does, and what we take from it

| Source | Idea | What we take | What we leave |
|---|---|---|---|
| W3C PROV-DM / PROV-O | Entity, Activity, Agent; `wasDerivedFrom`, `wasGeneratedBy`, `used`, `wasAttributedTo` | The vocabulary: each passport entry is an Activity that `used` one or more model states and `wasGeneratedBy`-produced a new one; parents make a derivation graph. An optional `gridsim passport export --prov` maps to PROV-JSON for outside tools. | RDF as the storage format; it has no canonical byte form we can pin. |
| in-toto attestation (Statement v1) and SLSA provenance v1 | `subject` (digests) + `predicateType` + `predicate`; materials and products by digest; signed in a DSSE envelope | The split between a *statement* (deterministic, hashable) and the *envelope* (signature, signer, time). Every input and output is named by digest, never by path. | The in-toto layout/step machinery; we have one tool, not a supply chain of them. |
| C2PA content credentials (spec 2.2, 2.3 published 2026-01) | A manifest store travels with the asset; each tool that changes the asset adds a manifest; *ingredients* carry their own provenance; a *hard binding* hashes the asset bytes | The closest analogy to "a passport that travels with the model": append-only per-tool entries, ingredients for merges, and a hard binding of the passport head to the model's bytes. | Embedding in the asset's container; model files are text we must not disturb (see the lossless rule in the case-editor note). |
| IEC 61970-552 / CGMES FullModel header | `Model.Supersedes`, `Model.DependentOn`, `modelingAuthoritySet`, `DifferenceModel` with forward and reverse differences | The industry's own word for model lineage. CGMES export writes the passport head into `Model.Supersedes`/`DependentOn` and a header description; import records the header's ids as the origin's claimed lineage. GridSim already writes `Model.DependentOn` (`CgmesBusBranch30Writer`). Forward and reverse differences match the case editor's patch-and-inverse. | |
| Certificate Transparency (RFC 9162), git | Append-only Merkle structures; content-addressed objects | Content addressing of every model state; parent links by hash. A Merkle tree over entries is unnecessary for a per-model chain of modest length; a linear chain plus a signed anchor (already built: `SignedAuditAnchor` v2) is enough. | A public log. |
| RFC 8785 (JSON Canonicalization Scheme) | One byte form for a JSON value | Canonical lines, verified on read exactly as `gridsim-audit/1` step 4b already does. We do *not* adopt RFC 8785's number form (ECMAScript shortest decimal), because the passport never stores a number as a JSON number: every double is its 16 hex digits of IEEE bits. | |
| EU Digital Product Passport (ESPR) | A per-product record of origin and changes that travels with the product | The name and the reader's expectation: one document, one identity, a full history. | Its registry and data-carrier requirements. |

## Design

### Two identities of a model

A change to a model can change its bytes, its meaning, or both. The passport tracks both, because each answers a
different question.

- **File digest** (`files`): SHA-256 of the exact bytes of every file that makes up the model (one `.m` or `.raw` file;
  a v1 case folder by the existing `AuditRunRecorder.HashDirectory` rule; a v2 manifest with its network and asset
  files). Answers "is this the same file?" A whitespace edit changes it.
- **Model digest** (`gridsim-model-digest/1`, new): SHA-256 over a frozen, explicit encoding of the whole loaded
  `GridModel`. Answers "is this the same model?" A whitespace edit does not change it; a one-ulp change of one
  reactance does.

The model digest is new rather than a reuse of `ModelFingerprint` (`gridsim-model-fingerprint/1`), for three reasons:

1. `ModelFingerprint` is defined by record `ToString()`, so adding a field to `Branch` changes every fingerprint
   without a scheme change. That is the right behaviour for its job (refuse a stale pairing within one build) and the
   wrong one for a passport that must verify on a later build.
2. It leaves out the name, boundaries, asset dynamics, protection library and nominal frequency on purpose. A passport
   must record changes to those too.
3. It prints doubles as shortest round-trip decimal. That is exact, but it ties the digest to .NET's formatter; bits
   are simpler to state and to re-implement outside .NET (the Python recompute script in ch. 31 is the model).

`gridsim-model-digest/1` is an explicit, versioned field list, written as bytes with no text formatting at all (as
built in phase 1, `ModelDigest`): each record opens with its shape name and each field with its name; a double is its 64
IEEE bits little-endian (so `-0.0`, `+0.0` and every NaN payload stay distinct), an integer fixed-width little-endian,
an enum its member name, a string a length-prefixed strict UTF-8, a null the byte 0, a list its count and items in
order, a map its entries in the ordinal order of their keys. Every public property of every shape is either written or
named as derived; a drift-guard test reflects over the model types and fails when one is neither, forcing a deliberate
`/2` (it caught `Generator.ZeroSequenceZPu` while phase 1 was written). No reflection runs in Core, which is
AOT-compiled. Old digests stay
computable: the scheme version is part of every passport entry, and a build keeps every scheme it has published.
`ModelFingerprint` and its `/1` text are not touched.

### The passport file

A passport is a sidecar beside the model: `<model file>.passport` for a single-file model, `passport.gridsim` inside a
case folder, `<name>.case.passport` beside a v2 manifest. JSON Lines, UTF-8, no BOM, LF, one canonical object per line,
exactly as `gridsim-audit/1`, and verified with the same strictness (byte-order mark, torn last line, blank line, CRLF,
canonical re-encoding, sequence, chain, hash).

A sidecar, not an embedded member, because GridSim reads formats it does not own (MATPOWER, PSS/E RAW and RAWX, UCTE,
CGMES, DGS) and must not alter their bytes, and because the case editor's rule is that "the bytes are the model". A v2
manifest may *name* its passport (an optional `passport` member with its file name and head hash) in a later phase; see
the decisions.

### The entry

Each line is one entry. The hashed body is deterministic: no clock, no user name, no machine name, no path.

```text
{"format":"gridsim-passport/1","seq":3,"kind":"edit",
 "before":{"model":"<digest>","files":"<digest>"},
 "after": {"model":"<digest>","files":"<digest>"},
 "scheme":"gridsim-model-digest/1",
 "tool":{"name":"gridsim-script","version":"2.1.176","commit":"<full sha>","buildStatus":"RELEASE"},
 "ops":[{"op":"set","kind":"branch","key":"1-2-1","attr":"x_pu",
         "before":"3fb999999999999a","after":"3fb9db22d0e56042"}],
 "provenance":{"tag":"Synthetic","note":"hand edit: proposed reconductoring","source":null},
 "parents":[],
 "links":{"audit":null,"journal":null,"record":"<mcp record head or null>"},
 "prevHash":"<hash of entry 2>","hash":"<SHA-256 of the canonical line without hash>"}
```

- `kind` is one of `origin`, `edit`, `import-rewrite`, `derive`, `merge`, `rebase`, `note`.
- `ops` is the replayable operation list, exact to the bit: attribute sets, element adds and deletes, renames
  (with their cascades listed), and for a byte-level edit from the case editor the byte patches and their inverses,
  each with the SHA-256 of the file before and after. A `note` entry has no ops and must leave both digests unchanged.
- `before` of entry *n* must equal `after` of entry *n-1*. A model whose digest at load is not the passport's head is
  **detached**: something changed it outside GridSim. The passport says so loudly and records nothing silently; the
  user can append an explicit `rebase` entry that states "changed outside GridSim; the diff is these ops" (computed by
  the existing `diff_cases` logic), with `CuratedPlaceholder` provenance and a `[VERIFY]` note until a source is cited.
- `provenance` is a `ProvenanceTag` name with a note. `RequireInput` refuses an output tag (`Counterfactual`,
  `UnvalidatedAtScale`) on a model change, as the save gate already does. A hand edit with no stated source takes
  `CuratedPlaceholder` and `[VERIFY]`, as every other silent default in GridSim does.
- `parents` lists, for `derive` and `merge`, the head hash *and* the model digest of each ingredient passport (network
  equivalents, CGMES IGM merges, case-lab shrinks). The passport is then a DAG, as git's and C2PA's are; an ingredient's
  own passport is copied whole into an `ingredients/` folder beside it, so the lineage travels too.
- `links` ties a change to the run or session that made it, by hash only.

### The origin entry

Entry 0 has `kind: origin` and `prevHash: GENESIS`. It records the source file digests, the reader that read them
(format, reader name, the build), any provenance the source declares (a CGMES header's model id, `Supersedes`,
`DependentOn` and `modelingAuthoritySet`; a v2 manifest's tags; `ImportProvenanceTag.FormatFromPublicDescription` where
it applies), and the model digest the reader produced.

Importing is itself a computation, so a later build may read the same bytes into a different model (a reader bug fix,
listed as a breaking change). The origin therefore records both the bytes and the model, and re-verification on a later
build reports one of:

| Verdict | Meaning |
|---|---|
| `REPRODUCED` | Every recorded digest re-derived bit for bit on this build. |
| `REPRODUCED-UNDER-CHANGE (Bnn)` | A digest moved, and the move lies within the claim of a breaking change in the window, judged by the same claim check `breaking-change validate` uses. |
| `NOT-REPRODUCED` | A digest moved and no breaking change explains it. Fails loud. |
| `CANNOT-REPLAY` | An op cannot be re-run here (a source file is gone and no snapshot exists, an op from a newer build). With the reason. |

### Effective provenance of a model

The passport can state one tag for the whole model: `ProvenanceTrust.Weakest` over the origin's tag and every later
entry's tag that touched a value still present. An element changed by a hand edit carries that edit's tag; an element
untouched since import carries the origin's. A per-element view (`gridsim passport show --elements`) lists the
weakest-tagged elements first, so a reviewer sees where the `[VERIFY]` debt is. No computed tag is ever stronger than
its inputs (`RequireNotRaised`).

### Binding, anchors and signatures

- **Hard binding.** The passport head is valid for a model only when the model's current file digest and model digest
  equal the head entry's `after`. `gridsim passport verify` checks this first.
- **Anchor.** A passport may be anchored and signed exactly as the audit log is, reusing `AuditAnchorFile` and
  `SignedAuditAnchor` v2 (count, head, first-entry hash, signing time, ECDSA P-256 off-host key). The signed envelope
  is where the actor and the wall time live: they are attested by a key rather than written into the deterministic
  body. This is the in-toto statement/DSSE envelope split.
- **Unsigned statements.** If the owner wants actor and time recorded without a key, they go into a separate,
  unhashed `attest` member, clearly labelled as statements, never into the chained body (see decision D2).

### The Core library

`src/GridSim.Core/Passport/` (namespace `GridSim.Core.Passport`), no new package:

| Type (phase 1, built) | Job |
|---|---|
| `ModelDigest` | `gridsim-model-digest/1`: the frozen field list and its byte encoding; `Shapes` feeds the drift guard. |
| `PassportEntry` and its parts | The records: state, tool, provenance, parents, links, operations, values and effects (exact bits). |
| `PassportFile` | Canonical encode, hash, strict parse and `VerifyBytes`/`Verify` with the audit log's check order, plus the chain rules and an optional `AuditAnchor`. |
| `ModelPassport` | The chain in memory: `Begin` (origin), `Build`/`Commit` (the one place entries are made), `RequireBound` (detached check), `EffectiveProvenance`. |
| `PassportOps` | The one function that applies a set, add or delete to a `CaseEditor` and reads back its effects, used by recording and replay alike. |
| `PassportRecorder` | Wraps a `CaseEditor`: every change recorded, a refused change records nothing, a change made behind it detaches the passport. |
| `PassportWriter` | Single-writer lock and durable append, as `AuditLogWriter`; refuses to open a passport that does not verify. |
| `PassportReplay` | Re-executes the operations from the origin and compares every effect and digest bit for bit: `Reproduced`, `NotReproduced` or `CannotReplay`. |

Not yet built: files digests for v1 folders and v2 manifests (phase 2, reusing `AuditRunRecorder.HashDirectory`),
the case editor's byte-patch operations, `rebase`/`derive`/`merge` replay, and the `REPRODUCED-UNDER-CHANGE` verdict
against the breaking-change map (phase 3).

CLI: `gridsim passport init|show|verify|replay|rebase|export` (exit 0 ok, 1 input, 2 usage, 3 verification failed, as
`audit`). A global `--passport` flag on the converting and editing verbs appends to the passport; off by default in the
first phase. MCP: `case_history` reads the passport when one exists; the evidence block gains the passport head.

### Determinism, stated as properties to test

- P1. The same model and the same ops in the same order give the same passport bytes on every CI leg (normal, AVX2 off,
  hardware intrinsics off, AVX-512, FMA off; Linux, Windows, macOS), and under `de-DE` and `tr-TR` cultures.
- P2. Every double in an op round-trips to the same 64 bits (the 10 000 seeded doubles plus `-0.0`, subnormals, the
  largest finite values, infinities and NaN payloads of the case editor's P7 test).
- P3. Replaying a passport from its origin reproduces every `after` digest bit for bit.
- P4. Recording a passport changes no model bit and no existing output byte (the `SolveExportTests` "attaching a trace
  changes nothing" pattern).
- P5. Every structural tamper is detected at the exact entry, mirroring the `AuditLogFileTests` matrix.
- P6. A drift guard fails when a model record gains a public property the digest scheme does not name.
- P7. Effective provenance never rises along a chain.

### Where it plugs in, phase by phase

1. **Core only.** `ModelDigest`, the file format, writer, verifier, replay; the tests above. No shell uses it. Nothing
   existing changes.
2. **Editing tools.** `CaseEditor` (scripting, rpc, MCP) and the schema editor's `CaseSession` record through an
   attached `PassportSession`. CLI `passport` verbs. Off unless asked for.
3. **Import, export, derivation.** Origin entries from every reader; CGMES export writes lineage into the FullModel
   header; network equivalents and merges write `derive`/`merge` with ingredients.
4. **Runs reference passports.** The journal and audit log record the passport head of each input model. This would
   change written bytes of existing outputs, so it is a separate decision with its own map entry (see the test rule).
5. **Docs.** A new technical chapter, cross-links from ch. 8, 10, 31, 42 and 47, and the NASA-STD-7009 input-pedigree
   and management rows updated with the evidence.

### The test rule

No existing test is edited. Phases 1 to 3 are designed so that no existing output byte, schema, enum or pinned hash
moves: the passport is a new sidecar, the new digest is a new scheme beside `ModelFingerprint`, and `ProvenanceTag`
gains no member (its member count is pinned; `ImportProvenanceTag` already shows the pattern of a separate type).
Phase 4 adds fields to existing result and journal documents and would move pinned JSON hashes (for example the
Rc5Wp14 and Rc5Wp17 hash pins). It is therefore either kept to new sidecar files, or brought to the owner with a proof
and a breaking-change map entry before anything is changed.

## Decisions for the owner

- **D1. Sidecar or embedded.** Recommended: sidecar for every format, plus (phase 3) an optional `passport` reference
  in the v2 manifest. Embedding in v2 would make the case one file but changes the v2 schema.
- **D2. Actor and wall time.** Recommended: only in a signed envelope, never in the hashed body, so the passport stays
  deterministic and replayable. Alternative: an unhashed `attest` member recorded as a statement.
- **D3. A new digest scheme.** Recommended: `gridsim-model-digest/1` beside `ModelFingerprint`, bit-hex, explicit field
  list, drift guard. Alternative: reuse `ModelFingerprint` as is, which breaks passports whenever a record gains a field.
- **D4. Detached models.** Recommended: refuse to record onto a detached model until an explicit `rebase` entry is
  written. Alternative: auto-rebase with a warning.
- **D5. On by default?** Recommended: opt-in in phases 1 to 3; a decision on default-on after phase 3 has been used.
- **D6. Phase 4.** Whether runs should carry the passport head inside existing result documents (moves pinned hashes,
  needs proofs) or only in new sidecars.
- **D7. Name.** "Passport" in code and docs (`gridsim-passport/1`, `gridsim passport ...`), or "model ledger".

## Limits, stated now

- A passport proves the sequence of changes and the identity of the result. Without a signature it does not prove who
  made them or when.
- Anyone who can write the passport can rewrite it end to end; only an anchor kept out of their reach, or a signature
  with an off-host key, detects that (the same limit as the audit log).
- A change made outside GridSim can be detected (detached) but not explained, except by a hand-stated `rebase`.
- GPU arithmetic is outside the bit-identity contract; no op in a passport runs on the GPU.

## Sources

- In-repo: technical chapters 8, 10, 28, 31, 38, 42, 46 and 47; design notes `case-editor.md`, `origin-verifier.md`,
  `withdrawal-record.md`; `docs/assurance/slsa-provenance.md`, `nasa-std-7009-credibility.md`.
- W3C PROV-DM and PROV-O, W3C Recommendations (2013).
- in-toto attestation framework, Statement v1, and release notes: https://github.com/in-toto/attestation/releases
- SLSA provenance predicate v1: https://slsa.dev/provenance/v1-rc1
- C2PA Technical Specification 2.2 and implementation guidance:
  https://c2pa.org/specifications/specifications/2.2/specs/C2PA_Specification.html,
  https://c2pa.org/specifications/specifications/2.2/guidance/Guidance.html
- ENTSO-E Metadata and Header Data Exchange Specification v2.3.0:
  https://www.entsoe.eu/Documents/CIM_documents/Grid_Model_CIM/MetadataAndHeaderDataExchangeSpecification_v2.3.0.pdf;
  IEC 61970-552:2016 (CIMXML model exchange format).
- RFC 8785 (JSON Canonicalization Scheme); RFC 9162 (Certificate Transparency 2.0).
