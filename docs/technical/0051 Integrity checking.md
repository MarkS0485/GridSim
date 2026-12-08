# 51. Integrity checking

`gridsim integrity` is phase 3 of the compute service ([design note](design/compute-service.md)). It runs fixed
known-answer workloads and checks that this machine reproduces, bit for bit, the digests a reference host produced for
the same build. It answers one narrow question: did this machine, running this build under this contract, reproduce the
expected bits on this run? It is a reproducibility and commissioning check (design decision 12). It makes no claim to
detect faulty hardware.

The code is in `src/GridSim.Core/Integrity/`, `src/GridSim.Core/Compute/ChainedJsonl.cs` and
`src/GridSim.Cli/IntegrityCommand.cs`. The tests are in `tests/GridSim.Tests/ComputePhase3IntegrityTests.cs`. The user
manual is [ch. 42](<../manual/0042 Integrity checking.md>).

## Workloads (`IntegrityWorkloads`)

| Set | Workload | Runs | Declared threads |
|---|---|---|---|
| `core/1` | `case118-newton` | `gridsim pf case118` | 1 |
| `core/1` | `case118-nminus1` | `gridsim nminus1 case118` | 1 |
| `lin/1` | `pf-300` | `gridsim pf case300` | 1 |
| `lin/1` | `pf-1354` | `gridsim pf data/matpower/pegase/case1354pegase.m` | 1 |
| `iter/1` | `fdxb-300` | `gridsim pf case300 --engine fdxb` | 1 |
| `iter/1` | `gs-118` | `gridsim pf case118 --engine gs` | 1 |
| `reduce/1` | `reduce-fixed-tree` | In process: sums of 2^20 seeded doubles in a pairwise tree | 1 |
| `reduce/1` | `reduce-parallel-chunk` | In process: 64 chunk sums on the threads given, combined in chunk order | 1, 2, 4, 8, 16 |

The concept design named `newton/1` workloads that digest each iteration's mismatch. No verb exposes per-iteration
mismatches, so the built set is `iter/1`: two iterative engines that make many cheap passes.

A CLI workload runs as a `gridsim` child process of the same build. With `--core`, the child's processor affinity is
set to the listed logical cores, on Windows and Linux. Each repeat is a new process, and so a fresh solve.

### Canonical output

The output is the verb's `gridsim-cli-result/1` document (`--json`). Every field the `breaking-change` volatile-field
list marks as build identity, run identity or timing is removed (`$.tool`, `$.args`, `$.buildStatus`, `$.timings` and
the rest), so one list serves both features. Members are sorted at every level, and numbers are kept as the round-trip
text GridSim wrote. The result is compact UTF-8, and its SHA-256 is the workload's digest.

A reduction's output is a short document holding its sums as 64-bit patterns in hex.

## Reference sets (`IntegrityReferences`, `gridsim-integrity-references/1`)

A reference set holds, for one build (`InformationalVersion`), .NET major and SIMD tier:

- each workload's digest;
- its canonical document, so that a divergence can name the first differing value and its distance in ulps;
- the SHA-256 of each input it read. A bundled case is hashed as the resource inside the build (`resource:<name>`).

The set's id is the SHA-256 of its build, runtime, tier and each workload's id and digest. Parsing checks every digest
against its document, so a damaged set is refused.

`gridsim integrity references --out <file>` makes a set on the machine it runs on. It runs every workload twice and
refuses if a workload gives two digests. A release build carries its set as the embedded resource
`GridSim.Core.integrity-references.json`, embedded when `src/GridSim.Core/Integrity/integrity-references.json` exists at
build time. A development build carries none, and the verb then asks for `--references`.

A set is never regenerated to make a divergence go away. A numerical change is a breaking change with a new set.

## The execution contract

A repeat is eligible only when every row holds. Otherwise it is `Outside contract`, nothing is run, and the reason is
journalled with a stable code.

| Code | Holds when |
|---|---|
| `no-reference`, `workload-version` | The set has this workload, at this version |
| `build-mismatch` | The set's build is this build, version and commit |
| `runtime-mismatch` | The set's .NET major is this runtime's |
| `unsupported-build` | This build is `RELEASE`, or `--allow-unsupported-build` was given (development checks only, never class-eligible) |
| `threads-not-declared` | `--threads` is one the workload declares |
| `simd-tier` | Contract `default`: the set's SIMD tier is this host's (`any-simd` waives this) |
| `known-exception` | The CPU is not first-generation AMD Zen (vendor AuthenticAMD, family 23, model 1, 17 or 32, as the OS reports) |
| `input-differs` | Every input file's SHA-256 is the one the reference read |

