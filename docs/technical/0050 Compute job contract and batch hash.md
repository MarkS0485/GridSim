# 50. Compute job contract and batch hash

This chapter specifies phases 0 to 2 and 4 to 6 of the compute service (phase 3, `gridsim integrity`, is ch. 51). Phase 1 (the server, the client and `gridsim compute`)
is specified under [Phase 1](#phase-1-server-client-and-the-compute-verbs). Phase 0 is the identities that let a study-case batch be cut into pieces,
run anywhere and put back together with a proof that nothing changed. Phase 0 adds no server and no client. It adds:

- canonical JSON (`CanonicalJson`), the byte form that identities are hashed over;
- the job contract, `gridsim-job/1` (`JobContract`), and its contract id;
- the partition cut (`JobPartitions`, `JobRange`);
- the batch hash, `gridsim-batch/1` (`BatchHash`);
- three `study-case` flags (`--range`, `--partition`, `--dry-run`) and one new output file, `batch.json`
  (`gridsim-studycase-batch/1`).

The code is in `src/GridSim.Core/Compute/` and `src/GridSim.Cli/StudyCaseCommand.cs`. The tests are in
`tests/GridSim.Tests/ComputePhase0Tests.cs`. The service design and the phases still to build are in
[design/compute-service.md](design/compute-service.md).

## The per-job result hash

A study-case job writes one result file, `jobs/<NNN>-<scenario>.<instant>--<study>/result.json`. The run manifest
already records the SHA-256 of its bytes (`resultSha256`). That digest is the per-job hash. No field has to be masked
before hashing:

- the result file holds no time, host name, path outside the run folder or command line;
- elapsed times and reuse decisions go to `evidence.json`, which is not hashed;
- the file names the build (`provenance.engine`), and the build is part of the contract, so this field is the same for
  every run under one contract.

So the `VolatileFields` mask of `breaking-change` is not needed here. It stays the mask for comparing runs across builds.

A job's result does not depend on which other jobs run in the same process, in which order, or how many at once
(`--parallel`). `R401StudyCaseCliProcessTests` already pins serial against parallel. `ComputePhase0Tests` pins a job run
inside a range against the same job in a full run, byte for byte.

## Canonical JSON

`CanonicalJson.Encode` turns a JSON value into one byte sequence:

- UTF-8, no byte-order mark, no whitespace, no trailing newline;
- object members sorted by name in ordinal (UTF-16 code unit) order, at every level; two members of one name are refused;
- array elements in the given order;
- strings escaped only where JSON requires it (quote, backslash, control characters), so other text is written as itself;
- values limited to strings, `true`, `false`, `null` and integers that fit in 64 bits. Any other number is refused.

The integer-only rule is deliberate. No identity can then depend on how a floating-point value is formatted. A future
contract field that needs a real number must carry it as a string of its exact 64 bits, as the passport does.

## The job contract, `gridsim-job/1`

A contract names everything that can change a bit of a batch's results. Inputs are named by SHA-256, in lower-case hex
with a `sha256:` prefix:

| Member | Value |
|---|---|
| `schema` | `"gridsim-job/1"` |
| `method.verb` | `"study-case"`, the only verb with a contract in this version |
| `model.studyCase` | SHA-256 of the study-case document's bytes |
| `model.masterBundle` | the master case's bundle digest (the study case's `master.case.sha256`) |
| `model.groups` | SHA-256 of the groups document's bytes, or `null` |
| `build.version` | the informational version, `2.1.178+<commit>` |
| `build.status` | `RELEASE` or `UNSUPPORTED BUILD` (`BuildStatus`; [integration ch. 3](<../integration/0003 Runtimes, packages and licences.md#what-the-host-sees-the-build-status>)) |
| `runtime.dotnet` | the .NET major version; bit-identity holds for one build on one .NET major ([ch. 46](<0046 Determinism - specification and evidence.md>)) |
| `precisionTier` | `"A"` only ([ch. 48](<0048 Precision tiers.md>)) |
| `partitioning.jobsPerPartition` | 1 to 100,000; default 64 |
| `verification.policy` | `"none"` only; cross-host verification is a later phase |

The **contract id** is `sha256:` followed by the lower-case hex SHA-256 of the contract's canonical bytes. The test
`Golden_contract_text_and_id` pins one contract's canonical text and its id. The id was computed independently with
Python's `hashlib`. `Every_contract_field_moves_the_id` checks that changing any member changes the id.

The machine, the time, the output folder and `--parallel` are not in the contract, because none of them changes a result
bit. The partition size is in it, even though it changes no result bit either, so that every party to a job cuts it the
same way.

## Partitions and ranges

A batch's jobs are numbered 1 to N in expansion order (scenario, then instant, then study, as ch. 19 describes).
`JobPartitions.Cut(N, size)` cuts them into consecutive runs of `size` jobs, with the last holding the rest. The cut
depends only on N and the size, so one machine or twenty cut a job the same way. A range is written `first..last`, both
1 or more and `first` not above `last`. There is no sign, space or leading zero, and one job is written `n..n`.

## The batch hash, `gridsim-batch/1`

The batch hash stands for every job result of a batch, or of a range of it, in order. It is the SHA-256 of this UTF-8
text, written `sha256:<64 lower-case hex digits>`:

```
gridsim-batch/1
<ordinal>\t<result sha256>      one line per job, ordinals strictly increasing, each line ended by \n
```

Ordinals are decimal with no leading zero. The per-job digests are the result-file digests above. Which machine ran which
job is not in it. So the hash over the union of the ranges equals the hash of one full run. The test
`Range_runs_reproduce_the_full_run_job_for_job_and_rebuild_its_batch_hash` shows this for two different cuts of a
three-job study. `Golden_batch_hash` pins one value computed outside GridSim.

## `study-case` changes

- `--range FIRST..LAST` runs only jobs FIRST to LAST. The run manifest, summary and `batch.json` list only those jobs, and
  the summary adds the line `range FIRST..LAST of N jobs`. Every case is still resolved and validated, so a range run
  refuses exactly what a full run refuses. A range past the last job exits 2 before anything is written.
- `--partition N` sets the contract's partition size (default 64).
- `--dry-run` expands and validates the study case, then prints the contract id, the build, the job count and the cut. It
  runs no job and writes no file. It refuses `--out`, `--parallel`, `--max-jobs` and `--range`.
- `batch.json` (`gridsim-studycase-batch/1`) is written in every run, before `run-manifest.json`. It holds `contractId`, the
  `contract` itself, `jobCount`, the `range` covered (`1..N` for a full run), `complete` (true when every listed job
  completed), `batchSha256` (null unless complete) and `jobs` (ordinal, id, state and result digest of each). A partial
  run therefore never carries a batch hash.

A full run's existing outputs are unchanged byte for byte. `batch.json` is a new file beside them. It is the same in two
runs of one build, so the run-against-run comparisons in `R401StudyCaseCliProcessTests` and the volatile-field census of
`breaking-change` hold.

## Limits

- Only `study-case` has a contract. Other batch verbs come in a later phase.
- Each range run resolves every case of the study, not only those in its range. This costs expansion time, but no solve.
- The contract names the build and runtime of the machine that made it. A machine with another build cannot run the
  contract. It can only make its own, which has another id.
- Phase 0 proves nothing about another machine. Phase 1 runs on one machine; the LAN pool and cross-host verification
  are later phases.

## Phase 1: server, client and the compute verbs

Phase 1 adds two programs and one CLI verb. Everything runs on loopback.

| Part | Code | Does |
|---|---|---|
| `GridSim.Compute.Server` | `src/GridSim.Compute.Server/` | Receives jobs, queues them, stores inputs and results by SHA-256, leases partitions, collects results. Solves nothing. |
| `GridSim.Compute.Client` | `src/GridSim.Compute.Client/` | Claims a lease, lays the job's files out in a scratch folder, runs the installed `gridsim study-case --range`, checks the run, returns the results. |
| `gridsim compute` | `src/GridSim.Cli/ComputeCommand.cs` | `submit`, `status`, `fetch`, `cancel`. |
| Wire types | `src/GridSim.Core/Compute/ComputeProtocol.cs` | One definition of every request and answer, shared by all three. |

### Wire protocol

JSON over HTTP, camelCase members. Every request carries `Authorization: Bearer <token>`. There are two planes. The
user token (`<data>/user.token`) opens only `/compute/v1/`, and the client token (`<data>/client.token`) opens only
`/client/v1/`. Each token is 64 lower-case hex digits, made from 32 random bytes on the server's first start, and
compared in constant time. An error answer is `{"error":{"kind","message"}}`.

| Method and path | Purpose |
|---|---|
| `POST /compute/v1/jobs` | Submit: the contract, its id, the job count, the study-case path and every file (path, SHA-256, base64 bytes). `202` with the job id. |
| `GET /compute/v1/jobs`, `GET /compute/v1/jobs/{id}` | List jobs; one job's state, counts, divergences, and its batch hash once complete. |
| `GET /compute/v1/jobs/{id}/results` | A completed job's contract, results (ordinal, id, state, result path, SHA-256) and batch hash. `409` for any other state. |
| `POST /compute/v1/jobs/{id}/cancel` | Cancel. |
| `GET /compute/v1/blobs/{sha}`, `GET /client/v1/blobs/{sha}` | A stored file, checked against its digest on the way out. |
| `POST /client/v1/claim` | The client names itself, its build and its .NET major. The answer is a lease or `204`. |
| `POST /client/v1/leases/{id}/heartbeat` | Renew: `ok`, `cancel` or `expired`. |
| `POST /client/v1/leases/{id}/results` | Every job of the partition, once each. |
| `POST /client/v1/leases/{id}/fail` | The attempt failed; the reason is recorded. |

### What the server checks

On submission:

- The contract parses strictly (`JobContract.FromJson`), and its id is the hash of its canonical form.
- The verb is `study-case`, the tier is `A` and the verification policy is `none`.
- Every file path is a safe relative path (`ComputeProtocol.IsSafeRelativePath`: no root, no `..`, a short character set).
- Each file's bytes match its SHA-256.
- The study-case file is present, and its digest is the contract's `model.studyCase`.

On results:

- The jobs are exactly the leased range, each `COMPLETED`.
- Each result path is under `jobs/`, and each content matches its digest.

### Leases and attempts

A partition is leased to one client at a time. The lease lasts `--lease-seconds` (default 120) and is renewed by
heartbeat at a third of that. A lease past its deadline is released, and its partition returns to the queue. Each claim
of a partition counts one attempt. A partition whose lease expires, or whose client reports a failure, after
`--attempts` attempts (default 3) is failed, and the job fails when nothing else is left to run.

A client is offered only jobs whose contract names its own build (`build.version`) and .NET major. Lease expiry uses the
server's monotonic clock (`Environment.TickCount64`), never wall time.

### First result wins

The first accepted result for a job is kept. A later one with the same digest is counted as identical. A later one with
another digest is never written over the first. It is written to `jobs/<id>/divergent/` and counted in the job's
`divergent`. Because arithmetic is deterministic, a retry cannot change a result, only who ran it.

### Storage and recovery

The data folder holds `blobs/<sha256>`, and `jobs/<id>/job.json` (the submission). It also holds
`jobs/<id>/results/<ordinal>.json` for each accepted result, `jobs/<id>/divergent/` and `jobs/<id>/cancelled.txt`. Each is
written to a temporary file, flushed and renamed before the answer that depends on it is sent.

Leases and attempt counts are kept in memory. After a restart every unfinished partition is queued again, with its
attempts reset. One server holds a data folder at a time, through the unshared lock file `server.lock`.

### What the client checks

The client fetches each file by digest and checks it. It runs `gridsim study-case <study> --out <scratch>/out --range
FIRST..LAST --partition N` as a child process. Exit 0 or 3 is a result. Any other exit fails the attempt.

It then requires the run's `batch.json` to name the lease's contract id. A different build, runtime or input would give
another id. It also requires every job to have completed, and each result file to match the run manifest's digest,
before it returns them. A heartbeat answered `cancel` or `expired` stops the child.

### What fetch writes

`gridsim compute fetch` downloads every result and checks it against its digest. It recomputes the batch hash and
compares it with the server's, and writes nothing unless all of this checks. It then writes each `jobs/.../result.json`
and a `batch.json` through the same function `study-case` uses (`StudyCaseCommand.BatchText`). The fetched files are
therefore byte-identical to a standalone run's. `ComputePhase1Tests` checks this for 1, 2 and 4 clients, after a lost
lease, and after a server restart.

### Phase 1 limits

- Loopback only, over plain HTTP (phase 2 below adds private networks, TLS, client certificates and enrolment).
- No verification across hosts. A client holding the client token can return a result the server cannot check (phase 4).
- Only a native JSON case folder can be the master. A v2 case manifest (with imports and schemas) is refused at submission.
- Attempt counts do not survive a restart.
- The client's HTTP use and the CLI verbs' HTTP use are network use. Both are user-started features (technical ch. 35,
  offline operation).

## Phase 2: the LAN pool

Phase 2 lets the server and clients run on a site's own network. The code is in `ComputeNetwork` and `ComputePki` (Core),
`HostRegister` (server), and the TLS paths of the server, the client and `ComputeCommand`.

### Address rules (`ComputeNetwork`)

| Scope | Addresses | Server `--listen` | Client and CLI `--server` |
|---|---|---|---|
| Loopback | 127/8, ::1 | Always | `http` or `https` |
| Private | 10/8, 172.16/12, 192.168/16, 169.254/16, fc00::/7, fe80::/10 | Only with `--allow-lan` and a PKI | `https` only |
| Unspecified | 0.0.0.0, :: | Never | Never |
| Public | Everything else | Never | Never |

An IPv4-mapped IPv6 address is judged as its IPv4 address. There is no override for an unspecified or public address.
The concept design's `--allow-non-private` was deliberately not built.

### The site PKI (`ComputePki`)

`--init-pki --hosts <addresses>` makes four files in `<data>/pki`:

- `ca.pem` and `ca.key`: a self-signed ECDSA P-256 authority, valid ten years, with basic constraints CA and path
  length 0;
- `server.pem` and `server.key`: a certificate for the given addresses plus loopback and `localhost`, with extended key
  usage server authentication, valid two years.

An existing PKI is never replaced. A client makes its own key and a PKCS #10 request. The server signs a certificate
with client-authentication usage, valid one year, named by the host name the client enrolled under. The request's own
subject is not used, and its self-signature must verify.

Certificates are checked against the site authority alone (`X509ChainTrustMode.CustomRootTrust`, no revocation check)
and for the right usage. The client and the CLI also require the server certificate to name the address dialled.

### Authentication

The two planes stay separate:

- **User plane.** `/compute/v1` takes the user token, as in phase 1, now over TLS when the server has a PKI.
- **Client plane over TLS.** `/client/v1` takes a client certificate presented in the TLS handshake. It must chain to
  the site authority, have client usage, and be registered under a host that is not removed. The client token is not
  accepted on this path.
- **Client plane without TLS.** Only on loopback: the client token, with the host known by the name it gives (`?client=`
  on lease calls).

Each lease is bound to the host that claimed it. A heartbeat, result or failure for it from another host is refused
(`403`). On a loopback server without TLS, names are self-declared by holders of one shared token, so a lease call
that names no client is not checked there.

### Enrolment

`POST /compute/v1/enrolments` (`gridsim compute hosts enrol`) makes a token of 32 random bytes, valid 1 to 10,080
minutes. The server stores only its SHA-256 (`<data>/enrolments/`) and deletes it at first use, valid or not.

`POST /client/v1/enrol` exchanges the token, a host name and the request for the certificate and the authority's
certificate. A name already held by a host that is not removed is refused (`409`).

### The host register (`HostRegister`)

`<data>/hosts.json` holds each host's name, certificate fingerprint (SHA-256 of the DER bytes, or null for a loopback
token client), state and enrolment time. The last-seen time is kept in memory.

| State | Meaning |
|---|---|
| `ready` | Claims are served. |
| `draining` | Claims are answered `204`; leases already held run to completion. |
| `removed` | The certificate is refused; the host must enrol again. |

### Audit log

`--audit-log <file>` opens a `gridsim-audit/1` log (`AuditLogWriter`). It records `compute-start`, `compute-submit`,
`compute-cancel`, `compute-enrolment`, `compute-enrol`, `compute-host` and `compute-results`, with actor
`compute-server`. `ComputePhase2Tests` loads the log back through `AuditLogFile` after a run.

### Service hosting

The programs are console programs. The user manual (ch. 41) gives a systemd unit and a Task Scheduler task. A built-in
Windows Service host would need the `Microsoft.Extensions.Hosting.WindowsServices` package. That would be the first
package reference in either program, so it is left out until it is decided.

### Phase 2 limits

- No revocation list. `hosts remove` withdraws a certificate at this server. A lost authority key means a new PKI.
- A certificate's private key is stored unencrypted in the client's `--state` folder and the server's `pki` folder.
  Protect them with the file system's permissions.
- The tests run the TLS paths on loopback. Two real machines are the acceptance test on a site's own network.

## Phase 4: trust in the pool

Phase 4 adds verification across hosts, commissioning and bit-identity classes. Verification lives in `ComputeStore`;
commissioning and classes live in `HostRegister`.

### Verification policies in the contract

`verification.policy` is one of:

| Policy | Members | Re-run on a second host |
|---|---|---|
| `none` | `{"policy":"none"}` | Nothing. The job is reported as unverified. |
| `sample-2pc` | `{"policy":"sample-2pc","samplePerMille":N}`, with N from 1 to 999 (default 20) | A keyed sample of N jobs in a thousand |
| `full` | `{"policy":"full"}` | Every job |

The contract for `none` is byte-for-byte the phase 0 contract, so its golden id is unchanged. A submission with
`retention` `acceptance` and policy `none` is refused: acceptance work is never unverified. Retention does not age
anything out yet.

### The keyed sample

At submission the server draws a 32-byte seed, records it with the job and publishes it in the evidence.

When a partition's results come back, each of its jobs is sampled if HMAC-SHA256(seed, the ordinal as 4 big-endian
bytes), read as a big-endian 64-bit number, falls below N/1000 of 2^64. The draw depends only on the seed and the
ordinal, so anyone holding the evidence can re-derive the sample.

