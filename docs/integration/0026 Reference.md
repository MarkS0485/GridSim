# 26. Reference

The sample's routes and settings, a recipe for each major study area, troubleshooting by symptom, and the questions
integrators ask, each with its answer and the chapter that holds it.

## The sample's routes

| Route | Body | Answer | Chapter |
|---|---|---|---|
| `GET /start/case9` | - | case9 voltages | 2 |
| `GET /api/cases` | - | built-in case ids | 2 |
| `POST /api/pf` | `{case, flatStart?, enforceQLimits?, maxIterations?, tolerance?}` | `PowerFlowResponse` with evidence; 422 when not converged | 2, 7 |
| `POST /api/cases` | multipart `file` (`.m`, `.raw`, `.zip`) | `{case, buses, branches, caseSha256}` | 9 |
| `POST /api/pf/reproduce` | an evidence block | `{match, sameBuild, ...}` | 11 |
| `GET /api/evidence` | - | the caller's evidence entries | 11 |
| `POST /api/fault` | `{case, bus, objective?}` | IEC 60909 three-phase duty | 7 |
| `POST /api/dcopf` | `{case, enforceLineLimits?, computePrices?}` | DC OPF dispatch and prices | below |
| `POST /api/jobs/n1` | `{case}` | 202 and the job | 8 |
| `GET /api/jobs/{id}` | - | state, and results when completed | 8 |
| `GET /api/jobs/{id}/events` | - | Server-Sent Events | 8 |
| `DELETE /api/jobs/{id}` | - | 202; the job is cancelled | 8 |
| `POST /api/rpc/pf` | `{case}` | the same solve through `gridsim rpc` | 19 |
| `GET /api/about` | - | build evidence and licence | 3 |
| `GET /health` | - | `Healthy`, `Degraded` or `Unhealthy` | 15 |

## Recipes by study area

Each study is reached in process through its entry point, or out of process through `run-verb` with the verb named here.
The sample implements the first four as routes.

| Study | In process | Verb | Notes |
|---|---|---|---|
| AC power flow | `SolverSelector.Create(SolverKind.Auto, model).solver.Solve(model, options)` | `pf` | `POST /api/pf` |
| N-1 branch screen | `ContingencyAnalysis.ScreenBranchesParallel` or `ScreenOutage` per outage | `nminus1` | `POST /api/jobs/n1` |
| IEC 60909 short circuit | `Iec60909.ThreePhase` (and the unbalanced faults) | `iec60909` | `POST /api/fault`; pass `f0Hz: model.FrequencyHz` |
| DC OPF | `DcOptimalPowerFlow.Solve(model, DcOpfOptions)` | `dcopf` | `POST /api/dcopf`; `Feasible` false is a 422 |
| N-2, N-k, N-1-1 | `ContingencyAnalysis.ScreenNMinus2`, `ScreenNMinusK`, `ScreenNMinus1Minus1` | `nminus2`, `n-1-1` | Background job; pass `maxDegreeOfParallelism` |
| AC OPF | `AcOpfInteriorPoint.Solve(model, options)` | `acopf-full` | Inline for small cases |
| Loadability and PV curves | `ContinuationPowerFlow.MaxLoadability`, `TracePvCurve` | `cpf` | |
| Time series | `QstsEngine.Run(model, study, cancellation)` | `qsts` | Background job with the token |
| Hosting capacity | `HostingCapacity.Run(model, study, engineFactory, options, cancellation)` | `hosting` | Background job; set `HostingStudy.Threads` |
| RMS dynamics | `DynamicsStudyRunner.Run(request, cancellation)` | `dynamics-study`, `stability` | Background job |
| State estimation | `WlsStateEstimator.Estimate(model, measurements, options)` | `estimate` | One estimator per request |
| Harmonics | `HarmonicPenetration.Solve(...)` | `harmonics` | |

The DC OPF answer for case9 with prices:

