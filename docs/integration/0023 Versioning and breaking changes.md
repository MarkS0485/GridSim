# 23. Versioning and breaking changes

A service that stores GridSim answers needs to know when a new GridSim build would give a different one. GridSim says
so explicitly: every change that moves a result is labelled and recorded in a machine-readable map, and a tool re-runs
stored work on a new build and explains every difference. This chapter covers the version numbers, the release
candidates, what a breaking change covers, and how to check stored results.

## Version numbers

One version for the whole repository, `<Version>` in `Directory.Build.props`: every assembly, the CLI, the web host and
the package carry it, and a test fails the build if any project sets its own. `BuildInfo.Version` reads it at run time;
`BuildInfo.InformationalVersion` adds the full commit (`2.1.174+ffe9f8a2...`). The first number is the **major
version**: a Commercial Code Licence covers every release of its major version (chapter 3).

Releases are published as release candidates first, tagged `v<version>-RC-<n>`; each has a release record at the
repository root (`RC5.md` for RC-5) and a section in `CHANGELOG.md`.

## What a breaking change covers

| Change | How it is announced |
|---|---|
| A result moves (any bit of any number a verb or study returns) | `BREAKING CHANGE (Bnn)` in `CHANGELOG.md`, with the size of the move, and an entry in `src/GridSim.Core/Journal/breaking-changes.json` |
| A file format changes | A new schema label (`gridsim-result/1`, `gridsim-rpc/2`, `gridsim-mcp-record/1`, ...); readers refuse labels they do not know |
| A wire protocol changes | A new protocol level; the old one stays byte for byte (chapter 17) |
| The public .NET API changes | A `CHANGELOG.md` entry under Changed, Deprecated or Removed |

The map names each breaking change's scope (the verbs, options and input formats it affects), its claimed effect on the
fields it moves (a bound, an exact transform or a qualitative transition) and the tests that pin it. Identifiers are
never reused. A change that only reorganises code leaves every number unchanged to the last bit, and GridSim proves that
with exact comparisons before it ships.

## Checking stored results against a new build

Three tools, from the narrowest to the widest:

- **Your own pins.** The sample's golden hashes (chapter 14) fail on the first build that moves those states. Re-pin only
  when the CHANGELOG names a breaking change that covers the move.
- **`gridsim result-diff a.json b.json`** compares two result documents member by member; a number is the same only when
  it is the identical double, and each difference is reported with its distance in units in the last place. Exit 0 when
  equal, 3 when they differ. Use it on the documents `run-verb` returns (chapter 18).
- **`gridsim breaking-change validate`** re-runs the jobs of a run journal on the current build, compares every output
  field bit for bit, and gives each job a status: `IDENTICAL`, `CHANGED` (with every moved field, its largest difference,
  and the recorded breaking change that explains it, or none), `CANNOT-REPLAY` (with the reason) or
  `SKIPPED-SAME-BUILD`. Switch the journal on (`--journal`, `GRIDSIM_JOURNAL`) before you upgrade.

For an in-process service, the equivalent is the sample's reproduction endpoint (chapter 11) run over a stored set of
evidence blocks on the new build: every `match: false` with `sameBuild: false` should be explained by a `BREAKING CHANGE`
whose scope covers the request.

## See also

- [Technical ch. 42, Run journal and breaking-change validation](<../technical/0042 Run journal and breaking-change validation.md>)
- [User manual ch. 19, result-diff](<../manual/0019 CLI reference.md#result-diff>)
- [User manual ch. 19, breaking-change](<../manual/0019 CLI reference.md#breaking-change>)
- [CHANGELOG.md](../../CHANGELOG.md)
