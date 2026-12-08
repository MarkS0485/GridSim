# The origin verifier (design)

Status: design only, nothing built. Written against GridSim 2.1.174 (dev `main` at 271c71f9). File and line references
are to that commit.

The origin verifier is a tool, and optionally a public service, that answers one question about a GridSim output: was
it produced by a published GridSim release, from the inputs it names? Its pass verdict is **verified origin**. It says
nothing about whether the study, the case data or the conclusions are right.

## Problem

A GridSim output says which build made it. Each result document carries `buildStatus` (`RELEASE` or
`UNSUPPORTED BUILD`) beside the `tool` stamp `gridsim <version>+<commit>` (`src/GridSim.Cli/CliResultWriter.cs:251-253`),
the rpc `hello` carries `build_status` (`src/GridSim.Cli/RpcCommand.cs:471`), and the MCP evidence block carries the
build tag, case hash and result hash (`mcp/gridsim-mcp/server/gridsim_mcp/registry.py:170-190`). These markers are
deliberate and load-bearing.

They are also plain text. GridSim says so itself: the build status and the build hash are statements the binary makes
about itself from its metadata, not integrity proofs (`src/GridSim.Core/Diagnostics/SupplyChain/BuildStatus.cs:17-19`,
`BuildProvenance.cs:21-26`). Anyone can edit a JSON file to read `RELEASE`. A reader who receives a GridSim result in a
report, a consultation response or a court bundle has no way to check the claim short of installing the right release
and re-running the study by hand.

GridSim already has the hard part: results are bit-identical across runs, machines, operating systems and SIMD tiers,
and a release binary can be checked against `SHA256SUMS.txt` and its signed build-provenance attestation
(`.github/workflows/release.yml:858-874`). So the origin of an output can be proved the strong way: run the same request
on the release it names and compare every number to the last bit.

## Goals

- A verdict a non-specialist can read in one line, worded "verified origin", never "validated".
- Detail per marker only when the verdict is a pass. A failure says that it failed, not which part, so the verifier
  cannot be used as an oracle for building a convincing forgery.
- A receipt the user keeps, which anyone can re-check later, offline, with nothing stored by the service.
- No storage of uploads, no analytics, no third-party scripts, no logs of content.
- Upload rate limits and size limits that keep a public service affordable and hard to abuse.
- A clear rule for outputs from withdrawn releases (see the withdrawal record design,
  [withdrawal-record.md](withdrawal-record.md)).
- Kept visibly separate from `gridsim audit verify` and `gridsim compliance verify`.

## Non-goals

- Judging the engineering content. A verified-origin output can still come from a wrong case file.
- Proving when a result was made, or by whom.
- Checking outputs of unsupported builds beyond saying they are unsupported.
- Running plug-in code, live feeds or anything a re-run refuses today (the `CANNOT-REPLAY` list in
  [technical ch. 42](<../0042 Run journal and breaking-change validation.md>)).

## Definitions

- **Verified origin**: the verifier re-ran the request on the published release the output names and every compared
  field came out bit-identical.
- **Unsupported**: the output does not name a published GridSim release build, so there is nothing to check it against.
- **Not verified**: the output names a published release, but re-running its request on that release does not give
  this output.
- **Cannot check**: the verifier could not re-run the request (inputs missing, a verb that is never re-run, over the
  limits). This is not a failure, and the reason category is shown.

## How it differs from `audit verify` and `compliance verify`

| | Origin verifier | `gridsim audit verify` | `gridsim compliance verify` |
|---|---|---|---|
| Question | Did a published release produce this output from these inputs? | Has my audit log been edited, truncated or rewritten? | What does this binary say about how it was built? |
| Input | A result document plus its inputs | A local `gridsim-audit/1` log and its anchor | Nothing (the running binary) |
| Trust root | Published release binaries, `SHA256SUMS.txt`, the attestation, the release list | The hash chain and an anchor or public key you hold | The binary's own build metadata |
| Who runs it | Anyone, about anyone's output | The log's owner | Anyone with the binary |
| Code | A separate tool; not a `gridsim` verb | `src/GridSim.Cli/Program.cs:11979-11991` | `src/GridSim.Cli/Program.cs:2721-2735` |

