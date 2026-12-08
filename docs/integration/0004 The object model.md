# 4. The object model

An integrator meets five kinds of object in GridSim.Core: the case, the study, its options, its result and the evidence
around them. This chapter names the types of each, says which may be shared between requests and which must not, and
how they behave on large cases.

## Cases

| Type | Namespace | What it is | Sharing |
|---|---|---|---|
| `GridModel` | `GridSim.Core.Model` | A whole network: `BaseMva`, `Buses`, `Generators`, `Branches`, OLTCs, HVDC, FACTS, `FrequencyHz`, `Name`, optional asset dynamics and protections | Immutable: init-only properties holding read-only lists of records. Share one instance between every request and every thread. |
| `Bus`, `Branch`, `Generator`, `Oltc`, ... | `GridSim.Core.Model` | Positional records | Immutable. Edit with `with` and a new model. |
| `IeeeCases` | `GridSim.Core.IO` | `Case9()`, `Case14()`, `Case30()`, `Case57()`, `Case118()`, `Case300()`, `Case145()`, `Case24Rts()`, `CigreMv()`, `TwoAreaFourMachine()`: the embedded cases, parsed on each call | Call once per case and cache the model. |
| `MatpowerParser` | `GridSim.Core.IO.Matpower` | `Parse(text, name)`, `ParseFile(path)` | Static, stateless. |
| `PsseRawParser` | `GridSim.Core.IO.Psse` | `Parse(text, name)`, `ParseFile(path)` for RAW revisions 30 to 36 | Static, stateless. |
| `CgmesArchiveReader`, `CimImporter`, `CimGridModelBridge` | `GridSim.Core.IO.Cim.Zip`, `GridSim.Core.IO.Cim` | A CGMES zip to documents, documents to a `CimNetwork`, a `CimNetwork` to a `GridModel` | Static, stateless. |
| `JsonGridLoader`, `V2CaseLoader` | `GridSim.Core.IO.Json` | GridSim's JSON case folders (v1) and manifests (v2) | Static, stateless. |

A change to a case is a new model. `GridModel.CopyWith(...)` returns a copy with the parts you name replaced (buses,
generators, branches, OLTCs, boundaries, the coupled devices, the name, the nominal frequency) and every other property
carried across, so a redispatch or an outage never mutates the model other requests are reading. A branch outage, for
example, is a copy whose branch list holds that branch `with { InService = false }`.

`GridModel.Validate()` returns a list of `GridDiagnostic` (severity `Error` or `Warning`, and a message); the sample runs
it on every upload (chapter 9).

## Studies

Two shapes. **Engines** are classes that keep state for the solve in progress and are made per solve. **Study
functions** are static methods that make their own engines inside.

| Entry point | Shape | Cancellation | Notes |
|---|---|---|---|
| `SteadyStateSolver.Solve(model, options, maxOltcPasses)` | Engine | `PowerFlowOptions.Cancellation` | Newton-Raphson with the OLTC outer loop. Not thread-safe: a second concurrent `Solve` on one instance throws `InvalidOperationException`. `RegulatedModel` holds the model with the settled taps. |
| `IPowerFlowSolver.Solve(model, options)` | Engine | `PowerFlowOptions.Cancellation` | `NewtonRaphsonPowerFlow` (dense), `SparseNewtonRaphsonPowerFlow`, `FastDecoupledPowerFlow`, `GaussSeidelPowerFlow`, `BackwardForwardSweep`. |
| `SolverSelector.Create(SolverKind.Auto, model)` | Factory | - | The shared engine rule the CLI uses: the sweep for a radial network, else sparse Newton-Raphson. Returns a new engine. |
| `ContingencyAnalysis.ScreenBranchesParallel(model, factory, options, maxDegreeOfParallelism, branchIndices, ct)` | Study | `CancellationToken` | N-1 in parallel, one solver per worker, results in branch order. `ScreenNMinus2`, `ScreenNMinusK`, `ScreenNMinus1Minus1`, `ScreenElementOutages` alike. `StudyOptions` and `CreateStudySolver` are the CLI's settings. |
| `ContingencyAnalysis.ScreenOutage(model, branchIndices, solver, options)` | Study | `PowerFlowOptions.Cancellation` | One named outage combination. |
| `Iec60909.ThreePhase(model, bus, objective, ..., f0Hz, ...)` | Study | - | The IEC 60909 duty at a bus; `SingleLineToGround`, `LineToLine`, `DoubleLineToGround` for unbalanced faults. |
| `DcOptimalPowerFlow.Solve(model, DcOpfOptions)` | Study | - | Security-constrained DC dispatch, nodal prices on request. |
| `AcOpfInteriorPoint.Solve(model, options)` | Study | - | The full AC OPF. |
| `ContinuationPowerFlow.MaxLoadability(...)`, `TracePvCurve(...)` | Study | - | Loadability and PV curves. |
| `QstsEngine.Run(model, study, cancellation)` | Engine | `CancellationToken` | Quasi-static time series. |
| `HostingCapacity.Run(model, study, engineFactory, options, cancellation)` | Study | `CancellationToken` | Hosting capacity, in parallel. |
| `DynamicsStudyRunner.Run(request, cancellation)` | Study | `CancellationToken` | RMS dynamics studies. |
| `WlsStateEstimator.Estimate(model, measurements, options)` | Engine | - | Weighted least squares state estimation. |
| `HarmonicPenetration.Solve(...)` | Study | - | Harmonic penetration. |