A host's first partition is verified in full whatever the policy, as long as the policy is not `none`. A host counts as
verified once one of its answers has been confirmed by another host. That record is kept in memory, so after a restart
each host's next partition is again verified in full.

### Votes and decisions

Each job's answers are votes, persisted in `jobs/<id>/votes/`. The comparison is by digest only.

| Votes | Outcome |
|---|---|
| 1 | A verification lease is queued for a host that has not voted on this job. |
| 2, equal | Verified. |
| 2, different | Divergent: counted, kept in `divergent/<ordinal>-mismatch.json`, and a third host is asked. |
| 3, two agree | Decided by `majority`. The agreed answer becomes the accepted result, even when the first answer was the odd one. The odd host becomes `suspect`, and the decision is kept as `divergent/<ordinal>-majority.json`. |
| 3, all differ | `unresolved`. The job ends `unresolved`, and the contract itself is suspect (a race, the environment or a defect). |

A verification lease has the same shape as any other lease, a range of one job. A client cannot tell a verification
from ordinary work, so it cannot behave differently on it.

Job states gain `verifying`, which means every job has a result but a verification is still waiting, and `unresolved`.
Only `completed` results are handed over.

`GET /compute/v1/jobs/{id}/evidence` returns `JobEvidence`:

- the policy, the per-mille and the seed;
- the counts sampled, verified, divergent and unresolved;
- each decision with every vote;
- how many accepted results each host's answer stands for;
- the suspect hosts.