The verifier is a separate program with its own name (see open questions) so that "verify" in GridSim keeps meaning
the two local checks it means today, and so the verifier can be run by people who do not use GridSim.

## Design

### What it accepts

1. A `gridsim-cli-result/1` document (the `--json` output of a verb, or the document inside an MCP answer).
2. Its inputs: either a bundled case name already in the document's `args`, or the case files. A run-journal entry
   (`gridsim-journal/1`, `src/GridSim.Core/Journal/JournalEntry.cs:97-122`) can be supplied instead of the bare
   document; its input SHA-256 values let the verifier check that the uploaded case files are the ones the run read.
   The verifier ignores the entry's absolute paths and working folder and never echoes them.

### The check, in order

1. **Form.** Parse with the same limits as `gridsim rpc` (UTF-8, duplicate names refused, nesting at most 64). A
   document that does not parse is "Cannot check: unreadable".
2. **Claim.** Read `tool` and `buildStatus`. If the status is not `RELEASE`, or the full commit is not in the list of
   published release commits, the verdict is **Unsupported** and the check stops. The list is the same one the MCP
   plugin ships as `RELEASE-COMMITS` ([technical ch. 47, section 47.5](<../0047 MCP server design.md>)).
3. **Binary.** Take the named release's linux-x64 CLI archive from the verifier's local copy of the release files,
   each checked once, when it is added, against `SHA256SUMS.txt` and `gh attestation verify`. The verifier never
   downloads a binary at check time.
4. **Re-run.** Run the request as `breaking-change validate` re-runs a journal entry: a fresh process, a scratch folder,
   outputs redirected, no plug-ins, no network (technical ch. 42, "One child process per entry"). A result made on
   Windows or macOS is re-run on Linux, which relies on GridSim's cross-platform bit identity; the release CI matrix is
   what proves that.
5. **Compare.** Compare the re-run's document with the uploaded one using the `result-diff` rules (identical IEEE
   doubles only; `src/GridSim.Cli/ResultDiffCommand.cs:10-17`). The `tool` and `buildStatus` fields are compared too,
   since they are the claim. The `args` field is compared after output paths are normalised.
6. **Withdrawal.** Look the release up in the release ledger (withdrawal record design). This never changes a pass to a
   fail; it adds a line to the verdict.
7. **Receipt.** On every verdict except "Cannot check", issue a receipt.

### Per-marker detail, only on a pass

On a pass the verifier shows each documented marker it checked and what it found: the build status, the version and
full commit, that the commit is a published release, the release archive's SHA-256 and its attestation, the case hash,
the result document's SHA-256, and "every number identical (N values compared)". On "Not verified" it shows one line
and no detail: no field names, no first difference, no count. The user who made the output can find the difference
themselves with `gridsim result-diff` on their own machine; a forger gets nothing to iterate on.

### The receipt

The receipt is a small JSON document (`gridsim-origin-receipt/1`) the user downloads and keeps. The service keeps no
copy.

```json
{
  "schema": "gridsim-origin-receipt/1",
  "verdict": "verified-origin",
  "document_sha256": "<SHA-256 of the uploaded document bytes>",
  "inputs_sha256": ["<SHA-256 of each input file, sorted>"],
  "release": { "version": "2.1.174", "commit": "<40 hex>", "archive_sha256": "<from SHA256SUMS.txt>" },
  "ledger": { "status": "current", "ledger_sha256": "<SHA-256 of the release ledger used>" },
  "verifier": { "version": "1.0.0", "key_id": "<key fingerprint>" },
  "checked_utc": "2026-11-29T12:00:00Z",
  "signature": "<ECDSA P-256 over the canonical JSON of every member above>"
}
```

Re-checking needs no service:

1. Hash your copy of the output: its SHA-256 must equal `document_sha256`.
2. Check `signature` with the verifier's published public key (the key list lives in the GridSim repository and on the
   docs site, with validity dates; ECDSA P-256 is what `gridsim audit keygen` already uses).