The host's CPU identity comes only from the OS's own fields:

- **Windows:** the registry's processor `Identifier` ("Family 23 Model 1 Stepping 1"), `VendorIdentifier` and `Update Revision`.
- **Linux:** `/proc/cpuinfo`.

The brand string is recorded as text and never parsed. A CPU the OS does not identify is `unknown`. Its comparison
is made, and a divergence there is for the operator to classify.

## Outcomes and the verdict

Each repeat ends `Reproduced`, `Divergent`, `Outside contract` or `Inconclusive`.

- **Inconclusive:** the child exited with a code other than 0 or 3, wrote no result, or ran over 10 minutes.
- **Divergent:** the journal keeps the first differing field, the number of values and fields affected, the largest
  distance in ulps and the largest absolute difference. It uses `ResultCompare` from `breaking-change validate`. For a
  reduction, the hex patterns are compared as doubles. `divergences/<seq>-<workload>.json` keeps the observed document
  in full.

The verdict is the worst outcome present, in the order Divergent, Inconclusive (including an interrupted run), Outside
contract, Reproduced. Outside-contract repeats do not spoil a verdict that has at least one eligible repeat. A run
with no eligible repeat is `Outside contract`.

The exit codes:

| Exit | Meaning |
|---|---|
| 0 | `Reproduced` |
| 3 | Any other verdict |
| 1 | An input or environment problem: no reference set, a damaged set, an unusable journal folder |
| 2 | A usage error, including `--gpu` |

`class_eligible` is true only when all of these hold:

- the verdict is `Reproduced`, with no outside-contract repeat;
- the run covered every workload, at least 25 repeats;
- the soak lasted at least 30 minutes;
- the build is `RELEASE`.

The two-session rule and expiry belong to commissioning in the pool (phase 4).

## The journal (`gridsim-integrity/1`)

The journal is a folder holding these files:

| File | Contents |
|---|---|
| `manifest.json` | The canonical JSON record of the run: build, status, runtime, contract, reference set, workloads, repeats, threads, cores, soak, and whether unsupported builds were allowed. |
| `host.json` | The host record and the host pseudonym. |
| `runs.jsonl` | One chained line per repeat, written and flushed as the run goes. |
| `summary.json` | Written at the end, with the counts, the verdict, `lines` and `journal_head`, the last line's hash. |
| `divergences/` | The divergence evidence, never aged out. |

`runs.jsonl` uses the shared chained format `ChainedJsonl`, design decision 11. Each line is canonical JSON with `seq`
and `prev`, the SHA-256 of the previous line. The first line's `prev` is the SHA-256 of `manifest.json`'s bytes.

`show --verify` passes only when the chain verifies from the manifest and the summary closes it at the same line count
and head hash. So an edited, inserted, reordered or removed line, or a cut tail, fails. A journal with no summary (an
interrupted run) shows its intact lines and verdict `Inconclusive`, and `--verify` exits 3.

The audit log and the model passport keep their own published formats. `ChainedJsonl` is the format for new records.

Unknown is written as `unknown`, never guessed or left out. The operating conditions (temperature, clock, throttling,
free memory) are all `unknown` in this version. The host pseudonym is `h-` and the first 12 hex digits of the SHA-256
of a local salt and the machine name. The salt lives in `%APPDATA%/GridSim/integrity.salt` (or the platform
equivalent), is made on first use, and may be deleted.

`export` writes one file only when asked. `--omit` drops named fields, dotted for nested ones (`host_pseudonym`,
`cpu.brand`). The journal holds no case data beyond digests and the documents of divergent repeats, no user name, no
network address and no path outside its folder.

## Differences from the concept design

| Concept | Built | Why |
|---|---|---|
| `--journal <dir>` | `--journal-dir <dir>` | `--journal <file.jsonl>` is GridSim's global run-journal switch, taken before any verb sees it |
| `--json`, `--csv`, `--out` through the shared result writer | `summary.json` in the journal | Adding a writer verb puts it in the `breaking-change` census, and integrity is a hardware verb that validate never re-runs |
| `newton/1` with per-iteration digests | `iter/1` (fdxb, Gauss-Seidel) | No verb exposes per-iteration mismatches |
| Temperature, clock, memory read from the OS | `unknown` | Not read portably in this version; never guessed |
| Development diagnostic build (`--stage-digests`, `diff-stages`) | Not built | Phase 6 |

## Limits

- A pass says that the sampled workloads reproduced on this run. It is not a health check.
- Coverage is FP64 arithmetic along GridSim's own solve paths. Faults outside them pass.
- The tests run on a development build against a set made by the same machine. Cross-machine reproduction is shown on
  real machines.