`gridsim compute fetch` writes it as `evidence.json` for a verified job only. An unverified job's fetch is still exactly
a standalone run's files.

### Suspect hosts

A `suspect` host gets no new work. Its existing leases run on. The server records the reason and writes a
`compute-suspect` audit entry. A suspect host is not condemned: the next step is `gridsim integrity` on it. An
administrator returns it with `gridsim compute hosts resume <host>`, or takes it out with `remove`.

### Commissioning and classes

Commissioning works in four steps:

1. An administrator uploads a reference set (`POST /compute/v1/references`, the raw `gridsim-integrity-references/1`
   file). The server checks it, stores it as a blob, and names it by its id.
2. The administrator asks a host for commissioning with `gridsim compute hosts commission <host> --references <file>
   [--set all] [--repeat 25] [--duration-seconds 1800]`.
3. The client, at its next poll of `GET /client/v1/commission`, fetches the set by digest and runs `gridsim integrity
   --references <set> --set <set> --repeat N --duration Ns --journal-dir <scratch>`. It returns the four journal files
   (`POST /client/v1/commission/{task}`) whatever its own verdict.
4. The server judges the journal from its digests (below). Two passing sessions against the same reference set, at
   least `--commission-gap-seconds` apart (default 3600), earn the class `bic-A-<first 8 digits of the set's id>`. The
   class is bound to the set's build and .NET major and expires after `--class-days` (default 90). A failing session ends
   the request, and the host earns nothing until an administrator asks again.

