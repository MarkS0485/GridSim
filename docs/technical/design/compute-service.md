# Compute service: design and build plan

Status: phases 0 (2.1.178), 1 (2.1.179), 2 (2.1.180), 3 (2.1.181), 4 (2.1.182), 5 (2.1.183) and the decision-free part of 6 (2.1.184) built, [ch. 51](<../0051 Integrity checking.md>) for phase 3; [ch. 50](<../0050 Compute job contract and batch hash.md>). The rest of phase 6 waits for the decisions listed below.

The compute service runs GridSim study-case batches on machines a site already owns, on its local network. It returns
the same bytes whichever machines ran which jobs. Two concept manuals written in a role-play exercise (the Compute
Service manual and the Integrity manual) are design inputs only. Both said they were "implemented" in user manual
chapters 41 and 42. They were not, and those chapters do not exist. This note records what the owner decided and the
order of work.

## Decided by the owner

- **Standalone is plain GridSim, unchanged.** The service adds nothing to it and needs nothing from it. A standalone
  `gridsim study-case` run is the reference result. Every job run through the service must give the same batch hash as
  the same study run standalone.
- **Two new programs.** `GridSim.Compute.Server` receives jobs, queues them, manages storage and collects results. It
  does no arithmetic. `GridSim.Compute.Client` computes for the server: it claims a partition, runs it and returns the
  results.
- **The CLI only submits and pulls.** `gridsim compute submit | status | fetch | cancel`. `status` polls the server, and
  `fetch` pulls the merged result.
- **Local networks only.** Bindings follow the rest of GridSim: loopback by default, private ranges (RFC 1918, IPv6 ULA,
  link-local) only behind an explicit flag, and public addresses never. Clients dial out to the server, and the server
  never connects to a client.

## Recommendations taken (open to revision)

| # | Topic | Taken |
|---|---|---|
| 1 | Security on the LAN | Mutual TLS for clients, with a site CA made by the server's setup command; server TLS plus token files for CLI users; no TLS on loopback |
| 2 | Builds | Pre-installed on each client; a client whose build or .NET major differs from the contract is not eligible |
| 3 | Verification | Jobs before the trust phase are labelled unverified; acceptance retention is blocked until then |
| 4 | Shared types | In `GridSim.Core` (`GridSim.Core.Compute`), so there are exactly two new projects |
| 5 | Hosting | Console programs; a systemd unit and a Task Scheduler task are documented (manual ch. 41). A built-in Windows Service host needs a first package reference and waits for a decision |
| 6 | Partition size | 64 jobs, fixed in the contract (`--partition`) |
| 7 | Exit codes | The ch. 19 table, unchanged |
| 8 | How the client computes | It runs the installed `gridsim study-case --range` as a child process, so its bytes are exactly standalone's |
| 9 | Job progress | The CLI polls, with back-off |
| 10 | Integrity references | Generated on the build box at release and checked on one independent machine; a mismatch blocks the release |
| 11 | Hash chains | One shared chained-JSONL helper in Core for the audit log, passports and the integrity journal, before integrity is built |
| 12 | Integrity claims | A reproducibility and commissioning check only; no fault-detection claims until it has caught a fault |

## Phases

| Phase | Delivers | Acceptance |
|---|---|---|
| 0 (built) | Canonical JSON, the `gridsim-job/1` contract, the partition cut, the batch hash, `study-case --range`, `--partition`, `--dry-run` and `batch.json` | Every cut of a study into ranges reproduces the full run job for job and rebuilds its batch hash; golden contract id and batch hash |
| 1 (built) | Server and client on one machine over loopback; submit, status, fetch, cancel; leases, retries, restart recovery | The service's batch hash equals standalone for 1, 2 and 4 clients; a killed client's partition is retried with the same hash |
| 2 (built) | LAN pool: private-range binds, TLS and client certificates, enrolment, host states, audit log entries, service hosting | Two machines give the standalone hash; a public bind exits 2; a foreign certificate is refused |
| 3 (built) | `gridsim integrity` as a standalone verb: workload sets, shipped references, the execution contract, a hash-chained journal | Shipped references reproduced on Windows and Linux; a tampered journal fails `show --verify` |
| 4 (built) | Trust in the pool: commissioning, bit-identity classes, sampled cross-host verification, suspect hosts | A fault-injecting client is caught and its result kept |
| 5 (built) | Workstation policies: time windows, owner presence, yielding at a job boundary, ceilings | An owner's return loses at most one job and leaves the hash unchanged |
| 6 | Later: other verbs, replay across builds, Python and MCP clients, licence routing, quotas, GPU tiers B and C, tenants, standby | Specified when reached |

## Overlap with model passports

Passports ([ch. 49](<../0049 Model passports.md>)) are a separate piece of work. The job contract names models by the
SHA-256 of their files, as `study-case` already does. A passport's model digest can be added to job evidence later. The
passport file's hash chain is the pattern the integrity journal will share (recommendation 11). No phase waits on
passports.

## The owner's phase 6 decisions (2026-12-08)

- **Licences** are issued site-wide, and each compute client's own `gridsim` applies the installed licence as any run
  does. Nothing is routed by licence.
- **No quotas or fair share.** The service is for overnight runs crunching large work sets, not shared daytime
  capacity. `submit --priority` is the scheduling control.
- **The rest is left to judgment,** within what GridSim is at its core: no dependencies, bit-for-bit identical and
  deterministic.
  - Built: a Python client over the CLI (standard library only, no network code of its own).
  - Held back:
    - GPU tiers, which are not bit-identical to the CPU;
    - a built-in Windows service, tenants and a standby, which would need packages or new trust boundaries;
    - replay across builds and other verbs, which have no overnight need yet.

## Phase 6: what is built and what each remaining piece needs

| Piece | State | What it needs |
|---|---|---|
| `compute replay` (same contract) | Built (2.1.184) | - |
| Job priorities | Built (2.1.184) | - |
| Other per-case verbs (`pf`, `nminus1`, `iec60909` per case) | Not built | A contract per verb, and a decision on how a batch of cases for a verb other than study-case is described |
| `replay --build` across builds, with `breaking-change` verdicts | Not built | Clients of the new build, and how verdicts (EXPLAINED, UNEXPLAINED, UNBOUNDED) are reported per job |
| Journal bundle for `breaking-change import` | Not built | The per-job `gridsim-journal/1` lines a client would record |
| Python client | Built (2.1.185): `gridsim.Compute`, over the CLI, standard library only | - |
| MCP client | Not built (judgment) | The MCP server stays local; it does not reach a compute server |
| Licence routing | Not needed (owner) | Licences are site-wide; each client's gridsim applies the installed licence |
| Quotas and fair share | Not wanted (owner) | `submit --priority` is the scheduling control |
| GPU tiers B and C | Held back (judgment) | Not bit-identical to the CPU; revisit once GPU hardware is measured |
| Tenants | Held back (judgment) | One server per tenant works today |
| Server standby | Held back (judgment) | The server restarts from its data folder; a backup is a file copy |
| Integrity diagnostic build (`--stage-digests`) | Not built | A development-only build configuration |