The CLI verb that runs each study, and its flags, are in [user manual ch. 19](<../manual/0019 CLI reference.md>); the
mathematics is in the technical manual.

## Options

Options are records with `init` properties. A property that would make a study meaningless refuses its value when it is
set, with `ArgumentOutOfRangeException` naming the property and the rule, so an invalid option never reaches a solver.

`PowerFlowOptions` (`GridSim.Core.PowerFlow`):

| Property | Default | Meaning |
|---|---|---|
| `Tolerance` | `1e-8` pu | Largest power mismatch accepted; validated to (0, `MaxTolerance` = 1e-2]. |
| `MaxIterations` | 30 | Newton steps per pass (the CLI `pf` verb uses 100). 0 or more. |
| `EnforceQLimits` | true | PV to PQ switching at reactive limits, up to `MaxQLimitPasses` (100). |
| `RevertQLimits` | false | Also switch back PQ to PV (MATPOWER style). |
| `FlatStart` | false | Start PQ buses from 1.0 pu. |
| `DivergeLimitPu` | 10 | Stop with `Diverged` when the mismatch runs away. |
| `RetryFromDcStart` | true | Retry a stalled solve from DC power-flow angles. |
| `Cancellation` | `CancellationToken.None` | Checked at every Newton iteration. |
| `Trace` | null | A `SolveTrace` that records everything the solver computes. |
| `PerBusVoltageLimits`, `PostFaultRating` | false, `RateA` | Contingency-screen settings; the engines never read them. |

The sample builds its options in one place, so every route and the out-of-process path agree on them:

```csharp
public static PowerFlowOptions OptionsFor(PowerFlowRequest request, CancellationToken cancellation)
{
    var options = new PowerFlowOptions
    {
        MaxIterations = request.MaxIterations ?? CliMaxIterations,
        EnforceQLimits = request.EnforceQLimits ?? true,
        FlatStart = request.FlatStart ?? false,
        Cancellation = cancellation,
    };
    // Tolerance validates itself when set (ArgumentOutOfRangeException outside (0, 1e-2]): set it only when asked.
    return request.Tolerance is double tol ? options with { Tolerance = tol } : options;
```

## Results

`PowerFlowResult` (`GridSim.Core.PowerFlow`) is what every power-flow engine returns:

| Member | Meaning |
|---|---|
| `Converged`, `Status` | `Status` is `Converged`, `MaxIterations`, `NonFinite` or `Diverged`; `Converged` is true only for the first. |
| `Iterations`, `MaxMismatch` | Newton steps over every pass, and the last largest mismatch (pu). |
| `BusIds`, `Vm`, `VaDeg`, `PInjMw`, `QInjMvar` | The solved state, bus by bus in model order. |
| `TotalLossMw`, `TotalLossMvar`, `LineFlows` | Losses and one `LineFlow` record per branch (both ends, losses, rating, loading). |
| `SolvedBusTypes`, `NewtonRetry`, `NewtonRetryNote` | The bus types the solve ended with, and whether the DC-start retry ran. |
| `LccLinks`, `VscLinks`, `MtdcLinks`, `FactsDevices`, `StaticVarCompensators`, `InductionMachines` | Coupled-device results, when the model has them. |

A result is a class whose state arrays (`Vm`, `VaDeg`, `PInjMw`, `QInjMvar`) are plain `double[]`. Treat a result as
owned by the request that produced it: project it into your own response type (the sample's `PowerFlowResponse.From`
copies every value out) rather than caching and sharing the arrays, which any holder could write to.

Study results (`ContingencyResult`, `Iec60909.Duty`, `DcOptimalPowerFlow.DcOpfResult`, ...) are records.

## Evidence

| Type | What it gives a host |
|---|---|
| `BuildInfo` (`GridSim.Core`) | `Version`, `Commit`, `InformationalVersion` (version plus full commit), `MajorVersion`. |
| `BuildProvenance` (`GridSim.Core.Diagnostics.SupplyChain`) | `Current.BuildHash` (version, commit, SDK and SBOM hash), `IsReleaseBuild`, `NotReleaseReason`. |
| `BuildStatus` (same namespace) | `Current`: `RELEASE` or `UNSUPPORTED BUILD`. |
| `SimdCapabilities` (`GridSim.Core.Numerics`) | `Tier` (`Avx512`, `Avx256`, `Sse128`, `Scalar`), chosen once per process; `Describe()`. |
| `LicenceGate` (`GridSim.Core.Licensing`) | `Resolve(key)`, `Check(busCount, bundled)`, `Enforce(...)`, `Describe()`. |

Chapter 11 assembles them into an evidence block.

## Memory on large cases

A model is held once however many requests read it. A solve allocates its working state (the admittance matrix, the
Jacobian and its factors, the result arrays) and releases it when it ends; the sample's benchmark measured 0.05 MB per
case9 solve, 2.84 MB per case300 solve and 16.9 MB per 1,354-bus PEGASE solve (chapter 12). A concurrency cap
(chapter 8) is also the memory cap: the peak is the cached models plus at most that many solves in flight.

## See also

- [Chapter 5, The error contract](<0005 The error contract.md>)
- [Technical ch. 2, Data model and per-unit conventions](<../technical/0002 Data model and per-unit conventions.md>)
- [Technical ch. 41, Scripting object model and API](<../technical/0041 Scripting object model and API.md>)