```json
{
  "dispatch": [
    {
      "genBus": 1,
      "pg": 10,
      "costPerMwh": 50
    },
    {
      "genBus": 2,
      "pg": 34.99999999999999,
      "costPerMwh": 50
    },
    {
      "genBus": 3,
      "pg": 270,
      "costPerMwh": 50
    }
  ],
  "totalCost": 15750,
  "totalGenMw": 315,
  "totalLoadMw": 315,
  "bindingLines": [],
  "feasible": true,
  "networkConstrained": false,
  "securityLpStatus": "Optimal",
  "islands": null,
  "prices": {
    "buses": [
      {
        "busId": 1,
        "lmp": 49.999999999999986,
        "energyComponent": 49.999999999999986,
        "congestionComponent": 0
      },
      {
        "busId": 2,
        "lmp": 49.999999999999986,
        "energyComponent": 49.999999999999986,
        "congestionComponent": 0
      },
      {
        "busId": 3,
        "lmp": 49.999999999999986,
        "energyComponent": 49.999999999999986,
        "congestionComponent": 0
      },
      {
        "busId": 4,
        "lmp": 49.999999999999986,
        "energyComponent": 49.999999999999986,
        "congestionComponent": 0
      },
      {
        "busId": 5,
        "lmp": 49.999999999999986,
        "energyComponent": 49.999999999999986,
        "congestionComponent": 0
      },
      {
        "busId": 6,
        "lmp": 49.999999999999986,
        "energyComponent": 49.999999999999986,
        "congestionComponent": 0
      },
      {
        "busId": 7,
        "lmp": 49.999999999999986,
        "energyComponent": 49.999999999999986,
        "congestionComponent": 0
      },
      {
        "busId": 8,
        "lmp": 49.999999999999986,
        "energyComponent": 49.999999999999986,
        "congestionComponent": 0
      },
      {
        "busId": 9,
        "lmp": 49.999999999999986,
        "energyComponent": 49.999999999999986,
        "congestionComponent": 0
      }
    ],
    "lines": []
  },
  "usedGeneratorCosts": false,
  "solverFailure": null,
  "unrelievableLines": []
}
```

## Configuration

Every setting is in the `GridSim` section; each has an environment form with a double underscore (`GridSim__SolveTimeout`).

| Setting | Default | Meaning |
|---|---|---|
| `MaxConcurrentSolves` | processor count | Inline solves at once, and the threads a job uses. 1 or more. |
| `SolveTimeout` | `00:00:30` | Deadline of an inline solve (504 after it; the solve is cancelled). |
| `MaxUploadBytes` | 16777216 | Largest upload (413 above it). |
| `ParseTimeout` | `00:00:10` | Deadline of an upload's parse (504 after it). |
| `MaxCachedUploads` | 64 | Uploaded cases kept in memory. |
| `LicenceKey` | unset | A licence key; unset resolves `GRIDSIM_LICENCE`, then the licence file, then the free tier. |
| `Tenants:<tenant>` | none | A tenant and its API key; any set means every `/api` call needs `X-Api-Key`. |
| `RpcCli` | unset | The `gridsim` program (or `gridsim.dll`) to start as the rpc host; unset leaves the broker off. |
| `RpcWorkFolder` | `<temp>/gridsim-sample-rpc` | The rpc host's working folder. |

The runtime variables that matter to GridSim: `DOTNET_EnableAVX2`, `DOTNET_EnableHWIntrinsic`,
`DOTNET_PreferredVectorBitWidth` (tier, never bits; chapter 10), `DOTNET_gcServer` (chapter 12), `GRIDSIM_LICENCE` and
`GRIDSIM_LICENCE_FILE` (the licence).

## Troubleshooting

| Symptom | Cause | Fix |
|---|---|---|
| `InvalidOperationException: SteadyStateSolver is not thread-safe` | One engine shared by two requests | Make an engine per solve (chapter 6) |
| A 422 `not-converged` for a case that solves in the CLI | Different options (the CLI `pf` uses 100 iterations) | Use the CLI's options, or pass them (chapter 4) |
| A 403 `licence` for a large upload | The licence's bus limit | Install a licence (chapter 3) |
| Result hashes differ between two servers | Different builds (compare `buildHash`), different options, or a GPU solve | Pin the build; compare the evidence blocks field by field |
| `System.Text.Json` throws on NaN | The serializer is not configured for non-finite numbers | `GridSimJson.Configure` (chapter 7) |
| Numbers differ from the CLI in the last digits | The host rounded them (`F6`, `ToString()`) | Write round-trip form (chapter 7) |
| rpc answers `unauthorised` and closes | No token, or another host's | Read the token file this host named |
| rpc answers `bad-argument`: "must lie inside the host's working folder" | A path outside the folder over `--listen` | Copy the case into the host's folder |
| rpc answers `licence-refused` | The CLI's licence gate | As for the 403 above |
| `/ws/sim` answers `Access denied` | The caller's band is below `Operator` | Sign in, or set `GridSim:AnonymousRole` on a private host |
| Every request answers 503 | Every solve slot busy | Raise `MaxConcurrentSolves` up to the cores, or move long studies to jobs |