3. Optionally re-run the verifier (online or offline) on the same output: the verdict is a pure function of the
   output, its inputs, the release binary and the ledger, so it comes out the same, apart from a ledger change since.

The receipt holds hashes, not content, so it can be shared without sharing the study. A static receipt-check page
(plain JavaScript and the browser's WebCrypto, no third-party code) does steps 1 and 2 in the browser, with nothing
uploaded.

### Withdrawn releases

A withdrawn release stays checkable: its binaries are kept and the verdict is still "verified origin", because the
output did come from that release. The verdict gains one line from the release ledger, for example "This release was
withdrawn on 2026-12-03 (record W-2026-001). Re-run under 2.1.175 gave 0 differences over the release corpus." When the
uploaded run is itself in the release corpus, the line names that run's own result. A release whose ledger entry says
results changed says so and links the entry. The receipt records the ledger status and the ledger's SHA-256 at the time
of the check.

### Threat model

| Threat | Mitigation |
|---|---|
| An edited result claims `RELEASE` | The verdict rests on the re-run, not on the label. |
| A self-built binary of a release commit with changed source | The re-run uses the published archive, checked against `SHA256SUMS.txt` and the attestation. |
| Probing the verifier to learn what a forgery must match | No detail on failure; rate limits; the same one-line answer for every kind of mismatch. |
| A forged receipt | Signature over canonical JSON; public keys published with validity dates; a revoked key is listed with its revocation date. |
| A leaked signing key | The key is held offline beside the service's deploy keys and backed up like every other key; rotation publishes a new key and a revocation entry; old receipts stay checkable against the dated key list. |
| Resource exhaustion (large or slow cases) | Size limits, a CPU and memory budget per check, one queue with a fixed depth, 429 with `Retry-After` beyond it. |
| Hostile input files | The parse limits of `gridsim rpc`; the re-run is a child process in a sandbox (read-only root, no network, a scratch folder deleted after the check); no plug-ins, ever. |
| Sensitive network data in uploads | Processed in memory and a scratch folder only, deleted at the end of the check; nothing logged but counters; an offline tool for anything confidential. |
| Impersonation of the service | Receipts are checked against the published key, not against the site that issued them. |

### Limits on the hosted service

| Limit | Value proposed |
|---|---|
| One result document | 16 MiB (the `gridsim rpc` line bound) |
| Inputs per check, in total | 64 MiB; bundled case names cost nothing |
| Re-run budget | 120 s CPU, 2 GiB memory; over it is "Cannot check: too large for the hosted verifier, use the offline tool" |
| Checks per client | 10 a minute and 100 a day, counted in memory against a keyed hash of the address with a key that changes daily; counters are dropped when the window closes |
| Queue | 8 checks running, 32 waiting; beyond that 429 |

The offline tool has no limits beyond the machine's.

### API sketch

```text
POST /v1/check            multipart: document (required), journal_entry (optional), input files (optional)
  200 {"verdict": "verified-origin" | "not-verified" | "unsupported" | "cannot-check",
       "reason": "<category, only for cannot-check>", "detail": [ ... only for verified-origin ... ],
       "ledger_line": "<only for a withdrawn or patched release>", "receipt": { ... }}
  413 over a size limit   422 unreadable   429 rate limited (Retry-After)
POST /v1/receipt          the receipt and, optionally, the document: signature and hash check only
GET  /v1/keys             the verifier's public keys with validity and revocation dates
GET  /v1/releases         the release list and ledger the verifier uses, with their SHA-256
```

No endpoint returns anything about another user's check, because there is nothing kept to return.

### User-facing wording

- Pass: "**Verified origin.** This output was produced by GridSim 2.1.174 (RELEASE, commit 1a2b3c4d). We re-ran it on
  that release and every number matched to the last bit."
- Fail: "**Not verified.** This output does not match what the release it names produces from these inputs. We do not
  say which part differs."
- Unsupported: "**Unsupported.** This output does not name a published GridSim release build, so there is nothing to
  check it against."
- Cannot check: "**Cannot check.** The case files this run read are needed." (or: "This kind of run cannot be re-run
  here." / "Too large for the hosted verifier: use the offline tool.")
- Footer on every page: "Verified origin says where an output came from. It does not say the study or its data are
  right. Nothing you upload is kept. This page uses no analytics."

### Privacy

Uploads live in memory and in one scratch folder per check, and both are gone when the answer is sent. There are no
content logs, no request bodies in error reports, and no analytics, telemetry or third-party scripts, on the service or
on its page. If the page is served from the GridSim website, its path must be excluded from the website's analytics
injection; otherwise it must live on its own host. The receipt is the only record, and the user holds it.

### Deployment options

| Option | What runs where | Notes |
|---|---|---|
| A. Offline tool only | A .NET 10 console program shipped with the release files; the user supplies or downloads release archives | No service, no privacy question; needs a GridSim-literate user |
| B. A + a static receipt checker | A static page (docs site or website) that checks receipts in the browser | No server; covers the common case of a reader checking someone else's receipt |
| C. B + a hosted re-run service | A container (built from the CLI image work in `Dockerfile.cli`) on a small Linux VM or a container platform, behind a rate-limiting edge | Needs an operator, a signing key on the host and a budget; Cloudflare Workers alone cannot run the .NET re-run, so the Worker would only front a container |
| D. A GitHub Actions workflow the user runs in their own fork | The workflow re-runs and attaches a receipt | Free and auditable, but needs a GitHub account and publishes the inputs to the fork |

Recommended order: A and B first, C only if there is demand.

## Alternatives considered

- **Check the label only** (status, commit in the list). Cheap, but it proves nothing: the label is text. Kept only as
  the first step that decides "Unsupported".
- **Sign every result inside GridSim.** A signing key inside a downloadable binary is not secret, so a signature proves
  nothing more than the label does, and it would need a key on every user's machine. Rejected.
- **A transparency log of checks** (Sigstore-style). It makes receipts checkable without a key, but it publishes the
  hash of every checked document and the time it was checked, which is a record kept by someone. Rejected as the
  default.
- **Show the first difference on failure.** Helpful to honest users, and a free oracle for forgers. `result-diff` on
  the user's own machine gives the honest user the same thing.
- **Make it a `gridsim verify` verb.** It would collide with `audit verify` and `compliance verify`, and it would ask
  readers to install GridSim to check someone else's work.

## Open questions for the owner

1. The name: "GridSim origin check" (`gridsim-origin`), or another? It must not be `verify` alone.
2. Offline tool and receipt checker only (A + B), or also a hosted service (C)? If hosted, where, and who pays?
3. Who holds the receipt signing key, and is it a new key pair kept with the other release keys?
4. Does the hosted service accept user case files, or bundled cases only?
5. Should `checked_utc` be in the receipt? It is useful, and it is the one member that is not a pure function of the
   inputs.
6. Is the verifier's source public like the rest of GridSim?
7. The verdict wording for a withdrawn release whose ledger says results changed: keep "verified origin" with a warning
   line (proposed), or a separate verdict?

## Build plan

| Step | Size | Depends on |
|---|---|---|
| 1. Test vectors: genuine, edited, unsupported, withdrawn and over-limit outputs, with expected verdicts | 1 day | - |
| 2. The offline tool: parse, claim, binary check, re-run through the journal re-run code, compare through `ResultDiff` | 4 days | 1 |
| 3. Receipts: canonical JSON, signing, offline check, key list format, tests | 2 days | 2 |
| 4. Release list and ledger feed produced by the release workflow | 1 day | withdrawal record step 2 |
| 5. Static receipt-check page, no third-party code | 1-2 days | 3 |
| 6. Hosted service (only if chosen): container, sandbox, limits, queue, 429s, load test | 4-5 days | 2, 3 |
| 7. Docs: a user manual section and the wording above | 1 day | 2-5 |

Options A and B: about 10 days. With the hosted service: about 15 days.
