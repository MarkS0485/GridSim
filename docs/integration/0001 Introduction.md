# 1. Introduction

GridSim.Core is a power-system engine you call from C#: load a network, solve it, run a study, and get back numbers that
are the same to the last bit on every machine and every run, with the evidence to prove it. This chapter says what the
library is, what you get by embedding it in an ASP.NET Core application, and how that compares with the two other ways
GridSim can serve a web client: its own web host, and its command-line program over a socket.

## What GridSim.Core is

One assembly, `GridSim.Core.dll`, built for `net10.0`. Its project file has no `PackageReference` and no
`ProjectReference`: referencing it brings nothing else into your application. (The one entry in its NuGet lock file,
`Microsoft.NET.ILLink.Tasks`, is the SDK's trimming analyser, which runs at build time because the project sets
`IsAotCompatible`; it is not shipped.) Everything the engine needs is inside the assembly:

- **Engines.** Newton-Raphson power flow (dense and sparse, bit-identical to each other), fast-decoupled, Gauss-Seidel and
  the backward/forward sweep; DC and AC OPF, continuation power flow, tap and distribution-factor studies; N-1, N-2 and
  N-k contingency screens; IEC 60909 and ANSI short circuit and protection grading; RMS, small-signal, EMT, harmonic and
  quasi-static time-series studies; state estimation.
- **Readers and writers.** MATPOWER, PSS/E RAW (revisions 30 to 36) and RAWX, CGMES, UCTE-DEF, the GridSim JSON
  formats, PowerFactory DGS and IEC 61850 SCL.
- **Embedded data.** The IEEE 9, 14, 30, 57, 118 and 300-bus cases, the 145-bus dynamic case, the IEEE RTS-79 24-bus
  case and the CIGRE MV benchmark (`IeeeCases`), the JSON schemas and the shipped dynamic-model library.
- **Deterministic numerics.** Its own elementary functions (`DetMath`, a port of FDLIBM 5.3), fixed reduction orders and
  bit-exact SIMD kernels at every instruction-set tier, so a result does not depend on the CPU, the operating system or
  the thread schedule.
- **Evidence.** Build identity (`BuildInfo`, `BuildProvenance`, `BuildStatus`), the selected CPU tier
  (`SimdCapabilities`) and the licence gate (`LicenceGate`), so a host can say exactly which code produced an answer.

## What embedding gives you

- **Latency.** A case9 power flow takes 0.21 ms in process on an Intel Core `i3-N305`, a case300 solve 6.1 ms (chapter 12).
  There is no process hop and no serialisation between your code and the solver.
- **Your own API.** Your routes, your JSON shapes, your authentication, your tenancy, your storage. GridSim brings no web
  framework opinion with it.
- **Every engine.** The CLI and the web host are presentation layers over the same Core; everything they compute, Core
  computes, and an embedding host can call engines neither front end exposes over HTTP.
- **The same bits.** The answer your service returns is the answer the GridSim CLI prints for the same case and options,
  to the last bit (chapter 22 tests this).

## The shape of an integration

A host built on GridSim.Core has the same few parts whatever it serves. The sample in
[`samples/AspNetCore`](../../samples/AspNetCore/README.md) has each of them:

| Part | In the sample | Chapter |
|---|---|---|
| A case library: parse each case once, share the immutable model | `CaseLibrary` | 6 |
| A solve service: a new engine for every solve | `PowerFlowService` | 4, 6 |
| A gate: a concurrency cap, a deadline and the request's cancellation | `SolveGate` | 8 |
| The error mapping: the library's exceptions as problem details | `GridSimExceptionHandler` | 5, 7 |
| JSON that keeps every bit | `GridSimJson` | 7 |
| Evidence on every answer, and a log of it | `EvidenceBlock`, `EvidenceLog` | 11 |
| Background studies with progress | `JobBoard`, `ContingencyWorker`, `ContingencyJob` | 8 |
| Safe imports | `CaseImporter` | 9 |
| The licence gate | `LicenceGate` in `PowerFlowService` | 13 |
| An out-of-process broker | `RpcBroker`, `RpcConnection` | 19 |

## Three ways to serve GridSim to a web client

| | Embed GridSim.Core | The GridSim web host | `gridsim rpc` over a socket |
|---|---|---|---|
| What it is | Your ASP.NET Core app with a project or package reference | `src/GridSim.Web`: a Blazor dashboard, a REST API and the `/ws/sim` WebSocket | The CLI as a resident process speaking one JSON line per request |
| You write | Routes, DTOs, auth, storage | Configuration only | A client for a line protocol |
| Reach | Every Core engine, in your shapes | Cases, topology, one-shot solve, live and replay streaming | Load, solve, and every CLI verb with its own result document |
| Process boundary | None | The web host's process | The rpc host's process |
| Callers | .NET | Browsers and any HTTP or WebSocket client | Any language with a socket or a pipe |
| Chapters | 2 to 15 | [User manual ch. 9](<../manual/0009 The web app and REST and WebSocket API.md>), [technical ch. 34](<../technical/0034 Web host, REST and WebSocket, SSO and sessions.md>) | 16 to 22 |

Use the GridSim web host when its dashboard and its REST surface are what you need: it ships with role-based access,
single sign-on, resource limits and hardened headers ([technical ch. 35](<../technical/0035 Deployment and security.md>)).
Embed the core when you are building your own product or service around GridSim's engines. Drive `gridsim rpc` when the
caller is not .NET, when you want the solver in its own process, or when you want every CLI verb's result document
exactly as the CLI writes it.

The sample borrows the web host's proven patterns: a dedicated solver per request, an invariant culture pinned at
start-up, a concurrency cap that answers 503 instead of queueing, a deadline that answers 504, non-finite numbers that
never fail a response, a non-converged solve that is never answered 200, and error texts with no server paths.

## See also

- [Chapter 2, Getting started](<0002 Getting started.md>)
- [Technical ch. 1, Architecture](<../technical/0001 Architecture.md>)
- [User manual ch. 29, Extending GridSim](<../manual/0029 Extending GridSim.md>)