GridSim's own messages and what they mean are in [user manual ch. 30](<../manual/0030 Troubleshooting.md>).

## FAQ

**Which runtimes does GridSim.Core support, and what is bit-identical on each?** .NET 10 only. On it, results are
bit-identical across runs, threads, CPU tiers, Windows, Linux and macOS, x64 and Arm64, and containers. .NET 8, .NET 9,
.NET Framework, .NET Standard and .NET 11 are not supported. Chapters 3 and 10.

**Why is the sample .NET 10 only?** Because GridSim.Core is: it targets `net10.0` and is built with one pinned SDK.
Chapter 3.

**Is there a NuGet package?** Not on a feed. The release workflow packs, signs and attests one and keeps it as a workflow
artefact; you can pack the same package from source, or use a project reference. Chapter 3.

**How do I verify a download?** `gh attestation verify <file> -R MarkS0485/GridSim`, and `SHA256SUMS.txt`. Chapter 3.

**Do I need a licence to embed GridSim.Core in my application or service?** No. With no licence installed GridSim runs at
the free tier, which `LICENSE.md` permits for embedding, commercial and hosted use included, provided results, reports and other outputs produced with it must be attributed to GridSim:
every bundled network at any
size and your own networks up to 1,500 buses each, with nothing else limited, no expiry and no registration. A licence
file matters above 1,500 buses on your own networks, or for the other tiers' terms. Your host calls `LicenceGate.Enforce`
to apply the limit. Licences are free at present. Chapter 3.

**What throws, and what comes back as a status?** Non-convergence and infeasibility are results with a status; invalid
input, refused options, the licence gate, engine misuse and cancellation throw. Chapter 5.

**Is a `GridModel` thread-safe? A solver? A result?** The model is immutable and shared; a solver is per solve; a result
is per request. Chapters 4 and 6.

**How do I cancel a solve?** Put the token in `PowerFlowOptions.Cancellation`; it is checked every Newton iteration.
Chapter 8.

**How does GridSim version, and how do I know a new build changes my answers?** One version for everything; every
result-moving change is a numbered `BREAKING CHANGE` in the CHANGELOG and the breaking-change map;
`gridsim result-diff` and `gridsim breaking-change validate` check stored results. Chapter 23.

**Can I use GridSim from .NET Framework, Python or another language?** Yes, out of process: `gridsim rpc` over a pipe or
a socket, the web host's REST and WebSocket API, or the CLI. Chapters 16 to 20.

**Do the two paths give the same answer?** The same bits; a test proves it on six cases. Chapter 22.

**How do I capture provenance per request and reproduce a result later?** Store the evidence block (build, case hash,
request, result hash), the request and the case bytes; re-run and compare hashes. Chapter 11.

**How do I add my own numerics without losing determinism?** `DetMath` for elementary functions, no fused multiply-add,
one reduction order, fixed slots, bit-exact tests; user models and plug-ins are pinned by SHA-256. Chapter 24.

**What does the GPU assembly add, and are its results bit-identical?** GPU linear solvers behind the same seam;
deterministic per device, within 1.45e-12 pu of the CPU on the measured cases, not bit-identical. Chapter 25.

**How does the MCP server talk to GridSim?** Through `gridsim rpc --protocol 2` over a pipe, one host per session.
Chapter 21.

## See also

- [Contents](<0000 Contents.md>)
- [User manual ch. 19, CLI reference](<../manual/0019 CLI reference.md>)
