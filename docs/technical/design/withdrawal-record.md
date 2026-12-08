# The withdrawal record (design)

Status: design only, nothing built. Written against GridSim 2.1.174 (dev `main` at 271c71f9). File and line references
are to that commit.

When a release is patched or withdrawn, GridSim records what that means for results made with it: what was re-run,
against which corpus, how the hashes compared, and the verdict. "No difference" is recorded as a positive entry with
its evidence, never left as silence.

## Problem

A release can be replaced: a security fix, a bug fix, a packaging error, a bad release candidate. Users then hold
results made with the old release and need one answer: do my results still stand? Today GridSim has the tools to answer
it bit for bit, but no place where the answer is written down:

- The run journal records each run with the SHA-256 of every input and output and the build
  (`src/GridSim.Core/Journal/JournalEntry.cs:97-122`).
- `gridsim breaking-change validate` re-runs journal entries on a later build and gives each one `IDENTICAL`,
  `CHANGED`, `CANNOT-REPLAY` or `SKIPPED-SAME-BUILD` (`src/GridSim.Core/Journal/ReplayValidation.cs:7-15`), and checks
  every changed field against the claims in `src/GridSim.Core/Journal/breaking-changes.json`
  ([technical ch. 42](<../0042 Run journal and breaking-change validation.md>)).