The server never takes the host's verdict. A journal passes only when all of these hold:

- The manifest is `gridsim-integrity/1`, names this reference set and its build, and ran exactly the requested
  workloads.
- The build is `RELEASE`, unless the server runs with `--allow-unsupported-build`, which is for development pools only.
- `runs.jsonl` chains from the manifest's hash, and the summary closes it at the same head.
- Every line's observed digest equals the server's own copy of the reference digest. An outside-contract or divergent
  line fails the session, whatever the host recorded as the outcome.
- Every workload has at least the requested number of repeats, and the soak lasted at least the requested time.

With `--require-class` the server leases a contract's work only to hosts holding an unexpired class for that
contract's build and .NET major. A host without one waits.

### Phase 4 limits

- `different-class` verification (rather than different-host) is not built. Hosts are told apart by name or certificate.
- Attempt counts, the verified-host record and lease state do not survive a restart. Votes, the sample and decisions do.
- Retention classes do not age anything out yet. Divergence evidence is never deleted.

## Phase 5: workstation policies

A compute client follows a local policy, `gridsim-worker-policy/1` (`WorkerPolicy`, Core). The policy lives on the
client and is never sent by the server, because a limit the server could loosen is one nobody could promise a
workstation owner.

The client takes these flags:

- `--policy <name|file>`, default `server-always-on`;
- `--owner-opt-in`, which a policy with `ownerOptIn` requires: the client refuses to start without it;
- `--presence-file <path>`, an external signal: while the file exists, the owner counts as present.