- `gridsim result-diff` compares two result documents to the bit, exit 0 equal and 3 different
  (`src/GridSim.Cli/ResultDiffCommand.cs:10-17, 53-55`; [CLI reference](<../../manual/0019 CLI reference.md#result-diff>)).

Nothing in the docs or the release flow says what happens to a release once it is replaced (the word "withdrawn"
appears nowhere about releases). A changelog line "fixed X" leaves a careful reader to guess whether their numbers
moved. An entry that says "0 differences in 1,412 re-runs over corpus C, hashes attached" answers it, and can be
checked.

## Goals

- One entry per patched or withdrawn release, written when it happens.
- Equivalence recorded positively, including zero differences: what was re-run, on which corpus, with which build, the
  hash comparison and the verdict.
- Two forms of one record: machine-readable (for the origin verifier, the MCP plugin and scripts) and a short page for
  people.
- Produced by the tools GridSim already has (`breaking-change validate`, `result-diff`, the journal), so the record is
  reproducible by anyone with the two releases and the corpus.
- Deterministic: the same two releases and the same corpus give the same record, byte for byte, apart from the date.

## Non-goals

- Covering users' own cases. The record covers the project's corpus; a user covers their own runs with their own
  journal (the manual already says to switch the journal on before upgrading).
- Deleting releases. Withdrawal is a change of status, not removal: the files stay downloadable so old results stay
  re-checkable.
- Replacing security advisories. An advisory says what the risk was; the record says what it did to results.

## Words

- **Patched**: a newer release replaces this one and the old one is still acceptable to use until users upgrade.
- **Withdrawn**: this release must not be used for new work; its files stay available for checking old results only.
- **Release corpus**: the fixed set of runs the record re-runs, defined by a file in the repository and named in every
  entry by its SHA-256.

## Design

### The release corpus

A file `tools/release/corpus.txt` lists the runs: one `gridsim` command line per line, each with `--json` to a result
file, over the bundled cases listed in `data/bundled.sha256` and the verbs a re-run can cover (power flow, DC power
flow, contingency, fault level, OPF, state estimation, harmonics and so on; never the `CANNOT-REPLAY` classes). Its
SHA-256, and the SHA-256 of `data/bundled.sha256`, go into every entry, so "the corpus" always means one exact set.

Each release run records the corpus once with `--journal corpus-<version>.jsonl`. The journal and the result files are
kept with the release evidence (the owner's release-evidence folder today; see open questions for a public place).

### Producing an entry

```text
# with the replacement build, against the old release's corpus journal
gridsim breaking-change validate --journal corpus-2.1.174.jsonl --json validate.json
# per run, when a field moved, for the human page
gridsim result-diff old/<run>.json new/<run>.json --out <run>.diff.json
```

A small generator (`tools/release/ledger_entry.py`, standard library only) reads `validate.json`, both journals and
both `SHA256SUMS.txt` files, and writes the entry. For each re-run it takes the SHA-256 of every output from both
journals. It then computes one **corpus hash** per release: SHA-256 over the sorted lines
`<run key>  <output SHA-256>`, where the run key is the verb and the SHA-256 of the inputs, never a path. Equal corpus
hashes mean every output of every run is byte-identical. The per-run statuses say the same thing in more detail, and
the two must agree; if they do not, the generator fails loud.

The replacement is run in every SIMD mode the release matrix uses (normal, AVX2 off, hardware intrinsics off), so the
entry also states that the replacement agrees with itself across modes.

### Verdicts

| Verdict | Meaning |
|---|---|
| `EQUIVALENT` | Every re-run `IDENTICAL`; corpus hashes equal. Zero differences, stated as such. |
| `EQUIVALENT-EXCEPT` | Some runs `CHANGED`, and every changed field is within the claim of a listed breaking change (`EXPLAINED`). The entry lists the IDs and the runs. |
| `DIFFERENT` | At least one change is `UNEXPLAINED`, `EXCEEDS-CLAIM` or `AMBIGUOUS`. The entry lists the runs and says what users should re-run. |

`CANNOT-REPLAY` runs are counted and listed with their reasons; a corpus that has any is a corpus to fix, because the
corpus is chosen to be re-runnable. Coverage (runs, verbs, cases) is always stated, so "equivalent" never reads wider
than it is.

### The machine-readable form

The ledger is one file, `docs/releases/ledger.json` (`gridsim-release-ledger/1`), with one entry per event, newest
last, written in canonical form (sorted members, the shared writer's number format):

```json
{
  "schema": "gridsim-release-ledger/1",
  "entries": [
    {
      "id": "W-2026-001",
      "date": "2026-12-03",
      "kind": "patched",
      "release": { "version": "2.1.174", "tag": "v2.1.174-RC-5", "commit": "<40 hex>", "sha256sums_sha256": "<hex>" },
      "replacement": { "version": "2.1.175", "tag": "v2.1.175-RC-6", "commit": "<40 hex>", "sha256sums_sha256": "<hex>" },
      "reason": "One plain sentence, as in the release notes.",
      "advisory": null,
      "corpus": { "file_sha256": "<hex>", "bundled_sha256": "<hex>", "runs": 1412, "verbs": 14, "cases": 61 },
      "method": "breaking-change validate on the corpus journal of the release; SIMD modes normal, avx2-off, hwintrinsic-off",
      "counts": { "IDENTICAL": 1412, "CHANGED": 0, "CANNOT-REPLAY": 0 },
      "corpus_hash": { "release": "<hex>", "replacement": "<hex>", "equal": true },
      "explained_by": [],
      "verdict": "EQUIVALENT",
      "advice": "Results made with 2.1.174 on the corpus are unchanged in 2.1.175.",
      "report_sha256": "<SHA-256 of validate.json>"
    }
  ]
}
```

Per-run detail (the run keys with both output hashes) goes in a companion file `docs/releases/ledger/W-2026-001.json`,
whose SHA-256 the entry carries as `report_sha256`. The origin verifier uses it to say whether one particular run is in
the corpus and how it fared.

### The human form

A page per entry, `docs/releases/ledger/W-2026-001.md`, of one screen:

> **W-2026-001: 2.1.174 patched by 2.1.175 (3 December 2026).** Reason: one sentence. We re-ran the release corpus
> (1,412 runs, 14 verbs, 61 bundled cases; corpus file SHA-256 `ab12...`) recorded with 2.1.174 on 2.1.175, in all
> three SIMD modes. Result: 1,412 identical, 0 changed, 0 not re-runnable. The corpus hashes are equal (`cd34...`).
> **Verdict: equivalent, 0 differences.** Results made with 2.1.174 on these cases stand. To check your own results,
> run `gridsim breaking-change validate` on your journal with 2.1.175.

The replacement's CHANGELOG section gets one bullet: "Equivalence with 2.1.174: 0 differences over the release corpus
(record W-2026-001)." Its GitHub Release notes are that CHANGELOG section, so the line reaches the Release page too. A
withdrawn release's own Release page has its title prefixed "Withdrawn:" and a first line naming the entry.

### Where it lives

| Place | What | Why |
|---|---|---|
| `docs/releases/ledger.json` and `docs/releases/ledger/` in the repository | The record, both forms | Versioned, signed commits, shipped in the public flat commit, built into the docs site |
| CHANGELOG of the replacement | One bullet | Reaches the Release notes with no workflow change |
| The website | A "Release ledger" page generated from `ledger.json` | Where readers look |
| The MCP plugin, beside `RELEASE-COMMITS` | A copy of `ledger.json` | So the plugin can add a note to an answer from a withdrawn release |

The release workflow's file list is pinned ("Release holds exactly the shipped files",
`.github/workflows/release.yml:836-856`), so the ledger is not added as a Release file; the repository is its home.

### How the verifier and the plugin use it

The origin verifier ([origin-verifier.md](origin-verifier.md)) reads a pinned `ledger.json` (by SHA-256). A pass on a
withdrawn or patched release stays "verified origin" and gains the entry's one-line verdict; when the uploaded run's
key is in the companion file, the line is about that run ("this run is in the release corpus and was identical in
2.1.175"). The receipt records the ledger's SHA-256.

The binary never learns that it was withdrawn: `BuildStatus` stays a pure function of its own build metadata
(`src/GridSim.Core/Diagnostics/SupplyChain/BuildStatus.cs:30-38`) and a withdrawn binary still says `RELEASE`. The
MCP plugin's build check ([technical ch. 47, section 47.5](<../0047 MCP server design.md>)) adds the information, in the
same way a tuned run gets ` TUNED` appended to its build tag: an answer from a withdrawn release reads
`[RELEASE] WITHDRAWN` with a `ledger_note` in its evidence.

## Alternatives considered

- **Changelog prose only.** Readable but not checkable, and "no change" tends not to be written at all.
- **GitHub Security Advisories only.** Right for the risk, silent on results, and not every patch is a security fix.
- **Delete or hide the old release.** Breaks re-checking of every result made with it, and works against the
  continuity statement, which rests on published releases staying checkable against their source.
- **Attach the record to the Release as a file.** Needs a change to the pinned ship scope and the contract tests for
  every new kind of file; the repository already reaches the Release through the CHANGELOG.
- **Compare result hashes only, not field by field.** Enough to say "equal", but when something moves it gives no
  explanation; `breaking-change validate` gives both, and the corpus hash is kept as the one-number summary.

## Open questions for the owner

1. The two kinds: are "patched" and "withdrawn" the right pair, or is a third ("superseded", for an ordinary new
   release) wanted? Proposed: an entry only for patched and withdrawn, not for every release.
2. The corpus: which verbs and cases, and how long may it take inside the release run (the first release job already
   takes about 20 minutes with every large case)?
3. Where the corpus journals and result files are kept publicly, if at all: the repository is large already; a separate
   evidence repository is an option.
4. Every ledger change on `main` reaches users only through a public push, which is your call each time. Is a
   ledger-only flat commit acceptable outside the release cycle?
5. A detached signature over `ledger.json` as well as the signed commit?
6. Back-fill: entries for RC-1 to RC-5 (each was replaced by the next), or start from the next release?
7. The MCP build tag for a withdrawn release: `[RELEASE] WITHDRAWN` as proposed?

## Build plan

| Step | Size | Depends on |
|---|---|---|
| 1. The corpus file and a script that runs it with `--journal` | 2 days | owner's answer to 2 |
| 2. `gridsim-release-ledger/1`: schema, generator, canonical writer, tests (equal, explained, unexplained, mismatch between statuses and hashes) | 2 days | 1 |
| 3. Record the corpus journal in the release run (a step in `release.yml`, with its contract test) | 1-2 days | 1 |
| 4. The human page and CHANGELOG convention, docs | 0.5 day | 2 |
| 5. Dry run: RC-4 against RC-5 (which has breaking changes), to exercise `EQUIVALENT-EXCEPT` | 1 day | 2 |
| 6. Verifier and MCP plugin read the ledger | 1-2 days | 2, verifier step 2 |

In total about 8-10 days.