| Member | Meaning |
|---|---|
| `windows` | `days` (`Mon-Fri`, `Sat-Sun`, `Mon,Wed`, `all`), `from` and `to` as local `HH:mm` (a window past midnight belongs to the day it starts), and `maxCoresPct` |
| `outsideWindows` | `none` (no work) or `all` (work at 100 %) |
| `yieldToOwner` | Step aside while the owner is present |
| `idleBeforeStartSeconds` | Quiet time after the owner was last present before work starts or resumes |
| `yieldGraceSeconds` | How long the job in progress may run on once the owner returns |
| `memoryPct` | No new work while the machine's memory load (`GC.GetGCMemoryInfo`) is above this share |
| `idlePriority` | Run jobs at the operating system's idle priority |
| `ownerOptIn` | The policy is for someone's workstation |
| `detectInput` | Keyboard or mouse input in the last 10 s counts as presence (Windows, `GetLastInputInfo`, interactive session only) |

The shipped policies are:

- `server-always-on`: always, all cores, never yields.
- `workstation-night`: weekday evenings and nights from 19:00 to 06:30 at 75 %, weekends at 90 %, yields, 10-minute
  quiet time, 20 s grace, memory at most 50 %, idle priority, owner opt-in, input detection.
- `workstation-weekend`: weekends only, otherwise as `workstation-night`.

Before each claim, the client checks four things:

1. Is it outside every window (with `outsideWindows` `none`)?
2. Is the owner present?
3. Is it within the quiet time?
4. Is the memory load above the ceiling?

If any holds, it claims nothing, tells the server `POST /client/v1/presence` (shown as `away` by `gridsim compute
hosts`), and checks again each second.

A job runs on the lowest-numbered `maxCoresPct` share of logical cores (processor affinity), at idle priority when the
policy says so, on Windows and Linux.

### Yielding part-way through a lease

Under a policy that yields, the client runs a lease one job at a time, each job a separate `gridsim study-case --range
n..n`. Between jobs, and every second during one, it checks for the owner. When the owner returns, the job in progress
gets `yieldGraceSeconds` to finish and is then stopped. The client sends the finished jobs to `POST
/client/v1/leases/{id}/release`. They must be the first jobs of the leased range, in order.

The server keeps them like any other results, gives back the attempt, and leases the rest of the partition again from
its first unfinished job. A lease's range is always the part's range from its first job without a result. So a
returning owner costs at most the job in progress, and the results are unchanged. `ComputePhase5Tests` checks them
against a standalone run.

### Phase 5 limits

- Temperature and power ceilings are not read.
- Input is detected on Windows only, and not from a service in session 0. Use `--presence-file` there and on other
  operating systems.
- Fair share, quotas, reserved capacity and job priorities are not built.

## Phase 6: replay and priorities

Phase 6 was a list of later work. Two pieces are built, because they need no decision from the owner.

**Replay.** `POST /compute/v1/jobs/{id}/replay` (`gridsim compute replay <job> [--wait]`) submits the job again under
the same contract. It uses the files the server already holds, fetched from the store and checked against their digests.
The new job's status names the original (`replayOf`). With `--wait` the CLI waits for both jobs and compares their batch
hashes. `Reproduced` exits 0. `DIFFERS` exits 3 and names both hashes. A replay under another build would be a new
contract, and needs the cross-build comparison of `breaking-change validate` (not built).

**Priorities.** `submit --priority low|normal|high` (default `normal`) orders the queue: high, then normal, then low,
then submission order. A priority is not part of the contract, because it changes no result. It never takes back a
running lease.

**Python.** `gridsim.Compute` (`python/gridsim/_compute.py`, standard library only) runs `gridsim compute` for each call and reads its reports, so it opens no connection of its own. Tests: `python/tests/test_compute.py`.

**Licences.** Licences are site-wide. A client's `gridsim` applies the installed licence as any run does, and nothing is routed by licence.

The design note records the owner's phase 6 decisions and what is held back.
